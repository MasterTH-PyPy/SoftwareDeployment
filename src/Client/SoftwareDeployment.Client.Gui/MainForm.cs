using System.Security.Principal;
using System.Text;
using SoftwareDeployment.Client.Core;
using SoftwareDeployment.Shared;
using SoftwareDeployment.Shared.Contracts;

namespace SoftwareDeployment.Client.Gui;

public partial class MainForm : Form
{
    private readonly System.Windows.Forms.Timer _timer;
    private string _optionalSignature = "";
    private string _liveStatus = "";
    private List<DeploymentTaskDto> _pendingTasks = new();

    public MainForm()
    {
        InitializeComponent();

        AgentConfig cfg = AgentConfigStore.Load();
        txtServer.Text = cfg.ServerBaseUrl;
        txtFingerprint.Text = cfg.PinnedServerCertSha256 ?? "";

        AttachCopyMenu(lvDebugSteps);
        AttachCopyMenu(lvPackages);

        // White-label: window title from the assembly Product name (set per customer
        // at build time via -p:Product / build-client.ps1 -ProductName).
        Text = ResolveProductName();

        _timer = new System.Windows.Forms.Timer { Interval = 3000 };
        _timer.Tick += (_, _) => { RefreshStatus(); RefreshPackages(); RefreshOptional(); };

        Load += async (_, _) =>
        {
            RefreshStatus();
            RefreshPackages();
            RefreshOptional();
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
            _liveStatus = $"Sofort-Ausführung angestoßen ({DateTime.Now:HH:mm:ss}) – der Dienst pollt jetzt.";
        }
        catch (UnauthorizedAccessException)
        {
            _liveStatus = "Sofort-Ausführung benötigt Administratorrechte (GUI als Administrator starten).";
        }
        catch (WaitHandleCannotBeOpenedException)
        {
            _liveStatus = "Sofort-Ausführung nicht möglich – läuft der Agent-Dienst?";
        }
        catch (Exception ex)
        {
            _liveStatus = "Sofort-Ausführung fehlgeschlagen: " + ex.Message;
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
            using var api = new DeploymentApiClient(cfg.ServerBaseUrl, cfg.ClientId, apiKey, cfg.PinnedServerCertSha256);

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

    // ---- optional (self-service) packages --------------------------------
    private void RefreshOptional()
    {
        AgentState st = AgentStateStore.Load();

        // Rebuild tiles only when the catalog/install state actually changed, so the
        // 3s timer doesn't thrash (and leak icon images) on every tick.
        string signature = string.Join("|", st.OptionalPackages
            .OrderBy(o => o.PackageId)
            .Select(o => $"{o.PackageId}:{o.Version}:{o.IconPath}:" +
                         (st.Packages.Any(p => p.PackageId == o.PackageId && p.Status == InstallResultStatus.Success && p.Version == o.Version) ? "1" : "0")));
        if (signature == _optionalSignature) return;
        _optionalSignature = signature;

        flpOptional.SuspendLayout();
        try
        {
            foreach (Control old in flpOptional.Controls)
            {
                foreach (Control child in old.Controls)
                    if (child is PictureBox pb && pb.Image is not null) pb.Image.Dispose();
                old.Dispose();
            }
            flpOptional.Controls.Clear();

            foreach (AgentOptionalPackage o in st.OptionalPackages.OrderBy(o => o.Name))
            {
                AgentPackageState? installed = st.Packages.FirstOrDefault(p => p.PackageId == o.PackageId);
                bool isInstalled = installed is { Status: InstallResultStatus.Success }
                                   && string.Equals(installed.Version, o.Version, StringComparison.OrdinalIgnoreCase);
                flpOptional.Controls.Add(BuildOptionalTile(o, isInstalled, installed?.Version));
            }

            if (flpOptional.Controls.Count == 0)
                flpOptional.Controls.Add(new Label
                {
                    Text = "Keine optionalen Pakete verfügbar.",
                    AutoSize = true,
                    ForeColor = Color.Gray,
                    Margin = new Padding(8),
                });
        }
        finally
        {
            flpOptional.ResumeLayout();
        }
    }

    private Control BuildOptionalTile(AgentOptionalPackage o, bool isInstalled, string? installedVersion)
    {
        var tile = new Panel
        {
            Width = 150,
            Height = 172,
            Margin = new Padding(8),
            BorderStyle = BorderStyle.FixedSingle,
        };

        var pic = new PictureBox
        {
            Size = new Size(64, 64),
            Location = new Point((tile.Width - 64) / 2, 12),
            SizeMode = PictureBoxSizeMode.Zoom,
        };
        try
        {
            if (!string.IsNullOrEmpty(o.IconPath) && File.Exists(o.IconPath))
            {
                // Copy into a bitmap so the icon file is not left locked. For .ico pick
                // the ~64px frame so the tile stays crisp instead of a tiny 16/32px one.
                if (o.IconPath.EndsWith(".ico", StringComparison.OrdinalIgnoreCase))
                {
                    using var ico = new Icon(o.IconPath, new Size(64, 64));
                    pic.Image = ico.ToBitmap();
                }
                else
                {
                    using var tmp = Image.FromFile(o.IconPath);
                    pic.Image = new Bitmap(tmp);
                }
            }
        }
        catch { /* ignore an unreadable icon */ }

        var name = new Label
        {
            Text = o.Name,
            AutoEllipsis = true,
            TextAlign = ContentAlignment.MiddleCenter,
            Location = new Point(6, 82),
            Size = new Size(tile.Width - 12, 34),
        };
        var status = new Label
        {
            Text = isInstalled ? $"Installiert ({installedVersion})" : $"v{o.Version}",
            TextAlign = ContentAlignment.MiddleCenter,
            ForeColor = isInstalled ? Color.FromArgb(22, 128, 60) : Color.Gray,
            Location = new Point(6, 118),
            Size = new Size(tile.Width - 12, 18),
        };
        var btn = new Button
        {
            Text = isInstalled ? "Installiert" : "Installieren",
            Enabled = !isInstalled,
            Location = new Point(12, 140),
            Size = new Size(tile.Width - 24, 26),
        };

        int packageId = o.PackageId;
        string pkgName = o.Name;
        void Install(object? s, EventArgs e) => InstallOptional(packageId, pkgName);
        btn.Click += Install;
        if (!isInstalled)
        {
            pic.Cursor = Cursors.Hand;
            pic.Click += Install;
            name.Cursor = Cursors.Hand;
            name.Click += Install;
        }

        tile.Controls.Add(pic);
        tile.Controls.Add(name);
        tile.Controls.Add(status);
        tile.Controls.Add(btn);
        return tile;
    }

    private void InstallOptional(int packageId, string name)
    {
        try
        {
            OptionalRequests.Write(packageId);
            lblOptionalInfo.ForeColor = Color.FromArgb(22, 128, 60);
            lblOptionalInfo.Text = $"'{name}' wird installiert …";
        }
        catch (Exception ex)
        {
            lblOptionalInfo.ForeColor = Color.FromArgb(185, 28, 28);
            lblOptionalInfo.Text = "Anforderung fehlgeschlagen: " + ex.Message;
        }
    }

    private void BtnRefreshOptional_Click(object? sender, EventArgs e)
    {
        try
        {
            OptionalRequests.Wake();
            lblOptionalInfo.ForeColor = Color.FromArgb(22, 128, 60);
            lblOptionalInfo.Text = "Abgleich angestoßen …";
        }
        catch (Exception ex)
        {
            lblOptionalInfo.ForeColor = Color.FromArgb(185, 28, 28);
            lblOptionalInfo.Text = "Abgleich fehlgeschlagen: " + ex.Message;
        }
        _optionalSignature = ""; // force a rebuild
        RefreshOptional();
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
        string? pin = CertPinning.Normalize(txtFingerprint.Text);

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

        // Persist the pin (or clear it when the field is empty) before the TLS call,
        // so the service uses the same trust decision on later polls.
        AgentConfigStore.SavePin(pin);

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

            using var api = new DeploymentApiClient(url, pinnedSha256: pin);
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

    // ---- Debug-Lauf (see docs/architecture.md) ----------------------------
    // Lets an admin standing at the client run ANY package version directly,
    // bypassing IsEnabled ("Rollout deaktiviert")/assignment/window/rollout —
    // typically to test a disabled package on this one machine before turning
    // it back on for everyone. Requires local Administrator rights, same bar
    // as "Jetzt ausführen" above; a test run never touches the installed
    // package list on the Status/Pakete tabs.

    private DebugCatalogResponse? _debugCatalog;

    private async void BtnDebugRefresh_Click(object? sender, EventArgs e)
    {
        if (!IsElevated())
        {
            SetDebugResult("Debug-Lauf benötigt Administratorrechte (GUI als Administrator starten).", true);
            return;
        }

        AgentConfig cfg = AgentConfigStore.Load();
        if (!cfg.IsRegistered)
        {
            SetDebugResult("Nicht registriert – zuerst im Tab „Konfiguration\" registrieren.", true);
            return;
        }

        btnDebugRefresh.Enabled = false;
        SetDebugResult("Katalog wird geladen …", false);
        try
        {
            string apiKey = AgentConfigStore.GetApiKey(cfg)!;
            using var api = new DeploymentApiClient(cfg.ServerBaseUrl, cfg.ClientId, apiKey, cfg.PinnedServerCertSha256);
            _debugCatalog = await api.GetDebugCatalogAsync();

            cboDebugPackage.Items.Clear();
            cboDebugVersion.Items.Clear();
            foreach (DebugPackageDto p in _debugCatalog.Packages)
                cboDebugPackage.Items.Add(new DebugPackageItem(p));
            if (cboDebugPackage.Items.Count > 0)
                cboDebugPackage.SelectedIndex = 0;

            SetDebugResult($"{_debugCatalog.Packages.Count} Paket(e) geladen.", false);
        }
        catch (Exception ex)
        {
            SetDebugResult("Katalog konnte nicht geladen werden: " + ex.Message, true);
        }
        finally
        {
            btnDebugRefresh.Enabled = true;
        }
    }

    private void CboDebugPackage_SelectedIndexChanged(object? sender, EventArgs e)
    {
        cboDebugVersion.Items.Clear();
        if (cboDebugPackage.SelectedItem is DebugPackageItem item)
        {
            foreach (DebugVersionDto v in item.Package.Versions)
                cboDebugVersion.Items.Add(new DebugVersionItem(v));
            if (cboDebugVersion.Items.Count > 0)
                cboDebugVersion.SelectedIndex = 0;
        }
    }

    private async void BtnDebugRun_Click(object? sender, EventArgs e)
    {
        if (!IsElevated())
        {
            SetDebugResult("Debug-Lauf benötigt Administratorrechte (GUI als Administrator starten).", true);
            return;
        }
        if (cboDebugPackage.SelectedItem is not DebugPackageItem pkgItem
            || cboDebugVersion.SelectedItem is not DebugVersionItem verItem)
        {
            SetDebugResult("Bitte zuerst den Katalog laden und Paket + Version wählen.", true);
            return;
        }

        AgentConfig cfg = AgentConfigStore.Load();
        if (!cfg.IsRegistered)
        {
            SetDebugResult("Nicht registriert.", true);
            return;
        }

        btnDebugRun.Enabled = false;
        btnDebugRefresh.Enabled = false;
        lvDebugSteps.Items.Clear();
        SetDebugResult($"Debug-Lauf von „{pkgItem.Package.PackageName}\" {verItem.Version.Version} gestartet …", false);
        AgentLog.Info($"Debug-Lauf gestartet: {pkgItem.Package.PackageName} {verItem.Version.Version}.");

        try
        {
            string apiKey = AgentConfigStore.GetApiKey(cfg)!;
            using var api = new DeploymentApiClient(cfg.ServerBaseUrl, cfg.ClientId, apiKey, cfg.PinnedServerCertSha256);

            DeploymentTaskDto task = await api.GetDebugTaskAsync(pkgItem.Package.PackageId, verItem.Version.Version);
            var runner = new InstallRunner(api);

            // RunAsync resumes on this (UI) thread's synchronization context after
            // every await, so AppendDebugStep can touch the ListView directly.
            InstallResultDto result = await runner.RunAsync(task, CancellationToken.None, AppendDebugStep);

            bool ok = result.Status == InstallResultStatus.Success;
            SetDebugResult(
                $"Ergebnis: {StatusText(result.Status)} (Exitcode {result.ExitCode?.ToString() ?? "—"}) – {DateTime.Now:HH:mm:ss}",
                !ok);

            // Logged on the server as a "Debug-Lauf" for traceability; never
            // touches this client's recorded package state (see Reporting.cs).
            try
            {
                await api.ReportAsync(new InstallReportRequest { Results = new List<InstallResultDto> { result } });
            }
            catch (Exception ex)
            {
                AgentLog.Warn("Debug-Lauf-Meldung an Server fehlgeschlagen: " + ex.Message);
            }
        }
        catch (Exception ex)
        {
            SetDebugResult("Debug-Lauf fehlgeschlagen: " + ex.Message, true);
            AgentLog.Error("Debug-Lauf fehlgeschlagen: " + ex.Message);
        }
        finally
        {
            btnDebugRun.Enabled = true;
            btnDebugRefresh.Enabled = true;
        }
    }

    /// <summary>Appends or updates (if this step already has a row) one live
    /// progress event in the step list, so the admin sees per-step what the
    /// agent is doing right now instead of only the final aggregate result.</summary>
    private void AppendDebugStep(DebugStepProgress p)
    {
        var item = new ListViewItem($"{p.StepIndex}/{p.StepCount} {p.StepName}") { Tag = p.StepIndex };
        item.SubItems.Add(p.Phase);
        item.SubItems.Add(p.ExitCode?.ToString() ?? "—");
        item.SubItems.Add(p.Message ?? "");
        item.SubItems.Add(p.AtUtc.ToLocalTime().ToString("HH:mm:ss"));
        item.ForeColor = p.Phase switch
        {
            "OK" => Color.FromArgb(22, 128, 60),
            "Fehlgeschlagen" => Color.FromArgb(185, 28, 28),
            "Timeout – weiter" => Color.FromArgb(180, 83, 9),
            _ => Color.Black,
        };

        ListViewItem? existing = lvDebugSteps.Items.Cast<ListViewItem>()
            .FirstOrDefault(li => li.Tag is int idx && idx == p.StepIndex);
        if (existing is not null)
        {
            int pos = existing.Index;
            lvDebugSteps.Items.RemoveAt(pos);
            lvDebugSteps.Items.Insert(pos, item);
        }
        else
        {
            lvDebugSteps.Items.Add(item);
        }
        item.EnsureVisible();
    }

    private void SetDebugResult(string message, bool error)
    {
        lblDebugResult.ForeColor = error ? Color.FromArgb(185, 28, 28) : Color.FromArgb(22, 128, 60);
        lblDebugResult.Text = message;
    }

    // ---- copyable list entries -------------------------------------------
    // The "Meldung" column is often truncated on screen but the full text lives
    // in the sub-item, so copy makes the complete message/path available.
    private void AttachCopyMenu(ListView lv)
    {
        lv.FullRowSelect = true;

        var menu = new ContextMenuStrip();
        var copyMsg = new ToolStripMenuItem("Meldung kopieren");
        copyMsg.Click += (_, _) => CopyColumn(lv, "Meldung");
        var copyRow = new ToolStripMenuItem("Ganze Zeile kopieren");
        copyRow.Click += (_, _) => CopyRow(lv);
        menu.Items.Add(copyMsg);
        menu.Items.Add(copyRow);
        lv.ContextMenuStrip = menu;

        lv.KeyDown += (_, e) =>
        {
            if (e.Control && e.KeyCode == Keys.C)
            {
                CopyRow(lv);
                e.Handled = true;
                e.SuppressKeyPress = true;
            }
        };
    }

    private static void CopyColumn(ListView lv, string header)
    {
        if (lv.SelectedItems.Count == 0) return;

        int col = -1;
        for (int i = 0; i < lv.Columns.Count; i++)
            if (string.Equals(lv.Columns[i].Text, header, StringComparison.OrdinalIgnoreCase)) { col = i; break; }
        if (col < 0) return;

        var sb = new System.Text.StringBuilder();
        foreach (ListViewItem it in lv.SelectedItems)
            if (col < it.SubItems.Count) sb.AppendLine(it.SubItems[col].Text);
        SetClipboard(sb.ToString().TrimEnd());
    }

    private static void CopyRow(ListView lv)
    {
        if (lv.SelectedItems.Count == 0) return;

        var sb = new System.Text.StringBuilder();
        foreach (ListViewItem it in lv.SelectedItems)
        {
            var parts = new List<string>();
            foreach (ListViewItem.ListViewSubItem si in it.SubItems) parts.Add(si.Text);
            sb.AppendLine(string.Join("\t", parts));
        }
        SetClipboard(sb.ToString().TrimEnd());
    }

    private static void SetClipboard(string text)
    {
        if (string.IsNullOrEmpty(text)) return;
        try { Clipboard.SetText(text); }
        catch { /* clipboard temporarily unavailable */ }
    }

    private static string ResolveProductName()
    {
        var asm = System.Reflection.Assembly.GetEntryAssembly();
        if (asm is not null)
        {
            object[] attrs = asm.GetCustomAttributes(typeof(System.Reflection.AssemblyProductAttribute), false);
            if (attrs.Length > 0 && attrs[0] is System.Reflection.AssemblyProductAttribute p
                && !string.IsNullOrWhiteSpace(p.Product))
                return p.Product;
        }
        return "Software Deployment Agent";
    }

    private static bool IsElevated()
    {
        using WindowsIdentity identity = WindowsIdentity.GetCurrent();
        var principal = new WindowsPrincipal(identity);
        return principal.IsInRole(WindowsBuiltInRole.Administrator);
    }

    private sealed record DebugPackageItem(DebugPackageDto Package)
    {
        public override string ToString()
            => Package.PackageName + (Package.IsEnabled ? "" : " (Rollout deaktiviert)");
    }

    private sealed record DebugVersionItem(DebugVersionDto Version)
    {
        public override string ToString()
            => Version.Version + (Version.IsCurrent ? " (aktuell)" : "");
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
