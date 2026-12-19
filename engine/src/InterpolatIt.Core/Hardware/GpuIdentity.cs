using System.Globalization;

namespace InterpolatIt.Core.Hardware;

/// <summary>Finds the card a Direct3D adapter stands for in the NVIDIA driver's own list.</summary>
public static class NvidiaCard
{
    /// <summary>
    /// The index of the card in <paramref name="cards"/> (the PCI id and bus of each), or -1. The bus decides, because
    /// a computer can have two cards of the same model. Where it does not help, the only card of the model is taken;
    /// of several none, as the readings could be those of the other one.
    /// </summary>
    public static int Find(IReadOnlyList<(uint PciId, uint Bus)> cards, uint pciId, uint? bus)
    {
        int only = -1, count = 0;
        for (int i = 0; i < cards.Count; i++)
        {
            if (cards[i].PciId != pciId) continue;
            if (cards[i].Bus == bus) return i;
            only = i;
            count++;
        }
        return count == 1 ? only : -1;
    }
}

public static class GpuMemory
{
    /// <summary>
    /// The memory size a card is sold with. Windows reports a few hundred megabytes less (31.3 GB for a 32 GB card),
    /// which rounds to a size that does not exist. Cards above 16 GB come in steps of 4 GB.
    /// </summary>
    public static string Label(long mebibytes)
    {
        if (mebibytes < 1000) return string.Create(CultureInfo.InvariantCulture, $"{Math.Max(0, mebibytes)} MB");
        double gigabytes = Math.Ceiling(mebibytes / 1024.0 - 0.05);
        if (gigabytes > 16) gigabytes = 4 * Math.Ceiling(gigabytes / 4);
        return string.Create(CultureInfo.InvariantCulture, $"{gigabytes:0} GB");
    }
}
