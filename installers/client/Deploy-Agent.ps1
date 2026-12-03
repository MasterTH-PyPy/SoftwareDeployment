<#
.SYNOPSIS
    Installiert den Software-Deployment-Agent unbeaufsichtigt (Massenrollout).

.DESCRIPTION
    Gedacht als Computer-Startskript per GPO (laeuft als LocalSystem) oder als
    Aufruf aus einem Anmeldeskript. Das Skript ist idempotent: ist der Dienst
    bereits vorhanden, passiert nichts (ausser -Force). Andernfalls wird das
    Setup unbeaufsichtigt mit vorkonfigurierter Server-URL und Enrollment-Key
    ausgefuehrt. Der Agent-Dienst holt die Registrierung automatisch nach, falls
    der Server beim Start noch nicht erreichbar ist.

.PARAMETER SetupPath
    UNC-Pfad zum Setup auf einer Freigabe, z. B.
    \\server\deploy$\SoftwareDeployment-Agent-Setup-0.1.0.exe
    Die Freigabe muss fuer "Domaenencomputer" (Leserecht) freigegeben sein,
    da das Startskript im Computerkontext (SYSTEM) laeuft.

.PARAMETER ServerUrl
    HTTPS-URL des Deployment-Servers, z. B. https://deploy.example.local

.PARAMETER EnrollmentKey
    Installations-/Enrollment-Key aus dem Server-Web-Interface.

.PARAMETER ServiceName
    Name des Windows-Dienstes (Standard: SoftwareDeploymentAgent).

.PARAMETER Force
    Setup auch dann ausfuehren, wenn der Dienst bereits existiert.

.EXAMPLE
    powershell -ExecutionPolicy Bypass -File Deploy-Agent.ps1 `
      -SetupPath "\\srv\deploy$\SoftwareDeployment-Agent-Setup-0.1.0.exe" `
      -ServerUrl "https://deploy.example.local" `
      -EnrollmentKey "ABCD-1234-..."
#>
[CmdletBinding()]
param(
    [Parameter(Mandatory = $true)] [string] $SetupPath,
    [Parameter(Mandatory = $true)] [string] $ServerUrl,
    [Parameter(Mandatory = $true)] [string] $EnrollmentKey,
    [string] $Fingerprint,
    [string] $ServiceName = 'SoftwareDeploymentAgent',
    [switch] $Force
)

$ErrorActionPreference = 'Stop'

$logDir = Join-Path $env:ProgramData 'SoftwareDeployment'
$logFile = Join-Path $logDir 'agent-rollout.log'
try { if (-not (Test-Path $logDir)) { New-Item -ItemType Directory -Path $logDir -Force | Out-Null } } catch { }

function Write-Log([string] $msg) {
    $line = ('{0:yyyy-MM-dd HH:mm:ss}  {1}' -f (Get-Date), $msg)
    try { Add-Content -Path $logFile -Value $line } catch { }
    Write-Output $line
}

# HTTPS erzwingen - keine unverschluesselte Verbindung.
if ($ServerUrl -notmatch '^(?i)https://') {
    Write-Log "FEHLER: Server-URL muss mit https:// beginnen. Abbruch."
    exit 3
}

# Bereits installiert? -> nichts tun (ausser -Force).
$svc = Get-Service -Name $ServiceName -ErrorAction SilentlyContinue
if ($svc -and -not $Force) {
    Write-Log "Dienst '$ServiceName' ist bereits vorhanden - kein Rollout noetig."
    exit 0
}

if (-not (Test-Path -LiteralPath $SetupPath)) {
    Write-Log "FEHLER: Setup nicht gefunden unter '$SetupPath'. Freigabe/Rechte pruefen."
    exit 4
}

Write-Log "Starte unbeaufsichtigte Installation von '$SetupPath' ..."

$arguments = @(
    '/VERYSILENT',
    '/SUPPRESSMSGBOXES',
    '/NORESTART',
    '/NOCANCEL',
    ('/SERVER="{0}"' -f $ServerUrl),
    ('/KEY="{0}"' -f $EnrollmentKey)
)
if ($Fingerprint) {
    $arguments += ('/FINGERPRINT="{0}"' -f $Fingerprint)
}

try {
    $proc = Start-Process -FilePath $SetupPath -ArgumentList $arguments -Wait -PassThru
    $code = $proc.ExitCode
}
catch {
    Write-Log ("FEHLER beim Start des Setups: {0}" -f $_.Exception.Message)
    exit 5
}

if ($code -eq 0) {
    Write-Log "Installation erfolgreich abgeschlossen (ExitCode 0)."
} else {
    Write-Log "Setup mit ExitCode $code beendet."
}
exit $code
