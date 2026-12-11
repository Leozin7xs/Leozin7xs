using System.Globalization;
using System.Windows;
using System.Windows.Controls;
using System.Windows.Controls.Primitives;
using System.Windows.Input;
using System.Windows.Media;
using WPSupportTools.Core.Modules.Technician;

namespace WPSupportTools.App.Technician;

/// <summary>Desenha o mapa da pasta em blocos. Clique entra na pasta; o mouse por cima mostra nome, tamanho e caminho.</summary>
public sealed class TreemapView : FrameworkElement
{
    // Validadas para daltonismo e contraste (com texto branco); pastas x arquivos, sempre com legenda na tela.
    private static readonly Brush FolderBrush = Frozen(0x1F, 0x6F, 0xCC);
    private static readonly Brush FileBrush = Frozen(0xC2, 0x54, 0x0A);
    private static readonly Brush ContainerBrush = Frozen(0xE7, 0xEF, 0xF8);
    private static readonly Brush InkBrush = Frozen(0x1B, 0x24, 0x30);
    private static readonly Pen HoverPen = FrozenPen(0x1B, 0x24, 0x30, 2);

    private static readonly Typeface Regular = new("Segoe UI");
    private static readonly Typeface Bold = new(new FontFamily("Segoe UI"), FontStyles.Normal, FontWeights.SemiBold, FontStretches.Normal);

    public static readonly DependencyProperty FolderProperty = DependencyProperty.Register(
        nameof(Folder), typeof(DiskEntry), typeof(TreemapView),
        new FrameworkPropertyMetadata(null, FrameworkPropertyMetadataOptions.AffectsRender, (d, _) => ((TreemapView)d).Reset()));

    public static readonly DependencyProperty EnterCommandProperty = DependencyProperty.Register(
        nameof(EnterCommand), typeof(ICommand), typeof(TreemapView));

    public static readonly DependencyProperty RevealCommandProperty = DependencyProperty.Register(
        nameof(RevealCommand), typeof(ICommand), typeof(TreemapView));

    private readonly ToolTip _tip = new() { Placement = PlacementMode.Relative, MaxWidth = 420 };
    private IReadOnlyList<Tile> _tiles = [];
    private Tile? _hovered;

    public TreemapView()
    {
        ClipToBounds = true;
        _tip.PlacementTarget = this;
        Unloaded += (_, _) => _tip.IsOpen = false;
    }

    public DiskEntry? Folder
    {
        get => (DiskEntry?)GetValue(FolderProperty);
        set => SetValue(FolderProperty, value);
    }

    public ICommand? EnterCommand
    {
        get => (ICommand?)GetValue(EnterCommandProperty);
        set => SetValue(EnterCommandProperty, value);
    }

    public ICommand? RevealCommand
    {
        get => (ICommand?)GetValue(RevealCommandProperty);
        set => SetValue(RevealCommandProperty, value);
    }

    private void Reset()
    {
        _hovered = null;
        _tip.IsOpen = false;
        Relayout();
    }

    private void Relayout() => _tiles = Folder is { } folder ? Treemap.Layout(folder, ActualWidth, ActualHeight) : [];

    protected override void OnRenderSizeChanged(SizeChangedInfo sizeInfo)
    {
        base.OnRenderSizeChanged(sizeInfo);
        Relayout();
        InvalidateVisual();
    }

    protected override void OnRender(DrawingContext dc)
    {
        // Fundo transparente: sem ele, o mouse não seria percebido nos vãos.
        dc.DrawRectangle(Brushes.Transparent, null, new Rect(RenderSize));
        var dpi = VisualTreeHelper.GetDpi(this).PixelsPerDip;

        foreach (var tile in _tiles)
        {
            var rect = ToRect(tile.Rect);
            var fill = tile.HasContent ? ContainerBrush : tile.Entry.IsFolder ? FolderBrush : FileBrush;
            dc.DrawRoundedRectangle(fill, null, rect, 3, 3);

            var ink = tile.HasContent ? InkBrush : Brushes.White;
            if (tile.HasContent)
            {
                Write(dc, $"{tile.Entry.Name}  ·  {tile.Entry.SizeText}", Bold, 11.5, ink, rect.X + 6, rect.Y + 2, rect.Width - 12, dpi);
            }
            else if (rect is { Width: >= 48, Height: >= 20 })
            {
                Write(dc, tile.Entry.Name, Bold, 11.5, ink, rect.X + 6, rect.Y + 3, rect.Width - 10, dpi);
                if (rect.Height >= 38)
                    Write(dc, tile.Entry.SizeText, Regular, 11.5, ink, rect.X + 6, rect.Y + 19, rect.Width - 10, dpi);
            }
        }

        if (_hovered is { } hovered)
            dc.DrawRoundedRectangle(null, HoverPen, Rect.Inflate(ToRect(hovered.Rect), -1, -1), 3, 3);
    }

    private static void Write(DrawingContext dc, string text, Typeface face, double size, Brush brush, double x, double y, double width, double dpi)
    {
        if (width < 10)
            return;
        dc.DrawText(new FormattedText(text, CultureInfo.CurrentUICulture, FlowDirection.LeftToRight, face, size, brush, dpi)
        {
            MaxTextWidth = width,
            MaxLineCount = 1,
            Trimming = TextTrimming.CharacterEllipsis,
        }, new Point(x, y));
    }

    private static Rect ToRect(TileRect r) => new(r.X, r.Y, r.Width, r.Height);

    // Os blocos de dentro vêm depois dos de fora: o último que contém o ponto é o mais interno.
    private Tile? TileAt(Point p) => _tiles.LastOrDefault(t => t.Rect.Contains(p.X, p.Y));

    protected override void OnMouseMove(MouseEventArgs e)
    {
        base.OnMouseMove(e);
        var point = e.GetPosition(this);
        Hover(TileAt(point));

        if (_hovered is not { } tile)
            return;
        Cursor = tile.Entry.CanEnter ? Cursors.Hand : Cursors.Arrow;
        _tip.HorizontalOffset = point.X + 16;
        _tip.VerticalOffset = point.Y + 18;
        _tip.IsOpen = true;
    }

    protected override void OnMouseLeave(MouseEventArgs e)
    {
        base.OnMouseLeave(e);
        Hover(null);
    }

    private void Hover(Tile? tile)
    {
        if (tile == _hovered)
            return;
        _hovered = tile;
        InvalidateVisual();

        if (tile is null)
        {
            _tip.IsOpen = false;
            return;
        }
        _tip.Content = new TextBlock
        {
            TextWrapping = TextWrapping.Wrap,
            Text = $"{tile.Entry.Name}\n{tile.Entry.SizeText} ({tile.Entry.PercentOfParent:0.#}% da pasta)\n{tile.Entry.FullPath}",
        };
    }

    protected override void OnMouseLeftButtonUp(MouseButtonEventArgs e)
    {
        base.OnMouseLeftButtonUp(e);
        if (TileAt(e.GetPosition(this)) is { Entry.CanEnter: true } tile)
            EnterCommand?.Execute(tile.Entry);
    }

    protected override void OnMouseRightButtonUp(MouseButtonEventArgs e)
    {
        base.OnMouseRightButtonUp(e);
        if (TileAt(e.GetPosition(this)) is not { } tile)
            return;

        _tip.IsOpen = false;
        var menu = new ContextMenu();
        menu.Items.Add(new MenuItem { Header = "Mostrar no Explorador de Arquivos", Command = RevealCommand, CommandParameter = tile.Entry });
        menu.IsOpen = true;
    }

    private static SolidColorBrush Frozen(byte r, byte g, byte b)
    {
        var brush = new SolidColorBrush(Color.FromRgb(r, g, b));
        brush.Freeze();
        return brush;
    }

    private static Pen FrozenPen(byte r, byte g, byte b, double thickness)
    {
        var pen = new Pen(Frozen(r, g, b), thickness);
        pen.Freeze();
        return pen;
    }
}
