using System.Text;
using System.Text.Json;

namespace GerberPanelizer.Core.Machines.Mipec;

public enum MipecCaptureDirection { Tx, Rx, Gap }
public sealed record MipecCaptureRecord(int Milliseconds, MipecCaptureDirection Direction, ReadOnlyMemory<byte> Data, bool? Selector = null);
public enum MipecReplayEvent { Request, Reply, Gap, InvalidFrame, UnmatchedReply, MissingReply, FirstStatus, UnstableStatus, StableStatus }
public sealed record MipecReplayStep(MipecCaptureRecord Record, MipecReplayEvent Event, byte? Command,
    byte? Selector, MipecRecordedStatus? Status, MipecState? PreviousState);

/// <summary>Playback from a bounded, already framed JSON Lines capture. It owns no communication transport.</summary>
public sealed class MipecCaptureReplay(IReadOnlyList<MipecCaptureRecord> records)
{
    public const int MaximumBytes = 8 * 1024 * 1024;
    private int index;
    private byte? pendingCommand;
    private bool pendingStatus;
    private ReadOnlyMemory<byte> firstStatus;
    public MipecRecordedStatus? CurrentStatus { get; private set; }
    public bool CanStep => index < records.Count;
    public int Position => index;
    public int Count => records.Count;
    public int ElapsedMilliseconds => index == 0 ? 0 : records[index - 1].Milliseconds;
    public int NextDelay => CanStep ? records[index].Milliseconds - ElapsedMilliseconds : 0;

    public void Rewind()
    {
        index = 0;
        Interrupt();
    }

    public void Interrupt()
    {
        pendingCommand = null;
        pendingStatus = false;
        firstStatus = default;
        CurrentStatus = null;
    }

    public static IReadOnlyList<MipecCaptureRecord> Read(TextReader reader)
    {
        var records = new List<MipecCaptureRecord>();
        var total = 0;
        var previousTime = 0;
        var line = new StringBuilder();
        var lineNumber = 0;
        while (true)
        {
            int value;
            while ((value = reader.Read()) != -1 && value != '\n')
            {
                if (++total > MaximumBytes || line.Length == 9000)
                    throw new InvalidDataException($"Capture too large at line {lineNumber + 1}.");
                line.Append((char)value);
            }
            if (value == -1 && line.Length == 0) break;
            lineNumber++;
            total++;
            var text = line.ToString();
            line.Clear();
            if (string.IsNullOrWhiteSpace(text)) continue;
            try
            {
                using var json = JsonDocument.Parse(text);
                var item = json.RootElement;
                if (item.ValueKind != JsonValueKind.Object || !item.TryGetProperty("ms", out var time) ||
                    !time.TryGetInt32(out var ms) || ms < previousTime || ms > 86_400_000 ||
                    !item.TryGetProperty("direction", out var direction))
                    throw new InvalidDataException();
                var kind = direction.GetString() switch
                {
                    "TX" => MipecCaptureDirection.Tx,
                    "RX" => MipecCaptureDirection.Rx,
                    "GAP" => MipecCaptureDirection.Gap,
                    _ => throw new InvalidDataException(),
                };
                var hex = item.TryGetProperty("hex", out var raw) ? raw.GetString() : null;
                if (kind == MipecCaptureDirection.Gap ? !string.IsNullOrEmpty(hex) : string.IsNullOrEmpty(hex))
                    throw new InvalidDataException();
                var selector = item.TryGetProperty("selector", out var layout) ? (bool?)layout.GetBoolean() : null;
                if ((selector.HasValue && kind != MipecCaptureDirection.Tx) || records.Count >= 12_000)
                    throw new InvalidDataException();
                records.Add(new(ms, kind, hex is null ? Array.Empty<byte>() : Convert.FromHexString(string.Concat(hex.Where(c => c != ' '))), selector));
                if (kind != MipecCaptureDirection.Gap && records[^1].Data.IsEmpty) throw new InvalidDataException();
                previousTime = ms;
            }
            catch (Exception exception) when (exception is JsonException or InvalidOperationException or FormatException or InvalidDataException)
            {
                var invalid = new InvalidDataException($"Invalid capture at line {lineNumber}.", exception);
                invalid.Data["CaptureLine"] = lineNumber;
                throw invalid;
            }
        }
        return records.AsReadOnly();
    }

    public MipecReplayStep? Step()
    {
        if (!CanStep) return null;
        var record = records[index++];
        if (record.Direction == MipecCaptureDirection.Gap)
        {
            Interrupt();
            return new(record, MipecReplayEvent.Gap, null, null, null, null);
        }

        if (record.Direction == MipecCaptureDirection.Tx)
        {
            var missed = pendingStatus;
            if (missed) Interrupt();
            // The documented configuration requests carry a selector. All other unannotated bodies
            // stay opaque after the command byte.
            var hasSelector = record.Selector ?? (record.Data.Length > 4 && record.Data.Span[4] is 0x32 or 0x3C);
            if (!MipecFrameCodec.TryDecode(record.Data.Span, hasSelector, out var request))
            {
                Interrupt();
                return new(record, MipecReplayEvent.InvalidFrame, null, null, null, null);
            }
            pendingCommand = request!.Command;
            pendingStatus = request.Command == MipecStatusParser.Command && request.Selector is null && request.Payload.IsEmpty;
            if (!pendingStatus) firstStatus = default;
            return new(record, missed ? MipecReplayEvent.MissingReply : MipecReplayEvent.Request,
                pendingCommand, request.Selector, null, null);
        }

        var command = pendingCommand;
        var statusReply = pendingStatus;
        pendingCommand = null;
        pendingStatus = false;
        if (!statusReply || record.Data.Length != MipecStatusParser.ReplyLength)
        {
            if (statusReply || command is null) Interrupt();
            var result = command is null ? MipecReplayEvent.UnmatchedReply :
                statusReply ? MipecReplayEvent.InvalidFrame : MipecReplayEvent.Reply;
            return new(record, result, command, null, null, null);
        }

        if (firstStatus.IsEmpty)
        {
            firstStatus = record.Data;
            return new(record, MipecReplayEvent.FirstStatus, command, null, null, null);
        }

        var previous = CurrentStatus?.State;
        var first = firstStatus;
        firstStatus = default;
        if (!MipecStatusParser.TryParsePair(first.Span, record.Data.Span, out var status))
        {
            CurrentStatus = null;
            return new(record, MipecReplayEvent.UnstableStatus, command, null, null, previous);
        }
        CurrentStatus = status;
        return new(record, MipecReplayEvent.StableStatus, command, null, status, previous);
    }
}
