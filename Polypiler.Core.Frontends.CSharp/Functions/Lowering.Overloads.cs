using System;
using System.Collections.Generic;
using System.Linq;
using Microsoft.CodeAnalysis;
using Microsoft.CodeAnalysis.CSharp;
using Microsoft.CodeAnalysis.CSharp.Syntax;
using Polypiler.Core.IR;

namespace Polypiler.Core.Frontends.CSharp;

/// <summary>
/// Methods of the static class that share a name (#2902). A function of the IR has a name of its own,
/// so one of them keeps the name and every other is named after its parameters as well. Which of them
/// a call reaches is what the compiler bound.
/// </summary>
internal sealed partial class Lowering {

  /// <summary>
  /// The methods of the static class that share their name with another, by what the IR calls them, with
  /// the method whose name a target with overloads gives them (<see cref="IrFunction.OverloadOf"/>).
  /// </summary>
  private readonly Dictionary<IMethodSymbol, (string Name, string? OverloadOf)> _overloads = new(SymbolEqualityComparer.Default);

  /// <summary>The name in the IR of a method of the static class that is not generic.</summary>
  private string NameOf(IMethodSymbol method) => this._overloads.TryGetValue(method, out var overload) ? overload.Name : method.Name;

  /// <summary>
  /// Names the methods that share a name, before anything that calls one is lowered. The first public
  /// one keeps the name, or the first where none is public.
  /// </summary>
  private void DeclareOverloads(IEnumerable<(string Path, BoundModel Model, ClassDeclarationSyntax Type)> classes) {
    var methods = classes.SelectMany(part => part.Type.Members.OfType<MethodDeclarationSyntax>()
      .Select(method => (part.Path, part.Model, Syntax: method, Symbol: (IMethodSymbol)part.Model.GetDeclaredSymbol(method)!)));
    var taken = new HashSet<string>();
    foreach (var group in methods.GroupBy(method => method.Symbol.Name).Where(group => group.Skip(1).Any())) {
      var keeper = group.FirstOrDefault(method => IsPublic(method.Symbol), group.First());
      var spelled = new List<(IMethodSymbol Symbol, IReadOnlyList<IrType> Types)>();
      foreach (var method in group.OrderBy(method => method != keeper)) {
        (path, model) = (method.Path, method.Model);
        try {
          if (method.Symbol.IsGenericMethod || IsForeignDeclaration(method.Syntax) || this.Intrinsics.ContainsKey(group.Key))
            throw new UnsupportedException(method.Syntax, $"overloading of the generic, native or intrinsic method {group.Key}");

          var types = method.Symbol.Parameters.Select(parameter => this.Map(parameter.Type, method.Syntax)).ToList();
          var alike = IsPublic(method.Symbol) && spelled.All(other => ToldApart(method.Symbol, types, other.Symbol, other.Types));
          if (alike)
            spelled.Add((method.Symbol, types));

          this._overloads[method.Symbol] = method == keeper
            ? (group.Key, null)
            : (this.Unused(OverloadName(method.Symbol, types), taken), alike ? group.Key : null);
        } catch (UnsupportedException unsupported) {
          this.Report(unsupported);
        }
      }
    }
  }

  private static bool IsPublic(IMethodSymbol method) => method.DeclaredAccessibility == Accessibility.Public;

  /// <summary>The name, or the name with the first number from 2 on that no symbol of the source and no overload before it has.</summary>
  private string Unused(string name, HashSet<string> taken) {
    var unused = name;
    for (var suffix = 2; model.Inner.Compilation.ContainsSymbolsWithName(unused, SymbolFilter.Type | SymbolFilter.Member) || !taken.Add(unused); ++suffix)
      unused = $"{name}_{suffix}";

    return unused;
  }

  /// <summary>The name of an overload: that of the method, then how each parameter is passed and its type, in letters, digits and <c>_</c>.</summary>
  private static string OverloadName(IMethodSymbol method, IReadOnlyList<IrType> types) {
    var words = types.Select((type, index) => ModeOf(method.Parameters[index].RefKind) is var mode and not IrLocalMode.Value ? $"{mode.ToString().ToLowerInvariant()} {type}" : type.ToString())
      .DefaultIfEmpty("void")
      .Select(text => new string([.. text.Replace("[]", " array", StringComparison.Ordinal).Select(character => char.IsAsciiLetterOrDigit(character) ? character : ' ')]))
      .SelectMany(text => text.Split(' ', StringSplitOptions.RemoveEmptyEntries));
    return $"{method.Name}_{string.Join("_", words)}";
  }

  /// <summary>
  /// Whether C# binds every call of either method to it however the output writes the arguments: no
  /// number of arguments fits both, or one takes a number where the other takes an array, a span or a
  /// string, between which there is no conversion. Two kinds of number are not told apart, since the
  /// constant of a <c>byte</c> is written as one of an <c>int</c>.
  /// </summary>
  private static bool ToldApart(IMethodSymbol left, IReadOnlyList<IrType> leftTypes, IMethodSymbol right, IReadOnlyList<IrType> rightTypes)
    => Required(left) > right.Parameters.Length || Required(right) > left.Parameters.Length
      || leftTypes.Zip(rightTypes).Any(pair => pair.First.IsNumeric && IsRun(pair.Second) || IsRun(pair.First) && pair.Second.IsNumeric);

  /// <summary>How many arguments a call of a method passes at least.</summary>
  private static int Required(IMethodSymbol method) => method.Parameters.Count(parameter => !parameter.IsOptional);

  /// <summary>Whether a type is a sequence in memory: an array, a span or a string.</summary>
  private static bool IsRun(IrType type) => type.IsSequence || type.IsString;

}
