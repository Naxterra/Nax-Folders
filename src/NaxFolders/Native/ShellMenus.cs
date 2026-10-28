using System.Runtime.InteropServices;
using System.Windows.Input;

namespace NaxFolders.Native;

/// <summary>Shows shell context menus mixed with the app's own items and invokes shell verbs.</summary>
internal static class ShellMenus
{
    /// <summary>
    /// Shows the shell's menu for the items, followed by the app's own items. A shell verb that
    /// <paramref name="interceptVerb"/> handles (such as rename, which needs the app's inline editor) is not passed on.
    /// </summary>
    public static void ShowItemMenu(IntPtr owner, IReadOnlyList<string> ids, int x, int y, Action<NativeMenu> addOwnItems, Func<string, bool> interceptVerb)
    {
        IContextMenu? shellMenu = ShellItems.GetUIObject<IContextMenu>(ids, owner, ShellNative.IID_IContextMenu);
        try
        {
            using var menu = new NativeMenu();
            bool extended = Keyboard.Modifiers.HasFlag(ModifierKeys.Shift);
            shellMenu?.QueryContextMenu(menu.Handle, 0, 1, NativeMenu.LastShellId, ShellNative.CMF_NORMAL | ShellNative.CMF_CANRENAME | (extended ? ShellNative.CMF_EXTENDEDVERBS : 0));
            if (menu.Count > 0) menu.AddSeparator();
            addOwnItems(menu);
            Run(menu, shellMenu, owner, x, y, interceptVerb);
        }
        finally
        {
            ShellNative.Release(shellMenu);
        }
    }

    /// <summary>Shows the app's own desktop items followed by the shell's desktop background menu.</summary>
    public static void ShowBackgroundMenu(IntPtr owner, int x, int y, Action<NativeMenu> addOwnItems, Action afterShellCommand)
    {
        IContextMenu? shellMenu = ShellItems.GetDesktopBackgroundMenu(owner);
        try
        {
            using var menu = new NativeMenu();
            addOwnItems(menu);
            if (shellMenu is not null)
            {
                menu.AddSeparator();
                shellMenu.QueryContextMenu(menu.Handle, (uint)menu.Count, 1, NativeMenu.LastShellId, ShellNative.CMF_NORMAL);
            }
            if (Run(menu, shellMenu, owner, x, y, _ => false)) afterShellCommand();
        }
        finally
        {
            ShellNative.Release(shellMenu);
        }
    }

    /// <summary>Tracks the menu and runs the choice. Returns true when a shell command ran.</summary>
    private static bool Run(NativeMenu menu, IContextMenu? shellMenu, IntPtr owner, int x, int y, Func<string, bool> interceptVerb)
    {
        uint command;
        if (shellMenu is not null) ShellMenuHost.Begin(shellMenu);
        try
        {
            command = menu.Track(owner, x, y);
        }
        finally
        {
            ShellMenuHost.End();
        }
        if (command == 0 || menu.Run(command) || shellMenu is null) return false;
        uint offset = command - 1;
        string? verb = VerbOf(shellMenu, offset);
        if (verb is not null && interceptVerb(verb)) return false;
        Invoke(shellMenu, offset, null, owner, x, y);
        return true;
    }

    /// <summary>Runs a shell verb such as "delete", "copy", "cut" or "properties" on the items.</summary>
    public static void InvokeVerb(IntPtr owner, IReadOnlyList<string> ids, string verb)
    {
        IContextMenu? shellMenu = ShellItems.GetUIObject<IContextMenu>(ids, owner, ShellNative.IID_IContextMenu);
        if (shellMenu is null) return;
        try
        {
            InvokeOnFreshMenu(shellMenu, verb, owner);
        }
        finally
        {
            ShellNative.Release(shellMenu);
        }
    }

    /// <summary>Runs a verb of the desktop background menu, such as "paste".</summary>
    public static void InvokeBackgroundVerb(IntPtr owner, string verb)
    {
        IContextMenu? shellMenu = ShellItems.GetDesktopBackgroundMenu(owner);
        if (shellMenu is null) return;
        try
        {
            InvokeOnFreshMenu(shellMenu, verb, owner);
        }
        finally
        {
            ShellNative.Release(shellMenu);
        }
    }

    private static void InvokeOnFreshMenu(IContextMenu shellMenu, string verb, IntPtr owner)
    {
        // Several handlers only accept a verb after they filled a menu.
        IntPtr menu = Win32.CreatePopupMenu();
        try
        {
            uint flags = ShellNative.CMF_NORMAL | (Keyboard.Modifiers.HasFlag(ModifierKeys.Shift) ? ShellNative.CMF_EXTENDEDVERBS : 0);
            shellMenu.QueryContextMenu(menu, 0, 1, NativeMenu.LastShellId, flags);
            Win32.GetCursorPos(out Win32.POINT point);
            Invoke(shellMenu, 0, verb, owner, point.X, point.Y);
        }
        finally
        {
            Win32.DestroyMenu(menu);
        }
    }

    private static void Invoke(IContextMenu shellMenu, uint offset, string? verb, IntPtr owner, int x, int y)
    {
        IntPtr verbAnsi = verb is null ? (IntPtr)offset : Marshal.StringToHGlobalAnsi(verb);
        IntPtr verbUnicode = verb is null ? (IntPtr)offset : Marshal.StringToHGlobalUni(verb);
        try
        {
            ModifierKeys modifiers = Keyboard.Modifiers;
            var info = new ShellNative.CMINVOKECOMMANDINFOEX
            {
                cbSize = Marshal.SizeOf<ShellNative.CMINVOKECOMMANDINFOEX>(),
                fMask = ShellNative.CMIC_MASK_UNICODE | ShellNative.CMIC_MASK_PTINVOKE | ShellNative.CMIC_MASK_ASYNCOK
                    | (modifiers.HasFlag(ModifierKeys.Shift) ? ShellNative.CMIC_MASK_SHIFT_DOWN : 0)
                    | (modifiers.HasFlag(ModifierKeys.Control) ? ShellNative.CMIC_MASK_CONTROL_DOWN : 0),
                hwnd = owner,
                lpVerb = verbAnsi,
                lpVerbW = verbUnicode,
                nShow = Win32.SW_SHOWNORMAL,
                ptInvoke = new Win32.POINT { X = x, Y = y },
            };
            int hr = shellMenu.InvokeCommand(ref info);
            if (hr < 0) Services.Log.Write($"Shell command {verb ?? offset.ToString()} failed with 0x{hr:X8}.");
        }
        finally
        {
            if (verb is not null)
            {
                Marshal.FreeHGlobal(verbAnsi);
                Marshal.FreeHGlobal(verbUnicode);
            }
        }
    }

    private static string? VerbOf(IContextMenu shellMenu, uint offset)
    {
        IntPtr buffer = Marshal.AllocHGlobal(512);
        try
        {
            Marshal.WriteInt16(buffer, 0);
            return shellMenu.GetCommandString((UIntPtr)offset, ShellNative.GCS_VERBW, IntPtr.Zero, buffer, 256) == 0 ? Marshal.PtrToStringUni(buffer) : null;
        }
        finally
        {
            Marshal.FreeHGlobal(buffer);
        }
    }
}
