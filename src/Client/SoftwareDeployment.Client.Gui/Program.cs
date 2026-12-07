namespace SoftwareDeployment.Client.Gui;

internal static class Program
{
    [STAThread]
    private static void Main(string[] args)
    {
        // Notice mode: launched by the service (in the user's session) to show a
        // branded message to the logged-on user before a step runs. Short-lived, so
        // it runs in place (no shadow copy).
        //   SoftwareDeployment.Agent.Gui.exe --notice --title "<sender>" --text "<message>"
        if (args.Length > 0 && args[0].Equals("--notice", StringComparison.OrdinalIgnoreCase))
        {
            ApplicationConfiguration.Initialize();
            string title = GetArg(args, "--title") ?? "Hinweis";
            string text = GetArg(args, "--text") ?? "";
            MessageBox.Show(text, title, MessageBoxButtons.OK, MessageBoxIcon.Information);
            return;
        }

        // Run the window from a per-version shadow copy so the installed binaries are
        // never locked and the agent can self-update while the GUI is open. If we are
        // the installed ("master") instance this starts the shadow copy and returns
        // true, so we exit and free the install dir.
        if (!ShadowLauncher.IsShadowArg(args) && ShadowLauncher.TryRelaunchFromShadow(args))
            return;

        ApplicationConfiguration.Initialize();
        Application.Run(new MainForm());
    }

    private static string? GetArg(string[] args, string name)
    {
        for (int i = 0; i < args.Length - 1; i++)
            if (args[i].Equals(name, StringComparison.OrdinalIgnoreCase))
                return args[i + 1];
        return null;
    }
}
