using System.Buffers.Binary;
using GerberPanelizer.Core.Geometry;
using GerberPanelizer.Core.Machines.Mipec;
using GerberPanelizer.Core.Models;
using GerberPanelizer.Core.Panelization;
using Xunit;

namespace GerberPanelizer.Core.Tests;

public sealed class MipecOfflineTests
{
    [Fact]
    public void LiveReaderSendsOnlyStatusRequestsAndRetriesATransition()
    {
        var replies = new Queue<byte[]>([Reply(2, 1), Reply(3, 2), Reply(4, 3), Reply(4, 17)]);
        var status = MipecStatusReader.Read(request =>
        {
            Assert.Equal(new byte[] { 0x53, 0x59, 0x4E, 1, 0x28 }, request.ToArray());
            return replies.Dequeue();
        });
        Assert.Empty(replies);
        Assert.Equal(MipecState.Idle, status.State);
        Assert.Equal(17u, status.VectorIndex);
    }

    [Theory]
    [InlineData(52)]
    [InlineData(54)]
    public void LiveReaderRejectsAnInvalidLengthWithoutSendingAgain(int length)
    {
        var requests = 0;
        Assert.Throws<InvalidDataException>(() => MipecStatusReader.Read(_ =>
        {
            requests++;
            return new byte[length];
        }));
        Assert.Equal(1, requests);
    }

    [Fact]
    public void LiveReaderBoundsRetriesOnUnstableStatus()
    {
        var requests = 0;
        Assert.Throws<InvalidDataException>(() => MipecStatusReader.Read(_ => Reply((byte)(requests++ % 2), 0)));
        Assert.Equal(6, requests);
    }

    [Fact]
    public void CodecValidatesCompleteHeaderAndPreservesBodyWithoutInferringSelector()
    {
        byte[] bytes = [0x53, 0x59, 0x4E, 4, 0x32, 0xA7, 0x00, 0xFF];
        Assert.True(MipecFrameCodec.TryDecode(bytes, true, out var selected));
        Assert.Equal((byte)0x32, selected!.Command);
        Assert.Equal((byte)0xA7, selected.Selector);
        Assert.Equal(new byte[] { 0, 0xFF }, selected.Payload.ToArray());
        Assert.Equal(bytes, MipecFrameCodec.Encode(selected));
        Assert.True(MipecFrameCodec.TryDecode(bytes, false, out var unclassified));
        Assert.Null(unclassified!.Selector);
        Assert.Equal(new byte[] { 0xA7, 0, 0xFF }, unclassified.Payload.ToArray());
        Assert.False(MipecFrameCodec.TryDecode(bytes[..^1], true, out _));
        Assert.False(MipecFrameCodec.TryDecode([0, .. bytes.Skip(1)], false, out _));
        Assert.False(MipecFrameCodec.TryDecode([0x53, 0x59, 0x4E, 1, 0x28], true, out _));
        var largest = MipecFrameCodec.Encode(new(0x32, 1, new byte[253]));
        Assert.Equal(259, largest.Length);
        Assert.Throws<ArgumentOutOfRangeException>(() => MipecFrameCodec.Encode(new(0x32, 1, new byte[254])));
    }

    [Theory]
    [InlineData(0, MipecState.Initializing)]
    [InlineData(1, MipecState.Emergency)]
    [InlineData(2, MipecState.NotReferenced)]
    [InlineData(3, MipecState.Referencing)]
    [InlineData(4, MipecState.Idle)]
    [InlineData(5, MipecState.Active)]
    [InlineData(6, MipecState.Braking)]
    [InlineData(7, MipecState.Pause)]
    [InlineData(8, MipecState.Waiting)]
    [InlineData(9, MipecState.NoAir)]
    [InlineData(255, MipecState.Unknown)]
    public void StatusPairPreservesUnknownBytesAndReadsSecondVector(int code, MipecState expected)
    {
        var first = Reply((byte)code, 1);
        var second = Reply((byte)code, 0x98765432);
        second[0] = 0xA9;
        second[0x28 + 1] = 0xFF;
        Assert.True(MipecStatusParser.TryParsePair(first, second, out var status));
        Assert.Equal(expected, status!.State);
        Assert.Equal((byte)code, status.StateCode);
        Assert.Equal((byte)0xA9, status.LeadingByte);
        Assert.Equal(0x98765432u, status.VectorIndex);
        Assert.Equal(second[1..], status.Payload.ToArray());
    }

    [Theory]
    [InlineData(0x24)]
    [InlineData(0x2C)]
    [InlineData(0x2D)]
    [InlineData(0x2E)]
    public void RejectsMismatchAtEachStableField(int offset)
    {
        var first = Reply(4, 0);
        var second = Reply(4, 0);
        second[offset + 1] ^= 1;
        Assert.False(MipecStatusParser.TryParsePair(first, second, out var status));
        Assert.Null(status);
        Assert.False(MipecStatusParser.TryParsePair(first[..^1], first, out _));
    }

    [Fact]
    public void ReplayCorrelatesStatusRequestsAndHandlesGapsWithoutReusingOldState()
    {
        var data = Convert.ToHexString(Reply(4, 17));
        var input = string.Join('\n',
            """{"ms":0,"direction":"TX","hex":"53 59 4E 01 28"}""",
            $$"""{"ms":30,"direction":"RX","hex":"{{data}}"}""",
            """{"ms":60,"direction":"TX","hex":"53594E0128"}""",
            $$"""{"ms":75,"direction":"RX","hex":"{{data}}"}""",
            """{"ms":90,"direction":"GAP"}""",
            $$"""{"ms":120,"direction":"RX","hex":"{{data}}"}""",
            """{"ms":120,"direction":"TX","hex":"53594E0128"}""",
            $$"""{"ms":130,"direction":"RX","hex":"{{data}}"}""");
        var replay = new MipecCaptureReplay(MipecCaptureReplay.Read(new StringReader(input)));
        Assert.Equal(MipecReplayEvent.Request, replay.Step()!.Event);
        Assert.Equal(30, replay.NextDelay);
        Assert.Equal(MipecReplayEvent.FirstStatus, replay.Step()!.Event);
        Assert.Null(replay.CurrentStatus);
        replay.Step();
        Assert.Equal(MipecReplayEvent.StableStatus, replay.Step()!.Event);
        Assert.Equal(17u, replay.CurrentStatus!.VectorIndex);
        Assert.Equal(MipecReplayEvent.Gap, replay.Step()!.Event);
        Assert.Null(replay.CurrentStatus);
        Assert.Equal(MipecReplayEvent.UnmatchedReply, replay.Step()!.Event);
        replay.Step();
        Assert.Equal(MipecReplayEvent.FirstStatus, replay.Step()!.Event);
        Assert.Null(replay.Step());
        replay.Rewind();
        Assert.Equal(0, replay.Position);
        Assert.Null(replay.CurrentStatus);
    }

    [Fact]
    public void ReplayClearsPendingPairsOnLostOrMalformedReplies()
    {
        byte[] tx = [0x53, 0x59, 0x4E, 1, 0x28];
        var replay = new MipecCaptureReplay([
            new(0, MipecCaptureDirection.Tx, tx),
            new(1, MipecCaptureDirection.Rx, Reply(4, 0)),
            new(2, MipecCaptureDirection.Tx, tx),
            new(3, MipecCaptureDirection.Tx, tx),
            new(4, MipecCaptureDirection.Rx, Reply(4, 1)),
            new(5, MipecCaptureDirection.Tx, tx),
            new(6, MipecCaptureDirection.Rx, new byte[52]),
            new(7, MipecCaptureDirection.Tx, tx),
            new(8, MipecCaptureDirection.Rx, Reply(4, 3)),
        ]);
        replay.Step();
        replay.Step();
        replay.Step();
        Assert.Equal(MipecReplayEvent.MissingReply, replay.Step()!.Event);
        Assert.Equal(MipecReplayEvent.FirstStatus, replay.Step()!.Event);
        replay.Step();
        Assert.Equal(MipecReplayEvent.InvalidFrame, replay.Step()!.Event);
        replay.Step();
        Assert.Equal(MipecReplayEvent.FirstStatus, replay.Step()!.Event);
        Assert.Null(replay.CurrentStatus);
    }

    [Theory]
    [InlineData("""{"ms":-1,"direction":"GAP"}""")]
    [InlineData("""{"ms":1,"direction":"RX","hex":"0z"}""")]
    [InlineData("""{"ms":1,"direction":"RX","hex":" "}""")]
    [InlineData("""{"ms":1,"direction":"TX","hex":"00","selector":1}""")]
    [InlineData("""{"ms":1,"direction":"GAP","hex":"00"}""")]
    [InlineData("""{"ms":2,"direction":"GAP"}""" + "\n" + """{"ms":1,"direction":"GAP"}""")]
    public void CaptureReaderRejectsInvalidRecords(string input) =>
        Assert.Throws<InvalidDataException>(() => MipecCaptureReplay.Read(new StringReader(input)));

    [Fact]
    public void PreviewCountsPanelGeometryAndChecksToolAssignmentsWithoutGeneratingCommands()
    {
        const string gerber = "%MOMM*%\n%FSLAX34Y34*%\n%ADD10C,0.200*%\nD10*\nX0Y0D02*\nX100000Y0D01*\nM02*";
        const string drill = "M48\nMETRIC,TZ,000.000\nT1C0.800\n%\nT1\nX2000Y1000\nM30\n";
        var bounds = new PcbBounds(0, 0, 10, 5);
        var board = new ImportedBoard("one", "Test", [
            new("top.gtl", "", ManufacturingLayerKind.CopperTop, FileFormat.Gerber, gerber, bounds, []),
            new("outline.gko", "", ManufacturingLayerKind.Profile, FileFormat.Gerber, gerber, bounds, []),
            new("drill.drl", "", ManufacturingLayerKind.Drill, FileFormat.Excellon, drill, bounds, []),
        ], bounds);
        var a = new BoardPlacement(board, new PcbPoint(5, 6), 90, BoardMirrorMode.MirrorX);
        var b = new BoardPlacement(board, new PcbPoint(18, 19));
        var geometry = MipecPanelPlanner.ReadGeometry([a, b]);
        var plan = MipecPanelPlanner.AssignTools(geometry, [
            new(1, "Cut", "Cutter", 1, 30, 0, "", 1),
            new(2, "Drill", "Drill", 0.8, 30, 0, "", 2),
            new(3, "Profile", "Cutter", 1.5, 30, 0, "", null),
        ], 1, 3);
        Assert.Equal(2, plan.Boards);
        Assert.Equal(new[] { MipecOperationKind.CopperTop, MipecOperationKind.Drill, MipecOperationKind.Outline },
            plan.Operations.Select(operation => operation.Kind));
        Assert.All(plan.Operations, operation => Assert.Equal(2, operation.Elements));
        var holes = plan.Operations[1];
        Assert.Equal(6L, holes.EstimatedMoves);
        Assert.Equal(0.8, holes.Diameter);
        Assert.Equal(2, holes.Tool!.Number);
        Assert.Equal(MipecToolMatch.Unassigned, plan.Operations[2].ToolMatch);
        var expected = PcbBounds.Empty.Include(a.TransformPoint(new PcbPoint(2, 1))).Include(b.TransformPoint(new PcbPoint(2, 1)));
        Assert.Equal(expected, holes.Bounds);
        var ambiguous = MipecPanelPlanner.AssignTools(geometry, [
            new(1, "One", "", 0.8, 1, 0, "", 1), new(2, "Two", "", 0.8, 1, 0, "", 2),
        ], null, null);
        Assert.Equal(MipecToolMatch.Missing, ambiguous.Operations[0].ToolMatch);
        Assert.Equal(MipecToolMatch.Ambiguous, ambiguous.Operations[1].ToolMatch);
    }

    [Fact]
    public void PreviewWarnsAboutArcsAndRoutedDrillFilesInsteadOfCountingThemAsStraightSegmentsOrHoles()
    {
        var bounds = new PcbBounds(0, 0, 10, 5);
        var board = new ImportedBoard("one", "Test", [
            new("arc.gko", "", ManufacturingLayerKind.Profile, FileFormat.Gerber, "G02X1Y1I1J1D01*", bounds, []),
            new("slot.drl", "", ManufacturingLayerKind.Drill, FileFormat.Excellon, "X1Y1G85X2Y2", bounds, []),
        ], bounds);
        var plan = MipecPanelPlanner.ReadGeometry([new BoardPlacement(board, default)]);
        Assert.Empty(plan.Operations);
        Assert.Equal(2, plan.SourceWarnings);
    }

    private static byte[] Reply(byte state, uint vector)
    {
        var reply = new byte[MipecStatusParser.ReplyLength];
        reply[0x24 + 1] = state;
        BinaryPrimitives.WriteUInt32LittleEndian(reply.AsSpan(0x1C + 1), vector);
        return reply;
    }
}
