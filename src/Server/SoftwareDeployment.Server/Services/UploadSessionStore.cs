using System.Collections.Concurrent;
using System.Text.Json;
using Microsoft.Extensions.Options;

namespace SoftwareDeployment.Server.Services;

/// <summary>Metadata of one resumable upload, persisted next to its part file.</summary>
public sealed class UploadSession
{
    public string Id { get; set; } = string.Empty;
    public int OwnerUserId { get; set; }
    public string FileName { get; set; } = string.Empty;
    public long Size { get; set; }
    public DateTime CreatedUtc { get; set; }
    public DateTime UpdatedUtc { get; set; }
}

/// <summary>
/// Resumable, chunked uploads of large payloads over plain HTTP (instead of the
/// Blazor/SignalR connection). Bytes are appended to <c>uploads/&lt;id&gt;.part</c>;
/// the current file length IS the resume offset, so an interrupted upload simply
/// continues where the file ends. A completed upload is moved into the package
/// storage by <see cref="CommitAsync"/>.
/// </summary>
public sealed class UploadSessionStore
{
    public const int ChunkSize = 8 * 1024 * 1024;
    public const int MaxSessionsPerUser = 10;
    public static readonly TimeSpan Expiry = TimeSpan.FromHours(24);

    private static readonly JsonSerializerOptions Json = new() { WriteIndented = false };

    private readonly string _root;
    private readonly long _maxBytes;
    private readonly PackageStorage _storage;
    private readonly ILogger<UploadSessionStore> _logger;
    private readonly ConcurrentDictionary<string, SemaphoreSlim> _locks = new();

    public UploadSessionStore(IOptions<ServerOptions> options, IHostEnvironment env,
        PackageStorage storage, ILogger<UploadSessionStore> logger)
    {
        _root = Path.Combine(options.Value.ResolveDataDirectory(env.ContentRootPath), "uploads");
        _maxBytes = options.Value.MaxUploadMegabytes * 1024 * 1024;
        _storage = storage;
        _logger = logger;
        Directory.CreateDirectory(_root);
    }

    public long MaxBytes => _maxBytes;

    private static bool IsValidId(string id) => id.Length == 32 && id.All(Uri.IsHexDigit);
    private string MetaPath(string id) => Path.Combine(_root, id + ".json");
    private string PartPath(string id) => Path.Combine(_root, id + ".part");

    public UploadSession Create(int ownerUserId, string fileName, long size)
    {
        CleanupExpired();
        if (size <= 0 || size > _maxBytes)
            throw new ArgumentOutOfRangeException(nameof(size), $"Dateigröße muss zwischen 1 Byte und {_maxBytes / 1024 / 1024} MB liegen.");
        if (ListSessions().Count(s => s.OwnerUserId == ownerUserId) >= MaxSessionsPerUser)
            throw new InvalidOperationException("Zu viele offene Uploads. Bitte abgebrochene Uploads verwerfen oder 24 h warten.");

        string safeName = Path.GetFileName((fileName ?? string.Empty).Replace('\\', '/')).Trim();
        if (safeName.Length is 0 or > 255) safeName = "upload.bin";

        var s = new UploadSession
        {
            Id = Guid.NewGuid().ToString("N"),
            OwnerUserId = ownerUserId,
            FileName = safeName,
            Size = size,
            CreatedUtc = DateTime.UtcNow,
            UpdatedUtc = DateTime.UtcNow,
        };
        File.WriteAllText(MetaPath(s.Id), JsonSerializer.Serialize(s, Json));
        using (File.Create(PartPath(s.Id))) { }
        return s;
    }

    /// <summary>The session if it exists and belongs to the user, else null.</summary>
    public UploadSession? Get(string id, int ownerUserId)
    {
        if (!IsValidId(id) || !File.Exists(MetaPath(id))) return null;
        try
        {
            UploadSession? s = JsonSerializer.Deserialize<UploadSession>(File.ReadAllText(MetaPath(id)));
            return s is not null && s.OwnerUserId == ownerUserId ? s : null;
        }
        catch { return null; }
    }

    public long Received(string id)
    {
        var fi = new FileInfo(PartPath(id));
        return fi.Exists ? fi.Length : 0;
    }

    /// <summary>
    /// Appends a chunk at <paramref name="offset"/>. Returns the new received length,
    /// or null when the offset does not match (caller should resync with the
    /// current length).
    /// </summary>
    public async Task<long?> AppendAsync(UploadSession s, long offset, Stream body, long? contentLength, CancellationToken ct)
    {
        SemaphoreSlim gate = _locks.GetOrAdd(s.Id, _ => new SemaphoreSlim(1, 1));
        await gate.WaitAsync(ct);
        try
        {
            long have = Received(s.Id);
            if (offset != have) return null;

            long room = Math.Min(ChunkSize, s.Size - have);
            if (contentLength is > 0 && contentLength > room)
                throw new InvalidDataException("Teilstück ist größer als erlaubt.");

            await using var fs = new FileStream(PartPath(s.Id), FileMode.Open, FileAccess.Write, FileShare.None, 1 << 16, useAsync: true);
            fs.Seek(have, SeekOrigin.Begin);

            byte[] buf = new byte[1 << 16];
            long written = 0;
            int n;
            while ((n = await body.ReadAsync(buf, ct)) > 0)
            {
                if (written + n > room)
                {
                    fs.SetLength(have); // reject oversized chunk entirely
                    throw new InvalidDataException("Teilstück überschreitet die angekündigte Dateigröße.");
                }
                await fs.WriteAsync(buf.AsMemory(0, n), ct);
                written += n;
            }
            await fs.FlushAsync(ct);

            s.UpdatedUtc = DateTime.UtcNow;
            File.WriteAllText(MetaPath(s.Id), JsonSerializer.Serialize(s, Json));
            return have + written;
        }
        finally
        {
            gate.Release();
        }
    }

    /// <summary>Moves a complete upload into package storage (hashing it on the way).</summary>
    public async Task<(StoredPayload Payload, string FileName)> CommitAsync(string id, int ownerUserId, CancellationToken ct = default)
    {
        UploadSession s = Get(id, ownerUserId) ?? throw new InvalidOperationException("Upload nicht gefunden oder abgelaufen.");
        long have = Received(id);
        if (have != s.Size)
            throw new InvalidOperationException($"Upload unvollständig ({have} von {s.Size} Bytes).");

        StoredPayload stored = await _storage.ImportAsync(PartPath(id), ct);
        TryDelete(MetaPath(id));
        _locks.TryRemove(id, out _);
        return (stored, s.FileName);
    }

    /// <summary>Path of the completed part file (for inspecting it before commit).</summary>
    public string? CompletedPath(string id, int ownerUserId)
    {
        UploadSession? s = Get(id, ownerUserId);
        return s is not null && Received(id) == s.Size ? PartPath(id) : null;
    }

    public void Delete(string id, int ownerUserId)
    {
        if (Get(id, ownerUserId) is null) return;
        TryDelete(PartPath(id));
        TryDelete(MetaPath(id));
        _locks.TryRemove(id, out _);
    }

    private IEnumerable<UploadSession> ListSessions()
    {
        foreach (string meta in Directory.EnumerateFiles(_root, "*.json"))
        {
            UploadSession? s = null;
            try { s = JsonSerializer.Deserialize<UploadSession>(File.ReadAllText(meta)); } catch { /* skip */ }
            if (s is not null) yield return s;
        }
    }

    /// <summary>Removes uploads that have not been touched for <see cref="Expiry"/>.</summary>
    public void CleanupExpired()
    {
        DateTime limit = DateTime.UtcNow - Expiry;
        foreach (UploadSession s in ListSessions().ToList())
        {
            if (s.UpdatedUtc >= limit) continue;
            TryDelete(PartPath(s.Id));
            TryDelete(MetaPath(s.Id));
            _logger.LogInformation("Abgelaufenen Upload {Id} ({File}) verworfen.", s.Id, s.FileName);
        }
        // orphaned part files without metadata
        foreach (string part in Directory.EnumerateFiles(_root, "*.part"))
            if (!File.Exists(Path.ChangeExtension(part, ".json")) && File.GetLastWriteTimeUtc(part) < limit)
                TryDelete(part);
    }

    private static void TryDelete(string path)
    {
        try { if (File.Exists(path)) File.Delete(path); } catch { /* best effort */ }
    }
}
