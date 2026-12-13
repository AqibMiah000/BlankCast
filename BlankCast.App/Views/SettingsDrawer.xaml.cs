using System;
using BlankCast.App.Services;
using Microsoft.UI.Xaml;
using Microsoft.UI.Xaml.Controls;
using Microsoft.UI.Xaml.Controls.Primitives;
using Microsoft.UI.Xaml.Input;

namespace BlankCast.App.Views;

public sealed partial class SettingsDrawer : UserControl
{
    public event Action<AppSettings>? SettingsSaved;
    public event Action? Closed;

    private AppSettings _working = new();

    public SettingsDrawer()
    {
        InitializeComponent();
    }

    public void LoadFrom(AppSettings current)
    {
        _working = current.Clone();
        BroadcastNameBox.Text = _working.BroadcastName;
        PinBox.Text = _working.AirPlayPin;

        ResolutionCombo.SelectedIndex = _working.Resolution switch
        {
            ResolutionPreset.Qhd1440p => 1,
            ResolutionPreset.Fhd1080p => 2,
            _ => 0
        };

        FpsCombo.SelectedIndex = _working.TargetFps == 30 ? 1 : 0;
        DecoderCombo.SelectedIndex = _working.DecoderPreference == DecoderBackend.D3D12 ? 1 : 0;
        LowLatencyToggle.IsOn = _working.LowLatencyMode;
        H265Toggle.IsOn = _working.EnableH265;
        AutoFitToggle.IsOn = _working.AutoFitAspectRatio;
        TelemetryToggle.IsOn = _working.ShowTelemetryHud;
        AudioOffsetSlider.Value = Math.Clamp(_working.AudioOffsetMs, -250, 250);
        UpdateAudioOffsetLabel((int)Math.Round(AudioOffsetSlider.Value));
        SystemTrayToggle.IsOn = _working.EnableSystemTray;
        StartupToggle.IsOn = _working.RunAtStartup;
        AutoUpdateToggle.IsOn = _working.AutoCheckUpdates;
    }

    private void SaveButton_Click(object sender, RoutedEventArgs e)
    {
        _working.BroadcastName = BroadcastNameBox.Text;
        _working.AirPlayPin = PinBox.Text;
        _working.Resolution = ResolutionCombo.SelectedIndex switch
        {
            1 => ResolutionPreset.Qhd1440p,
            2 => ResolutionPreset.Fhd1080p,
            _ => ResolutionPreset.Native
        };
        _working.TargetFps = FpsCombo.SelectedIndex == 1 ? 30 : 60;
        _working.DecoderPreference = DecoderCombo.SelectedIndex == 1 ? DecoderBackend.D3D12 : DecoderBackend.D3D11;
        _working.LowLatencyMode = LowLatencyToggle.IsOn;
        _working.EnableH265 = H265Toggle.IsOn;
        _working.AutoFitAspectRatio = AutoFitToggle.IsOn;
        _working.ShowTelemetryHud = TelemetryToggle.IsOn;
        _working.AudioOffsetMs = (int)Math.Round(AudioOffsetSlider.Value);
        _working.EnableSystemTray = SystemTrayToggle.IsOn;
        _working.RunAtStartup = StartupToggle.IsOn;
        _working.AutoCheckUpdates = AutoUpdateToggle.IsOn;

        SettingsSaved?.Invoke(SettingsStore.Sanitize(_working));
    }

    private void AudioOffsetSlider_ValueChanged(object sender, RangeBaseValueChangedEventArgs e)
    {
        UpdateAudioOffsetLabel((int)Math.Round(e.NewValue));
    }

    private void ResetAudioOffsetBtn_Click(object sender, RoutedEventArgs e)
    {
        AudioOffsetSlider.Value = 0;
    }

    private void UpdateAudioOffsetLabel(int ms)
    {
        if (AudioOffsetLabel is null) return;
        AudioOffsetLabel.Text = ms > 0 ? $"+{ms} ms" : $"{ms} ms";
    }

    private void CloseButton_Click(object sender, RoutedEventArgs e) => Closed?.Invoke();
    private void Scrim_PointerPressed(object sender, PointerRoutedEventArgs e) => Closed?.Invoke();
}
