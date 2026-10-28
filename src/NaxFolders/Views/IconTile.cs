using System.Windows;
using System.Windows.Controls;
using System.Windows.Input;
using System.Windows.Media;
using System.Windows.Media.Effects;
using System.Windows.Media.Imaging;
using NaxFolders.Core.Model;
using NaxFolders.Native;

namespace NaxFolders.Views;

/// <summary>One desktop or folder item: icon, name, selection and inline rename.</summary>
internal sealed class IconTile : Border
{
    private static readonly Brush HoverBrush = Frozen(Color.FromArgb(0x30, 0xFF, 0xFF, 0xFF));
    private static readonly Brush SelectedBrush = Frozen(Color.FromArgb(0x66, 0x3D, 0x8B, 0xFF));
    private static readonly Brush SelectedBorder = Frozen(Color.FromArgb(0xCC, 0x6F, 0xA8, 0xFF));
    private static readonly Effect TextShadow = FrozenShadow();

    private readonly Image _image;
    private readonly TextBlock _label;
    private readonly Grid _grid;
    private TextBox? _editor;
    private bool _selected;
    private Point? _pressPoint;

    public ShellEntry Entry { get; }

    /// <summary>The fence that shows the tile, or null for a loose desktop icon.</summary>
    public FenceView? Fence { get; }

    public int IconSize { get; }

    public event Action<IconTile, MouseButtonEventArgs>? Pressed;
    public event Action<IconTile, MouseButtonEventArgs>? Released;
    public event Action<IconTile, Point>? DragRequested;
    public event Action<IconTile>? Activated;
    public event Action<IconTile, string>? RenameCommitted;

    public static Size CellSize(int iconSize) => new(Math.Max(iconSize + 32, 78), iconSize + 46);

    public IconTile(ShellEntry entry, FenceView? fence, int iconSize, Brush foreground)
    {
        Entry = entry;
        Fence = fence;
        IconSize = iconSize;
        Size cell = CellSize(iconSize);
        Width = cell.Width - 4;
        Height = cell.Height - 4;
        Margin = new Thickness(2);
        CornerRadius = new CornerRadius(4);
        BorderThickness = new Thickness(1);
        BorderBrush = Brushes.Transparent;
        Background = Brushes.Transparent;
        ToolTip = entry.Name;
        ToolTipService.SetInitialShowDelay(this, 900);

        _image = new Image
        {
            Width = iconSize,
            Height = iconSize,
            Margin = new Thickness(0, 4, 0, 2),
            HorizontalAlignment = HorizontalAlignment.Center,
            Stretch = Stretch.Uniform,
        };
        RenderOptions.SetBitmapScalingMode(_image, BitmapScalingMode.HighQuality);

        _label = new TextBlock
        {
            Text = entry.Name,
            Foreground = foreground,
            FontSize = 12,
            TextAlignment = TextAlignment.Center,
            TextWrapping = TextWrapping.Wrap,
            TextTrimming = TextTrimming.CharacterEllipsis,
            MaxHeight = 34,
            Margin = new Thickness(2, 0, 2, 0),
            Effect = fence is null ? TextShadow : null,
        };

        _grid = new Grid();
        _grid.RowDefinitions.Add(new RowDefinition { Height = GridLength.Auto });
        _grid.RowDefinitions.Add(new RowDefinition { Height = new GridLength(1, GridUnitType.Star) });
        Grid.SetRow(_label, 1);
        _grid.Children.Add(_image);
        _grid.Children.Add(_label);
        Child = _grid;
        AllowDrop = true;
    }

    public void SetImage(BitmapSource? image) => _image.Source = image;

    public bool IsSelected
    {
        get => _selected;
        set
        {
            _selected = value;
            UpdateLook();
        }
    }

    public bool IsRenaming => _editor is not null;

    /// <summary>A dark shadow behind the name, so white text stays readable on a bright wallpaper.</summary>
    public bool LabelShadow
    {
        get => _label.Effect is not null;
        set => _label.Effect = value ? TextShadow : null;
    }

    protected override void OnMouseEnter(MouseEventArgs e)
    {
        base.OnMouseEnter(e);
        UpdateLook();
    }

    protected override void OnMouseLeave(MouseEventArgs e)
    {
        base.OnMouseLeave(e);
        UpdateLook();
    }

    private void UpdateLook()
    {
        Background = _selected ? SelectedBrush : IsMouseOver ? HoverBrush : Brushes.Transparent;
        BorderBrush = _selected ? SelectedBorder : Brushes.Transparent;
        _label.MaxHeight = _selected ? 120 : 34;
        Panel.SetZIndex(this, _selected ? 1 : 0);
    }

    protected override void OnMouseLeftButtonDown(MouseButtonEventArgs e)
    {
        if (IsRenaming) return;
        e.Handled = true;
        if (e.ClickCount == 2)
        {
            _pressPoint = null;
            Activated?.Invoke(this);
            return;
        }
        Pressed?.Invoke(this, e);
        _pressPoint = e.GetPosition(this);
        CaptureMouse();
    }

    protected override void OnMouseMove(MouseEventArgs e)
    {
        if (_pressPoint is not { } start || e.LeftButton != MouseButtonState.Pressed) return;
        Point now = e.GetPosition(this);
        if (Math.Abs(now.X - start.X) < SystemParameters.MinimumHorizontalDragDistance && Math.Abs(now.Y - start.Y) < SystemParameters.MinimumVerticalDragDistance) return;
        _pressPoint = null;
        ReleaseMouseCapture();
        DragRequested?.Invoke(this, start);
    }

    protected override void OnMouseLeftButtonUp(MouseButtonEventArgs e)
    {
        if (_pressPoint is null) return;
        _pressPoint = null;
        ReleaseMouseCapture();
        e.Handled = true;
        Released?.Invoke(this, e);
    }

    /// <summary>Replaces the name with an editor. Enter or leaving the field renames, Escape cancels.</summary>
    public void BeginRename()
    {
        if (_editor is not null || !Entry.CanRename) return;
        _editor = new TextBox
        {
            Text = Entry.EditName,
            FontSize = 12,
            TextAlignment = TextAlignment.Center,
            TextWrapping = TextWrapping.Wrap,
            AcceptsReturn = false,
            MaxHeight = 80,
            Padding = new Thickness(0),
        };
        Grid.SetRow(_editor, 1);
        _label.Visibility = Visibility.Hidden;
        _grid.Children.Add(_editor);
        Height = double.NaN;
        MinHeight = CellSize(IconSize).Height - 4;
        _editor.KeyDown += (_, args) =>
        {
            if (args.Key == Key.Enter)
            {
                args.Handled = true;
                EndRename(commit: true);
            }
            else if (args.Key == Key.Escape)
            {
                args.Handled = true;
                EndRename(commit: false);
            }
        };
        _editor.LostKeyboardFocus += (_, _) => EndRename(commit: true);
        _editor.Loaded += (_, _) =>
        {
            _editor.Focus();
            // Select the name without its extension, as Explorer does.
            int dot = Entry.Kind == ItemKind.Folder ? -1 : _editor.Text.LastIndexOf('.');
            _editor.Select(0, dot > 0 ? dot : _editor.Text.Length);
        };
    }

    private void EndRename(bool commit)
    {
        if (_editor is null) return;
        string text = _editor.Text.Trim();
        _grid.Children.Remove(_editor);
        _editor = null;
        _label.Visibility = Visibility.Visible;
        Height = CellSize(IconSize).Height - 4;
        if (commit && text.Length > 0 && text != Entry.EditName) RenameCommitted?.Invoke(this, text);
    }

    private static SolidColorBrush Frozen(Color color)
    {
        var brush = new SolidColorBrush(color);
        brush.Freeze();
        return brush;
    }

    private static Effect FrozenShadow()
    {
        var shadow = new DropShadowEffect { ShadowDepth = 1, BlurRadius = 4, Opacity = 0.95, Color = Colors.Black };
        shadow.Freeze();
        return shadow;
    }
}
