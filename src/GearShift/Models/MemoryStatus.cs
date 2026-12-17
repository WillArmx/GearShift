using System.Collections.Generic;
using System.ComponentModel;
using GearShift.Services;

namespace GearShift.Models;

public sealed record MemoryStatus(long TotalMb, long AvailableMb, long UsedMb, double UsedPercent)
{
    public static MemoryStatus Empty { get; } = new(0, 0, 0, 0);
}

public sealed record CleanResult(int Items, long Bytes, string Details, bool Skipped = false)
{
    public string SizeText => FormatBytes(Bytes);

    public static string FormatBytes(long bytes)
        => bytes >= 1024L * 1024 * 1024
            ? $"{bytes / (1024.0 * 1024 * 1024):0.00} GB"
            : $"{bytes / (1024.0 * 1024):0.0} MB";
}

public sealed class CleanCategory : INotifyPropertyChanged
{
    private readonly string _nameSource;
    private readonly string _noteSource;

    public CleanCategory(string name, long bytes, int items, string note = "")
    {
        _nameSource = name;
        _noteSource = note;
        Bytes = bytes;
        Items = items;
    }

    public long Bytes { get; }
    public int Items { get; }
    public string Name => LocalizationService.Tr(_nameSource);
    public string Note => LocalizationService.Tr(_noteSource);
    public string SizeText => CleanResult.FormatBytes(Bytes);

    public void RefreshLocalization()
    {
        PropertyChanged?.Invoke(this, new PropertyChangedEventArgs(nameof(Name)));
        PropertyChanged?.Invoke(this, new PropertyChangedEventArgs(nameof(Note)));
    }

    public event PropertyChangedEventHandler? PropertyChanged;
}

public sealed record CleanScanResult(
    IReadOnlyList<CleanCategory> Categories,
    long TotalBytes,
    int TotalItems)
{
    public string TotalSizeText => CleanResult.FormatBytes(TotalBytes);
}
