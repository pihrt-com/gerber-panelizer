using System.Buffers.Binary;

namespace GerberPanelizer.Core.Machines.Mipec;

public sealed record MipecRequest(byte Command, byte? Selector, ReadOnlyMemory<byte> Payload);

/// <summary>Codec for complete frames. Selector layout must be supplied by the caller when unknown.</summary>
public static class MipecFrameCodec
{
    private static ReadOnlySpan<byte> Prefix => [0x53, 0x59, 0x4E];

    public static bool TryDecode(ReadOnlySpan<byte> bytes, bool hasSelector, out MipecRequest? request)
    {
        request = null;
        if (bytes.Length < (hasSelector ? 6 : 5) || !bytes[..3].SequenceEqual(Prefix) ||
            bytes[3] != bytes.Length - 4)
            return false;
        int offset = hasSelector ? 6 : 5;
        request = new(bytes[4], hasSelector ? bytes[5] : null, bytes[offset..].ToArray());
        return true;
    }

    public static byte[] Encode(MipecRequest request)
    {
        var offset = request.Selector.HasValue ? 6 : 5;
        if (request.Payload.Length > byte.MaxValue - (offset - 4))
            throw new ArgumentOutOfRangeException(nameof(request));
        var bytes = new byte[offset + request.Payload.Length];
        Prefix.CopyTo(bytes);
        bytes[3] = (byte)(bytes.Length - 4);
        bytes[4] = request.Command;
        if (request.Selector is byte selector) bytes[5] = selector;
        request.Payload.Span.CopyTo(bytes.AsSpan(offset));
        return bytes;
    }
}

public sealed record MipecRecordedStatus(byte LeadingByte, byte StateCode, MipecState State, uint VectorIndex,
    ReadOnlyMemory<byte> Payload)
{
    public bool? CoverOpen => Payload.Length == MipecStatusParser.ReplyLength - 1 &&
        Payload.Span[0x2E] == 1 ? true : null;
    public (int X, int Y, int Z)? RawPosition => Payload.Length == MipecStatusParser.ReplyLength - 1
        ? (BinaryPrimitives.ReadInt32LittleEndian(Payload.Span),
            BinaryPrimitives.ReadInt32LittleEndian(Payload.Span[4..]),
            BinaryPrimitives.ReadInt32LittleEndian(Payload.Span[8..]))
        : null;

    public byte? InputBitmap => Payload.Length > 0x2D ? Payload.Span[0x2D] : null;
    public byte? CoverCode => Payload.Length > 0x2E ? Payload.Span[0x2E] : null;
    public byte OutputBitmap => Payload.Length > 0x2C ? Payload.Span[0x2C] : (byte)0;
    public bool Output1 => (OutputBitmap & 0x01) != 0;
    public bool Output2 => (OutputBitmap & 0x02) != 0;
}

public static class MipecStatusParser
{
    public const byte Command = 0x28;
    public const int ReplyLength = 53;
    private static ReadOnlySpan<int> StablePayloadOffsets => [0x24, 0x2C, 0x2D, 0x2E];

    public static bool TryParsePair(ReadOnlySpan<byte> first, ReadOnlySpan<byte> second, out MipecRecordedStatus? status)
    {
        status = null;
        if (first.Length != ReplyLength || second.Length != ReplyLength) return false;
        var payload = second[1..];
        foreach (var offset in StablePayloadOffsets)
            if (first[offset + 1] != payload[offset]) return false;
        var code = payload[0x24];
        status = new(second[0], code, code <= 9 ? (MipecState)code : MipecState.Unknown,
            BinaryPrimitives.ReadUInt32LittleEndian(payload[0x1C..]), payload.ToArray());
        return true;
    }
}
