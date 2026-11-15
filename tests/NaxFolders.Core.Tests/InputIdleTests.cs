using System.Runtime.InteropServices;
using NaxFolders.Core.Layout;
using NaxFolders.Native;

internal static class InputIdleTests
{
    public static void AddTo(List<(string File, string Name, string Scenario, Action Body)> tests)
    {
        tests.Add(("InputIdleTests.cs", "resume_uses_the_windows_input_clock", "After a long sleep, recent Windows input keeps OLED content visible, and real inactivity still fades and hides it.", () =>
        {
            const uint resumedUptime = 36_000_000, lastInput = resumedUptime - 10_000;
            TimeSpan idle = WindowsIdleTime.Since(resumedUptime, lastInput);
            Check.That(idle.TotalMilliseconds == 10_000 && OledProtection.Opacity(true, idle) == 255, "fresh input after resume did not restore visibility");
            Check.That(OledProtection.Opacity(true, WindowsIdleTime.Since(resumedUptime, resumedUptime - 75_000)) is > 0 and < 255, "the resumed desktop hid before ninety seconds");
            Check.That(OledProtection.Opacity(true, WindowsIdleTime.Since(resumedUptime, resumedUptime - 90_000)) == 0, "OLED sleep was disabled");
        }));
        tests.Add(("InputIdleTests.cs", "input_counter_rollover_and_future_timestamps", "Windows uptime rollover preserves elapsed input time; a slightly future input timestamp counts as activity instead of weeks of idle.", () =>
        {
            Check.That(WindowsIdleTime.Since(10_000, uint.MaxValue - 1_499).TotalMilliseconds == 11_500, "32-bit uptime rollover changed the idle interval");
            Check.That(WindowsIdleTime.Since(10_000, 10_016) == TimeSpan.Zero, "a future input tick underflowed");
            Check.That(WindowsIdleTime.Since(10_000, 10_000) == TimeSpan.Zero, "current input was not active");
            // Weeks without input keep OLED content hidden; only a timestamp up to a minute ahead counts as activity.
            const uint uptime = 3_000_000_000, thirtyDays = 2_592_000_000;
            Check.That(WindowsIdleTime.Since(uptime, uptime - thirtyDays).TotalDays == 30 && OledProtection.Opacity(true, WindowsIdleTime.Since(uptime, uptime - thirtyDays)) == 0,
                "thirty days without input showed OLED content again");
            Check.That(WindowsIdleTime.Since(10_000, 10_000 + 60_000) == TimeSpan.Zero, "an input timestamp a minute ahead was not activity");
        }));
        if (OperatingSystem.IsWindows()) tests.Add(("InputIdleTests.cs", "actual_idle_reader_matches_win32_after_resume", "The production idle reader agrees with Win32 input/uptime on the running .NET runtime, even when managed uptime excludes sleep.", () =>
        {
            for (int attempt = 0; attempt < 5; attempt++)
            {
                var before = new LastInput { Size = 8 };
                Check.That(GetLastInputInfo(ref before), "Windows input read failed");
                uint start = GetTickCount();
                Check.That(WindowsIdleTime.TryRead(out TimeSpan actual), "production idle read failed");
                uint end = GetTickCount();
                var after = new LastInput { Size = 8 };
                Check.That(GetLastInputInfo(ref after), "Windows input confirmation failed");
                if (before.Time != after.Time) continue;
                double low = WindowsIdleTime.Since(start, before.Time).TotalMilliseconds;
                double high = WindowsIdleTime.Since(end, after.Time).TotalMilliseconds;
                Check.That(actual.TotalMilliseconds >= low && actual.TotalMilliseconds <= high,
                    $"production idle {actual.TotalMilliseconds} is outside the Windows interval {low}..{high}");
                return;
            }
            throw new Exception("Input kept changing during every idle-clock sample");
        }));
    }

    [StructLayout(LayoutKind.Sequential)] private struct LastInput { public uint Size; public uint Time; }
    [DllImport("user32.dll")] private static extern bool GetLastInputInfo(ref LastInput input);
    [DllImport("kernel32.dll")] private static extern uint GetTickCount();
}
