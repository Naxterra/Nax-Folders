using NaxFolders.Core.Layout;
using NaxFolders.Core.Model;
using NaxFolders.Core.Storage;

// Console test runner: each test throws on failure, every result is printed as file::name, scenario and PASS or FAIL,
// and the exit code is the number of failures.
var tests = new List<(string File, string Name, string Scenario, Action Body)>();
LayoutTests.AddTo(tests);
StorageTests.AddTo(tests);
RuleTests.AddTo(tests);
ArrangementTests.AddTo(tests);
FenceGridTests.AddTo(tests);
RegressionTests.AddTo(tests);
DropRegressionTests.AddTo(tests);
CategoryAndOledTests.AddTo(tests);
InputIdleTests.AddTo(tests);
SnapshotTests.AddTo(tests);
ViewportTests.AddTo(tests);

int failures = 0;
foreach (var (file, name, scenario, body) in tests)
{
    try
    {
        body();
        Console.WriteLine($"{file}::{name} | {scenario} | PASS");
    }
    catch (Exception ex)
    {
        failures++;
        Console.WriteLine($"{file}::{name} | {scenario} | FAIL: {ex.Message}");
    }
}
Console.WriteLine(failures == 0 ? "All tests passed." : $"{failures} tests failed.");
return failures;

internal static class Check
{
    public static void That(bool condition, string message)
    {
        if (!condition) throw new Exception(message);
    }

    public static void Equal(string expected, IEnumerable<string> actual, string what)
    {
        string joined = string.Join(",", actual);
        if (joined != expected) throw new Exception($"{what}: expected [{expected}], got [{joined}]");
    }

    public static void Throws<T>(Action action) where T : Exception
    {
        try
        {
            action();
        }
        catch (T)
        {
            return;
        }
        throw new Exception($"expected {typeof(T).Name}");
    }

    public static DesktopItem File(string name, DateTime? modified = null) =>
        new(@"C:\Desk\" + name, Path.GetFileNameWithoutExtension(name), name.EndsWith(".lnk", StringComparison.OrdinalIgnoreCase) || name.EndsWith(".url", StringComparison.OrdinalIgnoreCase) ? ItemKind.Shortcut : ItemKind.File, modified ?? new DateTime(2026, 10, 1));

    public static DesktopItem Folder(string name) => new(@"C:\Desk\" + name, name, ItemKind.Folder, new DateTime(2026, 10, 1));

    public static MonitorInfo Monitor(int left, int top, int width, int height, bool primary = false, double scale = 1, int taskbar = 48) => new()
    {
        Left = left,
        Top = top,
        Width = width,
        Height = height,
        WorkLeft = left,
        WorkTop = top,
        WorkWidth = width,
        WorkHeight = height - taskbar,
        Scale = scale,
        Primary = primary,
    };
}
