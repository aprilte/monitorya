using System.Globalization;
using System.Text;

namespace Keyence.HostLink;

public static class HostLinkCodec
{
    public const int MaximumResponseBytes = 12_000;

    public static byte[] CreateRds(string address, int count, HostLinkDataFormat format = HostLinkDataFormat.UInt16)
    {
        var device = ValidateRequest(address, count, format);
        return Encoding.ASCII.GetBytes($"RDS {device}{Suffix(format)} {count.ToString(CultureInfo.InvariantCulture)}\r");
    }

    public static byte[] CreateWrs(string address, IReadOnlyList<long> values, HostLinkDataFormat format = HostLinkDataFormat.UInt16)
    {
        if (values is null) throw new ArgumentNullException(nameof(values));
        var device = ValidateRequest(address, values.Count, format);
        var command = new StringBuilder($"WRS {device}{Suffix(format)} {values.Count.ToString(CultureInfo.InvariantCulture)}");
        foreach (var value in values)
        {
            if (!InRange(value, format))
            {
                throw new ArgumentOutOfRangeException(nameof(values), $"Value {value} is outside the {format} range.");
            }

            command.Append(' ');
            command.Append(format switch
            {
                HostLinkDataFormat.Hex16 => value.ToString("X4", CultureInfo.InvariantCulture),
                HostLinkDataFormat.Int16 => Signed(value, 5),
                HostLinkDataFormat.Int32 => Signed(value, 10),
                _ => value.ToString(CultureInfo.InvariantCulture)
            });
        }
        command.Append('\r');
        return Encoding.ASCII.GetBytes(command.ToString());
    }

    public static long[] ParseRds(byte[] response, int count, HostLinkDataFormat format = HostLinkDataFormat.UInt16)
    {
        ValidateCount(count, format);
        var text = ResponseBody(response);
        var fields = text.Split(' ');
        if (fields.Length != count)
        {
            throw new HostLinkProtocolException($"RDS returned {fields.Length} items; expected {count}.");
        }

        var values = new long[count];
        for (var index = 0; index < fields.Length; index++)
        {
            var field = fields[index];
            var signed = format is HostLinkDataFormat.Int16 or HostLinkDataFormat.Int32;
            var width = format switch
            {
                HostLinkDataFormat.Bit => 1,
                HostLinkDataFormat.UInt16 => 5,
                HostLinkDataFormat.Int16 => 6,
                HostLinkDataFormat.UInt32 => 10,
                HostLinkDataFormat.Int32 => 11,
                HostLinkDataFormat.Hex16 => 4,
                _ => throw new ArgumentOutOfRangeException(nameof(format))
            };
            var digits = signed && field.Length > 0 ? field.Substring(1) : field;
            var validDigits = format == HostLinkDataFormat.Hex16
                ? IsHexadecimal(digits)
                : IsDecimal(digits);
            var style = format == HostLinkDataFormat.Hex16 ? NumberStyles.AllowHexSpecifier
                : signed ? NumberStyles.AllowLeadingSign : NumberStyles.None;
            if (field.Length != width
                || (signed && field[0] is not ('+' or '-'))
                || !validDigits
                || !long.TryParse(field, style, CultureInfo.InvariantCulture, out var value)
                || !InRange(value, format))
            {
                throw new HostLinkProtocolException($"RDS item {index + 1} is not a valid {format} value.");
            }
            values[index] = value;
        }

        return values;
    }

    public static void ParseWrs(byte[] response)
    {
        var body = ResponseBody(response);
        if (body != "OK")
        {
            throw new HostLinkProtocolException("WRS acknowledgement must be OK followed by CRLF.");
        }
    }

    private static string ResponseBody(byte[] response)
    {
        if (response is null) throw new ArgumentNullException(nameof(response));
        var bodyLength = response.Length - 2;
        if (response.Length < 3 || response.Length > MaximumResponseBytes
            || response[bodyLength] != (byte)'\r' || response[bodyLength + 1] != (byte)'\n')
        {
            throw new HostLinkProtocolException("PLC response must be a bounded ASCII frame ending in CRLF.");
        }
        for (var index = 0; index < bodyLength; index++)
        {
            if (response[index] is < 0x20 or > 0x7E)
            {
                throw new HostLinkProtocolException("PLC response contains a non-ASCII or unexpected control byte.");
            }
        }
        var body = Encoding.ASCII.GetString(response, 0, bodyLength);
        if (body.Length == 2 && body[0] == 'E' && body[1] is >= '0' and <= '9')
        {
            throw new HostLinkPlcException(body);
        }
        return body;
    }

    private static HostLinkAddress ValidateRequest(string address, int count, HostLinkDataFormat format)
    {
        ValidateCount(count, format);
        var device = HostLinkAddress.Parse(address);
        if (format == HostLinkDataFormat.Bit && !device.IsRelay)
        {
            throw new ArgumentException("Bit format is available only for relay devices.", nameof(format));
        }
        device.ValidateRange(count, format);
        return device;
    }

    private static void ValidateCount(int count, HostLinkDataFormat format)
    {
        if (!Enum.IsDefined(typeof(HostLinkDataFormat), format))
        {
            throw new ArgumentOutOfRangeException(nameof(format));
        }
        var maximum = format is HostLinkDataFormat.UInt32 or HostLinkDataFormat.Int32 ? 500 : 1000;
        if (count < 1 || count > maximum)
        {
            throw new ArgumentOutOfRangeException(nameof(count), $"Item count must be 1..{maximum}; CPU-specific limits may be lower.");
        }
    }

    private static string Suffix(HostLinkDataFormat format) => format switch
    {
        HostLinkDataFormat.Bit => "",
        HostLinkDataFormat.UInt16 => ".U",
        HostLinkDataFormat.Int16 => ".S",
        HostLinkDataFormat.UInt32 => ".D",
        HostLinkDataFormat.Int32 => ".L",
        HostLinkDataFormat.Hex16 => ".H",
        _ => throw new ArgumentOutOfRangeException(nameof(format))
    };

    private static bool InRange(long value, HostLinkDataFormat format) => format switch
    {
        HostLinkDataFormat.Bit => value is 0 or 1,
        HostLinkDataFormat.UInt16 or HostLinkDataFormat.Hex16 => value is >= 0 and <= ushort.MaxValue,
        HostLinkDataFormat.Int16 => value is >= short.MinValue and <= short.MaxValue,
        HostLinkDataFormat.UInt32 => value is >= 0 and <= uint.MaxValue,
        HostLinkDataFormat.Int32 => value is >= int.MinValue and <= int.MaxValue,
        _ => false
    };

    private static string Signed(long value, int width) =>
        (value < 0 ? "-" : "+") + Math.Abs(value).ToString($"D{width}", CultureInfo.InvariantCulture);

    private static bool IsDecimal(string value)
    {
        if (value.Length == 0) return false;
        foreach (var character in value)
        {
            if (character is < '0' or > '9') return false;
        }
        return true;
    }

    private static bool IsHexadecimal(string value)
    {
        if (value.Length == 0) return false;
        foreach (var character in value)
        {
            if (character is not (>= '0' and <= '9' or >= 'A' and <= 'F')) return false;
        }
        return true;
    }
}
