namespace Keyence.HostLink;

public sealed class KeyenceHostLinkClient
{
    private readonly IHostLinkTransport _transport;

    public KeyenceHostLinkClient(IHostLinkTransport transport)
    {
        _transport = transport ?? throw new ArgumentNullException(nameof(transport));
    }

    public async Task<long[]> ReadAsync(
        string address, int count, HostLinkDataFormat format = HostLinkDataFormat.UInt16,
        CancellationToken cancellationToken = default)
    {
        var command = HostLinkCodec.CreateRds(address, count, format);
        var response = await _transport.ExchangeAsync(command, cancellationToken).ConfigureAwait(false);
        return HostLinkCodec.ParseRds(response, count, format);
    }

    public async Task WriteAsync(
        string address, IReadOnlyList<long> values, HostLinkDataFormat format = HostLinkDataFormat.UInt16,
        CancellationToken cancellationToken = default)
    {
        var command = HostLinkCodec.CreateWrs(address, values, format);
        var response = await _transport.ExchangeAsync(command, cancellationToken).ConfigureAwait(false);
        HostLinkCodec.ParseWrs(response);
    }
}
