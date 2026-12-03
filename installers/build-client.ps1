#requires -Version 5.1
<#
.SYNOPSIS
  Publishes the client agent + GUI, optionally brands the exe icon, compiles the
  Inno Setup installer and (optionally) packs the agent self-update payload.

.DESCRIPTION
  1. dotnet publish of the agent service (win-x64) into staging\client
  2. dotnet publish of the GUI into the same folder (shared Core.dll)
  3. optional: pack staging\client into agent-<version>.zip (self-update payload)
  4. Compiles installers\client\SoftwareDeployment.Client.iss with ISCC

.PARAMETER SelfContained
  Publish a self-contained build (bundles the .NET runtime, no prerequisite install).

.PARAMETER Configuration
  Build configuration (default: Release).

.PARAMETER IsccPath
  Expliziter Pfad zu ISCC.exe (Inno Setup Compiler). Hat Vorrang vor PATH und
  den Standard-Installationsverzeichnissen - nutzbar fuer portable Installationen
  oder abweichende Pfade.

.PARAMETER IconPath
  Kundenspezifische .ico, die als Anwendungssymbol in die Exen (Agent + GUI) und
  als Installer-Symbol gebrannt wird. Ohne Angabe bleibt das Standardsymbol.

.PARAMETER ProductName
  Kundenspezifischer Produktname (White-Label). Setzt den Fenstertitel der
  Agent-GUI und den Installer-/Uninstall-Namen. Ohne Angabe: "Software Deployment Agent".

.PARAMETER Publisher
  Kundenspezifischer Herausgeber fuer den Installer (Eigenschaften/Programme &
  Features). Ohne Angabe bleibt der Standardwert.

.PARAMETER Zip
  Erzeugt zusaetzlich die Agent-Update-Payload installers\client\Output\agent-<version>.zip
  (Inhalt von staging\client im Zip-Root) samt SHA-256 fuer den Upload im Web-Admin.
#>
param(
    [switch]$SelfContained,
    [string]$Configuration = "Release",
    [string]$IsccPath,
    [string]$IconPath,
    [string]$ProductName,
    [string]$Publisher,
    [switch]$Zip
)

$ErrorActionPreference = "Stop"
$root    = Split-Path -Parent $PSScriptRoot
$staging = Join-Path $root "staging\client"
$service = Join-Path $root "src\Client\SoftwareDeployment.Client.Service\SoftwareDeployment.Client.Service.csproj"
$gui     = Join-Path $root "src\Client\SoftwareDeployment.Client.Gui\SoftwareDeployment.Client.Gui.csproj"
$iss     = Join-Path $PSScriptRoot "client\SoftwareDeployment.Client.iss"

function Get-ProductVersion([string]$repoRoot) {
    [xml]$props = Get-Content (Join-Path $repoRoot "Directory.Build.props")
    $v = $props.Project.PropertyGroup.Version | Where-Object { $_ } | Select-Object -First 1
    if (-not $v) { throw "Version nicht in Directory.Build.props gefunden." }
    return [string]$v
}

# Optional customer icon: embed into the exes (ApplicationIcon) and the setup.
$iconArgs = @()
$setupIconDef = @()
if ($IconPath) {
    if (-not (Test-Path $IconPath)) { throw "Icon-Datei nicht gefunden: $IconPath" }
    $iconFull = (Resolve-Path $IconPath).Path
    if ([System.IO.Path]::GetExtension($iconFull).ToLowerInvariant() -ne ".ico") {
        throw "IconPath muss eine .ico-Datei sein: $iconFull"
    }
    $iconArgs = @("-p:ApplicationIcon=$iconFull")
    $setupIconDef = @("/DSetupIcon=$iconFull")
    Write-Host "==> Kundensymbol: $iconFull" -ForegroundColor Cyan
}

# Optional white-label product name / publisher.
$brandArgs = @()
$setupBrandDef = @()
if ($ProductName) {
    $brandArgs += "-p:Product=$ProductName"
    $setupBrandDef += "/DAppName=$ProductName"
    Write-Host "==> Produktname: $ProductName" -ForegroundColor Cyan
}
if ($Publisher) {
    $setupBrandDef += "/DPublisher=$Publisher"
}

if (Test-Path $staging) { Remove-Item $staging -Recurse -Force }
New-Item -ItemType Directory -Path $staging | Out-Null

$scArgs = @("-r", "win-x64", "--self-contained", $(if ($SelfContained) { "true" } else { "false" }))

Write-Host "==> Publishing agent service..." -ForegroundColor Cyan
dotnet publish $service -c $Configuration @scArgs @iconArgs @brandArgs -o $staging

Write-Host "==> Publishing GUI (into same folder)..." -ForegroundColor Cyan
dotnet publish $gui -c $Configuration @scArgs @iconArgs @brandArgs -o $staging

# Optional: agent self-update payload (works even without Inno Setup installed).
if ($Zip) {
    $version = Get-ProductVersion $root
    $outDir = Join-Path $PSScriptRoot "client\Output"
    New-Item -ItemType Directory -Path $outDir -Force | Out-Null
    $zipPath = Join-Path $outDir "agent-$version.zip"
    if (Test-Path $zipPath) { Remove-Item $zipPath -Force }

    Write-Host "==> Packing agent-update payload: $zipPath" -ForegroundColor Cyan
    Compress-Archive -Path (Join-Path $staging '*') -DestinationPath $zipPath -Force
    $sha = (Get-FileHash $zipPath -Algorithm SHA256).Hash
    Write-Host "    Version: $version" -ForegroundColor DarkGray
    Write-Host "    SHA-256: $sha" -ForegroundColor DarkGray
}

# Find ISCC (Inno Setup Compiler): explicit -IsccPath wins, then PATH, then default dirs.
$iscc = $null
if ($IsccPath) {
    if (-not (Test-Path $IsccPath)) {
        throw "ISCC.exe wurde unter dem angegebenen -IsccPath nicht gefunden: $IsccPath"
    }
    $iscc = $IsccPath
}
else {
    $cmd = Get-Command ISCC.exe -ErrorAction SilentlyContinue
    if ($cmd) { $iscc = $cmd.Source }
    if (-not $iscc) {
        $candidates = @(
            "${env:ProgramFiles(x86)}\Inno Setup 6\ISCC.exe",
            "${env:ProgramFiles}\Inno Setup 6\ISCC.exe"
        )
        $iscc = $candidates | Where-Object { Test-Path $_ } | Select-Object -First 1
    }
}
if (-not $iscc) {
    Write-Warning "ISCC.exe (Inno Setup 6) nicht gefunden. Binaries liegen unter: $staging"
    Write-Warning "Inno Setup 6 installieren, -IsccPath angeben, oder manuell: ISCC.exe /DSourceDir=`"$staging`" `"$iss`""
    return
}

Write-Host "==> Compiling installer..." -ForegroundColor Cyan
& $iscc "/DSourceDir=$staging" @setupIconDef @setupBrandDef $iss

Write-Host "==> Done. Installer in installers\client\Output." -ForegroundColor Green
