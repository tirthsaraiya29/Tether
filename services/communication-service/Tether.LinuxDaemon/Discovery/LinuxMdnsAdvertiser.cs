using System;
using Tether.Shared.Discovery;
using Tether.Shared.Logging;

namespace Tether.LinuxDaemon.Discovery;

public sealed class LinuxMdnsAdvertiser : IDisposable
{
    public const string ServiceBaseName = MdnsServiceAdvertiser.ServiceBaseName;
    public const string InstanceName = "TetherLinux";

    private readonly MdnsServiceAdvertiser _inner;

    public LinuxMdnsAdvertiser(ITetherLogger logger) =>
        _inner = new MdnsServiceAdvertiser(logger, InstanceName, "linux");

    public void Start(int port, string id, string name, string caps, bool pqc, int? ftPort = null) =>
        _inner.Start(port, id, name, caps, pqc, ftPort);

    public void Stop() => _inner.Stop();
    public void Dispose() => _inner.Dispose();
}
