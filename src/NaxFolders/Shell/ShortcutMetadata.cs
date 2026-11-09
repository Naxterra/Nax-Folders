using System.Runtime.InteropServices;
using System.Runtime.InteropServices.ComTypes;
using System.Text;
using NaxFolders.Services;
using NaxFolders.Native;

namespace NaxFolders.Shell;

/// <summary>Reads shortcut launch data without resolving, launching, or following its target. Used on the shell worker.</summary>
internal sealed class ShortcutMetadata
{
    private readonly Dictionary<string, (long Stamp, long Size, string Target, string Args)> _cache = new(StringComparer.OrdinalIgnoreCase);
    public (string Target, string Args) Read(string path)
    {
        try
        {
            var file = new FileInfo(path);
            if (!file.Exists || file.Length > 1024 * 1024 || (file.Attributes & FileAttributes.Offline) != 0) return ("", "");
            long stamp = file.LastWriteTimeUtc.Ticks;
            if (_cache.TryGetValue(path, out var cached) && cached.Stamp == stamp && cached.Size == file.Length) return (cached.Target, cached.Args);
            (string Target, string Args) value = ("", "");
            if (file.Extension.Equals(".url", StringComparison.OrdinalIgnoreCase))
            {
                bool section = false;
                foreach (string line in File.ReadLines(path).Take(256))
                {
                    string text = line.Trim();
                    if (text.StartsWith('[')) section = text.Equals("[InternetShortcut]", StringComparison.OrdinalIgnoreCase);
                    else if (section && text.StartsWith("URL=", StringComparison.OrdinalIgnoreCase)) { value = (text[4..].Trim(), ""); break; }
                }
            }
            else if (file.Extension.Equals(".lnk", StringComparison.OrdinalIgnoreCase))
            {
                object link = Activator.CreateInstance(Type.GetTypeFromCLSID(new Guid("00021401-0000-0000-C000-000000000046"))!)!;
                try
                {
                    ((IPersistFile)link).Load(path, 0);
                    var shellLink = (IShellLinkMetadata)link;
                    var target = new StringBuilder(32768);
                    var args = new StringBuilder(32768);
                    shellLink.GetPath(target, target.Capacity, IntPtr.Zero, 4);
                    shellLink.GetArguments(args, args.Capacity);
                    string launchTarget = target.ToString();
                    if (launchTarget.Length == 0 && shellLink.GetIDList(out IntPtr pidl) == 0 && pidl != IntPtr.Zero)
                    {
                        try
                        {
                            // Protocol and packaged-app links can have only a shell ID list, with no filesystem path.
                            const uint SigdnUrl = 0x80068000;
                            if (ShellNative.SHGetNameFromIDList(pidl, SigdnUrl, out IntPtr name) == 0)
                                launchTarget = ShellNative.TakeString(name) ?? "";
                            else if (ShellNative.SHGetNameFromIDList(pidl, ShellNative.SIGDN_DESKTOPABSOLUTEPARSING, out name) == 0)
                                launchTarget = ShellNative.TakeString(name) ?? "";
                        }
                        finally { Marshal.FreeCoTaskMem(pidl); }
                    }
                    value = (Environment.ExpandEnvironmentVariables(launchTarget), args.ToString());
                }
                finally { Marshal.ReleaseComObject(link); }
            }
            if (_cache.Count >= 4096) _cache.Clear();
            _cache[path] = (stamp, file.Length, value.Target, value.Args);
            return value;
        }
        catch (Exception error) when (error is IOException or UnauthorizedAccessException or COMException or ArgumentException)
        {
            Log.Write("Shortcut metadata unavailable: " + error.GetType().Name);
            return ("", "");
        }
    }

    [ComImport, Guid("000214F9-0000-0000-C000-000000000046"), InterfaceType(ComInterfaceType.InterfaceIsIUnknown)]
    private interface IShellLinkMetadata
    {
        [PreserveSig] int GetPath([Out, MarshalAs(UnmanagedType.LPWStr)] StringBuilder target, int size, IntPtr findData, uint flags);
        [PreserveSig] int GetIDList(out IntPtr pidl);
        void SetIDList();
        void GetDescription();
        void SetDescription();
        void GetWorkingDirectory();
        void SetWorkingDirectory();
        [PreserveSig] int GetArguments([Out, MarshalAs(UnmanagedType.LPWStr)] StringBuilder args, int size);
    }
}
