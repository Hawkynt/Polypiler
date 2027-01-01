using System;
using System.Collections.Generic;
using System.Linq;
using Microsoft.CodeAnalysis;
using Microsoft.CodeAnalysis.CSharp;
using Microsoft.CodeAnalysis.CSharp.Syntax;

namespace Polypiler.Tooling.Corpus;

/// <summary>An integer type a method of the corpus takes or returns.</summary>
/// <param name="Bits">Its width.</param>
/// <param name="Signed">Whether it is signed.</param>
public sealed record CSharpCorpusInteger(int Bits, bool Signed);

/// <summary>A method as a driver calls it.</summary>
/// <param name="Name">Its name.</param>
/// <param name="Parameters">The C# types of its parameters: <see cref="CSharpCorpusSource.Span"/> or a key of <see cref="CSharpCorpusSource.Integers"/>.</param>
/// <param name="Returns">The C# type of its result: <see cref="CSharpCorpusSource.Bytes"/> or a key of <see cref="CSharpCorpusSource.Integers"/>.</param>
public sealed record CSharpCorpusSignature(string Name, IReadOnlyList<string> Parameters, string Returns) {

  /// <summary>The names of its parameters, by which an entry lists their values.</summary>
  public IReadOnlyList<string> Names { get; init; } = [];

}

/// <summary>
/// One class cut out of an upstream file (#2886), as the C# frontend takes it: a file of its own with the
/// usings of the original, those <c>ImplicitUsings</c> adds to every file of the upstream projects, its
/// namespace and the class, with the types it uses behind it (#3858). The text of every type is that of the
/// original, but for names that go through a namespace of the fixture, which the cut file does not have (#4221).
/// </summary>
/// <param name="Namespace">The namespace of the class, empty for none.</param>
/// <param name="Type">The class.</param>
/// <param name="Methods">The methods asked for, in that order.</param>
/// <param name="Text">The file to translate.</param>
public sealed record CSharpCorpusSource(string Namespace, string Type, IReadOnlyList<CSharpCorpusSignature> Methods, string Text) {

  /// <summary>The one parameter type that is no integer.</summary>
  public const string Span = "ReadOnlySpan<byte>";

  /// <summary>The one result type that is no integer.</summary>
  public const string Bytes = "byte[]";

  /// <summary>The integer types, by their C# keywords.</summary>
  public static IReadOnlyDictionary<string, CSharpCorpusInteger> Integers { get; } = new Dictionary<string, CSharpCorpusInteger>(StringComparer.Ordinal) {
    ["byte"] = new(8, false), ["sbyte"] = new(8, true),
    ["ushort"] = new(16, false), ["short"] = new(16, true),
    ["uint"] = new(32, false), ["int"] = new(32, true),
    ["ulong"] = new(64, false), ["long"] = new(64, true)
  };

  /// <summary>The usings the SDK adds, but <c>System.Net.Http</c>, whose assembly the frontend references only for an import with the implicit usings.</summary>
  private static readonly string[] _implicit = ["System", "System.Collections.Generic", "System.IO", "System.Linq", "System.Threading", "System.Threading.Tasks"];

  /// <summary>Cuts the class of an entry out of the text of its file.</summary>
  /// <param name="entry">The entry.</param>
  /// <param name="text">The text of the file.</param>
  /// <param name="licence">The licence of the file, which the cut file states.</param>
  /// <param name="others">The other files of the fixture, which may declare types the class uses.</param>
  /// <exception cref="CorpusException">The files have no such class or used type, or a method cannot be called by a driver (<c>PLY0026</c>).</exception>
  public static CSharpCorpusSource Cut(CSharpCorpusEntry entry, string text, string licence, IReadOnlyList<string>? others = null) {
    ArgumentNullException.ThrowIfNull(entry);
    var root = CSharpSyntaxTree.ParseText(text).GetCompilationUnitRoot();
    var scope = Scope(root);
    var type = Class(root, entry.Type)
      ?? throw CSharpCorpusList.Problem($"entry '{entry.Id}': the file declares no class '{entry.Type}'");

    var methods = entry.Methods.Select(method => Signature(entry, type, method.Name)).ToList();
    var name = scope?.Name.ToString() ?? "";
    CompilationUnitSyntax[] roots = [root, .. (others ?? []).Select(other => CSharpSyntaxTree.ParseText(other).GetCompilationUnitRoot())];
    var used = Used(entry, type, roots);
    // All of it stands in the namespace of the class, so that those of the files need not exist.
    var spaces = used.Count == 0 ? [] : roots.Select(Scope).OfType<BaseNamespaceDeclarationSyntax>().Select(space => space.Name.ToString()).ToHashSet(StringComparer.Ordinal);
    var usings = _implicit.Select(space => $"using {space};")
      .Concat(used.Select(part => part.Root).Prepend(root).Distinct().SelectMany(file => file.Usings.Concat(Scope(file)?.Usings ?? [])).Where(declared => declared.Name is not { } space || !spaces.Contains(space.ToString())).Select(declared => declared.ToString()))
      .Distinct(StringComparer.Ordinal);
    // What only the original runs, the encoder of a decoder for one, needs no translation.
    var kept = entry.Adapter is null ? type : type.RemoveNodes(type.Members.OfType<MethodDeclarationSyntax>().Where(method => method.Modifiers.Any(SyntaxKind.PublicKeyword) && methods.TrueForAll(listed => listed.Name != method.Identifier.Text)), SyntaxRemoveOptions.KeepNoTrivia)!;
    var names = new Unqualified(used.Select(part => (Scope(part.Root)?.Name.ToString() ?? "", Name(part.Type)!)).ToHashSet());
    var types = used.Select(part => part.Type).Prepend(kept).Select(part => names.Visit(part)!.ToFullString().TrimStart('\r', '\n').TrimEnd());
    var cut = $"// SPDX-License-Identifier: {licence}\n{string.Join('\n', usings)}\n\n{(name.Length == 0 ? "" : $"namespace {name};\n\n")}{string.Join("\n\n", types)}\n";
    return new(name, entry.Type, methods, cut);
  }

  /// <summary>
  /// The file of an entry's adapter (#4042): a public static class with the members the entry writes, in the
  /// namespace of the first file of the fixture, which sees the namespaces of the others. It is compiled with
  /// the original and translated in front of the types it uses, so both programs run the same calls.
  /// </summary>
  /// <param name="entry">The entry.</param>
  /// <param name="members">The members of the class.</param>
  /// <param name="files">The texts of the fixture's files.</param>
  /// <exception cref="CorpusException">The members are no C# or leave their class, or a file declares its name (<c>PLY0026</c>).</exception>
  public static string Adapter(CSharpCorpusEntry entry, string members, IReadOnlyList<string> files) {
    ArgumentNullException.ThrowIfNull(entry);
    ArgumentNullException.ThrowIfNull(members);
    ArgumentNullException.ThrowIfNull(files);
    CorpusException Problem(string reason) => CSharpCorpusList.Problem($"entry '{entry.Id}': the adapter '{entry.Type}' {reason}");

    var roots = files.Select(file => CSharpSyntaxTree.ParseText(file).GetCompilationUnitRoot()).ToList();
    if (roots.SelectMany(Members).Any(member => Name(member) == entry.Type))
      throw Problem("has the name of a type of the fixture");

    var spaces = roots.Select(root => Scope(root)?.Name.ToString() ?? "").ToList();
    var usings = spaces.Skip(1).Where(space => space.Length > 0 && space != spaces[0]).Distinct(StringComparer.Ordinal).Select(space => $"using {space};\n");
    var text = $"{string.Concat(usings)}{(spaces[0].Length == 0 ? "" : $"namespace {spaces[0]};\n")}public static class {entry.Type} {{\n{members.TrimEnd()}\n}}\n";
    var tree = CSharpSyntaxTree.ParseText(text);
    if (tree.GetDiagnostics().FirstOrDefault(diagnostic => diagnostic.Severity == DiagnosticSeverity.Error) is { } error)
      throw Problem($"is no C#: {error.GetMessage(System.Globalization.CultureInfo.InvariantCulture)}");
    if (Members(tree.GetCompilationUnitRoot()).Count(member => member is not BaseNamespaceDeclarationSyntax) != 1)
      throw Problem("declares something outside its class");
    return text;
  }

  /// <summary>Whether a file declares a class at its top level or in its namespace.</summary>
  /// <param name="text">The text of the file.</param>
  /// <param name="type">The class.</param>
  public static bool Declares(string text, string type) => Class(CSharpSyntaxTree.ParseText(text).GetCompilationUnitRoot(), type) is not null;

  /// <summary>
  /// The types an entry uses, every part of each with its file. The translated module is named after the
  /// first public static class (docs/architecture/CSHARP-FRONTEND.md), which has to be that of the entry.
  /// </summary>
  private static List<(CompilationUnitSyntax Root, MemberDeclarationSyntax Type)> Used(CSharpCorpusEntry entry, ClassDeclarationSyntax type, IReadOnlyList<CompilationUnitSyntax> roots) {
    CorpusException Problem(string reason) => CSharpCorpusList.Problem($"entry '{entry.Id}': {reason}");

    var uses = entry.Uses ?? [];
    if (uses.Prepend(entry.Type).GroupBy(name => name, StringComparer.Ordinal).FirstOrDefault(named => named.Count() > 1) is { } twice)
      throw Problem($"the type '{twice.Key}' is named twice");

    var used = new List<(CompilationUnitSyntax Root, MemberDeclarationSyntax Type)>();
    foreach (var name in uses) {
      var parts = roots.SelectMany(root => Members(root).Where(member => Name(member) == name).Select(member => (root, member))).ToList();
      if (parts.Count == 0)
        throw Problem($"no file of the fixture declares the type '{name}' it uses");
      if (!type.Modifiers.Any(SyntaxKind.PublicKeyword) && parts.Any(part => part.member.Modifiers.Any(SyntaxKind.PublicKeyword) && part.member.Modifiers.Any(SyntaxKind.StaticKeyword)))
        throw Problem($"the used class '{name}' is public and '{entry.Type}' is not: the translation would be named after '{name}'");
      used.AddRange(parts);
    }

    return used;
  }

  /// <summary>Takes the namespace out of the name of a used type, written whole or from any part of it on.</summary>
  private sealed class Unqualified(IReadOnlySet<(string Space, string Type)> used) : CSharpSyntaxRewriter {

    public override SyntaxNode? VisitQualifiedName(QualifiedNameSyntax node)
      => this.Names(node.Left, node.Right) ? node.Right.WithTriviaFrom(node) : base.VisitQualifiedName(node);

    public override SyntaxNode? VisitMemberAccessExpression(MemberAccessExpressionSyntax node)
      => this.Names(node.Expression, node.Name) ? node.Name.WithTriviaFrom(node) : base.VisitMemberAccessExpression(node);

    private bool Names(SyntaxNode left, SimpleNameSyntax right) {
      var space = left.ToString();
      return used.Any(type => type.Type == right.Identifier.Text && (type.Space == space || type.Space.EndsWith("." + space, StringComparison.Ordinal)));
    }

  }

  private static string? Name(MemberDeclarationSyntax member) => member switch {
    BaseTypeDeclarationSyntax type => type.Identifier.Text,
    DelegateDeclarationSyntax type => type.Identifier.Text,
    _ => null
  };

  private static IEnumerable<MemberDeclarationSyntax> Members(CompilationUnitSyntax root) => root.Members.Concat(Scope(root)?.Members ?? []);

  private static BaseNamespaceDeclarationSyntax? Scope(CompilationUnitSyntax root) => root.Members.OfType<BaseNamespaceDeclarationSyntax>().FirstOrDefault();

  private static ClassDeclarationSyntax? Class(CompilationUnitSyntax root, string type)
    => Members(root).OfType<ClassDeclarationSyntax>().FirstOrDefault(declared => declared.Identifier.Text == type);

  private static CSharpCorpusSignature Signature(CSharpCorpusEntry entry, ClassDeclarationSyntax type, string name) {
    CorpusException Problem(string reason) => CSharpCorpusList.Problem($"entry '{entry.Id}': {entry.Type}.{name} {reason}");

    var declared = type.Members.OfType<MethodDeclarationSyntax>().Where(method => method.Identifier.Text == name).ToList();
    if (declared.Count != 1)
      throw Problem(declared.Count == 0 ? "is not declared" : "is overloaded");

    var found = declared[0];
    if (!found.Modifiers.Any(SyntaxKind.PublicKeyword) || !found.Modifiers.Any(SyntaxKind.StaticKeyword))
      throw Problem("is not public and static");
    var returns = found.ReturnType.ToString();
    if (returns != Bytes && !Integers.ContainsKey(returns))
      throw Problem($"returns {returns}, neither an integer nor {Bytes}");

    var parameters = found.ParameterList.Parameters.Select(parameter => string.Join(' ', [.. parameter.Modifiers.Select(modifier => modifier.Text), parameter.Type!.ToString()])).ToList();
    if (parameters.FirstOrDefault(parameter => parameter != Span && !Integers.ContainsKey(parameter)) is { } other)
      throw Problem($"takes {other}, neither {Span} nor an integer");
    return new(name, parameters, returns) { Names = [.. found.ParameterList.Parameters.Select(parameter => parameter.Identifier.Text)] };
  }

}
