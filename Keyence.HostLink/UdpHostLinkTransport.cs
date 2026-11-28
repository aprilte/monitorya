using System.Net;
using System.Net.Sockets;

namespace Keyence.HostLink;

public sealed class UdpHostLinkTransport : IHostLinkTransport
{
    public const int DefaultPort = 8501;
    private readonly IPEndPoint _endpoint;
    private readonly TimeSpan _timeout;
    private readonly SemaphoreSlim _exchangeLock = new(1, 1);

    public UdpHostLinkTransport(IPAddress plcAddress, int port = DefaultPort, TimeSpan? timeout = null)
    {
        ArgumentNullException.ThrowIfNull(plcAddress);
        if (port is < 1 or > 65535)
        {
            throw new ArgumentOutOfRangeException(nameof(port));
        }
        _timeout = timeout ?? TimeSpan.FromSeconds(2);
        if (_timeout <= TimeSpan.Zero || _timeout.TotalMilliseconds > int.MaxValue)
        {
            throw new ArgumentOutOfRangeException(nameof(timeout));
        }
        _endpoint = new IPEndPoint(plcAddress, port);
    }

    public async Task<byte[]> ExchangeAsync(ReadOnlyMemory<byte> command, CancellationToken cancellationToken = default)
    {
        if (command.IsEmpty || command.Length > HostLinkCodec.MaximumResponseBytes || command.Span[^1] != (byte)'\r')
        {
            throw new ArgumentException("A bounded host-link command terminated by CR is required.", nameof(command));
        }
        await _exchangeLock.WaitAsync(cancellationToken).ConfigureAwait(false);
        try
        {
            // RDS/WRS have no transaction ID. A new socket isolates late replies after a timeout.
            using var udp = new UdpClient(_endpoint.AddressFamily);
            udp.Connect(_endpoint);
            using var timeoutSource = new CancellationTokenSource(_timeout);
            using var linkedSource = CancellationTokenSource.CreateLinkedTokenSource(cancellationToken, timeoutSource.Token);
            try
            {
                await udp.SendAsync(command, linkedSource.Token).ConfigureAwait(false);
                var response = await udp.ReceiveAsync(linkedSource.Token).ConfigureAwait(false);
                if (response.Buffer.Length > HostLinkCodec.MaximumResponseBytes)
                {
                    throw new HostLinkProtocolException("UDP response exceeds the maximum host-link frame size.");
                }
                return response.Buffer;
            }
            catch (OperationCanceledException exception) when (!cancellationToken.IsCancellationRequested && timeoutSource.IsCancellationRequested)
            {
                throw new TimeoutException("No KEYENCE response arrived before the timeout. A WRS operation may already have been applied; it is not retried.", exception);
            }
        }
        finally
        {
            _exchangeLock.Release();
        }
    }
}
