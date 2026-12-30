using System.Buffers.Binary;

namespace GerberPanelizer.Core.Machines.Mipec;

public sealed record MipecReadout(byte Command, byte? Selector, int ReplyLength)
{
    public byte[] EncodeRequest() => MipecFrameCodec.Encode(new(Command, Selector,
        ReadOnlyMemory<byte>.Empty));

    public string DescribeReply(ReadOnlySpan<byte> reply)
    {
        if (reply.Length != ReplyLength)
            throw new InvalidDataException("Unexpected MIPEC diagnostic reply length.");

        return Command switch
        {
            0x29 => $"SW=0x{BinaryPrimitives.ReadUInt32LittleEndian(reply[1..]):X8}",
            0x83 => $"RPM={BinaryPrimitives.ReadUInt32LittleEndian(reply[2..])}",
            0x32 when Selector == 0x0A => $"AirDetectionInput={reply[1 + 0x60]}",
            0x32 => $"RefSwitchMask=0x{BinaryPrimitives.ReadUInt32LittleEndian(reply[(1 + 0x1C)..]):X8}",
            _ => throw new InvalidOperationException("Unsupported MIPEC readout."),
        };
    }
}

public static class MipecLiveReadouts
{
    public static bool IsControllerSignature(ReadOnlySpan<byte> reply) =>
        reply.Length == 3 && reply[0] is (byte)'C' or (byte)'T' &&
        reply[1] == (byte)'M' && reply[2] is (byte)'P' or (byte)'E';

    public static IReadOnlyList<MipecReadout> All { get; } = Array.AsReadOnly(new MipecReadout[]
    {
        new(0x29, null, 5),
        new(0x83, null, 6),
        new(0x32, 0, 85),
        new(0x32, 1, 85),
        new(0x32, 2, 85),
        new(0x32, 0x0A, 109),
    });
}