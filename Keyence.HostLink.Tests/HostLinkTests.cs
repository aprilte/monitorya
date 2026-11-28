using System.Net;
using System.Net.Sockets;
using System.Text;
using Keyence.HostLink;
using Xunit;

namespace Keyence.HostLink.Tests;

public sealed class HostLinkTests
{
    [Fact]
    public void RdsMatchesManualSignedExample()
    {
        Assert.Equal("RDS DM200.S 3\r", Text(HostLinkCodec.CreateRds("DM200", 3, HostLinkDataFormat.Int16)));
        Assert.Equal(new long[] { 15025, -25400, 0 },
            HostLinkCodec.ParseRds(Bytes("+15025 -25400 +00000\r\n"), 3, HostLinkDataFormat.Int16));
    }

    [Fact]
    public void RelayCommandsMatchManualExamples()
    {
        Assert.Equal("RDS R100 4\r", Text(HostLinkCodec.CreateRds("R100", 4, HostLinkDataFormat.Bit)));
        Assert.Equal(new long[] { 1, 0, 1, 0 }, HostLinkCodec.ParseRds(Bytes("1 0 1 0\r\n"), 4, HostLinkDataFormat.Bit));
        Assert.Equal("WRS R100 4 1 0 1 0\r", Text(HostLinkCodec.CreateWrs("R100", [1, 0, 1, 0], HostLinkDataFormat.Bit)));
        HostLinkCodec.ParseWrs(Bytes("OK\r\n"));
    }

    [Fact]
    public void WrsEncodesSignedAndHexValuesWithoutCultureDependence()
    {
        Assert.Equal("WRS DM200.S 3 +15025 -25400 +00200\r",
            Text(HostLinkCodec.CreateWrs("DM200", [15025, -25400, 200], HostLinkDataFormat.Int16)));
        Assert.Equal("WRS W100.H 2 0000 FFFF\r",
            Text(HostLinkCodec.CreateWrs("w0100", [0, 65535], HostLinkDataFormat.Hex16)));
        Assert.Equal("WRS DM0.L 2 -2147483648 +2147483647\r",
            Text(HostLinkCodec.CreateWrs("DM0", [int.MinValue, int.MaxValue], HostLinkDataFormat.Int32)));
    }

    [Theory]
    [InlineData(HostLinkDataFormat.UInt16, "00000 65535\r\n", 0L, 65535L)]
    [InlineData(HostLinkDataFormat.Int16, "-32768 +32767\r\n", -32768L, 32767L)]
    [InlineData(HostLinkDataFormat.UInt32, "0000000000 4294967295\r\n", 0L, 4294967295L)]
    [InlineData(HostLinkDataFormat.Int32, "-2147483648 +2147483647\r\n", -2147483648L, 2147483647L)]
    [InlineData(HostLinkDataFormat.Hex16, "0000 FFFF\r\n", 0L, 65535L)]
    public void ParsesFormatBoundaries(HostLinkDataFormat format, string response, long first, long second) =>
        Assert.Equal(new[] { first, second }, HostLinkCodec.ParseRds(Bytes(response), 2, format));

    [Theory]
    [InlineData("E0\r\n", "E0")]
    [InlineData("E1\r\n", "E1")]
    [InlineData("E4\r\n", "E4")]
    public void PropagatesPlcErrorsForBothCommands(string response, string code)
    {
        Assert.Equal(code, Assert.Throws<HostLinkPlcException>(() => HostLinkCodec.ParseRds(Bytes(response), 1)).ErrorCode);
        Assert.Equal(code, Assert.Throws<HostLinkPlcException>(() => HostLinkCodec.ParseWrs(Bytes(response))).ErrorCode);
    }

    [Theory]
    [InlineData("00001\r")]
    [InlineData("00001\n")]
    [InlineData("00001 00002\r\n")]
    [InlineData(" 00001\r\n")]
    [InlineData("00001 \r\n")]
    [InlineData("00001\r\nOK\r\n")]
    [InlineData("99999\r\n")]
    [InlineData("OK\r\n")]
    [InlineData("1\r\n")]
    public void RejectsMalformedRdsFrames(string response) =>
        Assert.Throws<HostLinkProtocolException>(() => HostLinkCodec.ParseRds(Bytes(response), 1));

    [Fact]
    public void RejectsInvalidRequestsBeforeSending()
    {
        Assert.Throws<ArgumentException>(() => HostLinkCodec.CreateRds("DM0\rWRS DM0 1 1", 1));
        Assert.Throws<ArgumentException>(() => HostLinkCodec.CreateRds("D1000", 1));
        Assert.Throws<ArgumentException>(() => HostLinkCodec.CreateRds("T0", 1));
        Assert.Throws<ArgumentException>(() => HostLinkCodec.CreateRds("DM0", 1, HostLinkDataFormat.Bit));
        Assert.Throws<ArgumentOutOfRangeException>(() => HostLinkCodec.CreateRds("R116", 1, HostLinkDataFormat.Bit));
        Assert.Throws<ArgumentOutOfRangeException>(() => HostLinkCodec.CreateRds("DM0", 0));
        Assert.Throws<ArgumentOutOfRangeException>(() => HostLinkCodec.CreateRds("DM0", 1001));
        Assert.Throws<ArgumentOutOfRangeException>(() => HostLinkCodec.CreateRds("DM0", 501, HostLinkDataFormat.UInt32));
        Assert.Throws<ArgumentOutOfRangeException>(() => HostLinkCodec.CreateRds("DM65534", 1, HostLinkDataFormat.UInt32));
        Assert.Throws<ArgumentOutOfRangeException>(() => HostLinkCodec.CreateRds("W7FFF", 2));
        Assert.Throws<ArgumentOutOfRangeException>(() => HostLinkCodec.CreateWrs("DM0", [-1]));
        Assert.Throws<ArgumentOutOfRangeException>(() => HostLinkCodec.CreateWrs("DM0", [65536]));
        Assert.Throws<ArgumentOutOfRangeException>(() => HostLinkCodec.CreateWrs("DM0", [32768], HostLinkDataFormat.Int16));
        Assert.Throws<ArgumentOutOfRangeException>(() => HostLinkCodec.CreateWrs("R0", [2], HostLinkDataFormat.Bit));
    }

    [Fact]
    public void CountsPackedRelayWordsAndCrossesChannelBoundaries()
    {
        Assert.Equal("RDS R199915 1\r", Text(HostLinkCodec.CreateRds("R199915", 1, HostLinkDataFormat.Bit)));
        Assert.Throws<ArgumentOutOfRangeException>(() => HostLinkCodec.CreateRds("R199915", 1));
        Assert.Equal("RDS R115.U 2\r", Text(HostLinkCodec.CreateRds("R115", 2)));
        Assert.Equal("RDS DM0.U 1000\r", Text(HostLinkCodec.CreateRds("DM0", 1000)));
        Assert.Equal("RDS DM0.D 500\r", Text(HostLinkCodec.CreateRds("DM0", 500, HostLinkDataFormat.UInt32)));
    }

    [Fact]
    public async Task UdpClientExchangesRdsAndWrsWithLoopbackPeer()
    {
        using var server = new UdpClient(new IPEndPoint(IPAddress.Loopback, 0));
        var endpoint = (IPEndPoint)server.Client.LocalEndPoint!;
        using var testTimeout = new CancellationTokenSource(TimeSpan.FromSeconds(10));
        var peer = Task.Run(async () =>
        {
            var read = await Receive(server, testTimeout.Token);
            Assert.Equal("RDS DM200.S 3\r", Text(read.Buffer));
            await Send(server, "+15025 -25400 +00000\r\n", read.RemoteEndPoint);
            var write = await Receive(server, testTimeout.Token);
            Assert.Equal("WRS DM200.S 2 -32768 +32767\r", Text(write.Buffer));
            await Send(server, "OK\r\n", write.RemoteEndPoint);
        });
        var client = new KeyenceHostLinkClient(new UdpHostLinkTransport(endpoint.Address, endpoint.Port));
        Assert.Equal(new long[] { 15025, -25400, 0 }, await client.ReadAsync("DM200", 3, HostLinkDataFormat.Int16, testTimeout.Token));
        await client.WriteAsync("DM200", [-32768, 32767], HostLinkDataFormat.Int16, testTimeout.Token);
        await peer;
    }

    [Fact]
    public async Task TimeoutDoesNotRetryWrsOrReuseItsLateReply()
    {
        using var server = new UdpClient(new IPEndPoint(IPAddress.Loopback, 0));
        var endpoint = (IPEndPoint)server.Client.LocalEndPoint!;
        using var testTimeout = new CancellationTokenSource(TimeSpan.FromSeconds(10));
        var transport = new UdpHostLinkTransport(endpoint.Address, endpoint.Port, TimeSpan.FromMilliseconds(200));
        var client = new KeyenceHostLinkClient(transport);
        var writeTask = client.WriteAsync("DM0", [1], cancellationToken: testTimeout.Token);
        var first = await Receive(server, testTimeout.Token);
        await Assert.ThrowsAsync<TimeoutException>(() => writeTask);

        var readTask = client.ReadAsync("DM0", 1, cancellationToken: testTimeout.Token);
        var second = await Receive(server, testTimeout.Token);
        Assert.StartsWith("RDS ", Text(second.Buffer));
        Assert.NotEqual(first.RemoteEndPoint, second.RemoteEndPoint);
        await Send(server, "OK\r\n", first.RemoteEndPoint);
        await Send(server, "00042\r\n", second.RemoteEndPoint);
        Assert.Equal(new long[] { 42 }, await readTask);
    }

    [Fact]
    public async Task CallerCancellationIsNotReportedAsTimeout()
    {
        using var server = new UdpClient(new IPEndPoint(IPAddress.Loopback, 0));
        var endpoint = (IPEndPoint)server.Client.LocalEndPoint!;
        var client = new KeyenceHostLinkClient(new UdpHostLinkTransport(endpoint.Address, endpoint.Port));
        using var cancellation = new CancellationTokenSource();
        var readTask = client.ReadAsync("DM0", 1, cancellationToken: cancellation.Token);
        cancellation.Cancel();
        await Assert.ThrowsAnyAsync<OperationCanceledException>(() => readTask);
    }

    [Fact]
    public async Task SharedTransportSerializesConcurrentRequests()
    {
        using var server = new UdpClient(new IPEndPoint(IPAddress.Loopback, 0));
        var endpoint = (IPEndPoint)server.Client.LocalEndPoint!;
        using var testTimeout = new CancellationTokenSource(TimeSpan.FromSeconds(10));
        var client = new KeyenceHostLinkClient(new UdpHostLinkTransport(endpoint.Address, endpoint.Port));
        var firstTask = client.ReadAsync("DM0", 1, cancellationToken: testTimeout.Token);
        var first = await Receive(server, testTimeout.Token);
        var secondTask = client.ReadAsync("DM1", 1, cancellationToken: testTimeout.Token);

        Assert.Equal("RDS DM0.U 1\r", Text(first.Buffer));
        Assert.False(secondTask.IsCompleted);
        Assert.Equal(0, server.Available);
        await Send(server, "00010\r\n", first.RemoteEndPoint);
        var second = await Receive(server, testTimeout.Token);
        Assert.Equal("RDS DM1.U 1\r", Text(second.Buffer));
        await Send(server, "00020\r\n", second.RemoteEndPoint);
        Assert.Equal(new long[] { 10 }, await firstTask);
        Assert.Equal(new long[] { 20 }, await secondTask);
    }

    [Fact]
    public async Task UdpIgnoresReplyFromAnotherEndpoint()
    {
        using var server = new UdpClient(new IPEndPoint(IPAddress.Loopback, 0));
        using var otherPeer = new UdpClient(new IPEndPoint(IPAddress.Loopback, 0));
        var endpoint = (IPEndPoint)server.Client.LocalEndPoint!;
        using var testTimeout = new CancellationTokenSource(TimeSpan.FromSeconds(10));
        var client = new KeyenceHostLinkClient(new UdpHostLinkTransport(endpoint.Address, endpoint.Port));
        var readTask = client.ReadAsync("DM0", 1, cancellationToken: testTimeout.Token);
        var request = await Receive(server, testTimeout.Token);
        await Send(otherPeer, "65535\r\n", request.RemoteEndPoint);
        await Send(server, "00042\r\n", request.RemoteEndPoint);
        Assert.Equal(new long[] { 42 }, await readTask);
    }

    [Fact]
    public async Task ClientDoesNotSwallowWrsFailure()
    {
        using var server = new UdpClient(new IPEndPoint(IPAddress.Loopback, 0));
        var endpoint = (IPEndPoint)server.Client.LocalEndPoint!;
        using var testTimeout = new CancellationTokenSource(TimeSpan.FromSeconds(10));
        var client = new KeyenceHostLinkClient(new UdpHostLinkTransport(endpoint.Address, endpoint.Port));
        var writeTask = client.WriteAsync("DM0", [1], cancellationToken: testTimeout.Token);
        var request = await Receive(server, testTimeout.Token);
        await Send(server, "E4\r\n", request.RemoteEndPoint);
        Assert.Equal("E4", (await Assert.ThrowsAsync<HostLinkPlcException>(() => writeTask)).ErrorCode);
    }

    private static async Task<UdpReceiveResult> Receive(UdpClient udp, CancellationToken cancellationToken)
    {
        var receive = udp.ReceiveAsync();
        var completed = await Task.WhenAny(receive, Task.Delay(Timeout.Infinite, cancellationToken));
        if (completed != receive) throw new TimeoutException("Test peer did not receive a datagram.");
        return await receive;
    }

    private static Task Send(UdpClient udp, string text, IPEndPoint endpoint)
    {
        var bytes = Bytes(text);
        return udp.SendAsync(bytes, bytes.Length, endpoint);
    }

    private static string Text(byte[] bytes) => Encoding.ASCII.GetString(bytes);
    private static byte[] Bytes(string text) => Encoding.ASCII.GetBytes(text);
}
