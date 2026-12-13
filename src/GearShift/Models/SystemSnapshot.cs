namespace GearShift.Models;

public sealed class SystemSnapshot
{
    public string ProductName { get; init; } = "Desconocido";
    public string DisplayVersion { get; init; } = "";
    public string Build { get; init; } = "";
    public bool IsWindows11 { get; init; }
    public bool IsWindows10 { get; init; }

    /// <summary>Número de build de Windows, por ejemplo 26100.</summary>
    public int BuildNumber { get; init; }

    /// <summary>Windows 11 es el objetivo principal; Windows 10 recibe soporte secundario.</summary>
    public string SupportNote => IsWindows11 ? "Principal" : IsWindows10 ? "Secundaria" : "No compatible";
    public bool IsSupported { get; init; }
    public string Cpu { get; init; } = "Desconocido";
    public string Ram { get; init; } = "Desconocido";
    public string Gpu { get; init; } = "Desconocido";
    public bool IsAdministrator { get; init; }
    public bool IsLaptop { get; init; }

    public string DeviceType => IsLaptop ? "Portátil" : "Escritorio";

    public string Summary => $"{ProductName} ({DisplayVersion}, build {Build})";
}
