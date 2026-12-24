using System;
using System.Collections.Generic;
using System.Linq;
using System.Runtime.InteropServices;
using Microsoft.Win32;
using L = GearShift.Services.LocalizationService;

namespace GearShift.Services;

// Efectos visuales de Windows: perfil "Personalizar" que conserva el aspecto de Windows 11
// y solo quita lo que no se nota (desplazamiento suave de listas, animación interna de
// controles, animaciones de la barra de tareas y guardado de miniaturas). No toca Peek,
// las miniaturas, la animación de minimizar ni la transparencia.
// Bits de UserPreferencesMask en Win11: menús=b0/0x02, combo=b0/0x04, scroll=b0/0x08,
// fade=b1/0x02+0x04, tooltips=b1/0x08+0x10, sombra puntero=b1/0x20, sombras ventanas=b2/0x04, animar=b4/0x02.
public static class VisualEffectsService
{
    public const string TweakId = "perf.visual_effects";

    private const string DesktopKey = @"Control Panel\Desktop";
    private const string WindowMetricsKey = @"Control Panel\Desktop\WindowMetrics";
    private const string ExplorerAdvancedKey = @"Software\Microsoft\Windows\CurrentVersion\Explorer\Advanced";
    private const string DwmKey = @"Software\Microsoft\Windows\DWM";
    private const string VisualFxKey = @"Software\Microsoft\Windows\CurrentVersion\Explorer\VisualEffects";
    private const string MaskValueName = "UserPreferencesMask";

    /// <summary>Efectos que el perfil mantiene activos para conservar el aspecto de Windows.</summary>
    public static IReadOnlyList<string> KeptEffects { get; } = new[]
    {
        "sombras de ventanas y del puntero",
        "menús, cuadros combinados y tooltips animados",
        "contenido al arrastrar y selección translúcida",
        "suavizado de fuentes y sombras de etiquetas"
    };

    /// <summary>Valores de Registro que forman parte del perfil, con su estado objetivo.</summary>
    public sealed record RegistryTarget(string SubKey, string Name, object Value, RegistryValueKind Kind);

    /// <summary>
    /// Windows mantiene el estado real de cada casilla en estos valores; la máscara solo
    /// guarda las animaciones heredadas del escritorio.
    /// </summary>
    public static IReadOnlyList<RegistryTarget> Targets { get; } = new List<RegistryTarget>
    {
        // Animaciones de la barra de tareas y caché de miniaturas: apenas se notan.
        new(ExplorerAdvancedKey, "TaskbarAnimations", 0, RegistryValueKind.DWord),
        new(DwmKey, "AlwaysHibernateThumbnails", 0, RegistryValueKind.DWord),

        // Efectos que definen el aspecto y se conservan.
        new(DesktopKey, "DragFullWindows", "1", RegistryValueKind.String),
        new(ExplorerAdvancedKey, "ListviewAlphaSelect", 1, RegistryValueKind.DWord),
        new(ExplorerAdvancedKey, "ListviewShadow", 1, RegistryValueKind.DWord),
        new(DesktopKey, "FontSmoothing", "2", RegistryValueKind.String),
        new(DesktopKey, "FontSmoothingType", 2, RegistryValueKind.DWord),

        // Sin este valor Windows vuelve a "Mejor rendimiento" al iniciar sesión y reescribe
        // las casillas: es la causa habitual de que los ajustes no se mantengan.
        new(VisualFxKey, "VisualFXSetting", 3, RegistryValueKind.DWord)
    };

    /// <summary>Valores de Registro que guarda el respaldo (los 8 anteriores y la máscara).</summary>
    public const int BackedUpValueCount = 9;

    private readonly record struct MaskBit(int ByteIndex, byte Flag, uint SpiAction);

    /// <summary>Máscara predeterminada de Windows 10/11: punto de partida si el valor no existe.</summary>
    private static readonly byte[] DefaultMask = { 0x9E, 0x3E, 0x07, 0x80, 0x12, 0x00, 0x00, 0x00 };

    /// <summary>Efectos que se desactivan por ser casi imperceptibles y costar fluidez.</summary>
    private static readonly MaskBit[] DisabledBits =
    {
        new(0, 0x08, 0x1007), // Desplazamiento suave de los cuadros de lista
        new(4, 0x02, 0x1043)  // Animar los controles dentro de las ventanas
    };

    /// <summary>Efectos que definen el aspecto de Windows y se dejan activos.</summary>
    private static readonly MaskBit[] EnabledBits =
    {
        new(0, 0x02, 0x1003), // Atenuar o deslizar los menús
        new(0, 0x04, 0x1005), // Deslizar los cuadros combinados
        new(1, 0x02, 0x1013), // Atenuar los menús al mostrarse
        new(1, 0x04, 0x1015), // Atenuar los elementos después de hacer clic
        new(1, 0x08, 0x1017), // Animar la información sobre herramientas
        new(1, 0x10, 0x1019), // Atenuar la información sobre herramientas
        new(1, 0x20, 0x101B), // Sombra bajo el puntero del mouse
        new(2, 0x04, 0x1025)  // Sombras bajo las ventanas
    };

    /// <summary>Máscara objetivo: fija solo los bits gestionados y respeta el resto de preferencias.</summary>
    public static byte[] BuildTargetMask(byte[]? current)
    {
        // La máscara histórica mide 8 bytes; se respeta un tamaño mayor si ya existía.
        var source = current is { Length: > 0 } ? current : DefaultMask;
        var size = Math.Max(8, source.Length);
        var mask = new byte[size];
        Array.Copy(source, mask, Math.Min(source.Length, size));

        foreach (var bit in EnabledBits) mask[bit.ByteIndex] |= bit.Flag;
        foreach (var bit in DisabledBits) mask[bit.ByteIndex] &= (byte)~bit.Flag;
        return mask;
    }

    /// <summary>True si la máscara tiene los bits de este perfil en su estado objetivo.</summary>
    public static bool IsMaskOnTarget(byte[]? mask)
    {
        foreach (var bit in DisabledBits)
        {
            if (GetFlag(mask, bit)) return false;
        }
        foreach (var bit in EnabledBits)
        {
            if (!GetFlag(mask, bit)) return false;
        }
        return true;
    }

    /// <summary>Estado real del perfil: null si el Registro no se pudo leer.</summary>
    public static bool? Detect()
    {
        try
        {
            foreach (var target in Targets)
            {
                if (!RegistryHelper.TryGetValue(RegistryHive.CurrentUser, "64", target.SubKey, target.Name, out var actual))
                    return null;

                // Un valor ausente significa "predeterminado de Windows", nunca el perfil aplicado.
                if (actual is null || !Matches(actual, target)) return false;
            }

            if (!RegistryHelper.TryGetValue(RegistryHive.CurrentUser, "64", DesktopKey, MaskValueName, out var raw))
                return null;

            if (raw is not byte[] mask || mask.Length == 0) return false;
            return IsMaskOnTarget(mask);
        }
        catch
        {
            return null;
        }
    }

    /// <summary>Guarda el respaldo, escribe el perfil y aplica el cambio en la sesión actual.</summary>
    public static (bool ok, string message) Apply(BackupService backup)
    {
        foreach (var target in Targets)
        {
            if (!backup.BackupRegistryValue(TweakId, RegistryHive.CurrentUser, "64", target.SubKey, target.Name))
                return (false, L.Tr("No se pudo guardar el respaldo. No se aplicaron cambios."));
        }

        if (!backup.BackupRegistryValue(TweakId, RegistryHive.CurrentUser, "64", DesktopKey, MaskValueName))
            return (false, L.Tr("No se pudo guardar el respaldo de la máscara de efectos. No se aplicaron cambios."));

        // Se lee la máscara después del respaldo para partir del estado real del usuario.
        RegistryHelper.TryGetValue(RegistryHive.CurrentUser, "64", DesktopKey, MaskValueName, out var currentMask);
        var targetMask = BuildTargetMask(currentMask as byte[]);

        if (!RegistryHelper.SetValue(RegistryHive.CurrentUser, "64", DesktopKey, MaskValueName,
                targetMask, RegistryValueKind.Binary))
            return Rollback(backup, L.Tr("No se pudo escribir la máscara de efectos visuales."));

        foreach (var target in Targets)
        {
            if (!RegistryHelper.SetValue(RegistryHive.CurrentUser, "64", target.SubKey, target.Name,
                    target.Value, target.Kind))
                return Rollback(backup, L.Tr("No se pudo escribir el valor {0}.", target.Name));
        }

        ApplyToCurrentSession();
        EnsureMask(targetMask);

        var kept = string.Join("; ", KeptEffects.Select(L.Tr));
        return (true, L.Tr("Efectos visuales aplicados conservando el aspecto. Se mantiene: {0}. Solo se quitaron el desplazamiento suave, la animación interna de controles, las animaciones de la barra de tareas y el guardado de miniaturas; el perfil queda como Personalizar.", kept));
    }

    private static (bool ok, string message) Rollback(BackupService backup, string message)
    {
        var restored = backup.RestoreRegistryForTweak(TweakId);
        return (false, restored
            ? message + " " + L.Tr("Se recuperó la configuración anterior.")
            : message + " " + L.Tr("No se pudo recuperar la configuración anterior."));
    }

    /// <summary>
    /// SystemParametersInfo puede reescribir la máscara al aplicar los efectos en caliente; se
    /// corrige para que el valor persistido coincida exactamente con el perfil.
    /// </summary>
    private static void EnsureMask(byte[] targetMask)
    {
        try
        {
            if (!RegistryHelper.TryGetValue(RegistryHive.CurrentUser, "64", DesktopKey, MaskValueName, out var raw)
                || raw is not byte[] current
                || current.Length != targetMask.Length
                || !current.AsSpan().SequenceEqual(targetMask))
            {
                RegistryHelper.SetValue(RegistryHive.CurrentUser, "64", DesktopKey, MaskValueName,
                    targetMask, RegistryValueKind.Binary);
            }
        }
        catch
        {
            // El valor persistido ya se escribió; esta comprobación solo corrige derivas.
        }
    }

    private static bool GetFlag(byte[]? mask, MaskBit bit)
        => mask is not null && bit.ByteIndex < mask.Length && (mask[bit.ByteIndex] & bit.Flag) != 0;

    private static bool Matches(object actual, RegistryTarget target) => target.Value switch
    {
        int number => actual switch
        {
            int value => value == number,
            uint value => value == (uint)number,
            long value => value == number,
            string text => int.TryParse(text, out var parsed) && parsed == number,
            _ => false
        },
        string text => actual is string actualText && string.Equals(actualText, text, StringComparison.OrdinalIgnoreCase),
        _ => false
    };

    // ---------- Aplicación en la sesión actual ----------

    private const uint SpifSendChange = 0x02;

    [DllImport("user32.dll", SetLastError = true)]
    private static extern bool SystemParametersInfo(uint uiAction, uint uiParam, ref uint pvParam, uint fWinIni);

    [DllImport("user32.dll", SetLastError = true)]
    private static extern bool SystemParametersInfo(uint uiAction, uint uiParam, IntPtr pvParam, uint fWinIni);

    [StructLayout(LayoutKind.Sequential)]
    private struct AnimationInfo
    {
        public uint Size;
        public int MinimizeAnimate;
    }

    /// <summary>
    /// Windows cachea estas preferencias al iniciar sesión. Se vuelcan las que están ahora en
    /// el Registro para que el cambio (aplicar o revertir) se note sin cerrar sesión.
    /// </summary>
    public static void ApplyToCurrentSession()
    {
        try
        {
            RegistryHelper.TryGetValue(RegistryHive.CurrentUser, "64", DesktopKey, MaskValueName, out var raw);
            var mask = raw as byte[];

            // Primero se activan los efectos que definen el aspecto y al final se apagan los
            // que se quitan, para que ningún SPI global vuelva a encenderlos.
            foreach (var bit in EnabledBits)
                SetFlagSpi(bit.SpiAction, GetFlag(mask, bit) ? 1u : 0u);
            foreach (var bit in DisabledBits)
                SetFlagSpi(bit.SpiAction, GetFlag(mask, bit) ? 1u : 0u);

            SetFlagSpi(0x0025, ReadFlag(DesktopKey, "DragFullWindows", true) ? 1u : 0u); // SPI_SETDRAGFULLWINDOWS
            SetFlagSpi(0x004B, ReadFlag(DesktopKey, "FontSmoothing", true) ? 1u : 0u);   // SPI_SETFONTSMOOTHING
            SetFontSmoothingType((uint)Math.Clamp(ReadNumber(DesktopKey, "FontSmoothingType", 2), 0, 2)); // SPI_SETFONTSMOOTHINGTYPE
            SetMinimizeAnimation(ReadFlag(WindowMetricsKey, "MinAnimate", true) ? 1 : 0);
        }
        catch
        {
            // Un fallo de user32 no debe invalidar el ajuste: se aplicará al iniciar sesión.
        }
    }

    private static void SetFlagSpi(uint action, uint value)
        => SystemParametersInfo(action, value, IntPtr.Zero, SpifSendChange);

    private static void SetFontSmoothingType(uint type)
    {
        var value = type;
        SystemParametersInfo(0x200B, 0, ref value, SpifSendChange);
    }

    private static void SetMinimizeAnimation(int enabled)
    {
        var info = new AnimationInfo { Size = (uint)Marshal.SizeOf<AnimationInfo>(), MinimizeAnimate = enabled };
        var buffer = Marshal.AllocHGlobal((int)info.Size);
        try
        {
            Marshal.StructureToPtr(info, buffer, false);
            SystemParametersInfo(0x0049, 0, buffer, SpifSendChange); // SPI_SETANIMATION
        }
        finally
        {
            Marshal.FreeHGlobal(buffer);
        }
    }

    /// <summary>Lee un valor "0"/"1" del Registro; un valor ausente usa el predeterminado indicado.</summary>
    private static bool ReadFlag(string subKey, string name, bool fallback)
    {
        if (!RegistryHelper.TryGetValue(RegistryHive.CurrentUser, "64", subKey, name, out var value) || value is null)
            return fallback;

        return value switch
        {
            int number => number != 0,
            string text => !string.Equals(text, "0", StringComparison.OrdinalIgnoreCase),
            _ => fallback
        };
    }

    private static int ReadNumber(string subKey, string name, int fallback)
    {
        if (!RegistryHelper.TryGetValue(RegistryHive.CurrentUser, "64", subKey, name, out var value) || value is null)
            return fallback;

        return value switch
        {
            int number => number,
            string text => int.TryParse(text, out var parsed) ? parsed : fallback,
            _ => fallback
        };
    }
}
