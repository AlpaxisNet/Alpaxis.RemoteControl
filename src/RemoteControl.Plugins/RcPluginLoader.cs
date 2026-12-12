using System.Reflection;
using System.Runtime.Loader;
using System.Text.Json;

namespace RemoteControl.Plugins;

/// <summary>Finds <c>extension.json</c> files with the runtime <c>dotnet-plugin</c> in the extension folders and loads the DLL each one names, when the user enabled the extension. A plugin that fails to load is logged and skipped.</summary>
public static class RcPluginLoader
{
    private sealed class PluginContext(string path) : AssemblyLoadContext(Path.GetFileNameWithoutExtension(path), false)
    {
        private readonly AssemblyDependencyResolver _resolver = new(path);

        public Assembly? Entry { get; set; }

        protected override Assembly? Load(AssemblyName name)
        {
            if (AssemblyLoadContext.Default.Assemblies.Any(loaded => string.Equals(loaded.GetName().Name, name.Name, StringComparison.Ordinal))) return null;
            if (Entry?.GetManifestResourceStream("embedded/" + name.Name + ".dll") is { } embedded)
            {
                using (embedded) return LoadFromStream(embedded);
            }
            string? file = _resolver.ResolveAssemblyToPath(name);
            if (file is not null) return LoadFromAssemblyPath(file);
            string beside = Path.Combine(Path.GetDirectoryName(path)!, name.Name + ".dll");
            return File.Exists(beside) ? LoadFromAssemblyPath(beside) : null;
        }

        protected override nint LoadUnmanagedDll(string name)
        {
            string? file = _resolver.ResolveUnmanagedDllToPath(name);
            return file is null ? 0 : LoadUnmanagedDllFromPath(file);
        }
    }

    private sealed class Host(string folder, string userDirectory, string name, RcPluginRegistry registry, Action<string> log) : IRcPluginHost
    {
        public string Folder => folder;
        public string UserDirectory => userDirectory;
        public void AddMenuItem(string menu, string header, Func<IRcPluginContext, Avalonia.Controls.Window?> open) => registry.Add(new RcPluginMenuItem(menu, header, open));
        public void AddHeaderButton(string toolTip, byte[]? icon, Func<IRcPluginContext, Avalonia.Controls.Window?> open) => registry.HeaderButtons.Add(new RcPluginHeaderButton(toolTip, icon, open));
        public void Log(string line) => log(name + ": " + line);
    }

    /// <summary>Loads every enabled plugin found one folder below each root.</summary>
    /// <param name="roots">The extension folders.</param>
    /// <param name="isEnabled">Whether the extension with an id is enabled.</param>
    /// <param name="userDirectory">The program's settings folder.</param>
    /// <param name="registry">Receives what the plugins add.</param>
    /// <param name="log">Receives a line for each plugin loaded or failed.</param>
    /// <returns>The number of plugins loaded.</returns>
    [System.Diagnostics.CodeAnalysis.UnconditionalSuppressMessage("Trimming", "IL2072", Justification = "Plugin types come from an assembly loaded at run time and are never trimmed.")]
    public static int LoadAll(IEnumerable<string> roots, Func<string, bool> isEnabled, string userDirectory, RcPluginRegistry registry, Action<string> log)
    {
        int loaded = 0;
        foreach (string root in roots)
        {
            if (!Directory.Exists(root)) continue;
            foreach (string folder in Directory.EnumerateDirectories(root))
            {
                string manifest = Path.Combine(folder, "extension.json");
                if (!File.Exists(manifest)) continue;
                try
                {
                    using JsonDocument json = JsonDocument.Parse(File.ReadAllText(manifest));
                    JsonElement manifestRoot = json.RootElement;
                    if (!manifestRoot.TryGetProperty("runtime", out JsonElement runtime) || runtime.GetString() != "dotnet-plugin") continue;
                    if (!isEnabled(manifestRoot.GetProperty("id").GetString() ?? "")) continue;
                    string entry = manifestRoot.GetProperty("entry").GetString() ?? "";
                    string path = Path.GetFullPath(Path.Combine(folder, entry));
                    if (!path.StartsWith(Path.GetFullPath(folder) + Path.DirectorySeparatorChar, StringComparison.Ordinal)) throw new InvalidOperationException("entry is outside the plugin folder");
                    var context = new PluginContext(path);
                    Assembly assembly = context.LoadFromAssemblyPath(path);
                    context.Entry = assembly;
                    foreach (Type type in assembly.GetTypes().Where(t => !t.IsAbstract && typeof(IRcPlugin).IsAssignableFrom(t)))
                    {
                        var plugin = (IRcPlugin)Activator.CreateInstance(type)!;
                        plugin.Load(new Host(folder, userDirectory, plugin.Name, registry, log));
                        registry.Loaded.Add(plugin.Name);
                        log("plugin loaded: " + plugin.Name);
                        loaded++;
                    }
                }
                catch (Exception failure)
                {
                    log("plugin " + Path.GetFileName(folder) + " failed: " + failure.Message);
                }
            }
        }
        return loaded;
    }
}
