# Software Deployment

Zentrale Softwareverteilung für Windows-/AD-Umgebungen als Client-/Server-Lösung
(.NET 10). Ablösung eines GPO-Logon-Skripts durch einen pollenden Client-Dienst
und einen zentral administrierbaren Server mit Web-Interface.

## Highlights

- **Pull statt Push**: Client-Dienst fragt den Server alle *n* Minuten (Standard 5).
- **Nur was fehlt**: serverseitiger Versionsabgleich – kein unnötiger Download,
  keine volllaufenden Client-Laufwerke.
- **Web-Interface**: Pakete hochladen, Versionen/Zuweisungen pflegen, Clients
  freigeben, Einstellungen – inkl. Logo.
- **AD-integriert**: Zuweisung an Computerkonten, Gruppen und Benutzer (per SID,
  inkl. rekursiver Gruppen).
- **Sicher by default**: ausschließlich HTTPS, Enrollment-Key bei der
  Installation, Client-Freigabe, Geheimnisse nur gehasht/verschlüsselt.
- **Installer-Typen**: EXE, MSI (msiexec), Batch, PowerShell – mit Argumenten und
  Erfolgs-Exitcodes.

## Struktur

```
SoftwareDeployment.sln
src/
  Shared/   SoftwareDeployment.Shared           Vertrag (DTOs, Enums, Routen)
  Server/   SoftwareDeployment.Server            ASP.NET Core 10: Client-API + Blazor-Web-Interface
            SoftwareDeployment.Server.Console    WinForms: Dienst/Kennwort/Abhängigkeiten/AD-Test
  Client/   SoftwareDeployment.Client.Service    Agent-Dienst (LocalSystem)
            SoftwareDeployment.Client.Gui        Agent-GUI (Self-Service, Status)
            SoftwareDeployment.Client.Core       gemeinsame Agent-Logik
tests/      SoftwareDeployment.Tests             Tests (laufen bei jedem Push auf GitHub)
installers/ server/, client/  Inno-Setup + build-*.ps1
docs/       architecture.md
```

Details: siehe [docs/architecture.md](docs/architecture.md).

## Voraussetzungen

- .NET 10 SDK (Server + Konsole bauen)
- Für den produktiven Betrieb: domänengebundener Windows-Host, TLS-Zertifikat,
  AD-Lesekonto für den Dienst
- Für den Installer: Inno Setup 6 (`ISCC.exe`)

## Entwicklung

```powershell
# einmalig: Entwickler-Zertifikat fuer HTTPS
dotnet dev-certs https --trust

# Server starten (Development: https://localhost:7443)
dotnet run --project src/Server/SoftwareDeployment.Server

# Konsole starten (Windows)
dotnet run --project src/Server/SoftwareDeployment.Server.Console
```

Beim ersten Aufruf des Web-Interfaces wird ein Administrator-Kennwort gesetzt
(oder vorab über die Server-Konsole). Den **Enrollment-Key** zeigt das
Web-Interface unter *Einstellungen*.

## Build des Server-Installers

```powershell
# framework-abhaengig (benoetigt .NET-10-Runtime auf dem Zielserver)
installers/build-server.ps1

# oder self-contained (Runtime gebuendelt)
installers/build-server.ps1 -SelfContained
```

Das Setup installiert Server + Konsole, legt eine Firewall-Regel für HTTPS (8443)
an und öffnet die Konsole zur Einrichtung von Dienstkonto, Kennwort und Dienst.

## Produktiv-Konfiguration (Kurzfassung)

1. Setup ausführen.
2. **TLS-Zertifikat** hinterlegen – entweder per `appsettings.json`
   (`Kestrel:Certificates:Default` mit Pfad/Passwort) oder über den
   Windows-Zertifikatspeicher. Der Server erzwingt HTTPS.
3. In der **Server-Konsole**: Dienstkonto wählen (Domänenkonto/gMSA),
   Admin-Kennwort setzen, Abhängigkeiten prüfen, Dienst installieren & starten.
4. Im **Web-Interface**: Pakete anlegen/hochladen, Zuweisungen setzen, Clients
   freigeben. Enrollment-Key notieren für die Client-Installation.

## Agent verteilen und entfernen (Push)

Unter **Agent-Verteilung** bringt der Server den Agent selbst auf neue Rechner –
Auswahl aus dem AD oder per Rechnername. Ablauf wie beim SCCM-Client-Push: Setup
über `\\PC\ADMIN$` kopieren, per temporärem Remote-Dienst still als LocalSystem
ausführen. Statt des Enrollment-Keys erhält jeder Rechner ein Einmal-Token
(an den Rechnernamen gebunden, 2 h gültig, nach der Registrierung verbraucht).

Einmalig einrichten:

- **Push-Konto** (Agent-Verteilung → Push-Konto): eigenes Dienstkonto, Kennwort
  wird DPAPI-verschlüsselt gespeichert. Das Konto muss auf den Clients lokaler
  Administrator sein – per GPO *Computerkonfiguration → Richtlinien →
  Windows-Einstellungen → Sicherheitseinstellungen → Eingeschränkte Gruppen*
  (oder Gruppenrichtlinien-Einstellungen → Lokale Benutzer und Gruppen).
- **Firewall** auf den Clients, Domänenprofil (GPO, *Windows Defender Firewall
  mit erweiterter Sicherheit → Eingehende Regeln*, vordefinierte Regeln):
  „Datei- und Druckerfreigabe (SMB eingehend)" und „Remotedienstverwaltung
  (NP eingehend)". WinRM wird nicht benötigt.
- **Agent-Setup** hochladen (`SoftwareDeployment-Agent-Setup-x.y.z.exe`) und unter
  *Einstellungen* die öffentliche Server-URL eintragen.

**Entfernen** (Clients → „Agent deinstallieren"): Der Agent deinstalliert sich beim
nächsten Abruf selbst, nachdem der Server die Anforderung bestätigt hat. Reagiert er
nicht (offline, defekt, Agent älter als 0.4.0), entfernt der Server ihn nach
3 Abrufintervallen (mind. 15 min) per Push-Konto aus der Ferne. Danach wird der
Client-Eintrag gelöscht. „Eintrag löschen" entfernt dagegen nur den Datensatz.

## Betrieb

**Netzwerk.** Adresse und Ports, auf denen der Server lauscht: Server-Konsole →
*Netzwerk* (gespeichert in `server-binding.json`, bleibt bei Updates erhalten; die
Firewall-Regel wird angepasst). Von welchen IP-Adressen Clients bzw. Admins zugreifen
dürfen: Web-Interface → *Einstellungen → Zugriff nach IP-Adresse*, zwei getrennte
Listen. Ausgesperrt? Der Server selbst kommt immer rein, und die Konsole kann beide
Listen löschen.

**Sicherung.** Die Datenbank wird täglich und vor jedem Server-Update nach
`data\backups` gesichert (Anzahl einstellbar), ohne Paketdateien. Der Ordner gehört
zusätzlich in die normale Datensicherung; die Deinstallation des Servers löscht `data`.
Wiederherstellen: Dienst stoppen, `data\deployment.db` durch die Sicherung ersetzen,
Dienst starten. Kennwörter und Keys sind an den Server gebunden (DPAPI) und müssen
nach einem Umzug auf einen anderen Rechner neu gesetzt werden.

**Aufbewahrung.** Installationslogs werden standardmäßig nach 180 Tagen gelöscht.

**Agent auf dem PC.** Die GUI läuft mit den Rechten des Benutzers: Status, Pakete und
optionale Pakete für alle; Registrierung, Protokoll und Debug-Lauf über „Als
Administrator öffnen". Der Datenordner `%ProgramData%\SoftwareDeployment\Agent` ist
nur für SYSTEM und Administratoren beschreibbar.

## Lizenz / Eigentum

Logo unter
`src/Server/SoftwareDeployment.Server/wwwroot/img/logo.svg` – bei Bedarf durch das
eigene Logo ersetzen.
