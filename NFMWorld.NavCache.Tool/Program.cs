// Runs NFMWorldLibrary.Navigation.StockNavigationBaker from the assemblies of the surrounding build.
//
// Usage: NFMWorld.NavCache.Tool <file listing assembly paths> <NFMWorld.Library directory>

using System.Runtime.Loader;

var assemblies = File.ReadLines(args[0])
    .Where(path => path.EndsWith(".dll", StringComparison.OrdinalIgnoreCase))
    .DistinctBy(Path.GetFileNameWithoutExtension, StringComparer.OrdinalIgnoreCase)
    .ToDictionary(path => Path.GetFileNameWithoutExtension(path)!, Path.GetFullPath, StringComparer.OrdinalIgnoreCase);

AssemblyLoadContext.Default.Resolving += (context, name)
    => assemblies.TryGetValue(name.Name!, out var path) ? context.LoadFromAssemblyPath(path) : null;

string[] self = [Path.Combine(AppContext.BaseDirectory, "NFMWorld.NavCache.Tool.dll"), args[0]];
var baker = AssemblyLoadContext.Default.LoadFromAssemblyPath(assemblies["NFMWorld.Library"])
    .GetType("NFMWorldLibrary.Navigation.StockNavigationBaker", throwOnError: true)!;

return (int)baker.GetMethod("Run")!.Invoke(null, [self, args[1..]])!;
