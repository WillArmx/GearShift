using System;
using System.Net.Http;
using System.Reflection;
using System.Text.Json;
using System.Threading;
using System.Threading.Tasks;

namespace GearShift.Services;

public sealed record UpdateCheckResult(
    bool Success,
    bool HasUpdate,
    string CurrentVersion,
    string LatestVersion,
    string ReleaseUrl,
    string Message);

// Consulta manual a GitHub Releases (sin conexiones automáticas ni telemetría).
public static class UpdateCheckService
{
    private const string LatestReleaseApi = "https://api.github.com/repos/WillArmx/GearShift/releases/latest";
    private const string ReleasesPageUrl = "https://github.com/WillArmx/GearShift/releases";

    private static readonly HttpClient Http = new() { Timeout = TimeSpan.FromSeconds(8) };

    static UpdateCheckService()
    {
        Http.DefaultRequestHeaders.UserAgent.ParseAdd($"GearShift/{GetCurrentVersionString()}");
        Http.DefaultRequestHeaders.Accept.ParseAdd("application/vnd.github+json");
    }

    public static string GetCurrentVersionString()
    {
        var v = Assembly.GetExecutingAssembly().GetName().Version;
        return v is null ? "2.1.0" : $"{v.Major}.{v.Minor}.{Math.Max(0, v.Build)}";
    }

    public static async Task<UpdateCheckResult> CheckAsync(CancellationToken ct = default)
    {
        var currentStr = GetCurrentVersionString();
        try
        {
            using var resp = await Http.GetAsync(LatestReleaseApi, ct).ConfigureAwait(false);
            if (resp.StatusCode == System.Net.HttpStatusCode.NotFound)
            {
                return new UpdateCheckResult(true, false, currentStr, currentStr, ReleasesPageUrl,
                    LocalizationService.T("Update_NoReleases", "Aún no hay releases publicados en GitHub."));
            }

            resp.EnsureSuccessStatusCode();
            await using var stream = await resp.Content.ReadAsStreamAsync(ct).ConfigureAwait(false);
            using var doc = await JsonDocument.ParseAsync(stream, cancellationToken: ct).ConfigureAwait(false);

            var root = doc.RootElement;
            var tag = root.TryGetProperty("tag_name", out var tagEl) ? tagEl.GetString() ?? "" : "";
            var htmlUrl = root.TryGetProperty("html_url", out var urlEl) ? urlEl.GetString() ?? ReleasesPageUrl : ReleasesPageUrl;

            var latestClean = tag.Trim().TrimStart('v', 'V');
            if (!Version.TryParse(latestClean, out var latestVer) || !Version.TryParse(currentStr, out var currentVer))
            {
                return new UpdateCheckResult(true, false, currentStr, latestClean, htmlUrl,
                    string.Format(LocalizationService.T("Update_LatestFound", "Última versión publicada: {0}."), tag));
            }

            var hasUpdate = Normalize(latestVer) > Normalize(currentVer);
            var msg = hasUpdate
                ? string.Format(LocalizationService.T("Update_Available", "Nueva versión disponible: {0} (tienes {1})."), latestClean, currentStr)
                : string.Format(LocalizationService.T("Update_UpToDate", "Ya tienes la última versión ({0})."), currentStr);

            return new UpdateCheckResult(true, hasUpdate, currentStr, latestClean, htmlUrl, msg);
        }
        catch (Exception ex)
        {
            return new UpdateCheckResult(false, false, currentStr, currentStr, ReleasesPageUrl,
                string.Format(LocalizationService.T("Update_Error", "No se pudo comprobar actualizaciones: {0}"), ex.Message));
        }
    }

    private static Version Normalize(Version v)
        => new(Math.Max(0, v.Major), Math.Max(0, v.Minor), Math.Max(0, v.Build), 0);
}
