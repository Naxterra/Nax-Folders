using System.Text;
using System.Text.Json;
using NaxFolders.Core.Model;

namespace NaxFolders.Core.Storage;

public enum LoadStatus
{
    /// <summary>The layout file was read.</summary>
    Loaded,

    /// <summary>There was no layout yet.</summary>
    New,

    /// <summary>The layout file was missing or damaged, and the backup from the previous save was used.</summary>
    RestoredFromBackup,

    /// <summary>The layout file and its backup were both unusable. A copy of the damaged file was kept and an empty layout started.</summary>
    Damaged,

    /// <summary>The layout file or a needed backup could not be read (for example, it is locked). Saves are refused.</summary>
    Unreadable,

    /// <summary>
    /// The layout file was written by a newer version. A copy of it was kept, because this version drops what it does not
    /// know when it saves.
    /// </summary>
    FromNewerVersion,
}

public sealed record LoadResult(LoadStatus Status, DesktopLayout Layout, string? DamagedCopyPath = null, string? Error = null);

/// <summary>
/// Reads and writes layout.json. A save writes a temporary file first and swaps it in, keeping the previous file as
/// layout.json.bak, so a crash or power loss never leaves a half-written layout. A damaged file is copied under its own
/// dated name before anything else happens, and a file that could not be read is never saved over.
/// </summary>
public sealed class LayoutStore(string path)
{
    public string FilePath { get; } = path;
    public string BackupPath => FilePath + ".bak";
    private string TempPath => FilePath + ".tmp";
    private bool _preserveBackup;

    /// <summary>True after a load found a file it could not read. Saves are then refused.</summary>
    public bool IsReadOnly { get; private set; }

    public LoadResult Load()
    {
        // Refuse saves until loading has completed, including when an unexpected read/repair failure escapes.
        IsReadOnly = true;
        _preserveBackup = false;
        ReadOutcome main = TryRead(FilePath, out DesktopLayout? layout, out string? error);
        switch (main)
        {
            case ReadOutcome.Ok when layout!.Version > DesktopLayout.CurrentVersion:
            {
                // Saving would drop the fields this version does not know, so the newer file is kept first. Without a
                // copy, nothing is saved over it.
                string? newer = KeepCopy(FilePath, $"layout.v{layout.Version}");
                if (newer is null) return new LoadResult(LoadStatus.Unreadable, new DesktopLayout(), Error: "A copy of the layout from a newer version could not be kept.");
                layout.Version = DesktopLayout.CurrentVersion;
                IsReadOnly = false;
                return new LoadResult(LoadStatus.FromNewerVersion, layout, newer);
            }
            case ReadOutcome.Ok:
                IsReadOnly = false;
                return new LoadResult(LoadStatus.Loaded, layout!);
            case ReadOutcome.Unreadable:
                return new LoadResult(LoadStatus.Unreadable, new DesktopLayout(), Error: error);
        }

        string? copy = main == ReadOutcome.Damaged ? KeepDamagedCopy(FilePath) : null;
        if (main == ReadOutcome.Damaged && copy is null)
        {
            // Without a copy of the damaged file, overwriting it could lose the user's layout for good.
            return new LoadResult(LoadStatus.Unreadable, new DesktopLayout(), Error: error);
        }

        ReadOutcome backupOutcome = TryRead(BackupPath, out DesktopLayout? backup, out string? backupError);
        if (backupOutcome == ReadOutcome.Unreadable)
            return new LoadResult(LoadStatus.Unreadable, new DesktopLayout(), copy, backupError);
        if (backupOutcome == ReadOutcome.Damaged)
        {
            string? backupCopy = KeepDamagedCopy(BackupPath);
            if (backupCopy is null) return new LoadResult(LoadStatus.Unreadable, new DesktopLayout(), copy, backupError);
            copy ??= backupCopy;
        }

        IsReadOnly = false;
        // The first repaired save must not rotate a corrupt main file over the recovery backup.
        _preserveBackup = true;
        if (backupOutcome == ReadOutcome.Ok)
            return new LoadResult(LoadStatus.RestoredFromBackup, backup!, copy, error);
        return new LoadResult(main == ReadOutcome.Missing && backupOutcome == ReadOutcome.Missing ? LoadStatus.New : LoadStatus.Damaged,
            new DesktopLayout(), copy, error ?? backupError);
    }

    /// <summary>Writes the layout atomically. Returns false when the store is read-only.</summary>
    public bool Save(DesktopLayout layout)
    {
        if (IsReadOnly) return false;
        // Serialize before touching any file, so a layout that cannot be written leaves the old file as it is.
        byte[] bytes = Encoding.UTF8.GetBytes(LayoutJson.Serialize(layout));
        Directory.CreateDirectory(Path.GetDirectoryName(Path.GetFullPath(FilePath))!);
        using (var stream = new FileStream(TempPath, FileMode.Create, FileAccess.Write, FileShare.None, 4096, FileOptions.WriteThrough))
        {
            stream.Write(bytes);
            stream.Flush(flushToDisk: true);
        }
        if (File.Exists(FilePath)) File.Replace(TempPath, FilePath, _preserveBackup ? null : BackupPath, ignoreMetadataErrors: true);
        else File.Move(TempPath, FilePath);
        _preserveBackup = false;
        return true;
    }

    private enum ReadOutcome
    {
        Ok,
        Missing,
        Damaged,
        Unreadable,
    }

    private static ReadOutcome TryRead(string file, out DesktopLayout? layout, out string? error)
    {
        layout = null;
        error = null;
        string json;
        try
        {
            json = File.ReadAllText(file, Encoding.UTF8);
        }
        catch (Exception ex) when (ex is FileNotFoundException or DirectoryNotFoundException)
        {
            return ReadOutcome.Missing;
        }
        catch (Exception ex) when (ex is IOException or UnauthorizedAccessException)
        {
            error = ex.Message;
            return ReadOutcome.Unreadable;
        }
        try
        {
            layout = LayoutJson.Deserialize(json);
            return ReadOutcome.Ok;
        }
        catch (Exception ex) when (ex is JsonException or NotSupportedException or InvalidOperationException)
        {
            error = ex.Message;
            return ReadOutcome.Damaged;
        }
    }

    /// <summary>Archives a damaged main file or backup under its own dated name, never over an earlier copy.</summary>
    private string? KeepDamagedCopy(string file) => KeepCopy(file, file == BackupPath ? "layout.backup.damaged" : "layout.damaged");

    /// <summary>Copies a layout file under its own dated name, never over an earlier copy. Returns null when that fails.</summary>
    private string? KeepCopy(string file, string prefix)
    {
        string folder = Path.GetDirectoryName(Path.GetFullPath(FilePath))!;
        string stamp = DateTime.Now.ToString("yyyyMMdd-HHmmss");
        for (int attempt = 0; attempt < 100; attempt++)
        {
            string name = attempt == 0 ? $"{prefix}-{stamp}.json" : $"{prefix}-{stamp}-{attempt}.json";
            string target = Path.Combine(folder, name);
            if (File.Exists(target)) continue;
            try
            {
                File.Copy(file, target, overwrite: false);
                return target;
            }
            catch (IOException) when (File.Exists(target))
            {
            }
            catch (Exception ex) when (ex is IOException or UnauthorizedAccessException)
            {
                return null;
            }
        }
        return null;
    }
}
