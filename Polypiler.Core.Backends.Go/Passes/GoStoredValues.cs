using System;
using System.Collections.Generic;
using System.Linq;
using Polypiler.Core.Backends.Go.Syntax;

namespace Polypiler.Core.Backends.Go.Passes;

/// <summary>
/// Variables without a name of the source that hold a value for the one store behind them (#4176): <c>w[i] = a + b</c>
/// for <c>t := a + b</c> and <c>w[i] = t</c>, and the same for an index and for the slice stored into. The writer names
/// what it needs twice; a pass that takes the second use away leaves the name.
/// </summary>
/// <remarks>
/// The Go specification fixes the order of calls in a statement, not that of calls and the variables beside them, so a
/// call goes only next to what nothing it runs can write.
/// </remarks>
public static class GoStoredValues {

  /// <summary>The functions of Go that only compute.</summary>
  private static readonly HashSet<string> _pure = new(StringComparer.Ordinal) { "bool", "string", "int", "uint", "int8", "int16", "int32", "int64", "uint8", "uint16", "uint32", "uint64", "float32", "float64", "len", "cap", "min", "max" };

  /// <summary>How the helpers that only convert a number, or test for <c>nil</c>, are called.</summary>
  private static readonly string[] _helpers = ["plyFloatTo", "plyToInt32", "plyConv", "plyNotNil"];

  /// <summary>A package without such variables.</summary>
  /// <param name="tree">The package, helpers and declarations in one file; the helpers stay as they are written.</param>
  /// <param name="isOrdered">Whether the program can tell two traps of one statement apart; then only one of the two parts may trap.</param>
  /// <returns>The package.</returns>
  public static GoFile Run(GoFile tree, bool isOrdered)
    => GoCopiedNames.Bodies(tree, (body, own) => (GoBlock)GoSyntaxRewriter.Replace(body, expression => expression as GoFuncLit, statements => Stored(statements, own, isOrdered)));

  private static IReadOnlyList<GoStmt> Stored(IReadOnlyList<GoStmt> statements, IReadOnlySet<string> own, bool isOrdered) {
    var output = statements.ToList();
    for (var at = output.Count - 2; at >= 0; --at) {
      // From the end, so the store may hold a value already that stood between the two.
      if (output[at] is not GoAssign { Op: ":=", Left: [GoIdent { Name: var name }], Right: [var value] } held || !GoNaming.IsTemporary(name)
        || output[at + 1] is not GoAssign { Op: not ":=", Left: [var place], Right: [var stored] } store
        || output.Skip(at + 1).Sum(later => GoSyntaxRewriter.Names(later).Count(used => used == name)) != 1 || !MayJoin(name, value, place, stored, own, isOrdered))
        continue;

      output[at] = (GoStmt)GoSyntaxRewriter.Replace(store, expression => expression is GoIdent { Name: var other } && other == name ? value : null) with {
        Leading = new(Math.Max(held.Leading.BlankLines, store.Leading.BlankLines), [.. held.Leading.Comments, .. store.Leading.Comments])
      };
      output.RemoveAt(at + 1);
    }

    return output;
  }

  private static bool MayJoin(string name, GoExpr value, GoExpr place, GoExpr stored, IReadOnlySet<string> own, bool isOrdered) {
    if (value is GoFuncLit || HasOpenShift(value))
      return false;

    // GoArrayValues makes an array of a variable by the slice that is given a name.
    if (IsNamed(stored, name))
      return !(place is GoIdent && IsNewSlice(value)) && GoSyntaxRewriter.Shape(place) != GoSyntaxRewriter.Shape(value) && (IsPure(value) || IsSettledPlace(place, own)) && !(isOrdered && MayTrap(value) && MayTrap(place));

    // A constant would be checked against the length when the package is built, not when it runs.
    return IsPartOf(place, name) && IsPure(value) && !IsConstant(value) && IsPure(place)
      && (IsPure(stored) || IsSettled(value, own)) && !(isOrdered && MayTrap(value));
  }

  private static bool IsNewSlice(GoExpr value) => value is GoComposite or GoCall { Callee: GoIdent { Name: "make" } };

  private static bool IsNamed(GoExpr expression, string name) => expression is GoIdent { Name: var read } && read == name;

  /// <summary>Whether a variable is an index of a place, or the slice or the pointer to one the place is an element of; one of a field may hold a copy.</summary>
  private static bool IsPartOf(GoExpr place, string name) => place switch {
    GoIndex index => IsNamed(index.Index, name) || IsNamed(index.Target, name) || index.Target is GoStar { Operand: var pointer } && IsNamed(pointer, name) || IsPartOf(index.Target, name),
    GoStar { Operand: GoIndex inner } => IsPartOf(inner, name),
    GoSelector { Target: GoIndex inner } => IsPartOf(inner, name),
    _ => false
  };

  /// <summary>Whether a place is the same one whatever a call writes, and nothing but the store itself traps.</summary>
  internal static bool IsSettledPlace(GoExpr place, IReadOnlySet<string> own) => place switch {
    GoSelector { Target: GoIdent target } => own.Contains(target.Name),
    GoIndex { Target: GoIdent target, Index: var index } => own.Contains(target.Name) && IsSettled(index, own),
    _ => IsSettled(place, own)
  };

  private static bool IsSettled(GoExpr value, IReadOnlySet<string> own) => !MayTrap(value) && GoSyntaxRewriter.DescendantsAndSelf(value).All(node => node is not GoIdent { Name: var name } || own.Contains(name) || _pure.Contains(name));

  /// <summary>Whether a value writes nothing and calls nothing that might.</summary>
  /// <param name="value">The value.</param>
  /// <param name="operators">The functions of the package known to write nothing.</param>
  internal static bool IsPure(GoExpr value, IReadOnlySet<string>? operators = null) => GoSyntaxRewriter.DescendantsAndSelf(value).All(node => node switch {
    GoFuncLit => false,
    GoCall { Callee: GoIdent { Name: var name } } => _pure.Contains(name) || _helpers.Any(helper => name.StartsWith(helper, StringComparison.Ordinal)) || operators?.Contains(name) == true,
    GoCall { Callee: GoSelector { Target: GoIdent { Name: "bits" or "math" } } } => true,
    GoCall { Callee: GoSelector { Target: GoSelector { Target: GoIdent { Name: "binary" } }, Name: "Uint16" or "Uint32" or "Uint64" } } => true,
    GoCall => false,
    _ => true
  });

  internal static bool MayTrap(GoExpr value) => GoSyntaxRewriter.DescendantsAndSelf(value).Any(node => node switch {
    GoCall { Callee: GoIdent { Name: var name } } => !_pure.Contains(name),
    GoCall or GoIndex or GoSliceExpr or GoTypeAssert or GoStar or GoSelector => true,
    GoBinary { Op: "/" or "%" or "<<" or ">>" } => true,
    _ => false
  });

  /// <summary>Whether a value has a shift of a constant, which takes its type from where it stands.</summary>
  internal static bool HasOpenShift(GoExpr value) => GoSyntaxRewriter.DescendantsAndSelf(value).Any(node => node is GoBinary { Op: "<<" or ">>", Left: var left } && IsConstant(left));

  private static bool IsConstant(GoExpr value) => GoSyntaxRewriter.DescendantsAndSelf(value).All(node => node is GoInt or GoFloat or GoString or GoBinary or GoUnary);

}
