using System;
using Microsoft.UI.Xaml;
using Microsoft.UI.Xaml.Controls;
using Microsoft.UI.Xaml.Input;

namespace BlankCast.App.Views;

public sealed partial class MirroringView : UserControl
{
    private readonly DispatcherTimer _clockTimer;

    public event Action<double, double>? PointerActivity;
    public event Action<int, int>? SurfaceSizeChanged;
    public event Action? ExitAudioOnlyRequested;

    public MirroringView()
    {
        InitializeComponent();
        _clockTimer = new DispatcherTimer { Interval = TimeSpan.FromSeconds(1) };
        _clockTimer.Tick += (_, _) => UpdateClock();
    }

    public void SetAudioOnlyMode(bool audioOnly, string deviceName, bool hasVideoStream = true, string broadcastName = "BlankCast")
    {
        if (audioOnly)
        {
            UpdateClock();
            AudioOnlyDeviceText.Text = string.IsNullOrWhiteSpace(deviceName)
                ? "AirPlay Audio · WASAPI2 Low-Latency"
                : $"{deviceName} · WASAPI2 Low-Latency";

            if (hasVideoStream)
            {
                AudioOnlyHintText.Visibility = Visibility.Collapsed;
                ReturnToVideoButton.Visibility = Visibility.Visible;
            }
            else
            {
                AudioOnlyHintText.Text =
                    $"Connected via AirPlay Audio (no video stream). For full screen mirroring, open iPhone Control Center → Screen Mirroring (overlapping rectangles icon) and select {broadcastName}.";
                AudioOnlyHintText.Visibility = Visibility.Visible;
                ReturnToVideoButton.Visibility = Visibility.Collapsed;
            }

            AudioOnlyOverlay.Visibility = Visibility.Visible;
            _clockTimer.Start();
        }
        else
        {
            _clockTimer.Stop();
            AudioOnlyOverlay.Visibility = Visibility.Collapsed;
        }
    }

    private void UpdateClock()
    {
        var now = DateTime.Now;
        OledClockText.Text = now.ToString("HH:mm");
        OledDateText.Text = now.ToString("dddd · MMM d").ToUpperInvariant();
    }

    private void RootGrid_PointerMoved(object sender, PointerRoutedEventArgs e)
    {
        var pt = e.GetCurrentPoint(RootGrid).Position;
        PointerActivity?.Invoke(pt.X, pt.Y);
    }

    private void RootGrid_SizeChanged(object sender, SizeChangedEventArgs e)
    {
        double scale = XamlRoot?.RasterizationScale ?? 1.0;
        int w = (int)Math.Round(e.NewSize.Width * scale);
        int h = (int)Math.Round(e.NewSize.Height * scale);
        if (w > 0 && h > 0)
        {
            SurfaceSizeChanged?.Invoke(w, h);
        }
    }

    private void ExitAudioOnlyButton_Click(object sender, RoutedEventArgs e)
    {
        ExitAudioOnlyRequested?.Invoke();
    }
}
