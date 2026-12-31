using GerberPanelizer.Core.Machines.Mipec;
using Xunit;

namespace GerberPanelizer.Core.Tests;

public sealed class MipecLiveSetupTests
{
    [Fact]
    public async Task DefaultsCoverEveryObservedSlotAndNeverOverwriteSavedCalibration()
    {
        var defaults = MipecMagazineCalibration.CreateDefault();
        double[] x = [5.968, 25.976, 45.985, 65.994, 86.003, 106.012, 126.021, 146.030, 166.039, 186.048, 206.057, 226.066];
        double[] y = [3.114, 3.122, 3.131, 3.139, 3.148, 3.157, 3.165, 3.174, 3.183, 3.191, 3.200, 3.208];
        Assert.Equal(Enumerable.Range(1, 12), defaults.Slots.Select(slot => slot.Number));
        Assert.Equal(x, defaults.Slots.Select(slot => slot.X));
        Assert.Equal(y, defaults.Slots.Select(slot => slot.Y));
        Assert.All(defaults.Slots, slot => { Assert.Equal(46.3, slot.PickupZ); Assert.Equal(42, slot.DropZ); });
        var folder = Directory.CreateTempSubdirectory("mipec-defaults-");
        try
        {
            var file = Path.Combine(folder.FullName, "calibration.json");
            Assert.Equal(defaults.Slots, MipecMagazineCalibration.LoadOrDefault(file).Slots);
            var customized = defaults.Slots[0] with { X = 7.25, PickupZ = 48 };
            await new MipecMagazineCalibration([customized]).SaveAsync(file);
            Assert.Equal(new[] { customized }, MipecMagazineCalibration.LoadOrDefault(file).Slots);
            await new MipecMagazineCalibration([]).SaveAsync(file);
            Assert.Empty(MipecMagazineCalibration.LoadOrDefault(file).Slots);
            File.WriteAllText(file, "invalid JSON");
            Assert.Throws<System.Text.Json.JsonException>(() => MipecMagazineCalibration.LoadOrDefault(file));
        }
        finally { folder.Delete(recursive: true); }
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

}
