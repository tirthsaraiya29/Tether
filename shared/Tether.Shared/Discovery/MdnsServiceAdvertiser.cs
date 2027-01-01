using System;
using System.Linq;
using Makaretu.Dns;
using Tether.Shared.Logging;
using Tether.Shared.Protocol;

namespace Tether.Shared.Discovery;

public sealed class MdnsServiceAdvertiser : IDisposable
{
    public const string ServiceBaseName = "_tether._tcp";

    private readonly ITetherLogger _logger;
    private readonly string _instancePrefix;
    private readonly string _osName;
    private ServiceDiscovery? _discovery;
    private ServiceProfile? _profile;

    public MdnsServiceAdvertiser(ITetherLogger logger, string instancePrefix, string osName)
    {
        _logger = logger;
        _instancePrefix = instancePrefix;
        _osName = osName;
    }

    public void Start(int port, string id, string name, string caps, bool pqc, int? ftPort = null)
    {
        try
        {
            Stop();
            _discovery = new ServiceDiscovery();
            string shortId = string.IsNullOrWhiteSpace(id)
                ? "host"
                : new string(id.Where(char.IsLetterOrDigit).Take(8).ToArray());
            string instanceName = $"{_instancePrefix}-{shortId}";
            _profile = new ServiceProfile(instanceName, ServiceBaseName, (ushort)port);
            _profile.AddProperty("v", ProtocolVersion.Current);
            _profile.AddProperty("id", id);
            _profile.AddProperty("name", name);
            _profile.AddProperty("caps", caps);
            _profile.AddProperty("pqc", pqc ? "true" : "false");
            _profile.AddProperty("os", _osName);
            if (ftPort.HasValue)
            {
                _profile.AddProperty("ft_port", ftPort.Value.ToString());
            }
            _discovery.Advertise(_profile);
            _logger.Info($"mDNS advertised: {instanceName}.{ServiceBaseName}.local on port {port} (id={id}, os={_osName}, pqc={pqc}, ft_port={ftPort}).");
        }
        catch (Exception ex)
        {
            _logger.Error($"mDNS advertisement failed: {ex.Message}");
        }
    }

    public void Stop()
    {
        try
        {
            if (_discovery != null)
            {
                if (_profile != null)
                {
                    try { _discovery.Unadvertise(_profile); } catch { }
                }
                _discovery.Dispose();
            }
        }
        catch { }
        finally
        {
            _discovery = null;
            _profile = null;
        }
    }

    public void Dispose() => Stop();
}
