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
public sealed record CSharpCorpusSignature(string Name, IReadOnlyList<string> Parameters, string Returns);

/// <summary>
/// One class cut out of an upstream file (#2886), as the C# frontend takes it: a file of its own with the
/// usings of the original, those <c>ImplicitUsings</c> adds to every file of the upstream projects, its
/// namespace and the class. The text of the class is that of the original.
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

  /// <summary>The usings the SDK adds, but <c>System.Net.Http</c>, whose assembly the frontend does not reference.</summary>
  private static readonly string[] _implicit = ["System", "System.Collections.Generic", "System.IO", "System.Linq", "System.Threading", "System.Threading.Tasks"];

  /// <summary>Cuts the class of an entry out of the text of its file.</summary>
  /// <param name="entry">The entry.</param>
  /// <param name="text">The text of the file.</param>
  /// <param name="licence">The licence of the file, which the cut file states.</param>
  /// <exception cref="CorpusException">The file has no such class, or a method cannot be called by a driver (<c>PLY0026</c>).</exception>
  public static CSharpCorpusSource Cut(CSharpCorpusEntry entry, string text, string licence) {
    ArgumentNullException.ThrowIfNull(entry);
    var root = CSharpSyntaxTree.ParseText(text).GetCompilationUnitRoot();
    var scope = Scope(root);
    var type = Class(root, entry.Type)
      ?? throw CSharpCorpusList.Problem($"entry '{entry.Id}': the file declares no class '{entry.Type}'");

    var methods = entry.Methods.Select(method => Signature(entry, type, method.Name)).ToList();
    var name = scope?.Name.ToString() ?? "";
    var usings = _implicit.Select(space => $"using {space};").Concat(root.Usings.Concat(scope?.Usings ?? []).Select(declared => declared.ToString())).Distinct(StringComparer.Ordinal);
    var cut = $"// SPDX-License-Identifier: {licence}\n{string.Join('\n', usings)}\n\n{(name.Length == 0 ? "" : $"namespace {name};\n\n")}{type.ToFullString().TrimStart('\r', '\n').TrimEnd()}\n";
    return new(name, entry.Type, methods, cut);
  }

  /// <summary>Whether a file declares a class at its top level or in its namespace.</summary>
  /// <param name="text">The text of the file.</param>
  /// <param name="type">The class.</param>
  public static bool Declares(string text, string type) => Class(CSharpSyntaxTree.ParseText(text).GetCompilationUnitRoot(), type) is not null;

  private static BaseNamespaceDeclarationSyntax? Scope(CompilationUnitSyntax root) => root.Members.OfType<BaseNamespaceDeclarationSyntax>().FirstOrDefault();

  private static ClassDeclarationSyntax? Class(CompilationUnitSyntax root, string type)
    => root.Members.Concat(Scope(root)?.Members ?? []).OfType<ClassDeclarationSyntax>().FirstOrDefault(declared => declared.Identifier.Text == type);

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
    return new(name, parameters, returns);
  }

}
