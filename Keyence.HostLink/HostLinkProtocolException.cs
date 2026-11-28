namespace Keyence.HostLink;

public sealed class HostLinkProtocolException : IOException
{
    public HostLinkProtocolException(string message) : base(message) { }
}

public sealed class HostLinkPlcException : IOException
{
    public string ErrorCode { get; }

    public HostLinkPlcException(string errorCode) : base(errorCode switch
    {
        "E0" => "KEYENCE E0: invalid device number.",
        "E1" => "KEYENCE E1: invalid command.",
        "E4" => "KEYENCE E4: writing is prohibited.",
        _ => $"KEYENCE PLC error: {errorCode}."
    })
    {
        ErrorCode = errorCode;
    }
}
