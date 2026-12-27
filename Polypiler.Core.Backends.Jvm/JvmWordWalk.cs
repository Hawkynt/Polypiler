using System;
using System.Collections.Generic;
using System.Collections.Immutable;
using System.Linq;
using Polypiler.Core.IR;
using State = System.Collections.Immutable.ImmutableDictionary<Polypiler.Core.IR.IrLocal, Polypiler.Core.Backends.Jvm.JvmWholeRange>;

namespace Polypiler.Core.Backends.Jvm;

/// <summary>
/// One walk over a function in the order it runs, which finds the whole numbers its variables and expressions have. A
/// condition narrows what it compares. A loop is followed pass by pass as long as each test has one outcome only, or it is
/// at an end after a few; any other one ends in a state that a further pass does not change. A field of an object in a
/// variable is known as a variable is, up to where something else may write a field of its name (#3607).
/// </summary>
/// <param name="facts">What is known of the module.</param>
/// <param name="function">The function; <see langword="null"/> for the initializer of a global.</param>
/// <param name="depth">How many calls deep the walk is; one that is deeper than 0 tells the facts nothing.</param>
internal sealed class JvmWordWalk(JvmWordFacts facts, IrFunction? function, int depth = 0) {

  /// <summary>The most passes of one loop that are followed; the test behind the last one is too.</summary>
  private const int Passes = 256;

  /// <summary>
  /// The most passes of a loop that are followed though each may be the last, as that over the bytes of a seed, of which
  /// there are eight at most (#3592): it takes nine to see that the ninth never runs. A longer loop than one over a
  /// block of 16 bytes ends in a fixed point, and so does one that writes no variable of an arbitrary-precision integer.
  /// </summary>
  private const int OpenPasses = 17;

  /// <summary>The most passes of all loops of one walk that are followed: of 80 rounds with 8 bytes each it takes 720.</summary>
  private const int AllPasses = 1024;

  /// <summary>What <c>break</c> and <c>continue</c> bring out of a loop or a switch, or what a <c>finally</c> they pass writes.</summary>
  private sealed class Frame {

    public bool IsLoop { get; init; }

    public IReadOnlyCollection<IrLocal>? Finally { get; init; }

    public State? Broken { get; set; }

    public State? Continued { get; set; }

  }

  /// <summary>Compares variables as the IR does, but takes the hash of the name alone: that of the type is slow.</summary>
  private sealed class ByName : IEqualityComparer<IrLocal> {

    public bool Equals(IrLocal? x, IrLocal? y) => ReferenceEquals(x, y) || x == y;

    public int GetHashCode(IrLocal obj) => obj.Name.GetHashCode(StringComparison.Ordinal);

  }

  private static readonly State _nothing = ImmutableDictionary.Create<IrLocal, JvmWholeRange>(new ByName());

  private readonly Dictionary<IrExpr, JvmWholeRange?> _seen = new(ReferenceEqualityComparer.Instance);
  private readonly Dictionary<IrLocal, JvmWholeRange?> _written = new(new ByName());

  /// <summary>The variables something else than a declaration, an assignment, a binding or a step may write, or a closure sees.</summary>
  private readonly HashSet<IrLocal> _placed = function is null ? [] : Placed(function.Body);

  private List<Frame> _frames = [];

  /// <summary>What is known here; <see langword="null"/> where the function never gets to.</summary>
  private State? _state = _nothing;

  /// <summary>Whether what is seen can happen, and not only as far as a fixed point still being looked for says.</summary>
  private bool _real = depth == 0;

  /// <summary>Whether the number of a field was ever known, so that there may be one to forget.</summary>
  private bool _knowsFields;

  /// <summary>The passes of loops followed so far.</summary>
  private int _passes;

  /// <summary>Whether the last pass of a loop had a test with two outcomes.</summary>
  private bool _open;

  private string Name => function?.Name ?? "";

  /// <summary>Whether the function comes to an end.</summary>
  public bool Returns { get; private set; }

  /// <summary>The numbers the function gives.</summary>
  public JvmWholeRange? Result { get; private set; }

  /// <summary>The numbers an expression has; <see langword="null"/> for one that never runs or may be no whole number.</summary>
  public JvmWholeRange? Seen(IrExpr expression) => this._seen.GetValueOrDefault(expression);

  /// <summary>The arbitrary-precision variables and parameters nothing but the function itself reads and writes.</summary>
  public IEnumerable<IrLocal> Private()
    => this._written.Keys.Where(local => local.Type.IsBigInt && !local.IsReference && !this._placed.Contains(local));

  /// <summary>Walks over the function.</summary>
  /// <param name="arguments">The numbers it is called with; <see langword="null"/> for any.</param>
  public void Run(IReadOnlyList<JvmWholeRange?>? arguments) {
    for (var index = 0; index < function!.Parameters.Count; ++index)
      this.Write(function.Parameters[index], arguments is null ? OfType(function.Parameters[index].Type) : arguments[index]);
    this.Block(function.Body);
    this.Returns |= this._state is not null;
  }

  /// <summary>Walks over the initializer of a global, which is what the global holds.</summary>
  public void Initialize(IrGlobal global, IrExpr initializer) => this.Stored(new IrGlobalRef(global), initializer, this.Visit(initializer));

  /// <summary>What a type says of its values.</summary>
  private static JvmWholeRange? OfType(IrType type) => type.IsBigInt ? JvmWholeRange.All : type.Integral is { IsInteger: true } integer ? JvmWholeRange.Of(integer) : null;

  private static HashSet<IrLocal> Placed(IrBlock body) {
    var placed = new HashSet<IrLocal>(new ByName());
    foreach (var expression in IrTree.Nodes(body))
      switch (expression) {
        case IrLambda lambda:
          placed.UnionWith([.. lambda.Captures, .. lambda.Locals, .. lambda.Parameters]);
          break;
        case IrRef { Place: IrLocalRef place }:
          placed.Add(place.Local);
          break;
        case IrIntrinsic intrinsic when IrPointers.IsPointerOperation(intrinsic.Op):
          placed.UnionWith(intrinsic.Arguments.OfType<IrLocalRef>().Select(argument => argument.Local));
          break;
      }

    foreach (var statement in Statements(body))
      placed.UnionWith(statement switch {
        IrForEachCollection loop => new[] { loop.Element, loop.Value }.OfType<IrLocal>(),
        IrForEachSequence loop => [loop.Element],
        _ => []
      });
    return placed;
  }

  /// <summary>Every statement of a block, those inside its expressions included.</summary>
  internal static IEnumerable<IrStmt> Statements(IrStmt statement) => (statement is IrBlock block ? block.Statements : IrTree.Blocks(statement))
    .Concat(IrTree.Expressions(statement).SelectMany(IrTree.Nodes).Select(node => node switch { IrLambda lambda => lambda.Body, IrBlockValue value => value.Body, _ => null }).OfType<IrStmt>())
    .SelectMany(Statements).Prepend(statement);

  /// <summary>The variables some blocks write.</summary>
  internal static HashSet<IrLocal> Written(IEnumerable<IrBlock> blocks) {
    var written = new HashSet<IrLocal>();
    foreach (var block in blocks) {
      written.UnionWith(IrTree.Nodes(block).Select(node => node switch { IrBind bind => bind.Local, IrStep { Target: IrLocalRef target } => target.Local, _ => null }).OfType<IrLocal>());
      written.UnionWith(Statements(block).Select(statement => statement switch { IrDeclare declare => declare.Local, IrAssign assign => assign.Local, _ => null }).OfType<IrLocal>());
    }

    return written;
  }

  private static State? Join(State? left, State? right)
    => left is null ? right
      : right is null || ReferenceEquals(left, right) ? left
      : _nothing.AddRange(left.Where(pair => right.ContainsKey(pair.Key)).Select(pair => KeyValuePair.Create(pair.Key, pair.Value.With(right[pair.Key]))));

  // The fields.

  /// <summary>
  /// What stands for a field in the state: a variable of the type of its object, whose name is that of the variable that
  /// holds the object and that of the field, between them a character no name has. <see langword="null"/> for a field that
  /// is not followed, or of an object that no variable of the function alone holds.
  /// </summary>
  private IrLocal? Place(IrExpr expression)
    => expression is IrFieldLoad { Target: IrLocalRef { Local: { IsReference: false, Type.IsObject: true } holder }, Field: var field } && facts.IsFollowed(field) && !this._placed.Contains(holder)
      ? new($"{holder.Name}\0{field.Name}", holder.Type)
      : null;

  private static bool IsPlace(IrLocal local) => local.Name.Contains('\0');

  /// <summary>A state without some variables and without every field, which code that is not followed may have written.</summary>
  private static State Without(State state, IEnumerable<IrLocal> written) => state.RemoveRange(written.Concat(state.Keys.Where(IsPlace)));

  /// <summary>Puts a number into a field: a field of its name of any other object may be the same one.</summary>
  private void WriteField(IrFieldLoad place, JvmWholeRange? range) {
    if (this._state is null || !facts.IsFollowed(place.Field))
      return;

    this.Forget(name => name == place.Field.Name);
    if (range is not { } known || this.Place(place) is not { } own)
      return;

    this._state = this._state.SetItem(own, known);
    this._knowsFields = true;
  }

  /// <summary>Forgets the fields of some names.</summary>
  private void Forget(Func<string, bool> isWritten) {
    if (this._knowsFields)
      this._state = this._state?.RemoveRange(this._state.Keys.Where(local => IsPlace(local) && isWritten(local.Name[(local.Name.IndexOf('\0') + 1)..])));
  }

  /// <summary>Forgets the fields that evaluating an expression may write, its operands aside.</summary>
  private void Forget(IrExpr expression) {
    if (!this._knowsFields || facts.WritesOf(expression) is not { WritesAnything: true } writes)
      return;

    this.Forget(name => writes.WritesEverything || writes.Writes.Contains(new(IrPlaceKind.Field, name)));
  }

  // The statements.

  private void Block(IrBlock block) {
    foreach (var statement in block.Statements)
      if (this._state is not null)
        this.Statement(statement);
  }

  private void Statement(IrStmt statement) {
    switch (statement) {
      case IrBlock block:
        this.Block(block);
        break;
      case IrDeclare { Initializer: null } declare:
        this.Write(declare.Local, declare.Local.Type.IsBigInt ? JvmWholeRange.Of(0) : OfType(declare.Local.Type));
        break;
      case IrDeclare declare:
        this.Write(declare.Local, this.Visit(declare.Initializer!));
        break;
      case IrAssign assign:
        this.Write(assign.Local, this.Visit(assign.Value));
        break;
      case IrIf choice: {
        var (holds, fails) = this.Condition(choice.Condition);
        this._state = holds;
        this.Block(choice.Then);
        var after = this._state;
        this._state = fails;
        if (choice.Else is not null)
          this.Block(choice.Else);
        this._state = Join(after, this._state);
        break;
      }
      case IrWhile loop:
        this.Loop(loop.Condition, [loop.Body], false);
        break;
      case IrDoWhile loop:
        this.Loop(loop.Condition, [loop.Body], true);
        break;
      case IrFor loop:
        this.Loop(loop.Condition, [loop.Body, loop.Step], false);
        break;
      case IrForEachCollection or IrForEachSequence:
        this.Visit(IrTree.Expressions(statement)[0]);
        // What gives the elements may be code of the module, and runs in front of every pass and behind the last one.
        this.Forget(_ => true);
        this.Loop(null, IrTree.Blocks(statement), false);
        this.Forget(_ => true);
        break;
      case IrSwitch choice:
        this.Switch(choice);
        break;
      case IrTry attempt:
        this.Try(attempt);
        break;
      case IrBreak:
        this.Leave(false);
        break;
      case IrContinue:
        this.Leave(true);
        break;
      case IrReturn result: {
        var value = result.Value is null ? null : this.Visit(result.Value);
        this.Result = this.Returns ? this.Result is { } before && value is { } more ? before.With(more) : null : value;
        this.Returns = true;
        this._state = null;
        break;
      }
      case IrStore store:
        this.Visit(store.Array);
        this.Visit(store.Index);
        this.Stored(store.Array, store.Value, this.Visit(store.Value));
        break;
      case IrFieldStore store: {
        this.Visit(store.Target);
        var (place, stored) = (new IrFieldLoad(store.Target, store.Field), this.Visit(store.Value));
        this.Stored(place, store.Value, stored);
        this.WriteField(place, stored);
        break;
      }
      case IrGlobalAssign assign:
        this.Stored(new IrGlobalRef(assign.Global), assign.Value, this.Visit(assign.Value));
        break;
      default:
        foreach (var expression in IrTree.Expressions(statement))
          if (this.Visit(expression) is var value && statement is not IrExprStmt)
            this.Stored(null, expression, value);
        // Between two elements of a sequence, and where a resource is given back, other code runs.
        if (statement is not IrExprStmt)
          this.Forget(_ => true);
        foreach (var block in IrTree.Blocks(statement)) {
          this.Block(block);
          this.Forget(_ => true);
        }

        if (statement is IrThrow or IrRethrow or IrYieldBreak)
          this._state = null;
        break;
    }
  }

  private void Write(IrLocal local, JvmWholeRange? range) {
    if (this._state is null)
      return;

    if (this._knowsFields && local.Type.IsObject)
      this._state = this._state.RemoveRange(this._state.Keys.Where(place => place.Name.StartsWith(local.Name + '\0', StringComparison.Ordinal)));
    this._state = range is { } known && !this._placed.Contains(local) ? this._state.SetItem(local, known) : this._state.Remove(local);
    if (this._real)
      this._written[local] = this._written.TryGetValue(local, out var before) ? before is { } some && range is { } more ? some.With(more) : null : range;
  }

  /// <summary>Tells the facts of an arbitrary-precision integer that is put where other code finds it, or into an array.</summary>
  private void Stored(IrExpr? array, IrExpr expression, JvmWholeRange? range) {
    if (!this._real || this._state is null || !expression.Type.IsBigInt)
      return;
    if (array is not null)
      facts.Store(this.Name, array, range);
    else
      facts.Store(range);
  }

  private void Switch(IrSwitch choice) {
    this.Visit(choice.Value);
    var entry = this._state;
    var frame = new Frame();
    this._frames.Add(frame);
    var after = choice.Sections.Any(section => section.IsDefault) ? null : entry;
    foreach (var section in choice.Sections) {
      this._state = entry;
      this.Block(section.Body);
      after = Join(after, this._state);
    }

    this._frames.RemoveAt(this._frames.Count - 1);
    this._state = Join(after, frame.Broken);
  }

  /// <summary>An exception may come from anywhere: behind it nothing is known of the variables the statements in front of it write.</summary>
  private void Try(IrTry attempt) {
    var entry = this._state!;
    var last = attempt.Finally is null ? null : new Frame { Finally = Written([attempt.Finally]) };
    if (last is not null)
      this._frames.Add(last);
    this.Block(attempt.Body);
    var after = this._state;
    foreach (var clause in attempt.Catches) {
      this._state = Without(entry, Written([attempt.Body]));
      if (clause.Filter is not null)
        this.Visit(clause.Filter);
      this.Block(clause.Body);
      after = Join(after, this._state);
    }

    this._state = after;
    if (last is null)
      return;

    this._frames.RemoveAt(this._frames.Count - 1);
    this._state = Without(entry, Written([attempt.Body, .. attempt.Catches.Select(clause => clause.Body)]));
    this.Block(attempt.Finally!);
    this._state = this._state is null || after is null ? null : Without(after, last.Finally!);
  }

  /// <summary>Takes the state to the loop or switch a <c>break</c> or <c>continue</c> leaves, past every <c>finally</c> on the way.</summary>
  private void Leave(bool continues) {
    for (var index = this._frames.Count - 1; this._state is not null; --index) {
      var frame = this._frames[index];
      if (frame.Finally is { } written)
        this._state = Without(this._state, written);
      else if (!continues || frame.IsLoop) {
        if (continues)
          frame.Continued = Join(frame.Continued, this._state);
        else
          frame.Broken = Join(frame.Broken, this._state);
        this._state = null;
      }
    }
  }

  // The loops.

  /// <summary>A loop: its condition, if it has one, and its blocks, the step last.</summary>
  private void Loop(IrExpr? condition, IReadOnlyList<IrBlock> blocks, bool runsFirst) {
    var entry = this._state!;
    State? left = null;
    var open = 0;
    for (var pass = 0; pass <= Passes && condition is not null && this._passes < AllPasses; ++pass) {
      ++this._passes;
      left = Join(left, this.Pass(condition, blocks, runsFirst));
      if (this._state is null) {
        this._state = left;
        return;
      }

      if (this._open && (++open >= OpenPasses || !facts.Gathers(blocks[0])))
        break;
    }

    var real = this._real;
    this._real = false;
    var head = entry;
    while (true) {
      this._state = head;
      this.Pass(condition, blocks, runsFirst);
      var next = Join(entry, this._state)!;
      if (head.All(pair => next.TryGetValue(pair.Key, out var range) && range.IsIn(pair.Value)))
        break;
      head = _nothing.AddRange(head.Where(pair => next.ContainsKey(pair.Key)).Select(pair => KeyValuePair.Create(pair.Key, pair.Value.Widened(next[pair.Key]))));
    }

    this._real = real;
    this._state = head;
    this._state = this.Pass(condition, blocks, runsFirst);
  }

  /// <summary>One pass from the state at the head: it leaves the state at its end, and gives the one behind the loop.</summary>
  private State? Pass(IrExpr? condition, IReadOnlyList<IrBlock> blocks, bool runsFirst) {
    var frame = new Frame { IsLoop = true };
    this._frames.Add(frame);
    var after = this._state;
    var open = false;
    void Test() {
      if (condition is null || this._state is null)
        return;
      (this._state, after) = this.Condition(condition);
      open = this._state is not null && after is not null;
    }

    if (!runsFirst)
      Test();
    this.Block(blocks[0]);
    this._state = Join(this._state, frame.Continued);
    if (runsFirst) {
      after = null;
      Test();
    }

    foreach (var step in blocks.Skip(1))
      this.Block(step);
    this._frames.RemoveAt(this._frames.Count - 1);
    this._open = open;
    return Join(condition is null ? Join(after, this._state) : after, frame.Broken);
  }

  // The conditions.

  /// <summary>Visits a truth value: the states in which it holds and in which it does not, <see langword="null"/> where it never does.</summary>
  private (State? Holds, State? Fails) Condition(IrExpr expression) {
    switch (expression) {
      case IrConst constant:
        return constant.Value != 0 ? (this._state, null) : (null, this._state);
      case IrUnary { Op: IrUnaryOp.LogicalNot } negation: {
        var (holds, fails) = this.Condition(negation.Operand);
        return (fails, holds);
      }
      case IrBinary { Op: IrBinaryOp.LogicalAnd or IrBinaryOp.LogicalOr } both: {
        var and = both.Op == IrBinaryOp.LogicalAnd;
        var (holds, fails) = this.Condition(both.Left);
        this._state = and ? holds : fails;
        if (this._state is null)
          return (holds, fails);
        var (rightHolds, rightFails) = this.Condition(both.Right);
        return and ? (rightHolds, Join(fails, rightFails)) : (Join(holds, rightHolds), rightFails);
      }
      case IrBinary { Op: >= IrBinaryOp.Equal } comparison: {
        var (left, right) = (this.Visit(comparison.Left), this.Visit(comparison.Right));
        if (this._state is null)
          return (null, null);
        return left is { } a && right is { } b
          ? (this.Compared(comparison, comparison.Op, a, b), this.Compared(comparison, Opposite(comparison.Op), a, b))
          : (this._state, this._state);
      }
      default:
        this.Visit(expression);
        return (this._state, this._state);
    }
  }

  private static IrBinaryOp Opposite(IrBinaryOp op) => op switch {
    IrBinaryOp.Equal => IrBinaryOp.NotEqual,
    IrBinaryOp.NotEqual => IrBinaryOp.Equal,
    IrBinaryOp.Less => IrBinaryOp.GreaterOrEqual,
    IrBinaryOp.LessOrEqual => IrBinaryOp.Greater,
    IrBinaryOp.Greater => IrBinaryOp.LessOrEqual,
    _ => IrBinaryOp.Less
  };

  /// <summary>The same comparison with its sides exchanged.</summary>
  private static IrBinaryOp Mirrored(IrBinaryOp op) => op switch {
    IrBinaryOp.Less => IrBinaryOp.Greater,
    IrBinaryOp.LessOrEqual => IrBinaryOp.GreaterOrEqual,
    IrBinaryOp.Greater => IrBinaryOp.Less,
    IrBinaryOp.GreaterOrEqual => IrBinaryOp.LessOrEqual,
    _ => op
  };

  /// <summary>The state in which a comparison holds; <see langword="null"/> where it cannot.</summary>
  private State? Compared(IrBinary comparison, IrBinaryOp op, JvmWholeRange left, JvmWholeRange right) {
    if (left.Where(op, right) is not { } a || right.Where(Mirrored(op), left) is not { } b)
      return null;
    // A side with an effect on a variable gave the value it had, not the one it has.
    return IrTree.Nodes(comparison).Any(node => node is IrStep or IrBind or IrBlockValue) ? this._state : this.Narrowed(this.Narrowed(this._state!, comparison.Left, left, a), comparison.Right, right, b);
  }

  /// <summary>The state in which an expression, whose values are known, has some of them only.</summary>
  private State Narrowed(State state, IrExpr expression, JvmWholeRange range, JvmWholeRange left) => expression switch {
    _ when left == range => state,
    IrLocalRef { Local: var local } => this._placed.Contains(local) ? state : state.SetItem(local, left),
    // The conversion of a value the type holds is that value.
    IrConvert { Operand: IrLocalRef { Local: var local } } convert when state.TryGetValue(local, out var converted) && converted == range => this.Narrowed(state, convert.Operand, range, left),
    _ => state
  };

  // The expressions.

  private JvmWholeRange? Visit(IrExpr expression) {
    if (this._state is null || !facts.Visit())
      return null;

    var range = this.Value(expression);
    this.Forget(expression);
    if (this._real && this._state is not null)
      this._seen[expression] = this._seen.TryGetValue(expression, out var before) ? before is { } some && range is { } more ? some.With(more) : null : range;
    return range;
  }

  private JvmWholeRange? Value(IrExpr expression) {
    var type = expression.Type;
    switch (expression) {
      case IrBigConst constant:
        return JvmWholeRange.Of(constant.Value);
      case IrConst constant when type.Integral.IsInteger:
        return JvmWholeRange.Of(IrOperators.Number(type.Integral, constant.Value));
      case IrConst { Type.Kind: IrTypeKind.F64 } constant:
        return BitConverter.Int64BitsToDouble(constant.Value) is var value && Math.Truncate(value) == value && Math.Abs(value) < 1L << 53 ? JvmWholeRange.Of((long)value) : null;
      case IrLocalRef { Local: var local }:
        return this._state!.TryGetValue(local, out var known) ? known : OfType(type);
      case IrStep step: {
        var before = this.Visit(step.Target);
        var after = before is { } count ? Fitted(type, JvmWholeRange.Of(step.Increment ? IrBinaryOp.Add : IrBinaryOp.Subtract, count, JvmWholeRange.Of(1)), step.Trap) : null;
        if (step.Target is IrLocalRef target)
          this.Write(target.Local, after);
        return step.Postfix ? before : after;
      }
      case IrBind bind: {
        var bound = this.Visit(bind.Value);
        this.Write(bind.Local, bound);
        return bound;
      }
      case IrConvert convert:
        return Converted(convert, this.Visit(convert.Operand));
      case IrUnary { Op: IrUnaryOp.LogicalNot } or IrBinary { Op: >= IrBinaryOp.Equal }: {
        var (holds, fails) = this.Condition(expression);
        this._state = Join(holds, fails);
        return null;
      }
      case IrUnary unary:
        return this.Visit(unary.Operand) is not { } operand ? null
          : type.Kind == IrTypeKind.F64 && operand.IsIn(new(0, 0)) ? operand
          : unary.Op == IrUnaryOp.BitNot && type.Integral is { IsInteger: true, IsSigned: false } ? OfType(type)
          : Fitted(type, unary.Op == IrUnaryOp.BitNot ? JvmWholeRange.Of(IrBinaryOp.Subtract, -operand, JvmWholeRange.Of(1)) : -operand, unary.Op == IrUnaryOp.NegateChecked);
      case IrBinary binary:
        return this.Binary(binary);
      case IrConditional choice: {
        var (holds, fails) = this.Condition(choice.Condition);
        this._state = holds;
        var whenTrue = this.Visit(choice.WhenTrue);
        var after = this._state;
        this._state = fails;
        var whenFalse = this.Visit(choice.WhenFalse);
        var both = after is null ? whenFalse : this._state is null ? whenTrue : whenTrue is { } a && whenFalse is { } b ? a.With(b) : null;
        this._state = Join(after, this._state);
        return both;
      }
      case IrCoalesce coalesce: {
        this.Visit(coalesce.Value);
        var present = this._state;
        this.Visit(coalesce.Fallback);
        this._state = Join(present, this._state);
        return OfType(type);
      }
      case IrIntrinsic { Op: IrIntrinsicOp.Min or IrIntrinsicOp.Max, Arguments: [var one, var other] } bound:
        return (this.Visit(one), this.Visit(other)) is ( { } first, { } second)
          ? bound.Op == IrIntrinsicOp.Min ? new(Int128.Min(first.Low, second.Low), Int128.Min(first.High, second.High)) : new(Int128.Max(first.Low, second.Low), Int128.Max(first.High, second.High))
          : OfType(type);
      case IrCall call:
        return this.Call(call);
      case IrLambda lambda:
        this.Lambda(lambda);
        return null;
      case IrBlockValue block:
        this.Block(block.Body);
        return this.Visit(block.Value);
      default:
        return this.Other(expression);
    }
  }

  /// <summary>What an operation on numbers of a type gives: those outside of it wrap around, trap, or are no whole numbers for sure.</summary>
  private static JvmWholeRange? Fitted(IrType type, JvmWholeRange range, bool traps) => type switch {
    { IsBigInt: true } => range,
    { Integral.IsInteger: true } => traps ? range.And(JvmWholeRange.Of(type.Integral)) ?? OfType(type) : range.Wrapped(type.Integral),
    { Kind: IrTypeKind.F64 } when range.IsIn(JvmWholeRange.Exact) => range,
    _ => null
  };

  private static JvmWholeRange? Converted(IrConvert convert, JvmWholeRange? operand)
    => operand is not { } range ? OfType(convert.Type)
      : convert.Contract == IrConversion.Saturate && !range.IsIn(OfType(convert.Type) ?? JvmWholeRange.All) ? OfType(convert.Type)
      : Fitted(convert.Type, range, convert.Contract == IrConversion.Trap);

  private JvmWholeRange? Binary(IrBinary binary) {
    var (type, op) = (binary.Type, binary.Op);
    var (left, right) = (this.Visit(binary.Left), this.Visit(binary.Right));
    if (left is not { } a || right is not { } b)
      return OfType(type);

    // A quotient of doubles has a fraction, and an int is shifted by the low bits of the count.
    var isShift = op is IrBinaryOp.ShiftLeft or IrBinaryOp.ShiftRight or IrBinaryOp.ShiftRightLogical;
    if ((type.IsFloat && op == IrBinaryOp.Divide) || (isShift && !type.IsBigInt && !b.IsIn(new(0, type.Integral.Bits - 1))) || (op == IrBinaryOp.ShiftRightLogical && a.Low < 0))
      return OfType(type);

    return Fitted(type, JvmWholeRange.Of(op == IrBinaryOp.ShiftRightLogical ? IrBinaryOp.ShiftRight : op, a, b), op is IrBinaryOp.AddChecked or IrBinaryOp.SubtractChecked or IrBinaryOp.MultiplyChecked);
  }

  private JvmWholeRange? Call(IrCall call) {
    var arguments = call.Arguments.Select(this.Visit).ToList();
    if (this._state is null)
      return null;

    if (this._real)
      facts.Enter(call.Function, arguments);
    var (returns, result) = facts.Call(call.Function, arguments, depth);
    if (!returns)
      this._state = null;
    return result ?? OfType(call.Type);
  }

  /// <summary>The body of a closure, which runs at any time: nothing is known of what it sees.</summary>
  private void Lambda(IrLambda lambda) {
    var outer = (this._state, this._frames, this.Returns, this.Result);
    (this._state, this._frames, this.Returns, this.Result) = (_nothing, [], false, null);
    this.Block(lambda.Body);
    if (this.Returns && this._real && lambda.ReturnType.IsBigInt)
      facts.Store(this.Result);
    (this._state, this._frames, this.Returns, this.Result) = outer;
  }

  /// <summary>Any other expression: a length, a number the module keeps somewhere, or one of which its type alone says something.</summary>
  private JvmWholeRange? Other(IrExpr expression) {
    // Arguments are parameters of theirs; an intrinsic keeps a number where it takes or makes something that holds elements.
    var keeps = expression is not (IrMethodCall or IrNew or IrInvoke or IrSome) && (expression is not IrIntrinsic || expression.Type.Element is not null || IrTree.Operands(expression).Any(operand => operand.Type.Element is not null));
    foreach (var operand in IrTree.Operands(expression))
      if (this.Visit(operand) is var value && keeps)
        this.Stored(JvmWordArrays.Holder(expression), operand, value);
    // The elements of another type an array of arbitrary-precision integers is made of can be negative.
    if (this._real && this._state is not null && expression is not (IrMethodCall or IrNew or IrInvoke) && expression.Type.Element is { IsBigInt: true } && IrTree.Operands(expression).Any(operand => operand.Type.Element is { IsBigInt: false }))
      facts.Store(null);
    if (expression is IrThrowExpression)
      this._state = null;
    return expression switch {
      IrFieldLoad when this.Place(expression) is { } place && this._state is not null && this._state.TryGetValue(place, out var held) => held,
      IrArrayLength
        or IrIntrinsic { Op: IrIntrinsicOp.StrLength or IrIntrinsicOp.ViewLength }
        or IrCollection { Op: IrCollectionOp.ListCount or IrCollectionOp.MapCount or IrCollectionOp.SetCount } => new(0, int.MaxValue),
      { Type.IsBigInt: true } when facts.IsWordLoad(this.Name, expression) => JvmWholeRange.Word,
      IrFieldLoad load when facts.IsDoubleLoad(load) => JvmWholeRange.Double,
      IrConstRef { Constant: var constant } => facts.Constant(constant) ?? OfType(expression.Type),
      IrArrayLoad { Array: IrConstRef { Constant: var table } } => facts.Constant(table) ?? OfType(expression.Type),
      _ => OfType(expression.Type)
    };
  }

}
