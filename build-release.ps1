param(
    [string]$Configuration = "Release"
)

$ErrorActionPreference = "Stop"
Set-StrictMode -Version Latest

$root = Split-Path -Parent $MyInvocation.MyCommand.Path
$project = Join-Path $root "src/GearShift/GearShift.csproj"
$setupScript = Join-Path $root "src/GearShift/Setup/GearShift.iss"
$setupOutput = Join-Path $root "src/GearShift/Setup/Output"
$installedPublish = Join-Path $root "publish/win-x64"
$portablePublish = Join-Path $root "publish/portable-win-x64"

$versionMatch = Select-String -LiteralPath $project -Pattern '<Version>([^<]+)</Version>' | Select-Object -First 1
if (-not $versionMatch) { throw "No se encontró la versión en GearShift.csproj." }
$version = $versionMatch.Matches[0].Groups[1].Value.Trim()
$portableZip = Join-Path $root "publish/GearShift-Portable-$version.zip"
$setupFile = Join-Path $setupOutput "GearShift-Setup-$version.exe"

Write-Host "[1/5] Limpiando las publicaciones anteriores..." -ForegroundColor Cyan
foreach ($directory in @($installedPublish, $portablePublish)) {
    if (Test-Path -LiteralPath $directory) {
        Remove-Item -LiteralPath $directory -Recurse -Force
    }
}
if (Test-Path -LiteralPath $portableZip) {
    Remove-Item -LiteralPath $portableZip -Force
}
if (Test-Path -LiteralPath $setupOutput) {
    Get-ChildItem -LiteralPath $setupOutput -Filter "GearShift-Setup-*.exe" -File |
        Remove-Item -Force
}

Write-Host "[2/5] Publicando la entrega instalada..." -ForegroundColor Cyan
& dotnet restore $project -r win-x64
if ($LASTEXITCODE -ne 0) { throw "dotnet restore falló." }
& dotnet publish $project -c $Configuration -r win-x64 --self-contained true --no-restore -o $installedPublish
if ($LASTEXITCODE -ne 0) { throw "dotnet publish falló." }

# La carpeta consumida por Inno Setup es únicamente la instalada. Los marcadores de modo
# se añaden después, en la copia portátil, para que el instalador nunca los herede.
foreach ($marker in @(".portable", ".installed")) {
    $markerPath = Join-Path $installedPublish $marker
    if (Test-Path -LiteralPath $markerPath) {
        Remove-Item -LiteralPath $markerPath -Force
    }
}

Write-Host "[3/5] Preparando la entrega portátil aislada..." -ForegroundColor Cyan
New-Item -ItemType Directory -Path $portablePublish -Force | Out-Null
Get-ChildItem -LiteralPath $installedPublish -Force |
    Copy-Item -Destination $portablePublish -Recurse -Force
New-Item -ItemType File -Path (Join-Path $portablePublish ".portable") -Force | Out-Null

Add-Type -AssemblyName System.IO.Compression.FileSystem
[System.IO.Compression.ZipFile]::CreateFromDirectory(
    $portablePublish,
    $portableZip,
    [System.IO.Compression.CompressionLevel]::Optimal,
    $false)

Write-Host "[4/5] Compilando el instalador..." -ForegroundColor Cyan
$isccCandidates = @(
    (Join-Path $env:LOCALAPPDATA "Programs/Inno Setup 7/ISCC.exe"),
    (Join-Path $env:LOCALAPPDATA "Programs/Inno Setup 6/ISCC.exe")
)
$iscc = $isccCandidates | Where-Object { Test-Path -LiteralPath $_ } | Select-Object -First 1
if (-not $iscc) {
    throw "No se encontró ISCC.exe. Instala Inno Setup 6 o posterior."
}
& $iscc "/DMyAppVersion=$version" $setupScript
if ($LASTEXITCODE -ne 0) { throw "Inno Setup falló al compilar el instalador." }
if (-not (Test-Path -LiteralPath $setupFile)) {
    throw "Inno Setup terminó, pero no se encontró $setupFile."
}

Write-Host "[5/5] Verificando el aislamiento de las dos entregas..." -ForegroundColor Cyan
if (Test-Path -LiteralPath (Join-Path $installedPublish ".portable")) {
    throw "La publicación instalada contiene .portable."
}
if (Test-Path -LiteralPath (Join-Path $installedPublish ".installed")) {
    throw "La publicación instalada contiene un marcador .installed previo."
}
if (-not (Test-Path -LiteralPath (Join-Path $portablePublish ".portable"))) {
    throw "La publicación portable no contiene .portable."
}

$zip = [System.IO.Compression.ZipFile]::OpenRead($portableZip)
try {
    if (-not ($zip.Entries | Where-Object { $_.FullName -eq ".portable" })) {
        throw "El ZIP portable no contiene .portable."
    }
}
finally {
    $zip.Dispose()
}

Write-Host "Listo." -ForegroundColor Green
Write-Host "Instalador: src/GearShift/Setup/Output/GearShift-Setup-$version.exe"
Write-Host "Portátil:   publish/GearShift-Portable-$version.zip"
