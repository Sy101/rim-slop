using System;
using System.Collections.Generic;
using System.IO;
using System.Linq;
using System.Reflection.Metadata;
using System.Reflection.Metadata.Ecma335;
using System.Reflection.PortableExecutable;
using Microsoft.CodeAnalysis;
using Microsoft.CodeAnalysis.CSharp;
using Microsoft.CodeAnalysis.CSharp.Syntax;

namespace Unwritten;

// CheckReach is what protects the player's computer. The rules about the source only give clearer messages and keep the event from hanging or spoiling a save.
public static class EventCompiler
{
    private const string ClassName = "Event", Base = "StoryEvent";
    private const string Usings = """
        global using System;
        global using System.Collections.Generic;
        global using System.Globalization;
        global using System.Linq;
        global using Unwritten;
        global using RimWorld;
        global using RimWorld.Planet;
        global using UnityEngine;
        global using Verse;
        global using Verse.AI;
        global using Verse.AI.Group;
        """;

    public static (byte[] Image, List<string> Problems, List<(string Type, string Name)> Names) Build(string source, string[] references, ISet<string> allowed)
    {
        var problems = new List<string>();
        var names = new List<(string, string)>();
        var options = new CSharpParseOptions(LanguageVersion.CSharp11);
        var tree = CSharpSyntaxTree.ParseText(source, options);
        var root = tree.GetCompilationUnitRoot();
        CheckSource(root, problems);
        if (problems.Count > 0) return (null, problems, names);

        var compilation = CSharpCompilation.Create("UnwrittenEvent" + Guid.NewGuid().ToString("N"), [CSharpSyntaxTree.ParseText(Usings, options), tree],
            references.Select(path => MetadataReference.CreateFromFile(path)),
            new CSharpCompilationOptions(OutputKind.DynamicallyLinkedLibrary, optimizationLevel: OptimizationLevel.Release, allowUnsafe: false, nullableContextOptions: NullableContextOptions.Disable));
        var errors = compilation.GetDiagnostics().Where(found => found.Severity == DiagnosticSeverity.Error).ToList();
        if (errors.Count > 0) return (null, errors.Take(20).Select(error => Describe(error, tree)).ToList(), names);

        var model = compilation.GetSemanticModel(tree);
        CheckWrites(root, model, problems);
        foreach (var call in root.DescendantNodes().OfType<InvocationExpressionSyntax>())
            if (model.GetSymbolInfo(call).Symbol is IMethodSymbol { Name: "Def", TypeArguments: [var type] } && call.ArgumentList.Arguments is [{ Expression: LiteralExpressionSyntax { Token.Value: string name } }])
                names.Add((type.ToDisplayString(), name));

        var guarded = compilation.ReplaceSyntaxTree(tree, CSharpSyntaxTree.Create((CompilationUnitSyntax)new Guards(model).Visit(root), options));
        using var stream = new MemoryStream();
        var result = guarded.Emit(stream);
        if (!result.Success) problems.AddRange(result.Diagnostics.Where(found => found.Severity == DiagnosticSeverity.Error).Take(5).Select(error => "after adding the loop guards: " + error.GetMessage()));
        else CheckReach(stream.ToArray(), allowed, problems);
        return (problems.Count == 0 ? stream.ToArray() : null, problems.Distinct().ToList(), names);
    }

    private static string Describe(Diagnostic error, SyntaxTree tree)
    {
        if (error.Location.SourceTree != tree) return error.GetMessage();
        int line = error.Location.GetLineSpan().StartLinePosition.Line;
        return $"line {line + 1}, {error.Id}: {error.GetMessage()} in: {tree.GetText().Lines[line].ToString().Trim()}";
    }

    private static void CheckSource(CompilationUnitSyntax root, List<string> problems)
    {
        void Refuse(SyntaxNode node, string why) => problems.Add($"line {node.GetLocation().GetLineSpan().StartLinePosition.Line + 1}: {why}");
        if (root.Members is not [ClassDeclarationSyntax { Identifier.Text: ClassName } only] || only.BaseList?.Types.ToString() != Base)
            problems.Add($"the code must be exactly one class and nothing else: public class {ClassName} : {Base}");
        if (root.ContainsDirectives) problems.Add("no # directives");
        foreach (var node in root.DescendantNodes())
        {
            string why = node switch
            {
                BaseTypeDeclarationSyntax or DelegateDeclarationSyntax when node.Parent is not CompilationUnitSyntax => "no types of your own: they can't be saved. Use Memory",
                BaseFieldDeclarationSyntax field when !field.Modifiers.Any(SyntaxKind.ConstKeyword) => "no fields: they are lost when the player saves and loads. Use Memory or Keep",
                PropertyDeclarationSyntax { AccessorList: { } list } when list.Accessors.Any(accessor => accessor.Body == null && accessor.ExpressionBody == null) => "no automatic properties: they are lost when the player saves and loads. Use Memory or Keep",
                ConstructorDeclarationSyntax or DestructorDeclarationSyntax => "no constructors or destructors. Use Start",
                TryStatementSyntax or ThrowStatementSyntax or ThrowExpressionSyntax => "no try or throw: check for null and for false instead",
                GotoStatementSyntax => "no goto",
                // The loop guard does not reach into the next three.
                AnonymousMethodExpressionSyntax => "no delegate { }: write a lambda",
                QueryExpressionSyntax => "no query syntax: use Where, Select and so on",
                OperatorDeclarationSyntax or ConversionOperatorDeclarationSyntax or IndexerDeclarationSyntax => "no operators or indexers of your own: write a method",
                MakeRefExpressionSyntax or RefValueExpressionSyntax or RefTypeExpressionSyntax => "no __makeref, __refvalue or __reftype",
                SimpleNameSyntax { Identifier.ValueText: "Dispose" } => "never call Dispose",
                LockStatementSyntax or UsingStatementSyntax or UnsafeStatementSyntax or FixedStatementSyntax or AwaitExpressionSyntax => "no lock, using, unsafe or await",
                LocalDeclarationStatementSyntax local when local.UsingKeyword != default => "no using",
                MethodDeclarationSyntax { Body: null, ExpressionBody: null } => "every method needs a body",
                StackAllocArrayCreationExpressionSyntax or ImplicitStackAllocArrayCreationExpressionSyntax => "no stackalloc",
                AttributeListSyntax => "no attributes",
                _ => null,
            };
            if (why != null) Refuse(node, why);
        }
    }

    private static readonly HashSet<string> Changes = ["Add", "AddRange", "AddDistinct", "AddItem", "Insert", "InsertRange", "Remove", "RemoveAt", "RemoveAll", "RemoveRange", "RemoveWhere", "RemoveLast", "Clear", "Sort", "SortBy",
        "SortByDescending", "SortStable", "Reverse", "Shuffle", "SetOrAdd", "TryAdd", "UnionWith", "ExceptWith", "IntersectWith", "Enqueue", "Dequeue", "Push", "Pop",
        "AddUnique", "AddRangeUnique", "AddRangeFast", "PopFront", "SymmetricExceptWith", "Fill", "SetValue",
        "SortByColor", "AddRangeNoAlloc", "AddRangeWhereFast", "InsertIntoSortedList", "RemoveBatchUnordered", "ClearNullAndDestroyed", "Replace", "Increment", "TryPop", "TryDequeue"];

    // These are not kept by the game, or like hediffs have no other record that would no longer fit.
    private static readonly HashSet<string> Changeable = ["HediffSet.hediffs", "IncidentParms", "LookTargets", "PawnGenerationRequest", "DamageResult", "GenCollection.TakeRandomDistinct"];

    // Changes to definitions and static fields are not undone by loading a save.
    // shortcut: a variable is only followed to its declared value: a list that gets into it later, or through a method, a foreach, a lambda, ?: or ??, gets past this, and so do Array.Copy and CopyTo.
    private static void CheckWrites(SyntaxNode root, SemanticModel model, List<string> problems)
    {
        static IEnumerable<ExpressionSyntax> Parts(ExpressionSyntax target) => target is TupleExpressionSyntax tuple ? tuple.Arguments.SelectMany(argument => Parts(argument.Expression)) : [target];
        static ExpressionSyntax Inner(ExpressionSyntax part) => part switch
        {
            MemberAccessExpressionSyntax member => member.Expression,
            ElementAccessExpressionSyntax element => element.Expression,
            ParenthesizedExpressionSyntax brackets => brackets.Expression,
            CastExpressionSyntax cast => cast.Expression,
            BinaryExpressionSyntax { RawKind: (int)SyntaxKind.AsExpression } cast => cast.Left,
            PostfixUnaryExpressionSyntax { RawKind: (int)SyntaxKind.SuppressNullableWarningExpression } sure => sure.Operand,
            MemberBindingExpressionSyntax or ElementBindingExpressionSyntax => part.Ancestors().OfType<ConditionalAccessExpressionSyntax>().First(access => access.WhenNotNull.Span.Contains(part.Span)).Expression,
            ConditionalAccessExpressionSyntax access => access.WhenNotNull,
            _ => null,
        };
        ExpressionSyntax List(InvocationExpressionSyntax call) => model.GetSymbolInfo(call).Symbol switch
        {
            IMethodSymbol { ContainingType.Name: "Enumerable" } => null,
            IMethodSymbol { IsStatic: true } => call.ArgumentList.Arguments.FirstOrDefault()?.Expression,
            _ => Inner(call.Expression),
        };
        static ExpressionSyntax Source(ISymbol symbol) => symbol is ILocalSymbol { Type.IsReferenceType: true } && symbol.DeclaringSyntaxReferences[0].GetSyntax() is VariableDeclaratorSyntax variable ? variable.Initializer?.Value : null;
        static bool IsList(ITypeSymbol type) => type is { SpecialType: not SpecialType.System_String } && type.AllInterfaces.Append(type).Any(each => each.Name == "IEnumerable");
        static bool Kept(ISymbol symbol, ITypeSymbol type)
        {
            if (symbol is not (IFieldSymbol or IPropertySymbol or IMethodSymbol) || symbol.ContainingAssembly?.Name != "Assembly-CSharp") return false;
            string owner = symbol.ContainingType.Name;
            for (var kind = type; kind != null; kind = kind.BaseType) if (kind.Name == "ThingOwner") return owner is "Map" or "Thing"; // All that lies on the map.
            return !Changeable.Contains(owner) && !Changeable.Contains(owner + "." + symbol.Name);
        }
        foreach (var node in root.DescendantNodes())
        {
            bool assigned = node is not (InvocationExpressionSyntax or MemberAccessExpressionSyntax);
            var changed = node switch
            {
                AssignmentExpressionSyntax assignment => assignment.Left,
                PrefixUnaryExpressionSyntax { RawKind: (int)SyntaxKind.PreIncrementExpression or (int)SyntaxKind.PreDecrementExpression } prefix => prefix.Operand,
                PostfixUnaryExpressionSyntax { RawKind: (int)SyntaxKind.PostIncrementExpression or (int)SyntaxKind.PostDecrementExpression } postfix => postfix.Operand,
                ArgumentSyntax { RefKindKeyword.RawKind: (int)SyntaxKind.RefKeyword or (int)SyntaxKind.OutKeyword } argument => argument.Expression,
                RefExpressionSyntax reference => reference.Expression,
                InvocationExpressionSyntax { Expression: MemberAccessExpressionSyntax or MemberBindingExpressionSyntax } call when Changes.Contains(Called(call))
                    && List(call) is { } list && model.GetTypeInfo(list).Type is not ({ SpecialType: SpecialType.System_String } or { Name: "TaggedString" }) => list,
                MemberAccessExpressionSyntax { Parent: not InvocationExpressionSyntax } group when Changes.Contains(group.Name.Identifier.ValueText) && model.GetSymbolInfo(group).Symbol is IMethodSymbol => group.Expression,
                _ => null,
            };
            foreach (var target in changed == null ? [] : Parts(changed)) for (var (part, inList) = (target, true); part != null;)
            {
                bool Shared(ITypeSymbol type)
                {
                    for (; type != null; type = type.BaseType)
                        if (type.ToDisplayString() is "Verse.Def" or "Verse.CompProperties" || type.Name.EndsWith("Properties")) return true;
                    return false;
                }
                var symbol = model.GetSymbolInfo(part).Symbol;
                var inner = Inner(part) ?? (part == target && assigned ? null : Source(symbol));
                if (symbol is IFieldSymbol or IPropertySymbol && Shared(symbol.ContainingType) || inner != null && Shared(model.GetTypeInfo(inner).Type))
                {
                    problems.Add($"line {node.GetLocation().GetLineSpan().StartLinePosition.Line + 1}: never change a definition ({target}): it would change everything of that kind for good");
                    break;
                }
                if (symbol is IFieldSymbol { IsStatic: true, IsConst: false })
                {
                    problems.Add($"line {node.GetLocation().GetLineSpan().StartLinePosition.Line + 1}: never change the game's own static data ({part}): it would stay changed until the game is restarted. Use a variable of your own, for a list or array a copy made with ToList()");
                    break;
                }
                var type = model.GetTypeInfo(part).Type;
                if (inList && IsList(type) && Kept(symbol, type))
                {
                    problems.Add($"line {node.GetLocation().GetLineSpan().StartLinePosition.Line + 1}: never change a list the game keeps ({part}): things would vanish from the colony. For a list of your own make a copy with ToList(), and to change the game use its methods, such as Destroy, DeSpawn or RemoveTrait");
                    break;
                }
                // Past a thing in the list it is no longer the list that is changed.
                inList &= IsList(type) || type is not { IsReferenceType: true } || (part == target && assigned);
                part = inner;
            }
        }
    }

    private static string Called(InvocationExpressionSyntax call) => (call.Expression as MemberAccessExpressionSyntax)?.Name.Identifier.ValueText ?? ((MemberBindingExpressionSyntax)call.Expression).Name.Identifier.ValueText;

    // The reference tables list everything the library uses from outside, also what the compiler adds by itself.
    private static void CheckReach(byte[] image, ISet<string> allowed, List<string> problems)
    {
        using var file = new PEReader(new MemoryStream(image));
        var reader = file.GetMetadataReader();
        if (reader.GetTableRowCount(TableIndex.ImplMap) > 0 || reader.GetTableRowCount(TableIndex.ModuleRef) > 0) problems.Add("no native code");

        foreach (var handle in reader.MemberReferences)
        {
            var member = reader.GetMemberReference(handle);
            string type = Owner(reader, member.Parent), name = reader.GetString(member.Name);
            if (type == "") continue;
            if (name.StartsWith("add_")) { problems.Add($"never subscribe to an event of the game ({type}.{name[4..]}): it would go on after yours has ended. Look in EveryHour instead"); continue; }
            if (name == ".ctor" && type.EndsWith("Def")) { problems.Add($"no new definitions: {type}"); continue; }
            bool all = allowed.Contains(type) && !allowed.Contains($"-{type}.{name}") && !allowed.Contains("-*." + name);
            if (!all && !allowed.Contains($"{type}.{name}")) problems.Add($"{type}.{name} is not allowed. Use only the allowed types");
        }
        foreach (var handle in reader.TypeDefinitions)
        {
            var type = reader.GetTypeDefinition(handle);
            string name = reader.GetString(type.Name);
            if (name[0] != '<' && name != ClassName && !type.IsNested && reader.GetString(type.Namespace) is not ("Microsoft.CodeAnalysis" or "System.Runtime.CompilerServices")) problems.Add($"no types of your own: {name}");
        }
        foreach (var handle in reader.MethodDefinitions)
        {
            var method = reader.GetMethodDefinition(handle);
            if (method.RelativeVirtualAddress == 0) { problems.Add("every method needs a body"); continue; }
            if (file.GetMethodBody(method.RelativeVirtualAddress).ExceptionRegions.Any(region => region.Kind is ExceptionRegionKind.Catch or ExceptionRegionKind.Filter)) problems.Add("no catch");
        }
    }

    // "" is the library's own and always allowed.
    private static string Owner(MetadataReader reader, EntityHandle parent)
    {
        switch (parent.Kind)
        {
            case HandleKind.TypeReference: return Name(reader, (TypeReferenceHandle)parent);
            case HandleKind.TypeDefinition: return "";
            case HandleKind.TypeSpecification:
                var blob = reader.GetBlobReader(reader.GetTypeSpecification((TypeSpecificationHandle)parent).Signature);
                switch (blob.ReadSignatureTypeCode())
                {
                    case SignatureTypeCode.GenericTypeInstance:
                        blob.ReadCompressedInteger(); // Skips whether it is a class or a struct.
                        return Owner(reader, blob.ReadTypeHandle());
                    case SignatureTypeCode.Array: return ""; // The accessors of arrays with several dimensions.
                }
                break;
        }
        return "(unusual code)";
    }

    private static string Name(MetadataReader reader, TypeReferenceHandle handle)
    {
        var type = reader.GetTypeReference(handle);
        string name = reader.GetString(type.Name), space = reader.GetString(type.Namespace);
        if (type.ResolutionScope.Kind == HandleKind.TypeReference) return Name(reader, (TypeReferenceHandle)type.ResolutionScope) + "/" + name;
        return space == "" ? name : space + "." + name;
    }

    private sealed class Guards(SemanticModel model) : CSharpSyntaxRewriter
    {
        private static readonly StatementSyntax Guard = SyntaxFactory.ParseStatement("global::Unwritten.Guard.Tick();");

        private static BlockSyntax Guarded(StatementSyntax body) => body is BlockSyntax block ? block.WithStatements(block.Statements.Insert(0, Guard)) : SyntaxFactory.Block(Guard, body);

        private static BlockSyntax Guarded(ExpressionSyntax value, bool nothing)
        {
            value = value.WithLeadingTrivia(SyntaxFactory.Space);
            return SyntaxFactory.Block(Guard, nothing ? SyntaxFactory.ExpressionStatement(value) : SyntaxFactory.ReturnStatement(value));
        }

        public override SyntaxNode VisitForStatement(ForStatementSyntax node) => ((ForStatementSyntax)base.VisitForStatement(node)) is var it ? it.WithStatement(Guarded(it.Statement)) : null;
        public override SyntaxNode VisitForEachStatement(ForEachStatementSyntax node) => ((ForEachStatementSyntax)base.VisitForEachStatement(node)) is var it ? it.WithStatement(Guarded(it.Statement)) : null;
        public override SyntaxNode VisitForEachVariableStatement(ForEachVariableStatementSyntax node) => ((ForEachVariableStatementSyntax)base.VisitForEachVariableStatement(node)) is var it ? it.WithStatement(Guarded(it.Statement)) : null;
        public override SyntaxNode VisitWhileStatement(WhileStatementSyntax node) => ((WhileStatementSyntax)base.VisitWhileStatement(node)) is var it ? it.WithStatement(Guarded(it.Statement)) : null;
        public override SyntaxNode VisitDoStatement(DoStatementSyntax node) => ((DoStatementSyntax)base.VisitDoStatement(node)) is var it ? it.WithStatement(Guarded(it.Statement)) : null;

        public override SyntaxNode VisitMethodDeclaration(MethodDeclarationSyntax node)
        {
            bool nothing = model.GetDeclaredSymbol(node).ReturnsVoid;
            var it = (MethodDeclarationSyntax)base.VisitMethodDeclaration(node);
            return it.ExpressionBody == null ? it.WithBody(Guarded(it.Body)) : it.WithBody(Guarded(it.ExpressionBody.Expression, nothing)).WithExpressionBody(null).WithSemicolonToken(default);
        }

        public override SyntaxNode VisitLocalFunctionStatement(LocalFunctionStatementSyntax node)
        {
            bool nothing = ((IMethodSymbol)model.GetDeclaredSymbol(node)).ReturnsVoid;
            var it = (LocalFunctionStatementSyntax)base.VisitLocalFunctionStatement(node);
            return it.ExpressionBody == null ? it.WithBody(Guarded(it.Body)) : it.WithBody(Guarded(it.ExpressionBody.Expression, nothing)).WithExpressionBody(null).WithSemicolonToken(default);
        }

        public override SyntaxNode VisitPropertyDeclaration(PropertyDeclarationSyntax node)
        {
            var it = (PropertyDeclarationSyntax)base.VisitPropertyDeclaration(node);
            if (it.ExpressionBody == null) return it;
            var getter = SyntaxFactory.AccessorDeclaration(SyntaxKind.GetAccessorDeclaration, Guarded(it.ExpressionBody.Expression, nothing: false));
            return it.WithAccessorList(SyntaxFactory.AccessorList([getter])).WithExpressionBody(null).WithSemicolonToken(default);
        }

        public override SyntaxNode VisitAccessorDeclaration(AccessorDeclarationSyntax node)
        {
            var it = (AccessorDeclarationSyntax)base.VisitAccessorDeclaration(node);
            return it.ExpressionBody == null ? it.WithBody(Guarded(it.Body)) : it.WithBody(Guarded(it.ExpressionBody.Expression, !node.IsKind(SyntaxKind.GetAccessorDeclaration))).WithExpressionBody(null).WithSemicolonToken(default);
        }

        public override SyntaxNode VisitSimpleLambdaExpression(SimpleLambdaExpressionSyntax node) => Lambda(node, (LambdaExpressionSyntax)base.VisitSimpleLambdaExpression(node));
        public override SyntaxNode VisitParenthesizedLambdaExpression(ParenthesizedLambdaExpressionSyntax node) => Lambda(node, (LambdaExpressionSyntax)base.VisitParenthesizedLambdaExpression(node));

        private LambdaExpressionSyntax Lambda(LambdaExpressionSyntax node, LambdaExpressionSyntax it)
        {
            bool nothing = model.GetSymbolInfo(node).Symbol is IMethodSymbol { ReturnsVoid: true };
            return it.Block != null ? it.WithBlock(Guarded(it.Block)) : it.WithExpressionBody(null).WithBlock(Guarded(it.ExpressionBody, nothing));
        }
    }
}
