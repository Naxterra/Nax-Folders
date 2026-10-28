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

    /// <summary>Run by the app itself: waits for the given process to end and then gives Explorer its icons back.</summary>
    internal const string GuardArgument = "--guard";

    /// <summary>Asks the running copy to end; used by the installer and uninstaller.</summary>
    private const string ExitArgument = "--exit";

    /// <summary>Shows Explorer's desktop icons; used by the uninstaller after the app has ended.</summary>
    private const string RestoreIconsArgument = "--restore-icons";

    [STAThread]
    private static int Main(string[] args)
    {
        if (args.Length >= 2 && args[0] == GuardArgument && int.TryParse(args[1], out int processId)) return RunGuard(processId);
        if (args.Contains(RestoreIconsArgument))
        {
            ExplorerDesktop.RestoreIcons();
            return 0;
        }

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
            if (args.Contains(ExitArgument)) return SignalAndWaitForExit(instance) ? 0 : 1;
            return Signal(ShowEventName) ? 0 : 1;
        }
        if (args.Contains(ExitArgument))
        {
            instance.ReleaseMutex();
            return 0;
        }

        try
        {
            return RunApp();
        }
        finally
        {
            instance.ReleaseMutex();
        }
    }

    private static int RunApp()
    {
        Win32.AllowDarkMenus();
        var app = new Application { ShutdownMode = ShutdownMode.OnExplicitShutdown };
        app.Resources.MergedDictionaries.Add((ResourceDictionary)XamlReader.Parse(Styles));
        var controller = new DesktopController();

        app.DispatcherUnhandledException += (_, e) =>
        {
            Log.Write("Unhandled: " + e.Exception);
            e.Handled = true;
        };
        AppDomain.CurrentDomain.UnhandledException += (_, e) =>
        {
            Log.Write("Fatal: " + e.ExceptionObject);
            ExplorerDesktop.RestoreIcons();
        };
        app.SessionEnding += (_, _) => controller.Shutdown();
        app.Exit += (_, _) => controller.Shutdown();

        using var showEvent = new EventWaitHandle(false, EventResetMode.AutoReset, ShowEventName);
        using var exitEvent = new EventWaitHandle(false, EventResetMode.AutoReset, ExitEventName);
        RegisteredWaitHandle showWait = ThreadPool.RegisterWaitForSingleObject(showEvent, (_, _) => app.Dispatcher.BeginInvoke(controller.ShowFromSecondStart), null, Timeout.Infinite, executeOnlyOnce: false);
        RegisteredWaitHandle exitWait = ThreadPool.RegisterWaitForSingleObject(exitEvent, (_, _) => app.Dispatcher.BeginInvoke(controller.Exit), null, Timeout.Infinite, executeOnlyOnce: true);
        try
        {
            app.Startup += (_, _) => controller.Start();
            return app.Run();
        }
        finally
        {
            showWait.Unregister(null);
            exitWait.Unregister(null);
            controller.Shutdown();
        }
    }

    private static int RunGuard(int processId)
    {
        try
        {
            using Process process = Process.GetProcessById(processId);
            process.WaitForExit();
        }
        catch (ArgumentException)
        {
            // Already gone.
        }
        // A new copy that started in the meantime hides the icons itself and must not be undone.
        Thread.Sleep(1500);
        if (Mutex.TryOpenExisting(SingleInstanceName, out Mutex? running))
        {
            running.Dispose();
            return 0;
        }
        ExplorerDesktop.RestoreIcons();
        return 0;
    }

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
