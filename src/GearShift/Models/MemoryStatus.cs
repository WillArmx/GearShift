using System.Collections.Generic;

namespace GearShift.Models;

public sealed record MemoryStatus(long TotalMb, long AvailableMb, long UsedMb, double UsedPercent)
{
    public static MemoryStatus Empty { get; } = new(0, 0, 0, 0);
}

public sealed record CleanResult(int Items, long Bytes, string Details)
{
    public string SizeText => FormatBytes(Bytes);

    public static string FormatBytes(long bytes)
        => bytes >= 1024L * 1024 * 1024
            ? $"{bytes / (1024.0 * 1024 * 1024):0.00} GB"
            : $"{bytes / (1024.0 * 1024):0.0} MB";
}

public sealed record CleanCategory(string Name, long Bytes, int Items, string Note = "")
{
    public string SizeText => CleanResult.FormatBytes(Bytes);
}

public sealed record CleanScanResult(
    IReadOnlyList<CleanCategory> Categories,
    long TotalBytes,
    int TotalItems)
{
    public string TotalSizeText => CleanResult.FormatBytes(TotalBytes);
}
