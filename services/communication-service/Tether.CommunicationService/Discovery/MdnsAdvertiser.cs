using System;
using Tether.Shared.Discovery;
using Tether.Shared.Logging;

namespace Tether.CommunicationService.Discovery;

public sealed class MdnsAdvertiser : IDisposable
{
    public const string ServiceBaseName = MdnsServiceAdvertiser.ServiceBaseName;
    public const string InstanceName = "TetherWindows";

    private readonly MdnsServiceAdvertiser _inner;

    public MdnsAdvertiser(ITetherLogger logger) =>
        _inner = new MdnsServiceAdvertiser(logger, InstanceName, "windows");

    public void Start(int port, string id, string name, string caps, bool pqc, int? ftPort = null) =>
        _inner.Start(port, id, name, caps, pqc, ftPort);

    public void Stop() => _inner.Stop();
    public void Dispose() => _inner.Dispose();
}
