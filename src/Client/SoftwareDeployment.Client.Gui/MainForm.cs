using System.Text;
using SoftwareDeployment.Client.Core;
using SoftwareDeployment.Shared;
using SoftwareDeployment.Shared.Contracts;

namespace SoftwareDeployment.Client.Gui;

public partial class MainForm : Form
{
    private readonly System.Windows.Forms.Timer _timer;
    private string _liveStatus = "";
    private List<DeploymentTaskDto> _pendingTasks = new();

    public MainForm()
    {
        InitializeComponent();

        AgentConfig cfg = AgentConfigStore.Load();
        txtServer.Text = cfg.ServerBaseUrl;

        _timer = new System.Windows.Forms.Timer { Interval = 3000 };
        _timer.Tick += (_, _) => { RefreshStatus(); RefreshPackages(); };

        Load += async (_, _) =>
        {
            RefreshStatus();
            RefreshPackages();
            RefreshLog();
            _timer.Start();
            await CheckServerAsync();
        };
        FormClosed += (_, _) => { _timer.Stop(); _timer.Dispose(); };
    }

    // ---- status ----------------------------------------------------------
    private async void BtnStatusRefresh_Click(object? sender, EventArgs e)
    {
        RefreshStatus();
        RefreshPackages();
        await CheckServerAsync();
    }

    /// <summary>Signal the agent service to poll (and install) immediately, instead of
    /// waiting for the next interval. The underlying event is admin-only, so this needs
    /// an elevated GUI.</summary>
    private async void BtnRunNow_Click(object? sender, EventArgs e)
    {
        try
        {
            // OpenExisting(name) opens with the default rights (Modify | Synchronize),
            // which is enough to Set() the event and avoids the AccessControl overload.
            using var ev = EventWaitHandle.OpenExisting(DeploymentConstants.RunNowEventName);
            ev.Set();
            _liveStatus = $"Sofort-Ausfuehrung angestossen ({DateTime.Now:HH:mm:ss}) - der Dienst pollt jetzt.";
        }
        catch (UnauthorizedAccessException)
        {
            _liveStatus = "Sofort-Ausfuehrung benoetigt Administratorrechte (GUI als Administrator starten).";
        }
        catch (WaitHandleCannotBeOpenedException)
        {
            _liveStatus = "Sofort-Ausfuehrung nicht moeglich - laeuft der Agent-Dienst?";
        }
        catch (Exception ex)
        {
            _liveStatus = "Sofort-Ausfuehrung fehlgeschlagen: " + ex.Message;
        }

        RefreshStatus();
        // Give the service a moment to poll+install, then refresh the live view.
        await Task.Delay(2500);
        await CheckServerAsync();
    }

    /// <summary>Ask the server directly for the current approval status, independent
    /// of the background service (so the GUI shows the truth even if the service has
    /// not polled yet).</summary>
    private async Task CheckServerAsync()
    {
        AgentConfig cfg = AgentConfigStore.Load();
        if (!cfg.IsRegistered)
        {
            _liveStatus = "Server-Status (live): nicht registriert.";
            RefreshStatus();
            return;
        }

        _liveStatus = "Server-Status (live): wird geprüft …";
        RefreshStatus();
        try
        {
            string apiKey = AgentConfigStore.GetApiKey(cfg)!;
            AgentState st = AgentStateStore.Load();
            using var api = new DeploymentApiClient(cfg.ServerBaseUrl, cfg.ClientId, apiKey);

            var req = new PollRequest
            {
                CurrentUser = ClientInfo.GetConsoleUser(),
                AgentVersion = ClientInfo.AgentVersion,
                InstalledPackages = st.Packages
                    .Where(p => p.Status == InstallResultStatus.Success)
                    .Select(p => new InstalledPackageDto { PackageId = p.PackageId, Version = p.Version })
                    .ToList(),
            };

            PollResponse resp = await api.PollAsync(req);
            _pendingTasks = resp.Status == ClientApprovalStatus.Approved ? resp.Tasks : new();
            string extra = resp.Status == ClientApprovalStatus.Approved
                ? (resp.Tasks.Count > 0
                    ? $" – {resp.Tasks.Count} Aufgabe(n) offen (der Dienst installiert sie)"
                    : " – keine offenen Aufgaben")
                : "";
            _liveStatus = $"Server-Status (live): {StatusText(resp.Status)} (geprüft {DateTime.Now:HH:mm:ss}){extra}";
        }
        catch (Exception ex)
        {
            _liveStatus = "Server-Status (live): nicht erreichbar – " + ex.Message;
        }
        RefreshStatus();
        RefreshPackages();
    }

    private void RefreshStatus()
    {
        AgentConfig cfg = AgentConfigStore.Load();
        AgentState st = AgentStateStore.Load();

        var sb = new StringBuilder();
        sb.AppendLine($"Registrierung:     {(cfg.IsRegistered ? "ja" : "nein")}");
        sb.AppendLine($"Server:            {(string.IsNullOrEmpty(cfg.ServerBaseUrl) ? "—" : cfg.ServerBaseUrl)}");
        sb.AppendLine($"Client-ID:         {(cfg.ClientId?.ToString() ?? "—")}");
        sb.AppendLine($"Rechner:           {ClientInfo.MachineName} ({ClientInfo.Domain})");
        sb.AppendLine($"Agent-Version:     {ClientInfo.AgentVersion}");
        sb.AppendLine();
        sb.AppendLine("— Dienst (letzter Stand) —");
        sb.AppendLine($"Freigabe-Status:   {StatusText(st.Status)}");
        sb.AppendLine($"Letzter Poll:      {Local(st.LastPollUtc)}");
        sb.AppendLine($"Poll-Intervall:    {st.PollIntervalSeconds} s");
        if (!string.IsNullOrEmpty(st.LastError))
            sb.AppendLine($"Letzter Fehler:    {st.LastError}");
        if (Local(st.LastPollUtc) == "—")
            sb.AppendLine("Hinweis:           Dienst hat noch nicht gepollt – läuft der Dienst „SoftwareDeploymentAgent\"?");

        if (!string.IsNullOrEmpty(_liveStatus))
        {
            sb.AppendLine();
            sb.AppendLine(_liveStatus);
        }

        txtStatus.Text = sb.ToString();
    }

    // ---- packages --------------------------------------------------------
    private void RefreshPackages()
    {
        AgentState st = AgentStateStore.Load();
        lvPackages.BeginUpdate();
        try
        {
            lvPackages.Items.Clear();
            foreach (AgentPackageState p in st.Packages.OrderBy(p => p.Name))
            {
                var item = new ListViewItem(p.Name);
                item.SubItems.Add(p.Version);
                item.SubItems.Add(StatusText(p.Status));
                item.SubItems.Add(Local(p.UpdatedUtc));
                item.SubItems.Add(p.Message ?? "");
                item.ForeColor = p.Status switch
                {
                    InstallResultStatus.Success => Color.FromArgb(22, 128, 60),
                    InstallResultStatus.Failed => Color.FromArgb(185, 28, 28),
                    _ => Color.Black,
                };
                lvPackages.Items.Add(item);
            }

            // Pakete, die laut letztem Server-Abgleich zugewiesen/offen sind, aber noch
            // nicht (in dieser Version) installiert wurden – so sieht man "kommt gleich"
            // statt einer leeren Liste.
            foreach (DeploymentTaskDto t in _pendingTasks)
            {
                bool alreadyInstalled = st.Packages.Any(p =>
                    p.PackageId == t.PackageId
                    && p.Status == InstallResultStatus.Success
                    && string.Equals(p.Version, t.Version, StringComparison.OrdinalIgnoreCase));
                if (alreadyInstalled) continue;

                bool uninstall = t.Operation == DeploymentOperation.Uninstall;
                var item = new ListViewItem(t.PackageName);
                item.SubItems.Add(t.Version);
                item.SubItems.Add(uninstall ? "Ausstehend – Deinstallation" : "Ausstehend – wird installiert");
                item.SubItems.Add("—");
                item.SubItems.Add(t.Force ? "forciert" : "zugewiesen");
                item.ForeColor = Color.FromArgb(180, 83, 9); // amber
                lvPackages.Items.Add(item);
            }
        }
        finally
        {
            lvPackages.EndUpdate();
        }
    }

    // ---- log -------------------------------------------------------------
    private void BtnLogRefresh_Click(object? sender, EventArgs e) => RefreshLog();

    private void RefreshLog()
    {
        txtLog.Lines = AgentLog.Tail(500).ToArray();
        txtLog.SelectionStart = txtLog.TextLength;
        txtLog.ScrollToCaret();
    }

    // ---- registration ----------------------------------------------------
    private async void BtnRegister_Click(object? sender, EventArgs e)
    {
        string url = txtServer.Text.Trim();
        string key = txtKey.Text.Trim();

        if (!url.StartsWith("https://", StringComparison.OrdinalIgnoreCase))
        {
            SetRegResult("Die Server-URL muss mit https:// beginnen (keine unverschlüsselte Verbindung).", true);
            return;
        }
        if (string.IsNullOrEmpty(key))
        {
            SetRegResult("Bitte den Installations-Key eingeben.", true);
            return;
        }

        btnRegister.Enabled = false;
        SetRegResult("Registrierung läuft…", false);
        try
        {
            var request = new ClientRegistrationRequest
            {
                MachineName = ClientInfo.MachineName,
                Domain = ClientInfo.Domain,
                OsVersion = ClientInfo.OsVersion,
                AgentVersion = ClientInfo.AgentVersion,
                EnrollmentKey = key,
            };

            using var api = new DeploymentApiClient(url);
            ClientRegistrationResponse resp = await api.RegisterAsync(request);

            AgentConfigStore.SaveRegistration(url, resp.ClientId, resp.ApiKey);
            txtKey.Text = "";

            SetRegResult(resp.Status == ClientApprovalStatus.Approved
                ? "Registriert und bereits freigegeben. Der Dienst beginnt beim nächsten Poll."
                : "Registriert. Warten auf Freigabe durch den Administrator am Server.", false);

            RefreshStatus();
        }
        catch (Exception ex)
        {
            SetRegResult("Registrierung fehlgeschlagen: " + ex.Message, true);
        }
        finally
        {
            btnRegister.Enabled = true;
        }
    }

    private void SetRegResult(string message, bool error)
    {
        lblRegResult.ForeColor = error ? Color.FromArgb(185, 28, 28) : Color.FromArgb(22, 128, 60);
        lblRegResult.Text = message;
        lblConfigInfo.Text = BuildConfigInfo();
    }

    private static string BuildConfigInfo()
    {
        AgentConfig cfg = AgentConfigStore.Load();
        return cfg.IsRegistered
            ? $"Aktuell registriert bei {cfg.ServerBaseUrl}\r\nClient-ID: {cfg.ClientId}"
            : "Noch nicht registriert.";
    }

    // ---- helpers ---------------------------------------------------------
    private static string StatusText(ClientApprovalStatus s) => s switch
    {
        ClientApprovalStatus.Approved => "Freigegeben",
        ClientApprovalStatus.Rejected => "Abgelehnt",
        _ => "Offen / warten auf Freigabe",
    };

    private static string StatusText(InstallResultStatus s) => s switch
    {
        InstallResultStatus.Success => "Erfolg",
        InstallResultStatus.Failed => "Fehler",
        InstallResultStatus.Skipped => "Übersprungen",
        InstallResultStatus.Running => "Läuft",
        InstallResultStatus.Deferred => "Verschoben (App offen)",
        _ => "Ausstehend",
    };

    private static string Local(DateTime utc)
        => utc == default
            ? "—"
            : DateTime.SpecifyKind(utc, DateTimeKind.Utc).ToLocalTime().ToString("dd.MM.yy HH:mm:ss");
}
