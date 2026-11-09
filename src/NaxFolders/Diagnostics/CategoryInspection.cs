using System.Diagnostics;
using System.Text.Json;
using NaxFolders.Core.Layout;
using NaxFolders.Services;
using NaxFolders.Shell;
using NaxFolders.Native;

namespace NaxFolders.Diagnostics;

/// <summary>Read-only local classification inspection; never changes memberships or icon positions.</summary>
internal static class CategoryInspection
{
    public static int Run(string output)
    {
        using var worker = new ShellWorker();
        var icons = new DesktopIcons();
        var clock = Stopwatch.StartNew();
        try
        {
            var snapshot = worker.Run(icons.Read).GetAwaiter().GetResult();
            var first = clock.ElapsedMilliseconds;
            worker.Run(icons.Read).GetAwaiter().GetResult();
            var items = snapshot.Items.Select(item => new { item.Name, Category = AppCategories.Recognize(item).ToString(), Target = item.LaunchTarget, Arguments = item.LaunchArguments }).ToArray();
            File.WriteAllText(output, JsonSerializer.Serialize(new { DesktopWindow = ExplorerWindows.Progman.ToInt64(), IconViewWindow = ExplorerWindows.FindIconList().ToInt64(), FirstReadMs = first, CachedReadMs = clock.ElapsedMilliseconds - first, Items = items }, new JsonSerializerOptions { WriteIndented = true }));
            return 0;
        }
        finally { worker.Run(() => { icons.Reset(); return true; }).GetAwaiter().GetResult(); }
    }
}
