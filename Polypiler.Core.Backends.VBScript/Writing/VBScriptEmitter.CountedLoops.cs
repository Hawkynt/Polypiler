using System;
using System.Collections.Generic;
using System.Globalization;
using System.Linq;
using System.Text;
using Polypiler.Core.IR;

namespace Polypiler.Core.Backends.VBScript;

public static partial class VBScriptEmitter {

  private sealed partial class Writer {

    /// <summary>The most elements an array has (<c>Array.MaxLength</c>), and so a view of one; a string has fewer.</summary>
    private const int MostElements = 0x7FFFFFC7;

    /// <summary>The magnitude up to which a <c>Double</c> tells a whole number from the next.</summary>
    private const long MostExact = 1L << 53;

    /// <summary>The first values of the variables of the module that are declared once and never written again.</summary>
    private Dictionary<IrLocal, IrExpr> _fixed = [];

    /// <summary>A loop <c>For … Next</c> can write (#3466).</summary>
    /// <param name="Position">Where it stands in the block that sets its variable.</param>
    /// <param name="Counter">The variable.</param>
    /// <param name="Start">Its first value.</param>
    /// <param name="Bound">What the variable is compared with.</param>
    /// <param name="Beside">What the last value a pass may run with is more than the bound: 0, or 1 to the side of the start.</param>
    /// <param name="Step">What follows a pass adds, as VBScript writes it; <see langword="null"/> for 1.</param>
    /// <param name="Body">The statements of a pass, without the step.</param>
    private sealed record CountedLoop(int Position, IrLocal Counter, IrExpr Start, IrExpr Bound, int Beside, string? Step, IrBlock Body);

    /// <summary>A body and those inside its expressions, of lambdas and of block values, whose assignments <see cref="IrBodies.Writes"/> counts by their own body.</summary>
    private static List<IrBlock> Bodies(IrBlock body) => [body, .. IrTree.Nodes(body).Select(node => node switch {
      IrLambda lambda => lambda.Body,
      IrBlockValue block => block.Body,
      _ => null
    }).OfType<IrBlock>()];

    /// <summary>The variables the bodies write other than by their declaration.</summary>
    private static HashSet<IrLocal> Written(List<IrBlock> bodies) => [.. bodies.SelectMany(body => IrBodies.Writes(body).Keys)];

    /// <summary>Reads off every function what <see cref="RangeOf"/> asks of its variables.</summary>
    private void FindFixedLocals(IrModule module) {
      this._fixed = new(ReferenceEqualityComparer.Instance);
      foreach (var function in module.Functions) {
        var bodies = Bodies(function.Body);
        var written = Written(bodies);
        foreach (var declared in bodies.SelectMany(IrBodies.Statements).OfType<IrDeclare>().GroupBy(declare => declare.Local))
          if (declared.Count() == 1 && declared.Single() is { Initializer: { } value, Local: var local } && !written.Contains(local))
            this._fixed[local] = value;
      }
    }

    /// <summary>
    /// The counted loop whose variable a statement of a block sets, or <see langword="null"/>. VBScript
    /// evaluates the last value once and runs the pass with it too, so the bound has to be the same before
    /// every pass; and where the variable of the source would wrap around after the last pass, the source
    /// goes on and <c>For</c> ends.
    /// </summary>
    private CountedLoop? CountedAt(IReadOnlyList<IrStmt> statements, int index) {
      if (Set(statements[index]) is not var (counter, start) || !IsCounter(counter.Type) || !this.IsPlain(counter))
        return null;
      if (LoopAfter(statements, index, counter, start) is not { } position || Parts(statements[position]) is not var (condition, body, stepping))
        return null;
      if (condition is not IrBinary { Left: IrLocalRef { Local: var tested }, Right: var bound } test || !ReferenceEquals(tested, counter))
        return null;
      if (StepOf(stepping, counter) is not { } step || step == 0)
        return null;

      var beside = (test.Op, step > 0) switch {
        (IrBinaryOp.Less, true) => -1,
        (IrBinaryOp.Greater, false) => 1,
        (IrBinaryOp.LessOrEqual, true) or (IrBinaryOp.GreaterOrEqual, false) => 0,
        _ => (int?)null
      };
      var written = Written(Bodies(body));
      if (beside is not { } by || !written.Add(counter) || !this.IsSteady(bound, written))
        return null;

      var range = this.RangeOf(bound);
      if (counter.Type.IsFloat) {
        // One less than a bound is the last number below it only among whole numbers.
        if (by != 0 && (range is not { } whole || whole.Min < -MostExact || whole.Max > MostExact || this.RangeOf(start) is null || step != Math.Truncate(step)))
          return null;
      } else if (range is not { } values || by == 0 && !Fits(counter.Type, step > 0 ? values.Max : values.Min, step) || by != 0 && !Fits(counter.Type, (step > 0 ? values.Max : values.Min) + by, step))
        return null;

      var increment = step == Math.Truncate(step) ? step.ToString("F0", CultureInfo.InvariantCulture) : FormatFloatLiteral(step);
      return new(position, counter, start, bound, by, step == 1 ? null : increment, body);
    }

    /// <summary>Whether a value and a step more is one of an integer type.</summary>
    private static bool Fits(IrType type, Int128 value, double step) => value + (long)step >= IrOperators.Minimum(type) && value + (long)step <= IrOperators.Maximum(type);

    /// <summary>The types whose counter <c>For</c> steps as the source does.</summary>
    private static bool IsCounter(IrType type) => type.Representation == IrType.I32 || type.Representation == IrType.U32 || type.Representation == IrType.F64;

    /// <summary>Whether a variable is one of VBScript's own that nothing else reaches: no closure, no address, no reference.</summary>
    private bool IsPlain(IrLocal local) => !local.IsReference && !this._boxedLocals.Contains(local) && !this._addrBoxedLocals.Contains(local);

    /// <summary>The variable a statement sets and its value.</summary>
    private static (IrLocal Counter, IrExpr Start)? Set(IrStmt statement) => statement switch {
      IrDeclare { Initializer: { } first } declare => (declare.Local, first),
      IrAssign assign => (assign.Local, assign.Value),
      _ => null
    };

    /// <summary>
    /// Where the loop stands that a start belongs to: right after it, or after declarations that do not name
    /// its variable, such as that of the bound in JavaScript's <c>for (let i = 0, n = a.length; …)</c>.
    /// </summary>
    private static int? LoopAfter(IReadOnlyList<IrStmt> statements, int index, IrLocal counter, IrExpr start) {
      var position = index + 1;
      while (start is IrConst && position < statements.Count && statements[position] is IrDeclare between && !IrClosures.Named(between).Contains(counter))
        ++position;
      return position == statements.Count ? null : position;
    }

    /// <summary>
    /// The condition, the body and the step of a loop; <see langword="null"/> for any other statement. A
    /// <c>for</c> without a declaration is a block of its own; a <c>while</c> has the last statement of its body as its step, where no <c>continue</c> skips it.
    /// </summary>
    private static (IrExpr Condition, IrBlock Body, IrStmt Step)? Parts(IrStmt loop) => loop switch {
      IrBlock { Statements: [var only] } => Parts(only),
      IrFor { PerIteration.Count: 0, Step.Statements: [var step] } counted => (counted.Condition, counted.Body, step),
      IrWhile { Body.Statements: [.., var step] } repeated when !ContainsDirectJump(repeated.Body, wantBreak: false) => (repeated.Condition, new IrBlock([.. repeated.Body.Statements.SkipLast(1)]), step),
      _ => null
    };

    /// <summary>The constant a step adds to a variable, or <see langword="null"/> when it does anything else.</summary>
    private static double? StepOf(IrStmt step, IrLocal counter) => step switch {
      IrExprStmt { Expression: IrStep { Target: IrLocalRef { Local: var stepped }, Trap: false, Increment: var isUp } } when ReferenceEquals(stepped, counter) => isUp ? 1 : -1,
      IrAssign { Local: var stepped, Value: IrBinary { Op: IrBinaryOp.Add or IrBinaryOp.Subtract, Left: IrLocalRef { Local: var read }, Right: IrConst by } value } when ReferenceEquals(stepped, counter) && ReferenceEquals(read, counter)
        => (value.Op == IrBinaryOp.Add ? 1 : -1) * (by.Type.IsFloat ? IrOperators.Float(by.Type, by.Value) : (double)IrOperators.Number(by.Type, by.Value)),
      _ => null
    };

    /// <summary>Whether a bound gives the same value before every pass of a loop that writes these variables.</summary>
    private bool IsSteady(IrExpr bound, HashSet<IrLocal> written) => bound switch {
      IrConst or IrConstRef => true,
      IrLocalRef { Local: var local } => this.IsPlain(local) && !written.Contains(local),
      IrArrayLength { Array: IrLocalRef or IrConstRef } length => this.IsSteady(length.Array, written),
      IrIntrinsic { Op: IrIntrinsicOp.ViewLength or IrIntrinsicOp.StrLength, Arguments: [IrLocalRef measured] } => this.IsSteady(measured, written),
      IrConvert { Operand: { Type.IsInteger: true } operand, Contract: IrConversion.Wrap } conversion when conversion.Type.IsInteger || IsCounter(conversion.Type) => this.IsSteady(operand, written),
      IrBinary { Op: IrBinaryOp.Add or IrBinaryOp.Subtract or IrBinaryOp.Multiply } sum when sum.Type.IsInteger || IsCounter(sum.Type) => this.IsSteady(sum.Left, written) && this.IsSteady(sum.Right, written),
      IrBinary { Type.IsInteger: true, Op: IrBinaryOp.Divide or IrBinaryOp.ShiftRight, Right: IrConst { Value: > 0 } } part => this.IsSteady(part.Left, written),
      _ => false
    };

    /// <summary>
    /// The least and the greatest value an expression can have, for a <c>Double</c> <see langword="null"/>
    /// unless it is a whole number.
    /// </summary>
    private (Int128 Min, Int128 Max)? RangeOf(IrExpr value) => this.ExactRange(value) ?? (value.Type.IsInteger ? (IrOperators.Minimum(value.Type.Integral), IrOperators.Maximum(value.Type.Integral)) : null);

    /// <summary>The same where the arithmetic of the expression cannot wrap around or be rounded; else, and for a variable nothing is known of, <see langword="null"/>.</summary>
    private (Int128 Min, Int128 Max)? ExactRange(IrExpr value) {
      (Int128 Min, Int128 Max) range;
      switch (value) {
        case IrConst { Type.IsInteger: true } constant:
          var number = IrOperators.Number(constant.Type, constant.Value);
          return (number, number);
        case IrConst { Type.IsFloat: true } constant when IrOperators.Float(constant.Type, constant.Value) is var real && Math.Abs(real) <= MostExact && real == Math.Truncate(real):
          return ((Int128)real, (Int128)real);
        case IrArrayLength or IrIntrinsic { Op: IrIntrinsicOp.ViewLength or IrIntrinsicOp.StrLength }:
          return (0, MostElements);
        case IrLocalRef { Local: var local } when this._fixed.TryGetValue(local, out var first) && first.Type == local.Type:
          return this.RangeOf(first);
        case IrConvert { Operand: { Type.IsInteger: true } operand } when this.RangeOf(operand) is { } converted:
          range = converted;
          break;
        case IrBinary { Op: IrBinaryOp.Add } sum when this.RangeOf(sum.Left) is { } left && this.RangeOf(sum.Right) is { } right:
          range = (left.Min + right.Min, left.Max + right.Max);
          break;
        case IrBinary { Op: IrBinaryOp.Subtract } difference when this.RangeOf(difference.Left) is { } left && this.RangeOf(difference.Right) is { } right:
          range = (left.Min - right.Max, left.Max - right.Min);
          break;
        case IrBinary { Op: IrBinaryOp.Multiply, Type.IsInteger: true, Right: IrConst { Value: > 0 and <= int.MaxValue and var factor } } product when this.RangeOf(product.Left) is { } left:
          range = (left.Min * factor, left.Max * factor);
          break;
        case IrBinary { Op: IrBinaryOp.Divide, Type.IsInteger: true, Right: IrConst { Value: > 0 and var divisor } } quotient when this.RangeOf(quotient.Left) is { } left:
          range = (left.Min / divisor, left.Max / divisor);
          break;
        default:
          return null;
      }

      var (least, most) = value.Type.IsInteger ? (IrOperators.Minimum(value.Type.Integral), IrOperators.Maximum(value.Type.Integral)) : ((Int128)(-MostExact), (Int128)MostExact);
      return range.Min < least || range.Max > most ? null : range;
    }

    /// <summary>
    /// The last value of a counter: the bound and what stands beside it with one constant, <c>n - 3</c> for one
    /// less than <c>n - 2</c>, <c>UBound(a)</c> for one less than the length of <c>a</c>. Wine's cscript wraps
    /// the difference of the smallest <c>Long</c> and 1 around, so a <c>Double</c> is taken from it there.
    /// </summary>
    private string LastValue(CountedLoop loop, StringBuilder text, int indent) {
      var (origin, offset) = (loop.Bound, (long)loop.Beside);
      while (true) {
        if (origin is IrConvert { Operand: { Type.IsInteger: true } inner } && this.ExactRange(origin) is not null)
          origin = inner;
        else if (origin is IrBinary { Op: IrBinaryOp.Add or IrBinaryOp.Subtract, Right: IrConst constant } sum && this.ExactRange(origin) is not null && this.ExactRange(constant) is { } by && by.Max <= int.MaxValue && by.Min >= int.MinValue)
          (origin, offset) = (sum.Left, offset + (long)(sum.Op == IrBinaryOp.Add ? by.Max : -by.Max));
        else
          break;
      }

      if (origin is IrConst && this.ExactRange(origin) is { } value)
        return Whole((long)value.Max + offset);

      var written = this.EmitExpr(origin, text, indent);
      const string oneMore = " + 1)";
      if (origin is IrArrayLength && written.StartsWith("(UBound(", StringComparison.Ordinal) && written.EndsWith(oneMore, StringComparison.Ordinal))
        (written, offset) = (written[1..^oneMore.Length], offset + 1);
      if (offset == 0)
        return written;
      var isBelowLong = this.RangeOf(origin) is { } range && range.Min + offset < int.MinValue;
      return $"{written} {(offset < 0 ? '-' : '+')} {Math.Abs(offset).ToString(CultureInfo.InvariantCulture)}{(isBelowLong ? ".0" : "")}";
    }

    /// <summary>A whole number: a <c>Double</c> where it is no <c>Long</c>.</summary>
    private static string Whole(long value) => value is < int.MinValue or > int.MaxValue ? FormatFloatLiteral(value) : value.ToString(CultureInfo.InvariantCulture);

    /// <summary>
    /// <c>For i = start To last Step n … Next</c>, the declarations before it first. VBScript has no
    /// <c>Continue For</c>: a body with a <c>continue</c> is the one pass of a <c>Do</c> it leaves, and
    /// <c>Exit For</c> leaves both.
    /// </summary>
    private void EmitCounted(CountedLoop loop, IEnumerable<IrStmt> between, StringBuilder text, int indent) {
      foreach (var declaration in between)
        this.EmitStatement(declaration, text, indent);

      var pad = Indent(indent);
      var start = this.EmitExpr(loop.Start, text, indent);
      var last = this.LastValue(loop, text, indent);
      text.Append(pad).Append("For ").Append(this.LocalName(loop.Counter)).Append(" = ").Append(start).Append(" To ").Append(last);
      if (loop.Step is { } step)
        text.Append(" Step ").Append(step);
      text.Append('\n');

      this._loops.Push(new(null, null, IsForLoop: true, this._tryFrames.Count, IsSwitch: false));
      if (ContainsDirectJump(loop.Body, wantBreak: false)) {
        text.Append(Indent(indent + 1)).Append("Do\n");
        this.EmitBlock(loop.Body, text, indent + 2);
        text.Append(Indent(indent + 1)).Append("Loop Until True\n");
      } else
        this.EmitBlock(loop.Body, text, indent + 1);
      this._loops.Pop();
      text.Append(pad).Append("Next\n");
    }

  }

}
