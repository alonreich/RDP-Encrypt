using System;
using Android.Content;
using RDPVault;
using RDPVault.Android.Activities;
using RDPVault.Android.Platform;

namespace RDPVault.Android.Rdp;

public enum RdpLaunchStatus
{
    Success,
    Failed
}

public static class RdpLauncher
{
    public static RdpLaunchStatus LaunchRdp(Context context, RdpProfile profile, VaultSettings? settings, out string message)
    {
        if (profile == null)
        {
            message = "Profile is null.";
            return RdpLaunchStatus.Failed;
        }

        var endpoint = ConnectionEndpoint.FromProfile(profile);
        var (width, height, matchDevice) = profile.ResolveResolution(settings);
        if (matchDevice) (width, height) = DeviceLandscapeSize(context, width, height);
        else if (width < height) (width, height) = (height, width);
        bool smartSizing = profile.ResolveSmartSizing(settings);
        bool allowClipboard = profile.ResolveAllowClipboard(settings);
        bool suppressCert = profile.SuppressCertWarningsOverride switch
        {
            TriStateOverride.Enabled => true,
            TriStateOverride.Disabled => false,
            _ => !AppPrefs.GetBool(AppPrefs.KeyVerifyCertificates, false)
        };

        int targetWidth = width > 0 ? width : 1920;
        int targetHeight = height > 0 ? height : 1080;

        char[]? passChars = null;
        if (!string.IsNullOrEmpty(profile.Password))
        {
            passChars = profile.Password.ToCharArray();
        }

        var (cleanUser, cleanDomain) = FreeRdpSession.SplitUserAndDomain(profile.Username, "");

        string? gwHost = null;
        int gwPort = 443;
        if (!string.IsNullOrWhiteSpace(profile.GatewayHost))
        {
            if (ConnectionEndpoint.TryParseGatewayAuthority(profile.GatewayHost, out var gwEp, out _))
            {
                gwHost = gwEp.Host;
                gwPort = gwEp.Port;
            }
            else
            {
                gwHost = profile.GatewayHost.Trim();
            }
        }

        var config = new RdpSessionConfig
        {
            Host = endpoint.Host,
            Port = endpoint.Port,
            Username = cleanUser,
            Domain = cleanDomain,
            PasswordChars = passChars,
            Width = targetWidth,
            Height = targetHeight,
            SmartSizing = smartSizing,
            AllowClipboard = allowClipboard,
            SuppressCertWarnings = suppressCert,
            PinnedFingerprint = profile.AndroidCertFingerprint,
            PinnedGatewayFingerprint = profile.AndroidGatewayCertFingerprint,
            ProfileName = profile.Name,
            Profile = profile,
            GatewayHost = gwHost,
            GatewayPort = gwPort
        };

        RdpSessionBridge.SetPendingConfig(config);

        try
        {
            var intent = new Intent(context, typeof(RdpSessionActivity));
            intent.AddFlags(ActivityFlags.NewTask | ActivityFlags.SingleTop);
            context.StartActivity(intent);

            message = $"Starting session ({targetWidth}x{targetHeight})...";
            return RdpLaunchStatus.Success;
        }
        catch (Exception ex)
        {
            var leaked = RdpSessionBridge.ConsumePendingConfig();
            leaked?.ClearSecrets();
            config.ClearSecrets();
            message = "Failed to launch embedded session: " + ex.Message;
            return RdpLaunchStatus.Failed;
        }
    }

    private static (int Width, int Height) DeviceLandscapeSize(Context context, int fallbackWidth, int fallbackHeight)
    {
        try
        {
            int w, h;
            if (OperatingSystem.IsAndroidVersionAtLeast(30))
            {
                var wm = context.GetSystemService(Context.WindowService) as global::Android.Views.IWindowManager;
                var bounds = wm?.MaximumWindowMetrics?.Bounds;
                w = bounds?.Width() ?? 0;
                h = bounds?.Height() ?? 0;
            }
            else
            {
                var metrics = context.Resources?.DisplayMetrics;
                w = metrics?.WidthPixels ?? 0;
                h = metrics?.HeightPixels ?? 0;
            }
            if (w <= 0 || h <= 0) return (fallbackWidth, fallbackHeight);

            int longSide = Math.Clamp(Math.Max(w, h), 640, 8192) & ~3;
            int shortSide = Math.Clamp(Math.Min(w, h), 480, 8192) & ~3;
            return (longSide, shortSide);
        }
        catch
        {
            return (fallbackWidth, fallbackHeight);
        }
    }

    public static bool ResumeRemoteDesktop(Context context)
    {
        try
        {
            var intent = new Intent(context, typeof(RdpSessionActivity));
            intent.AddFlags(ActivityFlags.NewTask | ActivityFlags.ReorderToFront);
            context.StartActivity(intent);
            return true;
        }
        catch
        {
            return false;
        }
    }
}
