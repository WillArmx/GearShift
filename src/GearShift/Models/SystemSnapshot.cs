using GearShift.Services;

namespace GearShift.Models;

public sealed class SystemSnapshot
{
    private readonly string _productName = "Desconocido";
    private readonly string _cpu = "Desconocido";
    private readonly string _ram = "Desconocido";
    private readonly string _gpu = "Desconocido";

    public string ProductName { get => LocalizationService.Tr(_productName); init => _productName = value ?? ""; }
    public string DisplayVersion { get; init; } = "";
    public string Build { get; init; } = "";
    public bool IsWindows11 { get; init; }
    public bool IsWindows10 { get; init; }

    /// <summary>Número de build de Windows, por ejemplo 26100.</summary>
    public int BuildNumber { get; init; }

    /// <summary>Windows 11 es el objetivo principal; Windows 10 recibe soporte secundario.</summary>
    public string SupportNote => IsWindows11 ? LocalizationService.Tr("Principal")
        : IsWindows10 ? LocalizationService.Tr("Secundaria")
        : LocalizationService.Tr("No compatible");
    public bool IsSupported { get; init; }
    public string Cpu { get => LocalizationService.Tr(_cpu); init => _cpu = value ?? ""; }
    public string Ram { get => LocalizationService.Tr(_ram); init => _ram = value ?? ""; }
    public string Gpu { get => LocalizationService.Tr(_gpu); init => _gpu = value ?? ""; }
    public bool IsAdministrator { get; init; }
    public bool IsLaptop { get; init; }

    public string DeviceType => IsLaptop ? LocalizationService.Tr("Portátil") : LocalizationService.Tr("Escritorio");

    public string Summary => $"{ProductName} ({DisplayVersion}, build {Build})";
}
