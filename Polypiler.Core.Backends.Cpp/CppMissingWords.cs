using System;
using System.Collections.Generic;
using System.Linq;
using Polypiler.Core.IR;
using Polypiler.Core.Recognize;

namespace Polypiler.Core.Backends.Cpp;

/// <summary>
/// The part of O0030 for elements that may be missing (#3869), converted from the one of Go (#3579): <c>i &lt; k.length ? k[i] : NaN</c>, what the JavaScript
/// frontend makes of <c>k[i]</c> as a number. A NaN goes through every operator on floats, and <c>ToInt32</c> makes 0 of it, so
/// <c>ToInt32(s + (inside ? k[i] : NaN))</c> is <c>inside ? ToInt32(s + k[i]) : 0</c>, a sum <see cref="IrIntegralFloats"/>
/// computes with integers.
/// </summary>
internal sealed class CppMissingWords {

  /// <summary>An operand of a tree, in the order they run: the condition an element is there under and the element, or any other operand.</summary>
  private sealed record Part(IrExpr? Condition, IrExpr Value);

  private readonly Dictionary<string, IrFunction> _functions;

  /// <summary>Whether a function always returns and does nothing else, by its name; <see langword="false"/> of one being looked at.</summary>
  private readonly Dictionary<string, bool> _total = new(StringComparer.Ordinal);

  private CppMissingWords(Dictionary<string, IrFunction> functions) => this._functions = functions;

  /// <summary>The rewriting for the expressions of a module, whose functions they call.</summary>
  /// <param name="module">The module.</param>
  public static CppMissingWords Of(IrModule module) => new(module.Functions.ToDictionary(function => function.Name, StringComparer.Ordinal));

  /// <summary>A conversion to a word with the test for a missing element in front of it; <see langword="null"/> for any other expression and where the test has to stay.</summary>
  /// <param name="expression">An expression.</param>
  public IrExpr? Rewrite(IrExpr expression) {
    // ToInt32(...) >>> 0 is the other word of the same number, and so is each side of the choice.
    if (expression is IrConvert { Type.Kind: IrTypeKind.U32, Contract: IrConversion.Wrap, Operand: IrConditional { WhenTrue: IrIntrinsic { Op: IrIntrinsicOp.ToInt32 } signed, WhenFalse: IrConst { Value: 0 } none } choice })
      return choice with { WhenTrue = new IrIntrinsic(IrIntrinsicOp.ToUint32, IrType.U32, signed.Arguments) { Origins = signed.Origins }, WhenFalse = new IrConst(IrType.U32, none.Value) };

    if (expression is not IrIntrinsic { Op: IrIntrinsicOp.ToInt32 or IrIntrinsicOp.ToUint32, Arguments: [{ Type.Kind: IrTypeKind.F64 } number] })
      return null;

    var parts = new List<Part>();
    var present = Present(number, parts);
    var conditions = parts.Select(part => part.Condition).OfType<IrExpr>().ToList();
    if (conditions.Count == 0 || !this.Moves(parts, conditions[0]))
      return null;

    return new IrConditional(conditions.Aggregate((all, next) => new IrBinary(IrBinaryOp.LogicalAnd, all, next)), IrTree.With(expression, [present]), new IrConst(expression.Type, 0)) { Origins = expression.Origins };
  }

  /// <summary>A tree with every element that may be missing taken for there.</summary>
  private static IrExpr Present(IrExpr tree, List<Part> parts) {
    switch (tree) {
      case IrConditional { WhenFalse: IrConst { Type.Kind: IrTypeKind.F64 } other } choice when double.IsNaN(BitConverter.Int64BitsToDouble(other.Value)):
        parts.Add(new(choice.Condition, choice.WhenTrue));
        return choice.WhenTrue;
      // What a NaN goes through.
      case IrBinary { Type.Kind: IrTypeKind.F64, Op: IrBinaryOp.Add or IrBinaryOp.Subtract or IrBinaryOp.Multiply or IrBinaryOp.Divide or IrBinaryOp.Remainder }:
      case IrUnary { Type.Kind: IrTypeKind.F64, Op: IrUnaryOp.Negate }:
      case IrIntrinsic { Type.Kind: IrTypeKind.F64, Op: IrIntrinsicOp.Floor or IrIntrinsicOp.Truncate }:
        return IrTree.With(tree, [.. IrTree.Operands(tree).Select(operand => Present(operand, parts))]);
      default:
        parts.Add(new(null, tree));
        return tree;
    }
  }

  /// <summary>
  /// Whether the conditions may run in front of all else, and all else only where they hold. What runs no more where an
  /// element is missing must neither trap nor do anything: of several elements each has to be inside, a single one runs as
  /// before. The first condition always runs.
  /// </summary>
  private bool Moves(IReadOnlyList<Part> parts, IrExpr first) {
    if (!IrTree.Nodes(first).All(node => node is IrBind || this.IsRead(node)))
      return false;

    var written = IrTree.Nodes(first).OfType<IrBind>().Select(bind => bind.Local).ToHashSet();
    var isAlone = parts.Count(part => part.Condition is not null) == 1;
    var behind = false;
    foreach (var part in parts) {
      if (part.Condition is not { } condition) {
        if (!this.IsTotal(part.Value) || (!behind && IrTree.Nodes(part.Value).Any(node => node is IrLocalRef read && written.Contains(read.Local))))
          return false;
      } else if ((behind && !this.IsTotalBehind(first, condition)) || (!isAlone && !this.IsInside(part.Value, condition))) {
        return false;
      } else {
        behind = true;
      }
    }

    return true;
  }

  /// <summary>Whether a condition does nothing and never traps, the lengths a condition in front of it asked for among it.</summary>
  private bool IsTotalBehind(IrExpr before, IrExpr condition) {
    var measured = IrTree.Nodes(before).Where(node => Measured(node) is not null).ToList();
    return this.IsTotal(condition, node => measured.Exists(length => IrShape.Same(length, node)));
  }

  /// <summary>Whether an expression has a value whatever its operands are, and does nothing.</summary>
  private bool IsTotal(IrExpr expression, Func<IrExpr, bool>? known = null)
    => known?.Invoke(expression) == true
      || ((expression is IrConvert { Contract: IrConversion.Saturate } || (expression is IrCall call && this.IsTotal(call.Function)) || (IrPurity.IsSideEffectFreeNode(expression) && IrPurity.IsTrapFreeNode(expression)))
        && IrTree.Operands(expression).All(operand => this.IsTotal(operand, known)));

  /// <summary>
  /// Whether a function always returns and does nothing else, <c>function And32(a, b) { return (a &amp; b) &gt;&gt;&gt; 0; }</c>:
  /// it writes its own variables, has no loop and calls such functions only.
  /// </summary>
  private bool IsTotal(string name) {
    if (this._total.TryGetValue(name, out var known) || !this._functions.TryGetValue(name, out var function))
      return known;

    // A function that calls itself meets this.
    this._total[name] = false;
    return this._total[name] = function.Parameters.All(parameter => !parameter.IsReference) && Runs(function.Body);

    bool Runs(IrBlock block) => block.Statements.All(statement => statement is IrBlock or IrDeclare or IrAssign or IrIf or IrReturn
      && IrTree.Expressions(statement).All(expression => this.IsTotal(expression)) && IrTree.Blocks(statement).Concat(statement is IrBlock inner ? [inner] : []).All(Runs));
  }

  /// <summary>Whether a node reads or computes and writes nothing; it may trap.</summary>
  private bool IsRead(IrExpr node) => node switch {
    IrConst or IrConstRef or IrLocalRef or IrGlobalRef or IrArrayLength or IrConvert or IrBinary or IrUnary or IrFieldLoad or IrArrayLoad => true,
    IrIntrinsic { Op: IrIntrinsicOp.StrLength or IrIntrinsicOp.ViewLength or IrIntrinsicOp.StrCodeUnitAt } => true,
    IrCall call => this.IsTotal(call.Function),
    _ => false
  };

  /// <summary>The array, the view or the string an expression is the length of; <see langword="null"/> for any other expression.</summary>
  private static IrExpr? Measured(IrExpr expression) => expression switch {
    IrArrayLength { Array: var array } => array,
    IrIntrinsic { Op: IrIntrinsicOp.StrLength or IrIntrinsicOp.ViewLength, Arguments: [var text] } => text,
    _ => null
  };

  /// <summary>Whether an element is read at the index its condition finds inside, and nothing else is done.</summary>
  private bool IsInside(IrExpr element, IrExpr condition) {
    while (element is IrConvert { Type.Kind: IrTypeKind.F64 } conversion)
      element = conversion.Operand;

    return element switch {
      IrArrayLoad load => this.Tests(condition, load.Array, load.Index),
      IrIntrinsic { Op: IrIntrinsicOp.StrCodeUnitAt, Arguments: [var text, var index] } => this.Tests(condition, text, index),
      _ => false
    };
  }

  /// <summary>
  /// Whether a condition holds only where an index is inside: <c>u32(length) &gt; u32(index)</c>, or
  /// <c>index &gt;= 0 &amp;&amp; index &lt; length</c>. The array and the index are read again behind the condition, from the
  /// variables it holds them in.
  /// </summary>
  private bool Tests(IrExpr condition, IrExpr array, IrExpr index) {
    // A read of volatile memory is an event of its own, which has to stay.
    if (!IrTree.Nodes(array).Concat(IrTree.Nodes(index)).All(node => !node.Type.IsVolatile && this.IsRead(node)))
      return false;

    var comparisons = Conjuncts(condition).OfType<IrBinary>().ToList();
    var isNotNegative = comparisons.Any(comparison => comparison.Op == IrBinaryOp.GreaterOrEqual && comparison.Right is IrConst { Value: 0 } && IrShape.Same(Read(comparison.Left), index));
    return comparisons.Any(comparison => comparison.Op switch {
      IrBinaryOp.Greater => IsBelow(comparison.Right, comparison.Left),
      IrBinaryOp.Less => IsBelow(comparison.Left, comparison.Right),
      _ => false
    });

    bool IsBelow(IrExpr tested, IrExpr length) {
      var unsigned = length.Type == IrType.U32;
      return (unsigned || isNotNegative) && Measured(unsigned ? Whole(length) : length) is { } measured && IrShape.Same(Read(measured), array)
        && (IrShape.Same(Read(tested), index) || (unsigned && IrShape.Same(Read(Whole(tested)), index)));
    }

    // An i32 as the u32 of its bits: a negative one is above every length.
    static IrExpr Whole(IrExpr value) => value is IrConvert { Operand: { } operand } conversion && conversion.Type == IrType.U32 && operand.Type == IrType.I32 ? operand : value;
  }

  private static IEnumerable<IrExpr> Conjuncts(IrExpr condition)
    => condition is IrBinary { Op: IrBinaryOp.LogicalAnd } both ? Conjuncts(both.Left).Concat(Conjuncts(both.Right)) : [condition];

  /// <summary>An expression as it is read again: a variable for what is held in it.</summary>
  private static IrExpr Read(IrExpr expression)
    => expression is IrBind bind ? new IrLocalRef(bind.Local) : IrTree.Operands(expression) is { Count: > 0 } operands ? IrTree.With(expression, [.. operands.Select(Read)]) : expression;

}
