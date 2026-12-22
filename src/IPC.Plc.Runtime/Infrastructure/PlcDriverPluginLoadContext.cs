using System.Reflection;

namespace IPC.Plc.Communication.Infrastructure;

// A Framework host owns one AppDomain. Load the verified entry from bytes so that
// the DLL is replaceable and resolve only that plugin's private dependencies.
internal sealed class PlcDriverPluginLoadContext
{
    private readonly string _entryPath;
    private readonly Dictionary<string, Assembly> _assemblies = new(StringComparer.OrdinalIgnoreCase);
    private Assembly? _entry;
    private bool _closed;

    public PlcDriverPluginLoadContext(string mainAssemblyPath) =>
        _entryPath = Path.GetFullPath(mainAssemblyPath);

    public Assembly LoadFromAssemblyPath(string path)
    {
        if (!string.Equals(_entryPath, Path.GetFullPath(path), StringComparison.OrdinalIgnoreCase))
            throw new ArgumentException("Plugin path changed.", nameof(path));

        _entry = Assembly.Load(File.ReadAllBytes(_entryPath));
        AppDomain.CurrentDomain.AssemblyResolve += Resolve;
        return _entry;
    }

    private Assembly? Resolve(object sender, ResolveEventArgs args)
    {
        lock (_assemblies)
        {
            if (_closed || args.RequestingAssembly == null ||
                (args.RequestingAssembly != _entry && !_assemblies.ContainsValue(args.RequestingAssembly)))
                return null;

            var requested = new AssemblyName(args.Name);
            var name = requested.Name;
            if (string.IsNullOrEmpty(name) || name.IndexOfAny(Path.GetInvalidFileNameChars()) >= 0 ||
                name.EndsWith(".resources", StringComparison.OrdinalIgnoreCase)) return null;
            if (name == typeof(PlcDriverPluginLoadContext).Assembly.GetName().Name)
                return typeof(PlcDriverPluginLoadContext).Assembly;
            if (_assemblies.TryGetValue(args.Name, out var found)) return found;

            using var embedded = _entry!.GetManifestResourceStream("IPC.Gateway.DriverDependencies." + name + ".dll");
            if (embedded != null)
            {
                using var memory = new MemoryStream();
                embedded.CopyTo(memory);
                return _assemblies[args.Name] = Assembly.Load(memory.ToArray());
            }
            var file = Path.Combine(Path.GetDirectoryName(_entryPath)!, name + ".dll");
            if (!File.Exists(file) || !AssemblyName.ReferenceMatchesDefinition(requested, AssemblyName.GetAssemblyName(file)))
                return null;
            return _assemblies[args.Name] = Assembly.Load(File.ReadAllBytes(file));
        }
    }

    // Disengage from resolution. CLR 4 retains loaded code until the AppDomain exits.
    public void Unload()
    {
        AppDomain.CurrentDomain.AssemblyResolve -= Resolve;
        lock (_assemblies)
        {
            _closed = true;
            _entry = null;
            _assemblies.Clear();
        }
    }
}
