using GerberPanelizer.Core.Machines.Mipec;
using Xunit;

namespace GerberPanelizer.Core.Tests;

public sealed class MipecLiveSetupTests
{
    [Fact]
    public void ConfirmationExpiresAndCannotBeReusedAfterAControllerTransition()
    {
        var evidence = new MipecLiveToolEvidence();
        var start = TimeSpan.Zero;
        var later = TimeSpan.FromMilliseconds(250);
        Assert.False(evidence.Confirm(7, evidence.Revision, start));
        evidence.Observe(Status(), start);
        var beforeOutputChanged = evidence.Revision;
        Assert.True(evidence.CanConfirm(start));
        evidence.Observe(Status(output: 1), later);
        Assert.False(evidence.Confirm(7, beforeOutputChanged, later));
        Assert.True(evidence.Confirm(7, evidence.Revision, later));
        Assert.Equal(7, evidence.ToolNumber);
        evidence.Observe(Status(output: 1), later + later);
        Assert.Equal(7, evidence.ToolNumber);
        evidence.Observe(Status(output: 1, coverOpen: true), later * 3);
        Assert.Null(evidence.ToolNumber);
        Assert.False(evidence.CanConfirm(later * 3));
        evidence.Observe(Status(output: 1), later * 4);
        Assert.True(evidence.Confirm(7, evidence.Revision, later * 4));
        var expiredTime = later * 13;
        Assert.True(evidence.Expire(expiredTime));
        Assert.Null(evidence.ToolNumber);
        Assert.False(evidence.CanConfirm(expiredTime));
    }

    [Theory]
    [InlineData(MipecState.Emergency)]
    [InlineData(MipecState.NoAir)]
    [InlineData(MipecState.Active)]
    [InlineData(MipecState.NotReferenced)]
    public void AControllerStateOtherThanIdleClearsTheConfirmation(MipecState state)
    {
        var evidence = new MipecLiveToolEvidence();
        evidence.Observe(Status(), TimeSpan.Zero);
        Assert.True(evidence.Confirm(3, evidence.Revision, TimeSpan.Zero));
        evidence.Observe(Status(state: state), TimeSpan.FromMilliseconds(250));
        Assert.Null(evidence.ToolNumber);
        Assert.False(evidence.CanConfirm(TimeSpan.FromMilliseconds(250)));
        evidence.Reset();
        Assert.False(evidence.CanConfirm(TimeSpan.Zero));
    }

    [Fact]
    public async Task RackCalibrationRoundTripsPartialDataAndRejectsDuplicateOrMissingCoordinates()
    {
        var first = new MipecCalibratedSlot(1, 5.968, 3.114, 46.3, 42);
        var last = new MipecCalibratedSlot(12, 226.066, 3.208, 46.3, 42);
        var directory = Directory.CreateTempSubdirectory("mipec-calibration-");
        try
        {
            var file = Path.Combine(directory.FullName, "rack.json");
            await new MipecMagazineCalibration([last, first]).SaveAsync(file);
            Assert.Equal(new[] { first, last }, MipecMagazineCalibration.Load(file).Slots);
            Assert.Throws<InvalidDataException>(() => new MipecMagazineCalibration([first, first with { Number = 2 }]));
            Assert.Throws<InvalidDataException>(() => new MipecMagazineCalibration([first with { PickupZ = double.NaN }]));
            File.WriteAllText(file, """{"Version":1,"Slots":[{"Number":1,"X":1,"Y":2,"PickupZ":3}]}""");
            Assert.Throws<System.Text.Json.JsonException>(() => MipecMagazineCalibration.Load(file));
        }
        finally { directory.Delete(recursive: true); }
    }

    private static MipecRecordedStatus Status(byte output = 0, bool coverOpen = false, MipecState state = MipecState.Idle)
    {
        var payload = new byte[52];
        payload[0x2C] = output;
        payload[0x2E] = coverOpen ? (byte)1 : (byte)0;
        return new(0, 4, state, 1, payload);
    }
}
