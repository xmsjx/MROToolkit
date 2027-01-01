using System;
using System.Globalization;
using System.Windows;
using System.Windows.Media;
using System.Windows.Threading;

namespace MROToolkit.Desktop;

internal sealed class RingGauge : FrameworkElement
{
    private static readonly FontFamily MonoFamily = new("Cascadia Mono, JetBrains Mono, Consolas, Courier New");

    private double _value;
    private double _maximum = 100;
    private string _caption = "";
    private double? _fraction;
    // 动画用：_displayRatio 是"正在画的填充比例"，向 _targetRatio 逼近。
    private double _displayRatio = double.NaN;
    private double _targetRatio;
    private DispatcherTimer? _animTimer;

    public RingGauge()
    {
        Loaded += OnLoaded;
        Unloaded += OnUnloaded;
    }

    private void OnLoaded(object sender, RoutedEventArgs e)
    {
        AppTheme.ThemeChanged -= OnThemeChanged;
        AppTheme.ThemeChanged += OnThemeChanged;
        InvalidateVisual();
    }

    private void OnUnloaded(object sender, RoutedEventArgs e)
    {
        AppTheme.ThemeChanged -= OnThemeChanged;
    }

    private void OnThemeChanged()
    {
        if (!Dispatcher.CheckAccess())
        {
            Dispatcher.BeginInvoke(new Action(InvalidateVisual));
            return;
        }
        InvalidateVisual();
    }

    /// <summary>是否为这个环形启用平滑过渡。默认关闭，由需要的界面显式打开。</summary>
    internal bool Animate { get; set; }

    internal void SetValue(double value, double maximum, string caption, double? fraction = null)
    {
        _value = value;
        _maximum = Math.Max(1, maximum);
        _caption = caption;
        _fraction = fraction;
        double target = Math.Clamp(_fraction ?? (_value / _maximum), 0, 1);
        if (!Animate)
        {
            _displayRatio = target;
            _targetRatio = target;
            StopAnimation();
            InvalidateVisual();
            return;
        }
        _targetRatio = target;
        if (double.IsNaN(_displayRatio))
        {
            _displayRatio = target;
            InvalidateVisual();
            return;
        }
        if (Math.Abs(_targetRatio - _displayRatio) < 0.004)
        {
            _displayRatio = _targetRatio;
            StopAnimation();
            InvalidateVisual();
            return;
        }
        EnsureAnimation();
        InvalidateVisual();
    }

    private void EnsureAnimation()
    {
        if (_animTimer != null)
        {
            if (!_animTimer.IsEnabled)
            {
                _animTimer.Start();
            }
            return;
        }
        _animTimer = new DispatcherTimer(DispatcherPriority.Render) { Interval = TimeSpan.FromMilliseconds(16) };
        _animTimer.Tick += (_, _) => StepAnimation();
        _animTimer.Start();
    }

    private void StopAnimation()
    {
        if (_animTimer is { IsEnabled: true })
        {
            _animTimer.Stop();
        }
    }

    private void StepAnimation()
    {
        double diff = _targetRatio - _displayRatio;
        if (Math.Abs(diff) < 0.004)
        {
            _displayRatio = _targetRatio;
            StopAnimation();
            InvalidateVisual();
            return;
        }
        _displayRatio += diff * 0.25;
        InvalidateVisual();
    }

    protected override void OnRender(DrawingContext drawingContext)
    {
        double size = Math.Max(1, Math.Min(ActualWidth, ActualHeight));
        Point center = new(size / 2, size / 2);
        double ratio = double.IsNaN(_displayRatio)
            ? Math.Clamp(_fraction ?? (_value / _maximum), 0, 1)
            : Math.Clamp(_displayRatio, 0, 1);

        if (AppTheme.IsRhine)
        {
            RenderRhineDial(drawingContext, center, size, ratio);
            return;
        }

        double radius = Math.Max(1, size / 2 - 9);
        Brush track = (Brush?)Application.Current.Resources["TrackBrush"]
            ?? new SolidColorBrush(Color.FromArgb(48, 255, 255, 255));
        Brush accent = (Brush?)Application.Current.Resources["AccentBrush"] ?? Brushes.DeepSkyBlue;
        Pen trackPen = new(track, 8);
        Pen accentPen = new(accent, 8) { StartLineCap = PenLineCap.Round, EndLineCap = PenLineCap.Round };
        drawingContext.DrawEllipse(null, trackPen, center, radius, radius);

        if (ratio >= 0.999)
        {
            // 100% 时起点和终点重合，单个 ArcTo 不画线；直接画整圆。
            drawingContext.DrawEllipse(null, accentPen, center, radius, radius);
        }
        else if (ratio > 0.001)
        {
            double startAngle = -90;
            double endAngle = -90 + 360 * ratio;
            Point start = PointOnCircle(center, radius, startAngle);
            Point end = PointOnCircle(center, radius, endAngle);
            StreamGeometry geometry = new();
            using (StreamGeometryContext context = geometry.Open())
            {
                context.BeginFigure(start, false, false);
                context.ArcTo(end, new Size(radius, radius), 0, ratio > 0.5,
                    SweepDirection.Clockwise, true, false);
            }
            drawingContext.DrawGeometry(null, accentPen, geometry);
        }

        double pixelsPerDip = VisualTreeHelper.GetDpi(this).PixelsPerDip;
        string valueText = _value < 0 ? "—" : Math.Round(_value).ToString(CultureInfo.InvariantCulture);
        FormattedText value = new(valueText, CultureInfo.CurrentUICulture, FlowDirection.LeftToRight,
            new Typeface(new FontFamily("Segoe UI"), FontStyles.Normal, FontWeights.SemiBold, FontStretches.Normal),
            20, (Brush?)Application.Current.Resources["TextBrush"] ?? Brushes.White, pixelsPerDip);
        FormattedText caption = new(_caption, CultureInfo.CurrentUICulture, FlowDirection.LeftToRight,
            new Typeface(new FontFamily("Segoe UI"), FontStyles.Normal, FontWeights.Normal, FontStretches.Normal),
            10, (Brush?)Application.Current.Resources["MutedBrush"] ?? Brushes.Gray, pixelsPerDip);
        drawingContext.DrawText(value, new Point(center.X - value.Width / 2, center.Y - value.Height / 2 - 2));
        drawingContext.DrawText(caption, new Point(center.X - caption.Width / 2, center.Y + value.Height / 2 - 1));
    }

    private void RenderRhineDial(DrawingContext dc, Point center, double size, double ratio)
    {
        ResourceDictionary res = Application.Current.Resources;
        Brush rim = (Brush?)res["RhineRimBrush"] ?? Brushes.Gray;
        Brush track = (Brush?)res["TrackBrush"] ?? Brushes.DimGray;
        Brush accent = (Brush?)res["AccentBrush"] ?? Brushes.OrangeRed;
        Brush textBrush = (Brush?)res["TextBrush"] ?? Brushes.White;
        Brush mutedBrush = (Brush?)res["MutedBrush"] ?? Brushes.Gray;

        double outerRadius = Math.Max(4, size / 2 - 2);
        double ringRadius = Math.Max(4, size / 2 - 13);

        Pen bezelPen = new(rim, 0.8);
        dc.DrawEllipse(null, bezelPen, center, outerRadius, outerRadius);

        Pen minorTickPen = new(rim, 0.8);
        Pen majorTickPen = new(mutedBrush, 1.15);
        for (int i = 0; i < 24; i++)
        {
            double deg = -90 + i * 15.0;
            bool major = (i % 6 == 0);
            double inner = outerRadius - (major ? 5.5 : 3.0);
            Point p1 = PointOnCircle(center, inner, deg);
            Point p2 = PointOnCircle(center, outerRadius, deg);
            dc.DrawLine(major ? majorTickPen : minorTickPen, p1, p2);
        }

        Pen trackPen = new(track, 5.5);
        dc.DrawEllipse(null, trackPen, center, ringRadius, ringRadius);

        Pen accentPen = new(accent, 5.5) { StartLineCap = PenLineCap.Flat, EndLineCap = PenLineCap.Flat };
        if (ratio >= 0.999)
        {
            dc.DrawEllipse(null, accentPen, center, ringRadius, ringRadius);
        }
        else if (ratio > 0.002)
        {
            double startAngle = -90;
            double endAngle = -90 + 360 * ratio;
            Point start = PointOnCircle(center, ringRadius, startAngle);
            Point end = PointOnCircle(center, ringRadius, endAngle);
            StreamGeometry geometry = new();
            using (StreamGeometryContext context = geometry.Open())
            {
                context.BeginFigure(start, false, false);
                context.ArcTo(end, new Size(ringRadius, ringRadius), 0, ratio > 0.5,
                    SweepDirection.Clockwise, true, false);
            }
            dc.DrawGeometry(null, accentPen, geometry);
            dc.DrawEllipse(accent, null, end, 2.2, 2.2);
        }

        double pixelsPerDip = VisualTreeHelper.GetDpi(this).PixelsPerDip;
        string valueText = _value < 0 ? "—" : Math.Round(_value).ToString(CultureInfo.InvariantCulture);
        double valueSize = Math.Clamp(size * 0.175, 14, 19);
        double captionSize = Math.Clamp(size * 0.088, 8.5, 10);
        FormattedText value = new(valueText, CultureInfo.CurrentUICulture, FlowDirection.LeftToRight,
            new Typeface(MonoFamily, FontStyles.Normal, FontWeights.Bold, FontStretches.Normal),
            valueSize, textBrush, pixelsPerDip);
        FormattedText caption = new(_caption.ToUpperInvariant(), CultureInfo.CurrentUICulture, FlowDirection.LeftToRight,
            new Typeface(MonoFamily, FontStyles.Normal, FontWeights.SemiBold, FontStretches.Normal),
            captionSize, mutedBrush, pixelsPerDip);
        dc.DrawText(value, new Point(center.X - value.Width / 2, center.Y - value.Height / 2 - 3));
        dc.DrawText(caption, new Point(center.X - caption.Width / 2, center.Y + value.Height / 2 - 2));
    }

    private static Point PointOnCircle(Point center, double radius, double angle)
    {
        double radians = angle * Math.PI / 180;
        return new Point(center.X + radius * Math.Cos(radians), center.Y + radius * Math.Sin(radians));
    }
}
