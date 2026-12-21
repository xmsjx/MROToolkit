using System;
using System.Windows;
using System.Windows.Controls.Primitives;
using MROToolkit;
using MROToolkit.Desktop.Resources;
using MROToolkit.Desktop.Services;

namespace MROToolkit.Desktop;

public partial class SettingsWindow
{
    private bool _syncingTint = true;
    private bool _micaTintHookInstalled;

    protected override void OnInitialized(EventArgs e)
    {
        base.OnInitialized(e);
        Loaded += (_, _) =>
        {
            SyncBackdropSwitch();
            HookMicaTintFlush();
        };
    }

    private void SyncBackdropSwitch()
    {
        try
        {
            bool mica = WindowBackdrop.Mode == BackdropMode.Mica;
            MicaBackdropCheck.IsChecked = mica;
            int tint = WindowBackdrop.Tint;
            _syncingTint = true;
            MicaTintSlider.Value = tint;
            MicaTintText.Text = tint + "%";
            _syncingTint = false;
            MicaTintSlider.IsEnabled = mica;
            MicaTintSlider.ToolTip = mica ? null : WpfStrings.SettingsMicaTintHint;
        }
        catch
        {
        }
    }

    private void MicaBackdrop_Click(object sender, RoutedEventArgs e)
    {
        if (_syncing)
        {
            return;
        }
        bool mica = MicaBackdropCheck.IsChecked == true;
        AppConfig.Set(WindowBackdrop.ConfigKey, mica ? "mica" : "solid");
        AppConfig.Flush();
        bool active = ApplyBackdropToOpenWindows();
        try
        {
            MicaTintSlider.IsEnabled = mica;
            MicaTintSlider.ToolTip = mica ? null : WpfStrings.SettingsMicaTintHint;
        }
        catch
        {
        }
        if (mica && !active)
        {
            Status(WpfStrings.SettingsMicaUnsupported);
            return;
        }
        Status(mica ? WpfStrings.SettingsMicaEnabled : WpfStrings.SettingsMicaDisabled);
    }

    private void MicaTint_Changed(object sender, RoutedPropertyChangedEventArgs<double> e)
    {
        if (_syncingTint || MicaTintText == null)
        {
            return;
        }
        int tint = (int)Math.Round(e.NewValue);
        MicaTintText.Text = tint + "%";
        if (_syncing)
        {
            return;
        }
        AppConfig.Set(WindowBackdrop.TintConfigKey, tint);
        if (WindowBackdrop.Mode == BackdropMode.Mica)
        {
            WindowBackdrop.RefreshTintForOpenWindows();
        }
    }

    private void MicaTint_DragCompleted(object sender, DragCompletedEventArgs e)
    {
        try
        {
            AppConfig.Flush();
            int tint = (int)Math.Round(MicaTintSlider.Value);
            Status(string.Format(WpfStrings.SettingsMicaStrengthFormat, tint,
                WindowBackdrop.Mode == BackdropMode.Mica ? "" : WpfStrings.SettingsMicaInactiveSuffix));
        }
        catch
        {
        }
    }

    private void HookMicaTintFlush()
    {
        if (_micaTintHookInstalled || MicaTintSlider == null)
        {
            return;
        }
        _micaTintHookInstalled = true;
        try
        {
            MicaTintSlider.AddHandler(Thumb.DragCompletedEvent, new DragCompletedEventHandler(MicaTint_DragCompleted));
        }
        catch
        {
        }
    }

    internal static bool ApplyBackdropToOpenWindows()
    {
        bool active = false;
        try
        {
            foreach (Window window in Application.Current.Windows)
            {
                try
                {
                    WindowBackdrop.Apply(window);
                    if (WindowBackdrop.IsActive(window))
                    {
                        active = true;
                    }
                    switch (window)
                    {
                        case MainWindow main:
                            main.ReloadWideBackground();
                            break;
                        case OriginalStyleWindow original:
                            original.ApplyBackdropBackgroundState();
                            break;
                    }
                }
                catch
                {
                }
            }
        }
        catch
        {
        }
        return active;
    }
}
