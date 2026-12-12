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
}
