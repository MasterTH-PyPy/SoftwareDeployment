using System.Security.Cryptography;
using Microsoft.Extensions.Options;

namespace SoftwareDeployment.Server.Services;

public sealed record StoredPayload(string StoredName, string Sha256, long Size);

/// <summary>
/// Stores uploaded package payloads on disk under a GUID file name and hands
/// them back for download. The database only keeps metadata + the stored name.
/// </summary>
public sealed class PackageStorage
{
    private readonly string _root;

    public PackageStorage(IOptions<ServerOptions> options, IHostEnvironment env)
    {
        _root = options.Value.ResolvePackagesDirectory(env.ContentRootPath);
        Directory.CreateDirectory(_root);
    }

    /// <summary>Persist a stream, returning its stored name, SHA-256 and size.</summary>
    public async Task<StoredPayload> SaveAsync(Stream source, CancellationToken ct = default)
    {
        string storedName = Guid.NewGuid().ToString("N");
        string finalPath = Path.Combine(_root, storedName);
        string tempPath = finalPath + ".tmp";

        long size;
        byte[] hash;
        try
        {
            await using (var fs = new FileStream(
                tempPath, FileMode.CreateNew, FileAccess.Write, FileShare.None,
                bufferSize: 1 << 20, useAsync: true))
            using (var sha = SHA256.Create())
            using (var crypto = new CryptoStream(fs, sha, CryptoStreamMode.Write))
            {
                await source.CopyToAsync(crypto, ct);
                await crypto.FlushFinalBlockAsync(ct);
                size = fs.Length;
                hash = sha.Hash!;
            }

            File.Move(tempPath, finalPath, overwrite: false);
        }
        catch
        {
            TryDelete(tempPath);
            throw;
        }

        return new StoredPayload(storedName, Convert.ToHexString(hash).ToLowerInvariant(), size);
    }

    /// <summary>Moves an already complete file (e.g. a finished chunked upload) into
    /// storage under a new GUID name, hashing it first.</summary>
    public async Task<StoredPayload> ImportAsync(string sourcePath, CancellationToken ct = default)
    {
        byte[] hash;
        long size;
        await using (var fs = new FileStream(sourcePath, FileMode.Open, FileAccess.Read, FileShare.Read, 1 << 20, useAsync: true))
        {
            hash = await SHA256.HashDataAsync(fs, ct);
            size = fs.Length;
        }

        string storedName = Guid.NewGuid().ToString("N");
        File.Move(sourcePath, Path.Combine(_root, storedName), overwrite: false);
        return new StoredPayload(storedName, Convert.ToHexString(hash).ToLowerInvariant(), size);
    }

    public string GetPath(string storedName) => Path.Combine(_root, storedName);

    public bool Exists(string storedName) => File.Exists(GetPath(storedName));

    /// <summary>
    /// Lists the file entries (not directories) inside a stored ZIP archive, sorted.
    /// Returns an empty list if the file is missing or not a readable ZIP.
    /// </summary>
    public IReadOnlyList<string> ListArchiveEntries(string storedName)
    {
        try
        {
            using var zip = System.IO.Compression.ZipFile.OpenRead(GetPath(storedName));
            return zip.Entries
                .Where(e => !string.IsNullOrEmpty(e.Name)) // skip directory entries
                .Select(e => e.FullName)
                .OrderBy(n => n, StringComparer.OrdinalIgnoreCase)
                .ToList();
        }
        catch
        {
            return Array.Empty<string>();
        }
    }

    public Stream OpenRead(string storedName)
        => new FileStream(GetPath(storedName), FileMode.Open, FileAccess.Read, FileShare.Read,
                          bufferSize: 1 << 20, useAsync: true);

    /// <summary>
    /// Reads one entry out of a stored ZIP into memory (seekable), or null if the
    /// archive/entry is missing or larger than <paramref name="maxBytes"/>.
    /// </summary>
    public byte[]? ReadArchiveEntry(string storedName, string entryName, long maxBytes = 200L * 1024 * 1024)
    {
        try
        {
            using var zip = System.IO.Compression.ZipFile.OpenRead(GetPath(storedName));
            System.IO.Compression.ZipArchiveEntry? entry = zip.GetEntry(entryName);
            if (entry is null || entry.Length > maxBytes) return null;
            using Stream es = entry.Open();
            using var ms = new MemoryStream(entry.Length > 0 ? (int)entry.Length : 0);
            es.CopyTo(ms);
            return ms.ToArray();
        }
        catch { return null; }
    }

    public void Delete(string storedName) => TryDelete(GetPath(storedName));

    /// <summary>Reads a stored file back as UTF-8 text (for re-opening an inline
    /// script in the editor).</summary>
    public async Task<string> ReadTextAsync(string storedName, CancellationToken ct = default)
        => await File.ReadAllTextAsync(GetPath(storedName), ct);

    /// <summary>Rewrites a stored file's content in place (same GUID name), for
    /// editing an inline script without creating a new payload entry. Returns
    /// the new SHA-256 and size.</summary>
    public async Task<StoredPayload> OverwriteTextAsync(string storedName, string content, CancellationToken ct = default)
    {
        byte[] bytes = System.Text.Encoding.UTF8.GetBytes(content);
        await File.WriteAllBytesAsync(GetPath(storedName), bytes, ct);
        byte[] hash = SHA256.HashData(bytes);
        return new StoredPayload(storedName, Convert.ToHexString(hash).ToLowerInvariant(), bytes.LongLength);
    }

    /// <summary>Saves inline Batch/PowerShell source typed in the web interface as
    /// a new stored payload (UTF-8), exactly as if it had been uploaded.</summary>
    public async Task<StoredPayload> SaveTextAsync(string content, CancellationToken ct = default)
    {
        byte[] bytes = System.Text.Encoding.UTF8.GetBytes(content);
        using var ms = new MemoryStream(bytes, writable: false);
        return await SaveAsync(ms, ct);
    }

    private static void TryDelete(string path)
    {
        try { if (File.Exists(path)) File.Delete(path); }
        catch { /* best effort */ }
    }
}
