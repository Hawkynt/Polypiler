using System;
using System.Collections.Generic;
using System.Linq;
using Polypiler.Core.IR;

namespace Polypiler.Core.Backends.VisualBasic.Net;

internal sealed partial class VbNetWriter {

  /// <summary>The most elements an array has (<c>Array.MaxLength</c>), and so a view of one; a string has fewer.</summary>
  private const int MostElements = 0x7FFFFFC7;

  /// <summary>The variables the function being written writes other than by their declaration, in its lambdas too.</summary>
  private HashSet<IrLocal> _writes = [];

  /// <summary>The first values of the variables the function being written declares once and never writes again.</summary>
  private Dictionary<IrLocal, IrExpr> _fixed = [];

  /// <summary>A loop <c>For … Next</c> can write (#3536).</summary>
  /// <param name="Position">Where it stands in the block that declares its variable.</param>
  /// <param name="Body">The statements of a pass, without the step.</param>
  /// <param name="Last">The last value of the variable a pass runs with.</param>
  /// <param name="Step">What follows a pass adds.</param>
  private sealed record CountedLoop(int Position, IrBlock Body, IrExpr Last, long Step);

  /// <summary>
  /// Reads off a body what <see cref="CountedAt"/> asks of its variables. Two variables of one name and type
  /// are equal in the IR: one that a lambda or a loop over a collection has as well is not taken for the declared one.
  /// </summary>
  private void Measure(IrBlock body) {
    var lambdas = IrTree.Nodes(body).OfType<IrLambda>().ToList();
    var bodies = lambdas.Select(lambda => lambda.Body).Prepend(body).ToList();
    var statements = bodies.SelectMany(IrBodies.Statements).ToList();
    this._writes = [.. bodies.SelectMany(part => IrBodies.Writes(part).Keys)];
    var others = lambdas.SelectMany(lambda => lambda.Parameters).Concat(statements.OfType<IrForEachCollection>().SelectMany(loop => new[] { loop.Element, loop.Value }).OfType<IrLocal>()).ToHashSet();
    this._fixed = statements.OfType<IrDeclare>().GroupBy(declare => declare.Local)
      .Where(declarations => declarations.Count() == 1 && declarations.Single().Initializer is not null && !this._writes.Contains(declarations.Key) && !others.Contains(declarations.Key))
      .ToDictionary(declarations => declarations.Key, declarations => declarations.Single().Initializer!);
  }

  /// <summary>
  /// The counted loop whose variable a statement of a block declares, or <see langword="null"/>. Visual
  /// Basic evaluates the last value once and runs the pass with it too, so the bound has to be the same
  /// before every pass, and one less or one more than it must not wrap around.
  /// </summary>
  private CountedLoop? CountedAt(IReadOnlyList<IrStmt> statements, int index) {
    if (statements[index] is not IrDeclare { Initializer: { } start, Local: { Type.Kind: IrTypeKind.I32 or IrTypeKind.I64 or IrTypeKind.U32 or IrTypeKind.U64 } counter } || this._captured.Contains(counter))
      return null;

    // Declarations may stand between: of the bound, as JavaScript's `for (let i = 0, n = a.length; …)` has it.
    var position = index + 1;
    while (start is IrConst && position < statements.Count && statements[position] is IrDeclare between && between.Local != counter && !IrClosures.Named(between).Contains(counter))
      ++position;

    if (position == statements.Count || Parts(statements[position]) is not var (condition, body, stepping))
      return null;
    if (condition is not IrBinary { Left: IrLocalRef { Local: var tested }, Right: var bound } test || tested != counter)
      return null;
    if (StepOf(stepping, counter) is not { } step || step == 0 || step < 0 && !counter.Type.IsSigned)
      return null;

    var written = IrBodies.Writes(body).Keys;
    if (written.Contains(counter) || !this.IsSteady(bound, written) || statements.Skip(position + 1).Any(after => IrClosures.Named(after).Contains(counter)))
      return null;

    var (whole, range) = (RangeOf(counter.Type), this.Range(bound));
    IrExpr last;
    switch (test.Op) {
      case IrBinaryOp.Less when step > 0 && range.Min > whole.Min:
        (last, range) = (Beside(bound, -1), (range.Min - 1, range.Max - 1));
        break;
      case IrBinaryOp.Greater when step < 0 && range.Max < whole.Max:
        (last, range) = (Beside(bound, 1), (range.Min + 1, range.Max + 1));
        break;
      case IrBinaryOp.LessOrEqual when step > 0:
      case IrBinaryOp.GreaterOrEqual when step < 0:
        last = bound;
        break;
      default:
        return null;
    }

    // With integer checks on, For adds the step to the last value with a check too, where the IR wraps around.
    return this.Checks && (step > 0 ? range.Max + step > whole.Max : range.Min + step < whole.Min) ? null : new(position, body, last, step);
  }

  /// <summary><c>For i As T = first To last Step n … Next</c>.</summary>
  private VnFor For(IrDeclare counter, CountedLoop counted) {
    var (first, last) = (this.Expression(counter.Initializer!), this.Expression(counted.Last));
    var name = "";
    var body = this.Block(inside => {
      name = this.Declare(counter.Local);
      this.Framed(new Frame("For", false), counted.Body, inside);
    });
    var type = counter.Local.Type;
    return new VnFor(name, this.TypeName(type), first, last, counted.Step == 1 ? null : Literal(type, counted.Step), body);
  }

  /// <summary>
  /// The condition, the body and the step of a loop; <see langword="null"/> for any other statement. A
  /// <c>while</c> has the last statement of its body as its step, where no <c>continue</c> skips it.
  /// </summary>
  private static (IrExpr Condition, IrBlock Body, IrStmt Step)? Parts(IrStmt loop) => loop switch {
    IrFor { PerIteration.Count: 0, Step.Statements: [var step] } counted => (counted.Condition, counted.Body, step),
    IrWhile { Body.Statements: [.., var step] } repeated when !repeated.Body.Statements.SkipLast(1).Any(Continues) => (repeated.Condition, repeated.Body with { Statements = [.. repeated.Body.Statements.SkipLast(1)] }, step),
    _ => null
  };

  /// <summary>Whether a statement of a loop's body goes on with the next pass of that loop.</summary>
  private static bool Continues(IrStmt statement) => statement switch {
    IrContinue => true,
    IrWhile or IrDoWhile or IrFor or IrForEachCollection => false,
    _ => IrTree.Blocks(statement).Any(block => block.Statements.Any(Continues))
  };

  /// <summary>The constant a step adds to a variable, or <see langword="null"/> when it does anything else.</summary>
  private static long? StepOf(IrStmt step, IrLocal counter) => step switch {
    IrExprStmt { Expression: IrStep { Target: IrLocalRef { Local: var stepped }, Trap: false, Increment: var isUp } } when stepped == counter => isUp ? 1 : -1,
    IrAssign { Local: var stepped, Value: IrBinary { Op: IrBinaryOp.Add or IrBinaryOp.Subtract, Left: IrLocalRef { Local: var read }, Right: IrConst { Value: > int.MinValue and <= int.MaxValue and var by } } value } when stepped == counter && read == counter
      => value.Op == IrBinaryOp.Add ? by : -by,
    _ => null
  };

  /// <summary>Whether a bound gives the same value before every pass of a loop that writes these variables.</summary>
  private bool IsSteady(IrExpr bound, IReadOnlyCollection<IrLocal> written) => bound switch {
    IrConst or IrConstRef => true,
    IrLocalRef { Local: var local } => !(this._captured.Contains(local) ? this._writes : written).Contains(local),
    IrArrayLength { Array: IrLocalRef or IrConstRef } length => this.IsSteady(length.Array, written),
    IrIntrinsic { Op: IrIntrinsicOp.ViewLength or IrIntrinsicOp.StrLength, Arguments: [IrLocalRef measured] } => this.IsSteady(measured, written),
    IrConvert { Type.IsInteger: true, Operand: { Type.IsInteger: true } operand, Contract: IrConversion.Wrap } => this.IsSteady(operand, written),
    IrBinary { Type.IsInteger: true, Op: IrBinaryOp.Add or IrBinaryOp.Subtract or IrBinaryOp.Multiply } sum => this.IsSteady(sum.Left, written) && this.IsSteady(sum.Right, written),
    IrBinary { Type.IsInteger: true, Op: IrBinaryOp.Divide or IrBinaryOp.ShiftRight, Right: IrConst { Value: > 0 } } part => this.IsSteady(part.Left, written),
    _ => false
  };

  /// <summary>The least and the greatest value a steady bound can have.</summary>
  private (Int128 Min, Int128 Max) Range(IrExpr bound) {
    var whole = RangeOf(bound.Type);
    (Int128 Min, Int128 Max) range;
    switch (bound) {
      case IrConst constant:
        return (IrOperators.Number(constant.Type, constant.Value), IrOperators.Number(constant.Type, constant.Value));
      case IrArrayLength or IrIntrinsic:
        return (0, MostElements);
      case IrLocalRef { Local: var local } when this._fixed.TryGetValue(local, out var value) && value.Type == local.Type:
        return this.Range(value);
      case IrConvert conversion:
        range = this.Range(conversion.Operand);
        break;
      case IrBinary { Op: IrBinaryOp.Add } sum:
        var (left, right) = (this.Range(sum.Left), this.Range(sum.Right));
        range = (left.Min + right.Min, left.Max + right.Max);
        break;
      case IrBinary { Op: IrBinaryOp.Subtract } difference:
        (left, right) = (this.Range(difference.Left), this.Range(difference.Right));
        range = (left.Min - right.Max, left.Max - right.Min);
        break;
      case IrBinary { Op: IrBinaryOp.Multiply, Right: IrConst { Value: > 0 and <= int.MaxValue and var factor } } product:
        left = this.Range(product.Left);
        range = (left.Min * factor, left.Max * factor);
        break;
      case IrBinary { Op: IrBinaryOp.Divide, Right: IrConst { Value: > 0 and var divisor } } quotient:
        left = this.Range(quotient.Left);
        range = (left.Min / divisor, left.Max / divisor);
        break;
      default:
        return whole;
    }

    return range.Min < whole.Min || range.Max > whole.Max ? whole : range;
  }

  /// <summary>The values of an integer type.</summary>
  private static (Int128 Min, Int128 Max) RangeOf(IrType type) => type.IsSigned ? (-(Int128.One << (type.Bits - 1)), (Int128.One << (type.Bits - 1)) - 1) : (0, (Int128.One << type.Bits) - 1);

  /// <summary>One less or one more than a bound, written with one constant: <c>n - 2</c> and <c>-1</c> are <c>n - 3</c>.</summary>
  private static IrExpr Beside(IrExpr bound, int by) {
    if (bound is IrConst constant)
      return constant with { Value = constant.Value + by };

    var (origin, offset) = bound switch {
      IrBinary { Op: IrBinaryOp.Add, Right: IrConst { Value: >= 0 and < int.MaxValue and var added } } sum => (sum.Left, added),
      IrBinary { Op: IrBinaryOp.Subtract, Right: IrConst { Value: >= 0 and < int.MaxValue and var taken } } difference => (difference.Left, -taken),
      _ => (bound, 0L)
    };
    offset += by;
    return offset == 0 ? origin : new IrBinary(offset > 0 ? IrBinaryOp.Add : IrBinaryOp.Subtract, origin, new IrConst(bound.Type, Math.Abs(offset)));
  }

}
