using InterpolatIt.Core.Gpu;
using InterpolatIt.Core.Hardware;

namespace InterpolatIt.Core.Tests;

public class GpuIdentityTests
{
    private const uint Nvidia = 0x10DE, Rtx5090 = 0x2B85, Rtx2080Super = 0x1E81;

    private static GpuInfo Card(long luid, uint? bus, uint device = Rtx5090, string name = "NVIDIA GeForce RTX 5090")
        => new(luid, name, Nvidia, device) { PciBus = bus };

    [Fact]
    public void Two_cards_of_one_model_are_two_cards()
    {
        var cards = GpuDevice.Distinct([Card(1, 65), Card(2, 1)]);
        Assert.Equal([1L, 2L], cards.Select(card => card.Luid));
        Assert.Equal(["10DE:2B85@65", "10DE:2B85@1"], cards.Select(card => card.Id));
        Assert.Equal(["NVIDIA GeForce RTX 5090 (PCI 65)", "NVIDIA GeForce RTX 5090 (PCI 1)"], cards.Select(card => card.Label));
    }

    [Fact]
    public void A_card_listed_again_by_a_virtual_display_driver_appears_once()
    {
        var card = Assert.Single(GpuDevice.Distinct([Card(1, 43), Card(2, null), Card(3, 43)]));
        Assert.Equal((1L, "10DE:2B85", "NVIDIA GeForce RTX 5090"), (card.Luid, card.Id, card.Label));
        Assert.Equal(2L, Assert.Single(GpuDevice.Distinct([Card(1, null), Card(2, 43)])).Luid);        // the real one is used
    }

    [Fact]
    public void Cards_of_different_models_keep_their_plain_names()
    {
        var cards = GpuDevice.Distinct([Card(1, 1), Card(2, 2, Rtx2080Super, "NVIDIA GeForce RTX 2080 SUPER")]);
        Assert.Equal(["10DE:2B85", "10DE:1E81"], cards.Select(card => card.Id));
    }

    [Fact]
    public void The_driver_readings_are_those_of_the_card_in_use()
    {
        const uint id = Rtx5090 << 16 | Nvidia, other = Rtx2080Super << 16 | Nvidia;
        (uint, uint)[] two = [(id, 1), (id, 65)];
        Assert.Equal(0, NvidiaCard.Find(two, id, 1));
        Assert.Equal(1, NvidiaCard.Find(two, id, 65));
        Assert.Equal(-1, NvidiaCard.Find(two, id, null));       // which of the two? no reading is better than the wrong one
        Assert.Equal(-1, NvidiaCard.Find(two, id, 7));
        Assert.Equal(1, NvidiaCard.Find([(other, 1), (id, 2)], id, null));
        Assert.Equal(1, NvidiaCard.Find([(other, 1), (id, 2)], id, 9));
        Assert.Equal(-1, NvidiaCard.Find([(other, 1)], id, 1));
        Assert.Equal(-1, NvidiaCard.Find([], id, 1));
    }

    [Theory]
    [InlineData(32080, "32 GB")]        // an RTX 5090 was shown with 31 GB
    [InlineData(24142, "24 GB")]
    [InlineData(20464, "20 GB")]
    [InlineData(16376, "16 GB")]
    [InlineData(15907, "16 GB")]
    [InlineData(12115, "12 GB")]
    [InlineData(11127, "11 GB")]
    [InlineData(10053, "10 GB")]
    [InlineData(8192, "8 GB")]
    [InlineData(8010, "8 GB")]
    [InlineData(5980, "6 GB")]
    [InlineData(97000, "96 GB")]
    [InlineData(128, "128 MB")]
    public void Memory_is_shown_as_the_size_the_card_is_sold_with(long mebibytes, string expected)
        => Assert.Equal(expected, GpuMemory.Label(mebibytes));

    [Fact]
    public void Windows_names_the_bus_of_this_computers_card()
    {
        // Needs a graphics card, which a build server may not have. An adapter that does not exist is on no bus.
        Assert.Null(InterpolatIt.Core.Native.Gdi32.PciBus(0x7FFF_FFFF_0000_0001));
        foreach (var card in GpuDevice.List().Where(card => card.IsNvidia)) Assert.NotNull(card.PciBus);
    }
}
