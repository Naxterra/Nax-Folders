using System.Runtime.InteropServices;
using System.Text.Json;
using System.Windows;
using System.Windows.Interop;
using System.Windows.Media;
using System.Windows.Media.Imaging;
using System.Windows.Threading;
using NaxFolders.Core.Layout;
using NaxFolders.Core.Model;
using NaxFolders.Native;
using NaxFolders.Services;
using NaxFolders.Shell;

namespace NaxFolders.Diagnostics;

/// <summary>An opt-in live rendering test. Never reads or writes layout.json, changes desktop files, or simulates mouse input.</summary>
internal static class RedrawSelfTest
{
    public static int Run(string folder, bool checkHover = false, bool checkOled = false)
    {
        Directory.CreateDirectory(folder);
        var app = new Application { ShutdownMode = ShutdownMode.OnExplicitShutdown };
        int exitCode = 1;
        app.Startup += async (_, _) =>
        {
            var lines = new List<string>();
            using var worker = new ShellWorker();
            var icons = new DesktopIcons();
            DesktopSnapshot? original = null;
            ExplorerBridge? bridge = null;
            ShellEvent? paintStatus = null;
            int hoveredFence = -1;
            DesktopPreview? preview = null;
            using var window = new HwndSource(new HwndSourceParameters("Nax-Folders redraw self-test") { Width = 0, Height = 0, WindowStyle = 0 });
            window.AddHook((IntPtr hwnd, int message, IntPtr wParam, IntPtr lParam, ref bool handled) =>
            {
                if (bridge?.TryHandleMessage(message, wParam, lParam) == true)
                {
                    handled = true;
                    return new IntPtr(1);
                }
                return IntPtr.Zero;
            });
            try
            {
                // A competing desktop organizer would invalidate the measurement and could override restoration.
                IntPtr list = ExplorerWindows.FindIconList();
                GetWindowThreadProcessId(list, out uint explorerPid);
                using var explorer = System.Diagnostics.Process.GetProcessById((int)explorerPid);
                if (explorer.Modules.Cast<System.Diagnostics.ProcessModule>().Any(module => module.ModuleName.Equals("DesktopDock64.dll", StringComparison.OrdinalIgnoreCase))
                    && !Environment.GetCommandLineArgs().Contains("--fences-disabled"))
                    throw new InvalidOperationException("Disable Fences temporarily before running this test, then pass --fences-disabled to acknowledge it. No desktop changes were made.");

                original = await worker.Run(icons.Read);
                if (original.Positions.Count < 3) throw new InvalidOperationException("At least three desktop icons are needed.");
                File.WriteAllText(Path.Combine(folder, "original-positions.json"), JsonSerializer.Serialize(original.Positions.ToDictionary(p => p.Key, p => new[] { p.Value.X, p.Value.Y }), new JsonSerializerOptions { WriteIndented = true }));
                bridge = new ExplorerBridge(Dispatcher.CurrentDispatcher, window.Handle);
                var attached = new TaskCompletionSource();
                bridge.EventReceived += (e, _) =>
                {
                    if (e.Kind == ShellEventKind.Attached) attached.TrySetResult();
                    if (e.Kind is ShellEventKind.Attached or ShellEventKind.Detached) lines.Add($"Module event: {e.Kind}, instance={e.Top}.");
                    if (e.Kind == ShellEventKind.PaintStatus)
                    {
                        paintStatus = e;
                        lines.Add($"Paint diagnostics: flags={e.Fence}, begin={e.Left}, end={e.Top}, buffered={e.Right}, result={e.Bottom}, failure={e.ScreenX}, identityFailure={e.ScreenY}");
                    }
                    if (e.Kind == ShellEventKind.HoverExpansion)
                    {
                        hoveredFence = e.Fence;
                        lines.Add($"Hover event: fence={e.Fence}, instance={e.Top}.");
                        File.WriteAllText(Path.Combine(folder, "hover-state.txt"), e.Fence.ToString());
                    }
                };
                bridge.AttachFailed += reason => attached.TrySetException(new InvalidOperationException(reason));
                bridge.Publish(32, 15, false, [], null);
                if (!bridge.Attach(Path.Combine(AppContext.BaseDirectory, "NaxFolders.Shell.dll"))) throw new InvalidOperationException("Module attachment failed.");
                await attached.Task.WaitAsync(TimeSpan.FromSeconds(8));
                lines.Add("RedrawSelfTest::attach | Native module attached to the actual Explorer desktop. | PASS");

                var gridOrigin = FenceGrid.OriginOf(original.Positions.Values, original.CellWidth, original.CellHeight);
                var grid = new FenceGrid(32, original.CellWidth, original.CellHeight, 6, original.AlignToGrid ? gridOrigin : null, original.AnchorInset);
                lines.Add($"Explorer grid: cell={original.CellWidth}x{original.CellHeight}, image={original.IconSize}, anchorInset={original.AnchorInset}.");
                var monitor = Monitors.Enumerate().First(m => m.Primary);
                var origin = new Win32.POINT { X = monitor.WorkLeft, Y = monitor.WorkTop };
                ScreenToClient(list, ref origin);
                var work = new PixelRect(origin.X, origin.Y, origin.X + monitor.WorkWidth, origin.Y + monitor.WorkHeight);
                int width = 4 * original.CellWidth + 12, height = 2 * original.CellHeight + 38;
                string[] ids = original.Positions.Keys.Take(3).ToArray();
                // Find space for both alternating rectangles without displacing any non-test icon.
                PixelRect? available = null;
                for (int y = work.Top + 50; y + height < work.Bottom && available is null; y += original.CellHeight)
                    for (int x = work.Right - width - 30; x - 2 * original.CellWidth > work.Left; x -= original.CellWidth)
                    {
                        PixelRect candidate = grid.Snap(new PixelRect(x, y, x + width, y + height), work);
                        var region = new RectD(candidate.Left - 2 * original.CellWidth, candidate.Top, candidate.Width + 2 * original.CellWidth, candidate.Height);
                        bool occupied = original.Positions.Any(p => !ids.Contains(p.Key) && region.IntersectsWith(new RectD(p.Value.X, p.Value.Y, original.CellWidth, original.CellHeight)));
                        if (!occupied) { available = candidate; break; }
                    }
                PixelRect start = available ?? throw new InvalidOperationException("No clear test region is available. No icons have been moved.");
                preview = new DesktopPreview(list, start);
                var targets = ids.Select((id, i) => (id, point: grid.Slots(start, ids.Length)[i])).ToDictionary(p => p.id, p => p.point, StringComparer.OrdinalIgnoreCase);
                await worker.Run(() => { icons.Move(targets); return true; });
                await Task.Delay(350);
                byte[] withoutFence = CaptureIcons(list, out int captureWidth, out int captureHeight);
                SavePng(folder, "icons-before.png", withoutFence, captureWidth, captureHeight, start);

                for (int step = 0; step < 12; step++)
                {
                    PixelRect rect = start with { Left = start.Left - step % 2 * original.CellWidth * 2, Right = start.Right - step % 2 * original.CellWidth * 2 };
                    var slots = grid.Slots(rect, ids.Length);
                    targets = ids.Select((id, i) => (id, point: slots[i])).ToDictionary(p => p.id, p => p.point, StringComparer.OrdinalIgnoreCase);
                    await worker.Run(() => { icons.Move(targets); return true; });
                    bridge.Publish(32, 15, false, [new SharedFence { Left = rect.Left, Top = rect.Top, Right = rect.Right, Bottom = rect.Bottom,
                        BodyArgb = 0xC01E1E2A, HeaderArgb = 0x40202020, TextArgb = 0xFFFFFFFF, Title = "Redraw self-test" }],
                        original.AlignToGrid ? new ShellGrid(gridOrigin.X, gridOrigin.Y, original.CellWidth, original.CellHeight, 6, grid.AnchorInset) : null);
                    preview?.SetSource(rect, step);
                    await Task.Delay(150);
                    bridge.Send(Win32.RegisterWindowMessage(ShellProtocol.QueryPaintMessage), 0, IntPtr.Zero, 1000, out _);
                    DesktopSnapshot actual = await worker.Run(icons.Read);
                    foreach (string id in ids)
                        if (actual.Positions[id] != targets[id]) throw new InvalidOperationException($"Explorer did not retain a requested test position at step {step}.");
                    byte[] pixels = CaptureIcons(list, out int w, out int h);
                    bridge.Send(Win32.RegisterWindowMessage(ShellProtocol.QueryPaintMessage), 0, IntPtr.Zero, 1000, out _);
                    await Dispatcher.Yield(DispatcherPriority.ApplicationIdle);
                    if (paintStatus is not { } status || ((status.Fence & 1) != 0 && (status.Right == 0 || status.ScreenX != 0)))
                        throw new InvalidOperationException("The native retained-icon buffer was not active; rendering cannot be certified.");
                    if (step is 0 or 11) SavePng(folder, $"icons-step-{step}.png", pixels, w, h, rect);
                    lines.Add($"RedrawSelfTest::move_{step} | Three icons remain positioned after a fence move; rendering is checked separately. | PASS");
                }
                if (preview is not null)
                {
                    lines.Add("RedrawSelfTest::rendering | Visual preview uses the desktop compositor; PrintWindow is insufficient for retained desktop surfaces. | REQUIRES_VISUAL_CHECK");
                    File.WriteAllLines(Path.Combine(folder, "results.txt"), lines);
                    // A diagnostic caller releases the preview after inspecting it. Always restore after the deadline.
                    for (int wait = 0; wait < 720 && !File.Exists(Path.Combine(folder, "continue.txt")); wait++) await Task.Delay(250);
                }
                bool inspected = File.Exists(Path.Combine(folder, "continue.txt")) && File.ReadAllText(Path.Combine(folder, "continue.txt")).Trim() == "PASS";
                lines.Add("RedrawSelfTest::rendering | Compositor preview inspected by the diagnostic caller. | " + (inspected ? "PASS" : "NOT_VERIFIED"));
                if (!inspected) throw new InvalidOperationException("The redraw preview was not verified.");

                if (checkOled)
                {
                    PixelRect last = start with { Left = start.Left - original.CellWidth * 2, Right = start.Right - original.CellWidth * 2 };
                    SharedFence testFence = new() { Left = last.Left, Top = last.Top, Right = last.Right, Bottom = last.Bottom,
                        BodyArgb = 0xC01E1E2A, HeaderArgb = 0x40202020, TextArgb = 0xFFFFFFFF, Title = "OLED restore self-test" };
                    ShellGrid? shellGrid = original.AlignToGrid ? new ShellGrid(gridOrigin.X, gridOrigin.Y, original.CellWidth, original.CellHeight, 6, grid.AnchorInset) : null;
                    bridge.Publish(32, 15, false, [testFence], shellGrid, presentationOpacity: 0);
                    preview?.SetSource(last, 20);
                    File.WriteAllText(Path.Combine(folder, "oled-hidden-ready.txt"), "All test icons and fence pixels must be absent.");
                    for (int wait = 0; wait < 240 && !File.Exists(Path.Combine(folder, "oled-hidden-pass.txt")); wait++) await Task.Delay(250);
                    if (!Accepted(folder, "oled-hidden-pass.txt")) throw new InvalidOperationException("OLED hidden compositor frame was not verified.");
                    bridge.Publish(32, 15, false, [testFence], shellGrid, presentationOpacity: 255);
                    preview?.SetSource(last, 21);
                    File.WriteAllText(Path.Combine(folder, "oled-restored-ready.txt"), "All three test icons and the fence must be visible again.");
                    for (int wait = 0; wait < 240 && !File.Exists(Path.Combine(folder, "oled-restored-pass.txt")); wait++) await Task.Delay(250);
                    if (!Accepted(folder, "oled-restored-pass.txt")) throw new InvalidOperationException("OLED restored compositor frame was not verified.");
                    lines.Add("RedrawSelfTest::oled_hide_restore | Live compositor showed no static test content while hidden, then all three icons and the title after restoring. | PASS");
                }

                if (checkHover)
                {
                    PixelRect last = start with { Left = start.Left - original.CellWidth * 2, Right = start.Right - original.CellWidth * 2 };
                    bridge.Publish(32, 15, false, [new SharedFence { Left = last.Left, Top = last.Top, Right = last.Right, Bottom = last.Bottom,
                        RolledUp = 1, ExpandOnHover = 1, BodyArgb = 0xC01E1E2A, HeaderArgb = 0x40202020, TextArgb = 0xFFFFFFFF, Title = "Hover reveal self-test" }],
                        original.AlignToGrid ? new ShellGrid(gridOrigin.X, gridOrigin.Y, original.CellWidth, original.CellHeight, 6, grid.AnchorInset) : null);
                    preview?.SetSource(last, 12);
                    var headerPoint = new Win32.POINT { X = last.Left + last.Width / 2, Y = last.Top + 16 };
                    ClientToScreen(list, ref headerPoint);
                    File.WriteAllText(Path.Combine(folder, "hover-ready.json"), JsonSerializer.Serialize(new { headerX = headerPoint.X, headerY = headerPoint.Y,
                        outsideX = headerPoint.X, outsideY = headerPoint.Y + last.Height + 30 }));
                    // The diagnostic caller uses real pointer input. No synthetic mouse message is sent to Explorer.
                    for (int wait = 0; wait < 360 && !File.Exists(Path.Combine(folder, "hover-pass.txt")); wait++) await Task.Delay(250);
                    if (hoveredFence != 0 || !Accepted(folder, "hover-pass.txt")) throw new InvalidOperationException("The real header-hover reveal was not verified.");
                    lines.Add("RedrawSelfTest::hover_reveal | Real header hover emitted the native reveal event and the live compositor showed all three icons. | PASS");
                    File.WriteAllText(Path.Combine(folder, "collapse-ready.txt"), "Move the pointer outside the fence.");
                    for (int wait = 0; wait < 240 && !File.Exists(Path.Combine(folder, "hover-collapse-pass.txt")); wait++) await Task.Delay(250);
                    if (hoveredFence != -1 || !Accepted(folder, "hover-collapse-pass.txt")) throw new InvalidOperationException("The real hover-leave collapse was not verified.");
                    lines.Add("RedrawSelfTest::hover_collapse | Leaving emitted the native close event and the live compositor showed only the title bar. | PASS");
                }
                else lines.Add("RedrawSelfTest::physical_hover | Optional pointer-driven hover check was not requested; native hover regression tests are separate. | NOT_RUN");
                exitCode = 0;
            }
            catch (Exception error) { lines.Add("RedrawSelfTest::run | " + error + " | FAIL"); }
            finally
            {
                try
                {
                    preview?.Dispose();
                    bridge?.Dispose();
                    if (original is not null)
                    {
                        await worker.Run(() => { icons.Move(original.Positions); return true; });
                        await Task.Delay(350);
                        DesktopSnapshot restored = await worker.Run(icons.Read);
                        bool exact = original.Positions.All(p => restored.Positions.TryGetValue(p.Key, out var point) && point == p.Value);
                        lines.Add("RedrawSelfTest::restore | Every original desktop icon position restored. | " + (exact ? "PASS" : "FAIL"));
                        if (!exact) exitCode = 1;
                    }
                    await worker.Run(() => { icons.Reset(); return true; });
                }
                catch (Exception error) { exitCode = 1; lines.Add("RedrawSelfTest::cleanup | " + error + " | FAIL"); }
                File.WriteAllLines(Path.Combine(folder, "results.txt"), lines);
                app.Shutdown(exitCode);
            }
        };
        app.Run();
        return exitCode;
    }

    private static bool Accepted(string folder, string file) => File.Exists(Path.Combine(folder, file)) && File.ReadAllText(Path.Combine(folder, file)).Trim() == "PASS";

    internal sealed class DesktopPreview : IDisposable
    {
        private readonly Window _window;
        private readonly IntPtr _list;
        private IntPtr _thumbnail;
        private readonly List<IntPtr> _comparisonThumbnails = [];
        private readonly double _scale;
        internal IntPtr Handle => new WindowInteropHelper(_window).Handle;

        public DesktopPreview(IntPtr list, PixelRect rect)
        {
            _list = list;
            _scale = Math.Min(1, Math.Min(1100.0 / rect.Width, 650.0 / rect.Height));
            _window = new Window { Title = "Nax-Folders redraw self-test", Width = rect.Width * _scale + 40, Height = rect.Height * _scale + 100,
                ResizeMode = ResizeMode.NoResize, Background = Brushes.Black, ShowActivated = false, Topmost = true,
                Content = new System.Windows.Controls.TextBlock { Text = "Live Explorer desktop composition", Foreground = Brushes.White, Margin = new Thickness(10) } };
            _window.Show();
            int result = DwmRegisterThumbnail(new WindowInteropHelper(_window).Handle, ExplorerWindows.Progman, out _thumbnail);
            Marshal.ThrowExceptionForHR(result);
            SetSource(rect, -1);
        }

        public void SetSource(PixelRect rect, int step)
        {
            _window.Title = $"Nax-Folders redraw self-test: move {step}";
            var source = new Win32.POINT { X = rect.Left, Y = rect.Top };
            ClientToScreen(_list, ref source);
            ScreenToClient(ExplorerWindows.Progman, ref source);
            var properties = new ThumbnailProperties { Flags = 0x1F, Visible = true, Opacity = 255, SourceClientAreaOnly = true,
                Destination = new Win32.RECT { Left = 10, Top = 40, Right = 10 + (int)(rect.Width * _scale), Bottom = 40 + (int)(rect.Height * _scale) },
                Source = new Win32.RECT { Left = source.X, Top = source.Y, Right = source.X + rect.Width, Bottom = source.Y + rect.Height } };
            Marshal.ThrowExceptionForHR(DwmUpdateThumbnailProperties(_thumbnail, ref properties));
        }

        public void ShowNativePreview(IntPtr source, int width, int height)
        {
            if (_thumbnail != IntPtr.Zero) DwmUnregisterThumbnail(_thumbnail);
            Marshal.ThrowExceptionForHR(DwmRegisterThumbnail(new WindowInteropHelper(_window).Handle, source, out _thumbnail));
            _window.Title = "Actual Explorer fence drag preview";
            ((System.Windows.Controls.TextBlock)_window.Content).Text = "Actual native drag window, real desktop icons";
            var properties = new ThumbnailProperties { Flags = 0x1F, Visible = true, Opacity = 255, SourceClientAreaOnly = true,
                Destination = new Win32.RECT { Left = 10, Top = 40, Right = 10 + (int)(width * _scale), Bottom = 40 + (int)(height * _scale) },
                Source = new Win32.RECT { Left = 0, Top = 0, Right = width, Bottom = height } };
            Marshal.ThrowExceptionForHR(DwmUpdateThumbnailProperties(_thumbnail, ref properties));
        }

        public void ShowComparison(PixelRect first, PixelRect second)
        {
            foreach (IntPtr old in _comparisonThumbnails) DwmUnregisterThumbnail(old);
            _comparisonThumbnails.Clear();
            Marshal.ThrowExceptionForHR(DwmRegisterThumbnail(new WindowInteropHelper(_window).Handle, ExplorerWindows.Progman, out IntPtr other));
            _comparisonThumbnails.Add(other);
            double scale = Math.Min(1, 1400.0 / (first.Width + second.Width));
            _window.Title = "Apps and Games live desktop comparison";
            _window.Width = (first.Width + second.Width) * scale + 60;
            _window.Height = Math.Max(first.Height, second.Height) * scale + 100;
            ((System.Windows.Controls.TextBlock)_window.Content).Text = "Apps and Games: actual desktop layout";
            void Set(IntPtr thumbnail, PixelRect rect, int x)
            {
                var source = new Win32.POINT { X = rect.Left, Y = rect.Top };
                ClientToScreen(_list, ref source); ScreenToClient(ExplorerWindows.Progman, ref source);
                var properties = new ThumbnailProperties { Flags = 0x1F, Visible = true, Opacity = 255, SourceClientAreaOnly = true,
                    Destination = new Win32.RECT { Left = x, Top = 40, Right = x + (int)(rect.Width * scale), Bottom = 40 + (int)(rect.Height * scale) },
                    Source = new Win32.RECT { Left = source.X, Top = source.Y, Right = source.X + rect.Width, Bottom = source.Y + rect.Height } };
                Marshal.ThrowExceptionForHR(DwmUpdateThumbnailProperties(thumbnail, ref properties));
            }
            Set(_thumbnail, first, 10); Set(other, second, 30 + (int)(first.Width * scale));
        }

        public void Dispose()
        {
            foreach (IntPtr thumbnail in _comparisonThumbnails) DwmUnregisterThumbnail(thumbnail);
            _comparisonThumbnails.Clear();
            if (_thumbnail != IntPtr.Zero) DwmUnregisterThumbnail(_thumbnail);
            _thumbnail = IntPtr.Zero; _window.Close();
        }
    }

    [StructLayout(LayoutKind.Sequential)]
    private struct ThumbnailProperties
    {
        public uint Flags;
        public Win32.RECT Destination, Source;
        public byte Opacity;
        [MarshalAs(UnmanagedType.Bool)] public bool Visible;
        [MarshalAs(UnmanagedType.Bool)] public bool SourceClientAreaOnly;
    }

    [DllImport("dwmapi.dll")] private static extern int DwmRegisterThumbnail(IntPtr destination, IntPtr source, out IntPtr thumbnail);
    [DllImport("dwmapi.dll")] private static extern int DwmUpdateThumbnailProperties(IntPtr thumbnail, ref ThumbnailProperties properties);
    [DllImport("dwmapi.dll")] private static extern int DwmUnregisterThumbnail(IntPtr thumbnail);
    [DllImport("user32.dll")] private static extern bool ClientToScreen(IntPtr window, ref Win32.POINT point);

    private static byte[] CaptureIcons(IntPtr list, out int width, out int height)
    {
        GetClientRect(list, out Win32.RECT rect);
        width = rect.Right; height = rect.Bottom;
        var info = new Win32.BITMAPINFOHEADER { biSize = 40, biWidth = width, biHeight = -height, biPlanes = 1, biBitCount = 32 };
        IntPtr dc = CreateCompatibleDC(IntPtr.Zero);
        IntPtr bitmap = CreateDIBSection(dc, ref info, 0, out IntPtr bits, IntPtr.Zero, 0);
        IntPtr old = SelectObject(dc, bitmap);
        try
        {
            if (!PrintWindow(list, dc, 2)) throw new InvalidOperationException("Explorer icon capture failed.");
            var pixels = new byte[checked(width * height * 4)];
            Marshal.Copy(bits, pixels, 0, pixels.Length);
            return pixels;
        }
        finally { SelectObject(dc, old); Win32.DeleteObject(bitmap); DeleteDC(dc); }
    }

    private static void SavePng(string folder, string name, byte[] pixels, int width, int height, PixelRect crop)
    {
        // Keep only the test region. No foreground app or unrelated desktop region is captured.
        var image = BitmapSource.Create(width, height, 96, 96, PixelFormats.Bgr32, null, pixels, width * 4);
        var cropped = new CroppedBitmap(image, new Int32Rect(crop.Left, crop.Top, crop.Width, crop.Height));
        var encoder = new PngBitmapEncoder();
        encoder.Frames.Add(BitmapFrame.Create(cropped));
        using var stream = File.Create(Path.Combine(folder, name));
        encoder.Save(stream);
    }

    [DllImport("user32.dll")] private static extern bool GetClientRect(IntPtr window, out Win32.RECT rect);
    [DllImport("user32.dll")] private static extern bool ScreenToClient(IntPtr window, ref Win32.POINT point);
    [DllImport("user32.dll")] private static extern uint GetWindowThreadProcessId(IntPtr window, out uint pid);
    [DllImport("user32.dll")] private static extern bool PrintWindow(IntPtr window, IntPtr dc, uint flags);
    [DllImport("user32.dll")] private static extern IntPtr SendMessageTimeout(IntPtr window, uint message, IntPtr wParam, IntPtr lParam, uint flags, uint timeout, out IntPtr result);
    [DllImport("gdi32.dll")] private static extern IntPtr CreateCompatibleDC(IntPtr dc);
    [DllImport("gdi32.dll")] private static extern bool DeleteDC(IntPtr dc);
    [DllImport("gdi32.dll")] private static extern IntPtr SelectObject(IntPtr dc, IntPtr bitmap);
    [DllImport("gdi32.dll")] private static extern IntPtr CreateDIBSection(IntPtr dc, ref Win32.BITMAPINFOHEADER info, uint usage, out IntPtr bits, IntPtr section, uint offset);
}
