using System.Text.Json;
using System.Text.Json.Serialization;
using GerberPanelizer.Core.IO;

namespace GerberPanelizer.Core.Machines.Mipec;

public sealed record MipecCalibratedSlot(
    [property: JsonRequired] int Number,
    [property: JsonRequired] double X,
    [property: JsonRequired] double Y,
    [property: JsonRequired] double PickupZ,
    [property: JsonRequired] double DropZ);

public sealed class MipecMagazineCalibration
{
    private const int FileVersion = 1;
    private static readonly JsonSerializerOptions JsonOptions = new() { WriteIndented = true };

    public MipecMagazineCalibration(IEnumerable<MipecCalibratedSlot> slots)
    {
        var entries = slots.ToArray();
        if (entries.Length > MipecToolLibrary.SlotCount ||
            entries.Any(slot => slot is null || slot.Number is < 1 or > MipecToolLibrary.SlotCount ||
                !double.IsFinite(slot.X) || !double.IsFinite(slot.Y) ||
                !double.IsFinite(slot.PickupZ) || !double.IsFinite(slot.DropZ)))
            throw new InvalidDataException("Invalid MIPEC rack coordinates.");
        if (entries.DistinctBy(slot => slot.Number).Count() != entries.Length ||
            entries.DistinctBy(slot => (slot.X, slot.Y)).Count() != entries.Length)
            throw new InvalidDataException("Duplicate MIPEC rack station or XY coordinates.");
        Slots = Array.AsReadOnly(entries.OrderBy(slot => slot.Number).ToArray());
    }

    public IReadOnlyList<MipecCalibratedSlot> Slots { get; }

    public static MipecMagazineCalibration Load(string path)
    {
        using var stream = File.OpenRead(path);
        if (stream.Length > 16 * 1024) throw new InvalidDataException("MIPEC rack calibration is too large.");
        var document = JsonSerializer.Deserialize<CalibrationFile>(stream);
        if (document is not { Version: FileVersion, Slots: not null })
            throw new InvalidDataException("Unsupported MIPEC rack calibration.");
        return new(document.Slots);
    }

    public async Task SaveAsync(string path)
    {
        Directory.CreateDirectory(Path.GetDirectoryName(Path.GetFullPath(path))!);
        var temporary = path + "." + Guid.NewGuid().ToString("N") + ".tmp";
        try
        {
            using var contents = new MemoryStream(JsonSerializer.SerializeToUtf8Bytes(
                new CalibrationFile(FileVersion, Slots), JsonOptions));
            await AtomicFileWriter.CopyAndMoveAsync(contents, temporary, path).ConfigureAwait(false);
        }
        finally
        {
            File.Delete(temporary);
        }
    }

    private sealed record CalibrationFile(int Version, IReadOnlyList<MipecCalibratedSlot> Slots);
}
