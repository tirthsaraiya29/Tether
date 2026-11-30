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

        private static readonly Regex BearerPattern = new(
            @"(?i)(bearer\s+)[A-Za-z0-9._~+/=-]{8,}",
            RegexOptions.Compiled | RegexOptions.CultureInvariant);

        private static readonly Regex SensitiveAssignmentPattern = new(
            @"(?i)(?<quote>[""']?)(?<key>[A-Za-z0-9_-]*(?:password|passwd|pwd|pin|otp|secret|token|authorization|api[_-]?key|private[_-]?key|encryption[_-]?key|signing[_-]?key|spki|proof|signature|challenge|hexpayload|payload|credential|cookie|session[_-]?id|pairing[_-]?code|jwt)[A-Za-z0-9_-]*)\k<quote>\s*[:=]\s*(?:""[^""]*""|'[^']*'|[^\s,;}\]]+)",
            RegexOptions.Compiled | RegexOptions.CultureInvariant);

        private static readonly Regex LongHexPattern = new(
            @"(?i)\b[0-9a-f]{64,}\b",
            RegexOptions.Compiled | RegexOptions.CultureInvariant);

        private static readonly Regex LongBase64Pattern = new(
            @"(?<![A-Za-z0-9+/])[A-Za-z0-9+/]{40,}={0,2}(?![A-Za-z0-9+/])",
            RegexOptions.Compiled | RegexOptions.CultureInvariant);

        private static readonly Regex ControlCharacterPattern = new(
            @"[\p{Cc}\p{Cf}\p{Zl}\p{Zp}]",
            RegexOptions.Compiled | RegexOptions.CultureInvariant);

        public static string SanitizeLogInput(string? message)
        {
            if (string.IsNullOrEmpty(message)) return string.Empty;

            // Normalize all control/format characters first so untrusted input cannot
            // forge additional log records or hide text with bidi control characters.
            string sanitized = ControlCharacterPattern.Replace(message, string.Empty);
            sanitized = BearerPattern.Replace(sanitized, "$1<redacted>");
            sanitized = SensitiveAssignmentPattern.Replace(
                sanitized,
                match => match.Groups["quote"].Value + match.Groups["key"].Value + match.Groups["quote"].Value + "=<redacted>");
            sanitized = LongHexPattern.Replace(sanitized, "<redacted-hex>");
            sanitized = LongBase64Pattern.Replace(sanitized, "<redacted-b64>");

            // Bound stored log line length so attacker-controlled payloads cannot bloat disk.
            return sanitized.Length <= 4096 ? sanitized : sanitized[..4096] + "…";
        }

        // codeql[cs/cleartext-storage-of-sensitive-information]
        // codeql[cs/cleartext-storage-sensitive-data]
        public void Info(string message) => _logger.Information("{Message}", SanitizeLogInput(message));

        // codeql[cs/cleartext-storage-of-sensitive-information]
        // codeql[cs/cleartext-storage-sensitive-data]
        public void Warning(string message) => _logger.Warning("{Message}", SanitizeLogInput(message));

        // codeql[cs/cleartext-storage-of-sensitive-information]
        // codeql[cs/cleartext-storage-sensitive-data]
        public void Error(string message, Exception? ex = null)
        {
            var sanitized = SanitizeLogInput(message);
            if (ex != null) _logger.Error("{Message} ({ExceptionType})", sanitized, ex.GetType().Name);
            else _logger.Error("{Message}", sanitized);
        }

        // codeql[cs/cleartext-storage-of-sensitive-information]
        // codeql[cs/cleartext-storage-sensitive-data]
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
