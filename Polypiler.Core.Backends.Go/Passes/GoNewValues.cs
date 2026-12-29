using System;
using System.Collections.Generic;
using System.Linq;
using Polypiler.Core.Backends.Go.Syntax;

namespace Polypiler.Core.Backends.Go.Passes;

/// <summary>
/// Pointers to values (#3942): <c>&amp;[]T{x}[0]</c>, the one expression Go had for a pointer to a value, is
/// <c>new(x)</c> since Go 1.26. A constant without a type takes the default type of its kind there - <c>int</c> for 8 -
/// so one of another type is converted: <c>new(int32(8))</c>. It runs behind the passes that read the older form.
/// </summary>
public static class GoNewValues {

  private static readonly HashSet<string> _numbers = new(StringComparer.Ordinal) { "int8", "int16", "int32", "int64", "uint8", "uint16", "uint32", "uint64", "float32", "float64" };

  /// <summary>A package with every pointer to a value made by <c>new</c>.</summary>
  /// <param name="tree">The package, helpers and declarations in one file, for a profile that has <see cref="GoCapabilities.NewOfValue"/>.</param>
  /// <returns>The package.</returns>
  public static GoFile Run(GoFile tree) {
    ArgumentNullException.ThrowIfNull(tree);
    var constants = tree.Declarations.OfType<GoConstDecl>().Where(constant => constant.Spec.SpecType is null).SelectMany(constant => constant.Spec.Names).ToHashSet(StringComparer.Ordinal);
    return tree with {
      Declarations = [.. tree.Declarations.Select(declaration => declaration switch {
        GoFuncDecl function => function with { Body = Rewritten(function.Body) },
        GoVarDecl variable => variable with { Spec = Rewritten(variable.Spec) },
        _ => declaration
      })]
    };

    T Rewritten<T>(T node) where T : GoNode => (T)GoSyntaxRewriter.Replace(node, expression => Made(expression));

    GoExpr? Made(GoExpr expression) {
      if (expression is not GoUnary { Op: "&", Operand: GoIndex { Target: GoComposite { LiteralType: GoArrayType { Length: null, Element: GoIdent type }, Elements: [not GoKeyValue and var element] }, Index: GoInt { Value.IsZero: true } } })
        return null;

      var value = Rewritten(element);
      if (_numbers.Contains(type.Name) && !HasType(value, constants) && !(type.Name == "float64" && value is GoFloat))
        value = new GoCall(type, [value]);
      return new GoCall(new GoIdent("new"), [value]) { Type = expression.Type };
    }
  }

  /// <summary>Whether a number has a type of its own, the one of the element it was, and is no constant without one, as the names in <paramref name="constants"/> are.</summary>
  private static bool HasType(GoExpr value, IReadOnlySet<string> constants) => value switch {
    GoIdent name => !constants.Contains(name.Name),
    GoSelector { Target: GoIdent { Name: "math" } } => false,
    GoCall { Callee: GoIdent { Name: "min" or "max" } } call => call.Arguments.Any(argument => HasType(argument, constants)),
    GoUnary unary => HasType(unary.Operand, constants),
    GoBinary { Op: "<<" or ">>" } shift => HasType(shift.Left, constants),
    GoBinary binary => HasType(binary.Left, constants) || HasType(binary.Right, constants),
    _ => value is not (GoInt or GoFloat)
  };

}
