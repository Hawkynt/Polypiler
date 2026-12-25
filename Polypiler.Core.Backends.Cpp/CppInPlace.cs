using System.Collections.Generic;
using System.Linq;
using Polypiler.Core.IR;

namespace Polypiler.Core.Backends.Cpp;

/// <summary>
/// The calls of a lambda without parameters where it is made (#3241), which C++ writes as
/// <c>[&amp;]() -> T { … }()</c>. Legalization makes one of every statement inside an expression that does not run
/// first in its statement (<see cref="IrBlockValues"/>). The lambda is gone when the expression is evaluated, so
/// its body is part of the function around it: what only it captures stays a variable of that function, where
/// what a closure captures lives in a cell both share.
/// </summary>
internal static class CppInPlace {

  /// <summary>
  /// The module with every statement inside an expression in front of its statement or in such a lambda. A function
  /// that awaits in one keeps it, as no lambda may await, and is refused for it (<c>PLY0102</c>).
  /// </summary>
  /// <param name="module">The module.</param>
  public static IrModule Lower(IrModule module) => !module.Functions.Any(IrBlockValues.Holds) ? module : module with {
    Functions = [.. module.Functions.Select(function => {
      var front = IrBlockValues.Lower(function, IrBlockValueForms.None);
      return IrTree.Nodes(front.Body).OfType<IrBlockValue>().Any(block => IrTree.Nodes(block).OfType<IrAwait>().Any())
        ? front
        : IrBlockValues.Lower(function, IrBlockValueForms.Lambda);
    })]
  };

  /// <summary>The lambda an expression makes and calls at once, or <see langword="null"/>.</summary>
  /// <param name="expression">The expression.</param>
  public static IrLambda? Of(IrExpr expression) => expression is IrInvoke { Callee: IrLambda { Parameters.Count: 0 } lambda } ? lambda : null;

  /// <summary>The variables of a function that a closure captures; what only a lambda called in place names is not among them.</summary>
  /// <param name="body">The body of the function.</param>
  public static HashSet<IrLocal> Captured(IrBlock body) => [.. Closures(body).SelectMany(lambda => lambda.Captures)];

  /// <summary>The lambdas of a function, in other lambdas too, that are not called where they are made.</summary>
  /// <param name="body">The body of the function.</param>
  public static IEnumerable<IrLambda> Closures(IrBlock body) {
    var nodes = IrTree.Nodes(body).ToList();
    var called = nodes.Select(Of).OfType<IrLambda>().ToHashSet<IrLambda>(ReferenceEqualityComparer.Instance);
    return nodes.OfType<IrLambda>().Where(lambda => !called.Contains(lambda));
  }

  /// <summary>The statements of a block, of the blocks in it and of the lambdas it calls in place, a block itself aside.</summary>
  /// <param name="block">The block.</param>
  public static IEnumerable<IrStmt> Statements(IrBlock block) => block.Statements.SelectMany(statement
    => (statement is IrBlock ? [] : new[] { statement })
      .Concat(IrTree.Expressions(statement).SelectMany(Called).SelectMany(lambda => Statements(lambda.Body)))
      .Concat(IrTree.Blocks(statement).SelectMany(Statements)));

  /// <summary>The lambdas an expression calls in place, those in the body of one of them aside.</summary>
  private static IEnumerable<IrLambda> Called(IrExpr expression)
    => Of(expression) is { } lambda ? [lambda] : IrTree.Operands(expression).SelectMany(Called);

}
