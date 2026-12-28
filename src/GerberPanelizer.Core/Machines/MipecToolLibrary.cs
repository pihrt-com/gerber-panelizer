using System.Text.Json;
using System.Text.Json.Serialization;

namespace GerberPanelizer.Core.Machines.Mipec;

public enum MipecToolKind { Other, Drill, Mill, Engraver }

public sealed record MipecTool(int Number, string Name, string Type, double Diameter, double Length,
    double LengthOffset, string Note, int? Slot)
{
    [JsonIgnore]
    public MipecToolKind Kind => Type?.Trim().ToLowerInvariant() switch
    {
        "drill" or "vrták" or "vrtak" or "bohrer" or "foret" => MipecToolKind.Drill,
        "mill" or "cutter" or "end mill" or "fréza" or "freza" or "fräser" or "fraeser" or "fraise" => MipecToolKind.Mill,
        "engraver" or "engraving bit" or "gravírovací hrot" or "gravirovaci hrot" or "gravierstichel" or "pointe à graver" => MipecToolKind.Engraver,
        _ => MipecToolKind.Other,
    };
}

public sealed class MipecToolLibrary
{
    public const int SlotCount = 12;
    private static readonly JsonSerializerOptions JsonOptions = new() { WriteIndented = true };

    public MipecToolLibrary(IEnumerable<MipecTool> tools)
    {
        var entries = tools.ToArray();
        if (entries.Length > 999 || entries.Any(tool => tool is null || tool.Number is < 1 or > 999 ||
            string.IsNullOrWhiteSpace(tool.Name) || tool.Name.Length > 120 || tool.Type is null ||
            tool.Type.Length > 80 || tool.Note is null || tool.Note.Length > 1000 ||
            !double.IsFinite(tool.Diameter) || tool.Diameter <= 0 ||
            !double.IsFinite(tool.Length) || tool.Length <= 0 || !double.IsFinite(tool.LengthOffset) ||
            tool.Slot is < 1 or > SlotCount))
            throw new InvalidDataException("MipecInvalidTool");
        if (entries.DistinctBy(tool => tool.Number).Count() != entries.Length)
            throw new InvalidDataException("MipecDuplicateNumber");
        var assigned = entries.Where(tool => tool.Slot.HasValue).ToArray();
        if (assigned.DistinctBy(tool => tool.Slot).Count() != assigned.Length)
            throw new InvalidDataException("MipecDuplicateSlot");
        Tools = Array.AsReadOnly(entries.OrderBy(tool => tool.Number).ToArray());
    }

    public IReadOnlyList<MipecTool> Tools { get; }

    public MipecToolLibrary SaveTool(int? original, MipecTool tool) =>
        new(Tools.Where(item => item.Number != original).Append(tool));

    public MipecToolLibrary Remove(int number) => new(Tools.Where(tool => tool.Number != number));

    public static MipecToolLibrary Load(string path)
    {
        using var stream = File.OpenRead(path);
        if (stream.Length > 8 * 1024 * 1024) throw new InvalidDataException("MipecInvalidTool");
        var document = JsonSerializer.Deserialize<LibraryFile>(stream);
        if (document is not { Version: 1, Tools: not null }) throw new InvalidDataException("MipecInvalidTool");
        return new(document.Tools);
    }

    public void Save(string path)
    {
        var temporary = path + "." + Guid.NewGuid().ToString("N") + ".tmp";
        try
        {
            using (var stream = new FileStream(temporary, FileMode.CreateNew, FileAccess.Write, FileShare.None))
                JsonSerializer.Serialize(stream, new LibraryFile(1, Tools), JsonOptions);
            File.Move(temporary, path, overwrite: true);
        }
        finally
        {
            File.Delete(temporary);
        }
    }

    private sealed record LibraryFile(int Version, IReadOnlyList<MipecTool> Tools);
}
