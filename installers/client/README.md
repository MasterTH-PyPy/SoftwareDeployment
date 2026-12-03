# Client-Installer

Inno-Setup-Installer für den Client-Agenten (`SoftwareDeployment.Client.iss`).

Er installiert Dienst + GUI nach `%ProgramFiles%\SoftwareDeployment\Agent`, fragt
während der Installation **Server-URL (HTTPS)** und **Installations-Key** ab,
registriert den Windows-Dienst `SoftwareDeploymentAgent` (Konto **LocalSystem** =
lokale Installationsrechte, kein Domänenkonto), ruft die Registrierung am Server
auf (`SoftwareDeployment.Agent.exe register --server … --key …` – der Key wird nur
als Argument übergeben, nicht in Klartext gespeichert) und startet den Dienst.

## Build

```powershell
# framework-abhängig (benötigt .NET-10-Runtime auf dem Client)
installers/build-client.ps1

# oder self-contained (Runtime gebündelt)
installers/build-client.ps1 -SelfContained

# kundenspezifisches Symbol in Exen + Setup brennen, dazu Update-Zip erzeugen
installers/build-client.ps1 -IconPath C:\Brand\kunde.ico -Zip

# vollständiges White-Label (Symbol, Produktname, Herausgeber)
installers/build-client.ps1 -IconPath C:\Brand\kunde.ico `
  -ProductName "Kunde XY Agent" -Publisher "Kunde XY" -Zip
```

Voraussetzung: Inno Setup 6 (`ISCC.exe`). Das Setup landet in
`installers/client/Output`.

Schalter:
- `-IconPath <datei.ico>` – brennt das Symbol per `ApplicationIcon` in `SoftwareDeployment.Agent.exe`
  und die GUI sowie als Installer-Symbol ein (kundenspezifisches Branding).
- `-ProductName "<name>"` – White-Label: Fenstertitel der Agent-GUI und Installer-/Uninstall-Name.
  Ohne Angabe „Software Deployment Agent".
- `-Publisher "<name>"` – Herausgeber im Installer (Programme & Features). Ohne Angabe Standardwert.
- `-Zip` – packt zusätzlich `installers/client/Output/agent-<version>.zip` (Agent-Self-Update-Payload,
  Inhalt im Zip-Root) und zeigt die SHA-256. Diese Datei lädst du im Web-Admin unter
  *Einstellungen → Agent-Update* hoch, Zielversion = die gebaute Version.
- `-IsccPath <ISCC.exe>` – falls Inno Setup nicht im Standardpfad/PATH liegt.
- `-SelfContained` – bündelt die .NET-Runtime (kein Runtime-Prereq am Client).

## Danach

Der Client erscheint im Server-Web-Interface unter *Clients* als „Freigabe
offen". Nach der Freigabe beginnt der Dienst beim nächsten Poll mit der
Installation zugewiesener Pakete. Status/Protokoll zeigt die Agent-GUI.

## Massenrollout (unbeaufsichtigt)

Für die Verteilung auf alle PCs lässt sich das Setup ohne Benutzerinteraktion
ausführen. Server-URL und Enrollment-Key werden als Parameter übergeben:

```bat
SoftwareDeployment-Agent-Setup-0.2.0.exe /VERYSILENT /SUPPRESSMSGBOXES /NORESTART ^
  /SERVER="https://deploy.example.local" /KEY="ABCD-1234-..." ^
  /FINGERPRINT="AABBCC...."
```

`/FINGERPRINT=` ist **optional** und nur nötig, wenn das Server-Zertifikat nicht
öffentlich vertrauenswürdig ist (intern/self-signed). Der Agent vertraut dann
*zusätzlich* genau diesem einen Zertifikat (SHA-256-Pinning) – die TLS-Prüfung
bleibt ansonsten strikt. Den Fingerprint zeigt das Server-Web-Interface unter
*Einstellungen → Server-Zertifikat*. Öffentlich vertrauenswürdige Zertifikate
(inkl. mTLS-Maschinenzertifikate) brauchen den Parameter nicht.

Die Werte werden **DPAPI-verschlüsselt** als *ausstehende Registrierung*
gespeichert. Ist der Server zum Installationszeitpunkt nicht erreichbar (Rollout
beim Booten, noch kein Netzwerk), bricht die Installation **nicht** ab – der
Dienst holt die Registrierung bei jedem Poll automatisch nach, bis sie gelingt.
Fehlt `/SERVER=` oder `/KEY=` bzw. ist die URL kein `https://`, schlägt das Setup
bewusst fehl (kein Agent, der sich nie registrieren kann).

Ein attended Setup mit `/SERVER=` und `/KEY=` überspringt die Eingabeseite
automatisch; ohne Parameter wird wie bisher interaktiv gefragt.

### Variante A: GPO-Computerstartskript (empfohlen)

1. Setup und `Deploy-Agent.ps1` auf eine Freigabe legen, die
   **Domänencomputer** lesen dürfen (z. B. `\\srv\deploy$`).
2. GPO auf die Ziel-OU verknüpfen → *Computerkonfiguration → Richtlinien →
   Windows-Einstellungen → Skripts → Start* → PowerShell-Skript hinzufügen.
3. Skriptparameter:

   ```
   -ExecutionPolicy Bypass -File \\srv\deploy$\Deploy-Agent.ps1
     -SetupPath "\\srv\deploy$\SoftwareDeployment-Agent-Setup-0.2.0.exe"
     -ServerUrl "https://deploy.example.local"
     -EnrollmentKey "ABCD-1234-..."
     -Fingerprint "AABBCC...."   # optional, nur bei internem/self-signed Zertifikat
   ```

Das Skript läuft im **SYSTEM**-Kontext, ist idempotent (überspringt vorhandene
Installationen; `-Force` erzwingt) und protokolliert nach
`%ProgramData%\SoftwareDeployment\agent-rollout.log`.

### Variante B: Anmeldeskript / bestehendes GPO-Logon-Skript

Derselbe Aufruf von `Deploy-Agent.ps1` funktioniert im Benutzeranmeldeskript.
Da der Agent als Dienst (LocalSystem) läuft, ist für die Installation jedoch der
Computer-Startskript-Weg (Variante A, SYSTEM-Rechte) zuverlässiger als der
Benutzerkontext.

### Variante C: Softwareverteilung per MSI/Intune

Inno-Setups sind EXE-Installer. Für Verteilwege, die zwingend ein MSI benötigen,
lässt sich das EXE mit den obigen Silent-Parametern in ein Wrapper-Paket
(z. B. Win32-App/`.intunewin` oder MSI-Wrapper) einbetten. Erkennungsregel:
vorhandener Dienst `SoftwareDeploymentAgent` bzw. Uninstall-Registry-Eintrag.

### Deinstallation (silent)

```bat
"%ProgramFiles%\SoftwareDeployment\Agent\unins000.exe" /VERYSILENT /SUPPRESSMSGBOXES /NORESTART
```
