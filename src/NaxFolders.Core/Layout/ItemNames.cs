namespace NaxFolders.Core.Layout;

public static class ItemNames
{
    /// <summary>
    /// The full new file name for an inline rename. When Explorer hides extensions, the edit name lacks the extension,
    /// and the typed name gets it back, as in Explorer: typing "report" for "invoice.pdf" gives "report.pdf". Folders
    /// and names that showed their extension are taken as typed.
    /// </summary>
    public static string RenameTarget(string path, string editName, string typed, bool isFolder)
    {
        if (isFolder) return typed;
        string extension = Path.GetExtension(path);
        if (extension.Length == 0) return typed;
        bool extensionWasShown = editName.EndsWith(extension, StringComparison.OrdinalIgnoreCase);
        return extensionWasShown ? typed : typed + extension;
    }
}
