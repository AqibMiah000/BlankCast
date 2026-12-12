using System;
using System.IO;
using System.Text.Json;
using System.Text.Json.Serialization;

namespace BlankCast.App.Services;

public enum ResolutionPreset
{
    Native = 0,
    Qhd1440p = 1,
    Fhd1080p = 2
}

public enum DecoderBackend
{
    D3D11 = 0,
    D3D12 = 1
}

public sealed class AppSettings
{
    public string BroadcastName { get; set; } = Environment.MachineName;
    public string AirPlayPin { get; set; } = string.Empty;
    public ResolutionPreset Resolution { get; set; } = ResolutionPreset.Native;
    public int TargetFps { get; set; } = 60;
    public DecoderBackend DecoderPreference { get; set; } = DecoderBackend.D3D11;
    public bool LowLatencyMode { get; set; } = true;
    public bool EnableH265 { get; set; } = false;
    public bool PcControlEnabled { get; set; } = true;
    public bool AspectFill { get; set; } = false;

    public AppSettings Clone() => new()
    {
        BroadcastName = BroadcastName,
        AirPlayPin = AirPlayPin,
        Resolution = Resolution,
        TargetFps = TargetFps,
        DecoderPreference = DecoderPreference,
        LowLatencyMode = LowLatencyMode,
        EnableH265 = EnableH265,
        PcControlEnabled = PcControlEnabled,
        AspectFill = AspectFill
    };
}

public sealed class SettingsStore
{
    private static readonly JsonSerializerOptions JsonOptions = new()
    {
        WriteIndented = true,
        Converters = { new JsonStringEnumConverter() }
    };

    public string SettingsFilePath { get; }

    public SettingsStore(string? customPath = null)
    {
        if (!string.IsNullOrWhiteSpace(customPath))
        {
            SettingsFilePath = customPath;
        }
        else
        {
            string dir = Path.Combine(
                Environment.GetFolderPath(Environment.SpecialFolder.LocalApplicationData),
                "BlankCast");
            Directory.CreateDirectory(dir);
            SettingsFilePath = Path.Combine(dir, "settings.json");
        }
    }

    public AppSettings Load()
    {
        try
        {
            if (File.Exists(SettingsFilePath))
            {
                string json = File.ReadAllText(SettingsFilePath);
                var loaded = JsonSerializer.Deserialize<AppSettings>(json, JsonOptions);
                if (loaded is not null)
                {
                    return Sanitize(loaded);
                }
            }
        }
        catch
        {
            // Return defaults if config is corrupted
        }
        return Sanitize(new AppSettings());
    }

    public void Save(AppSettings settings)
    {
        var clean = Sanitize(settings);
        string? dir = Path.GetDirectoryName(SettingsFilePath);
        if (!string.IsNullOrEmpty(dir))
        {
            Directory.CreateDirectory(dir);
        }
        string json = JsonSerializer.Serialize(clean, JsonOptions);
        File.WriteAllText(SettingsFilePath, json);
    }

    public static AppSettings Sanitize(AppSettings raw)
    {
        var s = raw.Clone();
        if (string.IsNullOrWhiteSpace(s.BroadcastName))
        {
            s.BroadcastName = "BlankCast";
        }
        s.BroadcastName = s.BroadcastName.Trim();
        if (s.BroadcastName.Length > 40)
        {
            s.BroadcastName = s.BroadcastName[..40];
        }

        // Pin must be either empty or exactly 4 ASCII digits
        if (!string.IsNullOrEmpty(s.AirPlayPin))
        {
            string trimmed = s.AirPlayPin.Trim();
            bool fourDigits = trimmed.Length == 4;
            if (fourDigits)
            {
                foreach (char c in trimmed)
                {
                    if (c < '0' || c > '9') { fourDigits = false; break; }
                }
            }
            s.AirPlayPin = fourDigits ? trimmed : string.Empty;
        }

        s.TargetFps = (s.TargetFps == 30) ? 30 : 60;
        return s;
    }
}
