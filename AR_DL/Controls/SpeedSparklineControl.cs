using System.Collections.Specialized;
using System.Globalization;
using System.Windows;
using System.Windows.Media;
using AR_DL.Localization;
using AR_DL.Models;

namespace AR_DL.Controls;

/// <summary>
/// High-performance hardware-accelerated live speed area sparkline graph.
/// Renders smooth glowing curves with peak scaling and subtle telemetry gridlines.
/// </summary>
public sealed class SpeedSparklineControl : FrameworkElement
{
    public SpeedSparklineControl()
    {
        // Keep DrawingContext coordinates strictly LTR so canvas graphs & DrawnText never mirror in RTL windows
        FlowDirection = FlowDirection.LeftToRight;
        LocalizationService.LanguageChanged += _ => Dispatcher.BeginInvoke(InvalidateVisual);
    }

    public static readonly DependencyProperty ValuesProperty = DependencyProperty.Register(
        nameof(Values),
        typeof(IEnumerable<double>),
        typeof(SpeedSparklineControl),
        new FrameworkPropertyMetadata(null, FrameworkPropertyMetadataOptions.AffectsRender, OnValuesChanged));

    public static readonly DependencyProperty LineColorProperty = DependencyProperty.Register(
        nameof(LineColor),
        typeof(Color),
        typeof(SpeedSparklineControl),
        new FrameworkPropertyMetadata((Color)ColorConverter.ConvertFromString("#38BDF8"), FrameworkPropertyMetadataOptions.AffectsRender));

    public IEnumerable<double>? Values
    {
        get => (IEnumerable<double>?)GetValue(ValuesProperty);
        set => SetValue(ValuesProperty, value);
    }

    public Color LineColor
    {
        get => (Color)GetValue(LineColorProperty);
        set => SetValue(LineColorProperty, value);
    }

    private static void OnValuesChanged(DependencyObject d, DependencyPropertyChangedEventArgs e)
    {
        var ctrl = (SpeedSparklineControl)d;
        if (e.OldValue is INotifyCollectionChanged oldCol)
            oldCol.CollectionChanged -= ctrl.OnCollectionChanged;
        if (e.NewValue is INotifyCollectionChanged newCol)
            newCol.CollectionChanged += ctrl.OnCollectionChanged;
        ctrl.InvalidateVisual();
    }

    private void OnCollectionChanged(object? sender, NotifyCollectionChangedEventArgs e)
    {
        InvalidateVisual();
    }

    protected override void OnRender(DrawingContext dc)
    {
        double w = ActualWidth;
        double h = ActualHeight;
        if (w < 10 || h < 10) return;

        // Background plate
        var bgBrush = new SolidColorBrush((Color)ColorConverter.ConvertFromString("#0D1320"));
        var borderPen = new Pen(new SolidColorBrush((Color)ColorConverter.ConvertFromString("#1E293B")), 1);
        dc.DrawRoundedRectangle(bgBrush, borderPen, new Rect(0.5, 0.5, w - 1, h - 1), 8, 8);

        // Subtle horizontal gridlines
        var gridPen = new Pen(new SolidColorBrush(Color.FromArgb(26, 148, 163, 184)), 1) { DashStyle = DashStyles.Dot };
        for (int i = 1; i <= 3; i++)
        {
            double gy = (h / 4.0) * i;
            dc.DrawLine(gridPen, new Point(6, gy), new Point(w - 6, gy));
        }

        var data = Values?.ToList() ?? [];
        if (data.Count < 2)
        {
            DrawEmptyLabel(dc, w, h);
            return;
        }

        double maxVal = Math.Max(1024 * 64, data.Max() * 1.15); // at least 64 KB/s scale
        double padX = 8;
        double padTop = 14;
        double padBottom = 8;
        double plotW = Math.Max(1, w - padX * 2);
        double plotH = Math.Max(1, h - padTop - padBottom);

        int capacity = Math.Max(2, data.Count - 1);
        var points = new Point[data.Count];
        for (int i = 0; i < data.Count; i++)
        {
            double x = padX + (plotW * i / capacity);
            double norm = Math.Clamp(data[i] / maxVal, 0, 1);
            double y = padTop + plotH * (1.0 - norm);
            points[i] = new Point(x, y);
        }

        // Fill gradient area under curve
        var areaGeo = new StreamGeometry();
        using (var ctx = areaGeo.Open())
        {
            ctx.BeginFigure(new Point(points[0].X, padTop + plotH), isFilled: true, isClosed: true);
            ctx.LineTo(points[0], isStroked: false, isSmoothJoin: false);
            for (int i = 1; i < points.Length; i++)
                ctx.LineTo(points[i], isStroked: false, isSmoothJoin: true);
            ctx.LineTo(new Point(points[^1].X, padTop + plotH), isStroked: false, isSmoothJoin: false);
        }
        areaGeo.Freeze();

        var fillGrad = new LinearGradientBrush(
            Color.FromArgb(95, LineColor.R, LineColor.G, LineColor.B),
            Color.FromArgb(4, LineColor.R, LineColor.G, LineColor.B),
            new Point(0, 0),
            new Point(0, 1));
        dc.DrawGeometry(fillGrad, null, areaGeo);

        // Stroke glowing curve
        var lineGeo = new StreamGeometry();
        using (var ctx = lineGeo.Open())
        {
            ctx.BeginFigure(points[0], isFilled: false, isClosed: false);
            for (int i = 1; i < points.Length; i++)
                ctx.LineTo(points[i], isStroked: true, isSmoothJoin: true);
        }
        lineGeo.Freeze();

        var glowPen = new Pen(new SolidColorBrush(Color.FromArgb(60, LineColor.R, LineColor.G, LineColor.B)), 5)
        {
            LineJoin = PenLineJoin.Round,
            StartLineCap = PenLineCap.Round,
            EndLineCap = PenLineCap.Round
        };
        var linePen = new Pen(new SolidColorBrush(LineColor), 2)
        {
            LineJoin = PenLineJoin.Round,
            StartLineCap = PenLineCap.Round,
            EndLineCap = PenLineCap.Round
        };

        dc.DrawGeometry(null, glowPen, lineGeo);
        dc.DrawGeometry(null, linePen, lineGeo);

        // Live trailing dot
        dc.DrawEllipse(new SolidColorBrush(LineColor), null, points[^1], 3.5, 3.5);

        // Peak scale label top-left
        var peakLabel = new FormattedText(
            $"Max: {FormatHelper.FormatSpeed(maxVal)}",
            CultureInfo.InvariantCulture,
            FlowDirection.LeftToRight,
            new Typeface("Segoe UI"),
            10,
            new SolidColorBrush((Color)ColorConverter.ConvertFromString("#64748B")),
            VisualTreeHelper.GetDpi(this).PixelsPerDip);
        dc.DrawText(peakLabel, new Point(10, 4));
    }

    private void DrawEmptyLabel(DrawingContext dc, double w, double h)
    {
        bool rtl = LocalizationService.IsRightToLeft;
        var text = new FormattedText(
            Loc.Get("Str_Sparkline_Empty"),
            CultureInfo.CurrentUICulture,
            rtl ? FlowDirection.RightToLeft : FlowDirection.LeftToRight,
            new Typeface(rtl ? "Vazirmatn, Segoe UI" : "Segoe UI Variable, Segoe UI"),
            11,
            new SolidColorBrush((Color)ColorConverter.ConvertFromString("#475569")),
            VisualTreeHelper.GetDpi(this).PixelsPerDip);
        double x = rtl ? (w + text.Width) / 2.0 : (w - text.Width) / 2.0;
        dc.DrawText(text, new Point(x, (h - text.Height) / 2.0));
    }
}
