using System;
using System.Collections.Generic;
using System.Linq;
using Polypiler.Core.Analysis;
using Polypiler.Core.Analysis.Dataflow;
using Polypiler.Core.Analysis.Range;
using Polypiler.Core.Analysis.Relational;
using Polypiler.Core.IR;

namespace Polypiler.Core.Backends.Go.Passes;

/// <summary>
/// The part of O0008 the Go backend runs (#3334): the lower or the higher of two integers is the one that always is,
/// <c>min(int32(i), length)</c> behind the test <c>i &lt; length</c> of a loop. JavaScript clamps every start and count
/// of a part of a string. The answer comes from the intervals of the operands, or from what the range and
/// relational analyses know in front of the statement.
/// </summary>
public sealed partial class GoKnownBounds {

  /// <summary>The most statements an analysis visits: one repeats a loop for every pass over the loops around it.</summary>
  private const long Budget = 20_000;

  private static readonly ValueRange _lengths = new(0, int.MaxValue);

  /// <summary>The variables that hold a length for as long as they live.</summary>
  private readonly HashSet<IrLocal> _held;

  private readonly Func<IrLocal, bool> _mayBeNull;

  /// <summary>What holds in front of a statement; <see langword="null"/> in a function whose variables change where no assignment stands.</summary>
  private (RangeAnalysis Ranges, RelationalAnalysis Relations)? _facts;

  /// <summary>What is told every operation that may trap and where it stands; <see langword="null"/> where the pass asks for bounds alone.</summary>
  private Action<IrExpr, ProgramPoint?>? _asked;

  private GoKnownBounds(IrFunction function, Lazy<GoNullness> nulls) {
    this._mayBeNull = local => nulls.Value.MayBeNull(function.Name, local);
    var nodes = IrTree.Nodes(function.Body).ToList();
    var blocks = Blocks(function.Body).ToList();
    var bound = IrReferences.Bound(function);
    var isPlain = bound.Count == 0 && !nodes.Any(node => node is IrBlockValue) && blocks.Distinct(ReferenceEqualityComparer.Instance).Count() == blocks.Count;
    if (isPlain)
      this._facts = (new RangeAnalysis(function, Budget), new RelationalAnalysis(function, Budget));

    var written = isPlain ? TreeDataflow<ValueRange>.Assigned(function.Body).Concat(nodes.OfType<IrLambda>().SelectMany(lambda => lambda.Captures.Concat(lambda.Parameters).Concat(lambda.Locals))).CountBy(local => local).ToDictionary() : [];
    this._held = [.. blocks.SelectMany(block => block.Statements).OfType<IrDeclare>().Where(declaration => declaration.Initializer is { } value && IsLength(value) && written.GetValueOrDefault(declaration.Local) == 1).Select(declaration => declaration.Local)];
  }

  /// <summary>Whether remainders of doubles are looked at too, <see cref="GoIntegerRemainders"/>.</summary>
  private bool _narrows;

  /// <summary>The module without the bounds whose answer is known.</summary>
  /// <param name="module">The module.</param>
  /// <param name="narrows">Whether a remainder of whole numbers whose divisor always is above 0 becomes one of integers as well (O0030, #4168).</param>
  /// <returns>The module rebuilt, or itself where it has none.</returns>
  public static IrModule Run(IrModule module, bool narrows = false) {
    ArgumentNullException.ThrowIfNull(module);
    var nulls = new Lazy<GoNullness>(() => GoNullness.Of(module));
    var functions = module.Functions.Select(function => {
      if (!IrTree.Nodes(function.Body).Any(node => node is IrIntrinsic { Op: IrIntrinsicOp.Min or IrIntrinsicOp.Max, Type.IsInteger: true } || (narrows && GoIntegerRemainders.IsCandidate(node))))
        return function;

      var body = new GoKnownBounds(function, nulls) { _narrows = narrows }.Block(function.Body, true);
      return ReferenceEquals(body, function.Body) ? function : function with { Body = body };
    }).ToList();
    return Same(functions, module.Functions) ? module : module with { Functions = functions };
  }

  /// <summary>
  /// The operations on integers whose result always is one of their type: divisions of signed ones that never overflow
  /// (#3856), each with whether its divisor is never 0 either, and checked conversions, sums, differences, products and
  /// negations (#3920).
  /// </summary>
  /// <param name="module">The module as it is written.</param>
  /// <param name="nulls">Which strings of it may be <c>null</c>.</param>
  /// <param name="parts">Takes the parts of arrays and views that lie in them (#4066).</param>
  /// <returns>The operations by their nodes, <see langword="true"/> for one that never traps; one that stands in several places is there where it holds in all of them.</returns>
  internal static Dictionary<IrExpr, bool> Fitting(IrModule module, GoNullness nulls, Dictionary<IrExpr, GoPart> parts) {
    var found = new Dictionary<IrExpr, bool>(ReferenceEqualityComparer.Instance);
    var open = new HashSet<IrExpr>(ReferenceEqualityComparer.Instance);
    foreach (var function in module.Functions.Where(function => IrTree.Nodes(function.Body).Any(node => IsDivision(node) || IsChecked(node) || IsPart(node) || IsWordShift(node)))) {
      var bounds = new GoKnownBounds(function, new(() => nulls));
      bounds._asked = (operation, point) => {
        if (IsPart(operation)) {
          // One that stands in several places is there where it is the same in all of them.
          if (bounds.PartOf(operation, point) is { } part && parts.GetValueOrDefault(operation, part) == part)
            parts[operation] = part;
          else
            open.Add(operation);
          return;
        }

        if (bounds.Fits(operation, point) is { } neverTraps)
          found[operation] = neverTraps && found.GetValueOrDefault(operation, true);
        else
          open.Add(operation);
      };
      bounds.Block(function.Body, true);
    }

    foreach (var operation in open) {
      found.Remove(operation);
      parts.Remove(operation);
    }

    return found;
  }

  /// <summary>Whether an operation whose result always is one of its type never traps at all, <see langword="true"/> of a shift of a word whose count is never negative; <see langword="null"/> where the result may be none.</summary>
  private bool? Fits(IrExpr operation, ProgramPoint? point) {
    if (IsWordShift(operation))
      return this.Range(((IrBinary)operation).Right, point).Min >= 0 ? true : null;

    var operands = IrTree.Operands(operation).Select(operand => this.Range(operand, point)).ToList();
    var type = ValueRange.Of(operation.Type);
    if (!IsDivision(operation))
      return type.Covers(operation is IrConvert ? operands[0] : operation is IrBinary binary ? Exact(binary.Op, operands[0], operands[1]) : Negated(operands[0])) ? true : null;

    var (dividend, divisor) = (operands[0], operands[1]);
    return dividend.Min > type.Min || divisor.Min > -1 || divisor.Max < -1 ? divisor.Min > 0 || divisor.Max < 0 : null;
  }

  private static ValueRange Negated(ValueRange range) => new(-range.Max, -range.Min);

  /// <summary>The interval of a sum, a difference or a product before it is brought into its type.</summary>
  private static ValueRange Exact(IrBinaryOp op, ValueRange left, ValueRange right) {
    switch (op) {
      case IrBinaryOp.Add or IrBinaryOp.AddChecked:
        return new(left.Min + right.Min, left.Max + right.Max);
      case IrBinaryOp.Subtract or IrBinaryOp.SubtractChecked:
        return new(left.Min - right.Max, left.Max - right.Min);
      // Two numbers of more than 63 bits may leave the 128 the interval is counted in.
      case var _ when left.Max > long.MaxValue || right.Max > long.MaxValue:
        return new(Int128.MinValue, Int128.MaxValue);
      default:
        Int128[] corners = [left.Min * right.Min, left.Min * right.Max, left.Max * right.Min, left.Max * right.Max];
        return new(corners.Min(), corners.Max());
    }
  }

  /// <summary>Whether an expression traps where the result is no integer of its type, of at most 64 bits.</summary>
  private static bool IsChecked(IrExpr expression) => expression is { Type: { IsInteger: true, IsBigInt: false, Bits: <= 64 } } && expression switch {
    IrConvert { Contract: IrConversion.Trap, Operand.Type: { IsInteger: true, IsBigInt: false, Bits: <= 64 } } => true,
    IrBinary { Op: IrBinaryOp.AddChecked or IrBinaryOp.SubtractChecked or IrBinaryOp.MultiplyChecked } => true,
    IrUnary { Op: IrUnaryOp.NegateChecked } => true,
    _ => false
  };

  /// <summary>Whether an expression shifts a word, an unsigned integer of at most 64 bits, as an integer of any size, by a count that is no constant (#4307).</summary>
  /// <param name="expression">The expression.</param>
  internal static bool IsWordShift(IrExpr expression)
    => expression is IrBinary { Type.IsBigInt: true, Op: IrBinaryOp.ShiftLeft or IrBinaryOp.ShiftRight, Left: var shifted, Right: not IrConst }
      && (shifted is IrConvert { Operand.Type: { IsInteger: true, IsSigned: false, Bits: <= 64 } } || (shifted is IrBigConst { Value: var value } && value.Sign >= 0 && value <= ulong.MaxValue));

  private static bool IsDivision(IrExpr expression)
    => expression is IrBinary { Op: IrBinaryOp.Divide or IrBinaryOp.Remainder, Type: { IsInteger: true, IsSigned: true } };

  private static bool Same<T>(IReadOnlyList<T> left, IReadOnlyList<T> right) where T : class
    => left.Zip(right).All(pair => ReferenceEquals(pair.First, pair.Second));

  private static IEnumerable<IrBlock> Blocks(IrBlock block)
    => block.Statements.SelectMany(statement => statement is IrBlock inner ? [inner] : IrTree.Blocks(statement)).SelectMany(Blocks).Prepend(block);

  private static bool IsLength(IrExpr expression)
    => expression is IrArrayLength or IrIntrinsic { Op: IrIntrinsicOp.StrLength or IrIntrinsicOp.ViewLength } or IrCollection { Op: IrCollectionOp.ListCount };

  /// <summary>A block without such bounds; the block itself where it has none.</summary>
  /// <param name="block">The block.</param>
  /// <param name="isOwn">Whether it is one of the function, not of a closure.</param>
  private IrBlock Block(IrBlock block, bool isOwn) {
    var statements = block.Statements.Select((statement, index) => this.Statement(statement, isOwn ? new ProgramPoint(block, index) : null)).ToList();
    return Same(statements, block.Statements) ? block : new IrBlock(statements);
  }

  private IrStmt Statement(IrStmt statement, ProgramPoint? point) {
    if (statement is IrBlock inner)
      return this.Block(inner, point is not null);

    var expressions = IrTree.Expressions(statement);
    // The condition of a loop and a filter run again behind the statement's own blocks.
    var before = statement is IrWhile or IrFor or IrDoWhile or IrTry || expressions.Any(expression => TreeDataflow<ValueRange>.Writes(expression).Count > 0) ? null : point;
    var written = expressions.Select(expression => this.Expression(expression, before)).ToList();
    var blocks = IrTree.Blocks(statement);
    var bodies = blocks.Select(block => this.Block(block, point is not null)).ToList();
    return Same(written, expressions) && Same(bodies, blocks) ? statement : IrTree.With(statement, written, bodies);
  }

  private IrExpr Expression(IrExpr expression, ProgramPoint? point) {
    // From the outside in: what a remainder is converted to says more than the remainder.
    if (this._narrows && this.Narrowed(expression, point) is { } narrowed)
      expression = narrowed;

    if (expression is IrLambda lambda)
      return this.Block(lambda.Body, false) is var body && ReferenceEquals(body, lambda.Body) ? lambda : lambda with { Body = body };

    if (this._asked is { } asked && (IsDivision(expression) || IsChecked(expression) || IsPart(expression) || IsWordShift(expression)))
      asked(expression, point);

    if (this._asked is null && IsReadable(expression))
      return this.Unclamped(expression, point);

    // In front of its sides, one of which may be the constant already.
    if (this._tests && this.Tested(expression, point) is { } tested)
      return tested;

    var operands = IrTree.Operands(expression);
    var written = operands.Select(operand => this.Expression(operand, point)).ToList();
    if (!Same(written, operands))
      expression = IrTree.With(expression, written);

    // What is left of the end behind a start of 0.
    if (this._whole is not null && expression is IrBinary { Op: IrBinaryOp.Subtract, Left: var kept, Right: var none } && IsZero(none))
      return kept;
    if (this.Decided(expression, point) is { } decided)
      return decided;

    return expression is IrIntrinsic { Op: IrIntrinsicOp.Min or IrIntrinsicOp.Max, Type.IsInteger: true } bound ? this.Chosen(bound, point) ?? bound : expression;
  }

  /// <summary>The operand a bound always is; <see langword="null"/> where that is open, or the other one has to be evaluated.</summary>
  private IrExpr? Chosen(IrIntrinsic bound, ProgramPoint? point) {
    var (left, right) = bound.Op == IrIntrinsicOp.Min ? (bound.Arguments[0], bound.Arguments[1]) : (bound.Arguments[1], bound.Arguments[0]);
    // left is the result where left <= right: the lower one, or for the higher one the operands exchanged.
    if (this.IsIdle(bound.Arguments[1]) && this.Holds(left, right, point))
      return bound.Arguments[0];

    return this.IsIdle(bound.Arguments[0]) && this.Holds(right, left, point) ? bound.Arguments[1] : null;
  }

  /// <summary>Whether an expression has no effect and never traps.</summary>
  private bool IsIdle(IrExpr expression)
    => (this._whole is { } whole && IsLengthOf(expression, whole)) || (expression is IrIntrinsic { Op: IrIntrinsicOp.StrLength, Arguments: [IrLocalRef text] } ? !this._mayBeNull(text.Local) : IrPurity.IsTrapFreeNode(expression) && IrPurity.Operands(expression).All(this.IsIdle));

  /// <summary>Whether one integer is never above another.</summary>
  private bool Holds(IrExpr low, IrExpr high, ProgramPoint? point) {
    if (this.Range(low, point).Max <= this.Range(high, point).Min)
      return true;

    // Behind the conversions that keep the value, on 64 bits: a relation of i says nothing of int32(i) by itself.
    return point is { } at && this.Wide(low, at) is { } below && this.Wide(high, at) is { } above
      && this.Known(at, [low, high], facts => facts.Relations.Decide(new IrBinary(IrBinaryOp.LessOrEqual, below, above), at) == Truth.True, false);
  }

  /// <summary>An integer without the conversions that keep it, as an <c>i64</c>; <see langword="null"/> for one that may be none.</summary>
  private IrExpr? Wide(IrExpr expression, ProgramPoint point) {
    while (expression is IrConvert { Operand: { Type.IsInteger: true } operand } && ValueRange.Of(expression.Type).Covers(this.Range(operand, point)))
      expression = operand;

    return expression.Type == IrType.I64 ? expression : ValueRange.Of(IrType.I64).Covers(ValueRange.Of(expression.Type)) ? new IrConvert(IrType.I64, expression) : null;
  }

  /// <summary>The interval of an integer.</summary>
  private ValueRange Range(IrExpr expression, ProgramPoint? point) {
    var type = ValueRange.Of(expression.Type);
    switch (expression) {
      case IrLocalRef read when this._held.Contains(read.Local):
        return _lengths;
      case var _ when IsLength(expression):
        return _lengths;
      // A checked conversion that gives a number at all gives the one it was handed.
      case IrConvert { Operand: { Type.IsInteger: true } operand } conversion when this.Range(operand, point) is var kept:
        return type.Covers(kept) ? kept : conversion.Contract == IrConversion.Trap && kept.Min <= type.Max && kept.Max >= type.Min ? new(Int128.Max(kept.Min, type.Min), Int128.Min(kept.Max, type.Max)) : type;
      case IrIntrinsic { Op: IrIntrinsicOp.Min or IrIntrinsicOp.Max, Arguments: [var first, var second] } bound:
        var (left, right) = (this.Range(first, point), this.Range(second, point));
        return bound.Op == IrIntrinsicOp.Min ? new(Int128.Min(left.Min, right.Min), Int128.Min(left.Max, right.Max)) : new(Int128.Max(left.Min, right.Min), Int128.Max(left.Max, right.Max));
      case IrBinary { Op: IrBinaryOp.Add or IrBinaryOp.Subtract or IrBinaryOp.AddChecked or IrBinaryOp.SubtractChecked } sum:
        var exact = Exact(sum.Op, this.Range(sum.Left, point), this.Range(sum.Right, point));
        return type.Covers(exact) ? exact : type;
      case IrUnary { Op: IrUnaryOp.Negate or IrUnaryOp.NegateChecked, Type: { IsInteger: true, Bits: <= 64 } } negation:
        var opposite = Negated(this.Range(negation.Operand, point));
        return type.Covers(opposite) ? opposite : type;
      case IrConst constant:
        return ValueRange.Of(IrOperators.Number(constant.Type, constant.Value));
      default:
        return point is { } at && this.Known(at, [expression], facts => facts.Ranges.At(expression, at), type) is { IsEmpty: false } known ? known : type;
    }
  }

  /// <summary>What the analyses answer at a point; the fallback where they do not reach.</summary>
  private T Known<T>(ProgramPoint point, IReadOnlyList<IrExpr> values, Func<(RangeAnalysis Ranges, RelationalAnalysis Relations), T> ask, T fallback) {
    if (this._facts is not { } facts || !values.SelectMany(IrTree.Nodes).OfType<IrLocalRef>().All(read => facts.Ranges.Layout.Defined(read.Local, point)))
      return fallback;

    try {
      return ask(facts);
    } catch (FactBudgetException) {
      this._facts = null;
      return fallback;
    }
  }

}
