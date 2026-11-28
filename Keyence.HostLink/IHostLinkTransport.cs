namespace Keyence.HostLink;

public interface IHostLinkTransport
{
    Task<byte[]> ExchangeAsync(ReadOnlyMemory<byte> command, CancellationToken cancellationToken = default);
}
