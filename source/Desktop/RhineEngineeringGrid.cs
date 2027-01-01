using System;
using System.Windows;
using System.Windows.Media;

namespace MROToolkit.Desktop;

/// <summary>
/// 莱茵工业仪器风工程图纸底纹（仅在 <see cref="AppTheme.IsRhine"/> 开启时绘制）：
/// 32px 对称半像素对齐方格 + 稀疏十字准星 + 左右边缘 8px 游标刻度尺。
/// </summary>
internal sealed class RhineEngineeringGrid : FrameworkElement
{
    internal static readonly DependencyProperty OpaquePaperProperty = DependencyProperty.Register(
        nameof(OpaquePaper),
        typeof(bool),
        typeof(RhineEngineeringGrid),
        new FrameworkPropertyMetadata(true, FrameworkPropertyMetadataOptions.AffectsRender));

    internal bool OpaquePaper
    {
        get => (bool)GetValue(OpaquePaperProperty);
        set => SetValue(OpaquePaperProperty, value);
    }

    public RhineEngineeringGrid()
    {
        IsHitTestVisible = false;
        SnapsToDevicePixels = true;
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

    protected override void OnRender(DrawingContext dc)
    {
        if (!AppTheme.IsRhine)
        {
            return;
        }

        double width = ActualWidth;
        double height = ActualHeight;
        if (width <= 1 || height <= 1)
        {
            return;
        }

        ResourceDictionary res = Application.Current.Resources;
        if (OpaquePaper && res["RhinePaperBrush"] is Brush paperBrush)
        {
            dc.DrawRectangle(paperBrush, null, new Rect(0, 0, width, height));
        }

        Brush gridBrush = res["RhineGridLineBrush"] as Brush
            ?? new SolidColorBrush(Color.FromRgb(0xE5, 0xE0, 0xD5));
        Brush crosshairBrush = res["RhineCrosshairBrush"] as Brush
            ?? new SolidColorBrush(Color.FromArgb(0x6B, 0x6B, 0x68, 0x60));
        Brush rimBrush = res["RhineRimBrush"] as Brush
            ?? new SolidColorBrush(Color.FromRgb(0xCB, 0xC6, 0xB9));

        Pen gridPen = new(gridBrush, 0.75);
        gridPen.Freeze();
        Pen crosshairPen = new(crosshairBrush, 0.85);
        crosshairPen.Freeze();
        Pen tickPen = new(rimBrush, 0.75);
        tickPen.Freeze();

        const double step = 32.0;
        double cx = width * 0.5;
        double cy = height * 0.5;
        int maxCol = (int)Math.Ceiling(cx / step);
        int maxRow = (int)Math.Ceiling(cy / step);

        for (int col = -maxCol; col <= maxCol; col++)
        {
            double x = Math.Round(cx + col * step) + 0.5;
            if (x >= 0 && x <= width)
            {
                dc.DrawLine(gridPen, new Point(x, 0), new Point(x, height));
            }
        }

        for (int row = -maxRow; row <= maxRow; row++)
        {
            double y = Math.Round(cy + row * step) + 0.5;
            if (y >= 0 && y <= height)
            {
                dc.DrawLine(gridPen, new Point(0, y), new Point(width, y));
            }
        }

        const double arm = 3.0;
        for (int col = -maxCol; col <= maxCol; col++)
        {
            if (Math.Abs(col) % 3 != 0)
            {
                continue;
            }
            double x = Math.Round(cx + col * step) + 0.5;
            if (x < 10 || x > width - 10)
            {
                continue;
            }
            for (int row = -maxRow; row <= maxRow; row++)
            {
                if (Math.Abs(row) % 4 != 0)
                {
                    continue;
                }
                double y = Math.Round(cy + row * step) + 0.5;
                if (y < 10 || y > height - 10)
                {
                    continue;
                }
                dc.DrawLine(crosshairPen, new Point(x - arm, y), new Point(x + arm, y));
                dc.DrawLine(crosshairPen, new Point(x, y - arm), new Point(x, y + arm));
            }
        }

        // 左右边缘游标刻度尺（每 8px 一小格，每 32px 一主刻度）
        const double tickStep = 8.0;
        int tickIndex = 0;
        for (double pos = 16.0; pos <= height - 16.0; pos += tickStep, tickIndex++)
        {
            double y = Math.Round(pos) + 0.5;
            double len = (tickIndex % 4 == 0) ? 6.0 : 3.0;
            dc.DrawLine(tickPen, new Point(0, y), new Point(len, y));
            dc.DrawLine(tickPen, new Point(width - len, y), new Point(width, y));
        }
    }
}
