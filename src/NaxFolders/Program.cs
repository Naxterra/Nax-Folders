using System.Diagnostics;
using System.Windows;
using System.Windows.Markup;
using NaxFolders.Native;
using NaxFolders.Services;

namespace NaxFolders;

public static class Program
{
    private const string SingleInstanceName = @"Local\Naxterra.NaxFolders.SingleInstance";
    private const string ShowEventName = @"Local\Naxterra.NaxFolders.Show";
    private const string ExitEventName = @"Local\Naxterra.NaxFolders.Exit";
    private const string MatchEventName = @"Local\Naxterra.NaxFolders.MatchCategoryLayouts";

    /// <summary>Asks the running copy to end; used by the installer and uninstaller.</summary>
    private const string ExitArgument = "--exit";

    [STAThread]
    private static int Main(string[] args)
    {
        if (args.Length == 2 && args[0] == "--inspect-categories") return Diagnostics.CategoryInspection.Run(Path.GetFullPath(args[1]));
        using var instance = new Mutex(initiallyOwned: false, SingleInstanceName);
        bool owner;
        try
        {
            owner = instance.WaitOne(0);
        }
        catch (AbandonedMutexException)
        {
            owner = true;
        }
        if (!owner)
        {
            if (args.Contains("--self-test-redraw") || args.Contains("--self-test-desktop-drag") || args.Contains("--self-test-recovery")) return 2;
            if (args.Contains(ExitArgument)) return SignalAndWaitForExit(instance) ? 0 : 1;
            if (args.Contains("--match-category-layouts")) return Signal(MatchEventName) ? 0 : 1;
            return Signal(ShowEventName) ? 0 : 1;
        }
        if (args.Contains(ExitArgument))
        {
            instance.ReleaseMutex();
            return 0;
        }

        try
        {
            int dragDiagnostic = Array.IndexOf(args, "--self-test-desktop-drag");
            int recoveryDiagnostic = Array.IndexOf(args, "--self-test-recovery");
            if (recoveryDiagnostic >= 0)
                return recoveryDiagnostic + 1 < args.Length ? Diagnostics.DesktopDragSelfTest.RestoreAfterExit(Path.GetFullPath(args[recoveryDiagnostic + 1])) : 2;
            if (dragDiagnostic >= 0)
                return dragDiagnostic + 1 < args.Length ? Diagnostics.DesktopDragSelfTest.Run(Path.GetFullPath(args[dragDiagnostic + 1]),
                    args.Contains("--visual-drag-check"), args.Contains("--scroll-check"), args.Contains("--exit-while-scrolled"),
                    args.Contains("--corner-check-only"), args.Contains("--context-menu-check") || args.Contains("--context-menu-only"),
                    args.Contains("--context-menu-only"), args.Contains("--match-category-layouts"), args.Contains("--refresh-check")) : 2;
            int diagnostic = Array.IndexOf(args, "--self-test-redraw");
            if (diagnostic >= 0)
                return diagnostic + 1 < args.Length ? Diagnostics.RedrawSelfTest.Run(Path.GetFullPath(args[diagnostic + 1]), args.Contains("--self-test-hover"), args.Contains("--self-test-oled")) : 2;
            return RunApp(args.Contains("--match-category-layouts"));
        }
        finally
        {
            instance.ReleaseMutex();
        }
    }

    private static int RunApp(bool matchCategoryLayouts)
    {
        // An elevated process does not receive Explorer's WM_COPYDATA (User Interface Privilege Isolation), so the module
        // could never report back. Refusing to start is clearer than warning about a failed attachment again and again.
        if (IsElevatedAboveExplorer())
        {
            Log.Write("Started elevated; not starting.");
            MessageBox.Show(Loc.RunningElevated, Loc.AppName, MessageBoxButton.OK, MessageBoxImage.Warning);
            return 3;
        }
        Win32.AllowDarkMenus();
        var app = new Application { ShutdownMode = ShutdownMode.OnExplicitShutdown };
        app.Resources.MergedDictionaries.Add((ResourceDictionary)XamlReader.Parse(Styles));
        var controller = new DesktopController();

        app.DispatcherUnhandledException += (_, e) =>
        {
            Log.Write("Unhandled: " + e.Exception);
            e.Handled = true;
        };
        // The Explorer module notices when this process ends and gives every icon back by itself.
        AppDomain.CurrentDomain.UnhandledException += (_, e) => Log.Write("Fatal: " + e.ExceptionObject);
        app.SessionEnding += (_, _) => controller.Shutdown();
        app.Exit += (_, _) => controller.Shutdown();

        using var showEvent = new EventWaitHandle(false, EventResetMode.AutoReset, ShowEventName);
        using var exitEvent = new EventWaitHandle(false, EventResetMode.AutoReset, ExitEventName);
        using var matchEvent = new EventWaitHandle(false, EventResetMode.AutoReset, MatchEventName);
        RegisteredWaitHandle showWait = ThreadPool.RegisterWaitForSingleObject(showEvent, (_, _) => app.Dispatcher.BeginInvoke(controller.ShowFromSecondStart), null, Timeout.Infinite, executeOnlyOnce: false);
        RegisteredWaitHandle exitWait = ThreadPool.RegisterWaitForSingleObject(exitEvent, (_, _) => app.Dispatcher.BeginInvoke(controller.Exit), null, Timeout.Infinite, executeOnlyOnce: true);
        RegisteredWaitHandle matchWait = ThreadPool.RegisterWaitForSingleObject(matchEvent, (_, _) => app.Dispatcher.BeginInvoke(controller.MatchCategoryLayouts), null, Timeout.Infinite, executeOnlyOnce: false);
        try
        {
            app.Startup += (_, _) => { controller.Start(); if (matchCategoryLayouts) controller.MatchCategoryLayouts(); };
            return app.Run();
        }
        finally
        {
            showWait.Unregister(null);
            exitWait.Unregister(null);
            matchWait.Unregister(null);
            controller.Shutdown();
        }
    }

    /// <summary>
    /// True for the elevated half of a split administrator token, which is what "Run as administrator" gives while User
    /// Account Control is on. Explorer then runs below this process. With User Account Control off, both run alike.
    /// </summary>
    private static bool IsElevatedAboveExplorer()
    {
        using var identity = System.Security.Principal.WindowsIdentity.GetCurrent();
        const int TokenElevationType = 18, TokenElevationTypeFull = 2;
        return GetTokenInformation(identity.Token, TokenElevationType, out int type, sizeof(int), out _) && type == TokenElevationTypeFull;
    }

    [System.Runtime.InteropServices.DllImport("advapi32.dll", SetLastError = true)]
    private static extern bool GetTokenInformation(IntPtr token, int informationClass, out int information, int length, out int returnLength);

    private static bool Signal(string name)
    {
        if (!EventWaitHandle.TryOpenExisting(name, out EventWaitHandle? handle)) return false;
        using (handle) return handle.Set();
    }

    private static bool SignalAndWaitForExit(Mutex instance)
    {
        if (!Signal(ExitEventName)) return false;
        try
        {
            if (!instance.WaitOne(TimeSpan.FromSeconds(15))) return false;
        }
        catch (AbandonedMutexException)
        {
        }
        instance.ReleaseMutex();
        return true;
    }

    /// <summary>Thin scroll bars for the fences.</summary>
    private const string Styles = """
        <ResourceDictionary xmlns="http://schemas.microsoft.com/winfx/2006/xaml/presentation"
                            xmlns:x="http://schemas.microsoft.com/winfx/2006/xaml">
          <Style TargetType="ScrollBar">
            <Setter Property="Width" Value="6" />
            <Setter Property="MinWidth" Value="6" />
            <Setter Property="Template">
              <Setter.Value>
                <ControlTemplate TargetType="ScrollBar">
                  <Track x:Name="PART_Track" IsDirectionReversed="True">
                    <Track.Thumb>
                      <Thumb>
                        <Thumb.Template>
                          <ControlTemplate TargetType="Thumb">
                            <Border CornerRadius="3" Background="#80FFFFFF" Margin="1,2" />
                          </ControlTemplate>
                        </Thumb.Template>
                      </Thumb>
                    </Track.Thumb>
                  </Track>
                </ControlTemplate>
              </Setter.Value>
            </Setter>
          </Style>
        </ResourceDictionary>
        """;
}
