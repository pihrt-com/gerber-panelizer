using System.Buffers.Binary;
using GerberPanelizer.Core.Machines.Mipec;
using Xunit;

namespace GerberPanelizer.Core.Tests;

public sealed class MipecLiveReadoutsTests
{
    [Theory]
    [InlineData("CMP", true)]
    [InlineData("CME", true)]
    [InlineData("TMP", true)]
    [InlineData("TME", true)]
    [InlineData("SYN", false)]
    [InlineData("CMPX", false)]
    [InlineData("CM", false)]
    public void IdentityRequiresOneCompleteKnownSignature(string signature, bool expected) =>
        Assert.Equal(expected, MipecLiveReadouts.IsControllerSignature(System.Text.Encoding.ASCII.GetBytes(signature)));

    [Fact]
    public void ReadoutsUseOnlyTheDocumentedFramesAndReplySizes()
    {
        Assert.Equal(new[]
        {
            "53594E0129", "53594E0183", "53594E023200", "53594E023201", "53594E023202", "53594E02320A",
        }, MipecLiveReadouts.All.Select(readout => Convert.ToHexString(readout.EncodeRequest())));
        Assert.Equal(new[] { 5, 6, 85, 85, 85, 109 }, MipecLiveReadouts.All.Select(readout => readout.ReplyLength));
    }

    [Fact]
    public void ReadoutsKeepSwitchBitsOpaqueAndDecodeKnownOffsets()
    {
        var (switches, spindle, axis) = (MipecLiveReadouts.All[0], MipecLiveReadouts.All[1], MipecLiveReadouts.All[2]);
        Assert.Equal("SW=0x80000002", switches.DescribeReply([0xA0, 0x02, 0, 0, 0x80]));
        Assert.Equal("RPM=50000", spindle.DescribeReply([0xA0, 0x5F, 0x50, 0xC3, 0, 0]));
        var axisReply = new byte[axis.ReplyLength];
        BinaryPrimitives.WriteUInt32LittleEndian(axisReply.AsSpan(1 + 0x1C), 0x08000000);
        Assert.Equal("RefSwitchMask=0x08000000", axis.DescribeReply(axisReply));
        Assert.Throws<InvalidDataException>(() => axis.DescribeReply(axisReply[..^1]));
        var global = MipecLiveReadouts.All[5];
        var globalReply = new byte[global.ReplyLength];
        globalReply[1 + 0x60] = 4;
        Assert.Equal("AirDetectionInput=4", global.DescribeReply(globalReply));
    }

    [Fact]
    public void StatusExposesSignedRawPositionAndUninterpretedInputs()
    {
        var reply = new byte[MipecStatusParser.ReplyLength];
        var payload = reply.AsSpan(1);
        BinaryPrimitives.WriteInt32LittleEndian(payload, -356);
        BinaryPrimitives.WriteInt32LittleEndian(payload[4..], 789);
        BinaryPrimitives.WriteInt32LittleEndian(payload[8..], 2048);
        payload[0x24] = 4;
        payload[0x2C] = 2;
        payload[0x2D] = 0xA3;
        payload[0x2E] = 0;
        Assert.True(MipecStatusParser.TryParsePair(reply, reply, out var status));
        Assert.Equal((-356, 789, 2048), status!.RawPosition!.Value);
        Assert.Equal((byte)0xA3, status.InputBitmap);
        Assert.Equal((byte)0, status.CoverCode);
        Assert.Null(status.CoverOpen);
    }
}