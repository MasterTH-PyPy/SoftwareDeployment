namespace SoftwareDeployment.Client.Gui;

partial class MainForm
{
    private System.ComponentModel.IContainer components = null;

    private System.Windows.Forms.TabControl tabs;
    private System.Windows.Forms.TabPage tabStatus;
    private System.Windows.Forms.TabPage tabPackages;
    private System.Windows.Forms.TabPage tabDebug;
    private System.Windows.Forms.TabPage tabLog;
    private System.Windows.Forms.TabPage tabConfig;

    private System.Windows.Forms.Panel panelStatusBar;
    private System.Windows.Forms.Button btnStatusRefresh;
    private System.Windows.Forms.Button btnRunNow;
    private System.Windows.Forms.TextBox txtStatus;

    private System.Windows.Forms.ListView lvPackages;
    private System.Windows.Forms.ColumnHeader colPkgName;
    private System.Windows.Forms.ColumnHeader colPkgVersion;
    private System.Windows.Forms.ColumnHeader colPkgStatus;
    private System.Windows.Forms.ColumnHeader colPkgUpdated;
    private System.Windows.Forms.ColumnHeader colPkgMsg;
    private System.Windows.Forms.TabPage tabOptional;
    private System.Windows.Forms.ListView lvOptional;
    private System.Windows.Forms.ColumnHeader colOptName;
    private System.Windows.Forms.ColumnHeader colOptVersion;
    private System.Windows.Forms.ColumnHeader colOptStatus;
    private System.Windows.Forms.ColumnHeader colOptDesc;
    private System.Windows.Forms.Button btnInstallOptional;
    private System.Windows.Forms.Button btnRefreshOptional;
    private System.Windows.Forms.Label lblOptionalInfo;

    private System.Windows.Forms.Panel panelLogBar;
    private System.Windows.Forms.Button btnLogRefresh;
    private System.Windows.Forms.TextBox txtLog;

    private System.Windows.Forms.Panel panelDebugBar;
    private System.Windows.Forms.Label lblDebugPackage;
    private System.Windows.Forms.ComboBox cboDebugPackage;
    private System.Windows.Forms.Label lblDebugVersion;
    private System.Windows.Forms.ComboBox cboDebugVersion;
    private System.Windows.Forms.Button btnDebugRefresh;
    private System.Windows.Forms.Button btnDebugRun;
    private System.Windows.Forms.ListView lvDebugSteps;
    private System.Windows.Forms.ColumnHeader colDebugStep;
    private System.Windows.Forms.ColumnHeader colDebugPhase;
    private System.Windows.Forms.ColumnHeader colDebugExit;
    private System.Windows.Forms.ColumnHeader colDebugMsg;
    private System.Windows.Forms.ColumnHeader colDebugTime;
    private System.Windows.Forms.Label lblDebugResult;

    private System.Windows.Forms.Label lblServer;
    private System.Windows.Forms.TextBox txtServer;
    private System.Windows.Forms.Label lblKey;
    private System.Windows.Forms.TextBox txtKey;
    private System.Windows.Forms.Label lblFingerprint;
    private System.Windows.Forms.TextBox txtFingerprint;
    private System.Windows.Forms.Button btnRegister;
    private System.Windows.Forms.Label lblRegResult;
    private System.Windows.Forms.Label lblConfigInfo;

    protected override void Dispose(bool disposing)
    {
        if (disposing && components != null) components.Dispose();
        base.Dispose(disposing);
    }

    private void InitializeComponent()
    {
        this.tabs = new System.Windows.Forms.TabControl();
        this.tabStatus = new System.Windows.Forms.TabPage();
        this.txtStatus = new System.Windows.Forms.TextBox();
        this.panelStatusBar = new System.Windows.Forms.Panel();
        this.btnStatusRefresh = new System.Windows.Forms.Button();
        this.btnRunNow = new System.Windows.Forms.Button();
        this.tabPackages = new System.Windows.Forms.TabPage();
        this.lvPackages = new System.Windows.Forms.ListView();
        this.colPkgName = new System.Windows.Forms.ColumnHeader();
        this.colPkgVersion = new System.Windows.Forms.ColumnHeader();
        this.colPkgStatus = new System.Windows.Forms.ColumnHeader();
        this.colPkgUpdated = new System.Windows.Forms.ColumnHeader();
        this.colPkgMsg = new System.Windows.Forms.ColumnHeader();
        this.tabOptional = new System.Windows.Forms.TabPage();
        this.lvOptional = new System.Windows.Forms.ListView();
        this.colOptName = new System.Windows.Forms.ColumnHeader();
        this.colOptVersion = new System.Windows.Forms.ColumnHeader();
        this.colOptStatus = new System.Windows.Forms.ColumnHeader();
        this.colOptDesc = new System.Windows.Forms.ColumnHeader();
        this.btnInstallOptional = new System.Windows.Forms.Button();
        this.btnRefreshOptional = new System.Windows.Forms.Button();
        this.lblOptionalInfo = new System.Windows.Forms.Label();
        this.tabDebug = new System.Windows.Forms.TabPage();
        this.lvDebugSteps = new System.Windows.Forms.ListView();
        this.colDebugStep = new System.Windows.Forms.ColumnHeader();
        this.colDebugPhase = new System.Windows.Forms.ColumnHeader();
        this.colDebugExit = new System.Windows.Forms.ColumnHeader();
        this.colDebugMsg = new System.Windows.Forms.ColumnHeader();
        this.colDebugTime = new System.Windows.Forms.ColumnHeader();
        this.lblDebugResult = new System.Windows.Forms.Label();
        this.panelDebugBar = new System.Windows.Forms.Panel();
        this.lblDebugPackage = new System.Windows.Forms.Label();
        this.cboDebugPackage = new System.Windows.Forms.ComboBox();
        this.lblDebugVersion = new System.Windows.Forms.Label();
        this.cboDebugVersion = new System.Windows.Forms.ComboBox();
        this.btnDebugRefresh = new System.Windows.Forms.Button();
        this.btnDebugRun = new System.Windows.Forms.Button();
        this.tabLog = new System.Windows.Forms.TabPage();
        this.txtLog = new System.Windows.Forms.TextBox();
        this.panelLogBar = new System.Windows.Forms.Panel();
        this.btnLogRefresh = new System.Windows.Forms.Button();
        this.tabConfig = new System.Windows.Forms.TabPage();
        this.lblServer = new System.Windows.Forms.Label();
        this.txtServer = new System.Windows.Forms.TextBox();
        this.lblKey = new System.Windows.Forms.Label();
        this.txtKey = new System.Windows.Forms.TextBox();
        this.lblFingerprint = new System.Windows.Forms.Label();
        this.txtFingerprint = new System.Windows.Forms.TextBox();
        this.btnRegister = new System.Windows.Forms.Button();
        this.lblRegResult = new System.Windows.Forms.Label();
        this.lblConfigInfo = new System.Windows.Forms.Label();
        this.tabs.SuspendLayout();
        this.tabStatus.SuspendLayout();
        this.panelStatusBar.SuspendLayout();
        this.tabPackages.SuspendLayout();
        this.tabDebug.SuspendLayout();
        this.panelDebugBar.SuspendLayout();
        this.tabLog.SuspendLayout();
        this.panelLogBar.SuspendLayout();
        this.tabConfig.SuspendLayout();
        this.SuspendLayout();
        //
        // tabs
        //
        this.tabs.Controls.Add(this.tabStatus);
        this.tabs.Controls.Add(this.tabPackages);
        this.tabs.Controls.Add(this.tabOptional);
        this.tabs.Controls.Add(this.tabDebug);
        this.tabs.Controls.Add(this.tabLog);
        this.tabs.Controls.Add(this.tabConfig);
        this.tabs.Dock = System.Windows.Forms.DockStyle.Fill;
        this.tabs.Location = new System.Drawing.Point(0, 0);
        this.tabs.Name = "tabs";
        this.tabs.SelectedIndex = 0;
        this.tabs.Size = new System.Drawing.Size(820, 600);
        this.tabs.TabIndex = 0;
        //
        // tabStatus
        //
        this.tabStatus.Controls.Add(this.txtStatus);
        this.tabStatus.Controls.Add(this.panelStatusBar);
        this.tabStatus.Location = new System.Drawing.Point(4, 24);
        this.tabStatus.Name = "tabStatus";
        this.tabStatus.Padding = new System.Windows.Forms.Padding(10);
        this.tabStatus.Size = new System.Drawing.Size(812, 572);
        this.tabStatus.TabIndex = 0;
        this.tabStatus.Text = "Status";
        this.tabStatus.UseVisualStyleBackColor = true;
        //
        // txtStatus
        //
        this.txtStatus.BackColor = System.Drawing.Color.White;
        this.txtStatus.Dock = System.Windows.Forms.DockStyle.Fill;
        this.txtStatus.Font = new System.Drawing.Font("Consolas", 9.5F);
        this.txtStatus.Location = new System.Drawing.Point(10, 54);
        this.txtStatus.Multiline = true;
        this.txtStatus.Name = "txtStatus";
        this.txtStatus.ReadOnly = true;
        this.txtStatus.Size = new System.Drawing.Size(792, 508);
        this.txtStatus.TabIndex = 1;
        //
        // panelStatusBar
        //
        this.panelStatusBar.Controls.Add(this.btnStatusRefresh);
        this.panelStatusBar.Controls.Add(this.btnRunNow);
        this.panelStatusBar.Dock = System.Windows.Forms.DockStyle.Top;
        this.panelStatusBar.Location = new System.Drawing.Point(10, 10);
        this.panelStatusBar.Name = "panelStatusBar";
        this.panelStatusBar.Size = new System.Drawing.Size(792, 44);
        this.panelStatusBar.TabIndex = 0;
        //
        // btnStatusRefresh
        //
        this.btnStatusRefresh.Location = new System.Drawing.Point(0, 7);
        this.btnStatusRefresh.Name = "btnStatusRefresh";
        this.btnStatusRefresh.Size = new System.Drawing.Size(160, 30);
        this.btnStatusRefresh.TabIndex = 0;
        this.btnStatusRefresh.Text = "Aktualisieren";
        this.btnStatusRefresh.UseVisualStyleBackColor = true;
        this.btnStatusRefresh.Click += new System.EventHandler(this.BtnStatusRefresh_Click);
        //
        // btnRunNow
        //
        this.btnRunNow.Location = new System.Drawing.Point(170, 7);
        this.btnRunNow.Name = "btnRunNow";
        this.btnRunNow.Size = new System.Drawing.Size(180, 30);
        this.btnRunNow.TabIndex = 1;
        this.btnRunNow.Text = "Jetzt ausführen";
        this.btnRunNow.UseVisualStyleBackColor = true;
        this.btnRunNow.Click += new System.EventHandler(this.BtnRunNow_Click);
        //
        // tabPackages
        //
        this.tabPackages.Controls.Add(this.lvPackages);
        this.tabPackages.Location = new System.Drawing.Point(4, 24);
        this.tabPackages.Name = "tabPackages";
        this.tabPackages.Padding = new System.Windows.Forms.Padding(10);
        this.tabPackages.Size = new System.Drawing.Size(812, 572);
        this.tabPackages.TabIndex = 1;
        this.tabPackages.Text = "Pakete";
        this.tabPackages.UseVisualStyleBackColor = true;
        //
        // lvPackages
        //
        this.lvPackages.Columns.AddRange(new System.Windows.Forms.ColumnHeader[] {
            this.colPkgName,
            this.colPkgVersion,
            this.colPkgStatus,
            this.colPkgUpdated,
            this.colPkgMsg});
        this.lvPackages.Dock = System.Windows.Forms.DockStyle.Fill;
        this.lvPackages.FullRowSelect = true;
        this.lvPackages.GridLines = true;
        this.lvPackages.Location = new System.Drawing.Point(10, 10);
        this.lvPackages.Name = "lvPackages";
        this.lvPackages.Size = new System.Drawing.Size(792, 552);
        this.lvPackages.TabIndex = 0;
        this.lvPackages.UseCompatibleStateImageBehavior = false;
        this.lvPackages.View = System.Windows.Forms.View.Details;
        //
        // columns
        //
        this.colPkgName.Text = "Paket";
        this.colPkgName.Width = 220;
        this.colPkgVersion.Text = "Version";
        this.colPkgVersion.Width = 110;
        this.colPkgStatus.Text = "Status";
        this.colPkgStatus.Width = 110;
        this.colPkgUpdated.Text = "Aktualisiert";
        this.colPkgUpdated.Width = 140;
        this.colPkgMsg.Text = "Meldung";
        this.colPkgMsg.Width = 200;
        //
        // tabOptional
        //
        this.tabOptional.Controls.Add(this.lvOptional);
        this.tabOptional.Controls.Add(this.btnInstallOptional);
        this.tabOptional.Controls.Add(this.btnRefreshOptional);
        this.tabOptional.Controls.Add(this.lblOptionalInfo);
        this.tabOptional.Location = new System.Drawing.Point(4, 24);
        this.tabOptional.Name = "tabOptional";
        this.tabOptional.Padding = new System.Windows.Forms.Padding(10);
        this.tabOptional.Size = new System.Drawing.Size(812, 572);
        this.tabOptional.TabIndex = 5;
        this.tabOptional.Text = "Optionale Pakete";
        this.tabOptional.UseVisualStyleBackColor = true;
        //
        // lvOptional
        //
        this.lvOptional.Columns.AddRange(new System.Windows.Forms.ColumnHeader[] {
            this.colOptName,
            this.colOptVersion,
            this.colOptStatus,
            this.colOptDesc});
        this.lvOptional.FullRowSelect = true;
        this.lvOptional.GridLines = true;
        this.lvOptional.Location = new System.Drawing.Point(10, 10);
        this.lvOptional.MultiSelect = false;
        this.lvOptional.Name = "lvOptional";
        this.lvOptional.Size = new System.Drawing.Size(792, 502);
        this.lvOptional.TabIndex = 0;
        this.lvOptional.UseCompatibleStateImageBehavior = false;
        this.lvOptional.View = System.Windows.Forms.View.Details;
        this.colOptName.Text = "Paket";
        this.colOptName.Width = 220;
        this.colOptVersion.Text = "Version";
        this.colOptVersion.Width = 110;
        this.colOptStatus.Text = "Status";
        this.colOptStatus.Width = 140;
        this.colOptDesc.Text = "Beschreibung";
        this.colOptDesc.Width = 300;
        //
        // btnInstallOptional
        //
        this.btnInstallOptional.Location = new System.Drawing.Point(10, 522);
        this.btnInstallOptional.Name = "btnInstallOptional";
        this.btnInstallOptional.Size = new System.Drawing.Size(160, 32);
        this.btnInstallOptional.TabIndex = 1;
        this.btnInstallOptional.Text = "Installieren";
        this.btnInstallOptional.UseVisualStyleBackColor = true;
        this.btnInstallOptional.Click += new System.EventHandler(this.BtnInstallOptional_Click);
        //
        // btnRefreshOptional
        //
        this.btnRefreshOptional.Location = new System.Drawing.Point(180, 522);
        this.btnRefreshOptional.Name = "btnRefreshOptional";
        this.btnRefreshOptional.Size = new System.Drawing.Size(160, 32);
        this.btnRefreshOptional.TabIndex = 2;
        this.btnRefreshOptional.Text = "Jetzt abgleichen";
        this.btnRefreshOptional.UseVisualStyleBackColor = true;
        this.btnRefreshOptional.Click += new System.EventHandler(this.BtnRefreshOptional_Click);
        //
        // lblOptionalInfo
        //
        this.lblOptionalInfo.AutoSize = true;
        this.lblOptionalInfo.Location = new System.Drawing.Point(350, 531);
        this.lblOptionalInfo.Name = "lblOptionalInfo";
        this.lblOptionalInfo.Size = new System.Drawing.Size(0, 15);
        this.lblOptionalInfo.TabIndex = 3;
        //
        // tabDebug
        //
        this.tabDebug.Controls.Add(this.lvDebugSteps);
        this.tabDebug.Controls.Add(this.lblDebugResult);
        this.tabDebug.Controls.Add(this.panelDebugBar);
        this.tabDebug.Location = new System.Drawing.Point(4, 24);
        this.tabDebug.Name = "tabDebug";
        this.tabDebug.Padding = new System.Windows.Forms.Padding(10);
        this.tabDebug.Size = new System.Drawing.Size(812, 572);
        this.tabDebug.TabIndex = 4;
        this.tabDebug.Text = "Debug-Lauf";
        this.tabDebug.UseVisualStyleBackColor = true;
        //
        // panelDebugBar
        //
        this.panelDebugBar.Controls.Add(this.lblDebugPackage);
        this.panelDebugBar.Controls.Add(this.cboDebugPackage);
        this.panelDebugBar.Controls.Add(this.lblDebugVersion);
        this.panelDebugBar.Controls.Add(this.cboDebugVersion);
        this.panelDebugBar.Controls.Add(this.btnDebugRefresh);
        this.panelDebugBar.Controls.Add(this.btnDebugRun);
        this.panelDebugBar.Dock = System.Windows.Forms.DockStyle.Top;
        this.panelDebugBar.Location = new System.Drawing.Point(10, 10);
        this.panelDebugBar.Name = "panelDebugBar";
        this.panelDebugBar.Size = new System.Drawing.Size(792, 44);
        this.panelDebugBar.TabIndex = 0;
        //
        // lblDebugPackage
        //
        this.lblDebugPackage.AutoSize = true;
        this.lblDebugPackage.Location = new System.Drawing.Point(0, 12);
        this.lblDebugPackage.Name = "lblDebugPackage";
        this.lblDebugPackage.Size = new System.Drawing.Size(40, 15);
        this.lblDebugPackage.TabIndex = 0;
        this.lblDebugPackage.Text = "Paket:";
        //
        // cboDebugPackage
        //
        this.cboDebugPackage.DropDownStyle = System.Windows.Forms.ComboBoxStyle.DropDownList;
        this.cboDebugPackage.Location = new System.Drawing.Point(46, 8);
        this.cboDebugPackage.Name = "cboDebugPackage";
        this.cboDebugPackage.Size = new System.Drawing.Size(220, 23);
        this.cboDebugPackage.TabIndex = 1;
        this.cboDebugPackage.SelectedIndexChanged += new System.EventHandler(this.CboDebugPackage_SelectedIndexChanged);
        //
        // lblDebugVersion
        //
        this.lblDebugVersion.AutoSize = true;
        this.lblDebugVersion.Location = new System.Drawing.Point(276, 12);
        this.lblDebugVersion.Name = "lblDebugVersion";
        this.lblDebugVersion.Size = new System.Drawing.Size(55, 15);
        this.lblDebugVersion.TabIndex = 2;
        this.lblDebugVersion.Text = "Version:";
        //
        // cboDebugVersion
        //
        this.cboDebugVersion.DropDownStyle = System.Windows.Forms.ComboBoxStyle.DropDownList;
        this.cboDebugVersion.Location = new System.Drawing.Point(336, 8);
        this.cboDebugVersion.Name = "cboDebugVersion";
        this.cboDebugVersion.Size = new System.Drawing.Size(140, 23);
        this.cboDebugVersion.TabIndex = 3;
        //
        // btnDebugRefresh
        //
        this.btnDebugRefresh.Location = new System.Drawing.Point(486, 7);
        this.btnDebugRefresh.Name = "btnDebugRefresh";
        this.btnDebugRefresh.Size = new System.Drawing.Size(130, 30);
        this.btnDebugRefresh.TabIndex = 4;
        this.btnDebugRefresh.Text = "Katalog laden";
        this.btnDebugRefresh.UseVisualStyleBackColor = true;
        this.btnDebugRefresh.Click += new System.EventHandler(this.BtnDebugRefresh_Click);
        //
        // btnDebugRun
        //
        this.btnDebugRun.Location = new System.Drawing.Point(626, 7);
        this.btnDebugRun.Name = "btnDebugRun";
        this.btnDebugRun.Size = new System.Drawing.Size(160, 30);
        this.btnDebugRun.TabIndex = 5;
        this.btnDebugRun.Text = "Debug-Lauf starten";
        this.btnDebugRun.UseVisualStyleBackColor = true;
        this.btnDebugRun.Click += new System.EventHandler(this.BtnDebugRun_Click);
        //
        // lvDebugSteps
        //
        this.lvDebugSteps.Columns.AddRange(new System.Windows.Forms.ColumnHeader[] {
            this.colDebugStep,
            this.colDebugPhase,
            this.colDebugExit,
            this.colDebugMsg,
            this.colDebugTime});
        this.lvDebugSteps.Dock = System.Windows.Forms.DockStyle.Fill;
        this.lvDebugSteps.FullRowSelect = true;
        this.lvDebugSteps.GridLines = true;
        this.lvDebugSteps.Location = new System.Drawing.Point(10, 54);
        this.lvDebugSteps.Name = "lvDebugSteps";
        this.lvDebugSteps.Size = new System.Drawing.Size(792, 478);
        this.lvDebugSteps.TabIndex = 1;
        this.lvDebugSteps.UseCompatibleStateImageBehavior = false;
        this.lvDebugSteps.View = System.Windows.Forms.View.Details;
        //
        // debug columns
        //
        this.colDebugStep.Text = "Schritt";
        this.colDebugStep.Width = 180;
        this.colDebugPhase.Text = "Status";
        this.colDebugPhase.Width = 150;
        this.colDebugExit.Text = "Exitcode";
        this.colDebugExit.Width = 80;
        this.colDebugMsg.Text = "Meldung";
        this.colDebugMsg.Width = 290;
        this.colDebugTime.Text = "Zeit";
        this.colDebugTime.Width = 70;
        //
        // lblDebugResult
        //
        this.lblDebugResult.Dock = System.Windows.Forms.DockStyle.Bottom;
        this.lblDebugResult.Location = new System.Drawing.Point(10, 532);
        this.lblDebugResult.Name = "lblDebugResult";
        this.lblDebugResult.Padding = new System.Windows.Forms.Padding(0, 6, 0, 0);
        this.lblDebugResult.Size = new System.Drawing.Size(792, 30);
        this.lblDebugResult.TabIndex = 2;
        this.lblDebugResult.Text = "Paket und Version wählen, dann „Debug-Lauf starten“. Benötigt Administratorrechte.";
        //
        // tabLog
        //
        this.tabLog.Controls.Add(this.txtLog);
        this.tabLog.Controls.Add(this.panelLogBar);
        this.tabLog.Location = new System.Drawing.Point(4, 24);
        this.tabLog.Name = "tabLog";
        this.tabLog.Padding = new System.Windows.Forms.Padding(10);
        this.tabLog.Size = new System.Drawing.Size(812, 572);
        this.tabLog.TabIndex = 2;
        this.tabLog.Text = "Protokoll";
        this.tabLog.UseVisualStyleBackColor = true;
        //
        // txtLog
        //
        this.txtLog.BackColor = System.Drawing.Color.White;
        this.txtLog.Dock = System.Windows.Forms.DockStyle.Fill;
        this.txtLog.Font = new System.Drawing.Font("Consolas", 8.75F);
        this.txtLog.Location = new System.Drawing.Point(10, 54);
        this.txtLog.Multiline = true;
        this.txtLog.Name = "txtLog";
        this.txtLog.ReadOnly = true;
        this.txtLog.ScrollBars = System.Windows.Forms.ScrollBars.Both;
        this.txtLog.Size = new System.Drawing.Size(792, 508);
        this.txtLog.TabIndex = 1;
        this.txtLog.WordWrap = false;
        //
        // panelLogBar
        //
        this.panelLogBar.Controls.Add(this.btnLogRefresh);
        this.panelLogBar.Dock = System.Windows.Forms.DockStyle.Top;
        this.panelLogBar.Location = new System.Drawing.Point(10, 10);
        this.panelLogBar.Name = "panelLogBar";
        this.panelLogBar.Size = new System.Drawing.Size(792, 44);
        this.panelLogBar.TabIndex = 0;
        //
        // btnLogRefresh
        //
        this.btnLogRefresh.Location = new System.Drawing.Point(0, 7);
        this.btnLogRefresh.Name = "btnLogRefresh";
        this.btnLogRefresh.Size = new System.Drawing.Size(160, 30);
        this.btnLogRefresh.TabIndex = 0;
        this.btnLogRefresh.Text = "Protokoll aktualisieren";
        this.btnLogRefresh.UseVisualStyleBackColor = true;
        this.btnLogRefresh.Click += new System.EventHandler(this.BtnLogRefresh_Click);
        //
        // tabConfig
        //
        this.tabConfig.Controls.Add(this.lblConfigInfo);
        this.tabConfig.Controls.Add(this.lblRegResult);
        this.tabConfig.Controls.Add(this.btnRegister);
        this.tabConfig.Controls.Add(this.txtFingerprint);
        this.tabConfig.Controls.Add(this.lblFingerprint);
        this.tabConfig.Controls.Add(this.txtKey);
        this.tabConfig.Controls.Add(this.lblKey);
        this.tabConfig.Controls.Add(this.txtServer);
        this.tabConfig.Controls.Add(this.lblServer);
        this.tabConfig.Location = new System.Drawing.Point(4, 24);
        this.tabConfig.Name = "tabConfig";
        this.tabConfig.Padding = new System.Windows.Forms.Padding(14);
        this.tabConfig.Size = new System.Drawing.Size(812, 572);
        this.tabConfig.TabIndex = 3;
        this.tabConfig.Text = "Konfiguration";
        this.tabConfig.UseVisualStyleBackColor = true;
        //
        // lblServer
        //
        this.lblServer.AutoSize = true;
        this.lblServer.Location = new System.Drawing.Point(14, 21);
        this.lblServer.Name = "lblServer";
        this.lblServer.Size = new System.Drawing.Size(120, 15);
        this.lblServer.TabIndex = 0;
        this.lblServer.Text = "Server-URL (HTTPS):";
        //
        // txtServer
        //
        this.txtServer.Location = new System.Drawing.Point(200, 18);
        this.txtServer.Name = "txtServer";
        this.txtServer.PlaceholderText = "https://deployment.example.local:8443";
        this.txtServer.Size = new System.Drawing.Size(440, 23);
        this.txtServer.TabIndex = 1;
        //
        // lblKey
        //
        this.lblKey.AutoSize = true;
        this.lblKey.Location = new System.Drawing.Point(14, 57);
        this.lblKey.Name = "lblKey";
        this.lblKey.Size = new System.Drawing.Size(103, 15);
        this.lblKey.TabIndex = 2;
        this.lblKey.Text = "Installations-Key:";
        //
        // txtKey
        //
        this.txtKey.Location = new System.Drawing.Point(200, 54);
        this.txtKey.Name = "txtKey";
        this.txtKey.Size = new System.Drawing.Size(440, 23);
        this.txtKey.TabIndex = 3;
        //
        // lblFingerprint
        //
        this.lblFingerprint.AutoSize = true;
        this.lblFingerprint.Location = new System.Drawing.Point(14, 93);
        this.lblFingerprint.Name = "lblFingerprint";
        this.lblFingerprint.Size = new System.Drawing.Size(170, 15);
        this.lblFingerprint.TabIndex = 4;
        this.lblFingerprint.Text = "Server-Fingerprint (optional):";
        //
        // txtFingerprint
        //
        this.txtFingerprint.Location = new System.Drawing.Point(200, 90);
        this.txtFingerprint.Name = "txtFingerprint";
        this.txtFingerprint.PlaceholderText = "SHA-256, z. B. AB:CD:… (leer = nur vertraute Zertifikate)";
        this.txtFingerprint.Size = new System.Drawing.Size(440, 23);
        this.txtFingerprint.TabIndex = 5;
        //
        // btnRegister
        //
        this.btnRegister.Location = new System.Drawing.Point(200, 126);
        this.btnRegister.Name = "btnRegister";
        this.btnRegister.Size = new System.Drawing.Size(160, 32);
        this.btnRegister.TabIndex = 6;
        this.btnRegister.Text = "Registrieren";
        this.btnRegister.UseVisualStyleBackColor = true;
        this.btnRegister.Click += new System.EventHandler(this.BtnRegister_Click);
        //
        // lblRegResult
        //
        this.lblRegResult.AutoSize = true;
        this.lblRegResult.Location = new System.Drawing.Point(14, 176);
        this.lblRegResult.Name = "lblRegResult";
        this.lblRegResult.Size = new System.Drawing.Size(0, 15);
        this.lblRegResult.TabIndex = 7;
        //
        // lblConfigInfo
        //
        this.lblConfigInfo.AutoSize = true;
        this.lblConfigInfo.Location = new System.Drawing.Point(14, 216);
        this.lblConfigInfo.Name = "lblConfigInfo";
        this.lblConfigInfo.Size = new System.Drawing.Size(0, 15);
        this.lblConfigInfo.TabIndex = 8;
        //
        // MainForm
        //
        this.AutoScaleDimensions = new System.Drawing.SizeF(7F, 15F);
        this.AutoScaleMode = System.Windows.Forms.AutoScaleMode.Font;
        this.ClientSize = new System.Drawing.Size(820, 600);
        this.Controls.Add(this.tabs);
        this.Font = new System.Drawing.Font("Segoe UI", 9F);
        this.MinimumSize = new System.Drawing.Size(700, 520);
        this.Name = "MainForm";
        this.StartPosition = System.Windows.Forms.FormStartPosition.CenterScreen;
        this.Text = "Software Deployment Agent";
        this.tabs.ResumeLayout(false);
        this.tabStatus.ResumeLayout(false);
        this.tabStatus.PerformLayout();
        this.panelStatusBar.ResumeLayout(false);
        this.tabPackages.ResumeLayout(false);
        this.tabDebug.ResumeLayout(false);
        this.panelDebugBar.ResumeLayout(false);
        this.panelDebugBar.PerformLayout();
        this.tabLog.ResumeLayout(false);
        this.tabLog.PerformLayout();
        this.panelLogBar.ResumeLayout(false);
        this.tabConfig.ResumeLayout(false);
        this.tabConfig.PerformLayout();
        this.ResumeLayout(false);
    }
}
