using System;
using System.Collections.Generic;
using System.Linq;
using System.Numerics;
using Polypiler.Core.Analysis.Dataflow;
using Polypiler.Core.Analysis.Manager;
using Polypiler.Core.Analysis.Range;
using Polypiler.Core.IR;

namespace Polypiler.Core.Analysis.Relational;

/// <summary>
/// Path-sensitive relational bounds between the integer variables of a function (#349): difference
/// constraints <c>x − y ≤ c</c> valid at a point, collected on the way from the body to it. Their sources:
/// <list type="bullet">
/// <item>the condition of an <see cref="IrIf"/> on the edge into the branch the point lies in, of a
/// <see cref="IrWhile"/> or <see cref="IrFor"/> into its body, the negated condition after a loop no
/// <c>break</c> leaves and after an <c>if</c> whose other branch cannot complete - each comparison
/// <c>&lt;</c>, <c>&lt;=</c>, <c>&gt;</c>, <c>&gt;=</c>, <c>==</c> in the view of its operands' signedness;</item>
/// <item>a definition <c>j = i ± c</c> with a constant <c>c</c> the range analysis proves free of wrapping,
/// <c>j = (wider) i</c> - an equality in the view of <c>i</c>'s signedness - and any other definition
/// <c>j = e</c> that does not read <c>j</c>, an equality with <c>e</c> taken whole.</item>
/// </list>
/// A value is read in a view as an atom plus a constant: a variable; a reinterpretation at the same width;
/// a zero extension, in the unsigned view; a sign extension, in the signed view; an atom plus or minus a
/// constant where the range analysis proves the operation free of wrapping or it is checked; and any other
/// expression of variables, constants and operators taken whole. Constraints relate atoms of one view: a
/// signed guard says nothing about an unsigned comparison of the same variables. A constraint dies where a
/// variable it reads may be written between its source and the point: by a statement in front of the
/// point, anywhere in a loop or other statement the point lies in, or behind the walk's back (a captured
/// variable, one whose address is taken). The constraints combine through at most two intermediate values
/// (<see cref="ConstraintClosure"/>); constraints that contradict each other decide nothing.
/// The guard-to-counter bounds follow PB-Compiler's O0157 (see <c>THIRD-PARTY-NOTICE.PB-Compiler.txt</c>).
/// </summary>
public sealed class RelationalAnalysis : IFactProvider<RelationalFact>, IComparisonDecider {

  private static readonly IReadOnlySet<IrLocal> _none = new HashSet<IrLocal>();

  private readonly Dictionary<IrBlock, (IrBlock? Parent, int Index, IrStmt? Owner)> _places = new(ReferenceEqualityComparer.Instance);
  private readonly Dictionary<ProgramPoint, ConstraintClosure> _closures = [];
  private readonly HashSet<IrLocal> _escaping = [];
  private readonly RangeAnalysis _ranges;
  private long _budget;

  /// <summary>The analysis as the analysis manager (#90) computes and caches it.</summary>
  public static AnalysisKey<IFactProvider<RelationalFact>> Key { get; } = new("relational", static (function, _) => new RelationalAnalysis(function));

  /// <summary>Prepares the analysis of a function; each point is collected on its first query.</summary>
  /// <param name="function">The function.</param>
  /// <param name="budget">The most statements the collection may look at, over every query.</param>
  /// <exception cref="ArgumentNullException"><paramref name="function"/> is <see langword="null"/>.</exception>
  public RelationalAnalysis(IrFunction function, long budget = Constant.ConstantAnalysis.DefaultBudget) {
    ArgumentNullException.ThrowIfNull(function);
    this.Function = function;
    this.Layout = new FunctionLayout(function);
    this._budget = budget;
    this._ranges = new RangeAnalysis(function, budget);
    this.Place(function.Body, null, -1, null);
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

  /// <summary>The constraints valid at a point and their closure.</summary>
  /// <param name="point">The point.</param>
  /// <returns>The closure.</returns>
  /// <exception cref="ArgumentException">The point is not in the function.</exception>
  /// <exception cref="FactBudgetException">The collection ran out of its budget.</exception>
  public ConstraintClosure ConstraintsAt(ProgramPoint point) {
    if (point.Block is null || !this._places.ContainsKey(point.Block))
      throw new ArgumentException($"The point is not in a block of '{this.Function.Name}'.", nameof(point));

    if (!this._closures.TryGetValue(point, out var closure))
      this._closures[point] = closure = this.Collect(point);

    return closure;
  }

  /// <summary>The largest difference <c>x − y</c> in a view at a point.</summary>
  /// <param name="x">The value bounded: a variable, a conversion of one, or one plus or minus a constant.</param>
  /// <param name="y">The variable, or a conversion of one.</param>
  /// <param name="view">How both are read.</param>
  /// <param name="point">The point.</param>
  /// <returns>The bound; <see langword="null"/> when none is derivable.</returns>
  public BigInteger? MaxDifference(IrExpr x, IrExpr y, Signedness view, ProgramPoint point) {
    this.Layout.Check(x, point);
    this.Layout.Check(y, point);
    var closure = this.ConstraintsAt(point);
    if (closure.IsContradictory || this.Atomize(x, view, point) is not { } left || this.Atomize(y, view, point) is not { } right || left.View != right.View)
      return null;

    return closure.Bound(left.Key, right.Key, left.View) is { } bound ? bound + left.Offset - right.Offset : null;
  }

  /// <inheritdoc/>
  public RelationalFact At(IrExpr value, ProgramPoint point) {
    this.Layout.Check(value, point);
    var closure = this.ConstraintsAt(point);
    if (!value.Type.IsInteger || this.Atomize(value, ViewOf(value.Type), point) is not { } atom)
      return RelationalFact.Unknown;

    if (closure.IsContradictory)
      return RelationalFact.Unreachable;

    return new([.. closure.From(atom.Key, atom.View).Select(bound => new DifferenceBound(value, bound.Y, bound.C + atom.Offset, atom.View))], false);
  }

  /// <inheritdoc/>
  public FactExplanation Explain(IrExpr value, ProgramPoint point) {
    this.Layout.Check(value, point);
    return new FactExplanation("relational", [], false);
  }

  /// <inheritdoc/>
  public Truth Decide(IrExpr comparison, ProgramPoint point) {
    this.Layout.Check(comparison, point);
    var closure = this.ConstraintsAt(point);
    return closure.IsContradictory ? Truth.Unknown : this.Test(comparison, point, closure);
  }

  private Truth Test(IrExpr condition, ProgramPoint point, ConstraintClosure closure) {
    switch (condition) {
      case IrUnary { Op: IrUnaryOp.LogicalNot } negation:
        return Negated(this.Test(negation.Operand, point, closure));
      case IrBinary { Op: IrBinaryOp.LogicalAnd or IrBinaryOp.LogicalOr } logical:
        var (left, right) = (this.Test(logical.Left, point, closure), this.Test(logical.Right, point, closure));
        var absorbing = logical.Op == IrBinaryOp.LogicalAnd ? Truth.False : Truth.True;
        return left == absorbing || right == absorbing ? absorbing
          : left != Truth.Unknown && right != Truth.Unknown ? Negated(absorbing)
          : Truth.Unknown;
      case IrBinary { Op: >= IrBinaryOp.Equal and <= IrBinaryOp.GreaterOrEqual } comparison when comparison.Left.Type.IsInteger:
        var view = ViewOf(comparison.Left.Type);
        if (this.Atomize(comparison.Left, view, point) is not { } x || this.Atomize(comparison.Right, view, point) is not { } y || x.View != y.View)
          return Truth.Unknown;

        // value(left) − value(right) = (x − y) + (ox − oy): above bounds it from above, below from below.
        var offset = x.Offset - y.Offset;
        var above = closure.Bound(x.Key, y.Key, x.View) + offset;
        var below = offset - closure.Bound(y.Key, x.Key, x.View);
        return Compare(comparison.Op, above, below);
      default:
        return Truth.Unknown;
    }
  }

  /// <summary>A comparison of <c>a</c> with <c>b</c> where <c>a − b</c> lies in <c>[below, above]</c>, either side possibly unbounded.</summary>
  private static Truth Compare(IrBinaryOp op, BigInteger? above, BigInteger? below) {
    var truth = op switch {
      IrBinaryOp.Less => above <= -1 ? Truth.True : below >= 0 ? Truth.False : Truth.Unknown,
      IrBinaryOp.LessOrEqual => above <= 0 ? Truth.True : below >= 1 ? Truth.False : Truth.Unknown,
      IrBinaryOp.Greater => below >= 1 ? Truth.True : above <= 0 ? Truth.False : Truth.Unknown,
      IrBinaryOp.GreaterOrEqual => below >= 0 ? Truth.True : above <= -1 ? Truth.False : Truth.Unknown,
      _ => above == 0 && below == 0 ? Truth.True : above <= -1 || below >= 1 ? Truth.False : Truth.Unknown
    };
    return op == IrBinaryOp.NotEqual ? Negated(truth) : truth;
  }

  private static Truth Negated(Truth truth) => truth switch { Truth.True => Truth.False, Truth.False => Truth.True, _ => Truth.Unknown };

  private static Signedness ViewOf(IrType type) => type.IsSigned ? Signedness.Signed : Signedness.Unsigned;

  /// <summary>A value's bits read in a view as an atom plus a constant; <see langword="null"/> for a value that is no atom (a call, a write, an escaping variable, not an integer).</summary>
  private Atom? Atomize(IrExpr value, Signedness view, ProgramPoint? point) {
    if (!value.Type.IsInteger)
      return null;

    switch (value) {
      case IrLocalRef reference:
        return this._escaping.Contains(reference.Local) ? null : new Atom(value, BigInteger.Zero, view);
      case IrConvert { Operand: var inner } conversion when inner.Type.IsInteger && conversion.Type.Bits == inner.Type.Bits:
        return this.Atomize(inner, view, point);
      case IrConvert { Operand: var inner } conversion when inner.Type.IsInteger && conversion.Type.Bits > inner.Type.Bits && !inner.Type.IsSigned:
        return this.Atomize(inner, Signedness.Unsigned, point);
      case IrConvert { Operand: var inner } conversion when inner.Type.IsInteger && conversion.Type.Bits > inner.Type.Bits && view == Signedness.Signed:
        return this.Atomize(inner, Signedness.Signed, point);
      case IrBinary { Op: IrBinaryOp.Add or IrBinaryOp.Subtract or IrBinaryOp.AddChecked or IrBinaryOp.SubtractChecked, Right: IrConst constant } binary
        when ViewOf(binary.Type) == view && this.Atomize(binary.Left, view, point) is { } atom:
        var number = (BigInteger)IrOperators.Number(binary.Type, constant.Value);
        var c = binary.Op is IrBinaryOp.Add or IrBinaryOp.AddChecked ? number : -number;
        if (IrOperators.Traps(binary.Op) || this.CannotWrap(binary.Left, c, binary.Type, point))
          return atom with { Offset = atom.Offset + c };

        return this.Whole(value, view);
      default:
        return this.Whole(value, view);
    }
  }

  /// <summary>An expression of variables, constants and operators taken whole as an atom.</summary>
  private Atom? Whole(IrExpr value, Signedness view) {
    foreach (var node in IrTree.Nodes(value))
      if (node is not (IrConst or IrLocalRef or IrBinary or IrUnary or IrConvert) || node is IrLocalRef reference && this._escaping.Contains(reference.Local))
        return null;

    return new Atom(value, BigInteger.Zero, view);
  }

  /// <summary>Whether <c>value + c</c> stays inside its type, by the range of the value at the point.</summary>
  private bool CannotWrap(IrExpr value, BigInteger c, IrType type, ProgramPoint? point) {
    if (point is not { } at)
      return false;

    var range = this._ranges.RangeAt(value, at);
    return !range.IsEmpty && (BigInteger)range.Min + c >= (BigInteger)IrOperators.Minimum(type) && (BigInteger)range.Max + c <= (BigInteger)IrOperators.Maximum(type);
  }

  /// <summary>Collects the constraints valid at a point: down the blocks from the body, what each statement in front of the way produces and what each statement on the way guards.</summary>
  private ConstraintClosure Collect(ProgramPoint point) {
    var levels = new List<(IrBlock Block, int Index)>();
    for (var (block, index) = (point.Block, point.Index); ;) {
      levels.Add((block, index));
      var place = this._places[block];
      if (place.Parent is null)
        break;

      (block, index) = (place.Parent, place.Index);
    }

    levels.Reverse();
    var live = new List<Constraint>();
    for (var level = 0; level < levels.Count; ++level) {
      var (block, index) = levels[level];
      for (var before = 0; before < index; ++before) {
        if (--this._budget < 0)
          throw new FactBudgetException("relational", this.Function.Name);

        var statement = block.Statements[before];
        var written = TreeDataflow<ValueRange>.Assigned(statement).ToHashSet();
        Kill(live, written);
        this.Produce(live, statement, block, before, written);
      }

      if (level + 1 < levels.Count && this._places[levels[level + 1].Block].Owner is { } owner)
        this.Enter(live, owner, levels[level + 1].Block);
    }

    var closure = new ConstraintClosure();
    foreach (var constraint in live)
      closure.Add(constraint.X, constraint.Y, constraint.C, constraint.View);

    return closure;
  }

  /// <summary>The constraints a statement on the way to the point adds for the block the way enters.</summary>
  private void Enter(List<Constraint> live, IrStmt owner, IrBlock child) {
    switch (owner) {
      case IrIf conditional:
        Kill(live, TreeDataflow<ValueRange>.Writes(conditional.Condition).ToHashSet());
        this.Guard(live, conditional.Condition, ReferenceEquals(child, conditional.Then), ProgramPoint.Entry(child), _none);
        break;
      case IrWhile loop:
        Kill(live, TreeDataflow<ValueRange>.Assigned(loop).ToHashSet());
        this.Guard(live, loop.Condition, true, ProgramPoint.Entry(child), _none);
        break;
      case IrFor loop:
        Kill(live, TreeDataflow<ValueRange>.Assigned(loop).ToHashSet());
        if (ReferenceEquals(child, loop.Body))
          this.Guard(live, loop.Condition, true, ProgramPoint.Entry(child), _none);

        break;
      default:
        Kill(live, TreeDataflow<ValueRange>.Assigned(owner).ToHashSet());
        break;
    }
  }

  /// <summary>The constraints a statement in front of the point leaves behind: a definition's equality, the negated condition after a loop no break leaves, the condition after an <c>if</c> whose other branch cannot complete.</summary>
  private void Produce(List<Constraint> live, IrStmt statement, IrBlock block, int index, HashSet<IrLocal> written) {
    var after = new ProgramPoint(block, index + 1);
    switch (statement) {
      case IrDeclare { Initializer: { } value } declare:
        this.Define(live, declare.Local, value, new ProgramPoint(block, index));
        break;
      case IrAssign assign:
        this.Define(live, assign.Local, assign.Value, new ProgramPoint(block, index));
        break;
      case IrIf conditional when Abrupt(conditional.Then) && (conditional.Else is null || !Abrupt(conditional.Else)):
        this.Guard(live, conditional.Condition, false, after, written);
        break;
      case IrIf { Else: { } otherwise } conditional when Abrupt(otherwise) && !Abrupt(conditional.Then):
        this.Guard(live, conditional.Condition, true, after, written);
        break;
      case IrWhile loop when !Breaks(loop.Body):
        this.Guard(live, loop.Condition, false, after, _none);
        break;
      case IrFor loop when !Breaks(loop.Body):
        this.Guard(live, loop.Condition, false, after, _none);
        break;
      case IrDoWhile loop when !Breaks(loop.Body):
        this.Guard(live, loop.Condition, false, after, _none);
        break;
    }
  }

  /// <summary><c>j = value</c>: <c>j</c> equals the value's atom plus its offset, in the view of <c>j</c>'s signedness.</summary>
  private void Define(List<Constraint> live, IrLocal local, IrExpr value, ProgramPoint point) {
    if (!local.Type.IsInteger || this._escaping.Contains(local) || TreeDataflow<ValueRange>.Writes(value).Count > 0
      || IrTree.Nodes(value).OfType<IrLocalRef>().Any(reference => reference.Local == local))
      return;

    var view = ViewOf(local.Type);
    if (this.Atomize(value, view, point) is not { } atom || atom.View != view)
      return;

    var self = new IrLocalRef(local);
    Add(live, self, atom.Key, atom.Offset, view);
    Add(live, atom.Key, self, -atom.Offset, view);
  }

  /// <summary>The constraints of a condition with an outcome: its comparisons, through <c>!</c>, <c>&amp;&amp;</c> and <c>||</c>; none that read a variable of <paramref name="forbidden"/>.</summary>
  private void Guard(List<Constraint> live, IrExpr condition, bool outcome, ProgramPoint point, IReadOnlySet<IrLocal> forbidden) {
    if (TreeDataflow<ValueRange>.Writes(condition).Count > 0)
      return;

    switch (condition) {
      case IrUnary { Op: IrUnaryOp.LogicalNot } negation:
        this.Guard(live, negation.Operand, !outcome, point, forbidden);
        break;
      case IrBinary { Op: IrBinaryOp.LogicalAnd } when outcome:
      case IrBinary { Op: IrBinaryOp.LogicalOr } when !outcome:
        var logical = (IrBinary)condition;
        this.Guard(live, logical.Left, outcome, point, forbidden);
        this.Guard(live, logical.Right, outcome, point, forbidden);
        break;
      case IrBinary { Op: >= IrBinaryOp.Equal and <= IrBinaryOp.GreaterOrEqual } comparison when comparison.Left.Type.IsInteger:
        var op = outcome ? comparison.Op : Negated(comparison.Op);
        var view = ViewOf(comparison.Left.Type);
        if (op == IrBinaryOp.NotEqual || this.Atomize(comparison.Left, view, point) is not { } x || this.Atomize(comparison.Right, view, point) is not { } y
          || x.View != y.View || x.Key.Equals(y.Key) || Reads(x.Key).Concat(Reads(y.Key)).Any(forbidden.Contains))
          return;

        // value(left) = x + ox, value(right) = y + oy.
        var (ox, oy) = (x.Offset, y.Offset);
        switch (op) {
          case IrBinaryOp.Less:
            Add(live, x.Key, y.Key, -1 - ox + oy, x.View);
            break;
          case IrBinaryOp.LessOrEqual:
            Add(live, x.Key, y.Key, oy - ox, x.View);
            break;
          case IrBinaryOp.Greater:
            Add(live, y.Key, x.Key, -1 - oy + ox, x.View);
            break;
          case IrBinaryOp.GreaterOrEqual:
            Add(live, y.Key, x.Key, ox - oy, x.View);
            break;
          default:
            Add(live, x.Key, y.Key, oy - ox, x.View);
            Add(live, y.Key, x.Key, ox - oy, x.View);
            break;
        }

        break;
    }
  }

  private static IrBinaryOp Negated(IrBinaryOp op) => op switch {
    IrBinaryOp.Less => IrBinaryOp.GreaterOrEqual,
    IrBinaryOp.LessOrEqual => IrBinaryOp.Greater,
    IrBinaryOp.Greater => IrBinaryOp.LessOrEqual,
    IrBinaryOp.GreaterOrEqual => IrBinaryOp.Less,
    IrBinaryOp.Equal => IrBinaryOp.NotEqual,
    _ => IrBinaryOp.Equal
  };

  private static void Add(List<Constraint> live, IrExpr x, IrExpr y, BigInteger c, Signedness view) => live.Add(new Constraint(x, y, c, view, Reads(x).Concat(Reads(y)).ToHashSet()));

  private static IEnumerable<IrLocal> Reads(IrExpr value) => IrTree.Nodes(value).OfType<IrLocalRef>().Select(reference => reference.Local);

  private static void Kill(List<Constraint> live, IReadOnlySet<IrLocal> written) {
    if (written.Count > 0)
      live.RemoveAll(constraint => constraint.Reads.Any(written.Contains));
  }

  /// <summary>Whether a block never completes normally: its last statement returns, throws, breaks or continues.</summary>
  private static bool Abrupt(IrBlock block) => block.Statements.Count > 0 && block.Statements[^1] switch {
    IrReturn or IrThrow or IrRethrow or IrBreak or IrContinue => true,
    IrBlock inner => Abrupt(inner),
    _ => false
  };

  /// <summary>Whether a loop body holds a <c>break</c> that leaves the loop: one not inside a nested loop or switch.</summary>
  private static bool Breaks(IrBlock body) => body.Statements.Any(statement => statement switch {
    IrBreak => true,
    IrWhile or IrDoWhile or IrFor or IrForEachCollection or IrForEachSequence or IrSwitch => false,
    _ => IrTree.Blocks(statement).Any(inner => ReferenceEquals(inner, statement) ? Breaks((IrBlock)statement) : Breaks(inner))
  });

  private void Place(IrBlock block, IrBlock? parent, int index, IrStmt? owner) {
    if (!this._places.TryAdd(block, (parent, index, owner)))
      return;

    for (var position = 0; position < block.Statements.Count; ++position) {
      var statement = block.Statements[position];
      foreach (var inner in IrTree.Blocks(statement))
        this.Place(inner, block, position, ReferenceEquals(inner, statement) ? null : statement);
    }
  }

  /// <summary>A value read in a view as an atom plus a constant.</summary>
  private sealed record Atom(IrExpr Key, BigInteger Offset, Signedness View);

  /// <summary>A constraint <c>x − y ≤ c</c> and the variables it reads.</summary>
  private sealed record Constraint(IrExpr X, IrExpr Y, BigInteger C, Signedness View, IReadOnlySet<IrLocal> Reads);

}

/// <summary>The relational domain on the fact facade.</summary>
public static class RelationalFacts {

  /// <summary>The difference bounds of a value at a point: <see cref="ValueFacts.Get{TFact}(IrExpr, ProgramPoint)"/> of <see cref="RelationalFact"/>.</summary>
  /// <param name="facts">The facade.</param>
  /// <param name="value">The value.</param>
  /// <param name="point">The point.</param>
  /// <returns>The fact; Unknown when no relational analysis is registered.</returns>
  public static RelationalFact RelationalAt(this ValueFacts facts, IrExpr value, ProgramPoint point) {
    ArgumentNullException.ThrowIfNull(facts);
    return facts.Get<RelationalFact>(value, point);
  }

  /// <summary>The largest difference <c>x − y</c> in a view at a point, from the bounds of <paramref name="x"/>.</summary>
  /// <param name="facts">The facade.</param>
  /// <param name="x">The value bounded.</param>
  /// <param name="y">The variable, or a conversion of one, it is bounded against.</param>
  /// <param name="view">How both are read.</param>
  /// <param name="point">The point.</param>
  /// <returns>The bound; <see langword="null"/> for Unknown.</returns>
  public static BigInteger? MaxDifference(this ValueFacts facts, IrExpr x, IrExpr y, Signedness view, ProgramPoint point) {
    ArgumentNullException.ThrowIfNull(facts);
    ArgumentNullException.ThrowIfNull(y);
    var fact = facts.RelationalAt(x, point);
    var key = y is IrConvert { Operand: IrLocalRef reference } conversion && conversion.Type.Bits == reference.Type.Bits ? reference : y;
    return fact.IsUnreachable ? null : fact.Bounds.Where(bound => bound.View == view && bound.Y.Equals(key)).Select(bound => (BigInteger?)bound.C).FirstOrDefault();
  }

  /// <summary>Whether <c>x predicate y</c> holds at a point: <see cref="ValueFacts.Decide"/> of the comparison.</summary>
  /// <param name="facts">The facade.</param>
  /// <param name="x">The left operand.</param>
  /// <param name="predicate">The comparison, <see cref="IrBinaryOp.Equal"/> to <see cref="IrBinaryOp.GreaterOrEqual"/>; its view is the signedness of the operands' type.</param>
  /// <param name="y">The right operand.</param>
  /// <param name="point">The point.</param>
  /// <returns>The answer.</returns>
  /// <exception cref="ArgumentOutOfRangeException"><paramref name="predicate"/> is no comparison.</exception>
  public static Truth Relation(this ValueFacts facts, IrExpr x, IrBinaryOp predicate, IrExpr y, ProgramPoint point) {
    ArgumentNullException.ThrowIfNull(facts);
    if (predicate is < IrBinaryOp.Equal or > IrBinaryOp.GreaterOrEqual)
      throw new ArgumentOutOfRangeException(nameof(predicate), predicate, "A relation is a comparison.");

    return facts.Decide(new IrBinary(predicate, x, y), point);
  }

}
