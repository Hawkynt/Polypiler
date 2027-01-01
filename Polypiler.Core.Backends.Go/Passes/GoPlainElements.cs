using System;
using System.Collections.Generic;
using System.Linq;
using Polypiler.Core.Backends.Go.Printing;
using Polypiler.Core.Backends.Go.Syntax;

namespace Polypiler.Core.Backends.Go.Passes;

/// <summary>
/// A literal inside the literal of an array, a slice or a map does not name the type the outer one states (#4093):
/// <c>&amp;[][]int32{{1, 2}, {3, 4}}</c> for <c>&amp;[][]int32{[]int32{1, 2}, []int32{3, 4}}</c>, and <c>[]*Size{{Min: 1}}</c> for
/// <c>[]*Size{&amp;Size{Min: 1}}</c>, as <c>gofmt -s</c> writes them. A table of such literals has a row to a line.
/// </summary>
public static class GoPlainElements {

  /// <summary>A package without such types.</summary>
  /// <param name="tree">The package, helpers and declarations in one file; the helpers stay as they are written.</param>
  /// <returns>The package.</returns>
  public static GoFile Run(GoFile tree) {
    ArgumentNullException.ThrowIfNull(tree);
    return tree with {
      Declarations = [.. tree.Declarations.Select(declaration => declaration switch {
        GoFuncDecl { IsHelper: false } function => function with { Body = Written(function.Body) },
        GoVarDecl { IsHelper: false } variable => variable with { Spec = Written(variable.Spec) },
        _ => declaration
      })]
    };
  }

  private static T Written<T>(T node) where T : GoNode => (T)GoSyntaxRewriter.Replace(node, expression => expression is GoComposite literal ? Literal(literal) : null);

  private static GoComposite Literal(GoComposite literal) {
    var (key, element) = literal.LiteralType switch {
      GoArrayType array => (null, array.Element),
      GoMapType map => (map.Key, map.Value),
      _ => ((GoExpr?)null, (GoExpr?)null)
    };
    var elements = literal.Elements.Select(written => written is GoKeyValue pair ? pair with { Key = Element(pair.Key, key), Value = Element(pair.Value, element) } : Element(written, element)).ToList();
    return literal with { Elements = elements, PerLine = IsTable(elements) && (literal.PerLine == 0 || elements.Any(HasLines)) ? 1 : literal.PerLine };
  }

  /// <summary>An element, a key or a value, without its type where that is the one the literal around it states.</summary>
  private static GoExpr Element(GoExpr element, GoExpr? stated) => (Written(element), stated) switch {
    (GoComposite { LiteralType: { } own } literal, { } type) when IsSame(own, type) => literal with { LiteralType = null },
    (GoUnary { Op: "&", Operand: GoComposite { LiteralType: { } own } literal } address, GoStar { Operand: var type }) when IsSame(own, type) => literal with { LiteralType = null, Type = address.Type },
    var (written, _) => written
  };

  private static bool IsSame(GoExpr left, GoExpr right) => GoPrinter.Print(left) == GoPrinter.Print(right);

  /// <summary>Whether elements are the rows of a table: more than one, all of them literals of the stated type.</summary>
  private static bool IsTable(IReadOnlyList<GoExpr> elements) => elements.Count > 1 && elements.All(element => element is GoComposite { LiteralType: null });

  /// <summary>Whether a literal takes more than one line.</summary>
  private static bool HasLines(GoExpr element) => element is GoComposite { PerLine: > 0, Elements.Count: > 0 };

}
