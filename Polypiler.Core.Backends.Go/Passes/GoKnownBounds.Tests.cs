using System;
using System.Collections.Generic;
using System.Linq;
using Polypiler.Core.Analysis;
using Polypiler.Core.IR;
using Polypiler.Core.Recognize;

namespace Polypiler.Core.Backends.Go.Passes;

public sealed partial class GoKnownBounds {

  /// <summary>Whether tests of an index are looked at.</summary>
  private bool _tests;

  /// <summary>
  /// The module without the tests of an index that always hold (#4246): <c>s.charCodeAt(i)</c> asks <c>i &gt;= 0 &amp;&amp;
  /// i &lt; n</c>, which a loop from 0 up to <c>n</c> has answered. Each side is asked alone; the conditions of loops stay.
  /// </summary>
  /// <param name="module">The module, whose lengths of strings are held in variables.</param>
  /// <returns>The module rebuilt, with constants in the place of such tests, or itself where it has none.</returns>
  public static IrModule WithoutTests(IrModule module) {
    ArgumentNullException.ThrowIfNull(module);
    var nulls = new Lazy<GoNullness>(() => GoNullness.Of(module));
    var functions = module.Functions.Select(function => {
      if (!HasTests(function))
        return function;

      var body = new GoKnownBounds(function, nulls) { _tests = true }.Block(function.Body, true);
      return ReferenceEquals(body, function.Body) ? function : function with { Body = body };
    }).ToList();
    return Same(functions, module.Functions) ? module : module with { Functions = functions };
  }

  /// <summary>Whether a function has a test of an index that is not the condition of a loop.</summary>
  private static bool HasTests(IrFunction function) {
    var statements = Blocks(function.Body).SelectMany(block => block.Statements).ToList();
    var lengths = statements.OfType<IrDeclare>().Where(declaration => declaration.Initializer is { } value && IsLength(value)).Select(declaration => declaration.Local).ToHashSet();
    return statements.Where(statement => statement is not (IrBlock or IrWhile or IrFor or IrDoWhile)).SelectMany(IrTree.Expressions).SelectMany(IrTree.Nodes)
      .Any(node => node is IrBinary test && (IsInside(test, out _) || IsAgainstLength(test, lengths)));
  }

  /// <summary>Whether a test asks whether an integer is an index, <c>i &gt;= 0 &amp;&amp; i &lt; n</c>.</summary>
  private static bool IsInside(IrBinary test, out IrBinary end) {
    end = null!;
    if (test is not { Op: IrBinaryOp.LogicalAnd, Left: IrBinary { Op: IrBinaryOp.GreaterOrEqual, Left: { Type.IsInteger: true } index, Right: IrConst { Value: 0 } }, Right: IrBinary { Op: IrBinaryOp.Less } below } || !IrShape.Same(index, below.Left))
      return false;

    end = below;
    return true;
  }

  /// <summary>Whether a test asks whether an integer is below a length.</summary>
  private static bool IsAgainstLength(IrBinary test, IReadOnlySet<IrLocal> held)
    => test is { Op: IrBinaryOp.Less, Left.Type.IsInteger: true } && (IsLength(test.Right) || (test.Right is IrLocalRef { Local: var length } && held.Contains(length)));

  /// <summary>A test of an index without the sides that always hold; <see langword="null"/> where there is none.</summary>
  private IrExpr? Tested(IrExpr expression, ProgramPoint? point) {
    if (expression is not IrBinary test)
      return null;

    if (!IsInside(test, out var end))
      return IsAgainstLength(test, this._held) && this.IsBelow(test, point) ? new IrConst(IrType.Bool, 1) : null;

    var isInFront = this.IsIdle(end.Left) && this.Holds(new IrConst(end.Left.Type, 0), end.Left, point);
    return (isInFront, this.IsBelow(end, point)) switch {
      (true, true) => new IrConst(IrType.Bool, 1),
      (true, false) => end,
      (false, true) => test.Left,
      _ => null
    };
  }

  /// <summary>Whether <c>x &lt; n</c> always holds, and asking has no effect.</summary>
  private bool IsBelow(IrBinary test, ProgramPoint? point) => this.IsIdle(test.Left) && this.IsIdle(test.Right) && (this.Range(test.Left, point).Max < this.Range(test.Right, point).Min
    || (point is { } at && this.Wide(test.Left, at) is { } below && this.Wide(test.Right, at) is { } above
      && this.Known(at, [test.Left, test.Right], facts => facts.Relations.Decide(new IrBinary(IrBinaryOp.Less, below, above), at) == Truth.True, false)));

}
