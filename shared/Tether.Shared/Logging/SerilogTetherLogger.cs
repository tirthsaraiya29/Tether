<<<<<<< HEAD
using System;
using System.IO;
using Serilog;

namespace Tether.Shared.Logging
{
    public class SerilogTetherLogger : ITetherLogger
    {
        private readonly ILogger _logger;

        public SerilogTetherLogger()
        {
            var logDir = Path.Combine(Environment.GetFolderPath(Environment.SpecialFolder.CommonApplicationData), "Tether", "logs");
            try { Directory.CreateDirectory(logDir); } catch { }
            var logPath = Path.Combine(logDir, "tether-.log");

            _logger = new LoggerConfiguration()
                .WriteTo.File(logPath,
                              rollingInterval: RollingInterval.Day,
                              fileSizeLimitBytes: 10 * 1024 * 1024,
                              rollOnFileSizeLimit: true,
                              retainedFileCountLimit: 7)
                .WriteTo.Console()
                .CreateLogger();
        }

        private static string SanitizeLogInput(string? message)
        {
            if (string.IsNullOrEmpty(message)) return string.Empty;
            return message.Replace("\r", "").Replace("\n", " ");
        }

        public void Info(string message) => _logger.Information("{Message}", SanitizeLogInput(message));
        public void Warning(string message) => _logger.Warning("{Message}", SanitizeLogInput(message));
        public void Error(string message, Exception? ex = null)
        {
            var sanitized = SanitizeLogInput(message);
            if (ex != null) _logger.Error(ex, "{Message}", sanitized);
            else _logger.Error("{Message}", sanitized);
        }
        public void Debug(string message) => _logger.Debug("{Message}", SanitizeLogInput(message));
    }
}
=======
using System;
using System.IO;
using System.Text.RegularExpressions;
using Serilog;

namespace Tether.Shared.Logging
{
    public class SerilogTetherLogger : ITetherLogger, IDisposable
    {
        private readonly ILogger _logger;
        private bool _disposed;

        public SerilogTetherLogger()
        {
            var logDir = Path.Combine(Environment.GetFolderPath(Environment.SpecialFolder.CommonApplicationData), "Tether", "logs");
            try { Directory.CreateDirectory(logDir); } catch { }
            var logPath = Path.Combine(logDir, "tether-.log");

            _logger = new LoggerConfiguration()
                .WriteTo.File(logPath,
                              rollingInterval: RollingInterval.Day,
                              fileSizeLimitBytes: 10 * 1024 * 1024,
                              rollOnFileSizeLimit: true,
                              retainedFileCountLimit: 7)
                .WriteTo.Console()
                .CreateLogger();
        }

        private static readonly Regex[] SensitivePatterns =
        {
            new(@"(?i)(bearer\s+)[A-Za-z0-9._~+/=-]{8,}", RegexOptions.Compiled),
            new(@"(?i)\b(password|passwd|pwd|pin|secret|token|proof|signature|authorization|privatekey|private_key|spki|challenge|hexpayload|encryptedpassword)\b\s*[:=]\s*[""']?[^""'\s,;}\]]{4,}", RegexOptions.Compiled),
            new(@"(?i)\b[0-9a-f]{64,}\b", RegexOptions.Compiled),
            new(@"(?<![A-Za-z0-9+/])[A-Za-z0-9+/]{40,}={0,2}(?![A-Za-z0-9+/])", RegexOptions.Compiled),
        };

        public static string SanitizeLogInput(string? message)
        {
            if (string.IsNullOrEmpty(message)) return string.Empty;

            string sanitized = message.Replace('\r', ' ').Replace('\n', ' ');

            sanitized = SensitivePatterns[0].Replace(sanitized, "$1<redacted>");
            sanitized = SensitivePatterns[1].Replace(sanitized, "$1=<redacted>");
            sanitized = SensitivePatterns[2].Replace(sanitized, "<redacted-hex>");
            sanitized = SensitivePatterns[3].Replace(sanitized, "<redacted-b64>");

            // Bound stored log line length so attacker-controlled payloads cannot bloat disk.
            return sanitized.Length <= 4096 ? sanitized : sanitized[..4096] + "…";
        }

        public void Info(string message) => _logger.Information("{Message}", SanitizeLogInput(message));
        public void Warning(string message) => _logger.Warning("{Message}", SanitizeLogInput(message));
        public void Error(string message, Exception? ex = null)
        {
            var sanitized = SanitizeLogInput(message);
            if (ex != null) _logger.Error("{Message} {Exception}", sanitized, SanitizeLogInput(ex.ToString()));
            else _logger.Error("{Message}", sanitized);
        }
        public void Debug(string message) => _logger.Debug("{Message}", SanitizeLogInput(message));

        public void Dispose()
        {
            if (_disposed) return;
            _disposed = true;
            try
            {
                (_logger as IDisposable)?.Dispose();
                Log.CloseAndFlush();
            }
            catch { }
        }
    }
}
>>>>>>> 0e0026859da38e360e7ba0933439c0670b95d7a4
