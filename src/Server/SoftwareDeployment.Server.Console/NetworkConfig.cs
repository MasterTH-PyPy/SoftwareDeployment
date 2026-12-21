using System.Diagnostics;
using System.Net;
using System.Net.NetworkInformation;
using System.Net.Sockets;
using System.Text.Json;
using System.Text.Json.Nodes;
using Microsoft.Data.Sqlite;
using SoftwareDeployment.Shared;

namespace SoftwareDeployment.Server.Console;

public sealed record ServerBinding(string Address, int HttpsPort, int HttpPort);

/// <summary>
/// Listen address and ports of the server (Kestrel endpoints). Saved to
/// server-binding.json, which overrides appsettings.json and survives updates.
/// </summary>
public static class NetworkConfig
{
    private const string FirewallRule = "Software Deployment HTTPS"; // same name as the installer

    public static ServerBinding Load(string serverDir)
    {
        string? https = null, http = null;
        foreach (string file in new[] { "appsettings.json", DeploymentConstants.ServerBindingFile })
        {
            string path = Path.Combine(serverDir, file);
            if (!File.Exists(path)) continue;
            JsonNode? endpoints = JsonNode.Parse(File.ReadAllText(path), documentOptions: new JsonDocumentOptions
            { CommentHandling = JsonCommentHandling.Skip, AllowTrailingCommas = true })?["Kestrel"]?["Endpoints"];
            https = (string?)endpoints?["Https"]?["Url"] ?? https;
            http = (string?)endpoints?["Http"]?["Url"] ?? http;
        }
        (string address, int httpsPort) = Split(https, DeploymentConstants.DefaultHttpsPort);
        return new ServerBinding(address, httpsPort, Split(http, 8080).Port);
    }

    public static string Save(string serverDir, ServerBinding b)
    {
        if (!IPAddress.TryParse(b.Address, out IPAddress? ip))
            throw new ArgumentException("Keine gültige IP-Adresse: " + b.Address);
        if (b.HttpsPort is < 1 or > 65535 || b.HttpPort is < 1 or > 65535 || b.HttpsPort == b.HttpPort)
            throw new ArgumentException("Die Ports müssen zwischen 1 und 65535 liegen und sich unterscheiden.");

        string host = ip.AddressFamily == AddressFamily.InterNetworkV6 ? $"[{ip}]" : ip.ToString();
        var json = new JsonObject
        {
            ["Kestrel"] = new JsonObject
            {
                ["Endpoints"] = new JsonObject
                {
                    ["Http"] = new JsonObject { ["Url"] = $"http://{host}:{b.HttpPort}" },
                    ["Https"] = new JsonObject { ["Url"] = $"https://{host}:{b.HttpsPort}" },
                },
            },
        };
        string path = Path.Combine(serverDir, DeploymentConstants.ServerBindingFile);
        File.WriteAllText(path + ".tmp", json.ToJsonString(new JsonSerializerOptions { WriteIndented = true }));
        File.Move(path + ".tmp", path, overwrite: true);
        return path;
    }

    /// <summary>All interfaces, this PC only, and each IPv4 address of this server.</summary>
    public static List<string> LocalAddresses()
    {
        var list = new List<string> { "0.0.0.0", "127.0.0.1" };
        list.AddRange(NetworkInterface.GetAllNetworkInterfaces()
            .Where(n => n.OperationalStatus == OperationalStatus.Up && n.NetworkInterfaceType != NetworkInterfaceType.Loopback)
            .SelectMany(n => n.GetIPProperties().UnicastAddresses)
            .Where(a => a.Address.AddressFamily == AddressFamily.InterNetwork)
            .Select(a => a.Address.ToString()));
        return list.Distinct().ToList();
    }

    /// <summary>Points the installer's firewall rule at the HTTPS port.</summary>
    public static (bool Ok, string Log) UpdateFirewall(int httpsPort)
    {
        Netsh("advfirewall", "firewall", "delete", "rule", "name=" + FirewallRule);
        return Netsh("advfirewall", "firewall", "add", "rule", "name=" + FirewallRule,
            "dir=in", "action=allow", "protocol=TCP", "localport=" + httpsPort);
    }

    /// <summary>Emergency exit when the IP restriction locked the admins out.</summary>
    public static bool ClearIpFilter(string serverDir)
    {
        string? db = AdminPasswordDb.ResolveDbPath(serverDir);
        if (db is null || !File.Exists(db)) throw new FileNotFoundException("Datenbank nicht gefunden.", db);
        using var conn = new SqliteConnection(new SqliteConnectionStringBuilder
        { DataSource = db, Mode = SqliteOpenMode.ReadWrite }.ToString());
        conn.Open();
        using SqliteCommand cmd = conn.CreateCommand();
        cmd.CommandText = "UPDATE Settings SET AllowedClientNetworks = NULL, AllowedAdminNetworks = NULL;";
        return cmd.ExecuteNonQuery() > 0;
    }

    private static (string Address, int Port) Split(string? url, int defaultPort)
    {
        if (url is null || !Uri.TryCreate(url.Replace("//*", "//0.0.0.0").Replace("//+", "//0.0.0.0"), UriKind.Absolute, out Uri? uri))
            return ("0.0.0.0", defaultPort);
        string host = uri.Host.Trim('[', ']');
        return (host.Equals("localhost", StringComparison.OrdinalIgnoreCase) ? "127.0.0.1" : host, uri.Port);
    }

    private static (bool, string) Netsh(params string[] args)
    {
        var psi = new ProcessStartInfo("netsh.exe")
        { UseShellExecute = false, CreateNoWindow = true, RedirectStandardOutput = true };
        foreach (string a in args) psi.ArgumentList.Add(a);
        using Process p = Process.Start(psi)!;
        string log = p.StandardOutput.ReadToEnd().Trim();
        p.WaitForExit(15_000);
        return (p.ExitCode == 0, log);
    }
}
