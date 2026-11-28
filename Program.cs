using System.Globalization;
using System.Net;
using System.Text.Json;
using Microsoft.Data.Sqlite;

// A published exe carries wwwroot beside it; use that folder even when launched from elsewhere.
var publishedRoot = AppContext.BaseDirectory;
var builder = Directory.Exists(Path.Combine(publishedRoot, "wwwroot"))
    ? WebApplication.CreateBuilder(new WebApplicationOptions { Args = args, ContentRootPath = publishedRoot })
    : WebApplication.CreateBuilder(args);
var dataDirectory = Environment.GetEnvironmentVariable("MONITORYA_DATA_DIR")
    ?? Path.Combine(Environment.GetFolderPath(Environment.SpecialFolder.LocalApplicationData), "monitorya");
Directory.CreateDirectory(dataDirectory);

var storage = new AppStorage(Path.Combine(dataDirectory, "monitorya.db"));
await storage.InitializeAsync();
var configurationStore = new ConfigurationStore(await storage.LoadConfigurationAsync() ?? SeedConfiguration.Create());
builder.Services.AddSingleton(storage);
builder.Services.AddSingleton(configurationStore);
builder.Services.AddHostedService<SimulatorWorker>();

var app = builder.Build();
app.UseDefaultFiles();
app.UseStaticFiles();

app.MapGet("/api/config", (ConfigurationStore store) => Results.Ok(store.Current));

app.MapPut("/api/config", async (AppConfiguration config, ConfigurationStore store, AppStorage db) =>
{
    var errors = ConfigurationValidator.Validate(config);
    if (errors.Count > 0)
    {
        return Results.ValidationProblem(errors);
    }

    await db.SaveConfigurationAsync(config);
    store.Replace(config);
    return Results.Ok(config);
});

app.MapGet("/api/live", (ConfigurationStore store) =>
{
    var config = store.Current;
    var now = DateTimeOffset.UtcNow;
    var values = config.DisplayDevices.ToDictionary(
        device => device.Id,
        device => Simulator.ReadValue(device.Name, device.Address, device.DataType, now));
    var plcStatuses = config.Plcs.Select(plc => new
    {
        plc.Id,
        plc.Name,
        plc.IpAddress,
        Status = "シミュレーター稼働中",
        ActiveRanges = plc.ReadRanges.Count,
        LastUpdated = now
    });

    return Results.Ok(new { SimulatorMode = true, UpdatedAt = now, PlcStatuses = plcStatuses, Values = values });
});

app.MapGet("/api/history", async (int? limit, AppStorage db) =>
    Results.Ok(await db.LoadHistoryAsync(Math.Clamp(limit ?? 1000, 1, 5000))));

app.MapFallbackToFile("index.html");
app.Run();

public partial class Program { }

static class JsonDefaults
{
    public static readonly JsonSerializerOptions Options = new(JsonSerializerDefaults.Web);
}

sealed class AppConfiguration
{
    public List<PlcConfiguration> Plcs { get; set; } = [];
    public List<DisplayDevice> DisplayDevices { get; set; } = [];
    public List<GraphSeries> GraphSeries { get; set; } = [];
    public GraphOptions Graph { get; set; } = new();
}

sealed class PlcConfiguration
{
    public string Id { get; set; } = Guid.NewGuid().ToString("N");
    public string Name { get; set; } = "";
    public string IpAddress { get; set; } = "127.0.0.1";
    public List<ReadRange> ReadRanges { get; set; } = [];
}

sealed class ReadRange
{
    public string DeviceType { get; set; } = "D";
    public string StartAddress { get; set; } = "";
    public int WordCount { get; set; }
}

sealed class DisplayDevice
{
    public string Id { get; set; } = Guid.NewGuid().ToString("N");
    public string Name { get; set; } = "";
    public string PlcId { get; set; } = "";
    public string Address { get; set; } = "";
    public string DataType { get; set; } = "INT16";
    public string Format { get; set; } = "decimal";
    public int Precision { get; set; }
    public double Scale { get; set; } = 1;
    public string Unit { get; set; } = "";
}

sealed class GraphSeries
{
    public string Id { get; set; } = Guid.NewGuid().ToString("N");
    public string Name { get; set; } = "";
    public string PlcId { get; set; } = "";
    public string Address { get; set; } = "";
    public string DataType { get; set; } = "INT16";
    public int Precision { get; set; }
    public double Scale { get; set; } = 1;
    public string Unit { get; set; } = "";
    public string Color { get; set; } = "#1e88e5";
}

sealed class GraphOptions
{
    public int IntervalMs { get; set; } = 100;
    public int DisplayCount { get; set; } = 1000;
}

sealed class ConfigurationStore(AppConfiguration initial)
{
    private AppConfiguration _current = initial;
    public AppConfiguration Current => Volatile.Read(ref _current);
    public void Replace(AppConfiguration config) => Volatile.Write(ref _current, config);
}

sealed class AppStorage(string databasePath)
{
    private string ConnectionString => new SqliteConnectionStringBuilder { DataSource = databasePath }.ToString();

    public async Task InitializeAsync()
    {
        await using var connection = new SqliteConnection(ConnectionString);
        await connection.OpenAsync();
        await using var command = connection.CreateCommand();
        command.CommandText = """
            CREATE TABLE IF NOT EXISTS Configuration (
                Id INTEGER PRIMARY KEY CHECK (Id = 1),
                Json TEXT NOT NULL
            );
            CREATE TABLE IF NOT EXISTS Samples (
                Id INTEGER PRIMARY KEY AUTOINCREMENT,
                Timestamp TEXT NOT NULL,
                ValuesJson TEXT NOT NULL
            );
            CREATE INDEX IF NOT EXISTS IX_Samples_Timestamp ON Samples(Timestamp);
            """;
        await command.ExecuteNonQueryAsync();

        var existing = await LoadConfigurationAsync();
        if (existing is null)
        {
            await SaveConfigurationAsync(SeedConfiguration.Create());
        }
    }

    public async Task<AppConfiguration?> LoadConfigurationAsync()
    {
        await using var connection = new SqliteConnection(ConnectionString);
        await connection.OpenAsync();
        await using var command = connection.CreateCommand();
        command.CommandText = "SELECT Json FROM Configuration WHERE Id = 1";
        var json = await command.ExecuteScalarAsync() as string;
        return json is null ? null : JsonSerializer.Deserialize<AppConfiguration>(json, JsonDefaults.Options);
    }

    public async Task SaveConfigurationAsync(AppConfiguration config)
    {
        await using var connection = new SqliteConnection(ConnectionString);
        await connection.OpenAsync();
        await using var command = connection.CreateCommand();
        command.CommandText = """
            INSERT INTO Configuration (Id, Json) VALUES (1, $json)
            ON CONFLICT(Id) DO UPDATE SET Json = excluded.Json
            """;
        command.Parameters.AddWithValue("$json", JsonSerializer.Serialize(config, JsonDefaults.Options));
        await command.ExecuteNonQueryAsync();
    }

    public async Task SaveSampleAsync(DateTimeOffset timestamp, Dictionary<string, double> values)
    {
        await using var connection = new SqliteConnection(ConnectionString);
        await connection.OpenAsync();
        await using var command = connection.CreateCommand();
        command.CommandText = """
            INSERT INTO Samples (Timestamp, ValuesJson) VALUES ($timestamp, $values);
            DELETE FROM Samples WHERE Id <= (
                SELECT Id FROM Samples ORDER BY Id DESC LIMIT 1 OFFSET 5000
            );
            """;
        command.Parameters.AddWithValue("$timestamp", timestamp.ToString("O", CultureInfo.InvariantCulture));
        command.Parameters.AddWithValue("$values", JsonSerializer.Serialize(values, JsonDefaults.Options));
        await command.ExecuteNonQueryAsync();
    }

    public async Task<List<HistoryPoint>> LoadHistoryAsync(int limit)
    {
        var points = new List<HistoryPoint>();
        await using var connection = new SqliteConnection(ConnectionString);
        await connection.OpenAsync();
        await using var command = connection.CreateCommand();
        command.CommandText = """
            SELECT Timestamp, ValuesJson FROM (
                SELECT Id, Timestamp, ValuesJson FROM Samples ORDER BY Id DESC LIMIT $limit
            ) ORDER BY Id
            """;
        command.Parameters.AddWithValue("$limit", limit);
        await using var reader = await command.ExecuteReaderAsync();
        while (await reader.ReadAsync())
        {
            var timestamp = DateTimeOffset.Parse(reader.GetString(0), CultureInfo.InvariantCulture, DateTimeStyles.RoundtripKind);
            var values = JsonSerializer.Deserialize<Dictionary<string, double>>(reader.GetString(1), JsonDefaults.Options) ?? [];
            points.Add(new HistoryPoint(timestamp, values));
        }

        return points;
    }
}

sealed record HistoryPoint(DateTimeOffset Timestamp, Dictionary<string, double> Values);

sealed class SimulatorWorker(ConfigurationStore configurationStore, AppStorage storage, ILogger<SimulatorWorker> logger)
    : BackgroundService
{
    protected override async Task ExecuteAsync(CancellationToken stoppingToken)
    {
        while (!stoppingToken.IsCancellationRequested)
        {
            var config = configurationStore.Current;
            await Task.Delay(config.Graph.IntervalMs, stoppingToken);
            var now = DateTimeOffset.UtcNow;
            var values = config.GraphSeries.ToDictionary(
                series => series.Id,
                series => Simulator.NumericValue(series.Name, series.Address, series.DataType, now) * series.Scale);
            if (values.Count == 0)
            {
                continue;
            }

            try
            {
                await storage.SaveSampleAsync(now, values);
            }
            catch (Exception exception)
            {
                logger.LogError(exception, "グラフのサンプルをSQLiteに保存できませんでした。");
                throw;
            }
        }
    }
}

static class Simulator
{
    public static object ReadValue(string name, string address, string dataType, DateTimeOffset now)
    {
        if (dataType == "BIT")
        {
            return NumericValue(name, address, dataType, now) >= 1;
        }
        if (dataType == "STRING8")
        {
            var number = Math.Abs((int)NumericValue(name, address, "UINT16", now)) % 10000;
            return $"SIM-{number:0000}";
        }
        return NumericValue(name, address, dataType, now);
    }

    public static double NumericValue(string name, string address, string dataType, DateTimeOffset now)
    {
        var seconds = now.ToUnixTimeMilliseconds() / 1000d;
        var phase = seconds / 8 + Math.Abs(StringComparer.Ordinal.GetHashCode(address) % 628) / 100d;
        var normalizedName = name.ToLowerInvariant();
        if (dataType == "BIT")
        {
            return Math.Sin(seconds / 4 + phase) > 0 ? 1 : 0;
        }
        if (normalizedName.Contains("temp", StringComparison.Ordinal) || name.Contains("温度", StringComparison.Ordinal))
        {
            return 182 + Math.Sin(phase) * 8;
        }
        if (normalizedName.Contains("rpm", StringComparison.Ordinal) || name.Contains("回転", StringComparison.Ordinal))
        {
            return Math.Round(1200 + Math.Sin(phase * 0.7) * 180);
        }
        if (normalizedName.Contains("pressure", StringComparison.Ordinal) || name.Contains("圧", StringComparison.Ordinal))
        {
            return 45 + Math.Sin(phase * 1.3) * 12;
        }
        if (normalizedName.Contains("count", StringComparison.Ordinal) || name.Contains("数", StringComparison.Ordinal))
        {
            return 12000 + Math.Floor(seconds / 10) % 10000;
        }
        return 500 + Math.Sin(phase) * 100;
    }
}

static class SeedConfiguration
{
    public static AppConfiguration Create()
    {
        var plc = new PlcConfiguration
        {
            Name = "PLC-01",
            IpAddress = "127.0.0.1",
            ReadRanges = [new ReadRange { DeviceType = "D", StartAddress = "D1000", WordCount = 32 }]
        };
        var devices = new List<DisplayDevice>
        {
            new() { Name = "炉内温度", PlcId = plc.Id, Address = "D1000", DataType = "FLOAT32", Precision = 1, Unit = "℃" },
            new() { Name = "主軸回転数", PlcId = plc.Id, Address = "D1002", DataType = "INT16", Format = "grouped", Unit = "rpm" },
            new() { Name = "圧力", PlcId = plc.Id, Address = "D1004", DataType = "INT16", Precision = 2, Scale = 0.01, Unit = "MPa" },
            new() { Name = "運転中", PlcId = plc.Id, Address = "D1021.0", DataType = "BIT", Format = "lamp" }
        };
        var graph = devices.Take(3).Select((device, index) => new GraphSeries
        {
            Name = device.Name,
            PlcId = device.PlcId,
            Address = device.Address,
            DataType = device.DataType,
            Precision = device.Precision,
            Scale = device.Scale,
            Unit = device.Unit,
            Color = new[] { "#1e88e5", "#f57c00", "#43a047" }[index]
        }).ToList();
        graph.Add(new GraphSeries
        {
            Name = "運転中",
            PlcId = plc.Id,
            Address = "D1021.0",
            DataType = "BIT",
            Color = "#8e24aa"
        });

        return new AppConfiguration { Plcs = [plc], DisplayDevices = devices, GraphSeries = graph };
    }
}

static class ConfigurationValidator
{
    private static readonly HashSet<string> NumericTypes = ["INT16", "UINT16", "INT32", "UINT32", "FLOAT32"];
    private static readonly HashSet<string> IntegerTypes = ["INT16", "UINT16", "INT32", "UINT32"];
    private static readonly HashSet<string> DisplayTypes = ["INT16", "UINT16", "INT32", "UINT32", "FLOAT32", "BIT", "STRING8"];
    private static readonly HashSet<string> Formats = ["decimal", "grouped", "hex", "lamp", "string"];

    public static Dictionary<string, string[]> Validate(AppConfiguration config)
    {
        var errors = new Dictionary<string, List<string>>();
        void Add(string key, string message)
        {
            if (!errors.TryGetValue(key, out var messages))
            {
                messages = [];
                errors[key] = messages;
            }
            messages.Add(message);
        }

        if (config.Graph is null || config.Plcs is null || config.DisplayDevices is null || config.GraphSeries is null)
        {
            Add("configuration", "設定データの形式を確認してください。");
            return errors.ToDictionary(pair => pair.Key, pair => pair.Value.ToArray());
        }
        if (config.Graph.IntervalMs is < 100 or > 60000)
        {
            Add("graph.intervalMs", "収集周期は100〜60000 msで指定してください。");
        }
        if (config.Graph.DisplayCount is < 1 or > 5000)
        {
            Add("graph.displayCount", "表示数は1〜5000周期で指定してください。");
        }

        var plcIds = new HashSet<string>(StringComparer.Ordinal);
        foreach (var plc in config.Plcs)
        {
            if (string.IsNullOrWhiteSpace(plc.Id) || !plcIds.Add(plc.Id))
            {
                Add("plcs", "PLC IDは空欄にできず、重複できません。");
            }
            if (string.IsNullOrWhiteSpace(plc.Name))
            {
                Add("plcs", "PLC名を入力してください。");
            }
            if (!IPAddress.TryParse(plc.IpAddress, out _))
            {
                Add("plcs", $"{plc.Name}: IPアドレスを確認してください。");
            }
            if (plc.ReadRanges is null)
            {
                Add("plcs", $"{plc.Name}: 読取範囲の設定を確認してください。");
                continue;
            }
            if (plc.ReadRanges.Count > 8)
            {
                Add("plcs", $"{plc.Name}: 読取範囲は最大8枠です。");
            }

            foreach (var range in plc.ReadRanges)
            {
                if (!AddressParser.TryParse(range.StartAddress, out var prefix, out var start, out var bit)
                    || bit.HasValue || prefix != range.DeviceType)
                {
                    Add("plcs", $"{plc.Name}: 読取範囲のアドレスが不正です。");
                    continue;
                }
                if (range.WordCount is < 1 or > 500)
                {
                    Add("plcs", $"{plc.Name}: 1枠のワード数は1〜500です。");
                }
                if (start + (long)range.WordCount - 1 > AddressParser.MaximumAddress(prefix))
                {
                    Add("plcs", $"{plc.Name}: 読取範囲の終了アドレスが上限を超えています。");
                }
            }
        }

        ValidateDevices(config, Add);
        ValidateSeries(config, Add);
        return errors.ToDictionary(pair => pair.Key, pair => pair.Value.ToArray());
    }

    private static void ValidateDevices(AppConfiguration config, Action<string, string> add)
    {
        var displayIds = new HashSet<string>(StringComparer.Ordinal);
        foreach (var device in config.DisplayDevices)
        {
            var key = $"displayDevices.{device.Id}";
            if (string.IsNullOrWhiteSpace(device.Id) || !displayIds.Add(device.Id))
            {
                add("displayDevices", "表示デバイスIDは空欄にできず、重複できません。");
            }
            if (string.IsNullOrWhiteSpace(device.Name))
            {
                add(key, "表示名を入力してください。");
            }
            if (!DisplayTypes.Contains(device.DataType))
            {
                add(key, "未対応のデータ型です。");
                continue;
            }
            if (!Formats.Contains(device.Format))
            {
                add(key, "未対応の表示形式です。");
            }
            if (!double.IsFinite(device.Scale) || device.Scale <= 0)
            {
                add(key, "倍率は0より大きい数値で指定してください。");
            }
            if (device.Precision is < 0 or > 6)
            {
                add(key, "小数桁は0〜6で指定してください。");
            }
            if (device.DataType == "BIT" && device.Format != "lamp")
            {
                add(key, "BIT型はON/OFFランプ形式を指定してください。");
            }
            if (device.DataType == "STRING8" && device.Format != "string")
            {
                add(key, "STRING8型は文字列形式を指定してください。");
            }
            if (device.Format == "hex" && !IntegerTypes.Contains(device.DataType))
            {
                add(key, "16進数形式は数値型のみ使用できます。");
            }

            ValidateAddressCoverage(config, device.PlcId, device.Address, WordWidth(device.DataType), device.DataType == "BIT", key, add);
        }
    }

    private static void ValidateSeries(AppConfiguration config, Action<string, string> add)
    {
        var seriesIds = new HashSet<string>(StringComparer.Ordinal);
        foreach (var series in config.GraphSeries)
        {
            var key = $"graphSeries.{series.Id}";
            if (string.IsNullOrWhiteSpace(series.Id) || !seriesIds.Add(series.Id))
            {
                add("graphSeries", "グラフ系列IDは空欄にできず、重複できません。");
            }
            if (string.IsNullOrWhiteSpace(series.Name))
            {
                add(key, "系列名を入力してください。");
            }
            if (!NumericTypes.Contains(series.DataType) && series.DataType != "BIT")
            {
                add(key, "グラフで使用できるデータ型は数値型またはBIT型です。");
            }
            if (!double.IsFinite(series.Scale) || series.Scale <= 0)
            {
                add(key, "倍率は0より大きい数値で指定してください。");
            }
            if (series.Precision is < 0 or > 6)
            {
                add(key, "小数桁は0〜6で指定してください。");
            }
            if (string.IsNullOrEmpty(series.Color) || series.Color.Length != 7 || series.Color[0] != '#' || !series.Color.Skip(1).All(Uri.IsHexDigit))
            {
                add(key, "線色は#RRGGBB形式で指定してください。");
            }

            ValidateAddressCoverage(config, series.PlcId, series.Address, WordWidth(series.DataType), series.DataType == "BIT", key, add);
        }
    }

    private static void ValidateAddressCoverage(
        AppConfiguration config,
        string plcId,
        string address,
        int words,
        bool isBit,
        string key,
        Action<string, string> add)
    {
        var plc = config.Plcs.FirstOrDefault(item => item.Id == plcId);
        if (plc is null)
        {
            add(key, "登録済みのPLCを選択してください。");
            return;
        }
        if (!AddressParser.TryParse(address, out var prefix, out var start, out var bit)
            || (isBit ? !bit.HasValue : bit.HasValue))
        {
            add(key, "デバイスアドレスが不正です。");
            return;
        }

        var covered = plc.ReadRanges.Any(range =>
            range.DeviceType == prefix
            && AddressParser.TryParse(range.StartAddress, out var rangePrefix, out var rangeStart, out var rangeBit)
            && rangePrefix == prefix
            && !rangeBit.HasValue
            && start >= rangeStart
            && start + words - 1 <= rangeStart + range.WordCount - 1);
        if (!covered)
        {
            add(key, "デバイスがPLCの読取範囲外です。必要な全ワードを読取範囲に含めてください。");
        }
    }

    private static int WordWidth(string dataType) => dataType switch
    {
        "INT32" or "UINT32" or "FLOAT32" => 2,
        "STRING8" => 8,
        _ => 1
    };
}

static class AddressParser
{
    public static bool TryParse(string? address, out string prefix, out int word, out int? bit)
    {
        prefix = "";
        word = 0;
        bit = null;
        if (string.IsNullOrWhiteSpace(address))
        {
            return false;
        }

        var value = address.Trim().ToUpperInvariant();
        var parts = value.Split('.', 2);
        var addressPart = parts[0];
        if (parts.Length == 2)
        {
            if (!int.TryParse(parts[1], NumberStyles.None, CultureInfo.InvariantCulture, out var parsedBit)
                || parsedBit is < 0 or > 15)
            {
                return false;
            }
            bit = parsedBit;
        }

        if (addressPart.Length < 2)
        {
            return false;
        }
        prefix = addressPart[..1];
        if (prefix is not ("D" or "W"))
        {
            return false;
        }
        var digits = addressPart[1..];
        var style = prefix == "D" ? NumberStyles.None : NumberStyles.AllowHexSpecifier;
        return int.TryParse(digits, style, CultureInfo.InvariantCulture, out word)
            && word >= 0
            && word <= MaximumAddress(prefix);
    }

    public static int MaximumAddress(string prefix) => prefix == "W" ? 0xFFFF : 999999;
}
