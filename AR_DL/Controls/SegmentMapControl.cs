using System.Collections.Specialized;
using System.ComponentModel;
using System.Windows;
using System.Windows.Media;
using AR_DL.Models;
using AR_DL.ViewModels;

namespace AR_DL.Controls;

/// <summary>
/// Renders a modern IDM-style proportional byte map showing every active/completed segment across [0..TotalBytes],
/// color-coded by segment status & assigned network adapter, animating live as bytes arrive.
/// </summary>
public sealed class SegmentMapControl : FrameworkElement
{
    private static readonly Color[] NicPalette =
    [
        (Color)ColorConverter.ConvertFromString("#38BDF8"), // Cyan
        (Color)ColorConverter.ConvertFromString("#10B981"), // Emerald
        (Color)ColorConverter.ConvertFromString("#F59E0B"), // Amber
        (Color)ColorConverter.ConvertFromString("#A78BFA"), // Violet
        (Color)ColorConverter.ConvertFromString("#EC4899")  // Pink
    ];

    private readonly List<INotifyPropertyChanged> _subscribedItems = [];
    private bool _renderScheduled;

    public static readonly DependencyProperty SegmentsProperty = DependencyProperty.Register(
        nameof(Segments),
        typeof(IEnumerable<SegmentViewModel>),
        typeof(SegmentMapControl),
        new FrameworkPropertyMetadata(null, FrameworkPropertyMetadataOptions.AffectsRender, OnSegmentsChanged));

    public static readonly DependencyProperty TotalBytesProperty = DependencyProperty.Register(
        nameof(TotalBytes),
        typeof(long),
        typeof(SegmentMapControl),
        new FrameworkPropertyMetadata(0L, FrameworkPropertyMetadataOptions.AffectsRender));

    public IEnumerable<SegmentViewModel>? Segments
    {
        get => (IEnumerable<SegmentViewModel>?)GetValue(SegmentsProperty);
        set => SetValue(SegmentsProperty, value);
    }

    public long TotalBytes
    {
        get => (long)GetValue(TotalBytesProperty);
        set => SetValue(TotalBytesProperty, value);
    }

    private static void OnSegmentsChanged(DependencyObject d, DependencyPropertyChangedEventArgs e)
    {
        var ctrl = (SegmentMapControl)d;
        if (e.OldValue is INotifyCollectionChanged oldCol)
            oldCol.CollectionChanged -= ctrl.OnCollectionChanged;
        if (e.NewValue is INotifyCollectionChanged newCol)
            newCol.CollectionChanged += ctrl.OnCollectionChanged;

        ctrl.RebindItemSubscriptions();
        ctrl.InvalidateVisual();
    }

    private void OnCollectionChanged(object? sender, NotifyCollectionChangedEventArgs e)
    {
        RebindItemSubscriptions();
        InvalidateVisual();
    }

    private void RebindItemSubscriptions()
    {
        foreach (var item in _subscribedItems)
            item.PropertyChanged -= OnSegmentPropertyChanged;
        _subscribedItems.Clear();

        if (Segments is null) return;
        foreach (var seg in Segments)
        {
            seg.PropertyChanged += OnSegmentPropertyChanged;
            _subscribedItems.Add(seg);
        }
    }

    private void OnSegmentPropertyChanged(object? sender, PropertyChangedEventArgs e)
    {
        if (e.PropertyName is nameof(SegmentViewModel.ProgressPercent)
            or nameof(SegmentViewModel.Status)
            or nameof(SegmentViewModel.EndByte)
            or nameof(SegmentViewModel.AssignedNetworkName))
        {
            // Coalesce burst updates from 32 segments into a single crisp Render-priority redraw!
            if (!_renderScheduled)
            {
                _renderScheduled = true;
                Dispatcher.BeginInvoke(System.Windows.Threading.DispatcherPriority.Render, () =>
                {
                    _renderScheduled = false;
                    InvalidateVisual();
                });
            }
        }
    }

    protected override void OnRender(DrawingContext dc)
    {
        double w = ActualWidth;
        double h = ActualHeight;
        if (w < 10 || h < 8) return;

        var trackRect = new Rect(0, 0, w, h);
        dc.DrawRoundedRectangle(
            new SolidColorBrush((Color)ColorConverter.ConvertFromString("#0F172A")),
            new Pen(new SolidColorBrush((Color)ColorConverter.ConvertFromString("#243149")), 1),
            trackRect, 6, 6);

        var segs = Segments?.OrderBy(s => s.StartByte).ToList();
        if (segs is null || segs.Count == 0) return;

        long total = TotalBytes;
        if (total <= 0)
            total = segs.Max(s => Math.Max(s.EndByte + 1, s.StartByte + s.DownloadedBytes));
        if (total <= 0) return;

        dc.PushClip(new RectangleGeometry(new Rect(1, 1, Math.Max(0, w - 2), Math.Max(0, h - 2)), 5, 5));

        var nicColorIndex = new Dictionary<string, int>(StringComparer.Ordinal);
        int nextColor = 0;

        var dividerPen = new Pen(new SolidColorBrush((Color)ColorConverter.ConvertFromString("#0B0F17")), 1.2);

        foreach (var seg in segs)
        {
            double xStart = Math.Clamp((double)seg.StartByte / total * w, 0, w);
            long segLen = seg.EndByte >= seg.StartByte ? (seg.EndByte - seg.StartByte + 1) : seg.DownloadedBytes;
            double segW = Math.Clamp((double)segLen / total * w, 1, w - xStart);
            double filledW = segW * Math.Clamp(seg.ProgressPercent / 100.0, 0, 1);

            string nicKey = seg.AssignedNetworkName ?? "default";
            if (!nicColorIndex.TryGetValue(nicKey, out int colorIdx))
            {
                colorIdx = nextColor++ % NicPalette.Length;
                nicColorIndex[nicKey] = colorIdx;
            }

            Color fillColor = seg.Status switch
            {
                SegmentStatus.Completed => (Color)ColorConverter.ConvertFromString("#10B981"),
                SegmentStatus.Failed => (Color)ColorConverter.ConvertFromString("#F43F5E"),
                SegmentStatus.Paused => (Color)ColorConverter.ConvertFromString("#F59E0B"),
                _ => NicPalette[colorIdx]
            };

            dc.DrawRectangle(
                new SolidColorBrush(Color.FromArgb(24, fillColor.R, fillColor.G, fillColor.B)),
                null,
                new Rect(xStart, 1, segW, h - 2));

            if (filledW > 0.5)
            {
                dc.DrawRectangle(
                    new SolidColorBrush(fillColor),
                    null,
                    new Rect(xStart, 1, filledW, h - 2));
            }

            if (xStart > 1)
            {
                dc.DrawLine(dividerPen, new Point(xStart, 0), new Point(xStart, h));
            }
        }

        dc.Pop();
    }
}
