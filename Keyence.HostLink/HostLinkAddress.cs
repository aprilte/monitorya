using System.Globalization;
using System.Text.RegularExpressions;

namespace Keyence.HostLink;

public sealed class HostLinkAddress
{
    private sealed class DeviceDefinition
    {
        public DeviceDefinition(int maximum, bool hexadecimal = false, bool relay = false, bool channelNumber = false)
        {
            Maximum = maximum;
            Hexadecimal = hexadecimal;
            Relay = relay;
            ChannelNumber = channelNumber;
        }

        public int Maximum { get; }
        public bool Hexadecimal { get; }
        public bool Relay { get; }
        public bool ChannelNumber { get; }
    }

    // These are the largest ranges in the supplied manual, not a claim of support on every CPU.
    private static readonly IReadOnlyDictionary<string, DeviceDefinition> Devices =
        new Dictionary<string, DeviceDefinition>(StringComparer.Ordinal)
        {
            ["DM"] = new(65534),
            ["EM"] = new(65534),
            ["FM"] = new(32767),
            ["ZF"] = new(524287),
            ["W"] = new(0x7FFF, hexadecimal: true),
            ["TM"] = new(511),
            ["CM"] = new(7599),
            ["VM"] = new(589823),
            ["R"] = new(199915, relay: true, channelNumber: true),
            ["MR"] = new(399915, relay: true, channelNumber: true),
            ["LR"] = new(99915, relay: true, channelNumber: true),
            ["CR"] = new(8915, relay: true, channelNumber: true),
            ["B"] = new(0x7FFF, hexadecimal: true, relay: true),
            ["VB"] = new(0xF9FF, hexadecimal: true, relay: true)
        };
    private static readonly Regex AddressPattern = new(
        @"\A(DM|EM|FM|ZF|TM|CM|VM|MR|LR|CR|VB|R|B|W)([0-9A-F]+)\z",
        RegexOptions.CultureInvariant);

    private readonly DeviceDefinition _definition;
    public string Device { get; }
    public int Number { get; }
    public bool IsRelay => _definition.Relay;

    private HostLinkAddress(string device, int number, DeviceDefinition definition)
    {
        Device = device;
        Number = number;
        _definition = definition;
    }

    public static HostLinkAddress Parse(string address)
    {
        if (address is null) throw new ArgumentNullException(nameof(address));
        var match = AddressPattern.Match(address.ToUpperInvariant());
        if (!match.Success)
        {
            throw new ArgumentException("Use a supported KEYENCE memory or relay address without a suffix, e.g. DM200 or W01FF.", nameof(address));
        }

        var device = match.Groups[1].Value;
        var definition = Devices[device];
        var digits = match.Groups[2].Value;
        var style = definition.Hexadecimal ? NumberStyles.AllowHexSpecifier : NumberStyles.None;
        if (!int.TryParse(digits, style, CultureInfo.InvariantCulture, out var number)
            || number < 0 || number > definition.Maximum
            || (definition.ChannelNumber && number % 100 > 15))
        {
            throw new ArgumentOutOfRangeException(nameof(address), "Device number is invalid or exceeds the manual's address range.");
        }

        return new HostLinkAddress(device, number, definition);
    }

    internal void ValidateRange(int count, HostLinkDataFormat format)
    {
        var start = LinearNumber(Number);
        var itemWidth = format is HostLinkDataFormat.UInt32 or HostLinkDataFormat.Int32 ? 2 : 1;
        if (IsRelay && format != HostLinkDataFormat.Bit)
        {
            itemWidth *= 16;
        }
        var end = start + (long)count * itemWidth - 1;
        if (end > LinearNumber(_definition.Maximum))
        {
            throw new ArgumentOutOfRangeException(nameof(count), "The entire device range must be inside the manual's address range.");
        }
    }

    private int LinearNumber(int number) =>
        _definition.ChannelNumber ? number / 100 * 16 + number % 100 : number;

    public override string ToString() =>
        Device + Number.ToString(_definition.Hexadecimal ? "X" : "D", CultureInfo.InvariantCulture);
}
