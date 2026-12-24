<#
.SYNOPSIS
    Actualiza la versión de GearShift (Major.Minor.Revision) en el proyecto, el instalador y los readmes.

.DESCRIPTION
    Uso:
        .\bump-version.ps1 2.6.1            # fija una versión explícita
        .\bump-version.ps1 -Part Revision  # sube Major, Minor o Revision desde la versión actual

    Archivos que actualiza (conservando su codificación UTF-8 con BOM y saltos de línea LF):
        - src/GearShift/GearShift.csproj  (<Version>, <AssemblyVersion>, <FileVersion>)
        - src/GearShift/Setup/GearShift.iss (#define MyAppVersion)
        - README.md, readme.txt, readme.en.txt (primera línea)

    La versión en tiempo de ejecución se lee del ensamblado (AppVersionInfo), así que no hay
    literales de versión en el código C# que mantener.
#>
[CmdletBinding(DefaultParameterSetName = "Explicit")]
param(
    [Parameter(ParameterSetName = "Explicit", Position = 0, Mandatory = $true)]
    [string]$Version,

    [Parameter(ParameterSetName = "Part", Mandatory = $true)]
    [ValidateSet("Major", "Minor", "Revision")]
    [string]$Part
)

$ErrorActionPreference = "Stop"
Set-StrictMode -Version Latest

$root = Split-Path -Parent $MyInvocation.MyCommand.Path
$projectPath = Join-Path $root "src/GearShift/GearShift.csproj"
$setupPath = Join-Path $root "src/GearShift/Setup/GearShift.iss"
$readmePath = Join-Path $root "README.md"
$readmeEsPath = Join-Path $root "readme.txt"
$readmeEnPath = Join-Path $root "readme.en.txt"

$targets = @($projectPath, $setupPath, $readmePath, $readmeEsPath, $readmeEnPath)
foreach ($path in $targets) {
    if (-not (Test-Path -LiteralPath $path -PathType Leaf)) {
        throw "No se encontró el archivo esperado: $path"
    }
}

$utf8NoBom = New-Object System.Text.UTF8Encoding($false)
$utf8Bom = New-Object System.Text.UTF8Encoding($true)

function Read-Source([string]$Path) {
    return [System.IO.File]::ReadAllText($Path, $utf8NoBom)
}

function Get-CurrentVersion([string]$ProjectText) {
    $match = [regex]::Match($ProjectText, '<Version>\s*(\d+\.\d+\.\d+)\s*</Version>')
    if (-not $match.Success) {
        throw "No se encontró <Version>Major.Minor.Revision</Version> en src/GearShift/GearShift.csproj."
    }
    return $match.Groups[1].Value
}

$projectText = Read-Source $projectPath
$current = Get-CurrentVersion $projectText

if ($PSCmdlet.ParameterSetName -eq "Explicit") {
    $clean = $Version.Trim()
    if ($clean.StartsWith("v", [System.StringComparison]::OrdinalIgnoreCase)) {
        $clean = $clean.Substring(1)
    }
    if ($clean -notmatch '^\d+\.\d+\.\d+$') {
        throw "La versión debe tener el formato Major.Minor.Revision (solo números, p. ej. 2.6.1). Recibido: '$Version'."
    }
    $targetVersion = $clean
}
else {
    $parts = $current.Split('.')
    $major = [int]$parts[0]
    $minor = [int]$parts[1]
    $revision = [int]$parts[2]
    switch ($Part) {
        "Major" { $major++; $minor = 0; $revision = 0 }
        "Minor" { $minor++; $revision = 0 }
        "Revision" { $revision++ }
    }
    $targetVersion = "$major.$minor.$revision"
}

if ($targetVersion -eq $current) {
    throw "La versión ya es $current. Indica una versión distinta."
}

$targetFileVersion = "$targetVersion.0"

function Replace-Once([string]$Text, [string]$Pattern, [string]$Replacement, [string]$Label) {
    $found = [regex]::Matches($Text, $Pattern)
    if ($found.Count -ne 1) {
        throw "Se esperaba exactamente una coincidencia para $Label, pero hay $($found.Count)."
    }
    return [regex]::Replace($Text, $Pattern, $Replacement)
}

# 1) Proyecto: versión visible, de ensamblado y de archivo.
$newProject = Replace-Once $projectText '<Version>\s*\d+\.\d+\.\d+\s*</Version>' "<Version>$targetVersion</Version>" "csproj <Version>"
$newProject = Replace-Once $newProject '<AssemblyVersion>\s*\d+\.\d+\.\d+\.\d+\s*</AssemblyVersion>' "<AssemblyVersion>$targetFileVersion</AssemblyVersion>" "csproj <AssemblyVersion>"
$newProject = Replace-Once $newProject '<FileVersion>\s*\d+\.\d+\.\d+\.\d+\s*</FileVersion>' "<FileVersion>$targetFileVersion</FileVersion>" "csproj <FileVersion>"

# 2) Instalador Inno Setup.
$setupText = Read-Source $setupPath
$newSetup = Replace-Once $setupText '#define\s+MyAppVersion\s+"\d+\.\d+\.\d+"' "#define MyAppVersion `"$targetVersion`"" "GearShift.iss #define MyAppVersion"

# 3) Documentación: primera línea de cada archivo.
$readmeText = Read-Source $readmePath
$newReadme = Replace-Once $readmeText '\A# GearShift \d+\.\d+\.\d+' "# GearShift $targetVersion" "README.md"

$readmeEsText = Read-Source $readmeEsPath
$newReadmeEs = Replace-Once $readmeEsText '\AGearShift \d+\.\d+\.\d+' "GearShift $targetVersion" "readme.txt"

$readmeEnText = Read-Source $readmeEnPath
$newReadmeEn = Replace-Once $readmeEnText '\AGearShift \d+\.\d+\.\d+' "GearShift $targetVersion" "readme.en.txt"

# Todas las sustituciones se validaron antes de escribir nada.
$outputs = @(
    @{ Path = $projectPath; Text = $newProject },
    @{ Path = $setupPath; Text = $newSetup },
    @{ Path = $readmePath; Text = $newReadme },
    @{ Path = $readmeEsPath; Text = $newReadmeEs },
    @{ Path = $readmeEnPath; Text = $newReadmeEn }
)
foreach ($output in $outputs) {
    [System.IO.File]::WriteAllText($output.Path, $output.Text, $utf8Bom)
}

Write-Host "GearShift $current -> $targetVersion" -ForegroundColor Green
Write-Host "  src/GearShift/GearShift.csproj  (<Version> ${targetVersion}; <AssemblyVersion> y <FileVersion> ${targetFileVersion})"
Write-Host "  src/GearShift/Setup/GearShift.iss  (MyAppVersion `"$targetVersion`")"
Write-Host "  README.md, readme.txt, readme.en.txt"
Write-Host "Siguiente paso: .\build-release.ps1 (compila, publica y genera el instalador y el ZIP portable)." -ForegroundColor Cyan
