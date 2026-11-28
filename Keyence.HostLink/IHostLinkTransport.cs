namespace Keyence.HostLink;

public interface IHostLinkTransport
{
    Task<byte[]> ExchangeAsync(byte[] command, CancellationToken cancellationToken = default);
}
