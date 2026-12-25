using System;
using System.Collections.Concurrent;
using System.Collections.Generic;
using System.IO;
using System.Linq;
using System.Reflection;
using System.Runtime.Loader;
using System.Security.Cryptography;
using System.Text;
using System.Threading.Tasks;
using Verse;

namespace Unwritten;

// Broken: the compiler itself did not work, which says nothing about the code.
public sealed record Built(Type Type, List<string> Problems, List<(string Type, string Name)> Names, string Broken = null);

// Turns event code into something that can run. The checks are done again every time, also for code that was approved before.
public static class EventBuilder
{
    private delegate (byte[], List<string>, List<(string, string)>) Compiler(string source, string[] references, ISet<string> allowed);

    private static readonly ConcurrentDictionary<string, Task<Built>> Known = [];
    private static readonly Lazy<Compiler> Load = new(() =>
        Assembly.LoadFrom(Path.Combine(CustomEventsMod.Instance.Content.RootDir, "Compiler", "Unwritten.Compiler.dll")).GetType("Unwritten.EventCompiler").GetMethod("Build").CreateDelegate<Compiler>());

    // Approved code is kept on this computer, never in the save: a save from someone else can't bring its own.
    private static string Folder => Path.Combine(GenFilePaths.ConfigFolderPath, "Unwritten", "Events");

    private static readonly string GameFolder = Path.GetDirectoryName(Environment.ProcessPath);
    private static readonly string[] References =
    [
        .. new[] { "System.Private.CoreLib", "System.Runtime", "System.Linq", "System.Collections", "netstandard", "mscorlib", "Assembly-CSharp", "UnityStubs", "Waylith" }
            .Select(name => Path.Combine(GameFolder, name + ".dll")).Where(File.Exists),
        typeof(StoryEvent).Assembly.Location,
    ];

    public static string Fingerprint(string source) => Convert.ToHexString(SHA256.HashData(Encoding.UTF8.GetBytes(source)));

    // In the background, once per code.
    public static Task<Built> Build(string source) => Known.GetOrAdd(Fingerprint(source), _ => Task.Run(() =>
    {
        try
        {
            var (image, problems, names) = Load.Value(source, References, Allowed.Names);
            if (image == null) return new Built(null, problems, names);
            var library = new AssemblyLoadContext(null).LoadFromStream(new MemoryStream(image));
            return new Built(library.GetType("Event"), problems, names);
        }
        catch (Exception e)
        {
            return new Built(null, [], [], "the compiler did not work: " + Text.Clean(e.GetBaseException().Message, 300));
        }
    }));

    // Names the code asks for that this game doesn't have. Game thread only.
    public static List<string> Missing(Built built)
    {
        var missing = new List<string>();
        foreach (var (type, name) in built.Names.Distinct())
        {
            var kind = GenTypes.GetTypeInAnyAssembly(type);
            if (kind == null || GenDefDatabase.GetDefSilentFail(kind, name, specialCaseForSoundDefs: false) != null) continue;
            Colony.Match(name, GenDefDatabase.GetAllDefsInDatabaseForDef(kind), out string hint);
            missing.Add($"there is no {kind.Name} called \"{Text.Clean(name, 60)}\".{hint}");
        }
        return missing;
    }

    public static void Approve(string source)
    {
        Directory.CreateDirectory(Folder);
        File.WriteAllText(Path.Combine(Folder, Fingerprint(source) + ".cs"), source);
    }

    // Null if this computer never approved it.
    public static Task<Built> Approved(string fingerprint)
    {
        if (fingerprint?.Length != 64 || !fingerprint.All(char.IsAsciiHexDigit)) return null; // It comes from a save, and becomes part of a path.
        if (Rehearsal.On && Known.TryGetValue(fingerprint, out var trying)) return trying; // Not approved yet: that is what the rehearsal is for.
        string file = Path.Combine(Folder, fingerprint + ".cs");
        if (!File.Exists(file)) return null;
        string source = File.ReadAllText(file);
        return Fingerprint(source) == fingerprint ? Build(source) : null;
    }
}
