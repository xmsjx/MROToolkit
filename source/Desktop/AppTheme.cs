using System.Windows;
using System.Windows.Media;
using System.Windows.Media.Imaging;
using MROToolkit;

namespace MROToolkit.Desktop;

internal static class AppTheme
{
    internal const string StyleConfigKey = "ui_style";
    internal const string DarkWindowBackgroundHex = "#0B0D10";
    // Miuix light surface and surfaceContainer colors.
    internal const string LightWindowBackgroundHex = "#F7F7F7";
    internal const string LightCardBackgroundHex = "#FFFFFF";

    private static readonly Lazy<BitmapImage> LightIcon = new(() => LoadIcon("app.png"));
    private static readonly Lazy<BitmapImage> DarkIcon = new(() => LoadIcon("app-dark.png"));
    private static readonly FontFamily RhineMonoFont = new("Cascadia Mono, JetBrains Mono, Consolas, Courier New");

    private static bool _styleInitialized;

    internal static event Action? ShellIconChanged;
    internal static event Action? ThemeChanged;

    internal static string IconMode => AppConfig.GetString("ui_icon_mode")?.ToLowerInvariant() switch
    {
        "custom" => "custom",
        "accent" => "accent",
        _ => "default"
    };

    internal static bool IsDark { get; private set; } = true;
    internal static bool IsRhine { get; private set; }

    internal static Color DefaultAccentColor => IsRhine
        ? (IsDark ? Color.FromRgb(0xFF, 0x7A, 0x2F) : Color.FromRgb(0xFF, 0x6B, 0x1A))
        : Color.FromRgb(0x3B, 0x82, 0xF6);

    internal static bool ReadSavedRhineStyle()
    {
        try
        {
            string? raw = AppConfig.GetString(StyleConfigKey);
            return string.Equals(raw?.Trim(), "rhine", StringComparison.OrdinalIgnoreCase);
        }
        catch
        {
            return false;
        }
    }

    internal static void ApplyStyle(bool rhine, bool save = true)
    {
        _styleInitialized = true;
        IsRhine = rhine;
        if (save)
        {
            try
            {
                AppConfig.Set(StyleConfigKey, rhine ? "rhine" : "standard");
                AppConfig.Flush();
            }
            catch
            {
            }
        }
        Apply(IsDark);
    }

    private static Color ResolveEffectiveAccent(ResourceDictionary resources)
    {
        try
        {
            string? saved = AppConfig.GetString("ui_accent_color");
            if (!string.IsNullOrWhiteSpace(saved))
            {
                return (Color)ColorConverter.ConvertFromString(saved);
            }
            return DefaultAccentColor;
        }
        catch
        {
            return resources["AccentColor"] is Color color ? color : DefaultAccentColor;
        }
    }
    internal static bool ShellIsDark
    {
        get
        {
            try
            {
                object? value = Microsoft.Win32.Registry.GetValue(
                    @"HKEY_CURRENT_USER\Software\Microsoft\Windows\CurrentVersion\Themes\Personalize",
                    "SystemUsesLightTheme", null);
                return value is int light ? light == 0 : IsDark;
            }
            catch
            {
                return IsDark;
            }
        }
    }

    internal static void RefreshShellIcon()
    {
        bool dark = ShellIsDark;
        bool changed = TaskbarIcon.Refresh(dark);
        Application.Current.Resources["AppIcon"] = TaskbarIcon.Image;
        foreach (Window window in Application.Current.Windows)
        {
            TaskbarIcon.Update(window, dark);
        }
        if (changed)
        {
            ShellIconChanged?.Invoke();
        }
    }
    internal static bool UsesCustomIcon => string.Equals(AppConfig.GetString("ui_icon_mode"), "custom", StringComparison.OrdinalIgnoreCase);

    internal static Color CurrentIconColor
    {
        get
        {
            Color accent = Application.Current.Resources["AccentColor"] is Color color
                ? color : Color.FromRgb(59, 130, 246);
            Color selected = UsesCustomIcon ? IconColor(accent) : accent;
            return Color.FromRgb(selected.R, selected.G, selected.B);
        }
    }

    private static Color IconColor(Color fallback)
    {
        try
        {
            string? text = AppConfig.GetString("ui_icon_color");
            return string.IsNullOrWhiteSpace(text) ? fallback : (Color)ColorConverter.ConvertFromString(text);
        }
        catch
        {
            return fallback;
        }
    }

    internal static void ApplyAccent(Color color)
    {
        ResourceDictionary resources = Application.Current.Resources;
        resources["AccentColor"] = color;
        resources["AccentBrush"] = new SolidColorBrush(color);
        ApplyToggleAccent(resources, color);
        ApplySliderAccent(resources, color);
        ApplyPerformanceModeBrushes(resources, color);
        if (IconMode != "default")
        {
            ImageSource icon = BuildAccentIcon(UsesCustomIcon ? IconColor(color) : color);
            resources["AppIconAccent"] = icon;
        }
        RefreshShellIcon();
    }

    internal static void Apply(bool dark)
    {
        if (!_styleInitialized)
        {
            IsRhine = ReadSavedRhineStyle();
            _styleInitialized = true;
        }
        IsDark = dark;
        ResourceDictionary resources = Application.Current.Resources;
        BitmapImage icon = dark ? DarkIcon.Value : LightIcon.Value;
        Color accent = ResolveEffectiveAccent(resources);
        resources["AccentColor"] = accent;
        resources["AccentBrush"] = new SolidColorBrush(accent);
        ApplyToggleAccent(resources, accent);
        ApplySliderAccent(resources, accent);
        ApplyPerformanceModeBrushes(resources, accent);
        ApplyFormControlTheme(resources, dark);
        if (IconMode != "default")
        {
            ImageSource custom = BuildAccentIcon(UsesCustomIcon ? IconColor(accent) : accent);
            resources["AppIconAccent"] = custom;
        }
        else
        {
            resources["AppIconAccent"] = icon;
        }
        RefreshShellIcon();
        ApplyStyleTokens(resources, dark);
        if (IsRhine)
        {
            ApplyRhinePalette(resources, dark);
        }
        else
        {
            ApplyStandardPalette(resources, dark);
        }
        ApplySurfaceOpacity();
        ThemeChanged?.Invoke();
    }

    private static void ApplyStyleTokens(ResourceDictionary resources, bool dark)
    {
        if (IsRhine)
        {
            resources["CardCornerRadius"] = new CornerRadius(12);
            resources["MiniCardCornerRadius"] = new CornerRadius(10);
            resources["DockCornerRadius"] = new CornerRadius(12);
            resources["CardBorderThickness"] = new Thickness(0.8);
            resources["SwitchTrackRadius"] = 4.0;
            resources["SwitchKnobRadius"] = 2.5;
            resources["SmallSwitchTrackRadius"] = 3.0;
            resources["SmallSwitchKnobRadius"] = 2.0;
            resources["SliderThumbCornerRadius"] = new CornerRadius(3.5);
            resources["SliderThumbInnerRadius"] = 2.0;
            resources["RhineMarkerVisibility"] = Visibility.Visible;
            resources["RhineMarkerBrush"] = Brush(dark ? "#FF7A2F" : "#FF6B1A");
            resources["DataFontFamily"] = RhineMonoFont;
            return;
        }

        resources["CardCornerRadius"] = new CornerRadius(16);
        resources["MiniCardCornerRadius"] = new CornerRadius(14);
        resources["DockCornerRadius"] = new CornerRadius(20);
        resources["CardBorderThickness"] = new Thickness(1);
        resources["SwitchTrackRadius"] = 10.0;
        resources["SwitchKnobRadius"] = 10.0;
        resources["SmallSwitchTrackRadius"] = 7.0;
        resources["SmallSwitchKnobRadius"] = 7.0;
        resources["SliderThumbCornerRadius"] = new CornerRadius(9);
        resources["SliderThumbInnerRadius"] = 5.0;
        resources["RhineMarkerVisibility"] = Visibility.Collapsed;
        resources["RhineMarkerBrush"] = Brushes.Transparent;
        resources["DataFontFamily"] = resources["AppFontFamily"];
    }

    private static void ApplyRhinePalette(ResourceDictionary resources, bool dark)
    {
        resources["CardStrokeBrush"] = Brush(dark ? "#374351" : "#CBC6B9");
        resources["ButtonStrokeBrush"] = Brush(dark ? "#374351" : "#CBC6B9");
        if (dark)
        {
            ApplyToggleTheme(resources, dark: true);
            resources["ToggleSwitchFillOff"] = Brush("#FF242D3B");
            resources["ToggleSwitchContentForeground"] = Brush("#FFF1F3F6");
            resources["WindowBgBrush"] = Brush("#0B0D11");
            resources["RhinePaperBrush"] = Brush("#0B0D11");
            resources["RhineGridLineBrush"] = Brush("#171B22");
            resources["RhineRimBrush"] = Brush("#374351");
            resources["RhineCrosshairBrush"] = Brush("#6B8A92A0");
            resources["CardBrush"] = Brush("#FF191F29");
            resources["HeaderActionButtonBrush"] = Brush("#FF191F29");
            resources["ButtonFeedbackBrush"] = Brush("#FFFFFFFF");
            resources["CardBorderBrush"] = Brush("#374351");
            resources["NavHoverBrush"] = Brush("#18FFFFFF");
            resources["NavSelectionBrush"] = Brush("#FF232C3A");
            resources["TextBrush"] = Brush("#F1F3F6");
            resources["MutedBrush"] = Brush("#8A92A0");
            resources["HeaderStatBrush"] = Brush("#D7DDE6");
            resources["TrackBrush"] = Brush("#242D3B");
            resources["WideSwitchCardBrush"] = Brush("#FF191F29");
            resources["WideSwitchRowBrush"] = Brush("#FF131820");
            resources["WideSwitchRowHoverBrush"] = Brush("#FF232C3A");
            resources["WideSwitchTrackBrush"] = Brush("#FF2C3747");
            resources["PopupBrush"] = Brush("#F5191F29");
            resources["GpuOverclockOffBackgroundBrush"] = Brush("#FF242D3B");
            resources["GpuOverclockOffForegroundBrush"] = Brush("#D7DDE6");
            resources["GpuOverclockOnBackgroundBrush"] = Brush("#44FF7A2F");
            resources["GpuOverclockOnBorderBrush"] = Brush("#FF7A2F");
            resources["GpuOverclockOnForegroundBrush"] = Brush("#FFB080");
            resources["LightingPreviewBoardBrush"] = Brush("#0B0D11");
            resources["LightingPreviewPanelBrush"] = Brush("#191F29");
            resources["LightingPreviewControlBrush"] = Brush("#232C3A");
            resources["LightingPreviewSelectedBrush"] = Brush("#33FF7A2F");
            resources["LightingPreviewKeyOffBrush"] = Brush("#131820");
            resources["LightingPreviewLineBrush"] = Brush("#374351");
        }
        else
        {
            ApplyToggleTheme(resources, dark: false);
            resources["ToggleSwitchFillOff"] = Brush("#FFD5CFC2");
            resources["ToggleSwitchContentForeground"] = Brush("#FF16181A");
            resources["WindowBgBrush"] = Brush("#F4F1EA");
            resources["RhinePaperBrush"] = Brush("#F4F1EA");
            resources["RhineGridLineBrush"] = Brush("#E5E0D5");
            resources["RhineRimBrush"] = Brush("#CBC6B9");
            resources["RhineCrosshairBrush"] = Brush("#6B6B6860");
            resources["CardBrush"] = Brush("#FFFCFAF4");
            resources["HeaderActionButtonBrush"] = Brush("#FFFCFAF4");
            resources["ButtonFeedbackBrush"] = Brush("#FF16181A");
            resources["CardBorderBrush"] = Brush("#CBC6B9");
            resources["NavHoverBrush"] = Brush("#FFEAE5DA");
            resources["NavSelectionBrush"] = Brush("#FFEBE5D9");
            resources["TextBrush"] = Brush("#16181A");
            resources["MutedBrush"] = Brush("#6B6860");
            resources["HeaderStatBrush"] = Brush("#363532");
            resources["TrackBrush"] = Brush("#E5E0D5");
            resources["WideSwitchCardBrush"] = Brush("#FFFCFAF4");
            resources["WideSwitchRowBrush"] = Brush("#FFF4F1EA");
            resources["WideSwitchRowHoverBrush"] = Brush("#FFEAE5DA");
            resources["WideSwitchTrackBrush"] = Brush("#FFD5CFC2");
            resources["PopupBrush"] = Brush("#FFFCFAF4");
            resources["GpuOverclockOffBackgroundBrush"] = Brush("#FFE5E0D5");
            resources["GpuOverclockOffForegroundBrush"] = Brush("#16181A");
            resources["GpuOverclockOnBackgroundBrush"] = Brush("#33FF6B1A");
            resources["GpuOverclockOnBorderBrush"] = Brush("#FF6B1A");
            resources["GpuOverclockOnForegroundBrush"] = Brush("#C44900");
            resources["LightingPreviewBoardBrush"] = Brush("#EAE5DA");
            resources["LightingPreviewPanelBrush"] = Brush("#FCFAF4");
            resources["LightingPreviewControlBrush"] = Brush("#F4F1EA");
            resources["LightingPreviewSelectedBrush"] = Brush("#26FF6B1A");
            resources["LightingPreviewKeyOffBrush"] = Brush("#EFEAE0");
            resources["LightingPreviewLineBrush"] = Brush("#CBC6B9");
        }
    }

    private static void ApplyStandardPalette(ResourceDictionary resources, bool dark)
    {
        resources["CardStrokeBrush"] = Brush(dark ? "#24FFFFFF" : "#0F000000");
        resources["ButtonStrokeBrush"] = dark
            ? GradientBrush("#12FFFFFF", "#18FFFFFF")
            : GradientBrush("#0F000000", "#29000000");
        if (dark)
        {
            ApplyToggleTheme(resources, dark: true);
            resources["WindowBgBrush"] = Brush(DarkWindowBackgroundHex);
            resources["RhinePaperBrush"] = Brush(DarkWindowBackgroundHex);
            resources["CardBrush"] = Brush("#FF343840");
            resources["HeaderActionButtonBrush"] = Brush("#FF3A3E46");
            resources["ButtonFeedbackBrush"] = Brush("#FFFFFFFF");
            resources["CardBorderBrush"] = Brush("#2AFFFFFF");
            resources["NavHoverBrush"] = Brush("#14FFFFFF");
            resources["NavSelectionBrush"] = Brush("#1FFFFFFF");
            resources["TextBrush"] = Brush("#F3F5F8");
            resources["MutedBrush"] = Brush("#CBD5E1");
            resources["HeaderStatBrush"] = Brush("#E2E9F2");
            resources["TrackBrush"] = Brush("#35FFFFFF");
            resources["WideSwitchCardBrush"] = Brush("#FF343840");
            resources["WideSwitchRowBrush"] = Brush("#0DFFFFFF");
            resources["WideSwitchRowHoverBrush"] = Brush("#1AFFFFFF");
            resources["WideSwitchTrackBrush"] = Brush("#FF536174");
            resources["PopupBrush"] = Brush("#F21B2029");
            resources["GpuOverclockOffBackgroundBrush"] = Brush("#A6515865");
            resources["GpuOverclockOffForegroundBrush"] = Brush("#F8FAFC");
            resources["GpuOverclockOnBackgroundBrush"] = Brush("#5538BDF8");
            resources["GpuOverclockOnBorderBrush"] = Brush("#38BDF8");
            resources["GpuOverclockOnForegroundBrush"] = Brush("#7DD3FC");
            resources["LightingPreviewBoardBrush"] = Brush("#0A0E14");
            resources["LightingPreviewPanelBrush"] = Brush("#161D29");
            resources["LightingPreviewControlBrush"] = Brush("#1F2838");
            resources["LightingPreviewSelectedBrush"] = Brush("#253C46");
            resources["LightingPreviewKeyOffBrush"] = Brush("#111824");
            resources["LightingPreviewLineBrush"] = Brush("#1F2C3D");
        }
        else
        {
            ApplyToggleTheme(resources, dark: false);
            resources["WindowBgBrush"] = Brush(LightWindowBackgroundHex);
            resources["RhinePaperBrush"] = Brush(LightWindowBackgroundHex);
            resources["CardBrush"] = Brush(LightCardBackgroundHex);
            resources["HeaderActionButtonBrush"] = Brush("#FFE3E6EB");
            resources["ButtonFeedbackBrush"] = Brush("#FF000000");
            resources["CardBorderBrush"] = Brush("#33000000");
            resources["NavHoverBrush"] = Brush("#0D000000");
            resources["NavSelectionBrush"] = Brush("#14000000");
            resources["TextBrush"] = Brush("#1B2029");
            resources["MutedBrush"] = Brush("#5A6574");
            resources["HeaderStatBrush"] = Brush("#3E4A59");
            resources["TrackBrush"] = Brush("#26000000");
            resources["WideSwitchCardBrush"] = Brush(LightCardBackgroundHex);
            resources["WideSwitchRowBrush"] = Brush("#A6FFFFFF");
            resources["WideSwitchRowHoverBrush"] = Brush("#E6FFFFFF");
            resources["WideSwitchTrackBrush"] = Brush("#FFD0D9E3");
            resources["PopupBrush"] = Brush("#FFFFFFFF");
            resources["GpuOverclockOffBackgroundBrush"] = Brush("#FFDDE3EA");
            resources["GpuOverclockOffForegroundBrush"] = Brush("#273444");
            resources["GpuOverclockOnBackgroundBrush"] = Brush("#663B82F6");
            resources["GpuOverclockOnBorderBrush"] = Brush("#2563EB");
            resources["GpuOverclockOnForegroundBrush"] = Brush("#1D4ED8");
            resources["LightingPreviewBoardBrush"] = Brush("#DFE8ED");
            resources["LightingPreviewPanelBrush"] = Brush("#F7FAFB");
            resources["LightingPreviewControlBrush"] = Brush("#EEF4F5");
            resources["LightingPreviewSelectedBrush"] = Brush("#E0EEF1");
            resources["LightingPreviewKeyOffBrush"] = Brush("#EDF3F6");
            resources["LightingPreviewLineBrush"] = Brush("#DCE6EB");
        }
    }

    private static void ApplyToggleAccent(ResourceDictionary resources, Color color)
    {
        SolidColorBrush brush = new(color);
        SolidColorBrush pointerOver = new(color) { Opacity = 0.9 };
        SolidColorBrush pressed = new(color) { Opacity = 0.8 };
        if (IsRhine)
        {
            Color surface = IsDark ? Color.FromRgb(0x19, 0x1F, 0x29) : Color.FromRgb(0xFC, 0xFA, 0xF4);
            resources["SegmentCheckedBackgroundBrush"] = new SolidColorBrush(Mix(surface, color, IsDark ? 0.20 : 0.16));
        }
        else
        {
            resources["SegmentCheckedBackgroundBrush"] = new SolidColorBrush(color) { Opacity = 0.16 };
        }
        resources["ToggleSwitchFillOn"] = brush;
        resources["ToggleSwitchFillOnPointerOver"] = pointerOver;
        resources["ToggleSwitchFillOnPressed"] = pressed;
        resources["ToggleSwitchStrokeOn"] = brush;
        resources["ToggleSwitchStrokeOnPointerOver"] = pointerOver;
        resources["ToggleSwitchStrokeOnPressed"] = pressed;
        resources["CheckBoxCheckedHoverBrush"] = new SolidColorBrush(color) { Opacity = 0.9 };
        resources["CheckBoxCheckedPressedBrush"] = new SolidColorBrush(color) { Opacity = 0.8 };
    }

    private static void ApplyPerformanceModeBrushes(ResourceDictionary resources, Color accent)
    {
        if (IsRhine)
        {
            SolidColorBrush unified = new(accent);
            unified.Freeze();
            resources["PerformanceSilentBrush"] = unified;
            resources["PerformanceBalancedBrush"] = unified;
            resources["PerformanceTurboBrush"] = unified;
            resources["PerformanceSilentTurboBrush"] = unified;
            resources["PerformanceExtremeBrush"] = unified;
            resources["PerformanceCustomBrush"] = unified;
            return;
        }
        resources["PerformanceSilentBrush"] = Brush("#22C55E");
        resources["PerformanceBalancedBrush"] = Brush("#3B82F6");
        resources["PerformanceTurboBrush"] = Brush("#EF4444");
        resources["PerformanceSilentTurboBrush"] = Brush("#FB923C");
        resources["PerformanceExtremeBrush"] = Brush("#F97316");
        resources["PerformanceCustomBrush"] = Brush("#A78BFA");
    }

    private static void ApplySliderAccent(ResourceDictionary resources, Color color)
    {
        resources["SliderTrackValueFillBrush"] = new SolidColorBrush(color);
        resources["SliderTrackValueFillHoverBrush"] = new SolidColorBrush(color) { Opacity = 0.9 };
        resources["SliderTrackValueFillPressedBrush"] = new SolidColorBrush(color) { Opacity = 0.8 };
        resources["SliderThumbValueBrush"] = new SolidColorBrush(color);
        resources["SliderThumbValueHoverBrush"] = new SolidColorBrush(color) { Opacity = 0.9 };
        resources["SliderThumbValuePressedBrush"] = new SolidColorBrush(color) { Opacity = 0.8 };
    }

    private static void ApplyToggleTheme(ResourceDictionary resources, bool dark)
    {
        resources["ToggleSwitchFillOff"] = Brush(dark ? "#FF505055" : "#FFD0D2D8");
        resources["ToggleSwitchKnobFillOn"] = Brush("#FFFFFFFF");
        resources["ToggleSwitchContentForeground"] = Brush(dark ? "#FFF3F5F8" : "#FF1B2029");
    }

    private static void ApplyFormControlTheme(ResourceDictionary resources, bool dark)
    {
        if (dark)
        {
            resources["InputBoxBackgroundBrush"] = Brush("#0FFFFFFF");
            resources["InputBoxBackgroundHoverBrush"] = Brush("#15FFFFFF");
            resources["InputBoxBackgroundFocusBrush"] = Brush("#B31E1E1E");
            resources["InputBoxBackgroundDisabledBrush"] = Brush("#0BFFFFFF");
            resources["InputBoxBorderBrush"] = GradientBrush("#12FFFFFF", "#8BFFFFFF");
            resources["InputBoxBorderDisabledBrush"] = Brush("#12FFFFFF");
            resources["InputBoxForegroundBrush"] = Brush("#FFFFFFFF");
            resources["InputBoxForegroundDisabledBrush"] = Brush("#5DFEFEFE");
            resources["InputBrush"] = Brush("#FF3E3E3E");
            resources["CheckBoxBackgroundBrush"] = Brush("#19000000");
            resources["CheckBoxBackgroundHoverBrush"] = Brush("#0BFFFFFF");
            resources["CheckBoxBackgroundPressedBrush"] = Brush("#12FFFFFF");
            resources["CheckBoxDisabledBrush"] = Brush("#00FFFFFF");
            resources["CheckBoxCheckedDisabledBrush"] = Brush("#28FFFFFF");
            resources["CheckBoxBorderBrush"] = Brush("#8BFFFFFF");
            resources["CheckBoxBorderHoverBrush"] = Brush("#8BFFFFFF");
            resources["CheckBoxBorderPressedBrush"] = Brush("#28FFFFFF");
            resources["CheckBoxBorderDisabledBrush"] = Brush("#28FFFFFF");
            resources["CheckBoxMarkBrush"] = Brush("#FF000000");
            resources["CheckBoxMarkDisabledBrush"] = Brush("#87FFFFFF");
            resources["CheckBoxContentForegroundBrush"] = Brush("#FFFFFFFF");
            resources["CheckBoxContentForegroundDisabledBrush"] = Brush("#5DFFFFFF");
            resources["CheckBoxFocusBrush"] = Brush("#FFFFFFFF");
            resources["SliderTrackFillBrush"] = Brush("#8BFFFFFF");
            resources["SliderTrackFillDisabledBrush"] = Brush("#3FFFFFFF");
            resources["SliderTrackValueFillDisabledBrush"] = Brush("#28FFFFFF");
            resources["SliderThumbOuterBrush"] = Brush("#FF454545");
            resources["SliderThumbBorderBrush"] = Brush("#35FFFFFF");
            resources["SliderThumbValueDisabledBrush"] = Brush("#28FFFFFF");
        }
        else
        {
            resources["InputBoxBackgroundBrush"] = Brush("#B3FFFFFF");
            resources["InputBoxBackgroundHoverBrush"] = Brush("#80F9F9F9");
            resources["InputBoxBackgroundFocusBrush"] = Brush("#FFFFFFFF");
            resources["InputBoxBackgroundDisabledBrush"] = Brush("#4DF9F9F9");
            resources["InputBoxBorderBrush"] = GradientBrush("#0F000000", "#72000000");
            resources["InputBoxBorderDisabledBrush"] = Brush("#0F000000");
            resources["InputBoxForegroundBrush"] = Brush("#E4000000");
            resources["InputBoxForegroundDisabledBrush"] = Brush("#5C010101");
            resources["InputBrush"] = Brush("#FFFFFFFF");
            resources["CheckBoxBackgroundBrush"] = Brush("#06000000");
            resources["CheckBoxBackgroundHoverBrush"] = Brush("#0F000000");
            resources["CheckBoxBackgroundPressedBrush"] = Brush("#18000000");
            resources["CheckBoxDisabledBrush"] = Brush("#00FFFFFF");
            resources["CheckBoxCheckedDisabledBrush"] = Brush("#37000000");
            resources["CheckBoxBorderBrush"] = Brush("#72000000");
            resources["CheckBoxBorderHoverBrush"] = Brush("#72000000");
            resources["CheckBoxBorderPressedBrush"] = Brush("#51000000");
            resources["CheckBoxBorderDisabledBrush"] = Brush("#51000000");
            resources["CheckBoxMarkBrush"] = Brush("#FFFFFFFF");
            resources["CheckBoxMarkDisabledBrush"] = Brush("#FFFFFFFF");
            resources["CheckBoxContentForegroundBrush"] = Brush("#E4000000");
            resources["CheckBoxContentForegroundDisabledBrush"] = Brush("#5C000000");
            resources["CheckBoxFocusBrush"] = Brush("#FF000000");
            resources["SliderTrackFillBrush"] = Brush("#72000000");
            resources["SliderTrackFillDisabledBrush"] = Brush("#51000000");
            resources["SliderTrackValueFillDisabledBrush"] = Brush("#37000000");
            resources["SliderThumbOuterBrush"] = Brush("#FFFFFFFF");
            resources["SliderThumbBorderBrush"] = Brush("#35000000");
            resources["SliderThumbValueDisabledBrush"] = Brush("#37000000");
        }
    }

    internal static void SetIconMode(string mode)
    {
        AppConfig.Set("ui_icon_mode", mode is "custom" or "accent" ? mode : "default");
        AppConfig.Flush();
        Apply(IsDark);
    }

    internal static void SetIconColor(Color color)
    {
        AppConfig.Set("ui_icon_color", "#" + color.R.ToString("X2") + color.G.ToString("X2") + color.B.ToString("X2"));
        AppConfig.Flush();
        Apply(IsDark);
    }

    internal static void ApplyButtonOpacity() => ApplySurfaceOpacity();
    internal static void ApplyCardOpacity() => ApplySurfaceOpacity();
    internal static void ApplyDockOpacity() => ApplySurfaceOpacity();

    internal static void EnsureSurfaceOpacitySettings()
    {
        bool changed = false;
        foreach (string surface in new[] { "dock", "card", "button" })
        {
            int previous = Math.Clamp(AppConfig.Get($"ui_{surface}_opacity", 60), 0, 100);
            foreach (string window in new[] { "mini", "wide" })
            {
                string key = $"{window}_{surface}_opacity";
                if (AppConfig.GetString(key) != null) continue;
                AppConfig.Set(key, previous);
                changed = true;
            }
        }
        if (changed) AppConfig.Flush();
    }

    private static void ApplySurfaceOpacity()
    {
        EnsureSurfaceOpacitySettings();
        ApplySurfaceResources(Application.Current.Resources, wide: false);
        foreach (Window window in Application.Current.Windows)
            if (window is MainWindow or OriginalStyleWindow) ApplyWindowOpacity(window);
    }

    internal static void ApplyWindowOpacity(Window window)
    {
        EnsureSurfaceOpacitySettings();
        ApplySurfaceResources(window.Resources, window is MainWindow);
    }

    private static void ApplySurfaceResources(ResourceDictionary resources, bool wide)
    {
        string prefix = wide ? "wide" : "mini";
        double buttonOpacity = Math.Clamp(AppConfig.Get(prefix + "_button_opacity", 60), 0, 100) / 100.0;
        if (IsRhine)
        {
            buttonOpacity = Math.Max(0.96, buttonOpacity);
        }
        var normal = Brush(IsRhine
            ? (IsDark ? "#191F29" : "#FCFAF4")
            : (IsDark ? "#404040" : "#E1E4E8"));
        var hover = Brush(IsRhine
            ? (IsDark ? "#232C3A" : "#EFEAE0")
            : (IsDark ? "#494949" : "#CFD4DA"));
        var header = Brush(IsRhine
            ? (IsDark ? "#191F29" : "#FCFAF4")
            : (IsDark ? "#3A3E46" : "#E3E6EB"));
        normal.Opacity = hover.Opacity = header.Opacity = buttonOpacity;
        resources["ButtonSurfaceBrush"] = normal;
        resources["ControlBrush"] = normal;
        resources["ControlHoverBrush"] = hover;
        resources["HeaderActionButtonBrush"] = header;
        string surfaceHex = IsRhine
            ? (IsDark ? "#191F29" : "#FCFAF4")
            : (IsDark ? "#343840" : LightCardBackgroundHex);
        double dockOpacity = Math.Clamp(AppConfig.Get(prefix + "_dock_opacity", 60), 0, 100) / 100.0;
        double cardOpacity = Math.Clamp(AppConfig.Get(prefix + "_card_opacity", 60), 0, 100) / 100.0;
        if (IsRhine)
        {
            dockOpacity = Math.Max(0.90, dockOpacity);
            cardOpacity = Math.Max(0.92, cardOpacity);
        }
        var dock = Brush(surfaceHex);
        dock.Opacity = dockOpacity;
        resources["DockBrush"] = dock;
        var card = Brush(surfaceHex);
        card.Opacity = cardOpacity;
        resources["CardBrush"] = card;
        resources["WideSwitchCardBrush"] = card;
    }

    private static SolidColorBrush Brush(string hex)
    {
        return new SolidColorBrush((Color)ColorConverter.ConvertFromString(hex));
    }

    private static LinearGradientBrush GradientBrush(string startHex, string endHex)
    {
        LinearGradientBrush brush = new()
        {
            StartPoint = new Point(0, 0),
            EndPoint = new Point(0, 1)
        };
        brush.GradientStops.Add(new GradientStop((Color)ColorConverter.ConvertFromString(startHex), 0));
        brush.GradientStops.Add(new GradientStop((Color)ColorConverter.ConvertFromString(startHex), 0.88));
        brush.GradientStops.Add(new GradientStop((Color)ColorConverter.ConvertFromString(endHex), 1));
        brush.Freeze();
        return brush;
    }

    private static BitmapImage LoadIcon(string fileName)
    {
        BitmapImage icon = new(new Uri($"pack://application:,,,/MROToolkit;component/Assets/Icons/{fileName}", UriKind.Absolute));
        icon.Freeze();
        return icon;
    }

    /// <summary>应用内标题栏图标：沿用应用图标的立体 M 形状，按当前强调色着色。</summary>
    internal static ImageSource BuildAccentIcon(Color accent)
    {
        DrawingGroup group = new();
        group.Children.Add(new GeometryDrawing(Brushes.Transparent, null,
            new RectangleGeometry(new Rect(0, 0, 1024, 1024))));
        group.Children.Add(AccentFacet(
            Darken(accent, 0.40), Darken(accent, 0.20),
            239.75, 876.32, 239.75, 369.11,
            239.75, 369.11, 275.35, 369.11, 339.11, 492.67, 339.11, 876.32, 239.75, 876.32));
        group.Children.Add(AccentFacet(
            Darken(accent, 0.40), Darken(accent, 0.20),
            784.25, 876.32, 695.49, 515.33,
            695.49, 515.33, 716.15, 483.04, 784.25, 483.04, 784.25, 876.32, 695.49, 876.32));
        group.Children.Add(AccentFacet(
            Lighten(accent, 0.10), Lighten(accent, 0.45),
            239.75, 876.32, 76.80, 147.68,
            76.80, 147.68, 239.75, 147.68, 239.75, 876.32, 76.80, 876.32));
        group.Children.Add(AccentFacet(
            Lighten(accent, 0.10), Lighten(accent, 0.58),
            618.26, 700.31, 333.11, 147.68,
            239.75, 147.68, 333.11, 147.68, 618.26, 700.31, 446.25, 700.31, 275.35, 369.11, 239.75, 369.11));
        group.Children.Add(AccentFacet(
            Darken(accent, 0.12), Lighten(accent, 0.58),
            599.89, 664.70, 739.22, 147.68,
            739.22, 147.68, 784.25, 147.68, 784.25, 483.04, 716.15, 483.04, 599.89, 664.70, 514.38, 498.98));
        group.Children.Add(AccentFacet(
            Lighten(accent, 0.10), Lighten(accent, 0.45),
            947.20, 876.32, 784.25, 147.68,
            784.25, 147.68, 947.20, 147.68, 947.20, 876.32, 784.25, 876.32));
        group.Children.Add(AccentOverlay(255, 255, 255, 36,
            76.80, 147.68, 95.35, 147.68, 95.35, 876.32, 76.80, 876.32));
        group.Children.Add(AccentOverlay(115, 115, 117, 31,
            76.80, 147.68, 333.11, 147.68, 333.11, 160.93, 76.80, 160.93));
        group.Children.Add(AccentOverlay(115, 115, 117, 31,
            739.22, 147.68, 947.20, 147.68, 947.20, 160.93, 739.22, 160.93));
        group.Children.Add(AccentOverlay(115, 115, 117, 36,
            76.80, 876.32, 239.75, 876.32, 239.75, 863.07, 76.80, 863.07));
        group.Children.Add(AccentOverlay(115, 115, 117, 36,
            784.25, 876.32, 947.20, 876.32, 947.20, 863.07, 784.25, 863.07));
        DrawingImage image = new(group);
        image.Freeze();
        return image;
    }

    private static GeometryDrawing AccentFacet(Color start, Color end,
        double x1, double y1, double x2, double y2, params double[] points)
    {
        LinearGradientBrush brush = new(start, end, new Point(x1, y1), new Point(x2, y2))
        {
            MappingMode = BrushMappingMode.Absolute
        };
        brush.Freeze();
        return new GeometryDrawing(brush, null, Polygon(points));
    }

    private static GeometryDrawing AccentOverlay(byte r, byte g, byte b, byte a, params double[] points)
    {
        SolidColorBrush brush = new(Color.FromArgb(a, r, g, b));
        brush.Freeze();
        return new GeometryDrawing(brush, null, Polygon(points));
    }

    private static Geometry Polygon(params double[] coordinates)
    {
        StreamGeometry geometry = new();
        using (StreamGeometryContext context = geometry.Open())
        {
            context.BeginFigure(new Point(coordinates[0], coordinates[1]), isFilled: true, isClosed: true);
            for (int i = 2; i + 1 < coordinates.Length; i += 2)
            {
                context.LineTo(new Point(coordinates[i], coordinates[i + 1]), isStroked: false, isSmoothJoin: false);
            }
        }
        geometry.Freeze();
        return geometry;
    }

    private static Color Lighten(Color color, double amount) => Mix(color, Colors.White, amount);

    private static Color Darken(Color color, double amount) => Mix(color, Colors.Black, amount);

    private static Color Mix(Color from, Color to, double amount)
    {
        return Color.FromArgb(
            (byte)Math.Round(from.A + (to.A - from.A) * amount),
            (byte)Math.Round(from.R + (to.R - from.R) * amount),
            (byte)Math.Round(from.G + (to.G - from.G) * amount),
            (byte)Math.Round(from.B + (to.B - from.B) * amount));
    }
}
