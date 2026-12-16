using System.IO;
using System.Text.Json;
using YuGiOhOverlay.Application;
using YuGiOhOverlay.Domain;
using YuGiOhOverlay.Infrastructure;
using YuGiOhOverlay.Windows;

namespace YuGiOhOverlay.UI;

public sealed record AssistantSettings(string SourceUrl, CaptureProfile? Capture, RecognitionOptions Recognition, CaptureProfile? FieldCapture = null)
{
    public static AssistantSettings Default => new(
        "https://www.masterduelmeta.com/combos-and-counters?combosDeckType=61ebdf8e0a39c54503c45337#combos", null, new());

    public AssistantSettings WithCalibration(ObservationArea area, CaptureProfile profile) => area switch
    {
        ObservationArea.AlliedField => this with { FieldCapture = profile },
        ObservationArea.Hand => this with { Capture = profile },
        _ => throw new ArgumentOutOfRangeException(nameof(area))
    };
}

internal sealed class AssistantSettingsStore(string folder)
{
    private readonly string _path = Path.Combine(folder, "assistant.json");

    public async Task<AssistantSettings> LoadAsync(CancellationToken ct)
    {
        if (!File.Exists(_path)) return AssistantSettings.Default;
        var settings = JsonSerializer.Deserialize<AssistantSettings>(await File.ReadAllTextAsync(_path, ct), JsonComboRepository.SerializerOptions)
            ?? throw new InvalidDataException("Configuration vide.");
        if (settings.Recognition is null) throw new InvalidDataException("Paramètres de reconnaissance manquants.");
        settings.Recognition.Validate();
        MasterDuelMetaClient.ParseDeckId(settings.SourceUrl);
        return settings;
    }

    public async Task SaveAsync(AssistantSettings settings, CancellationToken ct)
    {
        settings.Recognition.Validate();
        Directory.CreateDirectory(folder);
        var temporary = _path + "." + Guid.NewGuid().ToString("N") + ".tmp";
        try
        {
            await File.WriteAllTextAsync(temporary, JsonSerializer.Serialize(settings, JsonComboRepository.SerializerOptions), ct);
            ct.ThrowIfCancellationRequested();
            File.Move(temporary, _path, true);
        }
        finally { if (File.Exists(temporary)) File.Delete(temporary); }
    }
}
