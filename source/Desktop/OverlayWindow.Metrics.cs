using System;
using System.Collections.Generic;
using System.Linq;
using System.Windows;
using System.Windows.Controls;
using System.Windows.Media;
using MROToolkit.Desktop.Resources;
using MROToolkit.Desktop.Services;
using MROToolkit.Monitoring;

namespace MROToolkit.Desktop;

public partial class OverlayWindow
{
    private readonly Dictionary<int, TextBlock> _metricValues = new();
    private int _renderedMask = -1;
    private string _layoutSignature = "";
    private bool _framesEnabled;
    private readonly NetworkSpeedMonitor _network = new();

    internal static string MetricLabel(int item) => item switch
    {
        ItemFps => WpfStrings.L("应用 FPS", "App FPS"), ItemDisplayFps => WpfStrings.L("显示 FPS", "Display FPS"),
        ItemLowFps => "1% Low", ItemFrameTime => WpfStrings.L("帧时间", "Frame time"),
        ItemCpuTemp => WpfStrings.L("CPU 温度", "CPU temp"), ItemCpuFreq => WpfStrings.L("CPU 频率", "CPU clock"),
        ItemCpuRpm => WpfStrings.L("CPU 转速", "CPU fan"), ItemCpuDuty => WpfStrings.L("CPU 占空", "CPU duty"),
        ItemCpuPower => WpfStrings.L("CPU 功耗", "CPU power"), ItemCpuUsage => WpfStrings.L("CPU 占用", "CPU load"),
        ItemCpuMemory => WpfStrings.L("内存", "RAM"),
        ItemGpuTemp => HardwareControlLabel("温度", "temp"), ItemGpuFreq => HardwareControlLabel("频率", "clock"),
        ItemGpuRpm => HardwareControlLabel("转速", "fan"), ItemGpuDuty => HardwareControlLabel("占空", "duty"),
        ItemGpuPower => HardwareControlLabel("功耗", "power"), ItemGpuUsage => HardwareControlLabel("占用", "load"),
        ItemGpuMemory => WpfStrings.L("显存", "VRAM"), ItemBattery => WpfStrings.L("电池", "Battery"),
        ItemClock => WpfStrings.L("时间", "Time"),
        ItemDownload => WpfStrings.L("下载", "Download"), ItemUpload => WpfStrings.L("上传", "Upload"), _ => ""
    };

    internal static string GroupLabel(string group) => group switch
    {
        "fps" => "FPS", "cpu" => "CPU", "gpu" => (MROToolkit.HardwareControl.SmartUsingIntegratedGpu ? WpfStrings.L("核显", "iGPU") : WpfStrings.L("独显", "dGPU")),
        "ram" => "RAM", "vram" => "VRAM",
        "network" => WpfStrings.L("网络", "Network"),
        "battery" => WpfStrings.L("电池", "Battery"),
        "clock" => WpfStrings.L("时间", "Time"), _ => ""
    };

    internal void ApplyMetricAppearance()
    {
        _layoutSignature = "";
        RebuildMetricsIfNeeded();
        ApplyOverlayBackground(Math.Clamp(AppConfig.Get("overlay_opacity", 72), 30, 100));
        UpdateSingleLineWidth();
        if (IsLoaded)
        {
            Refresh();
            WindowWorkAreaPolicy.ClampOverlayAfterLayout(this);
        }
    }

    internal static bool OverlayIsDark => (AppConfig.GetString("overlay_theme") ?? "dark") switch
    {
        "light" => false, "system" => AppTheme.ShellIsDark, _ => true
    };

    private void RebuildMetricsIfNeeded()
    {
        int mask = _items;
        if (!_gpuTelemetry) mask &= ~ItemsGpuRow;
        if (_batteryPercent < 0 && _acOnline) mask &= ~ItemBattery;
        bool labels = AppConfig.IsNotFalse("overlay_show_labels");
        string layout = OverlayLayout.SerializeRows(SavedGroupRows());
        int fontSize = Math.Clamp(AppConfig.Get("overlay_font_size", 12), 10, 24);
        bool normalWeight = AppConfig.GetString("overlay_font_weight") == "normal";
        string order = AppConfig.GetString("overlay_group_order") ?? "";
        string colorText = AppConfig.GetString("overlay_text_color") ?? "";
        string signature = $"{layout}/{labels}/{fontSize}/{normalWeight}/{order}/{colorText}/{OverlayIsDark}";
        if (_renderedMask == mask && _layoutSignature == signature) return;
        _renderedMask = mask;
        _layoutSignature = signature;
        MetricGrid.Children.Clear();
        MetricGrid.RowDefinitions.Clear();
        MetricGrid.ColumnDefinitions.Clear();
        _metricValues.Clear();
        MetricGrid.ColumnDefinitions.Add(new ColumnDefinition { Width = GridLength.Auto });
        foreach (string[] groups in SavedGroupRows())
        {
            var rowPanel = new StackPanel { Orientation = Orientation.Horizontal };
            foreach (string group in groups)
            {
                if (!OverlayLayout.Items(group).Any(item => (mask & item) != 0)) continue;
                var panel = CreateMetricGroup(group, mask, _metricValues, rowPanel.Children.Count > 0);
                rowPanel.Children.Add(panel);
            }
            if (rowPanel.Children.Count == 0) continue;
            Grid.SetRow(rowPanel, MetricGrid.RowDefinitions.Count);
            MetricGrid.RowDefinitions.Add(new RowDefinition { Height = GridLength.Auto });
            MetricGrid.Children.Add(rowPanel);
        }
    }

    internal static string[][] SavedGroupRows() => OverlayLayout.Rows(
        AppConfig.GetString("overlay_group_rows"), AppConfig.GetString("overlay_group_order"),
        AppConfig.Get("overlay_groups_per_row", AppConfig.Is("overlay_single_line") ? OverlayLayout.DefaultGroups.Length : 1));

    internal static StackPanel CreateMetricGroup(string group, int mask, IDictionary<int, TextBlock> values, bool separatorBefore = false)
    {
        int fontSize = Math.Clamp(AppConfig.Get("overlay_font_size", 12), 10, 24);
        Color foreground = OverlayIsDark ? Color.FromRgb(243, 245, 248) : Color.FromRgb(25, 30, 38);
        string colorText = AppConfig.GetString("overlay_text_color") ?? "";
        if (!string.IsNullOrEmpty(colorText))
        {
            try { foreground = (Color)ColorConverter.ConvertFromString(colorText); }
            catch (Exception ex) when (ex is FormatException or NotSupportedException or InvalidCastException) { }
        }
        var brush = new SolidColorBrush(foreground);
        brush.Freeze();
        var panel = new StackPanel { Orientation = Orientation.Horizontal, Margin = new Thickness(0, 2, 0, 2) };
        if (separatorBefore) panel.Children.Add(new Border
        {
            Width = 1, Height = fontSize, Background = brush, Opacity = 0.35,
            Margin = new Thickness(4, 0, 4, 0), VerticalAlignment = VerticalAlignment.Center, IsHitTestVisible = false
        });
        if (AppConfig.IsNotFalse("overlay_show_labels")) panel.Children.Add(new TextBlock
        {
            Tag = "overlay-group:" + group, Text = GroupLabel(group), FontSize = fontSize, Foreground = brush,
            Margin = new Thickness(0, 0, 10, 0),
            VerticalAlignment = VerticalAlignment.Center
        });
        foreach (int item in OverlayLayout.Items(group).Where(item => (mask & item) != 0))
        {
            var value = new TextBlock
            {
                Text = "—", FontSize = fontSize, Foreground = brush,
                FontWeight = AppConfig.GetString("overlay_font_weight") == "normal" ? FontWeights.Normal : FontWeights.SemiBold,
                Margin = new Thickness(0, 0, 10, 0), VerticalAlignment = VerticalAlignment.Center,
                ToolTip = MetricLabel(item)
            };
            panel.Children.Add(value);
            values[item] = value;
        }
        if (panel.Children.Count > 0 && panel.Children[panel.Children.Count - 1] is TextBlock lastValue)
            lastValue.Margin = new Thickness(0);
        return panel;
    }

    private void RefreshMetrics(OverlaySnapshot snapshot)
    {
        SetFrameCapture(IsVisible && (_items & ItemsFrames) != 0);
        bool stopped = WpfBackend.ReportsStoppedFans;
        var frames = FrameRateMonitor.Snapshot;
        NetworkSpeedSnapshot? network = IsVisible && (_items & ItemsNetwork) != 0 ? _network.Read() : null;
        if (network == null) _network.Reset();
        RefreshGroupLabelTexts(MetricGrid);
        foreach (var pair in _metricValues)
        {
            pair.Value.Text = pair.Key switch
            {
                ItemFps => frames.Fps?.ToString("0") ?? "—",
                ItemDisplayFps => (frames.DisplayFps?.ToString("0") ?? "—") + " Disp",
                ItemLowFps => (frames.LowFps?.ToString("0") ?? "—") + " Low",
                ItemFrameTime => (frames.FrameTimeMs?.ToString("0.0") ?? "—") + " ms",
                ItemCpuTemp => FormatTemp(snapshot.CpuTemp), ItemCpuFreq => FormatFreq(snapshot.CpuFrequency),
                ItemCpuRpm => FormatRpm(snapshot.CpuFanRpm, stopped), ItemCpuDuty => FormatDuty(snapshot.CpuFanDuty),
                ItemCpuPower => FormatPower(snapshot.CpuPower), ItemCpuUsage => FormatPercent(snapshot.CpuUsage),
                ItemCpuMemory => snapshot.RamUsedGb > 0 ? snapshot.RamUsedGb.ToString("0.0") + " GB" : "—",
                ItemGpuTemp => FormatTemp(snapshot.GpuTemp), ItemGpuFreq => FormatFreq(snapshot.GpuCoreFreq),
                ItemGpuRpm => FormatRpm(snapshot.GpuFanRpm, stopped), ItemGpuDuty => FormatDuty(snapshot.GpuFanDuty),
                ItemGpuPower => FormatPower(snapshot.GpuPower), ItemGpuUsage => FormatPercent(snapshot.GpuUsage),
                ItemGpuMemory => snapshot.GpuVramUsedMb > 0 ? (snapshot.GpuVramUsedMb / 1024d).ToString("0.0") + " GB" : "—",
                ItemBattery => snapshot.BatteryPercent >= 0 ? snapshot.BatteryPercent + "%" : "—",
                ItemDownload => "↓ " + FormatNetworkSpeed(network?.Download),
                ItemUpload => "↑ " + FormatNetworkSpeed(network?.Upload),
                ItemClock => DateTime.Now.ToString("HH:mm:ss"), _ => "—"
            };
            if ((pair.Key & ItemsFrames) != 0) pair.Value.ToolTip = MetricLabel(pair.Key) + " · " + frames.Target + " · "
                + (pair.Key == ItemDisplayFps && (frames.Fps.HasValue || frames.DisplayFps.HasValue) ? frames.DisplayStatus : frames.Status);
            if ((pair.Key & ItemsNetwork) != 0) pair.Value.ToolTip = MetricLabel(pair.Key) + " · " + network?.Adapter;
            if (pair.Key is ItemGpuTemp or ItemGpuFreq or ItemGpuRpm or ItemGpuDuty or ItemGpuPower or ItemGpuUsage or ItemGpuMemory)
                pair.Value.ToolTip = MetricLabel(pair.Key);
            if (pair.Key == ItemBattery)
            {
                string detail = FormatPowerSource(snapshot.AcOnline, snapshot.Power) + " · "
                    + (snapshot.Charging ? WpfStrings.OverlayCharging : snapshot.AcOnline ? WpfStrings.OverlayNotCharging : WpfStrings.OverlayDischarging);
                if (snapshot.Charging && snapshot.BatteryRateWatts is > 0) detail += " · " + snapshot.BatteryRateWatts.Value.ToString("0.#") + " W";
                pair.Value.ToolTip = detail;
            }
        }
    }

    private void SetFrameCapture(bool enabled)
    {
        if (_framesEnabled == enabled) return;
        _framesEnabled = enabled;
        FrameRateMonitor.SetEnabled(enabled);
    }

    private static string HardwareControlLabel(string zhSuffix, string enSuffix) =>
        MROToolkit.HardwareControl.SmartUsingIntegratedGpu ? WpfStrings.L("核显 " + zhSuffix, "iGPU " + enSuffix) : WpfStrings.L("独显 " + zhSuffix, "dGPU " + enSuffix);

    private static void RefreshGroupLabelTexts(DependencyObject root)
    {
        int count = VisualTreeHelper.GetChildrenCount(root);
        for (int i = 0; i < count; i++)
        {
            DependencyObject child = VisualTreeHelper.GetChild(root, i);
            if (child is TextBlock tb && tb.Tag is string tag && tag.StartsWith("overlay-group:", StringComparison.Ordinal))
            {
                string group = tag.Substring("overlay-group:".Length);
                string text = GroupLabel(group);
                if (tb.Text != text) tb.Text = text;
            }
            RefreshGroupLabelTexts(child);
        }
    }

    private static string FormatNetworkSpeed(double? bytes) => bytes switch
    {
        null => "—",
        >= 1073741824 => (bytes.Value / 1073741824).ToString("0.0") + " GB/s",
        >= 1048576 => (bytes.Value / 1048576).ToString("0.0") + " MB/s",
        >= 1024 => (bytes.Value / 1024).ToString("0.0") + " KB/s",
        _ => bytes.Value.ToString("0") + " B/s"
    };
}
