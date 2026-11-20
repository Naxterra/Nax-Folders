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
            Replays = Values[12].X, TotalReplayMs = Values[12].Y / 1000.0, MaxReplayMs = Values[13].X / 1000.0, FastReplays = Values[13].Y,
            NestedPaints = Values[14].X, MaxDrawDepth = Values[14].Y,
            ObservedFrames = Values[15].X, IconUploads = Values[15].Y, BackgroundUpdates = Values[16].X, BackgroundError = Values[16].Y,
            PreviewRetiredAfterPaint = Values[17].X, PreviewRetireTimeouts = Values[17].Y,
            PreviewRetireBlockedFlags = Values[18].X, PreviewRetireAttempts = Values[18].Y };
    }

    public static int Run(string folder, bool visual, bool scroll = false, bool exitWhileScrolled = false, bool cornersOnly = false, bool contextMenu = false, bool contextOnly = false, bool matchCategories = false, bool refresh = false)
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
            int menuRequests = 0;
            int positionNotices = 0;
            IntPtr list = ExplorerWindows.FindIconList();
            uint command = Win32.RegisterWindowMessage(ShellProtocol.DiagnosticDragMessage);
            RedrawSelfTest.DesktopPreview? preview = null;
            void CheckCancellation()
            {
                if (File.Exists(Path.Combine(folder, "cancel.txt"))) throw new OperationCanceledException("Desktop verification was cancelled.");
            }
            controller.DiagnosticEvent += (e, points) =>
            {
                if (e.Kind == ShellEventKind.DragProfile && points.Count >= 19) pending?.TrySetResult(new Profile(e, points));
                if (e.Kind == ShellEventKind.HeaderMenu) menuRequests++;
                if (e.Kind == ShellEventKind.PositionsChanged) positionNotices++;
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
            async Task CheckViewport(string name)
            {
                SharedState state = ReadState();
                CheckFrameMargins(state);
                DesktopSnapshot actual = await worker.Run(icons.Read);
                var byKey = actual.Positions.ToDictionary(pair => ItemIdentity.Key(pair.Key), pair => pair.Value);
                var grid = new FenceGrid(state.HeaderHeight, state.CellWidth, state.CellHeight, state.Padding,
                    state.AlignToGrid != 0 ? (state.GridOriginX, state.GridOriginY) : null, state.AnchorInset);
                for (int i = 0; i < state.OwnerCount; i++)
                {
                    SharedOwner owner = state.Owners[i]; SharedFence fence = state.Fences[owner.Fence];
                    var view = new FenceViewport(fence.SlotLeft, fence.SlotTop, fence.Columns, fence.VisibleRows, fence.ItemCount, fence.ScrollRow);
                    var expected = view.Position(grid, owner.Order, i);
                    if (!byKey.TryGetValue(owner.Key, out var position) || position != expected)
                        throw new InvalidOperationException($"{name}: real icon {i} is at {position}, expected {expected}.");
                    if (view.IsVisible(owner.Order) && (position.Y < fence.Top + state.HeaderHeight || position.Y + state.CellHeight > fence.Bottom))
                        throw new InvalidOperationException($"{name}: a visible icon cell leaves its viewport.");
                }
                File.WriteAllText(Path.Combine(folder, "viewport-positions.json"), JsonSerializer.Serialize(actual.Positions));
                lines.Add($"DesktopDragSelfTest::{name} | Every actual Explorer member matches its visible row or unique offscreen position. | PASS");
            }
            void CheckFrameMargins(SharedState state)
            {
                if (state.AlignToGrid != 0) return;
                for (int i = 0; i < state.Count; i++)
                {
                    SharedFence f = state.Fences[i];
                    int gutter = f.ItemCount > (long)f.Columns * f.VisibleRows ? FenceViewport.ScrollbarWidth : 0;
                    if (f.Right - f.Left != f.Columns * state.CellWidth + 2 * state.Padding + gutter ||
                        f.Bottom - f.Top != f.VisibleRows * state.CellHeight + state.HeaderHeight + state.Padding ||
                        f.SlotLeft - f.Left != state.Padding + state.AnchorInset || f.SlotTop - f.Top != state.HeaderHeight + state.Padding / 2)
                        throw new InvalidOperationException($"Fence {i} retains unequal cell margins or a partial row/column.");
                }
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
                    CheckCancellation();
                    long start = Stopwatch.GetTimestamp();
                    Send(2, index, x + dx * step / 120, y + dy * step / 120);
                    delivery.Add(Stopwatch.GetElapsedTime(start).TotalMilliseconds);
                    await Task.Delay(8);
                }
                double movementMs = watch.Elapsed.TotalMilliseconds;
                Profile moving = await ReadProfile();
                bool hadPreview = moving.Ghost != IntPtr.Zero && IsWindowVisible(moving.Ghost);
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
                Profile settled = await ReadProfile();
                // Watch the tail, not just the drop handler: repeated uploads several seconds later were invisible to
                // the former latency-only check. The background is independent and ordinary paints upload no full icon plane.
                await Task.Delay(5000); CheckCancellation();
                Profile profile = await ReadProfile();
                int tailUploads = profile.Values[15].Y - settled.Values[15].Y;
                int tailBackgrounds = profile.Values[16].X - settled.Values[16].X;
                if (tailUploads != 0 || tailBackgrounds != 0 || profile.Values[16].Y != 0)
                    throw new InvalidOperationException($"{name}: post-drop tail still wrote icons/backgrounds ({tailUploads}/{tailBackgrounds}), backdrop error={profile.Values[16].Y}.");
                if (profile.Values.Count > 19)
                {
                    using var explorer = Process.GetProcessesByName("explorer").Single();
                    var modules = explorer.Modules.Cast<ProcessModule>().ToArray();
                    File.WriteAllLines(Path.Combine(folder, "paint-stack.txt"), profile.Values.Skip(19).Select(p =>
                    {
                        long address = unchecked((long)(((ulong)(uint)p.Y << 32) | (uint)p.X));
                        ProcessModule? module = modules.FirstOrDefault(m => address >= m.BaseAddress.ToInt64() && address - m.BaseAddress.ToInt64() < m.ModuleMemorySize);
                        return module is null ? address.ToString("X") : $"{module.FileName}+0x{address - module.BaseAddress.ToInt64():X}";
                    }));
                }
                SharedFence actual = ReadState().Fences[index];
                if (actual.ScrollRow != fence.ScrollRow)
                    throw new InvalidOperationException($"{name}: moving the fence changed its visible page from {fence.ScrollRow} to {actual.ScrollRow}.");
                var committed = new PixelRect(actual.Left, actual.Top, actual.Right, actual.Bottom);
                if (committed != profile.Rect) throw new InvalidOperationException($"The controller changed the native drop rectangle for {name}: native={profile.Rect}, controller={committed}.");
                results.Add(new { Fence = name, From = from, To = committed, MovementMs = movementMs,
                    ApproxPreviewFps = profile.Values[2].X * 1000 / movementMs, MaxCommandMs = delivery.Max(),
                    P95CommandMs = delivery.Order().ElementAt((int)(delivery.Count * .95)),
                    SettleObservationMs = settle.Elapsed.TotalMilliseconds,
                    MaxPostDropResponseMs = responsiveness.Count > 0 ? responsiveness.Max() : 0,
                    ResponseSamples = responsiveness.Count,
                    TailObservationMs = 5000, TailIconUploads = tailUploads, TailBackgroundUpdates = tailBackgrounds,
                    controller.DiagnosticMaxReadMs, controller.DiagnosticMaxMoveMs, controller.DiagnosticReadTrace, Native = profile.Metrics });
                File.WriteAllText(Path.Combine(folder, "batch-probe.txt"), $"List: {DesktopPaintBatch.LastWindow}; expected list: {list}; reply: {DesktopPaintBatch.LastReply}; error: {DesktopPaintBatch.LastError}; process: {Environment.ProcessId}");
                File.WriteAllText(Path.Combine(folder, "metrics.json"), JsonSerializer.Serialize(results, new JsonSerializerOptions { WriteIndented = true }));
                if (profile.Values[17].X != (hadPreview ? 1 : 0) || profile.Values[17].Y != 0)
                    throw new InvalidOperationException($"{name}: preview handoff failed (shown={hadPreview}, completed={profile.Values[17].X}, timeouts={profile.Values[17].Y}).");
                if (profile.Values[4].Y > 250000 || responsiveness.Any(ms => ms > 250))
                    throw new InvalidOperationException($"{name} stalled the desktop longer than 250 ms; see metrics.json.");
                if (profile.Values[8].X != 0) throw new InvalidOperationException($"The native preview failed for {name}: Win32 error {profile.Values[8].X}.");
                lines.Add($"DesktopDragSelfTest::{name} | Actual Explorer fence and production controller committed {dx},{dy}; drop and post-drop responses stayed below 250 ms. | PASS");
                if (scroll) await CheckViewport(name + " viewport");
                return committed;
            }
            try
            {
                if (list == IntPtr.Zero) throw new InvalidOperationException("Explorer's desktop is unavailable.");
                original = await worker.Run(icons.Read);
                File.WriteAllText(Path.Combine(folder, "original-positions.json"), JsonSerializer.Serialize(original.Positions.ToDictionary(pair => pair.Key, pair => new[] { pair.Value.X, pair.Value.Y })));
                string probeId = original.Positions.Keys.First();
                int generationChecks = 0;
                bool staleApplied = await worker.Run(() => icons.Move(new Dictionary<string, (int X, int Y)> { [probeId] = (23, 47) },
                    stillCurrent: () => ++generationChecks == 1));
                DesktopSnapshot afterStale = await worker.Run(icons.Read);
                if (staleApplied || afterStale.Positions[probeId] != original.Positions[probeId]) throw new InvalidOperationException("An obsolete positioning transaction changed a desktop icon.");
                lines.Add("DesktopDragSelfTest::obsolete_position_transaction | A generation change during real shell identity lookup prevents the stale move. | PASS");
                if (scroll)
                {
                    Fence target = layout.Fences.First(f => f.Tabs.Any(t => t.Items.Count(original.Positions.ContainsKey) >= 8));
                    FencePlacement placement = layout.Arrangements[layout.LastSetup].Fences[target.Id];
                    MonitorInfo monitor = Monitors.Enumerate().First(m => m.Key == placement.Monitor);
                    placement.Height = (32 * monitor.Scale + original.CellHeight * 2 + 12) / monitor.Scale;
                    placement.ScrollRow = 0;
                    File.WriteAllText(scratch, LayoutJson.Serialize(layout));
                }
                controller.Start();
                if (matchCategories) controller.MatchCategoryLayouts();
                await WaitReady();
                SharedState initial = ReadState();
                int[] categories = [];
                if (matchCategories)
                {
                    // Only the Apps and Games fences are compared; a copied production layout usually has other fences too.
                    categories = controller.DiagnosticCategoryIndexes.Where(index => index < initial.Count).ToArray();
                    var pair = categories.Select(index => initial.Fences[index]).ToArray();
                    if (pair.Length < 2) throw new InvalidOperationException("The test layout has no Apps and Games fences to compare.");
                    if (pair.Select(f => (f.Columns, f.VisibleRows, Width: f.Right - f.Left, Height: f.Bottom - f.Top)).Distinct().Count() != 1)
                        throw new InvalidOperationException("Apps and Games did not receive a matching visual layout.");
                    lines.Add("DesktopDragSelfTest::matched_category_layout | Apps and Games have the same columns, rows, width and height on the actual desktop. | PASS");
                }
                CheckFrameMargins(initial);
                lines.Add("DesktopDragSelfTest::frame_margins | All free-positioned frames have complete cells, equal padding and a separate scrollbar gutter. | PASS");
                using (var batch = new DesktopPaintBatch())
                    File.WriteAllText(Path.Combine(folder, "ui-batch-probe.txt"), $"UI thread: {DesktopPaintBatch.LastWindow}, {DesktopPaintBatch.LastReply}, {DesktopPaintBatch.LastError}");
                string workerProbe = await worker.Run(() =>
                {
                    using var batch = new DesktopPaintBatch();
                    return $"Worker thread: {DesktopPaintBatch.LastWindow}, {DesktopPaintBatch.LastReply}, {DesktopPaintBatch.LastError}";
                });
                File.AppendAllText(Path.Combine(folder, "ui-batch-probe.txt"), Environment.NewLine + workerProbe);
                if (initial.ControllerProcessId != Environment.ProcessId || initial.DiagnosticMode != 1) throw new InvalidOperationException("The isolated controller does not own the diagnostic state.");
                if (scroll)
                {
                    await CheckViewport("initial overflow");
                    int scroller = Array.FindIndex(initial.Fences, 0, initial.Count, f => f.ItemCount > f.Columns * f.VisibleRows);
                    if (scroller < 0) throw new InvalidOperationException("The test did not produce overflow.");
                    for (int cycle = 0; cycle < 4; cycle++)
                    {
                        Send(7, scroller, cycle % 2 == 0 ? 4095 : 0); await Task.Delay(350); await WaitReady();
                        await CheckViewport($"scroll cycle {cycle}");
                    }
                    SharedFence wheeled = ReadState().Fences[scroller];
                    Send(8, scroller, wheeled.Left + 20, wheeled.Top + initial.HeaderHeight + 20);
                    await Task.Delay(350); await WaitReady();
                    if (ReadState().Fences[scroller].ScrollRow == 0) throw new InvalidOperationException("The native wheel path did not scroll.");
                    await CheckViewport("wheel scroll");
                    Send(7, scroller, 4095); await Task.Delay(350); await WaitReady();
                    if (exitWhileScrolled)
                    {
                        await CheckViewport("before controller exit");
                        File.WriteAllText(Path.Combine(folder, "controller-exit-ready.txt"), "The controller will exit without Shutdown; verify native process-exit recovery before restoring positions.");
                        Environment.Exit(23);
                    }
                }
                if (visual || contextOnly)
                {
                    // Observe the compositor while ordinary WM_PAINT handles every move and drop. PrintWindow would
                    // create an extra full paint and can conceal defects in partial or re-entrant desktop paints.
                    var origin = new Win32.POINT(); Win32.ClientToScreen(list, ref origin);
                    var monitor = Monitors.Enumerate().First(m => m.Primary);
                    preview = new RedrawSelfTest.DesktopPreview(list, new PixelRect(monitor.WorkLeft - origin.X,
                        monitor.WorkTop - origin.Y, monitor.WorkLeft + monitor.WorkWidth - origin.X,
                        monitor.WorkTop + monitor.WorkHeight - origin.Y));
                    if (categories.Length == 2 && !refresh)
                    {
                        PixelRect Rect(SharedFence f) => new(f.Left, f.Top, f.Right, f.Bottom);
                        preview.ShowComparison(Rect(initial.Fences[categories[0]]), Rect(initial.Fences[categories[1]]));
                    }
                    if (visual)
                    {
                        File.WriteAllText(Path.Combine(folder, "live-ready.txt"), "Observe the live desktop composition during all moves, without PrintWindow.");
                        for (int wait = 0; wait < 480 && !File.Exists(Path.Combine(folder, "live-start.txt")); wait++) { CheckCancellation(); await Task.Delay(250); }
                        if (!File.Exists(Path.Combine(folder, "live-start.txt"))) throw new InvalidOperationException("The live compositor observer was not started.");
                    }
                }
                if (refresh)
                {
                    for (int cycle = 0; cycle < 3; cycle++)
                    {
                        CheckCancellation();
                        SharedState before = ReadState();
                        int noticesBefore = positionNotices;
                        var refreshWatch = Stopwatch.StartNew();
                        await worker.Run(() => { icons.Refresh(); return true; });
                        for (int wait = 0; wait < 100 && positionNotices <= noticesBefore; wait++) await Task.Delay(100);
                        File.AppendAllText(Path.Combine(folder, "refresh-timing.txt"), $"cycle={cycle}; elapsed={refreshWatch.ElapsedMilliseconds}; notices={positionNotices - noticesBefore}{Environment.NewLine}");
                        await Task.Delay(350); await WaitReady();
                        if (positionNotices <= noticesBefore) throw new InvalidOperationException("Explorer refresh did not notify viewport recovery.");
                        await CheckViewport($"desktop refresh {cycle}");
                        await Task.Delay(1500); await WaitReady();
                        await CheckViewport($"desktop refresh {cycle} settled");
                        SharedState after = ReadState();
                        for (int i = 0; i < before.Count; i++)
                        {
                            SharedFence a = before.Fences[i], b = after.Fences[i];
                            if ((a.Left, a.Top, a.Right, a.Bottom, a.ScrollRow, a.Columns, a.VisibleRows) !=
                                (b.Left, b.Top, b.Right, b.Bottom, b.ScrollRow, b.Columns, b.VisibleRows))
                                throw new InvalidOperationException($"Refresh {cycle} changed fence {i}'s saved geometry or scroll row.");
                        }
                    }
                    Profile settled = await ReadProfile();
                    await Task.Delay(5000); await WaitReady();
                    Profile tail = await ReadProfile();
                    if (tail.Values[15].Y != settled.Values[15].Y || tail.Values[16].X != settled.Values[16].X)
                        throw new InvalidOperationException("Refresh recovery kept repainting after the viewport settled.");
                    await CheckViewport("desktop refresh idle tail");
                    lines.Add("DesktopDragSelfTest::refresh_recovery | Three real Explorer refreshes preserve every visible/parked icon, fence geometry and scroll row. | PASS");
                }
                for (int index = 0; index < initial.Count && !cornersOnly && !contextOnly && !refresh; index++)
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
                if (initial.Count > 0 && !contextOnly && !refresh)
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
                if (scroll)
                {
                    SharedFence before = ReadState().Fences[0];
                    Send(9, 0, before.Right, before.Bottom);
                    Send(2, 0, before.Right + initial.CellWidth, before.Bottom + initial.CellHeight);
                    Send(3);
                    await Task.Delay(400); await WaitReady();
                    await CheckViewport("resize clamps and reflows content");
                    SharedFence larger = ReadState().Fences[0];
                    Send(9, 0, larger.Right, larger.Bottom);
                    Send(2, 0, larger.Right, larger.Top + initial.HeaderHeight + 5);
                    Send(3);
                    await Task.Delay(400); await WaitReady();
                    await CheckViewport("minimum viewport holds a complete row");
                    Send(7, 0, 4095); await Task.Delay(350); await WaitReady();
                    await CheckViewport("bottom after resize");
                }
                if (visual && initial.Count > 0)
                {
                    if (categories.Length == 2 && !refresh)
                    {
                        SharedState final = ReadState();
                        PixelRect Rect(SharedFence f) => new(f.Left, f.Top, f.Right, f.Bottom);
                        preview?.ShowComparison(Rect(final.Fences[categories[0]]), Rect(final.Fences[categories[1]]));
                    }
                    File.WriteAllText(Path.Combine(folder, "desktop-final-ready.txt"), "Inspect the ordinary desktop compositor after all drops; no PrintWindow was used.");
                    for (int wait = 0; wait < 480 && !File.Exists(Path.Combine(folder, "desktop-final-pass.txt")); wait++) { CheckCancellation(); await Task.Delay(250); }
                    if (!File.Exists(Path.Combine(folder, "desktop-final-pass.txt")) || File.ReadAllText(Path.Combine(folder, "desktop-final-pass.txt")).Trim() != "PASS")
                        throw new InvalidOperationException("The ordinary desktop compositor was not visually verified.");
                    int index = Array.FindIndex(initial.Fences, 0, initial.Count, fence => fence.Title is "Apps" or "Games" or "Spiele");
                    index = Math.Max(0, index);
                    SharedFence fence = ReadState().Fences[index];
                    int x = (fence.Left + fence.Right) / 2, y = fence.Top + initial.HeaderHeight / 2;
                    Send(1, index, x, y); Send(2, index, x - 76, y);
                    Profile active = await ReadProfile();
                    if (active.Ghost == IntPtr.Zero || !IsWindowVisible(active.Ghost)) throw new InvalidOperationException("The actual native preview window is not visible.");
                    var rect = new PixelRect(fence.Left, fence.Top, fence.Right, fence.Bottom);
                    preview?.Dispose();
                    preview = new RedrawSelfTest.DesktopPreview(list, rect);
                    preview.ShowNativePreview(active.Ghost, rect.Width, rect.Height);
                    File.WriteAllText(Path.Combine(folder, "visual-ready.txt"), "Inspect the DWM thumbnail of the real native desktop drag window.");
                    for (int wait = 0; wait < 480 && !File.Exists(Path.Combine(folder, "visual-pass.txt")); wait++) { CheckCancellation(); await Task.Delay(250); }
                    if (!File.Exists(Path.Combine(folder, "visual-pass.txt")) || File.ReadAllText(Path.Combine(folder, "visual-pass.txt")).Trim() != "PASS") throw new InvalidOperationException("The actual native drag preview was not visually verified.");
                    Send(4);
                    lines.Add("DesktopDragSelfTest::native_preview | DWM thumbnail of the real Explorer-hosted drag preview inspected. | PASS");
                }
                if (contextMenu && initial.Count > 0)
                {
                    await Task.Delay(300);
                    controller.DiagnosticMenuOwner = preview?.Handle ?? IntPtr.Zero;
                    SharedFence f = ReadState().Fences[0];
                    bool timedOut = false;
                    var menuTimeout = new System.Windows.Threading.DispatcherTimer { Interval = TimeSpan.FromSeconds(45) };
                    menuTimeout.Tick += (_, _) => { timedOut = true; menuTimeout.Stop(); EndMenu(); };
                    File.WriteAllText(Path.Combine(folder, "context-menu-ready.txt"), "Inspect the real controller menu requested from empty fence-body padding, then dismiss it.");
                    menuTimeout.Start();
                    try
                    {
                        Send(10, 0, f.Right - 2, f.Bottom - 2);
                        for (int wait = 0; wait < 480 && !File.Exists(Path.Combine(folder, "context-menu-pass.txt")); wait++) { CheckCancellation(); await Task.Delay(250); }
                        if (timedOut || menuRequests != 1 || !File.Exists(Path.Combine(folder, "context-menu-pass.txt")) ||
                            File.ReadAllText(Path.Combine(folder, "context-menu-pass.txt")).Trim() != "PASS")
                            throw new InvalidOperationException("The fence-body context menu was not inspected and dismissed.");
                        lines.Add("DesktopDragSelfTest::body_context_menu | Empty-body native hit testing opened the controller fence menu once; visually inspected and dismissed. | PASS");
                    }
                    finally { menuTimeout.Stop(); EndMenu(); }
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
                    await Task.Delay(300);
                    DesktopSnapshot detached = await worker.Run(icons.Read);
                    bool unparked = !detached.Positions.Values.Any(FenceViewport.IsParked);
                    if (!unparked) exit = 1;
                    lines.Add("DesktopDragSelfTest::detach_unparks_overflow | Detaching the module returned every offscreen icon before manual position restoration. | " + (unparked ? "PASS" : "FAIL"));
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

    public static int RestoreAfterExit(string folder)
    {
        var app = new Application { ShutdownMode = ShutdownMode.OnExplicitShutdown };
        app.Startup += async (_, _) =>
        {
            int exit = 0; var lines = new List<string>();
            using var worker = new ShellWorker(); var icons = new DesktopIcons();
            var saved = JsonSerializer.Deserialize<Dictionary<string, int[]>>(File.ReadAllText(Path.Combine(folder, "original-positions.json")))!;
            var positions = saved.ToDictionary(p => p.Key, p => (X: p.Value[0], Y: p.Value[1]));
            try
            {
                await Task.Delay(800);
                DesktopSnapshot recovered = await worker.Run(icons.Read);
                bool visible = recovered.Positions.Count == positions.Count && !recovered.Positions.Values.Any(FenceViewport.IsParked);
                lines.Add("DesktopDragSelfTest::controller_exit_unparks | Native process-exit recovery returned every offscreen icon without controller shutdown. | " + (visible ? "PASS" : "FAIL"));
                if (!visible) exit = 1;
            }
            catch (Exception error) { exit = 1; lines.Add("Recovery probe failed: " + error); }
            finally
            {
                try
                {
                    await worker.Run(() => icons.Move(positions));
                    DesktopSnapshot restored = await worker.Run(icons.Read);
                    bool exact = positions.All(p => restored.Positions.TryGetValue(p.Key, out var actual) && actual == p.Value);
                    lines.Add("DesktopDragSelfTest::restore_after_controller_exit | Every original desktop position restored. | " + (exact ? "PASS" : "FAIL"));
                    if (!exact) exit = 1;
                    byte[] before = File.ReadAllBytes(Path.Combine(folder, "production-layout-backup.json"));
                    bool unchanged = SHA256.HashData(before).SequenceEqual(SHA256.HashData(File.ReadAllBytes(Path.Combine(Log.DataFolder, "layout.json"))));
                    lines.Add("DesktopDragSelfTest::production_layout | Production layout hash unchanged. | " + (unchanged ? "PASS" : "FAIL"));
                    if (!unchanged) exit = 1;
                }
                catch (Exception error) { exit = 1; lines.Add("Position restoration failed: " + error); }
                File.WriteAllLines(Path.Combine(folder, "recovery-results.txt"), lines);
                app.Shutdown(exit);
            }
        };
        return app.Run();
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
    [DllImport("user32.dll")] private static extern bool EndMenu();
}
