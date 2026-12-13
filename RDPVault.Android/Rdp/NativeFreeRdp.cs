using System;
using System.Collections.Generic;
using System.Linq;
using System.Runtime.InteropServices;
using System.Security.Cryptography;
using System.Text;
using System.Threading;
using System.Threading.Tasks;
using RDPVault;
using RDPVault.Android.Platform;

namespace RDPVault.Android.Rdp;

public readonly record struct FrameUpdate(int X, int Y, int Width, int Height,
    int FullWidth, int FullHeight, IntPtr Buffer, int Stride);

public static class NativeFreeRdp
{
    private const string LibFreeRdp = "freerdp2";
    private const string LibFreeRdpClient = "freerdp-client2";
    private const string LibWinPR = "winpr2";

    static NativeFreeRdp()
    {
        EnsureNativeLibrariesLoaded();
    }

    private static bool _librariesLoaded;

    public static void EnsureNativeLibrariesLoaded()
    {
        if (_librariesLoaded) return;
        try
        {
            Java.Lang.JavaSystem.LoadLibrary("crypto");
            Java.Lang.JavaSystem.LoadLibrary("ssl");
            Java.Lang.JavaSystem.LoadLibrary("winpr2");
            Java.Lang.JavaSystem.LoadLibrary("freerdp2");
            try { Java.Lang.JavaSystem.LoadLibrary("freerdp-client2"); } catch { }
            try { Java.Lang.JavaSystem.LoadLibrary("OpenSLES"); } catch { }

            try
            {
                IntPtr libClient = dlopen("libfreerdp-client2.so", 2);
                if (libClient != IntPtr.Zero)
                {
                    IntPtr entrySym = dlsym(libClient, "freerdp_channels_load_static_addin_entry");
                    if (entrySym != IntPtr.Zero)
                    {
                        _ = freerdp_register_addin_provider(entrySym, 0);
                        AppLog.Info("Registered freerdp_channels_load_static_addin_entry as addin provider.");
                    }
                }
            }
            catch (Exception addinEx)
            {
                AppLog.Warn("freerdp_register_addin_provider warning: " + addinEx.Message);
            }

            _librariesLoaded = true;
            AppLog.Info("FreeRDP native libraries loaded successfully.");
        }
        catch (Exception ex)
        {
            AppLog.Warn("FreeRDP native library preload warning: " + ex.Message);
        }
    }

    public const int FreeRDP_ServerPort = 19;
    public const int FreeRDP_ServerHostname = 20;
    public const int FreeRDP_Username = 21;
    public const int FreeRDP_Password = 22;
    public const int FreeRDP_Domain = 23;
    public const int FreeRDP_DesktopWidth = 129;
    public const int FreeRDP_DesktopHeight = 130;
    public const int FreeRDP_ColorDepth = 131;
    public const int FreeRDP_AudioPlayback = 714;
    public const int FreeRDP_IgnoreCertificate = 1408;
    public const int FreeRDP_SmartSizing = 1551;
    public const int FreeRDP_DynamicResolutionUpdate = 1558;
    public const int FreeRDP_GatewayPort = 1985;
    public const int FreeRDP_GatewayHostname = 1986;
    public const int FreeRDP_GatewayUsername = 1987;
    public const int FreeRDP_GatewayPassword = 1988;
    public const int FreeRDP_GatewayDomain = 1989;
    public const int FreeRDP_GatewayUsageMethod = 1990;
    public const int FreeRDP_RedirectClipboard = 4800;
    public const int FreeRDP_SupportDisplayControl = 5185;

    public const ushort PTR_FLAGS_HWHEEL = 0x0400;
    public const ushort PTR_FLAGS_WHEEL = 0x0200;
    public const ushort PTR_FLAGS_WHEEL_NEGATIVE = 0x0100;
    public const ushort PTR_FLAGS_MOVE = 0x0800;
    public const ushort PTR_FLAGS_DOWN = 0x8000;
    public const ushort PTR_FLAGS_BUTTON1 = 0x1000;
    public const ushort PTR_FLAGS_BUTTON2 = 0x2000;
    public const ushort PTR_FLAGS_BUTTON3 = 0x4000;

    public const ushort KBD_FLAGS_EXTENDED = 0x0100;
    public const ushort KBD_FLAGS_DOWN = 0x4000;
    public const ushort KBD_FLAGS_RELEASE = 0x8000;

    public const uint CLRCONV_ALPHA = 0x00000004;
    public const uint PIXEL_FORMAT_BGRX32 = 0x20040888;
    public const uint PIXEL_FORMAT_BGRA32 = 0x20048888;
    public const uint PIXEL_FORMAT_RGBA32 = 0x20038888;
    public const uint PIXEL_FORMAT_RGBX32 = 0x20030888;

    [UnmanagedFunctionPointer(CallingConvention.Cdecl)]
    public delegate bool PreConnectDelegate(IntPtr instance);

    [UnmanagedFunctionPointer(CallingConvention.Cdecl)]
    public delegate bool PostConnectDelegate(IntPtr instance);

    [UnmanagedFunctionPointer(CallingConvention.Cdecl)]
    public delegate void PostDisconnectDelegate(IntPtr instance);

    [UnmanagedFunctionPointer(CallingConvention.Cdecl)]
    public delegate bool AuthenticateDelegate(IntPtr instance, ref IntPtr username, ref IntPtr password, ref IntPtr domain);

    [UnmanagedFunctionPointer(CallingConvention.Cdecl)]
    public delegate uint VerifyCertificateDelegate(
        IntPtr instance,
        [MarshalAs(UnmanagedType.LPUTF8Str)] string commonName,
        [MarshalAs(UnmanagedType.LPUTF8Str)] string subject,
        [MarshalAs(UnmanagedType.LPUTF8Str)] string issuer,
        [MarshalAs(UnmanagedType.LPUTF8Str)] string fingerprint,
        bool hostMismatch);

    [UnmanagedFunctionPointer(CallingConvention.Cdecl)]
    public delegate uint VerifyCertificateExDelegate(
        IntPtr instance,
        [MarshalAs(UnmanagedType.LPUTF8Str)] string host,
        ushort port,
        [MarshalAs(UnmanagedType.LPUTF8Str)] string commonName,
        [MarshalAs(UnmanagedType.LPUTF8Str)] string subject,
        [MarshalAs(UnmanagedType.LPUTF8Str)] string issuer,
        [MarshalAs(UnmanagedType.LPUTF8Str)] string fingerprint,
        uint flags);

    [UnmanagedFunctionPointer(CallingConvention.Cdecl)]
    public delegate bool BeginPaintDelegate(IntPtr context);

    [UnmanagedFunctionPointer(CallingConvention.Cdecl)]
    public delegate bool EndPaintDelegate(IntPtr context);

    [StructLayout(LayoutKind.Sequential)]
    public struct POINTER_SYSTEM_UPDATE
    {
        public uint type;
    }

    [UnmanagedFunctionPointer(CallingConvention.Cdecl)]
    public delegate bool PointerSystemDelegate(IntPtr context, ref POINTER_SYSTEM_UPDATE pointer_system);

    [DllImport(LibFreeRdp, CallingConvention = CallingConvention.Cdecl)]
    public static extern IntPtr freerdp_new();

    [DllImport(LibFreeRdp, CallingConvention = CallingConvention.Cdecl)]
    public static extern void freerdp_free(IntPtr instance);

    [DllImport(LibFreeRdp, CallingConvention = CallingConvention.Cdecl)]
    public static extern bool freerdp_context_new(IntPtr instance);

    [DllImport(LibFreeRdp, CallingConvention = CallingConvention.Cdecl)]
    public static extern void freerdp_context_free(IntPtr instance);

    [DllImport(LibFreeRdp, CallingConvention = CallingConvention.Cdecl)]
    public static extern bool freerdp_connect(IntPtr instance);

    [DllImport(LibFreeRdp, CallingConvention = CallingConvention.Cdecl)]
    public static extern bool freerdp_disconnect(IntPtr instance);

    [DllImport(LibFreeRdp, CallingConvention = CallingConvention.Cdecl)]
    public static extern bool freerdp_abort_connect(IntPtr instance);

    [DllImport(LibFreeRdp, CallingConvention = CallingConvention.Cdecl)]
    public static extern bool freerdp_shall_disconnect(IntPtr instance);

    [DllImport(LibFreeRdp, CallingConvention = CallingConvention.Cdecl)]
    public static extern uint freerdp_get_event_handles(IntPtr context, [In, Out] IntPtr[] events, uint count);

    [DllImport(LibFreeRdp, CallingConvention = CallingConvention.Cdecl)]
    public static extern bool freerdp_check_event_handles(IntPtr context);

    [DllImport(LibFreeRdp, CallingConvention = CallingConvention.Cdecl)]
    public static extern bool gdi_init(IntPtr instance, uint format);

    [DllImport(LibFreeRdp, CallingConvention = CallingConvention.Cdecl)]
    public static extern void gdi_free(IntPtr instance);

    [DllImport(LibFreeRdp, CallingConvention = CallingConvention.Cdecl)]
    public static extern int freerdp_settings_get_key_for_name([MarshalAs(UnmanagedType.LPUTF8Str)] string name);

    [DllImport(LibFreeRdp, CallingConvention = CallingConvention.Cdecl)]
    public static extern bool freerdp_settings_set_value_for_name(
        IntPtr settings,
        [MarshalAs(UnmanagedType.LPUTF8Str)] string name,
        [MarshalAs(UnmanagedType.LPUTF8Str)] string val);

    [DllImport(LibFreeRdp, EntryPoint = "freerdp_settings_set_value_for_name", CallingConvention = CallingConvention.Cdecl)]
    public static extern bool freerdp_settings_set_value_for_name_ptr(
        IntPtr settings,
        [MarshalAs(UnmanagedType.LPUTF8Str)] string name,
        IntPtr val);

    [DllImport(LibFreeRdp, CallingConvention = CallingConvention.Cdecl)]
    public static extern bool freerdp_settings_set_string(IntPtr settings, nuint key, [MarshalAs(UnmanagedType.LPUTF8Str)] string? val);

    [DllImport(LibFreeRdp, EntryPoint = "freerdp_settings_set_string", CallingConvention = CallingConvention.Cdecl)]
    public static extern bool freerdp_settings_set_string_ptr(IntPtr settings, nuint key, IntPtr val);

    [DllImport(LibFreeRdp, CallingConvention = CallingConvention.Cdecl)]
    public static extern bool freerdp_settings_set_uint32(IntPtr settings, nuint key, uint val);

    [DllImport(LibFreeRdp, CallingConvention = CallingConvention.Cdecl)]
    public static extern bool freerdp_settings_set_bool(IntPtr settings, nuint key, bool val);

    [DllImport(LibFreeRdp, CallingConvention = CallingConvention.Cdecl)]
    public static extern uint freerdp_settings_get_uint32(IntPtr settings, nuint key);

    [DllImport(LibFreeRdp, CallingConvention = CallingConvention.Cdecl)]
    public static extern IntPtr freerdp_settings_get_string(IntPtr settings, nuint key);

    [DllImport(LibFreeRdp, CallingConvention = CallingConvention.Cdecl)]
    [return: MarshalAs(UnmanagedType.Bool)]
    public static extern bool freerdp_input_send_mouse_event(IntPtr input, ushort flags, ushort x, ushort y);

    [DllImport(LibFreeRdp, CallingConvention = CallingConvention.Cdecl)]
    [return: MarshalAs(UnmanagedType.Bool)]
    public static extern bool freerdp_input_send_extended_mouse_event(IntPtr input, ushort flags, ushort x, ushort y);

    [DllImport(LibFreeRdp, CallingConvention = CallingConvention.Cdecl)]
    [return: MarshalAs(UnmanagedType.Bool)]
    public static extern bool freerdp_input_send_keyboard_event(IntPtr input, ushort flags, ushort code);

    [DllImport(LibFreeRdp, CallingConvention = CallingConvention.Cdecl)]
    [return: MarshalAs(UnmanagedType.Bool)]
    public static extern bool freerdp_input_send_keyboard_event_ex(IntPtr input, [MarshalAs(UnmanagedType.Bool)] bool down, [MarshalAs(UnmanagedType.Bool)] bool repeat, uint rdpScanCode);

    [DllImport(LibFreeRdp, CallingConvention = CallingConvention.Cdecl)]
    [return: MarshalAs(UnmanagedType.Bool)]
    public static extern bool freerdp_input_send_unicode_keyboard_event(IntPtr input, ushort flags, ushort code);

    [DllImport(LibFreeRdp, CallingConvention = CallingConvention.Cdecl)]
    public static extern uint freerdp_get_last_error(IntPtr context);

    [DllImport(LibFreeRdp, CallingConvention = CallingConvention.Cdecl)]
    public static extern IntPtr freerdp_get_last_error_string(uint code);

    [DllImport(LibFreeRdp, CallingConvention = CallingConvention.Cdecl)]
    [return: MarshalAs(UnmanagedType.Bool)]
    public static extern bool freerdp_reconnect(IntPtr instance);

    [DllImport(LibFreeRdp, CallingConvention = CallingConvention.Cdecl)]
    public static extern uint freerdp_error_info(IntPtr instance);

    [DllImport(LibWinPR, CallingConvention = CallingConvention.Cdecl)]
    public static extern uint WaitForMultipleObjects(uint nCount, [In] IntPtr[] lpHandles, bool bWaitAll, uint dwMilliseconds);

    [DllImport(LibFreeRdpClient, CallingConvention = CallingConvention.Cdecl)]
    public static extern int freerdp_client_settings_parse_command_line(
        IntPtr settings,
        int argc,
        [In] IntPtr[] argv,
        [MarshalAs(UnmanagedType.Bool)] bool allowUnknown);

    [DllImport("dl", CallingConvention = CallingConvention.Cdecl)]
    public static extern IntPtr dlopen(string filename, int flags);

    [DllImport("dl", CallingConvention = CallingConvention.Cdecl)]
    public static extern IntPtr dlsym(IntPtr handle, string symbol);

    [DllImport(LibFreeRdp, CallingConvention = CallingConvention.Cdecl)]
    public static extern int freerdp_register_addin_provider(IntPtr provider, uint flags);

    [DllImport(LibFreeRdpClient, CallingConvention = CallingConvention.Cdecl)]
    public static extern int freerdp_client_load_addins(IntPtr channels, IntPtr settings);

    [DllImport(LibWinPR, CallingConvention = CallingConvention.Cdecl)]
    public static extern int PubSub_Subscribe(IntPtr pubSub, [MarshalAs(UnmanagedType.LPUTF8Str)] string eventName, IntPtr handler);

    [DllImport(LibWinPR, CallingConvention = CallingConvention.Cdecl)]
    public static extern int PubSub_Unsubscribe(IntPtr pubSub, [MarshalAs(UnmanagedType.LPUTF8Str)] string eventName, IntPtr handler);

    [DllImport(LibFreeRdp, CallingConvention = CallingConvention.Cdecl)]
    public static extern bool gdi_graphics_pipeline_init(IntPtr gdi, IntPtr gfx);

    [DllImport(LibFreeRdp, CallingConvention = CallingConvention.Cdecl)]
    public static extern void gdi_graphics_pipeline_uninit(IntPtr gdi, IntPtr gfx);
}

public sealed partial class FreeRdpSession : IDisposable
{
    private IntPtr _instance = IntPtr.Zero;
    private IntPtr _context = IntPtr.Zero;
    private IntPtr _settings = IntPtr.Zero;
    private IntPtr _input = IntPtr.Zero;
    private IntPtr _update = IntPtr.Zero;

    private readonly NativeFreeRdp.PreConnectDelegate _preConnect;
    private readonly NativeFreeRdp.PostConnectDelegate _postConnect;
    private readonly NativeFreeRdp.PostDisconnectDelegate _postDisconnect;
    private readonly NativeFreeRdp.AuthenticateDelegate _authenticate;
    private readonly NativeFreeRdp.VerifyCertificateDelegate _verifyCert;
    private readonly NativeFreeRdp.VerifyCertificateExDelegate _verifyCertEx;
    private readonly NativeFreeRdp.BeginPaintDelegate _beginPaint;
    private readonly NativeFreeRdp.EndPaintDelegate _endPaint;
    private readonly NativeFreeRdp.PointerSystemDelegate _pointerSystem;

    private volatile bool _isDisposed;
    private volatile bool _stopRequested;
    private Task? _sessionTask;

    public event Action? Connected;
    public event Action<string>? ConnectionFailed;
    public event Action? Disconnected;
    public event Action<FrameUpdate>? FramebufferUpdated;
    public event Action<string>? RemoteClipboardReceived;
    public event Action<uint>? PointerTypeChanged;
    public event Action<string, bool>? CertificateTrusted;

    public Func<string, string, bool, bool>? CertificatePrompt { get; set; }

    public Func<string, (string User, char[] Password)?>? CredentialPrompt { get; set; }
    public bool CredentialsCancelled { get; private set; }

    public RdpSessionConfig Config { get; }
    private volatile bool _isConnected;
    private volatile bool _nativeAlive;
    private readonly object _nativeGate = new();
    public bool IsConnected { get => _isConnected; private set => _isConnected = value; }
    public uint LastErrorCode { get; private set; }
    public uint ErrorInfo { get; private set; }
    public event Action<int, int>? Reconnecting;
    public event Action? WaitingForNetwork;
    public event Action? Reconnected;
    public int RemoteWidth { get; private set; }
    public int RemoteHeight { get; private set; }

    public FreeRdpSession(RdpSessionConfig config)
    {
        Config = config;
        RemoteWidth = config.Width > 0 ? config.Width : 1920;
        RemoteHeight = config.Height > 0 ? config.Height : 1080;

        _preConnect = OnPreConnect;
        _postConnect = OnPostConnect;
        _postDisconnect = OnPostDisconnect;
        _authenticate = OnAuthenticate;
        _verifyCert = OnVerifyCertificate;
        _verifyCertEx = OnVerifyCertificateEx;
        _beginPaint = OnBeginPaint;
        _endPaint = OnEndPaint;
        _pointerSystem = OnPointerSystem;
    }

    public void Start()
    {
        _sessionTask = Task.Run(RunSessionLoop);
    }

    private void RunSessionLoop()
    {
        string? failureReason = null;
        bool failureReported = false;
        try
        {
            NativeFreeRdp.EnsureNativeLibrariesLoaded();

            IntPtr created = NativeFreeRdp.freerdp_new();
            if (created == IntPtr.Zero)
            {
                throw new InvalidOperationException("Failed to allocate FreeRDP native instance.");
            }
            lock (_nativeGate)
            {
                _instance = created;
                _nativeAlive = true;
            }
            if (_stopRequested) return;

            Marshal.WriteIntPtr(_instance, 48 * IntPtr.Size, Marshal.GetFunctionPointerForDelegate(_preConnect));
            Marshal.WriteIntPtr(_instance, 49 * IntPtr.Size, Marshal.GetFunctionPointerForDelegate(_postConnect));
            Marshal.WriteIntPtr(_instance, 50 * IntPtr.Size, Marshal.GetFunctionPointerForDelegate(_authenticate));
            Marshal.WriteIntPtr(_instance, 51 * IntPtr.Size, Marshal.GetFunctionPointerForDelegate(_verifyCert));
            Marshal.WriteIntPtr(_instance, 55 * IntPtr.Size, Marshal.GetFunctionPointerForDelegate(_postDisconnect));
            Marshal.WriteIntPtr(_instance, 56 * IntPtr.Size, Marshal.GetFunctionPointerForDelegate(_authenticate));
            Marshal.WriteIntPtr(_instance, 66 * IntPtr.Size, Marshal.GetFunctionPointerForDelegate(_verifyCertEx));

            bool contextOk = NativeFreeRdp.freerdp_context_new(_instance);
            if (!contextOk)
            {
                throw new InvalidOperationException("Failed to initialize FreeRDP context via freerdp_context_new.");
            }

            _context = Marshal.ReadIntPtr(_instance, 0);
            if (_context == IntPtr.Zero)
            {
                throw new InvalidOperationException("FreeRDP context pointer is NULL after freerdp_context_new.");
            }

            _settings = ResolveSettings(_instance, _context);
            if (_settings == IntPtr.Zero)
            {
                throw new InvalidOperationException("Failed to locate rdpSettings pointer in FreeRDP instance/context.");
            }

            _input = ResolveInput(_instance, _context, _settings);
            _update = ResolveUpdate(_instance, _context, _settings);

            ApplySettings();

            bool ok = NativeFreeRdp.freerdp_connect(_instance);
            if (!ok || _stopRequested)
            {
                uint err = _context != IntPtr.Zero ? NativeFreeRdp.freerdp_get_last_error(_context) : 0;
                IntPtr errStrPtr = NativeFreeRdp.freerdp_get_last_error_string(err);
                string errStr = errStrPtr != IntPtr.Zero ? Marshal.PtrToStringAnsi(errStrPtr) ?? "" : "";
                failureReason = string.IsNullOrWhiteSpace(errStr)
                    ? $"Connection failed (0x{err:X})."
                    : $"Connection failed ({errStr}, 0x{err:X}).";
                LastErrorCode = err;
                AppLog.Warn($"FreeRDP connect returned false (0x{err:X}).");
                failureReported = true;
                ConnectionFailed?.Invoke(failureReason);
                return;
            }

            IsConnected = true;
            try
            {
                Connected?.Invoke();
            }
            catch (Exception cbEx)
            {
                AppLog.Warn("Connected callback error: " + cbEx.GetType().Name);
            }

            IntPtr[] handles = new IntPtr[64];
            int quickDrops = 0;
            while (true)
            {
                long upSince = Environment.TickCount64;
                while (!_stopRequested && !NativeFreeRdp.freerdp_shall_disconnect(_instance))
                {
                    uint count = NativeFreeRdp.freerdp_get_event_handles(_context, handles, 64);
                    if (count == 0) break;

                    uint status = NativeFreeRdp.WaitForMultipleObjects(count, handles, false, 40);
                    if (!NativeFreeRdp.freerdp_check_event_handles(_context))
                    {
                        break;
                    }
                }

                if (_stopRequested || _isDisposed) break;

                try { ErrorInfo = NativeFreeRdp.freerdp_error_info(_instance); } catch { ErrorInfo = 0; }
                try { LastErrorCode = NativeFreeRdp.freerdp_get_last_error(_context); } catch { }
                if (ErrorInfo != 0) break;

                quickDrops = Environment.TickCount64 - upSince < 30000 ? quickDrops + 1 : 1;
                if (quickDrops > MaxReconnectAttempts) break;
                if (!TryAutoReconnect()) break;
            }
        }
        catch (Exception ex)
        {
            failureReason = ex.Message;
            AppLog.Error("FreeRDP session loop error: " + ex.GetType().Name);
            failureReported = true;
            ConnectionFailed?.Invoke(failureReason);
        }
        finally
        {
            IsConnected = false;
            lock (_nativeGate)
            {
                if (_instance != IntPtr.Zero && _context != IntPtr.Zero)
                {
                    try { NativeFreeRdp.freerdp_disconnect(_instance); } catch (Exception ex) { AppLog.Warn("freerdp_disconnect: " + ex.GetType().Name); }
                }
            }
            CleanupNative();
            if (!failureReported) Disconnected?.Invoke();
        }
    }

    private static IntPtr ResolveSettings(IntPtr instance, IntPtr context)
    {
        if (context != IntPtr.Zero)
        {
            IntPtr ptr = Marshal.ReadIntPtr(context, 40 * IntPtr.Size);
            if (ptr != IntPtr.Zero) return ptr;
        }

        if (instance != IntPtr.Zero)
        {
            IntPtr ptr = Marshal.ReadIntPtr(instance, 18 * IntPtr.Size);
            if (ptr != IntPtr.Zero) return ptr;
        }

        if (context != IntPtr.Zero)
        {
            for (int i = 35; i <= 45; i++)
            {
                IntPtr candidate = Marshal.ReadIntPtr(context, i * IntPtr.Size);
                if (candidate != IntPtr.Zero && CanReadSettings(candidate))
                {
                    return candidate;
                }
            }
        }

        if (instance != IntPtr.Zero)
        {
            for (int i = 14; i <= 22; i++)
            {
                IntPtr candidate = Marshal.ReadIntPtr(instance, i * IntPtr.Size);
                if (candidate != IntPtr.Zero && CanReadSettings(candidate))
                {
                    return candidate;
                }
            }
        }

        return IntPtr.Zero;
    }

    private static bool CanReadSettings(IntPtr ptr)
    {
        try
        {
            int key = NativeFreeRdp.freerdp_settings_get_key_for_name("FreeRDP_ServerPort");
            if (key < 0) key = NativeFreeRdp.freerdp_settings_get_key_for_name("ServerPort");
            if (key < 0) key = NativeFreeRdp.FreeRDP_ServerPort;

            uint port = NativeFreeRdp.freerdp_settings_get_uint32(ptr, (nuint)key);
            if (port > 0 && port <= 65535) return true;

            int direct = Marshal.ReadInt32(ptr, NativeFreeRdp.FreeRDP_ServerPort * IntPtr.Size);
            return direct > 0 && direct <= 65535;
        }
        catch { }
        return false;
    }

    private static bool IsValidContextBacklink(IntPtr ptr, IntPtr context)
    {
        if (ptr == IntPtr.Zero || context == IntPtr.Zero) return false;
        try
        {
            IntPtr back = Marshal.ReadIntPtr(ptr, 0);
            return back == context;
        }
        catch { }
        return false;
    }

    private static IntPtr ResolveInput(IntPtr instance, IntPtr context, IntPtr settings)
    {
        if (context != IntPtr.Zero)
        {
            IntPtr ptr = Marshal.ReadIntPtr(context, 38 * IntPtr.Size);
            if (IsValidContextBacklink(ptr, context))
            {
                return ptr;
            }
        }

        if (instance != IntPtr.Zero)
        {
            IntPtr ptr = Marshal.ReadIntPtr(instance, 16 * IntPtr.Size);
            if (IsValidContextBacklink(ptr, context))
            {
                return ptr;
            }
        }

        if (context != IntPtr.Zero && settings != IntPtr.Zero)
        {
            for (int i = 30; i <= 50; i++)
            {
                IntPtr candSettings = Marshal.ReadIntPtr(context, i * IntPtr.Size);
                if (candSettings == settings && i >= 2)
                {
                    IntPtr candidate = Marshal.ReadIntPtr(context, (i - 2) * IntPtr.Size);
                    if (IsValidContextBacklink(candidate, context))
                    {
                        return candidate;
                    }
                }
            }
        }

        if (instance != IntPtr.Zero && settings != IntPtr.Zero)
        {
            for (int i = 12; i <= 26; i++)
            {
                IntPtr candSettings = Marshal.ReadIntPtr(instance, i * IntPtr.Size);
                if (candSettings == settings && i >= 2)
                {
                    IntPtr candidate = Marshal.ReadIntPtr(instance, (i - 2) * IntPtr.Size);
                    if (IsValidContextBacklink(candidate, context))
                    {
                        return candidate;
                    }
                }
            }
        }

        if (context != IntPtr.Zero)
        {
            for (int i = 32; i <= 48; i++)
            {
                IntPtr candidate = Marshal.ReadIntPtr(context, i * IntPtr.Size);
                if (candidate != IntPtr.Zero && candidate != settings && IsValidContextBacklink(candidate, context))
                {
                    return candidate;
                }
            }
        }

        if (instance != IntPtr.Zero)
        {
            for (int i = 12; i <= 24; i++)
            {
                IntPtr candidate = Marshal.ReadIntPtr(instance, i * IntPtr.Size);
                if (candidate != IntPtr.Zero && candidate != settings && IsValidContextBacklink(candidate, context))
                {
                    return candidate;
                }
            }
        }

        if (context != IntPtr.Zero)
        {
            IntPtr ptr = Marshal.ReadIntPtr(context, 38 * IntPtr.Size);
            if (ptr != IntPtr.Zero) return ptr;
        }
        if (instance != IntPtr.Zero)
        {
            IntPtr ptr = Marshal.ReadIntPtr(instance, 16 * IntPtr.Size);
            if (ptr != IntPtr.Zero) return ptr;
        }

        AppLog.Warn("FreeRDP failed to resolve _input pointer.");
        return IntPtr.Zero;
    }

    private static IntPtr ResolveUpdate(IntPtr instance, IntPtr context, IntPtr settings)
    {
        if (context != IntPtr.Zero)
        {
            IntPtr ptr = Marshal.ReadIntPtr(context, 39 * IntPtr.Size);
            if (IsValidContextBacklink(ptr, context)) return ptr;
        }
        if (instance != IntPtr.Zero)
        {
            IntPtr ptr = Marshal.ReadIntPtr(instance, 17 * IntPtr.Size);
            if (IsValidContextBacklink(ptr, context)) return ptr;
        }

        if (context != IntPtr.Zero && settings != IntPtr.Zero)
        {
            for (int i = 30; i <= 50; i++)
            {
                IntPtr candSettings = Marshal.ReadIntPtr(context, i * IntPtr.Size);
                if (candSettings == settings && i >= 1)
                {
                    IntPtr candidate = Marshal.ReadIntPtr(context, (i - 1) * IntPtr.Size);
                    if (IsValidContextBacklink(candidate, context)) return candidate;
                }
            }
        }

        if (instance != IntPtr.Zero && settings != IntPtr.Zero)
        {
            for (int i = 12; i <= 26; i++)
            {
                IntPtr candSettings = Marshal.ReadIntPtr(instance, i * IntPtr.Size);
                if (candSettings == settings && i >= 1)
                {
                    IntPtr candidate = Marshal.ReadIntPtr(instance, (i - 1) * IntPtr.Size);
                    if (IsValidContextBacklink(candidate, context)) return candidate;
                }
            }
        }

        if (context != IntPtr.Zero)
        {
            IntPtr ptr = Marshal.ReadIntPtr(context, 39 * IntPtr.Size);
            if (ptr != IntPtr.Zero) return ptr;
        }
        if (instance != IntPtr.Zero)
        {
            IntPtr ptr = Marshal.ReadIntPtr(instance, 17 * IntPtr.Size);
            if (ptr != IntPtr.Zero) return ptr;
        }
        return IntPtr.Zero;
    }

    private static IntPtr AllocUtf8FromChars(char[] chars, out int totalLen)
    {
        byte[] bytes = Encoding.UTF8.GetBytes(chars);
        try
        {
            totalLen = bytes.Length + 1;
            IntPtr ptr = Marshal.AllocCoTaskMem(totalLen);
            Marshal.Copy(bytes, 0, ptr, bytes.Length);
            Marshal.WriteByte(ptr, bytes.Length, 0);
            return ptr;
        }
        finally
        {
            CryptographicOperations.ZeroMemory(bytes);
        }
    }

    private static void ZeroAndFreeCoTaskMem(IntPtr ptr, int totalLen)
    {
        if (ptr == IntPtr.Zero) return;
        try
        {
            for (int i = 0; i < totalLen; i++)
            {
                Marshal.WriteByte(ptr, i, 0);
            }
        }
        catch { }
        Marshal.FreeCoTaskMem(ptr);
    }

    private static void SetSettingPasswordChars(IntPtr settings, char[]? chars,
        string name = "Password", nuint fallbackKey = NativeFreeRdp.FreeRDP_Password)
    {
        if (settings == IntPtr.Zero || chars == null || chars.Length == 0) return;
        IntPtr utf8Ptr = AllocUtf8FromChars(chars, out int totalLen);
        try
        {
            try { NativeFreeRdp.freerdp_settings_set_value_for_name_ptr(settings, "FreeRDP_" + name, utf8Ptr); } catch { }
            try { NativeFreeRdp.freerdp_settings_set_value_for_name_ptr(settings, name, utf8Ptr); } catch { }

            int dyn = -1;
            try { dyn = NativeFreeRdp.freerdp_settings_get_key_for_name("FreeRDP_" + name); } catch { }
            if (dyn < 0) { try { dyn = NativeFreeRdp.freerdp_settings_get_key_for_name(name); } catch { } }

            nuint key = dyn >= 0 ? (nuint)dyn : fallbackKey;
            try { NativeFreeRdp.freerdp_settings_set_string_ptr(settings, key, utf8Ptr); } catch { }
        }
        finally
        {
            ZeroAndFreeCoTaskMem(utf8Ptr, totalLen);
        }
    }

    private static void SetSettingString(IntPtr settings, string name, nuint fallbackKey, string? val)
    {
        if (settings == IntPtr.Zero || val == null) return;
        string fName = name.StartsWith("FreeRDP_") ? name : "FreeRDP_" + name;
        string sName = name.StartsWith("FreeRDP_") ? name[8..] : name;

        try { NativeFreeRdp.freerdp_settings_set_value_for_name(settings, fName, val); } catch { }
        try { NativeFreeRdp.freerdp_settings_set_value_for_name(settings, sName, val); } catch { }

        int dyn = -1;
        try { dyn = NativeFreeRdp.freerdp_settings_get_key_for_name(fName); } catch { }
        if (dyn < 0) { try { dyn = NativeFreeRdp.freerdp_settings_get_key_for_name(sName); } catch { } }

        nuint key = dyn >= 0 ? (nuint)dyn : fallbackKey;
        try { NativeFreeRdp.freerdp_settings_set_string(settings, key, val); } catch { }
    }

    private static void SetSettingUint(IntPtr settings, string name, nuint fallbackKey, uint val)
    {
        if (settings == IntPtr.Zero) return;
        string fName = name.StartsWith("FreeRDP_") ? name : "FreeRDP_" + name;
        string sName = name.StartsWith("FreeRDP_") ? name[8..] : name;

        try { NativeFreeRdp.freerdp_settings_set_value_for_name(settings, fName, val.ToString()); } catch { }
        try { NativeFreeRdp.freerdp_settings_set_value_for_name(settings, sName, val.ToString()); } catch { }

        int dyn = -1;
        try { dyn = NativeFreeRdp.freerdp_settings_get_key_for_name(fName); } catch { }
        if (dyn < 0) { try { dyn = NativeFreeRdp.freerdp_settings_get_key_for_name(sName); } catch { } }

        if (dyn < 0 && fallbackKey == 0) return;
        nuint key = dyn >= 0 ? (nuint)dyn : fallbackKey;
        try { NativeFreeRdp.freerdp_settings_set_uint32(settings, key, val); } catch { }

        if (fallbackKey > 0)
        {
            try
            {
                Marshal.WriteInt32(settings, (int)fallbackKey * IntPtr.Size, (int)val);
            }
            catch { }
        }
    }

    private static void SetSettingBool(IntPtr settings, string name, nuint fallbackKey, bool val)
    {
        if (settings == IntPtr.Zero) return;
        string fName = name.StartsWith("FreeRDP_") ? name : "FreeRDP_" + name;
        string sName = name.StartsWith("FreeRDP_") ? name[8..] : name;

        try { NativeFreeRdp.freerdp_settings_set_value_for_name(settings, fName, val ? "TRUE" : "FALSE"); } catch { }
        try { NativeFreeRdp.freerdp_settings_set_value_for_name(settings, sName, val ? "TRUE" : "FALSE"); } catch { }

        int dyn = -1;
        try { dyn = NativeFreeRdp.freerdp_settings_get_key_for_name(fName); } catch { }
        if (dyn < 0) { try { dyn = NativeFreeRdp.freerdp_settings_get_key_for_name(sName); } catch { } }

        if (dyn < 0 && fallbackKey == 0) return;
        nuint key = dyn >= 0 ? (nuint)dyn : fallbackKey;
        try { NativeFreeRdp.freerdp_settings_set_bool(settings, key, val); } catch { }
    }

    public static (string User, string Domain) SplitUserAndDomain(string? rawUser, string? rawDomain)
    {
        string u = rawUser?.Trim() ?? "";
        string d = rawDomain?.Trim() ?? "";

        if (u.Contains('\\'))
        {
            var parts = u.Split('\\', 2);
            if (string.IsNullOrWhiteSpace(d))
            {
                d = parts[0].Trim();
            }
            u = parts[1].Trim();
        }
        else if (u.Contains('@'))
        {
            var parts = u.Split('@', 2);
            u = parts[0].Trim();
            if (string.IsNullOrWhiteSpace(d))
            {
                d = parts[1].Trim();
            }
        }

        return (u, d);
    }

    private static void ParseCommandLineArgs(
        IntPtr settings,
        string host,
        int port,
        int width,
        int height,
        string? user,
        string? domain,
        bool allowClipboard,
        bool suppressCert,
        string? gatewayAuthority)
    {
        if (settings == IntPtr.Zero) return;
        try
        {
            string formattedHost = host.Contains(':') ? $"[{host}]" : host;
            var args = new List<string> { "rdpvault" };
            if (port > 0)
            {
                args.Add($"/v:{formattedHost}:{port}");
                args.Add($"/port:{port}");
            }
            else
            {
                args.Add($"/v:{formattedHost}");
            }

            if (!string.IsNullOrEmpty(user)) args.Add($"/u:{user}");
            if (!string.IsNullOrEmpty(domain)) args.Add($"/d:{domain}");
            if (width > 0 && height > 0) args.Add($"/size:{width}x{height}");
            args.Add(allowClipboard ? "+clipboard" : "-clipboard");
            if (suppressCert) args.Add("/cert:ignore");
            if (!string.IsNullOrEmpty(gatewayAuthority)) args.Add($"/g:{gatewayAuthority}");
            args.Add("/sound:sys:opensles");
            args.Add("/gfx");
            args.Add("+fonts");
            args.Add("/network:auto");
            args.Add("+auto-reconnect");
            args.Add($"/auto-reconnect-max-retries:{FreeRdpSession.MaxReconnectAttempts}");

            IntPtr[] argvPointers = new IntPtr[args.Count];
            try
            {
                for (int i = 0; i < args.Count; i++)
                {
                    argvPointers[i] = Marshal.StringToCoTaskMemUTF8(args[i]);
                }
                _ = NativeFreeRdp.freerdp_client_settings_parse_command_line(settings, args.Count, argvPointers, false);
            }
            finally
            {
                for (int i = 0; i < argvPointers.Length; i++)
                {
                    if (argvPointers[i] != IntPtr.Zero) Marshal.FreeCoTaskMem(argvPointers[i]);
                }
            }
        }
        catch (Exception ex)
        {
            AppLog.Warn("parse_command_line warning: " + ex.GetType().Name);
        }
    }

    private void ApplySettingsTo(IntPtr settings)
    {
        if (settings == IntPtr.Zero) return;

        int fallbackPort = Config.Port > 0 ? Config.Port : 3389;
        string targetHost;
        int targetPort;
        if (ConnectionEndpoint.TryParse(Config.Host, out var parsedEp, out _, fallbackPort))
        {
            targetHost = parsedEp.Host;
            targetPort = parsedEp.Port;
        }
        else
        {
            targetHost = Config.Host.Trim();
            targetPort = fallbackPort;
        }

        string? gwHost = null;
        int gwPort = Config.GatewayPort > 0 ? Config.GatewayPort : 443;
        string? gwAuthority = null;
        if (!string.IsNullOrWhiteSpace(Config.GatewayHost))
        {
            string rawGw = Config.GatewayHost.Trim();
            string candidate = gwPort != 443 && !rawGw.Contains(':')
                ? $"{rawGw}:{gwPort}"
                : rawGw;
            if (ConnectionEndpoint.TryParseGatewayAuthority(candidate, out var gwEp, out _))
            {
                gwHost = gwEp.Host;
                gwPort = gwEp.Port;
                gwAuthority = gwPort == 443 && !gwHost.Contains(':') ? gwHost : gwEp.Address;
            }
            else
            {
                gwHost = rawGw;
                gwAuthority = rawGw;
            }
        }

        var (cleanUser, cleanDomain) = SplitUserAndDomain(Config.Username, Config.Domain);

        ParseCommandLineArgs(settings, targetHost, targetPort, RemoteWidth, RemoteHeight, cleanUser, cleanDomain, Config.AllowClipboard, Config.SuppressCertWarnings, gwAuthority);

        SetSettingString(settings, "ServerHostname", NativeFreeRdp.FreeRDP_ServerHostname, targetHost);
        SetSettingUint(settings, "ServerPort", NativeFreeRdp.FreeRDP_ServerPort, (uint)targetPort);

        if (!string.IsNullOrEmpty(cleanUser))
        {
            SetSettingString(settings, "Username", NativeFreeRdp.FreeRDP_Username, cleanUser);
        }

        SetSettingString(settings, "Domain", NativeFreeRdp.FreeRDP_Domain, cleanDomain ?? "");

        SetSettingPasswordChars(settings, Config.PasswordChars);

        SetSettingUint(settings, "DesktopWidth", NativeFreeRdp.FreeRDP_DesktopWidth, (uint)RemoteWidth);
        SetSettingUint(settings, "DesktopHeight", NativeFreeRdp.FreeRDP_DesktopHeight, (uint)RemoteHeight);
        SetSettingUint(settings, "ColorDepth", NativeFreeRdp.FreeRDP_ColorDepth, 32);

        SetSettingBool(settings, "RedirectClipboard", NativeFreeRdp.FreeRDP_RedirectClipboard, Config.AllowClipboard);

        SetSettingBool(settings, "SupportDisplayControl", NativeFreeRdp.FreeRDP_SupportDisplayControl, false);
        SetSettingBool(settings, "DynamicResolutionUpdate", NativeFreeRdp.FreeRDP_DynamicResolutionUpdate, false);
        SetSettingBool(settings, "SmartSizing", NativeFreeRdp.FreeRDP_SmartSizing, Config.SmartSizing);

        SetSettingBool(settings, "AudioPlayback", NativeFreeRdp.FreeRDP_AudioPlayback, true);

        SetSettingBool(settings, "SupportGraphicsPipeline", 0, true);
        SetSettingBool(settings, "AllowFontSmoothing", 0, true);
        SetSettingBool(settings, "NetworkAutoDetect", 0, true);
        SetSettingUint(settings, "ConnectionType", 0, 7);

        SetSettingBool(settings, "IgnoreCertificate", NativeFreeRdp.FreeRDP_IgnoreCertificate, Config.SuppressCertWarnings);

        if (!string.IsNullOrWhiteSpace(gwHost))
        {
            SetSettingString(settings, "GatewayHostname", NativeFreeRdp.FreeRDP_GatewayHostname, gwHost);
            SetSettingUint(settings, "GatewayPort", NativeFreeRdp.FreeRDP_GatewayPort, (uint)gwPort);
            SetSettingUint(settings, "GatewayUsageMethod", NativeFreeRdp.FreeRDP_GatewayUsageMethod, 1);

            SetSettingBool(settings, "GatewayUseSameCredentials", 0, true);
            if (!string.IsNullOrEmpty(cleanUser))
            {
                SetSettingString(settings, "GatewayUsername", NativeFreeRdp.FreeRDP_GatewayUsername, cleanUser);
            }
            SetSettingString(settings, "GatewayDomain", NativeFreeRdp.FreeRDP_GatewayDomain, cleanDomain ?? "");
            SetSettingPasswordChars(settings, Config.PasswordChars, "GatewayPassword", NativeFreeRdp.FreeRDP_GatewayPassword);
        }
    }

    private void ApplySettings()
    {
        ApplySettingsTo(_settings);
    }

    private bool OnPreConnect(IntPtr instance)
    {
        IntPtr s = IntPtr.Zero;
        if (instance != IntPtr.Zero)
        {
            s = Marshal.ReadIntPtr(instance, 18 * IntPtr.Size);
        }
        if (s == IntPtr.Zero && _context != IntPtr.Zero)
        {
            s = Marshal.ReadIntPtr(_context, 40 * IntPtr.Size);
        }
        if (s == IntPtr.Zero) s = _settings;

        if (s != IntPtr.Zero)
        {
            ApplySettingsTo(s);

            if (_context != IntPtr.Zero)
            {
                try
                {
                    IntPtr channels = Marshal.ReadIntPtr(_context, 36 * IntPtr.Size);
                    if (channels != IntPtr.Zero)
                    {
                        int res = NativeFreeRdp.freerdp_client_load_addins(channels, s);
                        AppLog.Info($"freerdp_client_load_addins returned: {res}");
                        SubscribeChannelEvents();
                    }
                }
                catch (Exception addinEx)
                {
                    AppLog.Warn("freerdp_client_load_addins error: " + addinEx.Message);
                }
            }
        }
        return true;
    }

    private bool OnAuthenticate(IntPtr instance, ref IntPtr username, ref IntPtr password, ref IntPtr domain)
    {
        try
        {
            if ((Config.PasswordChars == null || Config.PasswordChars.Length == 0) && CredentialPrompt != null)
            {
                string shownUser = string.IsNullOrEmpty(Config.Domain) ? Config.Username : Config.Domain + "\\" + Config.Username;
                var answer = CredentialPrompt(shownUser);
                if (answer == null)
                {
                    CredentialsCancelled = true;
                    return false;
                }
                var (u, d) = SplitUserAndDomain(answer.Value.User, "");
                Config.Username = u;
                Config.Domain = d;
                Config.PasswordChars = answer.Value.Password;
            }

            var (cleanUser, cleanDomain) = SplitUserAndDomain(Config.Username, Config.Domain);

            if (!string.IsNullOrEmpty(cleanUser))
            {
                username = Marshal.StringToCoTaskMemUTF8(cleanUser);
            }
            if (!string.IsNullOrEmpty(cleanDomain))
            {
                domain = Marshal.StringToCoTaskMemUTF8(cleanDomain);
            }
            if (Config.PasswordChars != null && Config.PasswordChars.Length > 0)
            {
                password = AllocUtf8FromChars(Config.PasswordChars, out _);
            }
        }
        catch (Exception ex)
        {
            AppLog.Warn("OnAuthenticate warning: " + ex.GetType().Name);
        }
        return true;
    }

    private bool OnPostConnect(IntPtr instance)
    {
        bool gdiOk = NativeFreeRdp.gdi_init(instance, NativeFreeRdp.PIXEL_FORMAT_RGBA32);
        if (!gdiOk)
        {
            gdiOk = NativeFreeRdp.gdi_init(instance, NativeFreeRdp.PIXEL_FORMAT_BGRA32);
        }
        if (!gdiOk)
        {
            gdiOk = NativeFreeRdp.gdi_init(instance, NativeFreeRdp.PIXEL_FORMAT_BGRX32);
        }
        AppLog.Info($"FreeRDP gdi_init status: {gdiOk}");

        if (_input == IntPtr.Zero && _context != IntPtr.Zero)
        {
            _input = ResolveInput(instance, _context, _settings);
        }

        IntPtr update = _update;
        if (update == IntPtr.Zero && _context != IntPtr.Zero)
        {
            _update = ResolveUpdate(instance, _context, _settings);
            update = _update;
        }

        if (update != IntPtr.Zero)
        {
            Marshal.WriteIntPtr(update, 72, Marshal.GetFunctionPointerForDelegate(_beginPaint));
            Marshal.WriteIntPtr(update, 80, Marshal.GetFunctionPointerForDelegate(_endPaint));

            try
            {
                IntPtr fpPointerSystem = Marshal.GetFunctionPointerForDelegate(_pointerSystem);
                bool hooked = false;

                for (int i = 20; i <= 26; i++)
                {
                    IntPtr cand = Marshal.ReadIntPtr(update, i * IntPtr.Size);
                    if (cand != IntPtr.Zero && cand != update && cand != _context && IsValidContextBacklink(cand, _context))
                    {
                        Marshal.WriteIntPtr(cand, 80, fpPointerSystem);
                        Marshal.WriteIntPtr(cand, 16, fpPointerSystem);
                        hooked = true;
                        break;
                    }
                }

                if (!hooked)
                {
                    for (int i = 15; i <= 32; i++)
                    {
                        IntPtr cand = Marshal.ReadIntPtr(update, i * IntPtr.Size);
                        if (cand != IntPtr.Zero && cand != update && cand != _context && IsValidContextBacklink(cand, _context))
                        {
                            Marshal.WriteIntPtr(cand, 80, fpPointerSystem);
                            Marshal.WriteIntPtr(cand, 16, fpPointerSystem);
                            break;
                        }
                    }
                }
            }
            catch (Exception ex)
            {
                AppLog.Warn($"FreeRDP failed hooking PointerSystem: {ex.GetType().Name}");
            }
        }

        return true;
    }

    private bool OnPointerSystem(IntPtr context, ref NativeFreeRdp.POINTER_SYSTEM_UPDATE pointer_system)
    {
        try
        {
            uint type = pointer_system.type;
            PointerTypeChanged?.Invoke(type);
        }
        catch { }
        return true;
    }

    private void OnPostDisconnect(IntPtr instance) { }

    private uint OnVerifyCertificate(
        IntPtr instance,
        string commonName,
        string subject,
        string issuer,
        string fingerprint,
        bool hostMismatch)
        => DecideCertificate(Config.Host, 0, fingerprint);

    private uint OnVerifyCertificateEx(
        IntPtr instance,
        string host,
        ushort port,
        string commonName,
        string subject,
        string issuer,
        string fingerprint,
        uint flags)
        => DecideCertificate(string.IsNullOrEmpty(host) ? Config.Host : host, port, fingerprint);

    private bool IsGatewayCertificate(string host, int port)
    {
        string? gw = Config.GatewayHost?.Trim();
        if (string.IsNullOrEmpty(gw) || !string.Equals(host, gw, StringComparison.OrdinalIgnoreCase)) return false;
        bool sameAsTarget = string.Equals(host, Config.Host?.Trim(), StringComparison.OrdinalIgnoreCase);
        return !sameAsTarget || port == Config.GatewayPort;
    }

    private uint DecideCertificate(string host, int port, string? fingerprint)
    {
        if (Config.SuppressCertWarnings) return 2;

        string seen = NormalizeFingerprint(fingerprint);
        if (seen.Length == 0) return 0;

        bool isGateway = IsGatewayCertificate(host, port);
        string pinned = NormalizeFingerprint(isGateway ? Config.PinnedGatewayFingerprint : Config.PinnedFingerprint);
        if (pinned.Length > 0 && string.Equals(pinned, seen, StringComparison.Ordinal)) return 2;

        var prompt = CertificatePrompt;
        if (prompt == null) return 0;

        bool trusted;
        try { trusted = prompt(host, fingerprint!, pinned.Length > 0); }
        catch { trusted = false; }
        if (!trusted) return 0;

        if (isGateway) Config.PinnedGatewayFingerprint = seen;
        else Config.PinnedFingerprint = seen;
        try { CertificateTrusted?.Invoke(seen, isGateway); } catch { }
        return 2;
    }

    public static string NormalizeFingerprint(string? fingerprint)
        => string.IsNullOrWhiteSpace(fingerprint)
            ? ""
            : new string(fingerprint.Where(Uri.IsHexDigit).Select(char.ToUpperInvariant).ToArray());

    private const int GdiPrimaryOffset = 40;
    private const int GdiBitmapHdcOffset = 288;
    private const int GdiDcHwndOffset = 48;
    private const int GdiWndNinvalidOffset = 4;
    private const int GdiWndInvalidOffset = 8;

    private static IntPtr GetInvalidRegion(IntPtr gdi, out IntPtr hwnd)
    {
        hwnd = IntPtr.Zero;
        if (IntPtr.Size != 8 || gdi == IntPtr.Zero) return IntPtr.Zero;
        IntPtr primary = Marshal.ReadIntPtr(gdi, GdiPrimaryOffset);
        if (primary == IntPtr.Zero) return IntPtr.Zero;
        IntPtr hdc = Marshal.ReadIntPtr(primary, GdiBitmapHdcOffset);
        if (hdc == IntPtr.Zero) return IntPtr.Zero;
        hwnd = Marshal.ReadIntPtr(hdc, GdiDcHwndOffset);
        if (hwnd == IntPtr.Zero) return IntPtr.Zero;
        return Marshal.ReadIntPtr(hwnd, GdiWndInvalidOffset);
    }

    private bool OnBeginPaint(IntPtr context)
    {
        if (_isDisposed || context == IntPtr.Zero) return true;
        try
        {
            IntPtr gdi = Marshal.ReadIntPtr(context, 33 * IntPtr.Size);
            IntPtr invalid = GetInvalidRegion(gdi, out IntPtr hwnd);
            if (invalid != IntPtr.Zero)
            {
                Marshal.WriteInt32(invalid, 20, 1);
                Marshal.WriteInt32(hwnd, GdiWndNinvalidOffset, 0);
            }
        }
        catch (Exception ex)
        {
            AppLog.Warn("OnBeginPaint exception: " + ex.GetType().Name);
        }
        return true;
    }

    private bool OnEndPaint(IntPtr context)
    {
        if (_isDisposed || context == IntPtr.Zero) return true;

        try
        {
            IntPtr gdi = Marshal.ReadIntPtr(context, 33 * IntPtr.Size);
            if (gdi != IntPtr.Zero)
            {
                int w = Marshal.ReadInt32(gdi, 8);
                int h = Marshal.ReadInt32(gdi, 12);
                int stride = Marshal.ReadInt32(gdi, 16);
                IntPtr buffer = Marshal.ReadIntPtr(gdi, 64);

                if (w > 0 && h > 0 && buffer != IntPtr.Zero && stride > 0)
                {
                    RemoteWidth = w;
                    RemoteHeight = h;
                    int dx = 0, dy = 0, dw = w, dh = h;
                    IntPtr invalid = GetInvalidRegion(gdi, out _);
                    if (invalid != IntPtr.Zero)
                    {
                        if (Marshal.ReadInt32(invalid, 20) != 0) return true;
                        int rx = Marshal.ReadInt32(invalid, 4);
                        int ry = Marshal.ReadInt32(invalid, 8);
                        int rw = Marshal.ReadInt32(invalid, 12);
                        int rh = Marshal.ReadInt32(invalid, 16);
                        int x1 = Math.Clamp(rx, 0, w), y1 = Math.Clamp(ry, 0, h);
                        int x2 = Math.Clamp(rx + rw, 0, w), y2 = Math.Clamp(ry + rh, 0, h);
                        if (x2 > x1 && y2 > y1) { dx = x1; dy = y1; dw = x2 - x1; dh = y2 - y1; }
                    }
                    FramebufferUpdated?.Invoke(new FrameUpdate(dx, dy, dw, dh, w, h, buffer, stride));
                }
            }
        }
        catch (Exception ex)
        {
            AppLog.Warn("OnEndPaint exception: " + ex.GetType().Name);
        }

        return true;
    }

    public void RequestRedraw()
    {
        if (_isDisposed) return;
        lock (_nativeGate)
        {
            if (!_nativeAlive || _context == IntPtr.Zero) return;
            RequestRedrawLocked();
        }
    }

    private void RequestRedrawLocked()
    {
        try
        {
            IntPtr gdi = Marshal.ReadIntPtr(_context, 33 * IntPtr.Size);
            if (gdi != IntPtr.Zero)
            {
                int w = Marshal.ReadInt32(gdi, 8);
                int h = Marshal.ReadInt32(gdi, 12);
                int stride = Marshal.ReadInt32(gdi, 16);
                IntPtr buffer = Marshal.ReadIntPtr(gdi, 64);
                if (w > 0 && h > 0 && buffer != IntPtr.Zero && stride > 0)
                {
                    RemoteWidth = w;
                    RemoteHeight = h;
                    FramebufferUpdated?.Invoke(new FrameUpdate(0, 0, w, h, w, h, buffer, stride));
                }
            }
        }
        catch (Exception ex)
        {
            AppLog.Warn("RequestRedraw exception: " + ex.GetType().Name);
        }
    }

    private IntPtr EnsureInputResolved()
    {
        if (!_nativeAlive) return IntPtr.Zero;
        if (_input == IntPtr.Zero && _context != IntPtr.Zero)
        {
            _input = ResolveInput(_instance, _context, _settings);
        }
        return _input;
    }

    private void WithInput(Action<IntPtr> send)
    {
        if (!IsConnected || _isDisposed) return;
        lock (_nativeGate)
        {
            IntPtr input = EnsureInputResolved();
            if (input == IntPtr.Zero || !IsConnected) return;
            send(input);
        }
    }

    public void SendMouseMove(ushort x, ushort y)
        => WithInput(input => NativeFreeRdp.freerdp_input_send_mouse_event(input, NativeFreeRdp.PTR_FLAGS_MOVE, x, y));

    public void SendMouseButton(ushort buttonFlag, bool down, ushort x, ushort y)
    {
        ushort flags = (ushort)(buttonFlag | (down ? NativeFreeRdp.PTR_FLAGS_DOWN : 0));
        WithInput(input => NativeFreeRdp.freerdp_input_send_mouse_event(input, flags, x, y));
    }

    public void SendMouseWheel(bool up, ushort step, ushort x, ushort y)
    {
        ushort flags = (ushort)(NativeFreeRdp.PTR_FLAGS_WHEEL | (up ? 0 : NativeFreeRdp.PTR_FLAGS_WHEEL_NEGATIVE) | (step & 0xFF));
        WithInput(input => NativeFreeRdp.freerdp_input_send_mouse_event(input, flags, x, y));
    }

    public void SendKeyboardScanCode(ushort code, bool down, bool extended)
    {
        ushort flags = (ushort)((down ? NativeFreeRdp.KBD_FLAGS_DOWN : NativeFreeRdp.KBD_FLAGS_RELEASE) | (extended ? NativeFreeRdp.KBD_FLAGS_EXTENDED : 0));
        WithInput(input => NativeFreeRdp.freerdp_input_send_keyboard_event(input, flags, code));
    }

    public void SendUnicodeChar(char c)
        => WithInput(input =>
        {
            NativeFreeRdp.freerdp_input_send_unicode_keyboard_event(input, 0, (ushort)c);
            NativeFreeRdp.freerdp_input_send_unicode_keyboard_event(input, NativeFreeRdp.KBD_FLAGS_RELEASE, (ushort)c);
        });

    public const int MaxReconnectAttempts = 5;
    private static readonly TimeSpan NetworkWaitLimit = TimeSpan.FromMinutes(2);

    private static bool IsNetworkAvailable()
    {
        try
        {
            var cm = global::Android.App.Application.Context.GetSystemService(global::Android.Content.Context.ConnectivityService)
                as global::Android.Net.ConnectivityManager;
            var network = cm?.ActiveNetwork;
            if (cm == null || network == null) return false;
            var caps = cm.GetNetworkCapabilities(network);
            return caps != null && caps.HasCapability(global::Android.Net.NetCapability.Internet);
        }
        catch
        {
            return true;
        }
    }

    private bool WaitForNetwork(TimeSpan limit)
    {
        if (IsNetworkAvailable()) return true;
        try { WaitingForNetwork?.Invoke(); } catch { }
        long until = Environment.TickCount64 + (long)limit.TotalMilliseconds;
        while (!_stopRequested && !_isDisposed && Environment.TickCount64 < until)
        {
            Thread.Sleep(500);
            if (IsNetworkAvailable())
            {
                Thread.Sleep(1500);
                return !_stopRequested && !_isDisposed;
            }
        }
        return false;
    }

    private bool TryAutoReconnect()
    {
        IsConnected = false;
        for (int attempt = 1; attempt <= MaxReconnectAttempts; attempt++)
        {
            if (_stopRequested || _isDisposed) return false;
            if (!WaitForNetwork(NetworkWaitLimit)) return false;
            try { Reconnecting?.Invoke(attempt, MaxReconnectAttempts); } catch { }
            bool ok = false;
            try { ok = NativeFreeRdp.freerdp_reconnect(_instance); } catch (Exception ex) { AppLog.Warn("freerdp_reconnect: " + ex.GetType().Name); }
            if (ok && !_stopRequested)
            {
                IsConnected = true;
                ErrorInfo = 0;
                try { Reconnected?.Invoke(); } catch { }
                RequestRedrawLocked();
                return true;
            }
            for (int i = 0; i < 30 && !_stopRequested && !_isDisposed; i++) Thread.Sleep(100);
        }
        return false;
    }

    public void Disconnect()
    {
        if (_stopRequested) return;
        _stopRequested = true;

        lock (_nativeGate)
        {
            if (_nativeAlive && _instance != IntPtr.Zero)
            {
                try { NativeFreeRdp.freerdp_abort_connect(_instance); } catch (Exception ex) { AppLog.Warn("freerdp_abort_connect: " + ex.GetType().Name); }
            }
        }
    }

    private void CleanupNative()
    {
        lock (_clipLock)
        {
            _cliprdr = IntPtr.Zero;
            _clipboardReady = false;
        }
        lock (_nativeGate)
        {
            _nativeAlive = false;
            if (_instance != IntPtr.Zero)
            {
                try { NativeFreeRdp.gdi_free(_instance); } catch { }
                try { NativeFreeRdp.freerdp_context_free(_instance); } catch { }
                try { NativeFreeRdp.freerdp_free(_instance); } catch { }
                _instance = IntPtr.Zero;
                _context = IntPtr.Zero;
                _settings = IntPtr.Zero;
                _input = IntPtr.Zero;
                _update = IntPtr.Zero;
            }
            _subscribedPubSub = IntPtr.Zero;
        }
    }

    public void Dispose()
    {
        if (_isDisposed) return;
        _isDisposed = true;
        Disconnect();
    }
}
