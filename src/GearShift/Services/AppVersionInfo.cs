using System;
using System.Reflection;

namespace GearShift.Services;

/// <summary>Versión única de la aplicación, leída de los metadatos de GearShift.csproj.</summary>
public static class AppVersionInfo
{
    public static Version Current { get; } =
        typeof(AppVersionInfo).Assembly.GetName().Version ?? new Version(0, 0, 0, 0);

    /// <summary>Formato Major.Minor.Revision, p. ej. «2.6.1».</summary>
    public static string CurrentString { get; } =
        $"{Current.Major}.{Current.Minor}.{Math.Max(0, Current.Build)}";
}
