using System;
using System.Collections.Generic;
using System.Linq;
using System.Reflection;
using System.Text;
using Verse;

namespace Unwritten;

// Shows the AI what the game really offers, read from the game that is running. What it remembers from training is often an older version.
public static class EventReference
{
    private const BindingFlags Shown = BindingFlags.Public | BindingFlags.Instance | BindingFlags.Static | BindingFlags.DeclaredOnly;

    public static string TypeList => string.Join(", ", Allowed.GameTypes.Select(name => name[(name.LastIndexOf('.') + 1)..].Split('`')[0].Replace('/', '.')).Distinct());

    // "PawnGenerator" lists what a type can do, "ThingDef: mortar" searches the names of a kind of definition.
    public static string Look(string query, int max = 6000)
    {
        query = Text.Clean(query, 80);
        string[] parts = query.Split(':', 2);
        string name = parts[0].Trim();
        string result = parts.Length == 2 ? Names(name, parts[1].Trim()) : Members(name);
        return $"--- {query} ---\n{(result.Length > max ? result[..max] + "\n(more left out)" : result)}";
    }

    private static Type Find(string name) =>
        name == nameof(StoryEvent) ? typeof(StoryEvent) : Allowed.GameTypes.Where(full => full.Split('.', '/')[^1].Split('`')[0].Equals(name.Split('.')[^1], StringComparison.OrdinalIgnoreCase))
            .Select(full => typeof(Thing).Assembly.GetType(full.Replace('/', '+'))).FirstOrDefault(type => type != null);

    private static string Names(string kind, string words)
    {
        var type = GenTypes.GetTypeInAnyAssembly(kind) ?? GenTypes.GetTypeInAnyAssembly("RimWorld." + kind);
        if (type == null || !typeof(Def).IsAssignableFrom(type)) return "not a kind of definition";
        var wanted = words.Split(' ', StringSplitOptions.RemoveEmptyEntries);
        var found = GenDefDatabase.GetAllDefsInDatabaseForDef(type)
            .Select(def => (def, score: wanted.Sum(word => Math.Max(Text.Likeness(def.defName, word), Text.Likeness(def.label, word)) is var like && like > 0.5f ? like : 0)))
            .Where(pair => wanted.Length == 0 || pair.score > 0).OrderByDescending(pair => pair.score).Take(40).Select(pair => $"{pair.def.defName} ({Text.Clean(pair.def.label, 40)})").ToList();
        return found.Count > 0 ? string.Join(", ", found) : "nothing found";
    }

    private static string Members(string name)
    {
        var type = Find(name);
        if (type == null) return "not an allowed type";
        string full = type.FullName.Replace('+', '/');
        var text = new StringBuilder(type.BaseType is { } parent && parent != typeof(object) ? $"{Short(type)} : {Short(parent)}\n" : Short(type) + "\n");
        bool Fine(MemberInfo member) => member.GetCustomAttribute<ObsoleteAttribute>() == null && !Allowed.Names.Contains($"-{full}.{member.Name}") && !Allowed.Names.Contains("-*." + member.Name);
        foreach (var made in type.GetConstructors(Shown).Where(made => made.GetParameters().Length > 0 && Fine(made))) text.Append($"new {Short(type)}({Parameters(made)})\n");
        foreach (var field in type.GetFields(Shown).Where(Fine)) text.Append($"{(field.IsStatic ? "static " : "")}{Short(field.FieldType)} {field.Name}\n");
        foreach (var property in type.GetProperties(Shown).Where(Fine)) text.Append($"{(property.GetAccessors()[0].IsStatic ? "static " : "")}{Short(property.PropertyType)} {property.Name} {{ {(property.GetGetMethod() != null ? "get; " : "")}{(property.GetSetMethod() != null ? "set; " : "")}}}\n");
        foreach (var method in type.GetMethods(Shown).Where(method => !method.IsSpecialName && Fine(method) && method.GetBaseDefinition() == method))
            text.Append($"{(method.IsStatic ? "static " : "")}{Short(method.ReturnType)} {method.Name}{(method.IsGenericMethod ? $"<{string.Join(", ", method.GetGenericArguments().Select(Short))}>" : "")}({Parameters(method)})\n");
        return text.ToString();
    }

    private static string Parameters(MethodBase method) => string.Join(", ", method.GetParameters().Select(one =>
        $"{(one.IsOut ? "out " : one.ParameterType.IsByRef ? "ref " : "")}{Short(one.ParameterType)} {one.Name}{(one.HasDefaultValue ? " = " + (one.DefaultValue ?? "default") : "")}"));

    private static string Short(Type type)
    {
        if (type.IsByRef) return Short(type.GetElementType());
        if (type.IsArray) return Short(type.GetElementType()) + "[]";
        if (Nullable.GetUnderlyingType(type) is { } inner) return Short(inner) + "?";
        string name = type.Name switch { "Int32" => "int", "Single" => "float", "Boolean" => "bool", "String" => "string", "Void" => "void", _ => type.Name.Split('`')[0] };
        if (type.IsNested && !type.IsGenericParameter) name = Short(type.DeclaringType) + "." + name;
        return type.IsGenericType ? $"{name}<{string.Join(", ", type.GetGenericArguments().Select(Short))}>" : name;
    }
}
