using System;
using System.Collections.Generic;
using System.IO;
using System.Text.RegularExpressions;

namespace EliteBioRadar
{
    // Two files beside the app:
    //   EliteBioRadar.log  the running diary, started afresh at every start (MainWindow); the run before is kept as EliteBioRadar.previous.log.
    //   Errors.log         errors only, KEPT across restarts, so a crash or a silent failure can still be read after the app is restarted.
    //                      Capped at 1 MB: the full file rolls over to Errors.old.log. Every session starts with a header line (version, time).
    // Anything written with Log.Error goes to both with its full stack trace (first time per place; repeats are counted, not re-dumped).
    // A Log.Write line that reads as a failure ("error", "exception", "failed") is copied to Errors.log too, so the many older
    // catch blocks that log with Log.Write($"... error: {ex.Message}") are kept without each one being rewritten.
    public static class Log
    {
        private static readonly string _path = Path.Combine(AppDomain.CurrentDomain.BaseDirectory, "EliteBioRadar.log");
        private static readonly string _errPath = Path.Combine(AppDomain.CurrentDomain.BaseDirectory, "Errors.log");
        private static readonly string _errOld = Path.Combine(AppDomain.CurrentDomain.BaseDirectory, "Errors.old.log");
        private const long ErrCap = 1_000_000;

        private static readonly object _lock = new();
        private static readonly Dictionary<string, int> _seen = new();   // error key -> times seen this session
        private static bool _sessionHeaderWritten;
        private static readonly Regex Failure = new(@"\b(error|exception|failed|fatal|crash)\b", RegexOptions.IgnoreCase | RegexOptions.Compiled);

        public static string ErrorsPath => _errPath;

        public static void Write(string message)
        {
            try
            {
                lock (_lock)
                {
                    File.AppendAllText(_path, $"{DateTime.Now:HH:mm:ss.fff}  {message}\r\n");
                    if (Failure.IsMatch(message)) AppendError(message);
                }
            }
            catch { /* logging must never throw */ }
        }

        // An error with its exception. The same place and exception type gets its stack trace once per session; later repeats are only counted
        // (logged at the 2nd, 10th, 100th, 1000th...) so a failure inside a render loop cannot flood the file.
        public static void Error(string where, Exception ex)
        {
            try
            {
                lock (_lock)
                {
                    string key = where + "|" + ex.GetType().FullName + "|" + ex.TargetSite;
                    _seen.TryGetValue(key, out int n); _seen[key] = ++n;
                    string head = $"{where}: {ex.GetType().Name}: {ex.Message}";
                    File.AppendAllText(_path, $"{DateTime.Now:HH:mm:ss.fff}  ERROR {head}\r\n");
                    if (n == 1) AppendError("ERROR " + head + "\r\n" + Indent(ex.ToString()));
                    else if (n == 2 || n == 10 || n == 100 || n == 1000 || n % 10000 == 0) AppendError($"ERROR (seen {n}x this session) {head}");
                }
            }
            catch { /* logging must never throw */ }
        }

        // An app-level crash or unhandled exception: always written in full.
        public static void Fatal(string where, Exception? ex)
        {
            try
            {
                lock (_lock)
                {
                    string text = $"FATAL {where}: " + (ex == null ? "(no exception object)" : ex.GetType().Name + ": " + ex.Message + "\r\n" + Indent(ex.ToString()));
                    File.AppendAllText(_path, $"{DateTime.Now:HH:mm:ss.fff}  {text}\r\n");
                    AppendError(text);
                }
            }
            catch { /* logging must never throw */ }
        }

        // caller holds _lock
        private static void AppendError(string text)
        {
            try
            {
                var fi = new FileInfo(_errPath);
                if (fi.Exists && fi.Length > ErrCap)
                {
                    File.Copy(_errPath, _errOld, true);
                    File.Delete(_errPath);
                    _sessionHeaderWritten = false;
                }
                if (!_sessionHeaderWritten)
                {
                    _sessionHeaderWritten = true;
                    var ver = typeof(Log).Assembly.GetName().Version;
                    File.AppendAllText(_errPath, $"\r\n===== session {DateTime.Now:yyyy-MM-dd HH:mm:ss} · v{ver} · {Environment.OSVersion.VersionString} =====\r\n");
                }
                File.AppendAllText(_errPath, $"{DateTime.Now:yyyy-MM-dd HH:mm:ss.fff}  {text}\r\n");
            }
            catch { /* logging must never throw */ }
        }

        private static string Indent(string s) => "    " + s.Replace("\r\n", "\n").Replace("\n", "\r\n    ");

        public static void Clear()
        {
            // The last run's diary is kept as one .previous.log (replaced each start), so a restart does not wipe what led to it.
            try { if (File.Exists(_path)) File.Move(_path, Path.ChangeExtension(_path, ".previous.log"), true); }
            catch { /* a locked log just keeps its old lines */ }
        }
    }
}
