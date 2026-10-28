namespace NaxFolders.Services;

internal static class Log
{
    private const long MaxSize = 1024 * 1024;
    private static readonly object Gate = new();

    public static string DataFolder { get; } = Path.Combine(Environment.GetFolderPath(Environment.SpecialFolder.LocalApplicationData), "NaxFolders");

    private static string FilePath => Path.Combine(DataFolder, "log.txt");

    /// <summary>Appends a line; logging never throws. The log is kept below one megabyte by starting over with log.old.txt.</summary>
    public static void Write(string message)
    {
        lock (Gate)
        {
            try
            {
                Directory.CreateDirectory(DataFolder);
                var file = new FileInfo(FilePath);
                if (file.Exists && file.Length > MaxSize) File.Move(FilePath, Path.Combine(DataFolder, "log.old.txt"), overwrite: true);
                File.AppendAllText(FilePath, $"{DateTime.Now:yyyy-MM-dd HH:mm:ss.fff} {message}{Environment.NewLine}");
            }
            catch (Exception ex) when (ex is IOException or UnauthorizedAccessException)
            {
            }
        }
    }
}
