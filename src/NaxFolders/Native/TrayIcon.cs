using System.Runtime.InteropServices;

namespace NaxFolders.Native;

/// <summary>The notification area icon. Its messages arrive at the app's hidden message window.</summary>
internal sealed class TrayIcon : IDisposable
{
    public const int CallbackMessage = Win32.WM_APP + 1;

    private const int NIM_ADD = 0;
    private const int NIM_MODIFY = 1;
    private const int NIM_DELETE = 2;
    private const int NIM_SETVERSION = 4;
    private const uint NIF_MESSAGE = 0x1;
    private const uint NIF_ICON = 0x2;
    private const uint NIF_TIP = 0x4;
    private const uint NIF_INFO = 0x10;
    private const uint NIF_SHOWTIP = 0x80;
    private const uint NIIF_INFO = 0x1;
    private const uint NIIF_WARNING = 0x2;
    private const int NOTIFYICON_VERSION_4 = 4;

    private readonly IntPtr _window;
    private readonly IntPtr _icon;
    private readonly string _tip;
    private bool _added;

    public TrayIcon(IntPtr window, string tip)
    {
        _window = window;
        _tip = tip;
        int size = Win32.GetSystemMetrics(49 /* SM_CXSMICON */);
        // The .NET SDK embeds the application icon under resource id 32512.
        if (Win32.LoadIconWithScaleDown(Win32.GetModuleHandle(null), new IntPtr(32512), size, size, out _icon) != 0)
            _icon = IntPtr.Zero;
        Add();
    }

    /// <summary>Adds the icon again, for example after Explorer restarted.</summary>
    public void Add()
    {
        NOTIFYICONDATA data = Data(NIF_MESSAGE | NIF_ICON | NIF_TIP | NIF_SHOWTIP);
        Shell_NotifyIcon(NIM_DELETE, ref data);
        _added = Shell_NotifyIcon(NIM_ADD, ref data);
        data.uVersion = NOTIFYICON_VERSION_4;
        Shell_NotifyIcon(NIM_SETVERSION, ref data);
    }

    public void ShowBalloon(string title, string text, bool warning = false)
    {
        if (!_added) return;
        NOTIFYICONDATA data = Data(NIF_INFO);
        data.szInfoTitle = title;
        data.szInfo = text;
        data.dwInfoFlags = warning ? NIIF_WARNING : NIIF_INFO;
        Shell_NotifyIcon(NIM_MODIFY, ref data);
    }

    /// <summary>The mouse event of a callback message (version 4 puts it in the low word of lParam).</summary>
    public static int EventOf(IntPtr lParam) => (int)((long)lParam & 0xFFFF);

    private NOTIFYICONDATA Data(uint flags) => new()
    {
        cbSize = Marshal.SizeOf<NOTIFYICONDATA>(),
        hWnd = _window,
        uID = 1,
        uFlags = flags,
        uCallbackMessage = CallbackMessage,
        hIcon = _icon,
        szTip = _tip,
        szInfo = "",
        szInfoTitle = "",
    };

    public void Dispose()
    {
        NOTIFYICONDATA data = Data(0);
        Shell_NotifyIcon(NIM_DELETE, ref data);
        if (_icon != IntPtr.Zero) Win32.DestroyIcon(_icon);
    }

    [StructLayout(LayoutKind.Sequential, CharSet = CharSet.Unicode)]
    private struct NOTIFYICONDATA
    {
        public int cbSize;
        public IntPtr hWnd;
        public uint uID;
        public uint uFlags;
        public int uCallbackMessage;
        public IntPtr hIcon;
        [MarshalAs(UnmanagedType.ByValTStr, SizeConst = 128)]
        public string szTip;
        public uint dwState;
        public uint dwStateMask;
        [MarshalAs(UnmanagedType.ByValTStr, SizeConst = 256)]
        public string szInfo;
        public int uVersion;
        [MarshalAs(UnmanagedType.ByValTStr, SizeConst = 64)]
        public string szInfoTitle;
        public uint dwInfoFlags;
        public Guid guidItem;
        public IntPtr hBalloonIcon;
    }

    [DllImport("shell32.dll", CharSet = CharSet.Unicode)]
    private static extern bool Shell_NotifyIcon(int message, ref NOTIFYICONDATA data);
}
