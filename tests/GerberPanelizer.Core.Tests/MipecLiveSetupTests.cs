using GerberPanelizer.Core.Machines.Mipec;
using Xunit;

namespace GerberPanelizer.Core.Tests;

public sealed class MipecLiveSetupTests
{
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
