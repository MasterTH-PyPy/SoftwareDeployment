using System.Net;
using System.Text.Json;
using SoftwareDeployment.Shared.Contracts;

namespace SoftwareDeployment.Client.Core;

/// <summary>
/// Install results are written to disk first and removed only when the server has taken
/// them. Otherwise a short server outage right after an installation would lose the
/// result, and forced packages would be installed again on the next poll.
/// </summary>
public static class ResultOutbox
{
    private const int BatchSize = 100;   // server limit is 200 per report
    private const int MaxStored = 1000;
    private const int MaxBlockingAttempts = 5;

    private sealed class Content
    {
        public int FailedAttempts { get; set; }
        public List<InstallResultDto> Results { get; set; } = new();
    }

    public static int Count => Load().Results.Count;

    public static void Add(IEnumerable<InstallResultDto> results)
    {
        Content c = Load();
        c.Results.AddRange(results);
        if (c.Results.Count > MaxStored) c.Results.RemoveRange(0, c.Results.Count - MaxStored);
        Save(c);
    }

    /// <summary>
    /// Sends everything that is waiting. Throws if the server cannot take it right now, so
    /// the caller does not poll with an outdated picture - but after a few failed attempts
    /// it gives way, so a permanent report error cannot block all deployments.
    /// </summary>
    public static async Task FlushAsync(Func<InstallReportRequest, CancellationToken, Task> send, CancellationToken ct)
    {
        Content c = Load();
        while (c.Results.Count > 0)
        {
            List<InstallResultDto> batch = c.Results.Take(BatchSize).ToList();
            try
            {
                await send(new InstallReportRequest { Results = batch }, ct);
            }
            catch (HttpRequestException ex) when (ex.StatusCode is HttpStatusCode.BadRequest or HttpStatusCode.Forbidden)
            {
                // The server will never accept these (e.g. client no longer approved).
                AgentLog.Warn($"{batch.Count} Ergebnis(se) vom Server abgelehnt ({(int)ex.StatusCode!}) - verworfen.");
            }
            catch (Exception ex) when (ex is not OperationCanceledException || !ct.IsCancellationRequested)
            {
                c.FailedAttempts++;
                Save(c);
                if (c.FailedAttempts < MaxBlockingAttempts) throw;
                AgentLog.Warn($"Ergebnismeldung weiterhin nicht möglich ({ex.Message}) - wird später erneut versucht.");
                return;
            }
            c.Results.RemoveRange(0, batch.Count);
            c.FailedAttempts = 0;
            Save(c);
        }
    }

    private static Content Load()
    {
        try
        {
            if (File.Exists(AgentPaths.OutboxFile))
                return JsonSerializer.Deserialize<Content>(File.ReadAllText(AgentPaths.OutboxFile)) ?? new Content();
        }
        catch (Exception ex)
        {
            AgentLog.Warn("Ergebnis-Warteschlange nicht lesbar: " + ex.Message);
        }
        return new Content();
    }

    private static void Save(Content c)
    {
        AgentPaths.EnsureCreated();
        string tmp = AgentPaths.OutboxFile + ".tmp";
        File.WriteAllText(tmp, JsonSerializer.Serialize(c));
        File.Move(tmp, AgentPaths.OutboxFile, overwrite: true);
    }
}
