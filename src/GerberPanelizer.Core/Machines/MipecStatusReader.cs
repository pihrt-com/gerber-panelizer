namespace GerberPanelizer.Core.Machines.Mipec;

public static class MipecStatusReader
{
    private static readonly byte[] Request = MipecFrameCodec.Encode(new(MipecStatusParser.Command, null, ReadOnlyMemory<byte>.Empty));

    public static MipecRecordedStatus Read(Func<ReadOnlyMemory<byte>, byte[]> exchange)
    {
        // A state transition between two replies can yield an unstable pair.
        for (var attempt = 0; attempt < 3; attempt++)
        {
            var first = ReadReply();
            var second = ReadReply();
            if (MipecStatusParser.TryParsePair(first, second, out var status))
                return status!;
        }

        throw new InvalidDataException("MIPEC status replies did not agree.");

        byte[] ReadReply()
        {
            var reply = exchange(Request);
            if (reply.Length != MipecStatusParser.ReplyLength)
                throw new InvalidDataException("Invalid MIPEC status reply length.");
            return reply;
        }
    }
}
