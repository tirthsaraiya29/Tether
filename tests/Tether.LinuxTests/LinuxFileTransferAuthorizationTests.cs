using System.Net;
using Tether.LinuxDaemon.FileTransfer;
using Xunit;

namespace Tether.LinuxTests;

public sealed class LinuxFileTransferAuthorizationTests
{
    [Theory]
    [InlineData("127.0.0.1", true)]
    [InlineData("::1", true)]
    [InlineData("192.0.2.10", false)]
    [InlineData("2001:db8::10", false)]
    public void LocalUiBypass_RequiresAnExplicitLoopbackPeer(string address, bool expected)
    {
        Assert.Equal(expected, LinuxFileTransferServer.IsLoopbackLocalUiRequest(IPAddress.Parse(address)));
    }

    [Fact]
    public void LocalUiBypass_RejectsMissingRemoteAddress()
    {
        Assert.False(LinuxFileTransferServer.IsLoopbackLocalUiRequest(null));
    }
}
