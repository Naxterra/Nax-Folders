using System.Runtime.InteropServices;
using System.Windows;
using System.Windows.Media;
using System.Windows.Media.Imaging;
using Microsoft.Win32;
using NaxFolders.Core.Model;
using ComDataObject = System.Runtime.InteropServices.ComTypes.IDataObject;

namespace NaxFolders.Native;

/// <summary>A desktop or folder item as the shell reports it.</summary>
internal sealed record ShellEntry(string Id, string Name, string EditName, ItemKind Kind, DateTime Modified, uint Attributes)
{
    public bool CanRename => (Attributes & ShellNative.SFGAO_CANRENAME) != 0;
    public bool IsDropTarget => (Attributes & ShellNative.SFGAO_DROPTARGET) != 0;
    public bool IsFileSystem => (Attributes & ShellNative.SFGAO_FILESYSTEM) != 0;

    /// <summary>The folder that holds the item, or null for shell items such as the Recycle Bin.</summary>
    public string? ParentFolder => IsFileSystem ? Path.GetDirectoryName(Id) : null;

    public DesktopItem ToItem() => new(Id, Name, Kind, Modified);
}

/// <summary>Shell calls. Everything here must run on an STA thread.</summary>
internal static class ShellItems
{
    private static readonly HashSet<string> DesktopVirtualDefaultsShown = new(StringComparer.OrdinalIgnoreCase)
    {
        "{645FF040-5081-101B-9F08-00AA002F954E}", // Recycle Bin
    };

    public static string UserDesktop => Environment.GetFolderPath(Environment.SpecialFolder.DesktopDirectory);
    public static string CommonDesktop => Environment.GetFolderPath(Environment.SpecialFolder.CommonDesktopDirectory);

    /// <summary>True when Explorer is set to show hidden files.</summary>
    public static bool ShowHiddenFiles()
    {
        using RegistryKey? key = Registry.CurrentUser.OpenSubKey(@"Software\Microsoft\Windows\CurrentVersion\Explorer\Advanced");
        return key?.GetValue("Hidden") is int value && value == 1;
    }

    /// <summary>The items Explorer shows on the desktop: both desktop folders and the shell icons chosen in the desktop icon settings.</summary>
    public static List<ShellEntry> EnumerateDesktop()
    {
        Check(ShellNative.SHGetDesktopFolder(out IShellFolder desktop));
        try
        {
            var hiddenVirtual = HiddenDesktopIcons();
            return Enumerate(desktop, IntPtr.Zero, ShowHiddenFiles())
                .Where(entry => entry.Kind != ItemKind.Virtual || !hiddenVirtual(entry.Id))
                .ToList();
        }
        finally
        {
            ShellNative.Release(desktop);
        }
    }

    /// <summary>The items of a folder shown by a portal tab. Returns null when the folder cannot be opened.</summary>
    public static List<ShellEntry>? EnumerateFolder(string path)
    {
        if (ShellNative.SHParseDisplayName(path, IntPtr.Zero, out IntPtr folderPidl, 0, out _) != 0) return null;
        IShellFolder? desktop = null;
        IShellFolder? folder = null;
        try
        {
            Check(ShellNative.SHGetDesktopFolder(out desktop));
            Guid iid = ShellNative.IID_IShellFolder;
            if (desktop.BindToObject(folderPidl, IntPtr.Zero, ref iid, out IntPtr folderPointer) != 0) return null;
            folder = ShellNative.FromPointer<IShellFolder>(folderPointer);
            return folder is null ? null : Enumerate(folder, folderPidl, ShowHiddenFiles());
        }
        finally
        {
            ShellNative.Release(folder);
            ShellNative.Release(desktop);
            ShellNative.ILFree(folderPidl);
        }
    }

    private static List<ShellEntry> Enumerate(IShellFolder folder, IntPtr folderPidl, bool showHidden)
    {
        var result = new List<ShellEntry>();
        uint flags = ShellNative.SHCONTF_FOLDERS | ShellNative.SHCONTF_NONFOLDERS | (showHidden ? ShellNative.SHCONTF_INCLUDEHIDDEN : 0);
        if (folder.EnumObjects(IntPtr.Zero, flags, out IEnumIDList? enumerator) != 0 || enumerator is null) return result;
        try
        {
            while (enumerator.Next(1, out IntPtr child, out uint fetched) == 0 && fetched == 1)
            {
                IntPtr absolute = folderPidl == IntPtr.Zero ? IntPtr.Zero : ILCombine(folderPidl, child);
                try
                {
                    IntPtr full = folderPidl == IntPtr.Zero ? child : absolute;
                    uint attributes = ShellNative.SFGAO_ALL;
                    folder.GetAttributesOf(1, [child], ref attributes);
                    string? id = NameOf(full, ShellNative.SIGDN_DESKTOPABSOLUTEPARSING);
                    if (string.IsNullOrEmpty(id)) continue;
                    string name = NameOf(full, ShellNative.SIGDN_NORMALDISPLAY) ?? Path.GetFileName(id);
                    string editName = NameOf(full, ShellNative.SIGDN_PARENTRELATIVEEDITING) ?? name;
                    ItemKind kind = KindOf(id, attributes);
                    result.Add(new ShellEntry(id, name, editName, kind, ModifiedOf(id, kind), attributes));
                }
                finally
                {
                    if (absolute != IntPtr.Zero) ShellNative.ILFree(absolute);
                    ShellNative.ILFree(child);
                }
            }
        }
        finally
        {
            ShellNative.Release(enumerator);
        }
        return result;
    }

    private static ItemKind KindOf(string id, uint attributes)
    {
        bool fileSystem = (attributes & ShellNative.SFGAO_FILESYSTEM) != 0;
        if ((attributes & ShellNative.SFGAO_LINK) != 0 || id.EndsWith(".url", StringComparison.OrdinalIgnoreCase)) return ItemKind.Shortcut;
        if (!fileSystem) return ItemKind.Virtual;
        bool folder = (attributes & ShellNative.SFGAO_FOLDER) != 0 && (attributes & ShellNative.SFGAO_STREAM) == 0;
        return folder ? ItemKind.Folder : ItemKind.File;
    }

    private static DateTime ModifiedOf(string id, ItemKind kind)
    {
        if (kind == ItemKind.Virtual) return DateTime.MinValue;
        try
        {
            return kind == ItemKind.Folder ? Directory.GetLastWriteTime(id) : File.GetLastWriteTime(id);
        }
        catch (Exception ex) when (ex is IOException or UnauthorizedAccessException or ArgumentException or NotSupportedException)
        {
            return DateTime.MinValue;
        }
    }

    /// <summary>The desktop icon settings (This PC, Recycle Bin and so on); a value of 1 hides the icon.</summary>
    private static Func<string, bool> HiddenDesktopIcons()
    {
        var values = new Dictionary<string, int>(StringComparer.OrdinalIgnoreCase);
        using (RegistryKey? key = Registry.CurrentUser.OpenSubKey(@"Software\Microsoft\Windows\CurrentVersion\Explorer\HideDesktopIcons\NewStartPanel"))
        {
            if (key is not null)
            {
                foreach (string name in key.GetValueNames())
                {
                    if (key.GetValue(name) is int value) values[name] = value;
                }
            }
        }
        return id =>
        {
            string clsid = id.StartsWith("::", StringComparison.Ordinal) ? id[2..] : id;
            if (values.TryGetValue(clsid, out int hidden)) return hidden != 0;
            // Without a setting, Windows shows only the Recycle Bin.
            return !DesktopVirtualDefaultsShown.Contains(clsid);
        };
    }

    private static string? NameOf(IntPtr pidl, uint sigdn) =>
        ShellNative.SHGetNameFromIDList(pidl, sigdn, out IntPtr name) == 0 ? ShellNative.TakeString(name) : null;

    public static IShellItem? ItemOf(string id)
    {
        Guid iid = ShellNative.IID_IShellItem;
        return ShellNative.SHCreateItemFromParsingName(id, IntPtr.Zero, ref iid, out IShellItem item) == 0 ? item : null;
    }

    /// <summary>The item's thumbnail or icon at the given size in physical pixels.</summary>
    public static BitmapSource? GetImage(string id, int pixels)
    {
        IShellItem? item = ItemOf(id);
        if (item is null) return null;
        try
        {
            if (item is not IShellItemImageFactory factory) return null;
            var size = new ShellNative.SIZE { cx = pixels, cy = pixels };
            if (factory.GetImage(size, ShellNative.SIIGBF_RESIZETOFIT, out IntPtr bitmap) != 0 || bitmap == IntPtr.Zero)
            {
                if (factory.GetImage(size, ShellNative.SIIGBF_ICONONLY, out bitmap) != 0 || bitmap == IntPtr.Zero) return null;
            }
            try
            {
                return ToBitmapSource(bitmap);
            }
            finally
            {
                Win32.DeleteObject(bitmap);
            }
        }
        finally
        {
            ShellNative.Release(item);
        }
    }

    /// <summary>Copies a 32-bit DIB section with premultiplied alpha into a frozen WPF bitmap.</summary>
    private static BitmapSource? ToBitmapSource(IntPtr bitmap)
    {
        var section = new Win32.DIBSECTION();
        if (Win32.GetObject(bitmap, Marshal.SizeOf<Win32.DIBSECTION>(), ref section) == 0) return null;
        int width = section.dsBm.bmWidth;
        int height = Math.Abs(section.dsBm.bmHeight);
        if (section.dsBm.bmBits == IntPtr.Zero || section.dsBm.bmBitsPixel != 32 || width <= 0 || height <= 0)
        {
            BitmapSource fallback = System.Windows.Interop.Imaging.CreateBitmapSourceFromHBitmap(bitmap, IntPtr.Zero, Int32Rect.Empty, BitmapSizeOptions.FromEmptyOptions());
            fallback.Freeze();
            return fallback;
        }
        int stride = width * 4;
        byte[] pixels = new byte[stride * height];
        bool bottomUp = section.dsBmih.biHeight > 0;
        for (int row = 0; row < height; row++)
        {
            int sourceRow = bottomUp ? height - 1 - row : row;
            Marshal.Copy(section.dsBm.bmBits + sourceRow * section.dsBm.bmWidthBytes, pixels, row * stride, stride);
        }
        // Some icons come without any alpha; those are fully opaque.
        bool anyAlpha = false;
        for (int i = 3; i < pixels.Length; i += 4)
        {
            if (pixels[i] != 0)
            {
                anyAlpha = true;
                break;
            }
        }
        if (!anyAlpha)
        {
            for (int i = 3; i < pixels.Length; i += 4) pixels[i] = 255;
        }
        BitmapSource source = BitmapSource.Create(width, height, 96, 96, PixelFormats.Pbgra32, null, pixels, stride);
        source.Freeze();
        return source;
    }

    /// <summary>Opens an item the way a double-click in Explorer does.</summary>
    public static void Open(string id, IntPtr hwnd)
    {
        if (ShellNative.SHParseDisplayName(id, IntPtr.Zero, out IntPtr pidl, 0, out _) != 0) return;
        try
        {
            string? directory = null;
            try
            {
                if (Path.IsPathFullyQualified(id)) directory = Path.GetDirectoryName(id);
            }
            catch (ArgumentException)
            {
            }
            var info = new ShellNative.SHELLEXECUTEINFO
            {
                cbSize = Marshal.SizeOf<ShellNative.SHELLEXECUTEINFO>(),
                fMask = ShellNative.SEE_MASK_INVOKEIDLIST | ShellNative.SEE_MASK_ASYNCOK,
                hwnd = hwnd,
                lpIDList = pidl,
                lpDirectory = directory,
                nShow = Win32.SW_SHOWNORMAL,
            };
            ShellNative.ShellExecuteEx(ref info);
        }
        finally
        {
            ShellNative.ILFree(pidl);
        }
    }

    /// <summary>
    /// Gets a UI object (context menu or data object) for items that share one parent folder. Items in another folder
    /// than the first are left out. Returns null when nothing could be resolved.
    /// </summary>
    public static T? GetUIObject<T>(IReadOnlyList<string> ids, IntPtr hwnd, Guid iid) where T : class
    {
        var absolute = new List<IntPtr>();
        IntPtr parentPointer = IntPtr.Zero;
        try
        {
            string? firstParent = null;
            var children = new List<IntPtr>();
            foreach (string id in ids)
            {
                string? parent = ParentKey(id);
                if (firstParent is not null && !string.Equals(parent, firstParent, StringComparison.OrdinalIgnoreCase)) continue;
                if (ShellNative.SHParseDisplayName(id, IntPtr.Zero, out IntPtr pidl, 0, out _) != 0) continue;
                absolute.Add(pidl);
                Guid folderIid = ShellNative.IID_IShellFolder;
                if (ShellNative.SHBindToParent(pidl, ref folderIid, out IntPtr folder, out IntPtr child) != 0) continue;
                if (parentPointer == IntPtr.Zero)
                {
                    parentPointer = folder;
                    firstParent = parent;
                }
                else
                {
                    Marshal.Release(folder);
                }
                children.Add(child);
            }
            if (parentPointer == IntPtr.Zero || children.Count == 0) return null;
            var parentFolder = (IShellFolder)Marshal.GetObjectForIUnknown(parentPointer);
            try
            {
                if (parentFolder.GetUIObjectOf(hwnd, (uint)children.Count, children.ToArray(), ref iid, IntPtr.Zero, out IntPtr result) != 0) return null;
                return ShellNative.FromPointer<T>(result);
            }
            finally
            {
                ShellNative.Release(parentFolder);
            }
        }
        finally
        {
            if (parentPointer != IntPtr.Zero) Marshal.Release(parentPointer);
            foreach (IntPtr pidl in absolute) ShellNative.ILFree(pidl);
        }
    }

    private static string? ParentKey(string id)
    {
        if (id.StartsWith("::", StringComparison.Ordinal)) return "";
        try
        {
            return Path.GetDirectoryName(id);
        }
        catch (ArgumentException)
        {
            return null;
        }
    }

    /// <summary>A shell data object for dragging items, which may come from different folders.</summary>
    public static ComDataObject? CreateDataObject(IReadOnlyList<string> ids)
    {
        var pidls = new List<IntPtr>();
        try
        {
            foreach (string id in ids)
            {
                if (ShellNative.SHParseDisplayName(id, IntPtr.Zero, out IntPtr pidl, 0, out _) == 0) pidls.Add(pidl);
            }
            if (pidls.Count == 0) return null;
            if (ShellNative.SHCreateShellItemArrayFromIDLists((uint)pidls.Count, pidls.ToArray(), out IShellItemArray array) != 0) return null;
            try
            {
                Guid handler = ShellNative.BHID_DataObject;
                Guid iid = ShellNative.IID_IDataObject;
                return array.BindToHandler(IntPtr.Zero, ref handler, ref iid, out IntPtr result) == 0 ? ShellNative.FromPointer<ComDataObject>(result) : null;
            }
            finally
            {
                ShellNative.Release(array);
            }
        }
        finally
        {
            foreach (IntPtr pidl in pidls) ShellNative.ILFree(pidl);
        }
    }

    /// <summary>The drop target of a folder, a program or the Recycle Bin, as Explorer would use it.</summary>
    public static IDropTarget? GetDropTarget(string id, IntPtr hwnd)
    {
        IShellItem? item = ItemOf(id);
        if (item is null) return null;
        try
        {
            Guid handler = ShellNative.BHID_SFUIObject;
            Guid iid = ShellNative.IID_IDropTarget;
            return item.BindToHandler(IntPtr.Zero, ref handler, ref iid, out IntPtr result) == 0 ? ShellNative.FromPointer<IDropTarget>(result) : null;
        }
        finally
        {
            ShellNative.Release(item);
        }
    }

    /// <summary>The desktop's background menu (New, Paste, Display settings and so on).</summary>
    public static IContextMenu? GetDesktopBackgroundMenu(IntPtr hwnd)
    {
        if (ShellNative.SHGetDesktopFolder(out IShellFolder desktop) != 0) return null;
        try
        {
            Guid iid = ShellNative.IID_IContextMenu;
            return desktop.CreateViewObject(hwnd, ref iid, out IntPtr result) == 0 ? ShellNative.FromPointer<IContextMenu>(result) : null;
        }
        finally
        {
            ShellNative.Release(desktop);
        }
    }

    /// <summary>Renames an item through the shell, which keeps a hidden extension and shows its own error messages.</summary>
    public static void Rename(string id, string newName, IntPtr hwnd)
    {
        IShellItem? item = ItemOf(id);
        if (item is null) return;
        IFileOperation? operation = null;
        try
        {
            operation = (IFileOperation)Activator.CreateInstance(Type.GetTypeFromCLSID(ShellNative.CLSID_FileOperation)!)!;
            operation.SetOwnerWindow(hwnd);
            operation.SetOperationFlags(ShellNative.FOF_ALLOWUNDO | ShellNative.FOFX_ADDUNDORECORD);
            if (operation.RenameItem(item, newName, IntPtr.Zero) == 0) operation.PerformOperations();
        }
        finally
        {
            ShellNative.Release(operation);
            ShellNative.Release(item);
        }
    }

    [DllImport("shell32.dll")]
    private static extern IntPtr ILCombine(IntPtr parent, IntPtr child);

    private static void Check(int hr)
    {
        if (hr < 0) Marshal.ThrowExceptionForHR(hr);
    }
}
