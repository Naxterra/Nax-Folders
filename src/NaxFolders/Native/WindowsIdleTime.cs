using System.Runtime.InteropServices;

namespace NaxFolders.Native;

internal static class WindowsIdleTime
{
    [StructLayout(LayoutKind.Sequential)]
    private struct LastInput { public uint Size; public uint Time; }

    [DllImport("user32.dll")]
    private static extern bool GetLastInputInfo(ref LastInput input);

    [DllImport("kernel32.dll")]
    private static extern uint GetTickCount();

    public static bool TryRead(out TimeSpan idle)
    {
        var input = new LastInput { Size = (uint)Marshal.SizeOf<LastInput>() };
        idle = TimeSpan.Zero;
        if (!GetLastInputInfo(ref input)) return false;
        // LASTINPUTINFO uses the Windows uptime clock. Environment.TickCount excludes sleep on .NET 11,
        // so subtracting it after resume underflows and repeatedly hides content immediately after input.
        idle = Since(GetTickCount(), input.Time);
        return true;
    }

    private const uint FutureTolerance = 60_000;

    internal static TimeSpan Since(uint uptime, uint lastInput)
    {
        uint elapsed = unchecked(uptime - lastInput);
        // Windows can report an input timestamp slightly ahead of the current tick (for example SendInput). Only a
        // timestamp up to a minute ahead counts as activity, so weeks without input still keep the content hidden, and
        // ordinary 32-bit uptime rollover still produces the correct delta.
        uint ahead = unchecked(lastInput - uptime);
        return TimeSpan.FromMilliseconds(ahead != 0 && ahead <= FutureTolerance ? 0 : elapsed);
    }
}
