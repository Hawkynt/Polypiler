using System;
using System.Collections.Generic;
using System.Linq;
using Polypiler.Core.Analysis.Dataflow;
using Polypiler.Core.Analysis.Range;
using Polypiler.Core.IR;

namespace Polypiler.Core.Backends.Cpp;

/// <summary>
/// The part of O0030 for remainders of doubles that only hold whole numbers, <c>key[i % key.length]</c>, by the rules of the
/// Go backend (#4168): as one of integers it is the same number, but by 0 it is NaN, where the integers trap, and one of a
/// negative dividend may be <c>-0</c>. No conversion to an integer and no comparison sees that zero. A NaN traps as an index
/// does, and unequal to every number it is <c>b == 0 || a % b != 0</c>. Anywhere else the divisor must not be 0. Read as a
/// double, <c>list.push(i % 251)</c>, it is one of integers where it cannot be <c>-0</c> either (#4506), and <c>floor(a / b)</c> of whole
/// numbers from 0 on is a quotient of integers: below 2^53 a double never rounds one up to the next whole number.
/// </summary>
internal sealed class CppIntegerRemainders : CppMapper {

  /// <summary>The bound no value reaches: from here on a double skips integers.</summary>
  private const long Limit = 1L << 53;

  /// <summary>The most nodes a divisor may have that is written twice.</summary>
  private const int Repeated = 3;

  private readonly Ranges _ranges;

  /// <summary>Whether something in the module may tell the trap of a division by 0 from that of a conversion: it asks for a class of the library.</summary>
  private readonly bool _asks;

  /// <summary>What is known not to be <c>null</c>, asked only where a field or a length of an object is compared.</summary>
  private readonly Lazy<CppPresence> _presence;

  private CppIntegerRemainders(IrModule module) {
    this._ranges = new(module);
    this._presence = new(() => new(module, new HashSet<IrLocal>()));
    this._asks = module.Functions.Any(function => {
      var nodes = IrTree.Nodes(function.Body).ToList();
      return nodes.Any(node => node switch { IrTypeTest test => IsAsked(test.Target.ClassType), IrCast cast => IsAsked(cast.Type.ClassType), _ => false })
        || nodes.Select(node => node switch { IrLambda lambda => lambda.Body, IrBlockValue value => value.Body, _ => null }).OfType<IrBlock>().Prepend(function.Body)
          .SelectMany(IrBodies.Statements).OfType<IrTry>().SelectMany(attempt => attempt.Catches).Any(clause => IsAsked(clause.Class));
    });

    static bool IsAsked(IrTypeDeclaration? type) => type is IrClassType { IsLibrary: true } declared && declared != IrExceptionClass.Exception && IrExceptionClass.IsException(declared);
  }

  /// <summary>The module with the remainders of whole numbers computed with integers.</summary>
  /// <param name="module">The module.</param>
  /// <returns>The module rebuilt, or itself where it has none.</returns>
  public static IrModule Run(IrModule module) {
    if (!module.Functions.Any(function => IrTree.Nodes(function.Body).Any(node => IsRemainder(node) || Quotient(node) is not null)))
      return module;

    var mapper = new CppIntegerRemainders(module);
    var changed = module.Functions.Select(function => IrTree.Nodes(function.Body).Any(mapper.Takes) ? function with { Body = mapper.Block(function.Body) } : function).ToList();
    return changed.Zip(module.Functions).All(pair => ReferenceEquals(pair.First, pair.Second)) ? module : module with { Functions = changed };
  }

  private static bool IsRemainder(IrExpr node) => node is IrBinary { Op: IrBinaryOp.Remainder, Type.Kind: IrTypeKind.F64 };

  /// <summary>The division whose result is cut to a whole number; <see langword="null"/> for any other expression.</summary>
  private static IrBinary? Quotient(IrExpr node) => node is IrIntrinsic { Op: not IrIntrinsicOp.Abs } && Cut(node) is IrBinary { Op: IrBinaryOp.Divide } division ? division : null;

  /// <summary>What <c>floor</c> and <c>trunc</c> cut to a whole number, and what <c>abs</c> is asked of; <see langword="null"/> for any other expression.</summary>
  private static IrExpr? Cut(IrExpr node) => node is IrIntrinsic { Op: IrIntrinsicOp.Floor or IrIntrinsicOp.Truncate or IrIntrinsicOp.Abs, Type.Kind: IrTypeKind.F64, Arguments: [var cut] } ? cut : null;

  /// <summary>Whether a conversion, a comparison or a number is one of integers afterwards.</summary>
  private bool Takes(IrExpr reader) => this._ranges.Of(reader) is { } tree && reader switch {
    // Inside of another operator a division would trap ahead of what stands behind it.
    IrConvert { Contract: IrConversion.Trap } => tree.IsDefined || (!this._asks && (tree.IsDefinedInside || IrPurity.IsSideEffectFree(reader))),
    IrConvert conversion => tree.IsDefined && ValueRange.Of(conversion.Type).Covers(tree.Value),
    { Type.Kind: IrTypeKind.F64 } => tree is { IsDefined: true, IsSigned: false },
    _ => tree.IsDefined || (tree.IsDefinedInside && Divisor(reader) is { } divisor && IrTree.Nodes(divisor).Count() <= Repeated && this.IsTotal(reader))
  };

  /// <summary>Whether reading an expression changes nothing and never traps where it stands, so that a test may come ahead of it: a field and a length are read of an object known not to be <c>null</c> (#4460).</summary>
  private bool IsTotal(IrExpr expression) => expression switch {
    IrFieldLoad { Target: { Type.IsObject: true } target } => this._presence.Value.Holds(target) && this.IsTotal(target),
    IrArrayLength { Array: var array } => this._presence.Value.Holds(array) && this.IsTotal(array),
    IrCollection { Op: IrCollectionOp.ListCount, Arguments: [var list] } => this._presence.Value.Holds(list) && this.IsTotal(list),
    _ => IrPurity.IsSideEffectFreeNode(expression) && IrPurity.IsTrapFreeNode(expression) && IrTree.Operands(expression).All(this.IsTotal)
  };

  /// <summary>The integer a remainder compared for equality is by; <see langword="null"/> for any other expression.</summary>
  private static IrExpr? Divisor(IrExpr reader)
    => reader is IrBinary { Op: IrBinaryOp.Equal or IrBinaryOp.NotEqual, Left: IrBinary { Op: IrBinaryOp.Remainder, Right: IrConvert { Operand: var divisor } } } ? divisor : null;

  protected override IrExpr Value(IrExpr expression) {
    if (!this.Takes(expression))
      return this.Inside(expression);

    var tree = this._ranges.Of(expression)!.Value;
    var type = tree.IsNarrow ? IrType.I32 : IrType.I64;
    if (expression.Type.Kind == IrTypeKind.F64)
      return new IrConvert(expression.Type, this.Written(expression, type)) { Origins = expression.Origins };

    if (expression is not IrBinary comparison) {
      var whole = this.Written(IrTree.Operands(expression)[0], type);
      var contract = expression is IrIntrinsic || ValueRange.Of(expression.Type).Covers(tree.Value) ? IrConversion.Wrap : IrConversion.Trap;
      return whole.Type == expression.Type ? whole : new IrConvert(expression.Type, whole, contract) { Origins = expression.Origins };
    }

    var compared = new IrBinary(comparison.Op, this.Written(comparison.Left, type), this.Written(comparison.Right, type)) { Origins = comparison.Origins };
    if (tree.IsDefined)
      return compared;

    // A NaN is unequal to every number.
    var (divisor, differs) = (Divisor(expression)!, comparison.Op == IrBinaryOp.NotEqual);
    var isZero = new IrBinary(differs ? IrBinaryOp.Equal : IrBinaryOp.NotEqual, divisor, new IrConst(divisor.Type, 0));
    return new IrBinary(differs ? IrBinaryOp.LogicalOr : IrBinaryOp.LogicalAnd, isZero, compared) { Origins = comparison.Origins };
  }

  /// <summary>A tree of whole numbers computed in a type that holds every partial result.</summary>
  private IrExpr Written(IrExpr tree, IrType type) {
    switch (tree) {
      case IrConst constant:
        return new IrConst(type, (long)BitConverter.Int64BitsToDouble(constant.Value));
      case IrConvert conversion:
        var operand = this.Value(conversion.Operand);
        return operand.Type == type ? operand : operand is IrConst number ? new IrConst(type, number.Value) : new IrConvert(type, operand) { Origins = conversion.Origins };
      case IrIntrinsic:
        return this.Written(Cut(tree)!, type);
      default:
        var binary = (IrBinary)tree;
        return new IrBinary(binary.Op, this.Written(binary.Left, type), this.Written(binary.Right, type)) { Origins = binary.Origins };
    }
  }

  /// <summary>
  /// What a tree can be where it is a number, whether 32 bits hold it and every part of it, and whether no remainder in it is
  /// by 0: anywhere, or inside of the one it is; and whether it may be <c>-0</c>.
  /// </summary>
  private readonly record struct Tree(ValueRange Value, bool IsNarrow, bool IsDefined, bool IsDefinedInside, bool IsSigned) {

    public static Tree With(Tree one, Tree other) => new(RangeDomain.Instance.Join(one.Value, other.Value), one.IsNarrow && other.IsNarrow, one.IsDefined && other.IsDefined, one.IsDefinedInside && other.IsDefinedInside, one.IsSigned || other.IsSigned);

  }

  /// <summary>The trees with a remainder or a quotient, and the conversions and comparisons of them, by the ranges of the variables where they stand.</summary>
  private sealed class Ranges : CppRangeWalk {

    private readonly Dictionary<IrExpr, Tree?> _trees = new(ReferenceEqualityComparer.Instance);

    public Ranges(IrModule module) => this.Walk(module, DefaultBudget);

    /// <summary>What a tree, the one of a conversion or both of a comparison can be; <see langword="null"/> for one that need not be of whole numbers.</summary>
    public Tree? Of(IrExpr reader) => this._trees.GetValueOrDefault(reader);

    protected override void Note(IrExpr node, FactState<ValueRange>? state) {
      IReadOnlyList<IrExpr> trees = node switch {
        IrConvert { Type: { IsInteger: true, IsEnum: false }, Operand: { Type.Kind: IrTypeKind.F64 } operand } => [operand],
        IrIntrinsic { Op: IrIntrinsicOp.ToInt32 or IrIntrinsicOp.ToUint32, Arguments: [{ Type.Kind: IrTypeKind.F64 } argument] } => [argument],
        IrBinary { Op: >= IrBinaryOp.Equal and <= IrBinaryOp.GreaterOrEqual, Left.Type.Kind: IrTypeKind.F64 } comparison => [comparison.Left, comparison.Right],
        { Type.Kind: IrTypeKind.F64 } => [node],
        _ => []
      };
      if (!trees.Any(Holds))
        return;

      Tree? found = null;
      foreach (var (index, tree) in trees.Index())
        // On the right nothing tests a divisor.
        found = index > 0 && found is null ? null : Whole(tree, state) is { } whole ? found is { } first ? Tree.With(first, whole with { IsDefinedInside = whole.IsDefined }) : whole : null;
      // An expression that stands in several places is what it can be in any of them.
      this._trees[node] = !this._trees.TryGetValue(node, out var known) ? found : known is { } before && found is { } here ? Tree.With(before, here) : null;
    }

    /// <summary>Whether a tree of numbers has a remainder or a quotient.</summary>
    private static bool Holds(IrExpr tree) => IsRemainder(tree) || Quotient(tree) is not null || (Cut(tree) is { } cut && Holds(cut)) || (tree is IrBinary { Type.Kind: IrTypeKind.F64 } binary && (Holds(binary.Left) || Holds(binary.Right)));

    private static Tree? Whole(IrExpr tree, FactState<ValueRange>? state) {
      switch (tree) {
        case IrConst constant when BitConverter.Int64BitsToDouble(constant.Value) is var number && double.IsInteger(number) && double.Abs(number) < Limit:
          return Part(ValueRange.Of((long)number), number == 0 && double.IsNegative(number));
        case IrConvert { Operand: { Type: { IsInteger: true, IsEnum: false } } operand }:
          return Part(RangeOf(operand, state));
        case IrBinary { Op: IrBinaryOp.Add or IrBinaryOp.Subtract or IrBinaryOp.Multiply or IrBinaryOp.Remainder } binary when Whole(binary.Left, state) is { } left && Whole(binary.Right, state) is { } right:
          if (binary.Op != IrBinaryOp.Remainder)
            return Joined(Exact(binary.Op, left.Value, right.Value), left, right, true, true, binary.Op switch {
              IrBinaryOp.Add => left.IsSigned && right.IsSigned,
              IrBinaryOp.Subtract => left.IsSigned,
              // 0 * -3 is -0.
              _ => left.IsSigned || right.IsSigned || left.Value.Min < 0 || right.Value.Min < 0
            });

          var (least, highest) = (right.Value.Min, right.Value.Max);
          var most = Int128.Max(Int128.Abs(least), Int128.Abs(highest)) - 1;
          // By 0 alone it is never a number; and the least integer divided by -1 traps.
          return most < 0 ? null : Joined(new(Int128.Clamp(left.Value.Min, -most, 0), Int128.Clamp(left.Value.Max, 0, most)), left, right, least > 0 || highest < 0, left.Value.Min > int.MinValue || least > -1 || highest < -1, left.IsSigned || left.Value.Min < 0);
        case IrIntrinsic when Quotient(tree) is { } division:
          return Whole(division.Left, state) is { } over && over.Value.Min >= 0 && Whole(division.Right, state) is { } by && by.Value.Min > 0
            ? Joined(new(over.Value.Min / by.Value.Max, over.Value.Max / by.Value.Min), over, by, true, true, over.IsSigned) : null;
        case IrIntrinsic { Op: var op } when Cut(tree) is { } cut && Whole(cut, state) is { } whole:
          // Asked of 0 on, as a test whether a number is one does, abs gives back what it takes, but for the sign of a zero.
          return op != IrIntrinsicOp.Abs ? whole : whole.Value.Min >= 0 ? whole with { IsSigned = false } : null;
        default:
          return null;
      }
    }

    private static Tree? Part(ValueRange range, bool isSigned = false) => !range.IsEmpty && range.Min > -Limit && range.Max < Limit ? new(range, ValueRange.Of(IrType.I32).Covers(range), true, true, isSigned) : null;

    /// <summary>What an operator makes of two trees; <see langword="null"/> where a double may round.</summary>
    private static Tree? Joined(ValueRange value, Tree left, Tree right, bool isDefined, bool isNarrow, bool isSigned) {
      if (Part(value) is not { } made)
        return null;

      var inside = Tree.With(left, right);
      return new(value, made.IsNarrow && inside.IsNarrow && isNarrow, inside.IsDefined && isDefined, inside.IsDefined, isSigned);
    }

  }

}
