using System;
using System.IO;
using System.Threading;

namespace Indext.Stealth.Launcher
{
    /// <summary>
    /// Thread-safe file logger. Writes to launcher.log next to the EXE.
    /// Rolls the file to launcher.old.log when it exceeds ~5 MB.
    /// </summary>
    internal static class AppLogger
    {
        private static readonly string LogPath =
            Path.Combine(AppContext.BaseDirectory, "launcher.log");

        private static readonly string OldLogPath =
            Path.Combine(AppContext.BaseDirectory, "launcher.old.log");

        private static readonly object _lock = new();
        private const long MaxBytes = 5 * 1024 * 1024; // 5 MB

        // ── Public API ──────────────────────────────────────────

        public static void Info(string message)  => Write("INFO ", message);
        public static void Warn(string message)  => Write("WARN ", message);
        public static void Error(string message) => Write("ERROR", message);
        public static void Request(string line)  => Write("REQ  ", line);

        // ── Implementation ──────────────────────────────────────

        private static void Write(string level, string message)
        {
            try
            {
                string entry = $"[{DateTime.Now:yyyy-MM-dd HH:mm:ss}] [{level}] {message}";
                lock (_lock)
                {
                    // Roll when file exceeds MaxBytes
                    if (File.Exists(LogPath) && new FileInfo(LogPath).Length > MaxBytes)
                    {
                        if (File.Exists(OldLogPath)) File.Delete(OldLogPath);
                        File.Move(LogPath, OldLogPath);
                    }
                    File.AppendAllText(LogPath, entry + Environment.NewLine);
                }
            }
            catch
            {
                // Never crash the app because of logging
            }
        }
    }
}
