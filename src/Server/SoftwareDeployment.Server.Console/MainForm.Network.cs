using SoftwareDeployment.Shared;

namespace SoftwareDeployment.Server.Console;

/// <summary>Tab "Netzwerk": listen address/ports and the emergency reset of the IP restriction.</summary>
public partial class MainForm
{
    private readonly ComboBox _cmbBind = new() { Location = new Point(200, 53), Width = 330 };
    private readonly NumericUpDown _numHttps = new() { Location = new Point(200, 89), Width = 100, Minimum = 1, Maximum = 65535 };
    private readonly NumericUpDown _numHttp = new() { Location = new Point(200, 125), Width = 100, Minimum = 1, Maximum = 65535 };

    private void InitializeNetworkTab()
    {
        var tab = new TabPage("Netzwerk") { Padding = new Padding(14), UseVisualStyleBackColor = true };
        var btnSave = new Button { Text = "Speichern && Dienst neu starten", Location = new Point(14, 166), Size = new Size(230, 32) };
        var btnClear = new Button { Text = "IP-Beschränkung aufheben", Location = new Point(14, 270), Size = new Size(230, 32) };
        btnSave.Click += (_, _) => SaveBinding();
        btnClear.Click += (_, _) => ClearIpFilter();

        tab.Controls.AddRange(new Control[]
        {
            Text(14, 14, "Adresse und Ports, auf denen der Server lauscht. 0.0.0.0 = alle Netzwerkkarten, 127.0.0.1 = nur dieser Rechner."),
            Text(14, 56, "IP-Adresse:"), _cmbBind,
            Text(14, 92, "HTTPS-Port:"), _numHttps,
            Text(14, 128, "HTTP-Port (leitet nur weiter):"), _numHttp,
            btnSave,
            Text(14, 220, "Notfall: Falls die IP-Beschränkung aus den Web-Einstellungen dich ausgesperrt hat, löscht dieser Knopf\r\nbeide Listen. Wirkt nach spätestens 15 Sekunden, ohne Neustart."),
            btnClear,
        });
        tabs.TabPages.Add(tab);
        tab.Enter += (_, _) => LoadBinding();

        static Label Text(int x, int y, string text) => new() { AutoSize = true, Location = new Point(x, y), Text = text };
    }

    private void LoadBinding()
    {
        try
        {
            ServerBinding b = NetworkConfig.Load(ServerDir);
            _cmbBind.Items.Clear();
            _cmbBind.Items.AddRange(NetworkConfig.LocalAddresses().ToArray<object>());
            _cmbBind.Text = b.Address;
            _numHttps.Value = b.HttpsPort;
            _numHttp.Value = b.HttpPort;
        }
        catch (Exception ex)
        {
            Log("FEHLER: Netzwerk-Konfiguration nicht lesbar: " + ex.Message);
        }
    }

    private void SaveBinding()
    {
        try
        {
            var b = new ServerBinding(_cmbBind.Text.Trim(), (int)_numHttps.Value, (int)_numHttp.Value);
            ServerBinding old = NetworkConfig.Load(ServerDir);
            Log("OK: Gespeichert in " + NetworkConfig.Save(ServerDir, b));

            (bool fwOk, string fwLog) = NetworkConfig.UpdateFirewall(b.HttpsPort);
            Log((fwOk ? "OK: Firewall-Regel für Port " + b.HttpsPort + " gesetzt. " : "FEHLER: Firewall-Regel: ") + fwLog);

            if (ServiceManager.IsInstalled(DeploymentConstants.ServerServiceName))
            {
                ServiceAction(ServiceManager.Stop);
                ServiceAction(ServiceManager.Start);
            }
            else
            {
                Log("Hinweis: Dienst nicht installiert - die Einstellung gilt ab dem nächsten Serverstart.");
            }

            if (old.HttpsPort != b.HttpsPort || old.Address != b.Address)
                Log("WICHTIG: Bereits installierte Agents nutzen weiter ihre bisherige Server-URL. Passt sie nicht mehr, "
                    + "erreichen sie den Server nicht. Auch die öffentliche Server-URL in den Web-Einstellungen prüfen.");
        }
        catch (Exception ex)
        {
            Log("FEHLER: " + ex.Message);
        }
    }

    private void ClearIpFilter()
    {
        if (MessageBox.Show("IP-Beschränkung für Clients und Web-Interface aufheben?", "Bestätigen",
                MessageBoxButtons.YesNo, MessageBoxIcon.Question) != DialogResult.Yes) return;
        try
        {
            Log(NetworkConfig.ClearIpFilter(ServerDir)
                ? "OK: IP-Beschränkung aufgehoben."
                : "Hinweis: Keine Einstellungen in der Datenbank gefunden.");
        }
        catch (Exception ex)
        {
            Log("FEHLER: " + ex.Message);
        }
    }
}
