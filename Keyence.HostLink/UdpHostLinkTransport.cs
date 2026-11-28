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
        if (plcAddress is null) throw new ArgumentNullException(nameof(plcAddress));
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

    public async Task<byte[]> ExchangeAsync(byte[] command, CancellationToken cancellationToken = default)
    {
        if (command is null || command.Length == 0 || command.Length > HostLinkCodec.MaximumResponseBytes
            || command[command.Length - 1] != (byte)'\r')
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
                await WithCancellation(udp.SendAsync(command, command.Length), linkedSource.Token).ConfigureAwait(false);
                var response = await WithCancellation(udp.ReceiveAsync(), linkedSource.Token).ConfigureAwait(false);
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

    // .NET Framework / netstandard2.0 UdpClient has no cancellable APIs; the pending
    // operation is abandoned here and aborted when the socket is disposed.
    private static async Task<T> WithCancellation<T>(Task<T> task, CancellationToken cancellationToken)
    {
        var cancelled = new TaskCompletionSource<bool>(TaskCreationOptions.RunContinuationsAsynchronously);
        using (cancellationToken.Register(() => cancelled.TrySetResult(true)))
        {
            if (await Task.WhenAny(task, cancelled.Task).ConfigureAwait(false) != task)
            {
                _ = task.ContinueWith(t => _ = t.Exception, TaskContinuationOptions.OnlyOnFaulted | TaskContinuationOptions.ExecuteSynchronously);
                throw new OperationCanceledException(cancellationToken);
            }
        }
        return await task.ConfigureAwait(false);
    }
}
