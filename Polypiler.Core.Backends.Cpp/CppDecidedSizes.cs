using System;
using System.Collections.Generic;
using System.Linq;
using Polypiler.Core.IR;

namespace Polypiler.Core.Backends.Cpp;

/// <summary>
/// The tests of an index against the length of an array, a list or a text that something ahead of them answers, a part of O0015:
/// JavaScript ignores a write behind the end of a typed array and reads <c>undefined</c> there, so a frontend gives
/// <c>if (i &lt; a.Length) a[i] = v</c> and <c>i &lt; a.Length ? a[i] : 0</c>, also where <c>a</c> was just made with more elements
/// than <c>i</c> can get to. What the walk of <see cref="CppListStores"/> knows of an element answers the test as well. <c>i &gt;= 0</c>, which it gives for a text besides, is answered by the range of <c>i</c> (#4863).
/// </summary>
internal sealed class CppDecidedSizes : CppMapper {

  private readonly CppKnownIndices _known;
  private readonly CppProvenRanges _ranges;

  /// <summary>The variables a frontend named for one value that is read once, and those a call may write.</summary>
  private HashSet<IrLocal> _once = [];
  private HashSet<IrLocal> _shared = [];

  /// <summary>The variables whose value stands in a store now.</summary>
  private readonly HashSet<IrLocal> _gone = [];

  private CppDecidedSizes(IrModule module) => (this._known, this._ranges) = (CppListStores.Known(module), new(module));

  /// <summary>The module with a constant in the place of each such test.</summary>
  /// <param name="module">The module.</param>
  /// <returns>The module rebuilt, or itself where nothing is answered.</returns>
  public static IrModule Run(IrModule module)
    => module.Functions.Any(function => IrTree.Nodes(function.Body).Any(node => TestOf(node) is not null || SignOf(node) is not null)) ? new CppDecidedSizes(module).Rewritten(module) : module;

  private IrModule Rewritten(IrModule module) {
    var functions = module.Functions.Select(function => IrTree.Nodes(function.Body).Any(node => this.AnswerOf(node) is not null) ? this.Rewritten(function) : function).ToList();
    return functions.SequenceEqual(module.Functions, ReferenceEqualityComparer.Instance) ? module : CppDecidedConditions.Decide(module with { Functions = functions });
  }

  private IrFunction Rewritten(IrFunction function) {
    var nodes = IrTree.Nodes(function.Body).ToList();
    this._shared = [.. nodes.OfType<IrLambda>().SelectMany(lambda => lambda.Captures), .. IrReferences.Bound(function)];
    var given = CppLookingParameters.Given(function.Body).CountBy(local => local).ToDictionary();
    this._once = [.. nodes.OfType<IrLocalRef>().CountBy(read => read.Local).Where(read => read.Value == 1 && IsTemporary(read.Key) && given.GetValueOrDefault(read.Key) == 1).Select(read => read.Key).Except(this._shared)];
    this._gone.Clear();
    var body = this.Block(function.Body);
    return function with { Locals = [.. function.Locals.Where(local => !this._gone.Contains(local))], Body = body };
  }

  /// <summary>Whether the JavaScript frontend named a variable, <c>$t4</c>; a name of the source is kept.</summary>
  private static bool IsTemporary(IrLocal local) => local.Name is ['$', 't', >= '0' and <= '9', ..];

  /// <summary>
  /// A block whose stores have the values in their places that a frontend named for the test and the store. C++ evaluates the
  /// value of an assignment first, as the variable did.
  /// </summary>
  protected override IrBlock Block(IrBlock block) {
    var into = new List<IrStmt>();
    foreach (var statement in block.Statements)
      if (into.LastOrDefault() is IrDeclare { Initializer: { } value } declaration && statement is IrIf { Else: null, Then.Statements: [IrStore { Value: IrLocalRef { Local: var named } } store] } tested
        && named == declaration.Local && this._once.Contains(named) && this.IsMoved(tested.Condition, store, value)) {
        into[^1] = store with { Value = value, Origins = statement.Origins };
        this._gone.Add(named);
      } else
        into.Add(this.Statement(statement));
    return new(into) { Origins = block.Origins };
  }

  /// <summary>
  /// Whether a value may stand in a store whose test holds: nothing in it writes what the store names, and no element it reads
  /// is what shows the index to be inside, as C++ leaves open which one of an assignment is looked up first.
  /// </summary>
  private bool IsMoved(IrExpr condition, IrStore store, IrExpr value) => this.Holds(condition) && this.IsFixed(store.Array) && this.IsFixed(store.Index)
    && !IrTree.Nodes(value).Any(node => node is IrBind or IrStep or IrBlockValue)
    && (IrTree.Nodes(condition).All(node => TestOf(node) is not var (index, length, _) || this._known.IsMade(length, index, this._ranges)) || !IrTree.Nodes(value).Any(node => node is IrArrayLoad));

  /// <summary>Whether a condition is a test that holds, or several of them.</summary>
  private bool Holds(IrExpr condition) => condition is IrBinary { Op: IrBinaryOp.LogicalAnd } both ? this.Holds(both.Left) && this.Holds(both.Right) : this.AnswerOf(condition) is true;

  /// <summary>Whether nothing but a statement of the function changes an expression, and evaluating it does nothing.</summary>
  private bool IsFixed(IrExpr expression) => IrTree.Nodes(expression).All(node
    => node is IrConst or IrConstRef or IrConvert or IrUnary or IrBinary { Op: not (IrBinaryOp.Divide or IrBinaryOp.Remainder) } || (node is IrLocalRef { Local: var local } && !this._shared.Contains(local)));

  /// <summary>
  /// The index and the length a comparison compares, and its answer where the index is from 0 on and below the length;
  /// <see langword="null"/> for any other expression.
  /// </summary>
  /// <param name="node">The expression.</param>
  public static (IrExpr Index, IrExpr Length, bool Answer)? TestOf(IrExpr node) => node is not IrBinary { Left: { Type.IsInteger: true } left, Right: var right, Op: var op } ? null : op switch {
    IrBinaryOp.Less when IsLength(right) => (left, right, true),
    IrBinaryOp.GreaterOrEqual when IsLength(right) => (left, right, false),
    IrBinaryOp.Greater when IsLength(left) => (right, left, true),
    IrBinaryOp.LessOrEqual when IsLength(left) => (right, left, false),
    _ => null
  };

  /// <summary>The index a comparison compares with zero, and its answer where that is from 0 on; <see langword="null"/> for any other expression.</summary>
  /// <param name="node">The expression.</param>
  public static (IrExpr Index, bool Answer)? SignOf(IrExpr node) => node is IrBinary { Op: IrBinaryOp.GreaterOrEqual or IrBinaryOp.Less, Left: { Type.IsInteger: true } index, Right: IrConst { Value: 0 } } test
    ? (index, test.Op == IrBinaryOp.GreaterOrEqual) : null;

  private static bool IsLength(IrExpr value) => value switch {
    IrConvert { Operand: var operand } => IsLength(operand),
    IrArrayLength or IrCollection { Op: IrCollectionOp.ListCount } or IrIntrinsic { Op: IrIntrinsicOp.StrLength } => true,
    _ => false
  };

  /// <summary>The answer of a test, or <see langword="null"/> where it depends on the values or the expression is none.</summary>
  private bool? AnswerOf(IrExpr expression)
    => TestOf(expression) is var (index, length, answer) ? IrPurity.IsPure(index) && this._known.IsInside(length, index, this._ranges) ? answer : null
      : SignOf(expression) is var (signed, isFrom0) ? IrPurity.IsPure(signed) && this._ranges.IsInside(signed, 1L << 31) ? isFrom0 : null
      : expression is IrBinary { Op: IrBinaryOp.Equal } equal && (this.IsSame(equal.Left, equal.Right) || this.IsSame(equal.Right, equal.Left)) ? true : null;

  /// <summary>Whether a number is one of 64 bits that was cut to 32 and loses nothing by it: <c>(int)(i - 1L) == i - 1L</c>, the test of an index that is computed.</summary>
  private bool IsSame(IrExpr cut, IrExpr number) => CppWideRanges.Leaf(cut) is IrConvert { Operand: var whole } conversion && whole == number && this._ranges.Fits(conversion) && IrPurity.IsPure(number);

  protected override IrExpr Value(IrExpr expression) => this.AnswerOf(expression) is { } answer ? new IrConst(IrType.Bool, answer ? 1 : 0) : this.Inside(expression);

}
