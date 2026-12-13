using System;
using System.Runtime.InteropServices;
using System.Text;
using RDPVault.Android.Platform;

namespace RDPVault.Android.Rdp;

public sealed partial class FreeRdpSession
{
    private const string ChannelNameCliprdr = "cliprdr";
    private const string ChannelNameRdpgfx = "Microsoft::Windows::RDS::Graphics";

    private const int ContextSlotPubSub = 18;
    private const int ContextSlotGdi = 33;

    private const int ClipSlotServerCapabilities = 2;
    private const int ClipSlotClientCapabilities = 3;
    private const int ClipSlotMonitorReady = 4;
    private const int ClipSlotClientFormatList = 6;
    private const int ClipSlotServerFormatList = 7;
    private const int ClipSlotClientFormatListResponse = 8;
    private const int ClipSlotServerFormatListResponse = 9;
    private const int ClipSlotClientFormatDataRequest = 14;
    private const int ClipSlotServerFormatDataRequest = 15;
    private const int ClipSlotClientFormatDataResponse = 16;
    private const int ClipSlotServerFormatDataResponse = 17;
    private const int ClipSlotRdpContext = 23;

    private const ushort CB_FORMAT_LIST = 0x0002;
    private const ushort CB_FORMAT_LIST_RESPONSE = 0x0003;
    private const ushort CB_FORMAT_DATA_REQUEST = 0x0004;
    private const ushort CB_FORMAT_DATA_RESPONSE = 0x0005;
    private const ushort CB_RESPONSE_OK = 0x0001;
    private const ushort CB_RESPONSE_FAIL = 0x0002;
    private const ushort CB_CAPSTYPE_GENERAL = 0x0001;
    private const uint CB_CAPS_VERSION_2 = 0x0002;
    private const uint CB_USE_LONG_FORMAT_NAMES = 0x0002;
    private const uint CF_UNICODETEXT = 13;
    private const int MaxClipboardChars = 1_000_000;

    [UnmanagedFunctionPointer(CallingConvention.Cdecl)]
    private delegate void ChannelEventHandler(IntPtr context, IntPtr eventArgs);

    [UnmanagedFunctionPointer(CallingConvention.Cdecl)]
    private delegate uint CliprdrCallback(IntPtr cliprdr, IntPtr pdu);

    private ChannelEventHandler? _onChannelConnected;
    private ChannelEventHandler? _onChannelDisconnected;
    private IntPtr _subscribedPubSub;

    private CliprdrCallback? _clipServerCapabilities;
    private CliprdrCallback? _clipMonitorReady;
    private CliprdrCallback? _clipServerFormatList;
    private CliprdrCallback? _clipServerFormatListResponse;
    private CliprdrCallback? _clipServerFormatDataRequest;
    private CliprdrCallback? _clipServerFormatDataResponse;

    private readonly object _clipLock = new();
    private IntPtr _cliprdr;
    private bool _clipboardReady;
    private string? _lastRemoteClipboardText;

    public Func<string?>? LocalClipboardProvider { get; set; }

    private void SubscribeChannelEvents()
    {
        if (_context == IntPtr.Zero || _subscribedPubSub != IntPtr.Zero) return;
        try
        {
            IntPtr pubSub = Marshal.ReadIntPtr(_context, ContextSlotPubSub * IntPtr.Size);
            if (pubSub == IntPtr.Zero) return;
            _onChannelConnected ??= OnChannelConnected;
            _onChannelDisconnected ??= OnChannelDisconnected;
            NativeFreeRdp.PubSub_Subscribe(pubSub, "ChannelConnected", Marshal.GetFunctionPointerForDelegate(_onChannelConnected));
            NativeFreeRdp.PubSub_Subscribe(pubSub, "ChannelDisconnected", Marshal.GetFunctionPointerForDelegate(_onChannelDisconnected));
            _subscribedPubSub = pubSub;
        }
        catch (Exception ex)
        {
            AppLog.Warn("Channel events not subscribed: " + ex.GetType().Name);
        }
    }

    private static (string? Name, IntPtr Interface) ReadChannelEvent(IntPtr e)
    {
        if (e == IntPtr.Zero) return (null, IntPtr.Zero);
        IntPtr namePtr = Marshal.ReadIntPtr(e, 2 * IntPtr.Size);
        IntPtr iface = Marshal.ReadIntPtr(e, 3 * IntPtr.Size);
        string? name = namePtr != IntPtr.Zero ? Marshal.PtrToStringUTF8(namePtr) : null;
        return (name, iface);
    }

    private void OnChannelConnected(IntPtr context, IntPtr e)
    {
        try
        {
            var (name, iface) = ReadChannelEvent(e);
            if (iface == IntPtr.Zero || name == null) return;

            if (name == ChannelNameRdpgfx)
            {
                IntPtr gdi = _context != IntPtr.Zero ? Marshal.ReadIntPtr(_context, ContextSlotGdi * IntPtr.Size) : IntPtr.Zero;
                bool ok = gdi != IntPtr.Zero && NativeFreeRdp.gdi_graphics_pipeline_init(gdi, iface);
                AppLog.Info($"Graphics pipeline init: {ok}");
            }
            else if (name == ChannelNameCliprdr && Config.AllowClipboard)
            {
                AttachClipboard(iface);
            }
        }
        catch (Exception ex)
        {
            AppLog.Warn("ChannelConnected handler: " + ex.GetType().Name);
        }
    }

    private void OnChannelDisconnected(IntPtr context, IntPtr e)
    {
        try
        {
            var (name, iface) = ReadChannelEvent(e);
            if (iface == IntPtr.Zero || name == null) return;

            if (name == ChannelNameRdpgfx)
            {
                IntPtr gdi = _context != IntPtr.Zero ? Marshal.ReadIntPtr(_context, ContextSlotGdi * IntPtr.Size) : IntPtr.Zero;
                if (gdi != IntPtr.Zero) NativeFreeRdp.gdi_graphics_pipeline_uninit(gdi, iface);
            }
            else if (name == ChannelNameCliprdr)
            {
                lock (_clipLock)
                {
                    if (_cliprdr == iface)
                    {
                        _cliprdr = IntPtr.Zero;
                        _clipboardReady = false;
                    }
                }
            }
        }
        catch (Exception ex)
        {
            AppLog.Warn("ChannelDisconnected handler: " + ex.GetType().Name);
        }
    }

    private static IntPtr Slot(IntPtr ctx, int slot) => Marshal.ReadIntPtr(ctx, slot * IntPtr.Size);

    private void AttachClipboard(IntPtr ctx)
    {
        if (Slot(ctx, ClipSlotRdpContext) != _context ||
            Slot(ctx, ClipSlotClientCapabilities) == IntPtr.Zero ||
            Slot(ctx, ClipSlotClientFormatList) == IntPtr.Zero ||
            Slot(ctx, ClipSlotClientFormatListResponse) == IntPtr.Zero ||
            Slot(ctx, ClipSlotClientFormatDataRequest) == IntPtr.Zero ||
            Slot(ctx, ClipSlotClientFormatDataResponse) == IntPtr.Zero)
        {
            AppLog.Warn("Clipboard channel layout not recognised; clipboard sharing disabled for this session.");
            return;
        }

        _clipServerCapabilities ??= (_, _) => 0;
        _clipServerFormatListResponse ??= (_, _) => 0;
        _clipMonitorReady ??= OnClipMonitorReady;
        _clipServerFormatList ??= OnClipServerFormatList;
        _clipServerFormatDataRequest ??= OnClipServerFormatDataRequest;
        _clipServerFormatDataResponse ??= OnClipServerFormatDataResponse;

        Marshal.WriteIntPtr(ctx, ClipSlotServerCapabilities * IntPtr.Size, Marshal.GetFunctionPointerForDelegate(_clipServerCapabilities));
        Marshal.WriteIntPtr(ctx, ClipSlotMonitorReady * IntPtr.Size, Marshal.GetFunctionPointerForDelegate(_clipMonitorReady));
        Marshal.WriteIntPtr(ctx, ClipSlotServerFormatList * IntPtr.Size, Marshal.GetFunctionPointerForDelegate(_clipServerFormatList));
        Marshal.WriteIntPtr(ctx, ClipSlotServerFormatListResponse * IntPtr.Size, Marshal.GetFunctionPointerForDelegate(_clipServerFormatListResponse));
        Marshal.WriteIntPtr(ctx, ClipSlotServerFormatDataRequest * IntPtr.Size, Marshal.GetFunctionPointerForDelegate(_clipServerFormatDataRequest));
        Marshal.WriteIntPtr(ctx, ClipSlotServerFormatDataResponse * IntPtr.Size, Marshal.GetFunctionPointerForDelegate(_clipServerFormatDataResponse));

        lock (_clipLock)
        {
            _cliprdr = ctx;
            _clipboardReady = false;
        }
        AppLog.Info("Clipboard channel attached.");
    }

    private static uint CallClient(IntPtr ctx, int slot, IntPtr pdu)
    {
        IntPtr fn = Slot(ctx, slot);
        if (fn == IntPtr.Zero) return 1;
        var call = Marshal.GetDelegateForFunctionPointer<CliprdrCallback>(fn);
        return call(ctx, pdu);
    }

    private static void WriteHeader(IntPtr pdu, ushort msgType, ushort msgFlags, uint dataLen)
    {
        Marshal.WriteInt16(pdu, 0, (short)msgType);
        Marshal.WriteInt16(pdu, 2, (short)msgFlags);
        Marshal.WriteInt32(pdu, 4, (int)dataLen);
    }

    private uint OnClipMonitorReady(IntPtr ctx, IntPtr pdu)
    {
        try
        {
            IntPtr caps = Marshal.AllocHGlobal(24);
            IntPtr general = Marshal.AllocHGlobal(12);
            try
            {
                WriteHeader(caps, 0x0007, 0, 0);
                Marshal.WriteInt32(caps, 8, 1);
                Marshal.WriteIntPtr(caps, 16, general);
                Marshal.WriteInt16(general, 0, (short)CB_CAPSTYPE_GENERAL);
                Marshal.WriteInt16(general, 2, 12);
                Marshal.WriteInt32(general, 4, (int)CB_CAPS_VERSION_2);
                Marshal.WriteInt32(general, 8, (int)CB_USE_LONG_FORMAT_NAMES);
                CallClient(ctx, ClipSlotClientCapabilities, caps);
            }
            finally
            {
                Marshal.FreeHGlobal(general);
                Marshal.FreeHGlobal(caps);
            }

            lock (_clipLock) _clipboardReady = true;
            SendFormatList(ctx, LocalClipboardProvider?.Invoke() != null);
        }
        catch (Exception ex)
        {
            AppLog.Warn("Clipboard MonitorReady: " + ex.GetType().Name);
        }
        return 0;
    }

    private static void SendFormatList(IntPtr ctx, bool hasText)
    {
        IntPtr list = Marshal.AllocHGlobal(24);
        IntPtr format = Marshal.AllocHGlobal(16);
        try
        {
            WriteHeader(list, CB_FORMAT_LIST, 0, 0);
            Marshal.WriteInt32(list, 8, hasText ? 1 : 0);
            Marshal.WriteIntPtr(list, 16, hasText ? format : IntPtr.Zero);
            Marshal.WriteInt32(format, 0, (int)CF_UNICODETEXT);
            Marshal.WriteIntPtr(format, 8, IntPtr.Zero);
            CallClient(ctx, ClipSlotClientFormatList, list);
        }
        finally
        {
            Marshal.FreeHGlobal(format);
            Marshal.FreeHGlobal(list);
        }
    }

    public void AnnounceLocalClipboard()
    {
        IntPtr ctx;
        lock (_clipLock)
        {
            if (!_clipboardReady || _cliprdr == IntPtr.Zero) return;
            ctx = _cliprdr;
        }
        try
        {
            string? text = LocalClipboardProvider?.Invoke();
            if (text != null && text == _lastRemoteClipboardText) return;
            lock (_nativeGate)
            {
                if (!_nativeAlive || !IsConnected) return;
                lock (_clipLock)
                {
                    if (_cliprdr != ctx) return;
                }
                SendFormatList(ctx, text != null);
            }
        }
        catch (Exception ex)
        {
            AppLog.Warn("Clipboard announce: " + ex.GetType().Name);
        }
    }

    private uint OnClipServerFormatList(IntPtr ctx, IntPtr pdu)
    {
        try
        {
            IntPtr response = Marshal.AllocHGlobal(8);
            try
            {
                WriteHeader(response, CB_FORMAT_LIST_RESPONSE, CB_RESPONSE_OK, 0);
                CallClient(ctx, ClipSlotClientFormatListResponse, response);
            }
            finally
            {
                Marshal.FreeHGlobal(response);
            }

            uint count = (uint)Marshal.ReadInt32(pdu, 8);
            IntPtr formats = Marshal.ReadIntPtr(pdu, 16);
            bool hasText = false;
            for (uint i = 0; i < count && i < 256 && formats != IntPtr.Zero; i++)
            {
                if ((uint)Marshal.ReadInt32(formats, (int)(i * 16)) == CF_UNICODETEXT) { hasText = true; break; }
            }
            if (!hasText) return 0;

            IntPtr request = Marshal.AllocHGlobal(16);
            try
            {
                WriteHeader(request, CB_FORMAT_DATA_REQUEST, 0, 4);
                Marshal.WriteInt32(request, 8, (int)CF_UNICODETEXT);
                CallClient(ctx, ClipSlotClientFormatDataRequest, request);
            }
            finally
            {
                Marshal.FreeHGlobal(request);
            }
        }
        catch (Exception ex)
        {
            AppLog.Warn("Clipboard ServerFormatList: " + ex.GetType().Name);
        }
        return 0;
    }

    private uint OnClipServerFormatDataResponse(IntPtr ctx, IntPtr pdu)
    {
        try
        {
            ushort flags = (ushort)Marshal.ReadInt16(pdu, 2);
            uint len = (uint)Marshal.ReadInt32(pdu, 4);
            IntPtr data = Marshal.ReadIntPtr(pdu, 8);
            if ((flags & CB_RESPONSE_OK) == 0 || data == IntPtr.Zero || len < 2) return 0;

            int byteLen = (int)Math.Min(len, (uint)(MaxClipboardChars * 2));
            byte[] bytes = new byte[byteLen];
            Marshal.Copy(data, bytes, 0, byteLen);
            string text = Encoding.Unicode.GetString(bytes);
            int nul = text.IndexOf('\0');
            if (nul >= 0) text = text[..nul];
            _lastRemoteClipboardText = text;
            RemoteClipboardReceived?.Invoke(text);
        }
        catch (Exception ex)
        {
            AppLog.Warn("Clipboard data response: " + ex.GetType().Name);
        }
        return 0;
    }

    private uint OnClipServerFormatDataRequest(IntPtr ctx, IntPtr pdu)
    {
        IntPtr response = Marshal.AllocHGlobal(16);
        IntPtr data = IntPtr.Zero;
        try
        {
            uint formatId = (uint)Marshal.ReadInt32(pdu, 8);
            string? text = formatId == CF_UNICODETEXT ? LocalClipboardProvider?.Invoke() : null;
            if (text != null && text.Length > MaxClipboardChars) text = text[..MaxClipboardChars];

            if (text == null)
            {
                WriteHeader(response, CB_FORMAT_DATA_RESPONSE, CB_RESPONSE_FAIL, 0);
                Marshal.WriteIntPtr(response, 8, IntPtr.Zero);
            }
            else
            {
                byte[] bytes = Encoding.Unicode.GetBytes(text + "\0");
                data = Marshal.AllocHGlobal(bytes.Length);
                Marshal.Copy(bytes, 0, data, bytes.Length);
                WriteHeader(response, CB_FORMAT_DATA_RESPONSE, CB_RESPONSE_OK, (uint)bytes.Length);
                Marshal.WriteIntPtr(response, 8, data);
            }
            CallClient(ctx, ClipSlotClientFormatDataResponse, response);
        }
        catch (Exception ex)
        {
            AppLog.Warn("Clipboard data request: " + ex.GetType().Name);
        }
        finally
        {
            if (data != IntPtr.Zero) Marshal.FreeHGlobal(data);
            Marshal.FreeHGlobal(response);
        }
        return 0;
    }
}
