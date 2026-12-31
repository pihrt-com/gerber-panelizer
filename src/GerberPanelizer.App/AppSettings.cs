using System.Text.Json;
using System.IO;
using GerberPanelizer.Core.Panelization;

namespace GerberPanelizer.App;

public sealed class AppSettings
{
    public const int DefaultWegstrSimulationIntervalMs = 59;

    public string Language { get; set; } = "cs";
    public bool WegstrUseSimulator { get; set; }
    public int WegstrSimulationIntervalMs { get; set; } = DefaultWegstrSimulationIntervalMs;
    public bool MipecUseSimulator { get; set; }
    public int MipecSimulationTickMs { get; set; } = GerberPanelizer.Core.Machines.Mipec.MipecSimulator.DefaultSimulationIntervalMs;
    public int MipecStepIndex { get; set; } = 2;
    public double MipecMaterialThicknessMm { get; set; } = 1.5;
    public double MipecSafeZMm { get; set; } = 2;
    public double MipecIsolationDepthMm { get; set; } = -0.15;
    public double MipecIsolationOffsetMm { get; set; } = 0.1;
    public double MipecOutlineDepthMm { get; set; } = -1.6;
    public double MipecDrillingDepthMm { get; set; } = -1.6;
    public double MipecMillingFeedMmPerMinute { get; set; } = 1800;
    public double MipecPlungeFeedMmPerMinute { get; set; } = 1320;

    public GerberPanelizer.Core.Machines.Mipec.MipecMachiningProfile MipecMachiningProfile() => new()
    {
        MaterialThicknessMm = MipecMaterialThicknessMm,
        SafeZMm = MipecSafeZMm,
        IsolationDepthMm = MipecIsolationDepthMm,
        IsolationOffsetMm = MipecIsolationOffsetMm,
        OutlineDepthMm = MipecOutlineDepthMm,
        DrillingDepthMm = MipecDrillingDepthMm,
        MillingFeedMmPerMinute = MipecMillingFeedMmPerMinute,
        PlungeFeedMmPerMinute = MipecPlungeFeedMmPerMinute,
    };

    public double WorkAreaWidthMm { get; set; } = 200;
    public double WorkAreaHeightMm { get; set; } = 130;
    public List<WorkAreaPreset> WorkAreaPresets { get; set; } = [];
    public string? ActiveWorkAreaPresetName { get; set; }
    public double BoardSpacingMm { get; set; } = 3;
    public double SafetyMarginMm { get; set; } = 5;
    public bool AllowRotation { get; set; } = true;
    public string DrillColor { get; set; } = "#EF8A2F";
    public string TopLayerColor { get; set; } = "#D74F4A";
    public string BottomLayerColor { get; set; } = "#3478C5";
    public string OutlineColor { get; set; } = "#34434B";
    public string SilkscreenColor { get; set; } = "#F6F1D6";
    public string WegstrMachinePositionColor { get; set; } = "#B42318";
    public string BottomMirrorPolicy { get; set; } = "Off";
    public double WegstrMaterialThicknessMm { get; set; } = 1.5;
    public double WegstrSafeZMm { get; set; } = 2;
    public double WegstrIsolationDepthMm { get; set; } = -0.08;
    public double WegstrIsolationOffsetMm { get; set; } = 0.1;
    public double WegstrOutlineDepthMm { get; set; } = -1.7;
    public double WegstrOutlineToolDiameterMm { get; set; } = 1;
    public double WegstrDrillingDepthMm { get; set; } = -1.8;
    public double WegstrMillingFeedMmPerMinute { get; set; } = 170;
    public double WegstrPlungeFeedMmPerMinute { get; set; } = 170;
    public int WegstrSpindleRpm { get; set; } = 12000;
    public int WegstrMillingToolNumber { get; set; } = 1;
    public int WegstrCalibrationX { get; set; } = 2500;
    public int WegstrCalibrationY { get; set; } = 2500;
    public int WegstrCalibrationZ { get; set; } = 2500;
    public int WegstrSpeedPercent { get; set; } = 100;
    public double WegstrAutoLevelRasterMm { get; set; } = 1;
    public double WegstrAutoLevelSafeZMm { get; set; } = 1;
    public int WegstrAutoLevelZBacklashSteps { get; set; } = 4;
    public bool WegstrSafetyNoticeAcknowledged { get; set; }
    public bool WegstrIncludeDrilling { get; set; } = true;
    public bool WegstrIncludeOutline { get; set; }
    public bool WegstrIncludeOutlineInCopper { get; set; } = true;
}

public sealed class WorkAreaPreset
{
    public const string WegstrName = "Wegstr CNC";
    public const string MipecName = "MIPEC 4MILL300ATC";
    public static IReadOnlyList<PanelPin> MipecPins { get; } = Array.AsReadOnly<PanelPin>(
        [new(new(5, 75), 2, 12.5), new(new(215, 75), 2, 12.5)]);
    public string Name { get; set; } = string.Empty;
    public double WidthMm { get; set; }
    public double HeightMm { get; set; }
    public bool IsBuiltIn { get; set; }
}

public static class AppSettingsService
{
    private static readonly string settingsPath = Path.Combine(Environment.GetFolderPath(Environment.SpecialFolder.LocalApplicationData), "GerberPanelizer", "settings.json");

    public static AppSettings Load()
    {
        try
        {
            var settings = File.Exists(settingsPath)
                ? JsonSerializer.Deserialize<AppSettings>(File.ReadAllText(settingsPath)) ?? new AppSettings()
                : new AppSettings();
            NormalizeWorkAreaPresets(settings);
            return settings;
        }
        catch (JsonException exception)
        {
            AppLog.Warning("The settings file contains invalid JSON. Default settings will be used.", exception);
            return new AppSettings();
        }
        catch (IOException exception)
        {
            AppLog.Warning("The settings file could not be read. Default settings will be used.", exception);
            return new AppSettings();
        }
    }

    public static void Save(AppSettings settings)
    {
        NormalizeWorkAreaPresets(settings);
        var directory = Path.GetDirectoryName(settingsPath)!;
        Directory.CreateDirectory(directory);
        File.WriteAllText(settingsPath, JsonSerializer.Serialize(settings, new JsonSerializerOptions { WriteIndented = true }));
    }

    public static void NormalizeWorkAreaPresets(AppSettings settings)
    {
        WorkAreaPreset[] builtIns =
        [
            new() { Name = WorkAreaPreset.WegstrName, WidthMm = 140, HeightMm = 200, IsBuiltIn = true },
            new() { Name = WorkAreaPreset.MipecName, WidthMm = 220, HeightMm = 150, IsBuiltIn = true },
        ];
        var reserved = builtIns.Select(preset => preset.Name).ToHashSet(StringComparer.OrdinalIgnoreCase);
        var customs = (settings.WorkAreaPresets ?? [])
            .Where(preset => !string.IsNullOrWhiteSpace(preset.Name) && preset.WidthMm > 0 && preset.HeightMm > 0)
            .Where(preset => !preset.IsBuiltIn || !reserved.Contains(preset.Name.Trim()))
            .GroupBy(preset => preset.Name.Trim(), StringComparer.OrdinalIgnoreCase)
            .Select(group => group.First()).ToList();
        var names = customs.Select(preset => preset.Name.Trim()).Concat(reserved).ToHashSet(StringComparer.OrdinalIgnoreCase);
        var activeName = settings.ActiveWorkAreaPresetName;
        var selectedBuiltIn = (settings.WorkAreaPresets ?? []).Any(preset => preset.IsBuiltIn &&
            string.Equals(preset.Name, activeName, StringComparison.OrdinalIgnoreCase));
        settings.WorkAreaPresets = [.. builtIns];
        foreach (var preset in customs)
        {
            var original = preset.Name.Trim();
            var name = original;
            if (reserved.Contains(original))
                for (var suffix = 2; !names.Add(name = $"{original} ({suffix})"); suffix++) { }
            if (!selectedBuiltIn && string.Equals(original, activeName, StringComparison.OrdinalIgnoreCase))
                activeName = name;
            settings.WorkAreaPresets.Add(new() { Name = name, WidthMm = preset.WidthMm, HeightMm = preset.HeightMm });
        }

        if (customs.Count == 0 && (activeName is null || !reserved.Contains(activeName)))
            settings.WorkAreaPresets.Add(new()
            {
                Name = "Default work area",
                WidthMm = settings.WorkAreaWidthMm > 0 ? settings.WorkAreaWidthMm : 200,
                HeightMm = settings.WorkAreaHeightMm > 0 ? settings.WorkAreaHeightMm : 130,
            });
        var activePreset = settings.WorkAreaPresets.FirstOrDefault(preset =>
            string.Equals(preset.Name, activeName, StringComparison.OrdinalIgnoreCase))
            ?? settings.WorkAreaPresets.FirstOrDefault(preset => !preset.IsBuiltIn) ?? builtIns[0];
        settings.ActiveWorkAreaPresetName = activePreset.Name;
        settings.WorkAreaWidthMm = activePreset.WidthMm;
        settings.WorkAreaHeightMm = activePreset.HeightMm;
    }
}
