using System.Buffers.Binary;
using GerberPanelizer.Core.Geometry;
using GerberPanelizer.Core.Machines.Mipec;
using GerberPanelizer.Core.Models;
using GerberPanelizer.Core.Panelization;
using Xunit;

namespace GerberPanelizer.Core.Tests;

public sealed class MipecOfflineTests
{
    [Theory]
    [InlineData(double.NaN)]
    [InlineData(double.PositiveInfinity)]
    [InlineData(0)]
    [InlineData(-1)]
    public void MachiningProfileRejectsInvalidPositiveParameters(double value)
    {
        Assert.False((new MipecMachiningProfile { MaterialThicknessMm = value }).IsValid);
        Assert.False((new MipecMachiningProfile { SafeZMm = value }).IsValid);
        Assert.False((new MipecMachiningProfile { IsolationOffsetMm = value }).IsValid);
        Assert.False((new MipecMachiningProfile { MillingFeedMmPerMinute = value }).IsValid);
        Assert.False((new MipecMachiningProfile { PlungeFeedMmPerMinute = value }).IsValid);
    }

    [Theory]
    [InlineData(double.NaN)]
    [InlineData(double.NegativeInfinity)]
    [InlineData(0)]
    [InlineData(1)]
    public void MachiningProfileRejectsInvalidDepths(double value)
    {
        Assert.False((new MipecMachiningProfile { IsolationDepthMm = value }).IsValid);
        Assert.False((new MipecMachiningProfile { OutlineDepthMm = value }).IsValid);
        Assert.False((new MipecMachiningProfile { DrillingDepthMm = value }).IsValid);
    }

    [Fact]
    public void PanelPlaybackUsesConfiguredDepthsClearanceAndFeedRates()
    {
        const string outline = "%MOMM*%\n%FSLAX34Y34*%\n%ADD10C,0.200*%\nD10*X0Y0D02*X100000Y0D01*X100000Y50000D01*X0Y50000D01*X0Y0D01*M02*";
        const string drill = "M48\nMETRIC,TZ,000.000\nT1C0.800\n%\nT1\nX2000Y1000\nM30\n";
        var bounds = new PcbBounds(0, 0, 10, 5);
        var board = new ImportedBoard("profile", "Test", [
            new("top.gtl", "", ManufacturingLayerKind.CopperTop, FileFormat.Gerber, outline, bounds, []),
            new("outline.gko", "", ManufacturingLayerKind.Profile, FileFormat.Gerber, outline, bounds, []),
            new("drill.drl", "", ManufacturingLayerKind.Drill, FileFormat.Excellon, drill, bounds, []),
        ], bounds);
        MipecTool[] tools = [new(1, "Test mill", "Mill", 0.8, 30, 0, "", 1), new(2, "Test drill", "Drill", 0.8, 30, 0, "", 2)];
        var geometry = MipecPanelPlanner.AssignTools(MipecPanelPlanner.ReadGeometry(
            [new BoardPlacement(board, new PcbPoint(10, 10))]), tools, 1, 1);
        var profile = new MipecMachiningProfile { MaterialThicknessMm = 2.2, SafeZMm = 4.25,
            IsolationDepthMm = -0.25, OutlineDepthMm = -2.4, DrillingDepthMm = -2.5,
            IsolationOffsetMm = 0.3, MillingFeedMmPerMinute = 1800, PlungeFeedMmPerMinute = 1320 };
        var plan = MipecPanelSimulation.Build(geometry, profile);
        Assert.Equal(profile, plan.Profile);
        Assert.Throws<InvalidOperationException>(() => MipecPanelSimulation.Build(geometry, profile with { SafeZMm = double.NaN }));
        var fastTicks = Run(plan, verify: true);
        var slowTicks = Run(MipecPanelSimulation.Build(geometry, profile with
            { MillingFeedMmPerMinute = 150, PlungeFeedMmPerMinute = 100 }), verify: false);
        Assert.True(slowTicks > fastTicks);

        int Run(MipecPanelSimulation simulation, bool verify)
        {
            var simulator = new MipecSimulator();
            simulator.LoadLibrary(new MipecToolLibrary(tools));
            simulator.Connect();
            Assert.Null(simulator.Execute(MipecAction.Reference));
            Assert.Null(simulator.PreparePanelSimulation(simulation, simulationIntervalMs: 2000));
            Assert.Null(simulator.Execute(MipecAction.Start));
            var depths = new Dictionary<MipecOperationKind, double>();
            var ticks = 0;
            var safeHeightSeen = false;
            for (; ticks < 100000 && simulator.IsPanelSimulationOpen; ticks++)
            {
                Assert.Null(simulator.Execute(MipecAction.Advance));
                if (simulator.PanelFrame is { Phase: MipecPanelPhase.Machining } frame)
                {
                    safeHeightSeen |= frame.Position.Z == profile.SafeZMm;
                    depths[frame.Operation] = Math.Min(depths.GetValueOrDefault(frame.Operation), frame.Position.Z);
                }
            }
            Assert.True(simulator.IsPanelSimulationCompleted);
            if (verify)
            {
                Assert.True(safeHeightSeen);
                Assert.InRange(depths[MipecOperationKind.CopperTop], profile.IsolationDepthMm, profile.IsolationDepthMm + 0.05);
                Assert.InRange(depths[MipecOperationKind.Outline], profile.OutlineDepthMm, profile.OutlineDepthMm + 0.05);
                Assert.InRange(depths[MipecOperationKind.Drill], profile.DrillingDepthMm, profile.DrillingDepthMm + 0.05);
            }
            return ticks;
        }
    }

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

    [Theory]
    [InlineData(0, 0x80, null, false, false)]
    [InlineData(1, 0x81, true, true, false)]
    [InlineData(2, 0x82, null, false, true)]
    [InlineData(255, 0x83, null, true, true)]
    public void ReadsOnlyConfirmedCoverValueAndTwoOutputBits(int cover, int outputs, bool? open, bool output1, bool output2)
    {
        var reply = Reply(4, 17);
        reply[0x28 + 1] = 0xFF;
        reply[0x2C + 1] = (byte)outputs;
        reply[0x2D + 1] = 0x00;
        reply[0x2E + 1] = (byte)cover;
        Assert.True(MipecStatusParser.TryParsePair(reply, reply, out var status));
        Assert.Equal(open, status!.CoverOpen);
        Assert.Equal((byte)outputs, status.OutputBitmap);
        Assert.Equal(output1, status.Output1);
        Assert.Equal(output2, status.Output2);
        Assert.Equal(MipecState.Idle, status.State);
    }

    [Fact]
    public void ReplayCorrelatesStatusRequestsAndHandlesGapsWithoutReusingOldState()
    {
        var response = Reply(4, 17);
        response[0x2C + 1] = 2;
        response[0x2E + 1] = 1;
        var data = Convert.ToHexString(response);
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
        Assert.True(replay.CurrentStatus.CoverOpen);
        Assert.False(replay.CurrentStatus.Output1);
        Assert.True(replay.CurrentStatus.Output2);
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
            new(1, "One", "Drill", 0.8, 1, 0, "", 1), new(2, "Two", "Drill", 0.8, 1, 0, "", 2),
        ], null, null);
        Assert.Equal(MipecToolMatch.Missing, ambiguous.Operations[0].ToolMatch);
        Assert.Equal(MipecToolMatch.Ambiguous, ambiguous.Operations[1].ToolMatch);
    }

    [Fact]
    public void PreviewSupportsAnIndependentManualToolChoicePerOperation()
    {
        var geometry = new MipecPanelPlan(1, [
            new(MipecOperationKind.CopperTop, 2, PcbBounds.Empty, null),
            new(MipecOperationKind.CopperBottom, 1, PcbBounds.Empty, null),
            new(MipecOperationKind.Drill, 4, PcbBounds.Empty, 0.8),
            new(MipecOperationKind.Drill, 7, PcbBounds.Empty, 1.0),
            new(MipecOperationKind.Drill, 1, PcbBounds.Empty, 1.2),
        ], 0);
        MipecTool[] tools = [new(7, "Drill", "Drill", 0.8, 30, 0, "", 3), new(9, "Cutter", "Cutter", 1.2, 20, 0, "", 6)];
        var plan = MipecPanelPlanner.AssignTools(geometry, tools, overrides: new Dictionary<int, int?>
        {
            [0] = 9, [1] = 9, [2] = 7, [3] = 7, [4] = null,
        });
        Assert.Equal(new int?[] { 9, 9, 7, 7, null }, plan.Operations.Select(operation => operation.Tool?.Number));
        Assert.False(plan.Operations[2].HasDrillDiameterMismatch);
        Assert.True(plan.Operations[3].HasDrillDiameterMismatch);
        Assert.Equal(MipecToolMatch.Assigned, plan.Operations[3].ToolMatch);
        Assert.Equal(3, plan.Operations[3].Tool?.Slot);
        Assert.Equal(1.0, plan.Operations[3].Diameter);
        Assert.Equal(MipecToolMatch.Missing, plan.Operations[4].ToolMatch);
        Assert.Equal(MipecToolMatch.Incompatible, MipecPanelPlanner.AssignTools(geometry, tools).Operations[4].ToolMatch);
    }

    [Fact]
    public void PanelSimulationUsesTransformedGeometryAndPausesBetweenRealPreviewPositions()
    {
        const string drill = "M48\nMETRIC,TZ,000.000\nT1C0.800\n%\nT1\nX2000Y1000\nM30\n";
        var bounds = new PcbBounds(0, 0, 10, 5);
        var board = new ImportedBoard("one", "Test", [
            new("drill.drl", "", ManufacturingLayerKind.Drill, FileFormat.Excellon, drill, bounds, []),
        ], bounds);
        var placement = new BoardPlacement(board, new PcbPoint(18, 19), 90, BoardMirrorMode.MirrorX);
        var tool = new MipecTool(7, "Drill", "Drill", 0.8, 30, 0, "", 3);
        var geometry = MipecPanelPlanner.ReadGeometry([placement]);
        Assert.False(MipecPanelSimulation.CanBuild(geometry));
        var plan = MipecPanelSimulation.Build(MipecPanelPlanner.AssignTools(geometry, [tool]));
        var simulator = new MipecSimulator();
        simulator.LoadLibrary(new MipecToolLibrary([tool]));
        simulator.Connect();
        Assert.Null(simulator.Execute(MipecAction.Reference));
        Assert.Null(simulator.PreparePanelSimulation(plan));
        Assert.Null(simulator.Execute(MipecAction.Start));
        Assert.True(simulator.IsPanelSimulationOpen);
        Assert.False(simulator.Snapshot.SpindleOn);
        Assert.Equal(MipecPanelPhase.Pickup, simulator.PanelFrame!.Phase);
        var initial = simulator.PanelFrame!.Position;
        Assert.Null(simulator.Execute(MipecAction.Advance));
        Assert.NotEqual(initial, simulator.PanelFrame!.Position);
        Assert.Null(simulator.Execute(MipecAction.Pause));
        var paused = simulator.PanelFrame.Position;
        Assert.NotNull(simulator.Execute(MipecAction.Advance));
        Assert.Equal(paused, simulator.PanelFrame.Position);
        Assert.Null(simulator.Execute(MipecAction.Start));
        var expected = placement.TransformPoint(new PcbPoint(2, 1));
        var drilled = false;
        var returnedBeforeCompletion = false;
        for (var tick = 0; tick < 200 && simulator.IsPanelSimulationOpen; tick++)
        {
            Assert.Null(simulator.Execute(MipecAction.Advance));
            if (simulator.PanelFrame is { Phase: MipecPanelPhase.Machining, Position: var position } && position.Z < 0 &&
                position.X == expected.X && position.Y == expected.Y)
                drilled = true;
            if (simulator.IsPanelSimulationOpen && simulator.PanelFrame is { Phase: MipecPanelPhase.Return })
            {
                Assert.False(simulator.Snapshot.SpindleOn);
                Assert.True(simulator.Snapshot.Progress < simulator.Snapshot.Total);
                if (simulator.Snapshot.ToolNumber is null && simulator.Slots[2].Occupancy == MipecOccupancy.Occupied)
                    returnedBeforeCompletion = true;
            }
        }

        Assert.True(drilled);
        Assert.True(returnedBeforeCompletion);
        Assert.False(simulator.IsPanelSimulationOpen);
        Assert.True(simulator.IsPanelSimulationCompleted);
        var rack = simulator.PanelMagazine!.SlotCenter(3);
        Assert.Equal(rack.X, simulator.PanelFrame.Position.X);
        Assert.Equal(rack.Y, simulator.PanelFrame.Position.Y);
        Assert.Equal(7, simulator.PanelFrame.ToolNumber);
        Assert.Null(simulator.Snapshot.ToolNumber);
        Assert.True(simulator.Snapshot.ColletClosed);
        Assert.Equal(MipecOccupancy.Occupied, simulator.Slots[2].Occupancy);
        Assert.Equal(simulator.Snapshot.Total, simulator.Snapshot.Progress);
        Assert.Equal(default, simulator.Snapshot.Position);
        Assert.Null(simulator.PreparePanelSimulation(plan));
        Assert.Null(simulator.Execute(MipecAction.Take, slot: 3));
        Assert.Null(simulator.Execute(MipecAction.Open));
        Assert.Null(simulator.Execute(MipecAction.Release));
        Assert.Equal("MipecBlockedTool", simulator.Execute(MipecAction.Start));
        Assert.False(simulator.Snapshot.SpindleOn);
    }

    [Theory]
    [InlineData(false)]
    [InlineData(true)]
    public void PanelSimulationRunsCopperIsolationAndClosedOutlineWithTheirSelectedTools(bool interruptReturn)
    {
        const string header = "%MOMM*%\n%FSLAX34Y34*%\n%ADD10C,0.200*%\nD10*\n";
        var bounds = new PcbBounds(0, 0, 10, 5);
        var board = new ImportedBoard("one", "Test", [
            new("top.gtl", "", ManufacturingLayerKind.CopperTop, FileFormat.Gerber, header + "X30000Y20000D03*M02*", bounds, []),
            new("outline.gko", "", ManufacturingLayerKind.Profile, FileFormat.Gerber,
                header + "X0Y0D02*X100000Y0D01*X100000Y50000D01*X0Y50000D01*X0Y0D01*M02*", bounds, []),
        ], bounds);
        var geometry = MipecPanelPlanner.ReadGeometry([new BoardPlacement(board, new PcbPoint(12, 14))]);
        MipecTool[] tools = [new(1, "Isolation", "Engraver", .2, 20, 0, "", 1), new(2, "Outline", "Mill", 1, 25, 0, "", 2)];
        var assigned = MipecPanelPlanner.AssignTools(geometry, tools, copperTool: 1, outlineTool: 2);
        var plan = MipecPanelSimulation.Build(assigned);
        var simulator = new MipecSimulator();
        simulator.LoadLibrary(new MipecToolLibrary(tools));
        simulator.Connect();
        var spindleStates = new List<MipecSnapshot>();
        var transfers = new List<(MipecSnapshot State, MipecPanelFrame? Frame)>();
        simulator.Changed += () =>
        {
            spindleStates.Add(simulator.Snapshot);
            transfers.Add((simulator.Snapshot, simulator.PanelFrame));
        };
        Assert.Null(simulator.Execute(MipecAction.Reference));
        Assert.Null(simulator.PreparePanelSimulation(plan));
        Assert.Null(simulator.Execute(MipecAction.Start));
        var cutting = new HashSet<(MipecOperationKind, int)>();
        for (var tick = 0; tick < 400 && simulator.IsPanelSimulationOpen; tick++)
        {
            Assert.Null(simulator.Execute(MipecAction.Advance));
            if (simulator.PanelFrame is { Phase: MipecPanelPhase.Machining, Position.Z: < 0 } frame)
                cutting.Add((frame.Operation, frame.ToolNumber));
            if (interruptReturn && simulator.PanelFrame is { Phase: MipecPanelPhase.Return, Slot: 2 } &&
                simulator.Snapshot.ToolNumber == 2)
            {
                simulator.ToggleFault(MipecFault.Cover);
                break;
            }
        }
        Assert.False(simulator.IsPanelSimulationOpen);
        Assert.Contains((MipecOperationKind.CopperTop, 1), cutting);
        Assert.Contains((MipecOperationKind.Outline, 2), cutting);
        Assert.Equal(new int?[] { 1, 2 }, spindleStates.Where(state => state.SpindleOn)
            .Select(state => state.ToolNumber).Distinct());
        Assert.All(spindleStates.Where(state => state.SpindleOn), state =>
        {
            Assert.Equal(MipecSpindleTool.Loaded, state.ToolState);
            Assert.True(state.ColletClosed);
        });
        Assert.Contains(transfers, transfer => transfer.Frame is { Phase: MipecPanelPhase.Pickup, Slot: 1 } &&
            transfer.State is { ColletClosed: false, ToolNumber: null, SpindleOn: false });
        var returnedFirst = transfers.FindIndex(transfer => transfer.Frame is { Phase: MipecPanelPhase.Return, Slot: 1 } &&
            transfer.State is { ColletClosed: false, ToolNumber: null, SpindleOn: false });
        var tookSecond = transfers.FindIndex(transfer => transfer.Frame is { Phase: MipecPanelPhase.Pickup, Slot: 2 } &&
            transfer.State is { ColletClosed: true, ToolNumber: 2, SpindleOn: false });
        Assert.True(returnedFirst >= 0 && tookSecond > returnedFirst);
        Assert.False(simulator.Snapshot.SpindleOn);
        Assert.Equal(!interruptReturn, simulator.IsPanelSimulationCompleted);
        Assert.Equal(MipecOccupancy.Occupied, simulator.Slots[0].Occupancy);
        Assert.Equal(interruptReturn ? 2 : (int?)null, simulator.Snapshot.ToolNumber);
        Assert.Equal(interruptReturn ? MipecOccupancy.Empty : MipecOccupancy.Occupied, simulator.Slots[1].Occupancy);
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
