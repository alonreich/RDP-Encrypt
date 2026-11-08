using System;

namespace RDPVault.Android.Rdp;

public static class RdpSessionBridge
{
    private static readonly object _lock = new();
    private static RdpSessionConfig? _pendingConfig;

    public static RdpSessionConfig? ConsumePendingConfig()
    {
        lock (_lock)
        {
            var cfg = _pendingConfig;
            _pendingConfig = null;
            return cfg;
        }
    }

    public static void SetPendingConfig(RdpSessionConfig config)
    {
        lock (_lock)
        {
            if (_pendingConfig != null && !ReferenceEquals(_pendingConfig, config))
            {
                _pendingConfig.ClearSecrets();
            }
            _pendingConfig = config;
        }
    }

    public static bool HasPendingConfig
    {
        get
        {
            lock (_lock)
            {
                return _pendingConfig != null;
            }
        }
    }

    public static FreeRdpSession? ActiveSession { get; set; }
    public static bool IsConnected { get; set; }
    public static RdpProfile? ConnectedProfile { get; set; }
    public static Action? SessionStateChanged { get; set; }
}

public class RdpSessionConfig
{
    public RdpProfile? Profile { get; set; }
    public required string Host { get; set; }
    public int Port { get; set; } = 3389;
    public string Username { get; set; } = "";
    public string Domain { get; set; } = "";
    public char[]? PasswordChars { get; set; }
    public int Width { get; set; } = 1920;
    public int Height { get; set; } = 1080;
    public bool SmartSizing { get; set; } = false;
    public bool AllowClipboard { get; set; } = false;
    public bool SuppressCertWarnings { get; set; } = false;
    public string? PinnedFingerprint { get; set; }
    public string? PinnedGatewayFingerprint { get; set; }
    public string ProfileName { get; set; } = "Remote PC";
    public string? GatewayHost { get; set; }
    public int GatewayPort { get; set; } = 443;

    // Called by RdpSessionActivity once the session is discarded (Retry / Reconnect reuse the password until then).
    public void ClearSecrets()
    {
        if (PasswordChars == null) return;
        Array.Clear(PasswordChars, 0, PasswordChars.Length);
        PasswordChars = null;
    }
}
