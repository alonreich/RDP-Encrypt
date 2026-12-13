using System;
using System.Runtime.InteropServices;
using Avalonia;
using Avalonia.Controls;
using Avalonia.Media;
using Avalonia.Styling;

namespace RDPVault;

public static class UiPalette
{
    public static IBrush Get(string key)
    {
        var app = Application.Current;
        if (app != null && app.TryGetResource(key, app.ActualThemeVariant, out object? value) && value is IBrush brush)
            return brush;
        return Brushes.Gray;
    }

    public static bool IsHighContrastOn()
    {
        if (!OperatingSystem.IsWindows()) return false;
        var hc = new HighContrast { cbSize = (uint)Marshal.SizeOf<HighContrast>() };
        if (!SystemParametersInfo(SpiGetHighContrast, hc.cbSize, ref hc, 0)) return false;
        return (hc.dwFlags & HcfHighContrastOn) != 0;
    }

    public static void ApplyHighContrastIfOn(Application app)
    {
        if (!IsHighContrastOn()) return;

        Color window = SysColor(ColorWindow);
        Color windowText = SysColor(ColorWindowText);
        Color highlight = SysColor(ColorHighlight);
        Color highlightText = SysColor(ColorHighlightText);
        Color buttonFace = SysColor(ColorBtnFace);
        Color buttonText = SysColor(ColorBtnText);
        Color link = SysColor(ColorHotLight);

        void Set(string key, Color c) => app.Resources[key] = new SolidColorBrush(c);
        Set("BgBrush", window);
        Set("PanelBrush", window);
        Set("CardBrush", window);
        Set("ButtonBrush", buttonFace);
        Set("PanelBorderBrush", windowText);
        Set("InputBorderBrush", windowText);
        Set("FocusBrush", highlight);
        Set("TextBrush", windowText);
        Set("StrongTextBrush", windowText);
        Set("DimTextBrush", windowText);
        Set("HintTextBrush", windowText);
        Set("InfoTextBrush", windowText);
        Set("AccentBrush", highlight);
        Set("AccentTextBrush", highlightText);
        Set("LinkBrush", link);
        Set("DangerBrush", highlight);
        Set("ErrorTextBrush", windowText);
        Set("WarnBrush", windowText);
        Set("OkBrush", windowText);
        Set("SeparatorBrush", windowText);
        Set("DangerZoneBgBrush", window);
        Set("DangerZoneBorderBrush", windowText);
        Set("DangerHeadingBrush", windowText);
        Set("InfoBarBgBrush", window);
        Set("InfoBarBorderBrush", windowText);
        Set("WarnBarBgBrush", window);
        Set("WarnBarBorderBrush", windowText);
        Set("ScrimBrush", window);
        foreach (string key in new[] { "ButtonHoverBrush", "AccentHoverBrush", "DangerHoverBrush", "DangerQuietHoverBrush",
                                       "PressedBrush", "AccentPressedBrush", "DangerPressedBrush", "DangerQuietPressedBrush" })
            Set(key, highlight);
        foreach (string key in new[] { "ButtonHoverBorderBrush", "AccentHoverBorderBrush", "DangerHoverBorderBrush",
                                       "DangerQuietBorderBrush", "PressedBorderBrush" })
            Set(key, buttonText);
        Set("DangerQuietHoverTextBrush", highlightText);
        Set("ButtonHoverTextBrush", highlightText);
        Set("LinkHoverBrush", link);
        Set("LinkPressedBrush", link);

        double luminance = (0.2126 * window.R + 0.7152 * window.G + 0.0722 * window.B) / 255.0;
        app.RequestedThemeVariant = luminance > 0.5 ? ThemeVariant.Light : ThemeVariant.Dark;
    }

    private static Color SysColor(int index)
    {
        uint bgr = GetSysColor(index);
        return Color.FromRgb((byte)(bgr & 0xFF), (byte)((bgr >> 8) & 0xFF), (byte)((bgr >> 16) & 0xFF));
    }

    private const uint SpiGetHighContrast = 0x0042;
    private const uint HcfHighContrastOn = 0x00000001;
    private const int ColorWindow = 5;
    private const int ColorWindowText = 8;
    private const int ColorHighlight = 13;
    private const int ColorHighlightText = 14;
    private const int ColorBtnFace = 15;
    private const int ColorBtnText = 18;
    private const int ColorHotLight = 26;

    [StructLayout(LayoutKind.Sequential)]
    private struct HighContrast
    {
        public uint cbSize;
        public uint dwFlags;
        public IntPtr lpszDefaultScheme;
    }

    [DllImport("user32.dll", SetLastError = true)]
    [return: MarshalAs(UnmanagedType.Bool)]
    private static extern bool SystemParametersInfo(uint uiAction, uint uiParam, ref HighContrast pvParam, uint fWinIni);

    [DllImport("user32.dll")]
    private static extern uint GetSysColor(int nIndex);
}
