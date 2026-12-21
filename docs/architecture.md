# Architektur

## Überblick

Ablösung des bisherigen GPO-Logon-Skripts durch ein **Pull-basiertes
Client-/Server-Modell**:

- Der **Client-Agent** läuft als Windows-Dienst und fragt den Server in einem
  konfigurierbaren Intervall (Standard 5 min) über HTTPS: „Gibt es etwas zu
  tun?“. Fällige Pakete werden heruntergeladen, lokal ausgeführt und das
  Ergebnis zurückgemeldet.
- Der **Server** stellt die Client-API bereit, hält Pakete, Zuweisungen und
  Protokolle und wird über ein **Web-Interface** administriert. Eine
  **WinForms-Server-Konsole** übernimmt Einrichtung (Dienstkonto, Kennwort,
  Abhängigkeiten).

Gegenüber dem alten Skript gelöst:

- **Kein Volllaufen lokaler Laufwerke**: der Client lädt nur, was wirklich fehlt
  (Versionsabgleich serverseitig), und räumt temporäre Nutzdaten nach der
  Installation wieder ab (Client-Logik folgt mit dem Agenten).
- **Zentrale Verwaltung** statt Dateiablage mit `install.command` /
  `computerinclude` / `groupinclude`.
- **Freigabe** jedes Clients und **Enrollment-Key** gegen unkontrollierte
  Anmeldung.

## Komponenten

```
            HTTPS (nur verschlüsselt)
Client-Agent  ───────────────────────────►  Server (ASP.NET Core 10)
(Windows-Dienst)   register / poll /          ├─ Client-API  /api/v1/*
                   download / report          ├─ Web-Interface (Blazor Server)
                                              └─ SQLite + Paketspeicher (Disk)
Server-Konsole (WinForms) ──► Dienst/Setup/Kennwort/AD-Test
```

## Projektstruktur

```
src/
  Shared/   SoftwareDeployment.Shared          Vertrag: DTOs, Enums, Routen, Konstanten
  Server/   SoftwareDeployment.Server          ASP.NET Core: API + Blazor-Web-Interface
            SoftwareDeployment.Server.Console   WinForms: Setup/Dienst/Kennwort/AD-Test
  Client/   (folgt)                             Dienst + GUI
installers/ server/  Inno-Setup + build-server.ps1
            client/  (folgt)
```

## Ablauf (Deployment)

1. **Registrierung**: Client sendet Maschinenname, Domäne, Agent-Version und den
   **Enrollment-Key**. Bei korrektem Key legt der Server einen Client-Datensatz
   an (Status `Pending`) und gibt `ClientId` + `ApiKey` (einmalig) zurück.
2. **Freigabe**: Der Admin gibt den Client im Web-Interface frei (`Approved`).
3. **Poll**: Der Client meldet den angemeldeten Benutzer und seine installierten
   Versionen. Der Server ermittelt über AD alle wirksamen SIDs (Computerkonto +
   Benutzer + jeweils rekursive Gruppenmitgliedschaften), gleicht sie gegen die
   Zuweisungen ab und liefert die Pakete zurück, deren **aktuelle** Version von
   der installierten abweicht.
4. **Download**: Der Client lädt die Nutzdaten und verifiziert sie per SHA-256.
5. **Ausführung**: Lokale Ausführung je nach Installer-Typ (EXE/MSI/BAT/PS) mit
   definierten Erfolgs-Exitcodes (z. B. `0,3010`). Besteht ein Paket aus
   mehreren **Steps** (siehe unten), werden diese nacheinander ausgeführt.
6. **Report**: Ergebnis (Status/Exitcode/Meldung, bei Steps zusätzlich je
   Step) geht zurück; der Server führt Protokoll und aktualisiert den
   Installationsstand je Client.

### Abhängigkeiten, Wartungsfenster, gestaffelte Verteilung

- **Abhängigkeiten** (`Packages.DependsOnPackageIds`): Ein Paket wird erst
  ausgeliefert, wenn alle Abhängigkeiten in ihrer aktuellen Version auf dem
  Client installiert sind. Fehlende Abhängigkeiten liefert der Server zuerst aus
  (auch ohne eigene Zuweisung); das abhängige Paket folgt beim nächsten Poll.
  So bleibt die Reihenfolge strikt, obwohl der Agent Aufgaben parallel ausführt.
  Zyklen werden beim Speichern abgelehnt.
- **Wartungsfenster** (`WindowStart`/`WindowEnd`/`WindowDays`, Serverzeit):
  außerhalb des Fensters werden keine Installationen ausgegeben; Fenster über
  Mitternacht zählen zum Starttag. „Force" ignoriert das Fenster.
- **Gestaffelte Verteilung** (`PilotGroupId`, `RolloutDelayHours`,
  `PackageVersions.CurrentSinceUtc`): Eine neu aktuell gesetzte Version geht
  zuerst nur an Clients der Pilotgruppe, nach Ablauf der Frist an alle. Die
  Pilotphase kann im Web-Interface vorzeitig beendet werden.

### Gestaffelte Installation (Steps innerhalb eines Pakets)

Manche Produkte (z. B. TeamViewer) brauchen mehrere aufeinanderfolgende
Aktionen innerhalb **eines** Installationsvorgangs auf demselben Client, bei
denen der nächste Schritt erst sinnvoll ist, wenn der vorherige wirklich
abgeschlossen ist (Dienst registriert, ID vergeben, Zuweisung durchgelaufen) –
und das ist über den reinen Exitcode des Installers hinaus oft nicht sofort
erkennbar. Die paketübergreifenden Abhängigkeiten (`DependsOnPackageIds`)
lösen das nicht, weil sie über separate Poll-Zyklen laufen; hier geht es um
eine Schrittkette *innerhalb eines Pakets*, die der Agent in einem Zug
abarbeitet.

Ein Paket hat dazu wahlweise statt der bisherigen flachen Installationsfelder
eine geordnete Liste von **Steps** (`PackageSteps`):

| Feld | Bedeutung |
|---|---|
| `StepOrder` | Reihenfolge innerhalb der Paketversion |
| `Name` | Klartext-Label für Web-Interface/Protokoll |
| `InstallerType`, `InstallerPath`, `Arguments` | wie beim bisherigen Paket |
| `SuccessExitCodes` | wie beim bisherigen Paket |
| `CompletionCheckCommand`, `CompletionCheckArguments` | optional: frei definierbares Skript/Kommando, das den tatsächlichen Abschluss des Schritts prüft |
| `CompletionCheckSuccessExitCodes` | welcher Exitcode des Checks „fertig" bedeutet |
| `CompletionCheckPollIntervalSeconds` | wie oft der Check wiederholt wird, während gewartet wird |
| `TimeoutSeconds` | maximale Wartezeit auf den Check |

Ablauf je Step im Agenten:

1. Installer starten, auf Prozessende warten.
2. Exitcode gegen `SuccessExitCodes` prüfen – schlägt das fehl, ist der Step
   und damit das ganze Paket sofort `Failed`, es werden keine weiteren Steps
   ausgeführt.
3. Ist `CompletionCheckCommand` gesetzt: den Check alle
   `CompletionCheckPollIntervalSeconds` wiederholen, bis sein Exitcode in
   `CompletionCheckSuccessExitCodes` liegt oder `TimeoutSeconds` erreicht ist.
4. Läuft die Zeit ab, ohne dass der Check „fertig" meldet, macht der Agent
   **trotzdem mit dem nächsten Step weiter** (Timeout gilt als „wahrscheinlich
   ok") und vermerkt das als Warnung im Step-Ergebnis.
5. Ist kein `CompletionCheckCommand` gesetzt, ist der Step sofort nach
   erfolgreichem Installer-Exitcode fertig (Verhalten wie bei einem
   einfachen, stepfreien Paket).
6. Nach dem letzten Step: ein Gesamtreport ans Protokoll wie bisher
   (Status/Exitcode/Meldung je Paket), ergänzt um das Ergebnis je Step.

Die Steps gelten ausschließlich innerhalb eines Pakets; eine Kette über
mehrere Katalogeinträge hinweg gibt es nicht – dafür bleiben die
paketübergreifenden Abhängigkeiten zuständig.

### Debug-Lauf

Zum Testen einer neuen oder gerade deaktivierten Paketversion, bevor sie an
alle Clients geht: **„Aktiv" (`Packages.IsEnabled`) ausschalten** entzieht dem
Paket serverseitig *jede* normale Verteilung – auch „Force" aus dem
Web-Interface greift dann nicht mehr (`DeploymentService` filtert
`Package.IsEnabled` schon bei der Auswahl der aktuellen Version). So ist
sichergestellt, dass kein Client es versehentlich bekommt, während es noch
nicht fertig ist.

Für den Test selbst gibt es im **Agent-GUI auf dem Client** (elevated, wie
„Jetzt ausführen") einen eigenen Tab **„Debug-Lauf"**:

1. **Katalog laden**: `GET /api/v1/packages/debug-catalog` liefert *alle*
   Pakete mit allen Versionen (Name, „Aktiv"-Status, „aktuell"-Markierung) –
   unabhängig von Zuweisung, Freigabe oder `IsEnabled`. Weil ein Debug-Lauf
   damit an jedes Paket kommt (auch an enthaltene Lizenzschlüssel), muss ein
   Super-Admin ihn vorher für diesen PC freischalten: Clients → PC →
   „Debug-Lauf freischalten", gilt 8 Stunden (`Clients.DebugAllowedUntilUtc`).
2. Der Admin wählt Paket + Version aus und startet **„Debug-Lauf starten"**.
3. `GET /api/v1/packages/{id}/debug-task?version=…` liefert den fertigen
   `DeploymentTaskDto` für genau diese Version
   (`DeploymentService.BuildDebugTaskAsync`) – bewusst **ohne** die Prüfungen
   auf `IsEnabled`, Zuweisung, Wartungsfenster, Pilotgruppe oder
   Abhängigkeiten. Die Aufgabe ist als `IsDebugRun = true` markiert.
4. Der Agent lädt Payload/Step-Payloads über eigene Endpunkte
   (`…/debug-payload`, `/steps/{id}/debug-payload`), die ebenfalls ohne
   Zuweisungsprüfung auskommen (nur: freigeschalteter Client), und führt die
   Installation bzw. die Steps genau wie sonst mit `InstallRunner` aus.
5. **Live-Fortschritt pro Step**: `InstallRunner` ruft dabei einen optionalen
   Callback (`Action<DebugStepProgress>`) auf – vor jedem Step („Wird
   ausgeführt"/„Lädt Payload herunter"), bei einem laufenden Abschluss-Check
   („Wartet auf Abschluss-Check") und am Ende jedes Steps
   („OK"/„Timeout – weiter"/„Fehlgeschlagen", mit Exitcode und Meldung). Der
   GUI-Tab trägt das live in eine Liste ein, statt nur das Endergebnis zu
   zeigen. Für ein flaches, stepfreies Paket wird ein einziger synthetischer
   „Step" gemeldet, damit die Anzeige einheitlich bleibt.
6. Am Ende meldet der Agent das Ergebnis trotzdem per
   `POST /api/v1/clients/report` an den Server – weiterhin mit
   `IsDebugRun = true`. Der Server protokolliert es in `InstallLogs`
   (Protokoll-Seite zeigt die Spalte „Art": „Debug-Lauf" vs. „Rollout"), lässt
   dabei aber `ClientPackageStates` unberührt: ein Testlauf verändert nicht,
   was als „auf diesem Client installiert" gilt, und braucht auch keine
   Zuweisung, um protokolliert zu werden.

Ein Debug-Lauf ist damit vollständig von der normalen Verteilung getrennt:
Er betrifft nur den einen Client, an dem er ausgelöst wurde, verändert keinen
Installationsstand und funktioniert für jede Paketversion im Katalog –
gerade auch für eine (noch) deaktivierte.

## Datenmodell (SQLite)

- `Clients` — Maschine, Domäne, Status, API-Key-Hash, zuletzt gesehen, Benutzer.
- `Packages` / `PackageVersions` — Paket + Versionen; genau eine Version je Paket
  ist „aktuell“. Nutzdaten liegen unter GUID-Namen auf der Platte; die DB hält
  nur Metadaten + SHA-256.
- `PackageSteps` — optionale geordnete Schrittkette je Paketversion
  (Installer + freier Abschluss-Check + Timeout), siehe „Gestaffelte
  Installation" oben. Ist für eine Paketversion keine vorhanden, läuft die
  Installation wie bisher als einzelner Schritt.
- `Assignments` — Paket ↔ AD-Prinzipal (Computer/Gruppe/Benutzer) **per SID**.
- `ClientPackageStates` — aktueller Installationsstand je Client/Paket.
- `InstallLogs` — Historie der Rückmeldungen (inkl. Step-Ergebnissen, falls
  vorhanden).
- `Settings` — Poll-Intervall, Auto-Freigabe, Organisation, Admin-Kennwort-Hash,
  DPAPI-geschützter Enrollment-Key.

## Sicherheit

- **Transport**: ausschließlich HTTPS (HTTPS-Redirect, HSTS, `Secure`-Cookies,
  `SameSite=Strict`). Kein unverschlüsselter Endpunkt für Inhalte.
- **Enrollment-Key**: erforderlich bei der Client-Installation; verschlüsselt
  (DPAPI, LocalMachine) gespeichert, im Web-Interface auslesbar/erneuerbar.
- **Freigabe**: jeder Client muss nach der Registrierung manuell freigegeben
  werden (Auto-Freigabe optional, nicht empfohlen).
- **Geheimnisse at rest**: API-Keys und Admin-Kennwort nur als PBKDF2-Hash in der
  DB; der Bootstrap (`server-secrets.json`) enthält ausschließlich den
  Kennwort-Hash. Enrollment-Key DPAPI-verschlüsselt. Keine Klartext-Konfiguration.
- **Download-Autorisierung**: auch heruntergeladen wird nur, was dem Client
  tatsächlich zugewiesen ist.
- **Least Privilege**: Server-Dienstkonto benötigt nur AD-Leserechte; der
  Client-Agent führt mit minimalen lokalen Installationsrechten aus.

## Upload großer Pakete

Paketdateien und Agent-Updates werden nicht über die Blazor-Verbindung, sondern
in Teilen (8 MB) über `/admin-api/uploads` übertragen:

1. `POST /admin-api/uploads` `{fileName, size}` → `uploadId`
2. `PUT /admin-api/uploads/{id}?offset=N` mit dem Teilstück (Rohdaten)
   – passt der Offset nicht, antwortet der Server mit `409` und dem aktuellen Stand.
3. `GET /admin-api/uploads/{id}` liefert den Stand (zum Fortsetzen).
4. Die Seite übernimmt den fertigen Upload serverseitig (SHA-256, Verschieben in
   den Paketspeicher).

Der Browser merkt sich die Upload-ID pro Datei; wird nach Abbruch/Neuladen
dieselbe Datei erneut gewählt, geht es an der abgebrochenen Stelle weiter.
Netzaussetzer werden automatisch wiederholt. Unfertige Uploads werden nach 24 h
ohne Aktivität gelöscht (`data/uploads`). Die Endpunkte verlangen eine
Anmeldung, den Header `X-SD-Upload` und gleiche Herkunft (Schutz gegen CSRF);
Uploads gehören dem Benutzer, der sie begonnen hat. Das SignalR-Nachrichtenlimit
liegt dadurch nur noch bei 1 MB.

## Maschinenzertifikate (mTLS)

Optional melden sich Agents zusätzlich zum API-Key mit dem Computerzertifikat an
(z. B. per AD CS Auto-Enrollment, Vorlage „Computer“). Der Agent sucht in
`LocalMachine\My` ein gültiges Zertifikat mit privatem Schlüssel, Zweck
„Client-Authentifizierung“ und dem Computernamen als CN/DNS-Name und legt es vor,
wenn der Server danach fragt.

Konfiguration in `appsettings.json`:

```json
"ClientCertificates": {
  "Mode": "Optional",              // Off | Optional | Required
  "TrustedIssuerThumbprints": [],  // leer = jede vom Server vertraute CA
  "CheckRevocation": true
},
"Kestrel": {
  "Endpoints": {
    "Https":       { "Url": "https://0.0.0.0:8443" },
    "HttpsAgents": { "Url": "https://0.0.0.0:8444", "ClientCertificateMode": "AllowCertificate" }
  }
}
```

Empfohlen ist ein eigener Port für die Agents: Fordert der Port der
Weboberfläche Client-Zertifikate an, zeigen Browser ggf. eine
Zertifikatsauswahl. Die Agents werden dann mit `https://server:8444`
registriert.

Prüfung pro Anfrage: Gültigkeitszeitraum, Zweck, Name = Computername des Clients
(`PC01` oder `PC01.domäne`), Kette zu einer vertrauenswürdigen (optional
bestimmten) CA, Sperrstatus. Das erste gültige Zertifikat wird an den Client
gebunden; eine Verlängerung mit neuem Thumbprint wird übernommen und im Audit-Log
vermerkt.

- **Optional:** Clients ohne Zertifikat funktionieren weiter. Hat ein Client
  einmal ein Zertifikat gebunden, muss er es immer vorlegen.
- **Required:** Registrierung und alle Client-Anfragen nur mit gültigem
  Zertifikat.
- Eine Neuregistrierung mit gültigem Zertifikat für denselben Computernamen gilt
  als Nachweis, die Freigabe bleibt erhalten.
- Super-Admins können die Bindung auf der Client-Seite lösen (z. B. nach einer
  Umbenennung).
- Die Agent-GUI läuft als normaler Benutzer und hat keinen Zugriff auf den
  privaten Schlüssel des Computers; bei `Required` funktionieren ihre
  Server-Abfragen daher nicht, der Dienst ist davon nicht betroffen.

## Bekannte Grenzen / nächste Schritte

- Schema wird aktuell per `EnsureCreated()` erzeugt; für spätere Änderungen auf
  EF-Core-Migrationen umstellen.
- mTLS hinter einem Reverse-Proxy (TLS-Terminierung am Proxy) wird nicht
  unterstützt; Agents müssen direkt mit Kestrel sprechen.
- Client (Dienst + GUI) und Client-Installer folgen als Nächstes.
- `PackageSteps` (gestaffelte Installation) ist im Datenmodell (EF-Core-Entität,
  `SchemaUpgrader` für bestehende DBs), im Server-API-Vertrag
  (`DeploymentTaskDto.Steps`, von `DeploymentService` befüllt) und in der
  Web-Oberfläche (`PackageDetail.razor`, Tab „Versionen" → „Steps") umgesetzt.
  Es fehlt noch: die Ausführung der Steps im Client-Agenten (`InstallRunner`
  kennt bisher nur die flache Einzelaktion).
