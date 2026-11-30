using System.Reflection;
using System.Runtime.Loader;
using System.Security.Cryptography;
using System.Text;
using AdminCore.Desktop.Contracts;
using Avalonia.Controls;

namespace AdminCore.Desktop;

internal static class DesktopComponent
{
    // The host and each single-DLL module share Avalonia and the ABI from the default context.
    private sealed class ComponentContext(string name) : AssemblyLoadContext(name)
    {
        protected override Assembly? Load(AssemblyName assemblyName) => null;
    }

    private static readonly Dictionary<(string, string), Assembly> Assemblies = [];

    public static async Task<Control> OpenAsync(ServerSession session, ModuleInfo module, System.Text.Json.JsonElement? contextData = null,
        CancellationToken lifetime = default, bool globalTrigger = false)
    {
        if (module.ApiVersion is < 1 or > ServerSession.ApiVersion)
            throw new InvalidDataException("Версія API модуля несумісна з цим клієнтом.");
        string digest = module.DesktopSha256?.ToLowerInvariant() ?? "";
        if (digest.Length != 64 || !digest.All(Uri.IsHexDigit) || string.IsNullOrWhiteSpace(module.DesktopType))
            throw new InvalidDataException("Сервер не надав коректний опис Desktop-компонента.");

        string origin = Convert.ToHexStringLower(SHA256.HashData(Encoding.UTF8.GetBytes(session.Origin.AbsoluteUri)));
        if (!Assemblies.TryGetValue((origin, digest), out var assembly))
        {
            string folder = Path.Combine(ClientPreferences.DirectoryName, "components", origin);
            Directory.CreateDirectory(folder);
            string path = Path.Combine(folder, digest + ".dll");
            byte[]? bytes = null;
            if (File.Exists(path) && new FileInfo(path).Length <= 32 * 1024 * 1024)
            {
                var cached = await File.ReadAllBytesAsync(path);
                if (Matches(cached, digest)) bytes = cached;
            }
            if (bytes is null)
            {
                bytes = await session.DownloadDesktopAsync(module);
                if (!Matches(bytes, digest))
                    throw new InvalidDataException("Контрольна сума отриманого Desktop-компонента не збігається.");
                string temp = path + "." + Guid.NewGuid().ToString("N") + ".tmp";
                try
                {
                    await File.WriteAllBytesAsync(temp, bytes);
                    File.Move(temp, path, true);
                }
                finally { File.Delete(temp); }
            }
            var context = new ComponentContext($"AdminCore.{module.Id}.{digest}");
            using var stream = new MemoryStream(bytes, writable: false);
            assembly = context.LoadFromStream(stream);
            Assemblies[(origin, digest)] = assembly;
        }
        var type = assembly.GetType(module.DesktopType, throwOnError: true)!;
        if (!typeof(IDesktopModule).IsAssignableFrom(type))
            throw new InvalidDataException("Точка входу не реалізує інтерфейс Desktop-модуля.");
        lifetime.ThrowIfCancellationRequested();
        var plugin = (IDesktopModule)Activator.CreateInstance(type)!;
        return plugin.CreateView(session.Bind(module, contextData, lifetime, globalTrigger));
    }

    private static bool Matches(byte[] bytes, string digest) =>
        Convert.ToHexStringLower(SHA256.HashData(bytes)) == digest;
}
