using System;
using System.Collections.Generic;
using System.Linq;
using Polypiler.Core.IR;

namespace Polypiler.Core.Backends.Go;

/// <summary>
/// The conversions of a float to an <c>i32</c> that are exact because a test says so (#3152):
/// <c>length &gt; u32(sat(x)) &amp;&amp; f64(sat(x)) == x</c>, which the JavaScript frontend writes in front of what may be
/// outside an array. Go leaves the integer a number outside the type becomes to the implementation, but whichever it
/// is, one that converted back is the number was converted exactly. So <c>int32(x)</c> does in the test, and behind
/// it, up to a write of a variable of <c>x</c>. A sum of integers is converted as the integer it is, not as a float.
/// A variable a closure captures or a reference is bound to is never known.
/// </summary>
internal sealed class GoExactIndexes {

  /// <summary>A number known to be an <c>i32</c>, and the same number in the type it is computed in: a float, or an integer.</summary>
  private sealed record Index(IrExpr Number, IrExpr Source);

  /// <summary>The parts of the test of an index; <paramref name="Bound"/> is the variable it gets in the test itself.</summary>
  private sealed record Test(IrExpr Length, IrConvert First, IrConvert Second, IrExpr Compared, Index Index, IrLocal? Bound);

  private readonly Dictionary<IrExpr, IrExpr> _exact = new(ReferenceEqualityComparer.Instance);

  /// <summary>The conversions that stand somewhere no test proves them as well.</summary>
  private readonly HashSet<IrExpr> _open = new(ReferenceEqualityComparer.Instance);

  private readonly HashSet<IrLocal> _captured;

  private GoExactIndexes(IrFunction function) => this._captured = [.. IrTree.Nodes(function.Body).OfType<IrLambda>().SelectMany(lambda => lambda.Captures), .. IrReferences.Bound(function)];

  /// <summary>The conversions of a function that are exact, by reference, and what each converts.</summary>
  /// <param name="function">The function.</param>
  public static IEnumerable<KeyValuePair<IrExpr, IrExpr>> Conversions(IrFunction function) {
    var indexes = new GoExactIndexes(function);
    indexes.Block(function.Body, []);
    return indexes._exact.Where(pair => !indexes._open.Contains(pair.Key));
  }

  private void Block(IrBlock block, IReadOnlyList<Index> known) {
    foreach (var statement in block.Statements) {
      this.Statement(statement, known);
      known = Without(known, Written([statement]));
    }
  }

  private void Statement(IrStmt statement, IReadOnlyList<Index> known) {
    if (statement is IrBlock inner) {
      this.Block(inner, known);
      return;
    }

    // The order of the values and the write in them does not matter then, nor which block runs first or again.
    var values = IrTree.Expressions(statement);
    var written = Written(values).ToList();
    known = Without(known, statement is IrIf ? written : written.Concat(Written(IrTree.Blocks(statement).SelectMany(block => block.Statements))));
    foreach (var value in values)
      this.Expression(value, known, written);

    if (statement is IrIf choice) {
      this.Block(choice.Then, [.. known, .. this.Proven(choice.Condition, written)]);
      if (choice.Else is { } otherwise)
        this.Block(otherwise, known);

      return;
    }

    foreach (var block in IrTree.Blocks(statement))
      this.Block(block, known);
  }

  /// <summary>Walks a value of a statement, whose values write some variables.</summary>
  private void Expression(IrExpr expression, IReadOnlyList<Index> known, IReadOnlyList<IrLocal> written) {
    switch (expression) {
      case IrLambda lambda:
        this.Block(lambda.Body, []);
        return;
      case IrBlockValue block:
        this.Block(block.Body, known);
        this.Expression(block.Value, known, written);
        return;
      case IrConditional choice:
        this.Expression(choice.Condition, known, written);
        this.Expression(choice.WhenTrue, [.. known, .. this.Proven(choice.Condition, written)], written);
        this.Expression(choice.WhenFalse, known, written);
        return;
      case IrBinary { Op: IrBinaryOp.LogicalAnd } both:
        // The two conversions of a test need no proof: where they are not exact it fails, as it would have. Its length may have others.
        if (Asked(both) is { } test) {
          this._exact[test.First] = Whole(test.First.Operand) ?? test.First.Operand;
          this._exact[test.Second] = test.Index.Source;
          foreach (var part in new[] { test.Length, test.First.Operand, test.Second.Operand, test.Compared })
            this.Expression(part, known, written);

          return;
        }

        this.Expression(both.Left, known, written);
        this.Expression(both.Right, [.. known, .. this.Proven(both.Left, written)], written);
        return;
      case IrConvert { Operand: { Type.Kind: IrTypeKind.F64 } number } conversion when conversion.Type == IrType.I32:
        if (known.FirstOrDefault(index => index.Number.Equals(number)) is { } proven)
          this._exact[conversion] = proven.Source;
        else
          this._open.Add(conversion);

        break;
    }

    foreach (var operand in IrTree.Operands(expression))
      this.Expression(operand, known, written);
  }

  /// <summary>The numbers a condition that holds proves to be an <c>i32</c>: none with a variable written in the statement by more than the test itself.</summary>
  private IEnumerable<Index> Proven(IrExpr condition, IReadOnlyList<IrLocal> written) => condition switch {
    IrBinary { Op: IrBinaryOp.LogicalAnd } both when Asked(both) is { } test
      => Variables(test.Index).All(local => !this._captured.Contains(local) && written.Count(other => other == local) == (local == test.Bound ? 1 : 0)) ? [test.Index] : [],
    IrBinary { Op: IrBinaryOp.LogicalAnd } both => this.Proven(both.Left, written).Concat(this.Proven(both.Right, written)),
    _ => []
  };

  /// <summary>The test a condition is; <see langword="null"/> where it is none, or its index is read or computed by more than arithmetic.</summary>
  private static Test? Asked(IrBinary condition) {
    if (condition is not {
      Left: IrBinary { Op: IrBinaryOp.Greater, Left: var length, Right: IrConvert { Operand: IrConvert { Contract: IrConversion.Saturate, Operand.Type.Kind: IrTypeKind.F64 } first } },
      Right: IrBinary { Op: IrBinaryOp.Equal, Left: IrConvert { Operand: IrConvert { Contract: IrConversion.Saturate, Operand: { Type.Kind: IrTypeKind.F64 } number } second }, Right: var compared }
    } || first.Type != IrType.I32 || second.Type != IrType.I32)
      return null;

    var (read, bound) = first.Operand switch {
      IrBind bind => (new IrLocalRef(bind.Local), bind.Local),
      IrConvert { Operand: IrBind bind } conversion => (conversion with { Operand = new IrLocalRef(bind.Local) }, bind.Local),
      var other => (other, (IrLocal?)null)
    };
    // O0030 may have made the number an integer where it is compared.
    var index = new Index(number, Whole(number) ?? number);
    return read.Equals(number) && compared.Equals(compared.Type.IsInteger ? index.Source : number) && Variables(index).Any()
      && IrTree.Nodes(number).All(node => node is IrLocalRef or IrConst or IrConvert or IrUnary or IrBinary) ? new(length, first, second, compared, index, bound) : null;
  }

  /// <summary>
  /// A float that is a sum of integers as that sum on 64 bits, or that is one integer as it is; <see langword="null"/>
  /// for any other. Of 32 bits each, no sum of them gets where a double skips integers; one of 64 bits may be there, but not come back.
  /// </summary>
  private static IrExpr? Whole(IrExpr number) {
    return number is IrConvert { Operand: { Type.IsLong: true, Type.IsInteger: true } wide } ? wide : Sum(number);

    static IrExpr? Sum(IrExpr part) => part switch {
      IrConvert { Operand: { Type: { IsInteger: true, Bits: <= 32 } } operand } => new IrConvert(IrType.I64, operand),
      IrConst constant when BitConverter.Int64BitsToDouble(constant.Value) is var value && Math.Abs(value) <= int.MaxValue && Math.Truncate(value) == value => new IrConst(IrType.I64, (long)value),
      IrBinary { Op: IrBinaryOp.Add or IrBinaryOp.Subtract } sum when Sum(sum.Left) is { } left && Sum(sum.Right) is { } right => new IrBinary(sum.Op, left, right),
      _ => null
    };
  }

  private static IEnumerable<IrLocal> Variables(Index index) => IrTree.Nodes(index.Number).OfType<IrLocalRef>().Select(read => read.Local);

  private static IReadOnlyList<Index> Without(IReadOnlyList<Index> known, IEnumerable<IrLocal> written)
    => known.Count > 0 && written.ToHashSet() is { Count: > 0 } gone ? [.. known.Where(index => !Variables(index).Any(gone.Contains))] : known;

  /// <summary>
  /// The variables some statements write, those in their blocks and values included. One a statement declares is new:
  /// nothing can be known of it before.
  /// </summary>
  private static IEnumerable<IrLocal> Written(IEnumerable<IrStmt> statements) => statements.SelectMany(statement
    => (statement is IrAssign assignment ? [assignment.Local] : Enumerable.Empty<IrLocal>())
      .Concat(Written(IrTree.Expressions(statement)))
      .Concat(Written(statement is IrBlock block ? block.Statements : IrTree.Blocks(statement).SelectMany(inner => inner.Statements))));

  private static IEnumerable<IrLocal> Written(IEnumerable<IrExpr> values) => values.SelectMany(IrTree.Nodes).SelectMany(node => node switch {
    IrStep { Target: IrLocalRef stepped } => [stepped.Local],
    IrBind bind => [bind.Local],
    IrBlockValue block => Written(block.Body.Statements),
    _ => Enumerable.Empty<IrLocal>()
  });

}
