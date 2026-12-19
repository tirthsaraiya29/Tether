using System;
using System.Collections.Concurrent;
using System.Collections.Generic;
using System.Linq;
using System.Threading;
using System.Threading.Tasks;
using Tether.LinuxDaemon.Transport;
using Tether.Shared.Logging;

namespace Tether.LinuxDaemon.Sessions;

public sealed class LinuxSessionManager
{
    private readonly ITetherLogger _logger;
    private readonly ConcurrentDictionary<string, LinuxSession> _activeSessions = new(StringComparer.OrdinalIgnoreCase);
    private readonly object _registrationLock = new();

    public Action<LinuxSession>? OnSessionRemoved { get; set; }
    public event Action<LinuxSession>? SessionEnded;

    public LinuxSessionManager(ITetherLogger logger)
    {
        _logger = logger;
    }

    public void RegisterSession(LinuxSession session)
    {
        // Registration is atomic: a reconnect supersedes any previous transport for the same
        // fingerprint and at most one active session survives concurrent reconnects.
        List<LinuxSession> stale = new();
        lock (_registrationLock)
        {
            if (session.Device != null)
            {
                stale = _activeSessions.Values
                    .Where(s => !ReferenceEquals(s, session) &&
                                s.Device != null &&
                                string.Equals(s.Device.Fingerprint, session.Device.Fingerprint, StringComparison.OrdinalIgnoreCase))
                    .ToList();
                foreach (var old in stale)
                    _activeSessions.TryRemove(old.SessionId, out _);
            }
            _activeSessions[session.SessionId] = session;
        }

        foreach (var old in stale)
            old.Abort("Replaced by a newer authenticated session");

        _logger.Info($"Registered active session {session.SessionId} (device={session.Device?.DisplayName ?? "unpaired"}). Total active={_activeSessions.Count}");
    }

    public void UnregisterSession(string sessionId)
    {
        if (_activeSessions.TryRemove(sessionId, out var session))
        {
            _logger.Info($"Unregistered session {sessionId}. Total active={_activeSessions.Count}");
            try { SessionEnded?.Invoke(session); } catch { }
            try { OnSessionRemoved?.Invoke(session); } catch { }
        }
    }

    public void RemoveSessionsForDevice(string fingerprint, string reason)
    {
        if (string.IsNullOrWhiteSpace(fingerprint)) return;
        var targets = _activeSessions.Values
            .Where(s => s.Device != null &&
                        string.Equals(s.Device.Fingerprint, fingerprint, StringComparison.OrdinalIgnoreCase))
            .ToList();
        foreach (var session in targets)
        {
            session.Abort(reason);
            UnregisterSession(session.SessionId);
        }
    }

    public bool HasActiveSessionForDevice(string fingerprint, string? exceptSessionId = null)
    {
        return _activeSessions.Values.Any(s =>
            !string.Equals(s.SessionId, exceptSessionId, StringComparison.OrdinalIgnoreCase) &&
            s.Device != null &&
            string.Equals(s.Device.Fingerprint, fingerprint, StringComparison.OrdinalIgnoreCase));
    }

    public LinuxSession? GetSession(string sessionId)
    {
        _activeSessions.TryGetValue(sessionId, out var session);
        return session;
    }

    public IReadOnlyCollection<LinuxSession> GetAllSessions() => _activeSessions.Values.ToList();

    public async Task BroadcastJsonAsync<T>(T payload, CancellationToken ct = default) =>
        await BroadcastToAuthorizedAsync(_ => true, payload, ct);

    public async Task BroadcastToAuthorizedAsync<T>(Func<LinuxSession, bool> predicate, T payload, CancellationToken ct = default)
    {
        var targets = _activeSessions.Values.Where(predicate).ToList();
        if (targets.Count == 0) return;

        var tasks = targets.Select(async s =>
        {
            try
            {
                await s.WriteJsonFrameSafeAsync(payload, ct);
            }
            catch (OperationCanceledException) when (ct.IsCancellationRequested) { }
            catch (Exception ex)
            {
                _logger.Debug($"LinuxSessionManager: Broadcast to {s.SessionId} failed: {ex.Message}");
            }
        });
        await Task.WhenAll(tasks);
    }

    public async Task BroadcastRawFrameAsync(byte[] payload, CancellationToken ct = default)
    {
        var targets = _activeSessions.Values.ToList();
        if (targets.Count == 0) return;

        var tasks = targets.Select(async s =>
        {
            try
            {
                await s.WriteRawFrameSafeAsync(payload, ct);
            }
            catch (OperationCanceledException) when (ct.IsCancellationRequested) { }
            catch (Exception ex)
            {
                _logger.Debug($"LinuxSessionManager: Raw broadcast to {s.SessionId} failed: {ex.Message}");
            }
        });
        await Task.WhenAll(tasks);
    }

    public async Task SendRawFrameToDeviceAsync(string deviceId, byte[] payload, CancellationToken ct = default)
    {
        var targetSessions = _activeSessions.Values
            .Where(s => string.Equals(s.Device?.DeviceId, deviceId, StringComparison.OrdinalIgnoreCase) ||
                        string.Equals(s.Device?.Fingerprint, deviceId, StringComparison.OrdinalIgnoreCase))
            .ToList();

        foreach (var session in targetSessions)
        {
            try
            {
                await session.WriteRawFrameSafeAsync(payload, ct);
            }
            catch (OperationCanceledException) when (ct.IsCancellationRequested) { }
            catch (Exception ex)
            {
                _logger.Debug($"LinuxSessionManager: Send to {session.SessionId} failed: {ex.Message}");
            }
        }
    }
}
