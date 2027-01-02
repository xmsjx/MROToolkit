using System;
using System.Collections.Generic;
using System.Linq;
using System.Windows;
using System.Windows.Controls;
using MROToolkit.Desktop.Resources;
using MROToolkit.Monitoring;

namespace MROToolkit.Desktop;

public partial class SettingsWindow
{
    private readonly Dictionary<int, CheckBox> _overlayItemChecks = new();

    private void LoadOverlayLayoutState()
    {
        OverlayLabelsCheck.IsChecked = AppConfig.IsNotFalse("overlay_show_labels");
        SelectOverlayOption(OverlayThemeCombo, AppConfig.GetString("overlay_theme") ?? "dark");
        SelectOverlayOption(OverlayFontSizeCombo, AppConfig.Get("overlay_font_size", 12).ToString());
        SelectOverlayOption(OverlayFontWeightCombo, AppConfig.GetString("overlay_font_weight") ?? "semibold");
    }

    private static void SelectOverlayOption(ComboBox combo, string tag) =>
        combo.SelectedItem = combo.Items.OfType<ComboBoxItem>().FirstOrDefault(item => item.Tag as string == tag)
            ?? combo.Items.OfType<ComboBoxItem>().FirstOrDefault();

    private void RenderOverlayItems(int mask)
    {
        bool syncing = _overlaySyncing;
        _overlaySyncing = true;
        try
        {
            OverlayItemsPanel.Children.Clear();
            _overlayItemChecks.Clear();
            string[] order = OverlayWindow.SavedGroupRows().SelectMany(row => row).ToArray();
            for (int index = 0; index < order.Length; index++)
            {
                string group = order[index];
                var row = new Grid { Margin = new Thickness(0, 4, 0, 4) };
                row.ColumnDefinitions.Add(new ColumnDefinition { Width = new GridLength(52) });
                row.ColumnDefinitions.Add(new ColumnDefinition { Width = new GridLength(1, GridUnitType.Star) });
                row.Children.Add(new TextBlock
                {
                    Text = OverlayWindow.GroupLabel(group), FontWeight = FontWeights.SemiBold,
                    Margin = new Thickness(0, 0, 8, 4), VerticalAlignment = VerticalAlignment.Center
                });
                var choices = new WrapPanel();
                foreach (int item in OverlayLayout.Items(group))
                {
                    string label = OverlayWindow.MetricLabel(item);
                    if (group is "cpu" or "gpu")
                    {
                        int split = label.IndexOf(' ');
                        label = split >= 0 ? label[(split + 1)..] : label;
                    }
                    var check = new CheckBox
                    {
                        Content = label, IsChecked = (mask & item) != 0,
                        VerticalAlignment = VerticalAlignment.Center, Margin = new Thickness(0, 0, 14, 4),
                        ToolTip = item == OverlayWindow.ItemDisplayFps
                            ? WpfStrings.L("显示链路帧率，包含采集器可识别的生成帧；无可用数据时显示 —。",
                                "Display frame rate, including generated frames recognized by the collector. Shows — when unavailable.")
                            : OverlayWindow.MetricLabel(item)
                    };
                    check.Click += OverlayItem_Click;
                    choices.Children.Add(check);
                    _overlayItemChecks[item] = check;
                }
                Grid.SetColumn(choices, 1);
                row.Children.Add(choices);
                OverlayItemsPanel.Children.Add(row);
            }
        }
        finally { _overlaySyncing = syncing; }
        RenderOverlayPreview(mask);
    }

    private void OverlayLayout_Changed(object sender, RoutedEventArgs e)
    {
        if (_overlaySyncing || OverlayThemeCombo?.SelectedItem is not ComboBoxItem theme
            || OverlayFontSizeCombo?.SelectedItem is not ComboBoxItem font
            || OverlayFontWeightCombo?.SelectedItem is not ComboBoxItem weight) return;
        AppConfig.Set("overlay_theme", theme.Tag as string ?? "dark");
        AppConfig.Set("overlay_font_size", int.Parse(font.Tag as string ?? "12"));
        AppConfig.Set("overlay_font_weight", weight.Tag as string ?? "semibold");
        AppConfig.Set("overlay_show_labels", OverlayLabelsCheck.IsChecked == true ? 1 : 0);
        AppConfig.Flush();
        _owner?.RefreshOverlayLayout();
        RenderOverlayPreview(SelectedItemMask());
    }

    private void OverlayTextColor_Click(object sender, RoutedEventArgs e)
    {
        System.Drawing.Color color = System.Drawing.Color.White;
        string hex = AppConfig.GetString("overlay_text_color") ?? "";
        try { if (hex.Length > 0) color = System.Drawing.ColorTranslator.FromHtml(hex); } catch (ArgumentException) { }
        var picker = new ColorPickerWindow(color) { Owner = Window.GetWindow(OverlayItemsPanel) ?? this };
        if (picker.ShowDialog() != true || picker.Result is not { } result) return;
        AppConfig.Set("overlay_text_color", $"#{result.R:X2}{result.G:X2}{result.B:X2}");
        AppConfig.Flush();
        _owner?.RefreshOverlayLayout();
        RenderOverlayPreview(SelectedItemMask());
    }

    private void OverlayTextColorDefault_Click(object sender, RoutedEventArgs e)
    {
        AppConfig.Remove("overlay_text_color");
        AppConfig.Flush();
        _owner?.RefreshOverlayLayout();
        RenderOverlayPreview(SelectedItemMask());
    }
}
