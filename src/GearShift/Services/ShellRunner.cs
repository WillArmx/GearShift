using System;
using System.Diagnostics;
using System.Text;
using System.Threading.Tasks;
using L = GearShift.Services.LocalizationService;

namespace GearShift.Services;

/// <summary>Ejecuta comandos del sistema y recoge toda su salida.</summary>
public static class ShellRunner
{
    public static (bool ok, string msg, string stdout) Run(string file, string args, int timeoutMs = 60000)
    {
        try
        {
            var startInfo = new ProcessStartInfo
            {
                FileName = file,
                Arguments = args,
                UseShellExecute = false,
                RedirectStandardOutput = true,
                RedirectStandardError = true,
                CreateNoWindow = true
            };

            using var process = Process.Start(startInfo);
            if (process is null) return (false, L.Tr("No se pudo iniciar el proceso."), "");

            var stdoutTask = process.StandardOutput.ReadToEndAsync();
            var stderrTask = process.StandardError.ReadToEndAsync();

            if (!process.WaitForExit(timeoutMs))
            {
                try { process.Kill(true); } catch { }
                process.WaitForExit();
                Task.WaitAll(stdoutTask, stderrTask);
                return (false, L.Tr("El proceso superó el límite de {0} segundos.", timeoutMs / 1000), stdoutTask.Result);
            }

            Task.WaitAll(stdoutTask, stderrTask);
            var stdout = stdoutTask.Result;
            var stderr = stderrTask.Result;
            var ok = process.ExitCode == 0;
            var message = string.IsNullOrWhiteSpace(stderr) ? stdout.Trim() : stderr.Trim();
            return (ok, message, stdout);
        }
        catch (Exception ex)
        {
            return (false, ex.Message, "");
        }
    }

    public static (bool ok, string msg, string stdout) PowerShell(string script, int timeoutMs = 60000)
    {
        var encoded = Convert.ToBase64String(Encoding.Unicode.GetBytes("$ErrorActionPreference = 'Stop';\n" + script));
        return Run("powershell.exe", "-NoProfile -NonInteractive -EncodedCommand " + encoded, timeoutMs);
    }
}
