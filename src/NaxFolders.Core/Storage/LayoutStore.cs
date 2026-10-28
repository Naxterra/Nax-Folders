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

    /// <summary>The layout file exists but could not be read (for example, it is locked). Nothing will be saved over it.</summary>
    Unreadable,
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

    /// <summary>True after a load found a file it could not read. Saves are then refused.</summary>
    public bool IsReadOnly { get; private set; }

    public LoadResult Load()
    {
        IsReadOnly = false;
        if (!File.Exists(FilePath))
        {
            // Only a backup is left, for example after the user deleted the main file by hand.
            if (File.Exists(BackupPath) && TryRead(BackupPath, out DesktopLayout? fromBackup, out _) == ReadOutcome.Ok)
                return new LoadResult(LoadStatus.RestoredFromBackup, fromBackup!);
            return new LoadResult(LoadStatus.New, new DesktopLayout());
        }

        switch (TryRead(FilePath, out DesktopLayout? layout, out string? error))
        {
            case ReadOutcome.Ok:
                return new LoadResult(LoadStatus.Loaded, layout!);
            case ReadOutcome.Unreadable:
                IsReadOnly = true;
                return new LoadResult(LoadStatus.Unreadable, new DesktopLayout(), Error: error);
        }

        string? copy = KeepDamagedCopy();
        if (copy is null)
        {
            // Without a copy of the damaged file, overwriting it could lose the user's layout for good.
            IsReadOnly = true;
            return new LoadResult(LoadStatus.Unreadable, new DesktopLayout(), Error: error);
        }
        if (File.Exists(BackupPath) && TryRead(BackupPath, out DesktopLayout? backup, out _) == ReadOutcome.Ok)
            return new LoadResult(LoadStatus.RestoredFromBackup, backup!, copy, error);
        return new LoadResult(LoadStatus.Damaged, new DesktopLayout(), copy, error);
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
        if (File.Exists(FilePath)) File.Replace(TempPath, FilePath, BackupPath, ignoreMetadataErrors: true);
        else File.Move(TempPath, FilePath);
        return true;
    }

    private enum ReadOutcome
    {
        Ok,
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

    /// <summary>Copies the damaged file to layout.damaged-yyyyMMdd-HHmmss.json, never over an earlier copy.</summary>
    private string? KeepDamagedCopy()
    {
        string folder = Path.GetDirectoryName(Path.GetFullPath(FilePath))!;
        string stamp = DateTime.Now.ToString("yyyyMMdd-HHmmss");
        for (int attempt = 0; attempt < 100; attempt++)
        {
            string name = attempt == 0 ? $"layout.damaged-{stamp}.json" : $"layout.damaged-{stamp}-{attempt}.json";
            string target = Path.Combine(folder, name);
            if (File.Exists(target)) continue;
            try
            {
                File.Copy(FilePath, target, overwrite: false);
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
