namespace SoftwareDeployment.Client.Gui;

internal static class Program
{
    [STAThread]
    private static void Main(string[] args)
    {
        ApplicationConfiguration.Initialize();

        // Notice mode: launched by the service (in the user's session) to show a
        // branded message to the logged-on user before a step runs.
        //   SoftwareDeployment.Agent.Gui.exe --notice --title "<sender>" --text "<message>"
        if (args.Length > 0 && args[0].Equals("--notice", StringComparison.OrdinalIgnoreCase))
        {
            string title = GetArg(args, "--title") ?? "Hinweis";
            string text = GetArg(args, "--text") ?? "";
            MessageBox.Show(text, title, MessageBoxButtons.OK, MessageBoxIcon.Information);
            return;
        }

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
