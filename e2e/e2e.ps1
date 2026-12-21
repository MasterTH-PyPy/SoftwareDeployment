$ErrorActionPreference='Stop'; $PSNativeCommandUseErrorActionPreference=$false
New-Item -ItemType Directory C:\out,C:\sddata -Force | Out-Null
icacls C:\out /grant "*S-1-5-32-545:(OI)(CI)M" | Out-Null
$db="$PSScriptRoot\db.py"
function Step($m){ Write-Host "`n===== $m" -ForegroundColor Cyan }
function Check($name,$ok){ if($ok){Write-Host "OK    $name"}else{Write-Host "FAIL  $name"; $script:failed=$true} }
function Wait-For($name,[scriptblock]$cond,$sec=150){ $t=Get-Date; while(((Get-Date)-$t).TotalSeconds -lt $sec){ try{ if(& $cond){ Check "$name ($([int]((Get-Date)-$t).TotalSeconds)s)" $true; return } }catch{}; Start-Sleep 2 }; Check $name $false }
function Pub($root,$proj,$out,$ver){ $a=@('publish',"$root\src\$proj",'-c','Release','-r','win-x64','--self-contained','false','-o',$out,'-v','q','--nologo'); if($ver){$a+="-p:Version=$ver"}; dotnet @a | Select-String 'error' ; if($LASTEXITCODE){throw "publish $proj"} }
$script:failed=$false

Step 'Publish'
Pub old Server\SoftwareDeployment.Server C:\srvold; Pub new Server\SoftwareDeployment.Server C:\srv
foreach($p in 'Service','Gui'){ Pub old Client\SoftwareDeployment.Client.$p C:\agent }
foreach($v in '0.4.1','0.4.2','0.4.3'){ foreach($p in 'Service','Gui'){ Pub new Client\SoftwareDeployment.Client.$p C:\z\$v $v } }
# 0.4.3: starts in apply mode, but the service cannot come up
Remove-Item C:\z\0.4.3\Microsoft.Extensions.Hosting.dll
foreach($v in '0.4.1','0.4.2','0.4.3'){ Compress-Archive C:\z\$v\* C:\z\$v.zip }
dotnet dev-certs https | Out-Null

$env:Server__DataDirectory='C:\sddata'
function Start-Server($dir,$log){ $script:srv=Start-Process "$dir\SoftwareDeployment.Server.exe" -PassThru -RedirectStandardOutput "C:\out\$log.log" -RedirectStandardError "C:\out\$log.err" -WindowStyle Hidden; Wait-For "$log erreichbar" { (Invoke-WebRequest https://localhost:8443/account/login -SkipCertificateCheck).StatusCode -eq 200 } 60 }

Step 'Alter Server + Agent 0.4.0'
Start-Server C:\srvold server-0.4.0
Add-Type -AssemblyName System.Security
$key=[Text.Encoding]::UTF8.GetString([Security.Cryptography.ProtectedData]::Unprotect([Convert]::FromBase64String((python $db key)),[Text.Encoding]::UTF8.GetBytes('SoftwareDeployment.Server.v1'),'LocalMachine'))
$tcp=[Net.Sockets.TcpClient]::new('127.0.0.1',8443); $ssl=[Net.Security.SslStream]::new($tcp.GetStream(),$false,{$true}); $ssl.AuthenticateAsClient('localhost')
$fp=[Convert]::ToHexString($ssl.RemoteCertificate.GetCertHash('SHA256')); $ssl.Dispose()
& C:\agent\SoftwareDeployment.Agent.exe register --server https://localhost:8443 --key $key --fingerprint $fp
sc.exe create SoftwareDeploymentAgent binPath= C:\agent\SoftwareDeployment.Agent.exe obj= LocalSystem | Out-Null
python $db approve; sc.exe start SoftwareDeploymentAgent | Out-Null
Wait-For 'Agent 0.4.0 pollt' { Test-Path C:\ProgramData\SoftwareDeployment\Agent\state.json } 60
$id0=(python $db sql 'select Id from Clients')

Step 'Server-Update auf 0.4.1 (gleiche Datenbank)'
Stop-Process $srv -Force; Start-Sleep 2; Start-Server C:\srv server-0.4.1
Check 'Sicherung vor dem Update' (@(Get-ChildItem C:\sddata\backups\vor-update-*.db).Count -eq 1)
$opt=python $db optional

Step 'Agent 0.4.0 -> 0.4.1 (alter Updater)'
python $db agent 0.4.1.0 C:\z\0.4.1.zip; Restart-Service SoftwareDeploymentAgent
Wait-For 'Agent meldet 0.4.1.0' { (python $db sql 'select AgentVersion v from Clients') -match '0\.4\.1\.0' }
Check 'Registrierung behalten' ($id0 -eq (python $db sql 'select Id from Clients'))
Check 'state.json umgezogen' ((Test-Path C:\ProgramData\SoftwareDeployment\Agent\public\state.json) -and -not (Test-Path C:\ProgramData\SoftwareDeployment\Agent\state.json))
icacls C:\ProgramData\SoftwareDeployment C:\ProgramData\SoftwareDeployment\Agent\* | Out-File C:\out\acl.txt; icacls C:\ProgramData\SoftwareDeployment

Step 'Optionales Paket durch einen Nicht-Admin'
$pw='Aa1!'+[guid]::NewGuid().ToString('N').Substring(0,10); net user sduser $pw /add | Out-Null
$cred=[pscredential]::new('sduser',(ConvertTo-SecureString $pw -AsPlainText -Force))
Set-Content C:\out\user.ps1 @"
`$r=@()
try{ Set-Content 'C:\ProgramData\SoftwareDeployment\Agent\update\evil.txt' x -ErrorAction Stop; `$r+='EVIL' }catch{ `$r+='denied' }
try{ Get-Content 'C:\ProgramData\SoftwareDeployment\Agent\config.json' -ErrorAction Stop; `$r+='CONFIG' }catch{ `$r+='denied' }
`$s=Get-Content 'C:\ProgramData\SoftwareDeployment\Agent\public\state.json' -Raw | ConvertFrom-Json
`$r+=`$s.OptionalPackages[0].Name
[IO.File]::Create('C:\ProgramData\SoftwareDeployment\Agent\optional-requests\req-$opt-'+[guid]::NewGuid().ToString('N')).Dispose()
`$r -join ',' | Set-Content C:\out\user.txt
"@
Wait-For 'Katalog beim Agent' { (Get-Content C:\ProgramData\SoftwareDeployment\Agent\public\state.json -Raw) -match 'TestApp' }
Start-Process powershell.exe -Credential $cred -WorkingDirectory C:\ -ArgumentList '-NoProfile -ExecutionPolicy Bypass -File C:\out\user.ps1' -Wait
$u=Get-Content C:\out\user.txt; Check "Benutzerrechte: $u" ($u -eq 'denied,denied,TestApp')
Wait-For 'Paket installiert (Marker)' { Test-Path C:\out\installed.txt } 60
Write-Host "installiert als: $(Get-Content C:\out\installed.txt)"
Wait-For 'Ergebnis am Server' { (python $db sql 'select InstalledVersion v,Status s from ClientPackageStates') -match '"1\.0"' } 60

Step 'Web-Seiten'
$o=@{SkipCertificateCheck=$true;SkipHttpErrorCheck=$true}
$ws=$null; $cpw='Test-'+[guid]::NewGuid()
$r=Invoke-WebRequest https://localhost:8443/account/login -SessionVariable ws @o
$tok=[regex]::Match($r.Content,'name="__RequestVerificationToken"[^>]*value="([^"]+)"').Groups[1].Value
Invoke-WebRequest https://localhost:8443/account/set-initial-password -Method Post -Body @{password=$cpw;confirm=$cpw;__RequestVerificationToken=$tok} -WebSession $ws @o | Out-Null
$r=Invoke-WebRequest https://localhost:8443/ -WebSession $ws @o; Write-Host "OK    nach Login: $($r.BaseResponse.RequestMessage.RequestUri) Cookies: $($ws.Cookies.GetAllCookies().Name -join ',')"
$cid=((python $db sql 'select Id from Clients') | ConvertFrom-Json).Id
foreach($t in @(@('/settings','Zugriff nach IP-Adresse','Letzte Sicherung','Deine Adresse'),@("/clients/$cid",'Debug-Lauf freischalten','TestApp'),@('/clients','Agent deinstallieren'),@('/agent-push','Push-Konto'),@('/packages','TestApp'))){
  $r=Invoke-WebRequest "https://localhost:8443$($t[0])" -WebSession $ws @o; $c=[Net.WebUtility]::HtmlDecode($r.Content)
  $miss=$t[1..9] | ? { $_ -and -not $c.Contains($_) }; Check "$($t[0]) $($r.StatusCode) fehlt: [$miss]" ($r.StatusCode -eq 200 -and -not $miss) }

Step 'GUI'
$gui=Start-Process C:\agent\SoftwareDeployment.Agent.Gui.exe -PassThru; Start-Sleep 6
Add-Type -AssemblyName System.Windows.Forms,System.Drawing
function Shot($f){ $b=[Windows.Forms.Screen]::PrimaryScreen.Bounds; $i=[Drawing.Bitmap]::new($b.Width,$b.Height); [Drawing.Graphics]::FromImage($i).CopyFromScreen(0,0,0,0,$i.Size); $i.Save("C:\out\$f.png") }
try{ Shot gui-admin }catch{ Write-Host "Screenshot: $_" }
$gui.Refresh(); Check "GUI offen: '$($gui.MainWindowTitle)'" (-not $gui.HasExited)
Add-Type -AssemblyName UIAutomationClient,UIAutomationTypes
Add-Type -Name W -Namespace N -MemberDefinition '[DllImport("user32.dll",CharSet=CharSet.Unicode)] public static extern System.IntPtr FindWindowEx(System.IntPtr p,System.IntPtr a,string c,string t); [DllImport("user32.dll")] public static extern System.IntPtr SendMessage(System.IntPtr h,int m,System.IntPtr w,System.IntPtr l);'
function Tabs($h){ $c=[IntPtr]::Zero; while(($c=[N.W]::FindWindowEx($h,$c,[NullString]::Value,[NullString]::Value)) -ne [IntPtr]::Zero){ $n=[N.W]::SendMessage($c,0x1304,[IntPtr]::Zero,[IntPtr]::Zero); if($n -ne [IntPtr]::Zero){ return [int]$n } } }
function Dump($id){ $r=[Windows.Automation.AutomationElement]::RootElement.FindFirst('Children',[Windows.Automation.PropertyCondition]::new([Windows.Automation.AutomationElement]::ProcessIdProperty,$id)); ($r.FindAll('Descendants',[Windows.Automation.Condition]::TrueCondition) | ? { $_.Current.ControlType.ProgrammaticName -match 'TabItem|Button' -and $_.Current.Name } | % { $_.Current.Name }) -join ' | ' }
try{ $x=Dump $gui.Id; $gui.Refresh(); $n=Tabs $gui.MainWindowHandle; Check "Admin sieht $n Reiter: $x" ($n -eq 6 -and $x -notmatch 'Als Administrator') }catch{ Write-Host "FAIL $_" }
try{ runas /trustlevel:0x20000 C:\agent\SoftwareDeployment.Agent.Gui.exe; Start-Sleep 6; Shot gui-user; $u2=Get-Process SoftwareDeployment.Agent.Gui | ? Id -ne $gui.Id | select -First 1; $x=Dump $u2.Id; $n=Tabs $u2.MainWindowHandle; Check "Benutzer sieht $n Reiter: $x" ($n -eq 3 -and $x -match 'Als Administrator' -and $x -notmatch 'Konfiguration|Protokoll') }catch{ Write-Host "runas: $_" }
$b64={param($s)[Convert]::ToBase64String([Text.Encoding]::UTF8.GetBytes($s))}
$n=Start-Process C:\agent\SoftwareDeployment.Agent.Gui.exe -PassThru -ArgumentList '--notice','--title',(& $b64 'EDV Stadt "Pfungstadt"'),'--text',(& $b64 "Zeile 1`nZeile 2 \"); Start-Sleep 4; $n.Refresh()
try{ Shot notice }catch{}; Check "Hinweisfenster: '$($n.MainWindowTitle)'" ($n.MainWindowTitle -eq 'EDV Stadt "Pfungstadt"'); Stop-Process $n -Force

Step 'Agent 0.4.1 -> 0.4.2 bei offener GUI (neuer Updater)'
python $db agent 0.4.2.0 C:\z\0.4.2.zip; Restart-Service SoftwareDeploymentAgent
Wait-For 'Agent meldet 0.4.2.0' { (python $db sql 'select AgentVersion v from Clients') -match '0\.4\.2\.0' }
Start-Sleep 25
$g=Get-Process SoftwareDeployment.Agent.Gui -ErrorAction SilentlyContinue
Check "GUI laeuft neu ($($g.Count)), Version $($g[0].MainModule.FileVersionInfo.FileVersion)" ($g -and $g[0].MainModule.FileVersionInfo.FileVersion -eq '0.4.2.0' -and ($g.Id -notcontains $gui.Id))
Get-Process SoftwareDeployment.Agent.Gui -ErrorAction SilentlyContinue | Stop-Process -Force

Step 'Defektes Update 0.4.3 wird zurueckgenommen'
python $db agent 0.4.3.0 C:\z\0.4.3.zip; Restart-Service SoftwareDeploymentAgent
Start-Sleep 90
Check 'Dienst laeuft weiter' ((Get-Service SoftwareDeploymentAgent).Status -eq 'Running')
Check 'weiter Version 0.4.2.0' ((Get-Item C:\agent\SoftwareDeployment.Agent.exe).VersionInfo.FileVersion -eq '0.4.2.0')

Step 'IP-Filter und Bind-Datei'
python -c "import sqlite3;c=sqlite3.connect(r'C:\sddata\deployment.db',timeout=30);c.execute('update Settings set AllowedAdminNetworks=\'203.0.113.0/24\'');c.commit()"
$ip=(Get-NetIPAddress -AddressFamily IPv4 | ? IPAddress -notlike '127.*' | select -First 1).IPAddress
Start-Sleep 16
Check 'Server selbst kommt trotz Filter rein' ((Invoke-WebRequest https://localhost:8443/account/login -SkipCertificateCheck -SkipHttpErrorCheck).StatusCode -eq 200)
Stop-Process $srv -Force
'{"Kestrel":{"Endpoints":{"Http":{"Url":"http://127.0.0.1:9080"},"Https":{"Url":"https://127.0.0.1:9443"}}}}' | Set-Content C:\srv\server-binding.json
$srv=Start-Process C:\srv\SoftwareDeployment.Server.exe -PassThru -RedirectStandardOutput C:\out\server-bind.log -WindowStyle Hidden
Wait-For 'Server auf 127.0.0.1:9443' { (Invoke-WebRequest https://127.0.0.1:9443/account/login -SkipCertificateCheck).StatusCode -eq 200 } 40
Check 'Port 8443 zu' (-not (Test-NetConnection $ip -Port 8443 -InformationLevel Quiet -WarningAction SilentlyContinue))
Stop-Process $srv -Force

Step 'Agent-Log'
Get-Content C:\ProgramData\SoftwareDeployment\Agent\logs\agent.log | Tee-Object C:\out\agent.log
Get-Content C:\out\server-0.4.1.log | Select-String 'fail|error|crit|gesichert' | select -First 20
if($failed){ throw 'E2E fehlgeschlagen' }
