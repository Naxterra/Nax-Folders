using System.Runtime.InteropServices;

namespace NaxFolders.Native;

/// <summary>
/// A Win32 popup menu, so the app's menus look like the shell menus they are mixed with. Shell menu commands use ids
/// from 1 to <see cref="FirstOwnId"/> - 1; the app's own items use ids from <see cref="FirstOwnId"/> up.
/// </summary>
internal sealed class NativeMenu : IDisposable
{
    public const uint FirstOwnId = 0x8000;
    public const uint LastShellId = FirstOwnId - 1;

    private readonly Dictionary<uint, Action> _actions;
    private readonly Counter _next;
    private readonly bool _owner;

    public IntPtr Handle { get; }

    public NativeMenu() : this(Win32.CreatePopupMenu(), [], new Counter(), owner: true)
    {
    }

    private NativeMenu(IntPtr handle, Dictionary<uint, Action> actions, Counter next, bool owner)
    {
        Handle = handle;
        _actions = actions;
        _next = next;
        _owner = owner;
    }

    public int Count => Win32.GetMenuItemCount(Handle);

    public void Add(string text, Action action, bool isChecked = false, bool enabled = true, int position = -1)
    {
        uint id = _next.Value++;
        _actions[id] = action;
        uint flags = Win32.MF_STRING | (isChecked ? Win32.MF_CHECKED : 0) | (enabled ? 0 : Win32.MF_GRAYED);
        Insert(flags, (UIntPtr)id, text, position);
    }

    public NativeMenu AddSubmenu(string text, bool enabled = true, int position = -1)
    {
        IntPtr sub = Win32.CreatePopupMenu();
        Insert(Win32.MF_POPUP | (enabled ? 0 : Win32.MF_GRAYED), (UIntPtr)(ulong)sub, text, position);
        // The submenu is destroyed together with this menu.
        return new NativeMenu(sub, _actions, _next, owner: false);
    }

    public void AddSeparator(int position = -1) => Insert(Win32.MF_SEPARATOR, UIntPtr.Zero, null, position);

    private void Insert(uint flags, UIntPtr id, string? text, int position)
    {
        if (position < 0) Win32.AppendMenu(Handle, flags, id, text);
        else Win32.InsertMenu(Handle, (uint)position, flags | Win32.MF_BYPOSITION, id, text);
    }

    /// <summary>Shows the menu at a screen point and returns the chosen command id, or 0.</summary>
    public uint Track(IntPtr owner, int x, int y)
    {
        Win32.SetForegroundWindow(owner);
        uint command = Win32.TrackPopupMenuEx(Handle, Win32.TPM_RETURNCMD | Win32.TPM_RIGHTBUTTON, x, y, owner, IntPtr.Zero);
        Win32.PostMessage(owner, Win32.WM_NULL, IntPtr.Zero, IntPtr.Zero);
        return command;
    }

    /// <summary>Runs the app's own action for a command id. Returns false for shell commands and for 0.</summary>
    public bool Run(uint command)
    {
        if (!_actions.TryGetValue(command, out Action? action)) return false;
        action();
        return true;
    }

    /// <summary>Shows the menu and runs the chosen action.</summary>
    public void ShowAndRun(IntPtr owner, int x, int y) => Run(Track(owner, x, y));

    public void Dispose()
    {
        if (_owner) Win32.DestroyMenu(Handle);
    }

    private sealed class Counter
    {
        public uint Value = FirstOwnId;
    }
}

/// <summary>
/// The shell context menu that is open right now. Submenus such as "New", "Send to" and "Open with" are filled by the
/// shell only when the owner window forwards menu messages, which every window of this app does through
/// <see cref="TryHandle"/>.
/// </summary>
internal static class ShellMenuHost
{
    private static object? s_active;

    public static void Begin(IContextMenu menu) => s_active = menu;

    public static void End() => s_active = null;

    public static bool TryHandle(int message, IntPtr wParam, IntPtr lParam, out IntPtr result)
    {
        result = IntPtr.Zero;
        if (s_active is null) return false;
        if (message is not (Win32.WM_INITMENUPOPUP or Win32.WM_DRAWITEM or Win32.WM_MEASUREITEM or Win32.WM_MENUCHAR)) return false;
        try
        {
            if (s_active is IContextMenu3 menu3)
            {
                return menu3.HandleMenuMsg2((uint)message, wParam, lParam, out result) == 0;
            }
            if (s_active is IContextMenu2 menu2)
            {
                return menu2.HandleMenuMsg((uint)message, wParam, lParam) == 0;
            }
        }
        catch (COMException)
        {
        }
        return false;
    }
}
