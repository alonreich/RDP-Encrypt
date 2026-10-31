using System;
using System.Collections.Concurrent;
using Android.Content;
using Android.Runtime;

namespace RDPVault.Android.Platform;

public static class AppLog
{
    private const string Tag = "RDPVault";
    private static readonly ConcurrentQueue<string> _recent = new();
    private const int MaxRecent = 500;
    private static bool _initialized;

    public static void Initialize(Context context)
    {
        if (_initialized) return;
        _initialized = true;

        AppDomain.CurrentDomain.UnhandledException += (s, e) =>
        {
            Error("Unhandled AppDomain exception.");
        };

        AndroidEnvironment.UnhandledExceptionRaiser += (s, e) =>
        {
            Error("Unhandled AndroidEnvironment exception: " + e.Exception.GetType().Name);
        };
    }

    public static string LogPath => "";

    public static void Info(string message) => Write("INFO", message);
    public static void Warn(string message) => Write("WARN", message);
    public static void Error(string message) => Write("ERROR", message);

    private static void Write(string level, string message)
    {
        try
        {
#if DEBUG
            switch (level)
            {
                case "ERROR":
                    global::Android.Util.Log.Error(Tag, message);
                    break;
                case "WARN":
                    global::Android.Util.Log.Warn(Tag, message);
                    break;
                default:
                    global::Android.Util.Log.Info(Tag, message);
                    break;
            }
#endif
            string line = $"{DateTime.UtcNow:yyyy-MM-dd HH:mm:ss.fff} [{level}] {message}";
            _recent.Enqueue(line);
            while (_recent.Count > MaxRecent) _recent.TryDequeue(out _);
        }
        catch { }
    }

    public static string GetAllLogs()
    {
        return string.Join(Environment.NewLine, _recent);
    }
}
