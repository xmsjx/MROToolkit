using System;
using System.Collections.Generic;
using System.Globalization;
using System.Windows;
using System.Windows.Controls;
using System.Windows.Controls.Primitives;
using System.Windows.Input;
using System.Windows.Media;
using System.Windows.Media.Imaging;

namespace MROToolkit.Desktop;

internal sealed class InlineColorPicker : UserControl
{
    private readonly List<(int Index, Button Button)> _presetButtons = new();
    private readonly Border _preview;
    private readonly TextBox _colorValue;
    private readonly ColorSelectionSurface _spectrum;
    private readonly ColorSelectionSurface _brightness;
    private double _hue;
    private double _saturation;
    private double _value = 1;

    internal event Action<int, int?>? ColorChanged;

    internal InlineColorPicker()
    {
        WrapPanel presets = new()
        {
            HorizontalAlignment = HorizontalAlignment.Stretch,
            VerticalAlignment = VerticalAlignment.Top
        };
        IReadOnlyList<System.Drawing.Color> palette = ColorPickerWindow.PresetColors;
        for (int paletteIndex = 0; paletteIndex < palette.Count; paletteIndex++)
        {
            int index = paletteIndex + 1;
            System.Drawing.Color color = palette[paletteIndex];
            Button button = new()
            {
                Width = 24, Height = 24, Margin = new Thickness(0, 0, 5, 5),
                Padding = new Thickness(0), BorderThickness = new Thickness(1),
                HorizontalAlignment = HorizontalAlignment.Center,
                VerticalAlignment = VerticalAlignment.Top,
                Background = new SolidColorBrush(Color.FromRgb(color.R, color.G, color.B)),
                ToolTip = $"#{color.R:X2}{color.G:X2}{color.B:X2}"
            };
            button.Template = RoundedColorButtonTemplate();
            button.Click += (_, _) =>
            {
                int argb = color.ToArgb();
                SetColor(argb, index);
                ColorChanged?.Invoke(argb, index);
            };
            _presetButtons.Add((index, button));
            presets.Children.Add(button);
        }
        _spectrum = new ColorSelectionSurface(false) { MinWidth = 110, Height = 112, HorizontalAlignment = HorizontalAlignment.Stretch };
        _brightness = new ColorSelectionSurface(true)
        {
            Width = 18, Height = 112, Margin = new Thickness(8, 0, 0, 0)
        };
        _spectrum.Selected += (horizontal, vertical) =>
        {
            _hue = horizontal * 360;
            _saturation = 1 - vertical;
            PublishCustomColor();
        };
        _brightness.Selected += (_, vertical) =>
        {
            _value = 1 - vertical;
            PublishCustomColor();
        };
        Grid surfaces = new() { HorizontalAlignment = HorizontalAlignment.Stretch };
        surfaces.ColumnDefinitions.Add(new ColumnDefinition { Width = new GridLength(1, GridUnitType.Star) });
        surfaces.ColumnDefinitions.Add(new ColumnDefinition { Width = GridLength.Auto });
        surfaces.Children.Add(_spectrum);
        Grid.SetColumn(_brightness, 1);
        surfaces.Children.Add(_brightness);
        _preview = new Border
        {
            Width = 22, Height = 18, CornerRadius = new CornerRadius(3),
            BorderThickness = new Thickness(1)
        };
        _preview.SetResourceReference(Border.BorderBrushProperty, "CardBorderBrush");
        _colorValue = new TextBox
        {
            Margin = new Thickness(6, 0, 0, 0),
            VerticalAlignment = VerticalAlignment.Center, FontSize = 11,
            Width = 78,
            Padding = new Thickness(2, 0, 2, 0),
            BorderThickness = new Thickness(0),
            Background = Brushes.Transparent
        };
        _colorValue.SetResourceReference(ForegroundProperty, "MutedBrush");
        StackPanel custom = new()
        {
            Margin = new Thickness(12, 0, 0, 0),
            VerticalAlignment = VerticalAlignment.Top,
            HorizontalAlignment = HorizontalAlignment.Stretch
        };
        custom.Children.Add(surfaces);
        custom.Children.Add(new StackPanel
        {
            Orientation = Orientation.Horizontal,
            Margin = new Thickness(0, 6, 0, 0),
            Children = { _preview, _colorValue }
        });
        Grid root = new();
        root.MinWidth = 340;
        root.HorizontalAlignment = HorizontalAlignment.Stretch;
        root.ColumnDefinitions.Add(new ColumnDefinition { Width = new GridLength(0.42, GridUnitType.Star) });
        root.ColumnDefinitions.Add(new ColumnDefinition { Width = new GridLength(0.58, GridUnitType.Star) });
        root.Children.Add(presets);
        Grid.SetColumn(custom, 1);
        root.Children.Add(custom);
        Content = root;
        SetColor(unchecked((int)0xFFFFFFFF), null);
        _colorValue.KeyDown += ColorValue_KeyDown;
        _colorValue.LostKeyboardFocus += (_, _) => ApplyHexInput();
    }

    private static ControlTemplate RoundedColorButtonTemplate()
    {
        FrameworkElementFactory border = new(typeof(Border));
        border.SetValue(Border.CornerRadiusProperty, new CornerRadius(5));
        border.SetValue(Border.BorderThicknessProperty, new Thickness(1));
        border.SetValue(Border.BackgroundProperty, new TemplateBindingExtension(Control.BackgroundProperty));
        border.SetResourceReference(Border.BorderBrushProperty, "CardBorderBrush");
        FrameworkElementFactory content = new(typeof(ContentPresenter));
        content.SetValue(ContentPresenter.HorizontalAlignmentProperty, HorizontalAlignment.Stretch);
        content.SetValue(ContentPresenter.VerticalAlignmentProperty, VerticalAlignment.Stretch);
        border.AppendChild(content);
        return new ControlTemplate(typeof(Button)) { VisualTree = border };
    }

    internal void SetColor(int argb, int? presetIndex)
    {
        System.Drawing.Color color = System.Drawing.Color.FromArgb(argb);
        double maximum = Math.Max(color.R, Math.Max(color.G, color.B));
        double minimum = Math.Min(color.R, Math.Min(color.G, color.B));
        if (maximum != minimum) _hue = color.GetHue();
        _saturation = maximum == 0 ? 0 : (maximum - minimum) / maximum;
        _value = maximum / 255;
        RefreshSelection(presetIndex);
    }

    private void PublishCustomColor()
    {
        int argb = RefreshSelection(null);
        ColorChanged?.Invoke(argb, null);
    }

    private int RefreshSelection(int? presetIndex)
    {
        Color color = ColorSelectionSurface.FromHsv(_hue, _saturation, _value);
        _preview.Background = new SolidColorBrush(color);
        _preview.CornerRadius = new CornerRadius(5);
        _colorValue.Text = $"#{color.R:X2}{color.G:X2}{color.B:X2}";
        _colorValue.CaretIndex = _colorValue.Text.Length;
        _spectrum.UpdateSelection(_hue, _saturation, _value);
        _brightness.UpdateSelection(_hue, _saturation, _value);
        foreach ((int index, Button button) in _presetButtons)
            button.BorderThickness = new Thickness(presetIndex == index ? 2 : 1);
        return unchecked((int)0xFF000000) | (color.R << 16) | (color.G << 8) | color.B;
    }

    private void ColorValue_KeyDown(object sender, KeyEventArgs e)
    {
        if (e.Key == Key.Enter)
        {
            ApplyHexInput();
            e.Handled = true;
        }
    }

    private void ApplyHexInput()
    {
        string value = _colorValue.Text.Trim().TrimStart('#');
        if (value.Length != 6 || !int.TryParse(value, NumberStyles.HexNumber, CultureInfo.InvariantCulture, out int rgb))
        {
            int current = RefreshSelection(null);
            _colorValue.Text = $"#{current & 0xFFFFFF:X6}";
            return;
        }
        int argb = unchecked((int)0xFF000000) | rgb;
        SetColor(argb, null);
        ColorChanged?.Invoke(argb, null);
    }
}

internal sealed class ColorSelectionSurface : FrameworkElement
{
    private static readonly BitmapSource Spectrum = CreateSpectrum();
    private readonly bool _brightnessOnly;
    private double _hue;
    private double _saturation;
    private double _horizontal;
    private double _vertical;

    internal event Action<double, double>? Selected;

    internal ColorSelectionSurface(bool brightnessOnly)
    {
        _brightnessOnly = brightnessOnly;
        Focusable = true;
        Cursor = Cursors.Cross;
    }

    internal void UpdateSelection(double hue, double saturation, double value)
    {
        _hue = hue;
        _saturation = saturation;
        _horizontal = hue / 360;
        _vertical = _brightnessOnly ? 1 - value : 1 - saturation;
        InvalidateVisual();
    }

    protected override void OnRender(DrawingContext drawing)
    {
        base.OnRender(drawing);
        Rect bounds = new(0, 0, ActualWidth, ActualHeight);
        if (_brightnessOnly)
        {
            LinearGradientBrush gradient = new(FromHsv(_hue, _saturation, 1), Colors.Black, new Point(0, 0), new Point(0, 1));
            drawing.DrawRectangle(gradient, null, bounds);
            double vertical = Math.Clamp(_vertical * ActualHeight, 2, Math.Max(2, ActualHeight - 2));
            drawing.DrawLine(new Pen(Brushes.Black, 3), new Point(1, vertical), new Point(ActualWidth - 1, vertical));
            drawing.DrawLine(new Pen(Brushes.White, 1), new Point(1, vertical), new Point(ActualWidth - 1, vertical));
        }
        else
        {
            drawing.DrawImage(Spectrum, bounds);
            Point marker = new(Math.Clamp(_horizontal * ActualWidth, 3, Math.Max(3, ActualWidth - 3)),
                Math.Clamp(_vertical * ActualHeight, 3, Math.Max(3, ActualHeight - 3)));
            drawing.DrawEllipse(null, new Pen(Brushes.Black, 3), marker, 3, 3);
            drawing.DrawEllipse(null, new Pen(Brushes.White, 1), marker, 3, 3);
        }
        drawing.DrawRectangle(null, new Pen(Brushes.Gray, 1), bounds);
    }

    protected override void OnMouseLeftButtonDown(MouseButtonEventArgs e)
    {
        base.OnMouseLeftButtonDown(e);
        Focus();
        CaptureMouse();
        SelectAt(e.GetPosition(this));
        e.Handled = true;
    }

    protected override void OnMouseMove(MouseEventArgs e)
    {
        base.OnMouseMove(e);
        if (IsMouseCaptured && e.LeftButton == MouseButtonState.Pressed)
        {
            SelectAt(e.GetPosition(this));
            e.Handled = true;
        }
    }

    protected override void OnMouseLeftButtonUp(MouseButtonEventArgs e)
    {
        base.OnMouseLeftButtonUp(e);
        if (IsMouseCaptured)
        {
            SelectAt(e.GetPosition(this));
            ReleaseMouseCapture();
            e.Handled = true;
        }
    }

    protected override void OnKeyDown(KeyEventArgs e)
    {
        base.OnKeyDown(e);
        switch (e.Key)
        {
            case Key.Left: _horizontal -= 0.01; break;
            case Key.Right: _horizontal += 0.01; break;
            case Key.Up: _vertical -= 0.01; break;
            case Key.Down: _vertical += 0.01; break;
            default: return;
        }
        _horizontal = Math.Clamp(_horizontal, 0, 1);
        _vertical = Math.Clamp(_vertical, 0, 1);
        Selected?.Invoke(_horizontal, _vertical);
        e.Handled = true;
    }

    private void SelectAt(Point point)
    {
        _horizontal = Math.Clamp(point.X / Math.Max(1, ActualWidth), 0, 1);
        _vertical = Math.Clamp(point.Y / Math.Max(1, ActualHeight), 0, 1);
        Selected?.Invoke(_horizontal, _vertical);
    }

    private static BitmapSource CreateSpectrum()
    {
        const int width = 180;
        const int height = 112;
        byte[] pixels = new byte[width * height * 4];
        for (int row = 0; row < height; row++)
        {
            for (int column = 0; column < width; column++)
            {
                Color color = FromHsv(column * 360.0 / (width - 1), 1 - row / (double)(height - 1), 1);
                int offset = (row * width + column) * 4;
                pixels[offset] = color.B;
                pixels[offset + 1] = color.G;
                pixels[offset + 2] = color.R;
                pixels[offset + 3] = 255;
            }
        }
        BitmapSource bitmap = BitmapSource.Create(width, height, 96, 96, PixelFormats.Bgra32, null, pixels, width * 4);
        bitmap.Freeze();
        return bitmap;
    }

    internal static Color FromHsv(double hue, double saturation, double value)
    {
        double chroma = value * saturation;
        double secondary = chroma * (1 - Math.Abs(hue / 60 % 2 - 1));
        double offset = value - chroma;
        (double red, double green, double blue) = hue switch
        {
            < 60 => (chroma, secondary, 0d),
            < 120 => (secondary, chroma, 0d),
            < 180 => (0d, chroma, secondary),
            < 240 => (0d, secondary, chroma),
            < 300 => (secondary, 0d, chroma),
            _ => (chroma, 0d, secondary)
        };
        return Color.FromRgb((byte)Math.Round((red + offset) * 255),
            (byte)Math.Round((green + offset) * 255), (byte)Math.Round((blue + offset) * 255));
    }
}
