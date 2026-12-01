using System.Security.Cryptography;
using Microsoft.Net.Http.Headers;

namespace AdminCore.Server;

internal static class DesktopDistribution
{
    public static void Map(WebApplication app)
    {
        const string version = "2.1.0"; // Version of the distributed installer, independent of the server.
        const string platform = "Windows x64";
        var directory = app.Configuration["AdminCore:DesktopDistribution"] ?? Path.Combine(AppContext.BaseDirectory, "desktop-download");
        var fileName = $"AdminCore-Desktop-{version}-win-x64-Setup.exe";
        var path = Path.Combine(directory, fileName);
        byte[]? installer = null;
        string? sha256 = null;
        try
        {
            // Keep one immutable, verified copy. Parallel requests and ranges can only
            // receive bytes from this release, even if the operator replaces its files.
            using var fingerprint = Open(path + ".sha256", 128);
            using var reader = new StreamReader(fingerprint);
            var expected = reader.ReadToEnd().Trim();
            if (expected.Length != 64 || !expected.All(Uri.IsHexDigit))
                throw new InvalidDataException("Invalid installer checksum file.");
            using var file = Open(path, 192 * 1024 * 1024);
            var bytes = new byte[checked((int)file.Length)];
            file.ReadExactly(bytes);
            var actual = Convert.ToHexStringLower(SHA256.HashData(bytes));
            if (!string.Equals(actual, expected, StringComparison.OrdinalIgnoreCase))
                throw new InvalidDataException("Invalid installer checksum.");
            installer = bytes;
            sha256 = actual;
        }
        catch (Exception error) when (error is IOException or UnauthorizedAccessException or InvalidDataException)
        {
            app.Logger.LogWarning("Desktop installer is unavailable ({Reason}).", error.GetType().Name);
        }

        var distribution = app.MapGroup("").WithMetadata(new Access(false));
        distribution.MapMethods("/api/distribution/desktop", ["GET", "HEAD"], () => Results.Ok(new {
            available = installer is not null, version, platform, fileName, size = installer?.LongLength, sha256
        }));
        distribution.MapMethods("/downloads/desktop", ["GET", "HEAD"], () =>
            installer is null ? Results.NotFound() : Results.File(installer, "application/octet-stream",
                fileDownloadName: fileName, enableRangeProcessing: true, entityTag: new EntityTagHeaderValue($"\"{sha256}\"")));
    }

    private static FileStream Open(string path, int limit)
    {
        var file = new FileInfo(path);
        if (!file.Exists || (file.Attributes & FileAttributes.ReparsePoint) != 0)
            throw new InvalidDataException("Missing or invalid distribution file.");
        var stream = file.OpenRead();
        if (stream.Length > 0 && stream.Length <= limit) return stream;
        stream.Dispose();
        throw new InvalidDataException("Invalid distribution size.");
    }
}
