using System;
using System.Collections.Generic;
using System.Linq;
using System.Numerics;
using Polypiler.Core.Analysis.Manager;
using Polypiler.Core.IR;

namespace Polypiler.Core.Analysis.Demanded;

/// <summary>
/// The demanded bits of the integer and truth values of a function (#85): a backward fixpoint over the
/// uses of every variable. The mask of a variable is the union over its reads of what each user needs
/// from that operand, given the user's own mask: a mask with a constant passes the bits under (or outside)
/// the constant, a shift by a constant moves the mask, a sum, difference, product or negation needs every
/// bit up to the highest the user demands, a truncation the low bits, an extension the source bits and -
/// for a sign extension - the sign bit when a bit above the source is demanded. An assignment demands of
/// its value what the variable's reads demand. Everything observable demands every bit: a return, a
/// condition, a store, a call argument, a comparison, a division, a checked operation, an operation without
/// a rule; so does a read of a variable a lambda captures or whose address is taken. A value nobody reads
/// demands nothing. The fact is per variable (and per expression node of the function), the same at every
/// point.
/// </summary>
public sealed class DemandedBitsAnalysis : IFactProvider<DemandedBits> {

  private readonly Dictionary<IrLocal, BigInteger> _locals = [];
  private readonly Dictionary<IrExpr, BigInteger> _nodes = new(ReferenceEqualityComparer.Instance);
  private readonly HashSet<IrLocal> _escaping = [];
  private long _budget;
  private bool _done;
  private bool _changed;

  /// <summary>The analysis as the analysis manager (#90) computes and caches it.</summary>
  public static AnalysisKey<IFactProvider<DemandedBits>> Key { get; } = new("demanded-bits", static (function, _) => new DemandedBitsAnalysis(function));

  /// <summary>Prepares the analysis of a function; it runs on the first query.</summary>
  /// <param name="function">The function.</param>
  /// <param name="budget">The most statements the fixpoint may visit, counting every round.</param>
  /// <exception cref="ArgumentNullException"><paramref name="function"/> is <see langword="null"/>.</exception>
  public DemandedBitsAnalysis(IrFunction function, long budget = Constant.ConstantAnalysis.DefaultBudget) {
    ArgumentNullException.ThrowIfNull(function);
    this.Function = function;
    this.Layout = new FunctionLayout(function);
    this._budget = budget;
    foreach (var node in IrTree.Nodes(function.Body)) {
      if (node is IrLambda lambda)
        this._escaping.UnionWith(lambda.Captures);

      if (node is IrIntrinsic { Op: IrIntrinsicOp.AddressOf, Arguments: [IrLocalRef target] })
        this._escaping.Add(target.Local);
    }
  }

  /// <summary>The function analysed.</summary>
  public IrFunction Function { get; }

  /// <summary>The layout of the function.</summary>
  public FunctionLayout Layout { get; }

  /// <summary>The number of bits of the values of a type the domain speaks of: those of an integer, 1 for a truth value, 0 for any other type.</summary>
  /// <param name="type">The type.</param>
  /// <returns>The width.</returns>
  public static int WidthOf(IrType type) {
    ArgumentNullException.ThrowIfNull(type);
    return type.IsInteger ? type.Bits : type.Representation == IrType.Bool ? 1 : 0;
  }

  /// <summary>The demanded bits of a value: a variable, or an expression node of the function.</summary>
  /// <param name="value">The value.</param>
  /// <returns>The fact; every bit for a value of another function or a variable that escapes.</returns>
  /// <exception cref="FactBudgetException">The fixpoint ran out of its budget.</exception>
  public DemandedBits Of(IrExpr value) {
    ArgumentNullException.ThrowIfNull(value);
    this.Run();
    var width = WidthOf(value.Type);
    if (width == 0)
      return DemandedBits.Unknown;

    if (value is IrLocalRef reference)
      return DemandedBits.Of(width, this.LocalDemand(reference.Local));

    return this._nodes.TryGetValue(value, out var mask) ? DemandedBits.Of(width, mask) : DemandedBits.All(width);
  }

  /// <inheritdoc/>
  public DemandedBits At(IrExpr value, ProgramPoint point) {
    this.Layout.Check(value, point);
    return this.Of(value);
  }

  /// <inheritdoc/>
  public FactExplanation Explain(IrExpr value, ProgramPoint point) {
    this.Layout.Check(value, point);
    return new FactExplanation(DemandedBitsDomain.Instance.Name, [], false);
  }

  private void Run() {
    if (this._done)
      return;

    do {
      this._changed = false;
      this._nodes.Clear();
      this.Walk(this.Function.Body);
    } while (this._changed);

    this._done = true;
  }

  private void Walk(IrBlock block) {
    foreach (var statement in block.Statements) {
      if (--this._budget < 0)
        throw new FactBudgetException(DemandedBitsDomain.Instance.Name, this.Function.Name);

      switch (statement) {
        case IrDeclare { Initializer: { } value } declare:
          this.Demand(value, this.LocalDemand(declare.Local));
          break;
        case IrAssign assign:
          this.Demand(assign.Value, this.LocalDemand(assign.Local));
          break;
        default:
          foreach (var expression in IrTree.Expressions(statement))
            this.Demand(expression, BigInteger.MinusOne);

          break;
      }

      foreach (var inner in IrTree.Blocks(statement))
        if (!ReferenceEquals(inner, statement))
          this.Walk(inner);
        else
          this.Walk((IrBlock)statement);
    }
  }

  /// <summary>What the reads of a variable demand of it: every bit when it escapes or is no integer or truth value.</summary>
  private BigInteger LocalDemand(IrLocal local) {
    var width = WidthOf(local.Type);
    if (width == 0 || this._escaping.Contains(local))
      return BigInteger.MinusOne;

    return this._locals.TryGetValue(local, out var mask) ? mask : BigInteger.Zero;
  }

  /// <summary>Records what a user demands of an expression and passes on what the expression demands of its operands.</summary>
  /// <param name="expression">The expression.</param>
  /// <param name="demanded">The bits demanded of it; −1 for every bit, whatever the width.</param>
  private void Demand(IrExpr expression, BigInteger demanded) {
    var width = WidthOf(expression.Type);
    var d = width == 0 ? BigInteger.MinusOne : demanded & DemandedBits.Full(width);
    this._nodes[expression] = this._nodes.TryGetValue(expression, out var before) ? before | d : d;
    switch (expression) {
      case IrLocalRef reference when width > 0 && !this._escaping.Contains(reference.Local):
        var known = this._locals.TryGetValue(reference.Local, out var mask) ? mask : BigInteger.Zero;
        if ((d | known) != known) {
          this._locals[reference.Local] = d | known;
          this._changed = true;
        }

        break;
      case IrConst:
        break;
      case IrBinary binary when binary.Op < IrBinaryOp.Equal && width > 0 && binary.Left.Type == binary.Type:
        this.Binary(binary, d, width);
        break;
      case IrUnary { Op: IrUnaryOp.BitNot } unary when width > 0:
        this.Demand(unary.Operand, d);
        break;
      case IrUnary { Op: IrUnaryOp.Negate } unary when width > 0:
        this.Demand(unary.Operand, Low(d));
        break;
      case IrConvert { Contract: not IrConversion.Trap } conversion when width > 0 && WidthOf(conversion.Operand.Type) is > 0 and var source && !conversion.Operand.Type.IsFloat:
        var kept = d & DemandedBits.Full(source);
        if (width > source && conversion.Operand.Type.IsSigned && !(d >> source).IsZero)
          kept |= BigInteger.One << (source - 1);

        this.Demand(conversion.Operand, kept);
        break;
      case IrConditional choice:
        this.Demand(choice.Condition, BigInteger.MinusOne);
        this.Demand(choice.WhenTrue, d);
        this.Demand(choice.WhenFalse, d);
        break;
      default:
        foreach (var operand in IrTree.Operands(expression))
          this.Demand(operand, BigInteger.MinusOne);

        break;
    }
  }

  private void Binary(IrBinary binary, BigInteger d, int width) {
    var full = DemandedBits.Full(width);
    switch (binary.Op) {
      case IrBinaryOp.And when binary.Right is IrConst mask:
        this.Demand(binary.Left, d & mask.Value);
        break;
      case IrBinaryOp.And when binary.Left is IrConst mask:
        this.Demand(binary.Right, d & mask.Value);
        break;
      case IrBinaryOp.Or when binary.Right is IrConst mask:
        this.Demand(binary.Left, d & ~new BigInteger(mask.Value));
        break;
      case IrBinaryOp.Or when binary.Left is IrConst mask:
        this.Demand(binary.Right, d & ~new BigInteger(mask.Value));
        break;
      case IrBinaryOp.And or IrBinaryOp.Or or IrBinaryOp.Xor:
        this.Demand(binary.Left, d);
        this.Demand(binary.Right, d);
        break;
      case IrBinaryOp.Add or IrBinaryOp.Subtract or IrBinaryOp.Multiply:
        this.Demand(binary.Left, Low(d));
        this.Demand(binary.Right, Low(d));
        break;
      case IrBinaryOp.ShiftLeft or IrBinaryOp.ShiftRight or IrBinaryOp.ShiftRightLogical when binary.Right is IrConst count:
        // The IR takes the count modulo the width; a constant count demands nothing of itself.
        var k = (int)(count.Value & (width - 1));
        this.Demand(binary.Left, binary.Op switch {
          IrBinaryOp.ShiftLeft => d >> k,
          IrBinaryOp.ShiftRight when binary.Type.IsSigned => ((d << k) & full) | (k > 0 && !(d >> (width - k)).IsZero ? BigInteger.One << (width - 1) : BigInteger.Zero),
          _ => (d << k) & full
        });
        break;
      case IrBinaryOp.ShiftLeft or IrBinaryOp.ShiftRight or IrBinaryOp.ShiftRightLogical:
        // A shift by an unknown count moves the mask anywhere; of the count only the bits the IR reads count.
        this.Demand(binary.Left, binary.Op == IrBinaryOp.ShiftLeft ? Low(d) : d.IsZero ? BigInteger.Zero : full);
        this.Demand(binary.Right, width - 1);
        break;
      default:
        this.Demand(binary.Left, BigInteger.MinusOne);
        this.Demand(binary.Right, BigInteger.MinusOne);
        break;
    }
  }

  /// <summary>Every bit from 0 up to the highest bit of a mask: what a carry chain needs.</summary>
  private static BigInteger Low(BigInteger mask) => mask.IsZero ? BigInteger.Zero : (BigInteger.One << (int)mask.GetBitLength()) - 1;

}

/// <summary>The demanded-bits domain on the fact facade.</summary>
public static class DemandedBitsFacts {

  /// <summary>The demanded bits of a value: <see cref="ValueFacts.Get{TFact}(IrExpr, ProgramPoint)"/> of <see cref="DemandedBits"/>, at the first point where every variable the value reads is defined - the fact is the same at every point.</summary>
  /// <param name="facts">The facade.</param>
  /// <param name="value">The value.</param>
  /// <returns>The fact; every bit when no demanded-bits analysis is registered.</returns>
  /// <exception cref="ArgumentException">No point of the function defines every variable the value reads.</exception>
  public static DemandedBits DemandedBitsOf(this ValueFacts facts, IrExpr value) {
    ArgumentNullException.ThrowIfNull(facts);
    ArgumentNullException.ThrowIfNull(value);
    var locals = IrTree.Nodes(value).OfType<IrLocalRef>().Select(reference => reference.Local).ToList();
    foreach (var block in facts.Layout.Blocks)
      for (var index = 0; index <= block.Statements.Count; ++index) {
        var point = new ProgramPoint(block, index);
        if (locals.All(local => facts.Layout.Defined(local, point)))
          return facts.Get<DemandedBits>(value, point);
      }

    throw new ArgumentException($"No point of '{facts.Function.Name}' defines every variable the value reads.", nameof(value));
  }

}
