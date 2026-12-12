using System;
using BlankCast.App.Input;
using BlankCast.App.Services;
using Microsoft.UI;
using Microsoft.UI.Xaml;
using Microsoft.UI.Xaml.Controls;
using Microsoft.UI.Xaml.Media;

namespace BlankCast.App.Views;

public sealed partial class IdleView : UserControl
{
    public event Action? SettingsRequested;
    public event Action? RetryBluetoothRequested;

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
        switch (state)
        {
            case HidConnectionState.Connected:
                BleDot.Fill = new SolidColorBrush(Colors.White);
                BleStatusText.Text = "PC Control: Connected";
                break;
            case HidConnectionState.ReadyToPair:
                BleDot.Fill = new SolidColorBrush(ColorHelper.FromArgb(255, 138, 138, 138));
                BleStatusText.Text = "PC Control: Ready to Pair";
                break;
            default:
                BleDot.Fill = new SolidColorBrush(ColorHelper.FromArgb(255, 255, 176, 32));
                BleStatusText.Text = $"PC Control: {detail}";
                break;
        }
    }

    private void SettingsButton_Click(object sender, RoutedEventArgs e) => SettingsRequested?.Invoke();
    private void BlePillButton_Click(object sender, RoutedEventArgs e) => RetryBluetoothRequested?.Invoke();
}
