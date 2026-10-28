using System.Runtime.InteropServices;
using System.Windows;
using System.Windows.Controls;
using System.Windows.Input;
using System.Windows.Interop;
using System.Windows.Media;
using System.Windows.Shapes;
using NaxFolders.Core.Model;
using NaxFolders.Native;

namespace NaxFolders.Views;

/// <summary>
/// One transparent window per monitor that lies directly above the wallpaper and below every other window. It draws the
/// fences and the loose icons and takes the desktop's clicks, menus, keys and drops.
/// </summary>
internal sealed class DesktopSurface : Window
{
    private static readonly Brush ClickableTransparent = CreateClickable();

    private readonly DesktopController _controller;
    private readonly List<IconTile> _tiles = [];
    private readonly List<FenceView> _fences = [];
    private readonly Rectangle _band;
    private Point? _bandStart;
    private HwndSource? _source;

    public MonitorInfo Monitor { get; private set; }
    public Canvas Root { get; }
    public IntPtr Handle { get; private set; }

    /// <summary>The surface's top left corner relative to the monitor, in device independent pixels (the work area start).</summary>
    public Point Origin => new((Monitor.WorkLeft - Monitor.Left) / Monitor.Scale, (Monitor.WorkTop - Monitor.Top) / Monitor.Scale);

    public IReadOnlyList<IconTile> Tiles => _tiles;
    public IReadOnlyList<FenceView> Fences => _fences;

    public DesktopSurface(DesktopController controller, MonitorInfo monitor)
    {
        _controller = controller;
        Monitor = monitor;
        Title = "Nax-Folders desktop";
        WindowStyle = WindowStyle.None;
        AllowsTransparency = true;
        Background = ClickableTransparent;
        ShowInTaskbar = false;
        ShowActivated = false;
        ResizeMode = ResizeMode.NoResize;
        WindowStartupLocation = WindowStartupLocation.Manual;
        Left = -32000;
        Top = -32000;
        Width = 10;
        Height = 10;
        AllowDrop = true;
        FocusVisualStyle = null;

        Root = new Canvas { Background = ClickableTransparent, ClipToBounds = true, Focusable = true, FocusVisualStyle = null };
        _band = new Rectangle
        {
            Stroke = new SolidColorBrush(Color.FromArgb(0xCC, 0x6F, 0xA8, 0xFF)),
            Fill = new SolidColorBrush(Color.FromArgb(0x33, 0x3D, 0x8B, 0xFF)),
            StrokeThickness = 1,
            Visibility = Visibility.Collapsed,
            IsHitTestVisible = false,
        };
        Panel.SetZIndex(_band, 1000);
        Content = Root;

        Root.MouseLeftButtonDown += OnBackgroundDown;
        Root.MouseMove += OnBackgroundMove;
        Root.MouseLeftButtonUp += OnBackgroundUp;
        Root.MouseRightButtonUp += (_, e) =>
        {
            if (e.OriginalSource != Root) return;
            e.Handled = true;
            Point at = e.GetPosition(Root);
            _controller.ShowDesktopMenu(this, new Point(at.X + Origin.X, at.Y + Origin.Y), ScreenPointOf(e));
        };
        PreviewKeyDown += (_, e) => _controller.OnKey(this, e);
        DragEnter += (_, e) => _controller.OnDragOver(this, e);
        DragOver += (_, e) => _controller.OnDragOver(this, e);
        DragLeave += (_, _) => HideMarkers();
        Drop += (_, e) => _controller.OnDrop(this, e);
    }

    protected override void OnSourceInitialized(EventArgs e)
    {
        base.OnSourceInitialized(e);
        Handle = new WindowInteropHelper(this).Handle;
        long style = (long)Win32.GetWindowLongPtr(Handle, Win32.GWL_EXSTYLE);
        Win32.SetWindowLongPtr(Handle, Win32.GWL_EXSTYLE, (IntPtr)((style | Win32.WS_EX_TOOLWINDOW) & ~Win32.WS_EX_APPWINDOW));
        _source = HwndSource.FromHwnd(Handle);
        _source.AddHook(Hook);
        ApplyBounds();
    }

    /// <summary>Places the window over the monitor's work area, in physical pixels.</summary>
    public void ApplyBounds()
    {
        if (Handle == IntPtr.Zero) return;
        Win32.RECT bounds = Bounds();
        Win32.SetWindowPos(Handle, Win32.HWND_BOTTOM, bounds.Left, bounds.Top, bounds.Right - bounds.Left, bounds.Bottom - bounds.Top, Win32.SWP_NOACTIVATE);
    }

    private Win32.RECT Bounds()
    {
        int height = Monitor.WorkHeight;
        // A window exactly the size of the monitor counts as a fullscreen app and would hide the taskbar.
        if (Monitor.WorkWidth == Monitor.Width && Monitor.WorkHeight == Monitor.Height) height -= 1;
        return new Win32.RECT { Left = Monitor.WorkLeft, Top = Monitor.WorkTop, Right = Monitor.WorkLeft + Monitor.WorkWidth, Bottom = Monitor.WorkTop + height };
    }

    public void UpdateMonitor(MonitorInfo monitor)
    {
        Monitor = monitor;
        ApplyBounds();
    }

    private IntPtr Hook(IntPtr hwnd, int message, IntPtr wParam, IntPtr lParam, ref bool handled)
    {
        if (ShellMenuHost.TryHandle(message, wParam, lParam, out IntPtr menuResult))
        {
            handled = true;
            return menuResult;
        }
        switch (message)
        {
            case Win32.WM_WINDOWPOSCHANGING:
                // Stay at the bottom of the z-order, just above the wallpaper, also when clicked or activated.
                var position = Marshal.PtrToStructure<Win32.WINDOWPOS>(lParam);
                if ((position.flags & Win32.SWP_NOZORDER) == 0) position.hwndInsertAfter = Win32.HWND_BOTTOM;
                // WPF would size the window from its own Width and Height; the monitor's work area always wins.
                Win32.RECT bounds = Bounds();
                position.x = bounds.Left;
                position.y = bounds.Top;
                position.cx = bounds.Right - bounds.Left;
                position.cy = bounds.Bottom - bounds.Top;
                position.flags &= ~(Win32.SWP_NOMOVE | Win32.SWP_NOSIZE);
                Marshal.StructureToPtr(position, lParam, false);
                break;
            case Win32.WM_DPICHANGED:
                // WPF moves the window to the suggested rectangle; put it back on its monitor afterwards.
                Dispatcher.BeginInvoke(ApplyBounds);
                break;
        }
        return IntPtr.Zero;
    }

    /// <summary>Replaces everything shown on this monitor.</summary>
    public void Build(IEnumerable<(Fence Fence, FencePlacement Placement)> fences, IEnumerable<(ShellEntry Entry, IconPlacement Placement)> loose, int iconSize, bool hidden)
    {
        Root.Children.Clear();
        _tiles.Clear();
        _fences.Clear();
        Point origin = Origin;
        RectD work = Monitor.WorkAreaDip;
        Size cell = IconTile.CellSize(iconSize);

        foreach (var (entry, placement) in loose)
        {
            IconTile tile = _controller.CreateTile(entry, null, iconSize, Brushes.White, this);
            double x = Math.Clamp(placement.X, work.X, Math.Max(work.X, work.Right - cell.Width));
            double y = Math.Clamp(placement.Y, work.Y, Math.Max(work.Y, work.Bottom - cell.Height));
            Canvas.SetLeft(tile, x - origin.X + 2);
            Canvas.SetTop(tile, y - origin.Y + 2);
            Root.Children.Add(tile);
        }
        foreach (var (fence, placement) in fences)
        {
            var view = new FenceView(_controller, this, fence, placement);
            Canvas.SetLeft(view, placement.X - origin.X);
            Canvas.SetTop(view, placement.Y - origin.Y);
            _fences.Add(view);
            Root.Children.Add(view);
        }
        Root.Children.Add(_band);
        ApplyHidden(hidden);
    }

    public void RegisterTile(IconTile tile) => _tiles.Add(tile);

    /// <summary>Hides loose icons and fences, except fences that stay visible.</summary>
    public void ApplyHidden(bool hidden)
    {
        foreach (UIElement child in Root.Children)
        {
            if (child == _band) continue;
            bool keep = child is FenceView { Fence.KeepVisibleOnQuickHide: true };
            child.Visibility = hidden && !keep ? Visibility.Hidden : Visibility.Visible;
        }
    }

    public void HideMarkers()
    {
        foreach (FenceView fence in _fences) fence.HideMarker();
    }

    /// <summary>The screen position of a mouse event in physical pixels.</summary>
    public Point ScreenPointOf(MouseEventArgs e) => PointToScreen(e.GetPosition(this));

    public Point ScreenPointOf(DragEventArgs e) => PointToScreen(e.GetPosition(this));

    /// <summary>The fence and the tile under a point of <see cref="Root"/>.</summary>
    public (FenceView? Fence, IconTile? Tile) HitTest(Point point)
    {
        FenceView? fence = null;
        IconTile? tile = null;
        for (DependencyObject? element = Root.InputHitTest(point) as DependencyObject; element is not null && element != Root; element = ParentOf(element))
        {
            if (tile is null && element is IconTile hitTile) tile = hitTile;
            if (element is FenceView hitFence)
            {
                fence = hitFence;
                break;
            }
        }
        return (fence, tile);
    }

    private static DependencyObject? ParentOf(DependencyObject element) =>
        element is Visual or System.Windows.Media.Media3D.Visual3D ? VisualTreeHelper.GetParent(element) : LogicalTreeHelper.GetParent(element);

    private void OnBackgroundDown(object sender, MouseButtonEventArgs e)
    {
        if (e.OriginalSource != Root) return;
        Root.Focus();
        if (e.ClickCount == 2)
        {
            _bandStart = null;
            _controller.OnDesktopDoubleClick();
            return;
        }
        _bandStart = e.GetPosition(Root);
        Root.CaptureMouse();
    }

    private void OnBackgroundMove(object sender, MouseEventArgs e)
    {
        if (_bandStart is not { } start || e.LeftButton != MouseButtonState.Pressed) return;
        Point now = e.GetPosition(Root);
        var rect = new Rect(start, now);
        if (_band.Visibility != Visibility.Visible && rect.Width < 4 && rect.Height < 4) return;
        _band.Visibility = Visibility.Visible;
        Canvas.SetLeft(_band, rect.X);
        Canvas.SetTop(_band, rect.Y);
        _band.Width = rect.Width;
        _band.Height = rect.Height;
        var hits = new List<IconTile>();
        foreach (IconTile tile in _tiles)
        {
            if (!tile.IsVisible) continue;
            Point topLeft = tile.TranslatePoint(new Point(0, 0), Root);
            if (rect.IntersectsWith(new Rect(topLeft, new Size(tile.ActualWidth, tile.ActualHeight)))) hits.Add(tile);
        }
        _controller.SelectTiles(hits, add: Keyboard.Modifiers.HasFlag(ModifierKeys.Control));
    }

    private void OnBackgroundUp(object sender, MouseButtonEventArgs e)
    {
        if (_bandStart is null) return;
        bool dragged = _band.Visibility == Visibility.Visible;
        var rect = new Rect(Canvas.GetLeft(_band), Canvas.GetTop(_band), _band.Width, _band.Height);
        _bandStart = null;
        _band.Visibility = Visibility.Collapsed;
        Root.ReleaseMouseCapture();
        if (!dragged && !Keyboard.Modifiers.HasFlag(ModifierKeys.Control)) _controller.SelectTiles([], add: false);
        if (dragged)
        {
            Point origin = Origin;
            _controller.OnSelectionRectangle(this, new RectD(rect.X + origin.X, rect.Y + origin.Y, rect.Width, rect.Height), ScreenPointOf(e));
        }
    }

    private static Brush CreateClickable()
    {
        // Fully transparent pixels of a layered window let clicks through to Explorer; one step of alpha keeps them here.
        var brush = new SolidColorBrush(Color.FromArgb(1, 0, 0, 0));
        brush.Freeze();
        return brush;
    }
}
