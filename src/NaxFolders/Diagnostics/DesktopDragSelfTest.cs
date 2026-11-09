using System.Diagnostics;
using System.IO.MemoryMappedFiles;
using System.Runtime.InteropServices;
using System.Security.Cryptography;
using System.Text.Json;
using System.Windows;
using NaxFolders.Core.Layout;
using NaxFolders.Core.Model;
using NaxFolders.Core.Storage;
using NaxFolders.Native;
using NaxFolders.Services;
using NaxFolders.Shell;

namespace NaxFolders.Diagnostics;

/// <summary>Exercises production dragging on the real Explorer desktop without injecting mouse input or saving the production layout.</summary>
internal static class DesktopDragSelfTest
{
    private sealed record Profile(ShellEvent Event, IReadOnlyList<(int X, int Y)> Values)
    {
        public PixelRect Rect => new(Event.Left, Event.Top, Event.Right, Event.Bottom);
        public IntPtr Ghost => new(unchecked((long)(((ulong)(uint)Event.ScreenY << 32) | (uint)Event.ScreenX)));
        public object Metrics => new { BeginMs = Values[0].X / 1000.0, Updates = Values[0].Y,
            MaxUpdateMs = Values[1].X / 1000.0, TotalUpdateMs = Values[1].Y / 1000.0,
            PreviewFrames = Values[2].X, MaxPreviewMs = Values[2].Y / 1000.0,
            PaintFrames = Values[3].X, MaxPaintMs = Values[3].Y / 1000.0,
            ShellIdentityLookups = Values[4].X, CommitMs = Values[4].Y / 1000.0,
            MaxPreviewGapMs = Values[5].X / 1000.0, BufferFailure = Values[5].Y,
            EnumerateMs = Values[6].X / 1000.0, PositionMs = Values[6].Y / 1000.0,
            MovedItems = Values[7].X, NotifyMs = Values[7].Y / 1000.0,
            PreviewError = Values[8].X, PreviewWidth = Values[8].Y, PreviewHeight = Values[9].X, PreviewIconic = Values[9].Y,
            PaintBatches = Values[10].X, SuppressedPaints = Values[10].Y, RepaintMessage = Values[11].X, StateMessage = Values[11].Y,
            Replays = Values[12].X, TotalReplayMs = Values[12].Y / 1000.0, MaxReplayMs = Values[13].X / 1000.0, FastReplays = Values[13].Y };
    }

    public static int Run(string folder, bool visual)
    {
        if (Directory.Exists(folder)) return 2;
        Directory.CreateDirectory(folder);
        var app = new Application { ShutdownMode = ShutdownMode.OnExplicitShutdown };
        int exit = 1;
        app.Startup += async (_, _) =>
        {
            string production = Path.Combine(Log.DataFolder, "layout.json");
            byte[] saved = File.ReadAllBytes(production);
            byte[] hash = SHA256.HashData(saved);
            File.WriteAllBytes(Path.Combine(folder, "production-layout-backup.json"), saved);
            DesktopLayout layout = LayoutJson.Deserialize(System.Text.Encoding.UTF8.GetString(saved));
            layout.Settings.OledMode = false;
            layout.Settings.AutoCategorizeAppsAndGames = false;
            layout.Settings.ApplyRulesToNewItems = false;
            string scratch = Path.Combine(folder, "test-layout.json");
            File.WriteAllText(scratch, LayoutJson.Serialize(layout));
            var controller = new DesktopController(new LayoutStore(scratch), diagnostic: true);
            using var worker = new ShellWorker();
            var icons = new DesktopIcons();
            DesktopSnapshot? original = null;
            TaskCompletionSource<Profile>? pending = null;
            var results = new List<object>();
            var lines = new List<string>();
            IntPtr list = ExplorerWindows.FindIconList();
            uint command = Win32.RegisterWindowMessage(ShellProtocol.DiagnosticDragMessage);
            RedrawSelfTest.DesktopPreview? preview = null;
            controller.DiagnosticEvent += (e, points) =>
            {
                if (e.Kind == ShellEventKind.DragProfile && points.Count >= 14) pending?.TrySetResult(new Profile(e, points));
            };
            void Send(int operation, int index = 0, int x = 0, int y = 0)
            {
                if (x is < short.MinValue or > short.MaxValue || y is < short.MinValue or > short.MaxValue) throw new InvalidOperationException("Test coordinate is outside the diagnostic range.");
                long packed = (ushort)x | ((long)(ushort)y << 16);
                if (SendMessageTimeout(list, command, new IntPtr(operation | (index << 8)), new IntPtr(packed), 2, 3000, out IntPtr reply) == IntPtr.Zero || reply == IntPtr.Zero)
                    throw new InvalidOperationException($"Native diagnostic command {operation} was not accepted.");
            }
            async Task<Profile> ReadProfile()
            {
                pending = new TaskCompletionSource<Profile>(); Send(5);
                return await pending.Task.WaitAsync(TimeSpan.FromSeconds(3));
            }
            async Task WaitReady()
            {
                for (int attempt = 0; attempt < 200 && !controller.DiagnosticReady; attempt++) await Task.Delay(50);
                if (!controller.DiagnosticReady) throw new InvalidOperationException("The real desktop controller did not finish syncing.");
            }
            async Task<PixelRect> Move(int index, string name, int dx, int dy)
            {
                SharedState state = ReadState();
                SharedFence fence = state.Fences[index];
                var from = new PixelRect(fence.Left, fence.Top, fence.Right, fence.Bottom);
                int x = (from.Left + from.Right) / 2, y = from.Top + state.HeaderHeight / 2;
                Send(1, index, x, y);
                var watch = Stopwatch.StartNew();
                var delivery = new List<double>();
                for (int step = 1; step <= 120; step++)
                {
                    long start = Stopwatch.GetTimestamp();
                    Send(2, index, x + dx * step / 120, y + dy * step / 120);
                    delivery.Add(Stopwatch.GetElapsedTime(start).TotalMilliseconds);
                    await Task.Delay(8);
                }
                double movementMs = watch.Elapsed.TotalMilliseconds;
                Send(3);
                var settle = Stopwatch.StartNew();
                using var probeCancellation = new CancellationTokenSource();
                var responsiveness = new List<double>();
                Task probe = Task.Run(async () =>
                {
                    while (!probeCancellation.IsCancellationRequested)
                    {
                        long start = Stopwatch.GetTimestamp();
                        if (SendMessageTimeout(list, command, new IntPtr(6), IntPtr.Zero, 2, 3000, out IntPtr pong) == IntPtr.Zero || pong != new IntPtr(1))
                            throw new InvalidOperationException("Explorer stopped answering during post-drop sync.");
                        responsiveness.Add(Stopwatch.GetElapsedTime(start).TotalMilliseconds);
                        await Task.Delay(10);
                    }
                });
                try { await Task.Delay(1200); await WaitReady(); }
                finally { probeCancellation.Cancel(); await probe; }
                Profile profile = await ReadProfile();
                if (profile.Values.Count > 14)
                {
                    using var explorer = Process.GetProcessesByName("explorer").Single();
                    var modules = explorer.Modules.Cast<ProcessModule>().ToArray();
                    File.WriteAllLines(Path.Combine(folder, "paint-stack.txt"), profile.Values.Skip(14).Select(p =>
                    {
                        long address = unchecked((long)(((ulong)(uint)p.Y << 32) | (uint)p.X));
                        ProcessModule? module = modules.FirstOrDefault(m => address >= m.BaseAddress.ToInt64() && address - m.BaseAddress.ToInt64() < m.ModuleMemorySize);
                        return module is null ? address.ToString("X") : $"{module.FileName}+0x{address - module.BaseAddress.ToInt64():X}";
                    }));
                }
                SharedFence actual = ReadState().Fences[index];
                var committed = new PixelRect(actual.Left, actual.Top, actual.Right, actual.Bottom);
                if (committed != profile.Rect) throw new InvalidOperationException($"The controller changed the native drop rectangle for {name}: native={profile.Rect}, controller={committed}.");
                results.Add(new { Fence = name, From = from, To = committed, MovementMs = movementMs,
                    ApproxPreviewFps = profile.Values[2].X * 1000 / movementMs, MaxCommandMs = delivery.Max(),
                    P95CommandMs = delivery.Order().ElementAt((int)(delivery.Count * .95)),
                    SettleObservationMs = settle.Elapsed.TotalMilliseconds,
                    MaxPostDropResponseMs = responsiveness.Count > 0 ? responsiveness.Max() : 0,
                    ResponseSamples = responsiveness.Count,
                    controller.DiagnosticMaxReadMs, controller.DiagnosticMaxMoveMs, controller.DiagnosticReadTrace, Native = profile.Metrics });
                File.WriteAllText(Path.Combine(folder, "batch-probe.txt"), $"List: {DesktopPaintBatch.LastWindow}; expected list: {list}; reply: {DesktopPaintBatch.LastReply}; error: {DesktopPaintBatch.LastError}; process: {Environment.ProcessId}");
                File.WriteAllText(Path.Combine(folder, "metrics.json"), JsonSerializer.Serialize(results, new JsonSerializerOptions { WriteIndented = true }));
                if (profile.Values[4].Y > 250000 || responsiveness.Any(ms => ms > 250))
                    throw new InvalidOperationException($"{name} stalled the desktop longer than 250 ms; see metrics.json.");
                if (profile.Values[8].X != 0) throw new InvalidOperationException($"The native preview failed for {name}: Win32 error {profile.Values[8].X}.");
                lines.Add($"DesktopDragSelfTest::{name} | Actual Explorer fence and production controller committed {dx},{dy}; drop and post-drop responses stayed below 250 ms. | PASS");
                return committed;
            }
            try
            {
                if (list == IntPtr.Zero) throw new InvalidOperationException("Explorer's desktop is unavailable.");
                original = await worker.Run(icons.Read);
                File.WriteAllText(Path.Combine(folder, "original-positions.json"), JsonSerializer.Serialize(original.Positions.ToDictionary(pair => pair.Key, pair => new[] { pair.Value.X, pair.Value.Y })));
                controller.Start();
                await WaitReady();
                SharedState initial = ReadState();
                using (var batch = new DesktopPaintBatch())
                    File.WriteAllText(Path.Combine(folder, "ui-batch-probe.txt"), $"UI thread: {DesktopPaintBatch.LastWindow}, {DesktopPaintBatch.LastReply}, {DesktopPaintBatch.LastError}");
                string workerProbe = await worker.Run(() =>
                {
                    using var batch = new DesktopPaintBatch();
                    return $"Worker thread: {DesktopPaintBatch.LastWindow}, {DesktopPaintBatch.LastReply}, {DesktopPaintBatch.LastError}";
                });
                File.AppendAllText(Path.Combine(folder, "ui-batch-probe.txt"), Environment.NewLine + workerProbe);
                if (initial.ControllerProcessId != Environment.ProcessId || initial.DiagnosticMode != 1) throw new InvalidOperationException("The isolated controller does not own the diagnostic state.");
                for (int index = 0; index < initial.Count; index++)
                {
                    SharedFence fence = initial.Fences[index];
                    if (fence.RolledUp != 0) continue;
                    int distance = initial.CellWidth >= 16 ? initial.CellWidth * 2 : 160;
                    int dx = fence.Left >= distance + 10 ? -distance : distance;
                    string name = fence.Title;
                    await Move(index, name + " outbound", dx, 0);
                    await Move(index, name + " return", -dx, 0);
                }
                // Exercise actual work-area corners, then verify that a second sync keeps their exact edges.
                if (initial.Count > 0)
                {
                    var origin = new Win32.POINT(); Win32.ClientToScreen(list, ref origin);
                    var monitor = Monitors.Enumerate().First(m => m.Primary);
                    var area = new PixelRect(monitor.WorkLeft - origin.X, monitor.WorkTop - origin.Y,
                        monitor.WorkLeft + monitor.WorkWidth - origin.X, monitor.WorkTop + monitor.WorkHeight - origin.Y);
                    for (int corner = 0; corner < 4; corner++)
                    {
                        SharedFence current = ReadState().Fences[0];
                        int width = current.Right - current.Left, height = current.Bottom - current.Top;
                        int x = (corner & 1) != 0 ? area.Right - width - 9 : area.Left + 9;
                        int y = (corner & 2) != 0 ? area.Bottom - height - 9 : area.Top + 9;
                        PixelRect snapped = await Move(0, $"Corner {corner}", x - current.Left, y - current.Top);
                        if (((corner & 1) != 0 ? snapped.Right != area.Right : snapped.Left != area.Left) ||
                            ((corner & 2) != 0 ? snapped.Bottom != area.Bottom : snapped.Top != area.Top))
                            throw new InvalidOperationException($"Corner {corner} did not stay aligned to the real monitor work area: {snapped}.");
                        lines.Add($"DesktopDragSelfTest::corner_{corner} | Both actual monitor work-area edges remain flush after controller sync. | PASS");
                    }
                }
                if (visual && initial.Count > 0)
                {
                    int index = Array.FindIndex(initial.Fences, 0, initial.Count, fence => fence.Title is "Apps" or "Games" or "Spiele");
                    index = Math.Max(0, index);
                    SharedFence fence = ReadState().Fences[index];
                    int x = (fence.Left + fence.Right) / 2, y = fence.Top + initial.HeaderHeight / 2;
                    Send(1, index, x, y); Send(2, index, x - 76, y);
                    Profile active = await ReadProfile();
                    if (active.Ghost == IntPtr.Zero || !IsWindowVisible(active.Ghost)) throw new InvalidOperationException("The actual native preview window is not visible.");
                    var rect = new PixelRect(fence.Left, fence.Top, fence.Right, fence.Bottom);
                    preview = new RedrawSelfTest.DesktopPreview(list, rect);
                    preview.ShowNativePreview(active.Ghost, rect.Width, rect.Height);
                    File.WriteAllText(Path.Combine(folder, "visual-ready.txt"), "Inspect the DWM thumbnail of the real native desktop drag window.");
                    for (int wait = 0; wait < 240 && !File.Exists(Path.Combine(folder, "visual-pass.txt")); wait++) await Task.Delay(250);
                    if (!File.Exists(Path.Combine(folder, "visual-pass.txt")) || File.ReadAllText(Path.Combine(folder, "visual-pass.txt")).Trim() != "PASS") throw new InvalidOperationException("The actual native drag preview was not visually verified.");
                    Send(4);
                    lines.Add("DesktopDragSelfTest::native_preview | DWM thumbnail of the real Explorer-hosted drag preview inspected. | PASS");
                }
                exit = 0;
            }
            catch (Exception error) { lines.Add("DesktopDragSelfTest::run | " + error + " | FAIL"); }
            finally
            {
                try
                {
                    preview?.Dispose();
                    controller.Shutdown();
                    if (original is not null)
                    {
                        await worker.Run(() => { icons.Move(original.Positions); return true; });
                        await Task.Delay(250);
                        DesktopSnapshot restored = await worker.Run(icons.Read);
                        bool exact = original.Positions.All(pair => restored.Positions.TryGetValue(pair.Key, out var point) && point == pair.Value);
                        lines.Add("DesktopDragSelfTest::restore_positions | Every original desktop icon position restored. | " + (exact ? "PASS" : "FAIL"));
                        if (!exact) exit = 1;
                    }
                    if (!SHA256.HashData(File.ReadAllBytes(production)).SequenceEqual(hash)) throw new InvalidOperationException("The production layout changed during the isolated diagnostic.");
                    lines.Add("DesktopDragSelfTest::production_layout | Production layout hash unchanged. | PASS");
                    await worker.Run(() => { icons.Reset(); return true; });
                }
                catch (Exception error) { exit = 1; lines.Add("DesktopDragSelfTest::cleanup | " + error + " | FAIL"); }
                File.WriteAllLines(Path.Combine(folder, "results.txt"), lines);
                app.Shutdown(exit);
            }
        };
        app.Run();
        return exit;
    }

    private static SharedState ReadState()
    {
        using var map = MemoryMappedFile.OpenExisting(ShellProtocol.StateMappingName);
        using var view = map.CreateViewAccessor(0, ShellProtocol.StateSize, MemoryMappedFileAccess.Read);
        byte[] bytes = new byte[ShellProtocol.StateSize]; view.ReadArray(0, bytes, 0, bytes.Length);
        IntPtr buffer = Marshal.AllocHGlobal(bytes.Length);
        try { Marshal.Copy(bytes, 0, buffer, bytes.Length); return Marshal.PtrToStructure<SharedState>(buffer); }
        finally { Marshal.FreeHGlobal(buffer); }
    }
    [DllImport("user32.dll")] private static extern IntPtr SendMessageTimeout(IntPtr window, uint message, IntPtr wParam, IntPtr lParam, uint flags, uint timeout, out IntPtr result);
    [DllImport("user32.dll")] private static extern bool IsWindowVisible(IntPtr window);
}
