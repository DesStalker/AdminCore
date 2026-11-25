using System.IO.Compression;
using System.Reflection.Metadata;
using System.Reflection.PortableExecutable;
using System.Security.Cryptography;
using System.Text;

namespace AdminCore.Kernel;

internal sealed record Package(Manifest Manifest, string ManifestJson, Dictionary<string, byte[]> Files)
{
    private const int MaxBytes = 16 * 1024 * 1024;

    internal static async Task<Package> ReadAsync(Stream input, CancellationToken ct)
    {
        try
        {
            using var archiveBytes = new MemoryStream(await ReadBoundedAsync(input, MaxBytes, ct));
            using var archive = new ZipArchive(archiveBytes, ZipArchiveMode.Read);
            if (archive.Entries.Count > 100) throw Invalid();
            var entries = new Dictionary<string, ZipArchiveEntry>(StringComparer.OrdinalIgnoreCase);
            long bytes = 0;
            foreach (var entry in archive.Entries)
            {
                var path = entry.FullName;
                if (path.Length > 250 || path.StartsWith('/') || path.Contains('\\') || path.Contains(':') ||
                    path.Split('/').Any(part => part is "." or "..") || path.Any(char.IsControl) ||
                    !entries.TryAdd(path, entry) || entry.Length > MaxBytes || (bytes += entry.Length) > MaxBytes)
                    throw Invalid();
            }

            async Task<byte[]> ReadFile(string path, string extension, int limit)
            {
                if (string.IsNullOrWhiteSpace(path) || !path.EndsWith(extension, StringComparison.OrdinalIgnoreCase) ||
                    !entries.TryGetValue(path, out var entry) || entry.FullName != path || entry.Length is 0 ||
                    entry.Length > limit) throw Invalid();
                using var data = entry.Open();
                return await ReadBoundedAsync(data, limit, ct);
            }

            var json = Encoding.UTF8.GetString(await ReadFile("manifest.json", ".json", 64 * 1024)).TrimStart('\uFEFF');
            var m = Manifest.Parse(json);
            if (new[] { m.Backend, m.Web, m.Desktop, m.Database }.Distinct(StringComparer.OrdinalIgnoreCase).Count() != 4)
                throw Invalid();
            var files = new Dictionary<string, byte[]>
            {
                ["backend.dll"] = await ReadFile(m.Backend, ".dll", MaxBytes),
                ["web.js"] = await ReadFile(m.Web, ".js", MaxBytes),
                ["desktop.dll"] = await ReadFile(m.Desktop, ".dll", MaxBytes),
                ["database.sql"] = await ReadFile(m.Database, ".sql", 1024 * 1024)
            };
            if (m.Upgrades is not null)
                foreach (var (previousVersion, path) in m.Upgrades)
                    files.Add($"upgrade-{previousVersion}.sql", await ReadFile(path, ".sql", 1024 * 1024));
            using var pe = new PEReader(new MemoryStream(files["desktop.dll"]));
            if (!pe.HasMetadata) throw Invalid();
            var reader = pe.GetMetadataReader();
            if (!reader.IsAssembly || !reader.TypeDefinitions.Select(reader.GetTypeDefinition)
                    .Any(t => string.Join(".", reader.GetString(t.Namespace), reader.GetString(t.Name)).TrimStart('.') == m.DesktopType))
                throw new KernelException(400, "Desktop entry type missing from module assembly.");
            return new(m, json, files);
        }
        catch (Exception ex) when (ex is InvalidDataException or BadImageFormatException or EndOfStreamException or NotSupportedException)
        { throw new KernelException(400, "Invalid .acmod archive or component.", ex); }
    }

    private static KernelException Invalid() => new(400, "Invalid .acmod entries, size or component path.");

    private static async Task<byte[]> ReadBoundedAsync(Stream input, int limit, CancellationToken ct)
    {
        using var output = new MemoryStream();
        var buffer = new byte[81920];
        int count;
        while ((count = await input.ReadAsync(buffer, ct)) > 0)
        {
            if (output.Length + count > limit) throw Invalid();
            output.Write(buffer, 0, count);
        }
        return output.ToArray();
    }

    internal string DesktopHash => Convert.ToHexStringLower(SHA256.HashData(Files["desktop.dll"]));

    internal async Task WriteAsync(string directory, CancellationToken ct)
    {
        Directory.CreateDirectory(directory);
        foreach (var (file, bytes) in Files)
            await File.WriteAllBytesAsync(Path.Combine(directory, file), bytes, ct);
        await File.WriteAllTextAsync(Path.Combine(directory, "manifest.json"), ManifestJson, ct);
    }
}
