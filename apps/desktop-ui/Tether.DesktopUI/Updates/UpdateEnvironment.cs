using System;
using System.Diagnostics;
using System.IO;
using System.Reflection;
namespace Tether.DesktopUI.Updates
{
    public static class UpdateEnvironment
    {
        private static bool? _cachedIsDebug;
        public static bool IsDebugOrDevEnvironment()
        {
            if (_cachedIsDebug.HasValue)
            {
                return _cachedIsDebug.Value;
            }
#if DEBUG
            _cachedIsDebug = true;
            return true;
#else
            if (Debugger.IsAttached)
            {
                _cachedIsDebug = true;
                return true;
            }
#if DEBUG
            string? devEnv = Environment.GetEnvironmentVariable("TETHER_DEV");
            string? debugEnv = Environment.GetEnvironmentVariable("TETHER_DEBUG");
            string? skipEnv = Environment.GetEnvironmentVariable("TETHER_SKIP_UPDATES");
            if (string.Equals(devEnv, "1", StringComparison.OrdinalIgnoreCase) ||
                string.Equals(debugEnv, "1", StringComparison.OrdinalIgnoreCase) ||
                string.Equals(skipEnv, "1", StringComparison.OrdinalIgnoreCase))
            {
                _cachedIsDebug = true;
                return true;
            }
#endif
            var entryAssembly = Assembly.GetEntryAssembly() ?? Assembly.GetExecutingAssembly();
            var debuggableAttr = entryAssembly.GetCustomAttribute<DebuggableAttribute>();
            if (debuggableAttr != null && debuggableAttr.IsJITTrackingEnabled)
            {
                _cachedIsDebug = true;
                return true;
            }
            try
            {
                string baseDir = AppDomain.CurrentDomain.BaseDirectory.ToLowerInvariant();
                if (baseDir.Contains(@"\bin\debug\") || 
                    baseDir.Contains(@"\bin\x64\debug\") ||
                    (baseDir.Contains(@"\apps\desktop-ui\") && !baseDir.Contains(@"\program files\")))
                {
                    _cachedIsDebug = true;
                    return true;
                }
            }
            catch
            {
            }
            _cachedIsDebug = false;
            return false;
#endif
        }
    }
}
