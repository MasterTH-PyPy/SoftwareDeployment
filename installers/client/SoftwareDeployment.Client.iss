; Inno Setup script for the Software Deployment CLIENT (agent + GUI).
; Build with installers/build-client.ps1 (publishes the binaries first), or:
;   ISCC.exe /DSourceDir="..\..\staging\client" SoftwareDeployment.Client.iss

; AppName/Publisher can be overridden per customer at build time:
;   ISCC.exe /DAppName="Kunde XY Agent" /DPublisher="Kunde XY" ...
#ifndef AppName
  #define AppName "Software Deployment Agent"
#endif
#define AppVersion "0.4.1"
#ifndef Publisher
  #define Publisher "Software Deployment"
#endif
#define ServiceName "SoftwareDeploymentAgent"
#define ServiceExe "SoftwareDeployment.Agent.exe"
#define GuiExe "SoftwareDeployment.Agent.Gui.exe"

#ifndef SourceDir
  #define SourceDir "..\..\staging\client"
#endif

[Setup]
AppId={{A7C1F0E3-5B22-4A91-9E7C-2D0B3F6A1E02}
AppName={#AppName}
AppVersion={#AppVersion}
AppPublisher={#Publisher}
DefaultDirName={autopf}\SoftwareDeployment\Agent
DisableProgramGroupPage=yes
PrivilegesRequired=admin
OutputDir=Output
OutputBaseFilename=SoftwareDeployment-Agent-Setup-{#AppVersion}
Compression=lzma2
SolidCompression=yes
ArchitecturesInstallIn64BitMode=x64
ArchitecturesAllowed=x64compatible
WizardStyle=modern
UninstallDisplayName={#AppName}
; Uninstall entry uses the (optionally branded) GUI exe icon.
UninstallDisplayIcon={app}\{#GuiExe}
; Optional customer setup icon: build-client.ps1 -IconPath passes /DSetupIcon=<file>.
#ifdef SetupIcon
SetupIconFile={#SetupIcon}
#endif

[Languages]
Name: "de"; MessagesFile: "compiler:Languages\German.isl"
Name: "en"; MessagesFile: "compiler:Default.isl"

[Files]
Source: "{#SourceDir}\*"; DestDir: "{app}"; Flags: recursesubdirs createallsubdirs ignoreversion

[Icons]
Name: "{group}\Agent-GUI"; Filename: "{app}\{#GuiExe}"
Name: "{group}\{#AppName} deinstallieren"; Filename: "{uninstallexe}"

[Run]
; Register the service as LocalSystem (local install rights, no domain account).
Filename: "{sys}\sc.exe"; \
  Parameters: "create {#ServiceName} binPath= ""{app}\{#ServiceExe}"" start= auto obj= LocalSystem DisplayName= ""{#AppName}"""; \
  Flags: runhidden; StatusMsg: "Dienst wird registriert..."
Filename: "{sys}\sc.exe"; \
  Parameters: "description {#ServiceName} ""Software Deployment Agent - holt und installiert zugewiesene Pakete."""; \
  Flags: runhidden
; Register with the server (enrollment key passed only as an argument, never stored in clear text).
; The optional fingerprint pins the server certificate (internal/self-signed cert).
Filename: "{app}\{#ServiceExe}"; \
  Parameters: "register --server ""{code:GetServerUrl}"" --key ""{code:GetEnrollmentKey}"" --fingerprint ""{code:GetFingerprint}"""; \
  Flags: runhidden; StatusMsg: "Registrierung am Server..."
; Start the service.
Filename: "{sys}\sc.exe"; Parameters: "start {#ServiceName}"; Flags: runhidden; StatusMsg: "Dienst wird gestartet..."
; Offer to open the GUI.
Filename: "{app}\{#GuiExe}"; Description: "Agent-GUI jetzt oeffnen"; Flags: postinstall nowait skipifsilent

[UninstallRun]
; Close an open GUI first; it would keep the installed files locked.
Filename: "{sys}\taskkill.exe"; Parameters: "/im {#GuiExe} /f /t"; Flags: runhidden; RunOnceId: "KillGui"
Filename: "{sys}\sc.exe"; Parameters: "stop {#ServiceName}"; Flags: runhidden; RunOnceId: "StopSvc"
Filename: "{sys}\sc.exe"; Parameters: "delete {#ServiceName}"; Flags: runhidden; RunOnceId: "DelSvc"

[UninstallDelete]
; Leftovers of agent self-updates.
Type: filesandordirs; Name: "{app}\.backup-*"
Type: filesandordirs; Name: "{commonappdata}\SoftwareDeployment\Agent"
Type: filesandordirs; Name: "{commonappdata}\SoftwareDeployment\AgentGui"
Type: dirifempty; Name: "{commonappdata}\SoftwareDeployment"

[Code]
var
  AgentPage: TInputQueryWizardPage;

{ Values supplied on the command line for an unattended rollout:
    SoftwareDeployment-Agent-Setup.exe /VERYSILENT /SERVER=https://... /KEY=... }
function ParamServer(): String;
begin
  Result := Trim(ExpandConstant('{param:SERVER|}'));
end;

function ParamKey(): String;
begin
  Result := Trim(ExpandConstant('{param:KEY|}'));
end;

function ParamFingerprint(): String;
begin
  Result := Trim(ExpandConstant('{param:FINGERPRINT|}'));
end;

procedure InitializeWizard;
var
  PreServer: String;
begin
  AgentPage := CreateInputQueryPage(wpSelectDir,
    'Server-Verbindung',
    'Verbindung zum Deployment-Server',
    'Server-URL (HTTPS) und Installations-Key eingeben (beides im Server-Web-Interface unter Einstellungen). Der Fingerprint ist optional und nur noetig, wenn das Server-Zertifikat nicht oeffentlich vertrauenswuerdig ist (intern/self-signed).');
  AgentPage.Add('Server-URL (HTTPS):', False);
  AgentPage.Add('Installations-Key:', False);
  AgentPage.Add('Server-Fingerprint (optional):', False);

  { Prefill from command-line parameters (used for both silent and attended rollout). }
  PreServer := ParamServer();
  if PreServer = '' then
    PreServer := 'https://';
  AgentPage.Values[0] := PreServer;
  AgentPage.Values[1] := ParamKey();
  AgentPage.Values[2] := ParamFingerprint();
end;

function GetFingerprint(Param: String): String;
begin
  Result := Trim(AgentPage.Values[2]);
end;

function GetServerUrl(Param: String): String;
begin
  Result := Trim(AgentPage.Values[0]);
end;

function GetEnrollmentKey(Param: String): String;
begin
  Result := Trim(AgentPage.Values[1]);
end;

function ValuesValid(var Msg: String): Boolean;
begin
  Result := False;
  if Pos('https://', LowerCase(GetServerUrl(''))) <> 1 then
    Msg := 'Die Server-URL muss mit https:// beginnen (keine unverschluesselte Verbindung).'
  else if GetEnrollmentKey('') = '' then
    Msg := 'Bitte den Installations-Key eingeben.'
  else
    Result := True;
end;

{ Skip the input page when both values were supplied on the command line, so an
  attended install launched with /SERVER= /KEY= doesn't ask for them again. }
function ShouldSkipPage(PageID: Integer): Boolean;
begin
  Result := False;
  if PageID = AgentPage.ID then
    Result := (ParamServer() <> '') and (ParamKey() <> '');
end;

function NextButtonClick(CurPageID: Integer): Boolean;
var
  Msg: String;
begin
  Result := True;
  if CurPageID = AgentPage.ID then
  begin
    if not ValuesValid(Msg) then
    begin
      MsgBox(Msg, mbError, MB_OK);
      Result := False;
    end;
  end;
end;

{ Runs in every mode (including /SILENT and /VERYSILENT, where no page is shown).
  A non-empty result aborts the install with that message, so a misconfigured
  silent rollout fails loudly instead of installing an agent that can never enroll. }
function PrepareToInstall(var NeedsRestart: Boolean): String;
var
  Msg: String;
begin
  if ValuesValid(Msg) then
    Result := ''
  else
    Result := Msg;
end;
