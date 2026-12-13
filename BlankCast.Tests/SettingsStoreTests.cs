using System;
using System.IO;
using BlankCast.App.Services;
using Xunit;

namespace BlankCast.Tests;

public sealed class SettingsStoreTests
{
    [Fact]
    public void SaveAndLoad_RoundTripsAndSanitizesInvalidValues()
    {
        string tempPath = Path.Combine(Path.GetTempPath(), $"blankcast-test-{Guid.NewGuid():N}.json");
        try
        {
            var store = new SettingsStore(tempPath);
            var settings = new AppSettings
            {
                BroadcastName = "  Studio iPhone  ",
                AirPlayPin = "12ab", // invalid non-numeric -> sanitized to empty
                Resolution = ResolutionPreset.Qhd1440p,
                TargetFps = 99,      // invalid -> sanitized to 60
                DecoderPreference = DecoderBackend.D3D12,
                LowLatencyMode = true
            };

            store.Save(settings);
            var loaded = store.Load();

            Assert.Equal("Studio iPhone", loaded.BroadcastName);
            Assert.Equal(string.Empty, loaded.AirPlayPin);
            Assert.Equal(ResolutionPreset.Qhd1440p, loaded.Resolution);
            Assert.Equal(60, loaded.TargetFps);
            Assert.Equal(DecoderBackend.D3D12, loaded.DecoderPreference);

            loaded.AirPlayPin = "4829";
            loaded.TargetFps = 30;
            store.Save(loaded);
            var reloaded = store.Load();
            Assert.Equal("4829", reloaded.AirPlayPin);
            Assert.Equal(30, reloaded.TargetFps);
        }
        finally
        {
            if (File.Exists(tempPath)) File.Delete(tempPath);
        }
    }

    [Fact]
    public void DefaultsAndSanitization_HandleV11FieldsSafely()
    {
        var defaults = new AppSettings();
        Assert.True(defaults.AutoFitAspectRatio);
        Assert.False(defaults.EnableSystemTray);
        Assert.False(defaults.RunAtStartup);
        Assert.True(defaults.AutoCheckUpdates);
        Assert.False(defaults.ShowTelemetryHud);
        Assert.Equal(1.0, defaults.AudioVolume);
        Assert.Equal(0, defaults.AudioOffsetMs);

        var raw = new AppSettings
        {
            AudioVolume = 4.2,
            AudioOffsetMs = -900,
            WindowX = 10,
            WindowY = 20,
            WindowWidth = 100, // too small -> cleared
            WindowHeight = 100,
            MiniWindowX = 50,
            MiniWindowY = 50,
            MiniWindowWidth = 360,
            MiniWindowHeight = 720
        };

        var clean = SettingsStore.Sanitize(raw);
        Assert.Equal(1.0, clean.AudioVolume);
        Assert.Equal(-250, clean.AudioOffsetMs);
        Assert.Null(clean.WindowWidth);
        Assert.Null(clean.WindowHeight);
        Assert.Equal(360, clean.MiniWindowWidth);
        Assert.Equal(720, clean.MiniWindowHeight);
    }
}
