namespace SoftwareDeployment.Client.Gui;

internal static class Program
{
    [STAThread]
    private static void Main(string[] args)
    {
        // Notice mode: launched by the service (in the user's session) to show a
        // branded message to the logged-on user before a step runs.
        //   SoftwareDeployment.Agent.Gui.exe --notice --title <base64> --text <base64>
        if (args.Length > 0 && args[0].Equals("--notice", StringComparison.OrdinalIgnoreCase))
        {
            ApplicationConfiguration.Initialize();
            string title = Decode(GetArg(args, "--title")) ?? "Hinweis";
            string text = Decode(GetArg(args, "--text")) ?? "";
            MessageBox.Show(text, title, MessageBoxButtons.OK, MessageBoxIcon.Information);
            return;
        }

        ApplicationConfiguration.Initialize();
        Application.Run(new MainForm());
    }

    /// <summary>Notice texts come base64-encoded; plain text is accepted as well.</summary>
    private static string? Decode(string? value)
    {
        if (value is null) return null;
        try { return System.Text.Encoding.UTF8.GetString(Convert.FromBase64String(value)); }
        catch (FormatException) { return value; }
    }

    private static string? GetArg(string[] args, string name)
    {
        for (int i = 0; i < args.Length - 1; i++)
            if (args[i].Equals(name, StringComparison.OrdinalIgnoreCase))
                return args[i + 1];
        return null;
    }
}
