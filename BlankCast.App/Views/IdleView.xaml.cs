using System;
using BlankCast.App.Input;
using BlankCast.App.Services;
using Microsoft.UI;
using Microsoft.UI.Xaml;
using Microsoft.UI.Xaml.Automation;
using Microsoft.UI.Xaml.Controls;
using Microsoft.UI.Xaml.Media;

namespace BlankCast.App.Views;

public sealed partial class IdleView : UserControl
{
    public event Action? SettingsRequested;
    public event Action? RetryBluetoothRequested;
    public event Action? ShortcutsRequested;
    public event Action<string>? UpdateClicked;

    private string? _updateReleaseUrl;

    public IdleView()
    {
        InitializeComponent();
    }

    public void UpdateBroadcastInfo(string broadcastName, string? activePin)
    {
        BroadcastNameText.Text = string.IsNullOrWhiteSpace(broadcastName) ? "BlankCast" : broadcastName;
        if (!string.IsNullOrWhiteSpace(activePin))
        {
            PinCard.Visibility = Visibility.Visible;
            PinValueText.Text = activePin;
        }
        else
        {
            PinCard.Visibility = Visibility.Collapsed;
        }
    }

    public void UpdateConnectionStatus(string title, string? subtitle = null)
    {
        StatusTitleText.Text = title;
        if (!string.IsNullOrWhiteSpace(subtitle))
        {
            StatusSubtitleText.Text = subtitle;
        }
    }

    public void UpdateNetworkBand(NetworkBandInfo info)
    {
        NetworkBadgeText.Text = info.BadgeText;
        NetworkDetailText.Text = info.DetailText;

        if (info.Quality == NetworkBandQuality.Warning)
        {
            NetworkDot.Fill = new SolidColorBrush(ColorHelper.FromArgb(255, 255, 176, 32));
            NetworkBadgeBorder.BorderBrush = new SolidColorBrush(ColorHelper.FromArgb(255, 110, 74, 10));
        }
        else if (info.Quality == NetworkBandQuality.Offline)
        {
            NetworkDot.Fill = new SolidColorBrush(ColorHelper.FromArgb(255, 138, 138, 138));
            NetworkBadgeBorder.BorderBrush = new SolidColorBrush(ColorHelper.FromArgb(255, 26, 26, 26));
        }
        else
        {
            NetworkDot.Fill = new SolidColorBrush(Colors.White);
            NetworkBadgeBorder.BorderBrush = new SolidColorBrush(ColorHelper.FromArgb(255, 26, 26, 26));
        }
    }

    public void UpdateBluetoothStatus(HidConnectionState state, string detail)
    {
        string tooltip;
        switch (state)
        {
            case HidConnectionState.Connected:
                BleDot.Fill = new SolidColorBrush(Colors.White);
                BleStatusText.Text = "PC Control: Connected";
                tooltip = "Paired over Bluetooth LE HID. Tip: Enable AssistiveTouch in iOS Accessibility settings if you want an on-screen cursor.";
                break;
            case HidConnectionState.ReadyToPair:
                BleDot.Fill = new SolidColorBrush(ColorHelper.FromArgb(255, 138, 138, 138));
                BleStatusText.Text = "PC Control: Ready to Pair";
                tooltip = "Optional: Pair this PC in iPhone Settings -> Bluetooth to control iOS with your mouse & keyboard. Click to refresh.";
                break;
            default:
                BleDot.Fill = new SolidColorBrush(ColorHelper.FromArgb(255, 255, 176, 32));
                BleStatusText.Text = $"PC Control: {detail}";
                tooltip = "Windows BLE HID service (0x1812) is blocked by device/OS policy or Bluetooth is off. AirPlay Screen Mirroring continues to work normally. Click to retry.";
                break;
        }

        ToolTipService.SetToolTip(BlePillButton, tooltip);
        AutomationProperties.SetHelpText(BlePillButton, tooltip);
    }

    public void SetUpdateAvailable(UpdateInfo? update)
    {
        if (update is null)
        {
            _updateReleaseUrl = null;
            UpdatePillButton.Visibility = Visibility.Collapsed;
            return;
        }

        _updateReleaseUrl = update.ReleaseUrl;
        UpdatePillText.Text = $"Update {update.TagName} ↗";
        AutomationProperties.SetName(UpdatePillButton, $"Update {update.TagName} available");
        UpdatePillButton.Visibility = Visibility.Visible;
    }

    private void SettingsButton_Click(object sender, RoutedEventArgs e) => SettingsRequested?.Invoke();
    private void BlePillButton_Click(object sender, RoutedEventArgs e) => RetryBluetoothRequested?.Invoke();
    private void ShortcutsButton_Click(object sender, RoutedEventArgs e) => ShortcutsRequested?.Invoke();

    private void UpdatePillButton_Click(object sender, RoutedEventArgs e)
    {
        if (!string.IsNullOrWhiteSpace(_updateReleaseUrl))
        {
            UpdateClicked?.Invoke(_updateReleaseUrl);
        }
    }
}
