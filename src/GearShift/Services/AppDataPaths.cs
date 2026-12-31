using System;
using System.IO;
using System.Security.AccessControl;
using System.Security.Principal;

namespace GearShift.Services;

// Rutas de datos: en portátil junto al exe; en instalado en %AppData%/%ProgramData%\GearShift.
// Cada entrega usa su propia carpeta. No buscamos respaldos en la otra: al pasar de
// portátil a instalada no sabemos dónde estaba antes y podríamos restaurar cosas de otro equipo.
public static class AppDataPaths
{
    public const string FolderName = "GearShift";

    public static string UserDirectory => AppMode.IsPortable
        ? AppMode.ExeDirectory
        : Path.Combine(Environment.GetFolderPath(Environment.SpecialFolder.ApplicationData), FolderName);

    public static string SharedDirectory => AppMode.IsPortable
        ? AppMode.ExeDirectory
        : Path.Combine(Environment.GetFolderPath(Environment.SpecialFolder.CommonApplicationData), FolderName);

    /// <summary>
    /// Los respaldos de %ProgramData%\GearShift se restauran como administrador: solo los
    /// administradores y el sistema pueden escribir ahí. Sin esto, cualquier usuario puede crear
    /// archivos en la carpeta. La portátil no se toca: la carpeta es del usuario.
    /// Devuelve false si la carpeta es ajena (un enlace, o permisos que rechazan al administrador) y
    /// no se pudo apartar: no se debe usar.
    /// </summary>
    public static bool SecureSharedDirectory()
    {
        // Sin elevar (compilaciones de desarrollo) no se pueden cambiar estos permisos.
        if (AppMode.IsPortable || !Environment.IsPrivilegedProcess) return true;
        try
        {
            var admins = new SecurityIdentifier(WellKnownSidType.BuiltinAdministratorsSid, null);
            var security = new DirectorySecurity();
            security.SetOwner(admins);
            security.SetAccessRuleProtection(isProtected: true, preserveInheritance: false);
            void Allow(IdentityReference who, FileSystemRights rights) => security.AddAccessRule(new FileSystemAccessRule(
                who, rights, InheritanceFlags.ContainerInherit | InheritanceFlags.ObjectInherit,
                PropagationFlags.None, AccessControlType.Allow));
            Allow(admins, FileSystemRights.FullControl);
            Allow(new SecurityIdentifier(WellKnownSidType.LocalSystemSid, null), FileSystemRights.FullControl);
            Allow(new SecurityIdentifier(WellKnownSidType.BuiltinUsersSid, null), FileSystemRights.ReadAndExecute);

            var directory = new DirectoryInfo(SharedDirectory);
            // Un enlace llevaría los respaldos a una carpeta que puede controlar otro usuario, y
            // asegurarlo cambiaría los permisos de la carpeta de destino.
            if (directory.Exists && (directory.Attributes.HasFlag(FileAttributes.ReparsePoint)
                || !TrySecureRoot(directory, security, admins)))
            {
                if (!Quarantine(directory)) return false;
                directory = new DirectoryInfo(SharedDirectory);
            }
            if (!directory.Exists) { directory.Create(security); return true; }
            SecureEntries(directory, admins);
        }
        catch (Exception ex)
        {
            EngineLog.Write("[DATOS] No se pudieron proteger los permisos de la carpeta de respaldos: " + ex.Message);
        }
        return true;
    }

    private static bool TrySecureRoot(DirectoryInfo directory, DirectorySecurity security, SecurityIdentifier admins)
    {
        try
        {
            var current = directory.GetAccessControl();
            if (!current.AreAccessRulesProtected || !admins.Equals(current.GetOwner(typeof(SecurityIdentifier))))
                directory.SetAccessControl(security);
            return true;
        }
        catch (Exception ex) when (ex is UnauthorizedAccessException or PrivilegeNotHeldException) { return false; }
    }

    private const string QuarantineSuffix = ".no-confiable";

    /// <summary>
    /// Quien creó un archivo antes sigue siendo su dueño y podría cambiarle los permisos: lo que
    /// hubiera pasa a los administradores y solo hereda los de la carpeta. Se revisa en cada inicio
    /// y archivo por archivo; lo que no se deja asegurar se aparta para que nadie lo lea.
    /// </summary>
    private static void SecureEntries(DirectoryInfo directory, SecurityIdentifier admins)
    {
        foreach (var entry in directory.GetFileSystemInfos())
        {
            if (entry.Name.Contains(QuarantineSuffix, StringComparison.OrdinalIgnoreCase)) continue;
            try
            {
                if (entry.Attributes.HasFlag(FileAttributes.ReparsePoint)) { Quarantine(entry); continue; }

                FileSystemSecurity current = entry is DirectoryInfo folder
                    ? folder.GetAccessControl() : ((FileInfo)entry).GetAccessControl();
                var owner = current.GetOwner(typeof(SecurityIdentifier)) as SecurityIdentifier;
                var trusted = !current.AreAccessRulesProtected
                    && owner is not null && (owner.Equals(admins) || owner.IsWellKnown(WellKnownSidType.LocalSystemSid))
                    && current.GetAccessRules(includeExplicit: true, includeInherited: false, typeof(SecurityIdentifier)).Count == 0;
                if (!trusted)
                {
                    FileSystemSecurity inherited = entry is DirectoryInfo ? new DirectorySecurity() : new FileSecurity();
                    inherited.SetOwner(admins);
                    inherited.SetAccessRuleProtection(isProtected: false, preserveInheritance: false);
                    if (entry is DirectoryInfo target) target.SetAccessControl((DirectorySecurity)inherited);
                    else ((FileInfo)entry).SetAccessControl((FileSecurity)inherited);
                }
                if (entry is DirectoryInfo sub) SecureEntries(sub, admins);
            }
            catch (Exception ex) when (ex is UnauthorizedAccessException or PrivilegeNotHeldException)
            {
                Quarantine(entry);
            }
            catch (Exception ex)
            {
                EngineLog.Write($"[DATOS] No se pudieron revisar los permisos de {entry.Name}: {ex.Message}");
            }
        }
    }

    /// <summary>Cambia el nombre del enlace o archivo (no toca su destino): deja de usarse sin perderse.</summary>
    private static bool Quarantine(FileSystemInfo entry)
    {
        var name = entry.Name;
        var target = $"{entry.FullName}{QuarantineSuffix}-{DateTime.UtcNow:yyyyMMddHHmmss}";
        try
        {
            if (entry is DirectoryInfo) Directory.Move(entry.FullName, target);
            else File.Move(entry.FullName, target);
            EngineLog.Write($"[DATOS] {name} no es de confianza (enlace o permisos ajenos): se apartó como {Path.GetFileName(target)}.");
            return true;
        }
        catch (Exception ex)
        {
            // El registro vive en la misma carpeta: si es ella la que no se pudo apartar, no se usa.
            if (entry.FullName != SharedDirectory)
                EngineLog.Write($"[DATOS] {name} no es de confianza y no se pudo apartar: {ex.Message}");
            return false;
        }
    }

    public static string ResolveSharedFile(string fileName) => Path.Combine(SharedDirectory, fileName);
}
