using System.Runtime.InteropServices;
using NaxFolders.Core.Model;
using NaxFolders.Native;
using NaxFolders.Services;

namespace NaxFolders.Shell;

/// <summary>What Explorer shows on the desktop right now.</summary>
internal sealed record DesktopSnapshot(IReadOnlyDictionary<string, (int X, int Y)> Positions, int CellWidth, int CellHeight, bool AlignToGrid, IReadOnlyList<DesktopItem> Items, int IconSize = 32)
{
    /// <summary>Explorer's "Auto arrange icons" is on: it places every icon itself, so fences cannot hold any.</summary>
    public bool AutoArrange { get; init; }

    // Explorer positions the image inside a wider label cell. Its position is not the left edge of that cell.
    public int AnchorInset => Math.Max(0, (CellWidth - IconSize) / 2);
}

/// <summary>
/// Reads and sets the positions of Explorer's own desktop icons through the desktop's IFolderView, the documented way
/// Explorer offers. Must be used on one STA thread only (the <see cref="ShellWorker"/>).
/// </summary>
internal sealed class DesktopIcons
{
    private const uint SVGIO_ALLVIEW = 2;
    private const uint SVSI_POSITIONITEM = 0x80;
    private const uint FWF_SNAPTOGRID = 0x4;

    private object? _windows;
    private IFolderView? _view;
    private readonly ShortcutMetadata _shortcuts = new();
    internal string ReadTrace { get; private set; } = "";

    /// <summary>The view index of every item at the last reading, so a move needs no second pass over all items.</summary>
    private Dictionary<string, int> _indexOf = new(StringComparer.OrdinalIgnoreCase);

    public DesktopSnapshot Read() => Read(true);

    internal DesktopSnapshot RefreshMetadata(DesktopSnapshot snapshot) => snapshot with { Items = snapshot.Positions.Keys.Select(ItemFor).ToArray() };

    /// <summary>Runs the same shell-view refresh Explorer invokes for F5; used by the desktop regression diagnostic.</summary>
    internal void Refresh()
    {
        Marshal.ThrowExceptionForHR(((IShellView)View()).Refresh());
        _indexOf.Clear();
    }

    public DesktopSnapshot Read(bool batchPaints)
    {
        var clock = System.Diagnostics.Stopwatch.StartNew();
        IFolderView view = View();
        string trace = $"View {clock.ElapsedMilliseconds}; ";
        var positions = new Dictionary<string, (int X, int Y)>(StringComparer.OrdinalIgnoreCase);
        var items = new List<DesktopItem>();
        var indexOf = new Dictionary<string, int>(StringComparer.OrdinalIgnoreCase);
        using var paintBatch = batchPaints ? new DesktopPaintBatch() : null;
        trace += $"Batch begin {clock.ElapsedMilliseconds}, reply={DesktopPaintBatch.LastReply}, error={DesktopPaintBatch.LastError}; ";
        view.GetSpacing(out Win32.POINT spacing);
        if (view.ItemCount(SVGIO_ALLVIEW, out int count) != 0) throw new COMException("The desktop view did not report its items.");
        for (int index = 0; index < count; index++)
        {
            if (view.Item(index, out IntPtr pidl) != 0) continue;
            try
            {
                string? id = NameOf(pidl);
                if (string.IsNullOrEmpty(id) || view.GetItemPosition(pidl, out Win32.POINT point) != 0) continue;
                positions[id] = (point.X, point.Y);
                indexOf[id] = index;
            }
            finally
            {
                ShellNative.ILFree(pidl);
            }
        }
        _indexOf = indexOf;
        // "Align icons to grid" from Explorer's View menu; when it is on, Explorer snaps every icon to its grid.
        bool alignToGrid = view is IFolderView2 view2 && view2.GetCurrentFolderFlags(out uint flags) == 0 && (flags & FWF_SNAPTOGRID) != 0;
        bool autoArrange = view.GetAutoArrange() == 0; // S_OK when on, S_FALSE when off

        int iconSize = 32;
        if (view is IFolderView2 sizedView && sizedView.GetViewModeAndIconSize(out _, out int actualSize) == 0 && actualSize is >= 16 and <= 512) iconSize = actualSize;
        trace += $"COM read {clock.ElapsedMilliseconds}; ";
        paintBatch?.Dispose();
        trace += $"Batch end {clock.ElapsedMilliseconds}, reply={DesktopPaintBatch.LastReply}, error={DesktopPaintBatch.LastError}; ";
        // File metadata and shortcut resolution can be slow. They must never hold the desktop paint transaction open.
        foreach (string id in positions.Keys) items.Add(ItemFor(id));
        ReadTrace = trace + $"Metadata {clock.ElapsedMilliseconds}";
        return new DesktopSnapshot(positions, Math.Max(40, spacing.X), Math.Max(40, spacing.Y), alignToGrid, items, iconSize) { AutoArrange = autoArrange };
    }

    /// <summary>
    /// Moves icons to the given positions in one call. Each item is looked up at its index from the last reading and
    /// checked by name; only when the desktop changed since then are all items gone through. Icons that are no longer on
    /// the desktop are skipped.
    /// </summary>
    public bool Move(IReadOnlyDictionary<string, (int X, int Y)> targets, bool batchPaints = true, Func<bool>? stillCurrent = null)
    {
        if (targets.Count == 0) return true;
        if (stillCurrent?.Invoke() == false) return false;
        IFolderView view = View();
        using var paintBatch = batchPaints ? new DesktopPaintBatch(positions: true) : null;
        var pidls = new List<IntPtr>();
        var points = new List<Win32.POINT>();
        try
        {
            var missing = new Dictionary<string, (int X, int Y)>(StringComparer.OrdinalIgnoreCase);
            foreach (var (id, target) in targets)
            {
                if (_indexOf.TryGetValue(id, out int index) && view.Item(index, out IntPtr pidl) == 0)
                {
                    if (string.Equals(NameOf(pidl), id, StringComparison.OrdinalIgnoreCase))
                    {
                        pidls.Add(pidl);
                        points.Add(new Win32.POINT { X = target.X, Y = target.Y });
                        continue;
                    }
                    ShellNative.ILFree(pidl);
                }
                missing[id] = target;
            }
            if (missing.Count > 0 && view.ItemCount(SVGIO_ALLVIEW, out int count) == 0)
            {
                for (int index = 0; index < count && missing.Count > 0; index++)
                {
                    if (view.Item(index, out IntPtr pidl) != 0) continue;
                    string? id = NameOf(pidl);
                    if (id is not null && missing.Remove(id, out var target))
                    {
                        pidls.Add(pidl);
                        points.Add(new Win32.POINT { X = target.X, Y = target.Y });
                    }
                    else
                    {
                        ShellNative.ILFree(pidl);
                    }
                }
            }
            // PIDL lookups can pump messages. A newer drag, scroll or layout edit invalidates the old transaction.
            if (stillCurrent?.Invoke() == false) return false;
            if (pidls.Count > 0) Marshal.ThrowExceptionForHR(view.SelectAndPositionItems((uint)pidls.Count, pidls.ToArray(), points.ToArray(), SVSI_POSITIONITEM));
            return true;
        }
        finally
        {
            foreach (IntPtr pidl in pidls) ShellNative.ILFree(pidl);
        }
    }

    /// <summary>Forgets the cached view, for example after Explorer restarted.</summary>
    public void Reset()
    {
        ShellNative.Release(_view);
        ShellNative.Release(_windows);
        _view = null;
        _windows = null;
        _indexOf = new Dictionary<string, int>(StringComparer.OrdinalIgnoreCase);
    }

    private IFolderView View()
    {
        if (_view is not null) return _view;
        object? created = Activator.CreateInstance(Type.GetTypeFromCLSID(ShellNative.CLSID_ShellWindows)!);
        if (created is not IShellWindows windows)
        {
            ShellNative.Release(created);
            throw new COMException("ShellWindows is not available.");
        }
        try
        {
            object location = 0; // CSIDL_DESKTOP
            object root = null!;
            const int SWC_DESKTOP = 8;
            const int SWFO_NEEDDISPATCH = 1;
            if (windows.FindWindowSW(ref location, ref root, SWC_DESKTOP, out _, SWFO_NEEDDISPATCH, out object? dispatch) != 0)
                throw new COMException("The desktop window was not found.");
            try
            {
                if (dispatch is not Native.IServiceProvider provider) throw new COMException("The desktop window was not found.");
                Guid service = ShellNative.SID_STopLevelBrowser;
                Guid iid = ShellNative.IID_IShellBrowser;
                if (provider.QueryService(ref service, ref iid, out IntPtr browserPointer) != 0) throw new COMException("The desktop browser is not available.");
                var browser = (IShellBrowser)Marshal.GetObjectForIUnknown(browserPointer);
                Marshal.Release(browserPointer);
                try
                {
                    if (browser.QueryActiveShellView(out object? view) != 0) throw new COMException("The desktop view is not available.");
                    if (view is not IFolderView folderView)
                    {
                        ShellNative.Release(view);
                        throw new COMException("The desktop view is not available.");
                    }
                    _windows = created;
                    _view = folderView;
                    return folderView;
                }
                finally
                {
                    ShellNative.Release(browser);
                }
            }
            finally
            {
                ShellNative.Release(dispatch);
            }
        }
        catch
        {
            ShellNative.Release(created);
            throw;
        }
    }

    private static string? NameOf(IntPtr pidl) =>
        ShellNative.SHGetNameFromIDList(pidl, ShellNative.SIGDN_DESKTOPABSOLUTEPARSING, out IntPtr name) == 0 ? ShellNative.TakeString(name) : null;

    /// <summary>What the sorting rules need to know about an item, from its path alone.</summary>
    private DesktopItem ItemFor(string id)
    {
        if (id.StartsWith("::", StringComparison.Ordinal)) return new DesktopItem(id, id, ItemKind.Virtual, DateTime.MinValue);
        string name = Path.GetFileNameWithoutExtension(id);
        try
        {
            if (Directory.Exists(id)) return new DesktopItem(id, Path.GetFileName(id), ItemKind.Folder, Directory.GetLastWriteTime(id));
            string extension = Path.GetExtension(id);
            ItemKind kind = extension.Equals(".lnk", StringComparison.OrdinalIgnoreCase) || extension.Equals(".url", StringComparison.OrdinalIgnoreCase) ? ItemKind.Shortcut : ItemKind.File;
            var metadata = kind == ItemKind.Shortcut ? _shortcuts.Read(id) : ("", "");
            return new DesktopItem(id, name, kind, File.GetLastWriteTime(id)) { LaunchTarget = metadata.Item1, LaunchArguments = metadata.Item2 };
        }
        catch (Exception ex) when (ex is IOException or UnauthorizedAccessException or ArgumentException or NotSupportedException)
        {
            Log.Write($"Reading {id} failed: {ex.Message}");
            return new DesktopItem(id, name, ItemKind.File, DateTime.MinValue);
        }
    }
}
