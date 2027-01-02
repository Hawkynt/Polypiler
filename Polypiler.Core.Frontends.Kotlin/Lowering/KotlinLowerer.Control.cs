using System;
using System.Collections.Generic;
using System.Linq;
using Polypiler.Core.Frontends.Kotlin.Syntax;
using Polypiler.Core.IR;

namespace Polypiler.Core.Frontends.Kotlin.Lowering;

internal sealed partial class KotlinLowerer {

  #region Loops

  /// <summary>
  /// Lowers a loop inside a frame of its own. A labelled jump from an inner loop to this one sets a
  /// flag and leaves the inner loop; after every inner loop the flags of the loops around it are
  /// tested, which leaves or continues the target - the IR has no labelled jump. A flag is cleared
  /// before its loop starts again.
  /// </summary>
  private void Looped(string? label, List<IrStmt> into, Func<IrStmt> build) {
    var frame = new Loop(label);
    this._loops.Add(frame);
    IrStmt loop;
    try {
      loop = build();
    } finally {
      this._loops.RemoveAt(this._loops.Count - 1);
    }

    if (frame.BreakFlag is { } broke)
      into.Add(new IrAssign(broke, new IrConst(IrType.Bool, 0)));

    into.Add(loop);
    // The jumps of an inner loop to a loop further out go on from here.
    for (var index = 0; index < this._loops.Count; ++index) {
      var outer = this._loops[index];
      var direct = index == this._loops.Count - 1;
      if (outer.BreakFlag is { } flag)
        into.Add(new IrIf(new IrLocalRef(flag), new IrBlock([new IrBreak()]), null));

      if (outer.ContinueFlag is { } next)
        into.Add(new IrIf(new IrLocalRef(next), new IrBlock(direct ? [new IrAssign(next, new IrConst(IrType.Bool, 0)), new IrContinue()] : [new IrBreak()]), null));
    }
  }

  private IrLocal Flag(string name) {
    var flag = this.NewLocal(name, IrType.Bool);
    this._flags.Add(flag);
    return flag;
  }

  private void Jump(KStatement jump, List<IrStmt> into) {
    var (label, isBreak) = jump switch {
      KBreak broke => (broke.Label, true),
      _ => (((KContinue)jump).Label, false)
    };
    if (this._loops.All(loop => loop.Hidden))
      throw Refuse(KotlinFrontend.Control, jump, $"'{(isBreak ? "break" : "continue")}' outside every loop");

    var index = this._loops.FindLastIndex(loop => !loop.Hidden && (label is null || loop.Label == label));
    if (index < 0)
      throw Refuse(KotlinFrontend.Control, jump, $"there is no loop labelled '{label}'");

    this.JumpTo(index, isBreak, into);
  }

  /// <summary>A break or a continue of the loop at an index of the loops the statements are inside of: through the flags of the loops between where it is not the innermost.</summary>
  private void JumpTo(int index, bool isBreak, List<IrStmt> into) {
    var label = this._loops[index].Label;
    if (index == this._loops.Count - 1) {
      into.Add(isBreak ? new IrBreak() : new IrContinue());
      return;
    }

    var target = this._loops[index];
    var flag = isBreak ? target.BreakFlag ??= this.Flag($"break{label}") : target.ContinueFlag ??= this.Flag($"continue{label}");
    into.Add(new IrAssign(flag, new IrConst(IrType.Bool, 1)));
    into.Add(new IrBreak());
  }

  /// <summary><c>while</c>: a condition that needs statements is tested at the top of an endless loop, so that every pass evaluates it anew.</summary>
  private void While(KWhile loop, List<IrStmt> into) => this.Looped(loop.Label, into, () => {
    var condition = this.Condition(loop.Condition);
    if (this._pending.Count == 0)
      return new IrWhile(condition, this.Body(loop.Body));

    var statements = new List<IrStmt>();
    this.Flush(statements);
    statements.Add(new IrIf(new IrUnary(IrUnaryOp.LogicalNot, condition), new IrBlock([new IrBreak()]), null));
    statements.AddRange(this.Body(loop.Body).Statements);
    return new IrWhile(new IrConst(IrType.Bool, 1), new IrBlock(statements));
  });

  /// <summary><c>do</c>-<c>while</c>: the condition sees the variables of the body, as Kotlin's does.</summary>
  private void DoWhile(KDoWhile loop, List<IrStmt> into) => this.Looped(loop.Label, into, () => this.Scoped(() => {
    var statements = new List<IrStmt>();
    if (loop.Body is KBlock block)
      foreach (var statement in block.Statements)
        this.Statement(statement, statements);
    else
      this.Statement((KStatement)loop.Body, statements);

    var condition = this.Condition(loop.Condition);
    if (this._pending.Count > 0)
      throw Refuse(KotlinFrontend.Control, loop.Condition, "the condition of a do-while loop that needs statements is outside the imported subset");

    // Kotlin's condition sees the variables of the body: those it reads are declared before the loop
    // and assigned where the body declared them (#2709).
    var read = IrTree.Nodes(condition).OfType<IrLocalRef>().Select(reference => reference.Local).ToHashSet();
    for (var index = 0; index < statements.Count; ++index)
      if (statements[index] is IrDeclare declare && read.Contains(declare.Local)) {
        into.Add(new IrDeclare(declare.Local, null));
        statements[index] = declare.Initializer is { } initializer ? new IrAssign(declare.Local, initializer) : new IrBlock([]);
      }

    return (IrStmt)new IrDoWhile(new IrBlock(statements), condition);
  }));

  /// <summary>
  /// <c>for</c> over a range, a progression, an array or a string: an IR <c>for</c> over a counter
  /// that never steps past the last element, so that a range ending at the largest value ends; the
  /// bounds and the step are evaluated once, before the loop, the loop variable is a <c>val</c> of
  /// every pass.
  /// </summary>
  private void For(KFor loop, List<IrStmt> into) => this.Ordered(Operands(loop.Range), () => {
    this.ForInOrder(loop, into);
    return 0;
  });

  private void ForInOrder(KFor loop, List<IrStmt> into) {
    if (loop.Names.Count > 0) {
      this.DestructuringFor(loop, into);
      return;
    }

    if (loop.Range is KCall { Callee: KMember { Name: "withIndex" } })
      throw Refuse(KotlinFrontend.Control, loop, "a for loop over withIndex is outside the imported subset");

    if (this.RangeOf(loop.Range) is { } range) {
      this.Counted(loop, range, into);
      return;
    }

    if (this.ForEach(loop, into))
      return;

    var sequence = this.Value(this.Expression(loop.Range, null));
    if (this.IsProgression(sequence.Type)) {
      this.ProgressionFor(loop, sequence, into);
      return;
    }

    if (!sequence.Type.IsArray && !sequence.Type.IsString)
      throw Refuse(KotlinFrontend.Control, loop.Range, $"a for loop over {this.An(sequence)} is outside the imported subset");

    var source = this.Once(sequence, sequence.Type.IsString ? "text" : "array");
    this.Flush(into);
    var index = this.NewLocal("index", IrType.I32);
    into.Add(new IrDeclare(index, new IrConst(IrType.I32, 0)));
    IrExpr length = source.Type.IsString ? new IrIntrinsic(IrIntrinsicOp.StrLength, IrType.I32, [source]) : new IrArrayLength(source);
    IrExpr element = source.Type.IsString
      ? new IrIntrinsic(IrIntrinsicOp.StrCodeUnitAt, IrType.U16, [source, new IrLocalRef(index)])
      : new IrArrayLoad(source, new IrLocalRef(index));
    this.Looped(loop.Label, into, () => this.Scoped(() => {
      var variable = this.NewLocal(loop.Variable, element.Type);
      this.Scope.Add(loop.Variable, new Variable(variable, false));
      if (source.Type.IsString)
        this._charLocals.Add(variable);

      var body = new List<IrStmt> { new IrDeclare(variable, element) };
      body.AddRange(this.Body(loop.Body).Statements);
      return (IrStmt)new IrFor(new IrBinary(IrBinaryOp.Less, new IrLocalRef(index), length), new IrBlock(body),
        new IrBlock([new IrAssign(index, new IrBinary(IrBinaryOp.Add, new IrLocalRef(index), new IrConst(IrType.I32, 1)))]));
    }));
  }

  /// <summary>
  /// The mark that starts a name the lowering gives a value of its own in the scope, which no Kotlin
  /// name can reach; the local of the IR drops it.
  /// </summary>
  private const char HiddenMark = '#';

  /// <summary>The count of the hidden names given so far, which keeps each one apart.</summary>
  private int _hiddenNames;

  /// <summary>
  /// <c>for ((a, b) in range)</c>: over <c>withIndex()</c> of a list, an array or a string, the index
  /// and the element of a copy of the receiver; over a map, the key and the value of each entry;
  /// otherwise a loop of a hidden variable whose body starts with <c>val (a, b) = variable</c>.
  /// </summary>
  private void DestructuringFor(KFor loop, List<IrStmt> into) {
    var at = loop.Range;
    if (loop.Range is KCall { Callee: KMember { Name: "withIndex", Safe: false } indexed, Arguments.Count: 0, Trailing: null }) {
      if (loop.Names.Count > 2)
        throw Refuse(KotlinFrontend.Function, loop, $"an IndexedValue has no component{loop.Names.Count}()");

      var receiver = this.Expression(indexed.Receiver, null);
      if (!receiver.Type.IsArray && !receiver.Type.IsString && !receiver.Type.IsList)
        throw Refuse(KotlinFrontend.Control, loop.Range, $"a for loop over withIndex() of {this.An(receiver)} is outside the imported subset");

      // withIndex() iterates the object it was called on, whatever the body assigns to the name.
      var source = this.Copy(this.Value(receiver), "indexed");
      var hiddenSource = $"{HiddenMark}indexed{++this._hiddenNames}";
      this.Scope.Add(hiddenSource, new Variable(((IrLocalRef)source).Local, false));
      var hiddenIndex = $"{HiddenMark}index{this._hiddenNames}";
      var sequence = new KName(hiddenSource) { At = at.At };
      var length = new KMember(sequence, receiver.Type.IsString ? "length" : "size", false) { At = at.At };
      var parts = new List<KStatement>();
      if (loop.Names[0] != "_")
        parts.Add(new KVariable(false, loop.Names[0], null, new KName(hiddenIndex) { At = at.At }) { At = loop.At });
      if (loop.Names.Count > 1 && loop.Names[1] != "_")
        parts.Add(new KVariable(false, loop.Names[1], null, new KIndex(sequence, new KName(hiddenIndex) { At = at.At }) { At = at.At }) { At = loop.At });

      parts.Add((KStatement)loop.Body);
      this.For(new KFor(loop.Label, hiddenIndex, new KBinary(new KInteger(0, false, false) { At = at.At }, "..<", length) { At = at.At }, new KBlock(parts) { At = loop.Body.At }) { At = loop.At }, into);
      return;
    }

    if (this.ProbedType(loop.Range) is { } probed && probed.IsMap()) {
      if (loop.Names.Count > 2)
        throw Refuse(KotlinFrontend.Function, loop, $"a Map.Entry has no component{loop.Names.Count}()");

      var map = this.Value(this.Expression(loop.Range, null));
      this.Flush(into);
      this.Looped(loop.Label, into, () => this.Scoped(() => {
        var key = loop.Names[0] == "_" ? null : this.NewLocal(loop.Names[0], map.Type.Key!);
        var value = loop.Names.Count < 2 || loop.Names[1] == "_" ? null : this.NewLocal(loop.Names[1], map.Type.Element!);
        if (key is not null)
          this.Scope.Add(loop.Names[0], new Variable(key, false));
        if (value is not null)
          this.Scope.Add(loop.Names[1], new Variable(value, false));

        // An entry neither name reads still steps the loop: its key is taken into a local no one sees.
        key ??= value is null ? this.NewLocal("entry", map.Type.Key!) : null;
        return (IrStmt)new IrForEachCollection(map, EnumerationMode.Checked, key, value, this.Body(loop.Body));
      }));
      return;
    }

    var element = $"{HiddenMark}element{++this._hiddenNames}";
    var body = new KBlock([new KDestructuring(false, loop.Names, new KName(element) { At = loop.At }) { At = loop.At }, (KStatement)loop.Body]) { At = loop.Body.At };
    this.For(loop with { Variable = element, Body = body, Names = [] }, into);
  }

  /// <summary>A range of a <c>for</c> loop: its first and last element or end, its step and direction, the end inclusive or not.</summary>
  private sealed record CountedRange(KExpression First, KExpression End, bool Inclusive, bool Down, KExpression? Step, KNode At);

  /// <summary>The <c>size</c> <see cref="RangeOf"/> ends <c>indices</c> with, which of a string is its <c>length</c>.</summary>
  private readonly HashSet<KNode> _indexEnds = new(ReferenceEqualityComparer.Instance);

  /// <summary>The range a <c>for</c> loop runs over, where it is one: <c>a..b</c>, <c>a..&lt;b</c>, <c>a until b</c>, <c>a downTo b</c>, each with a <c>step</c>, and <c>array.indices</c>.</summary>
  private CountedRange? RangeOf(KExpression range) {
    switch (range) {
      case KBinary { Operator: ".." or "..<" or "until" or "downTo" or "step" } declared when this.IsOfProgram(declared):
        return null;
      case KBinary { Operator: "step" } stepped when this.RangeOf(stepped.Left) is { Step: null } inner:
        return inner with { Step = stepped.Right };
      case KBinary { Operator: ".." } binary:
        return new(binary.Left, binary.Right, true, false, null, binary);
      case KBinary { Operator: "..<" or "until" } binary:
        return new(binary.Left, binary.Right, false, false, null, binary);
      case KBinary { Operator: "downTo" } binary:
        return new(binary.Left, binary.Right, true, true, null, binary);
      case KMember { Name: "indices", Receiver: var receiver } member: {
        var size = new KMember(receiver, "size", false) { At = member.At };
        this._indexEnds.Add(size);
        return new(new KInteger(0, false, false) { At = member.At }, size, false, false, null, member);
      }
      default:
        return null;
    }
  }

  private void Counted(KFor loop, CountedRange range, List<IrStmt> into) {
    var first = this.Expression(range.First, null);
    var end = this.Expression(range.End, null);
    var type = this.IsChar(first) && this.IsChar(end) ? IrType.U16 : Arithmetic(first.Type, end.Type)
      ?? throw Refuse(KotlinFrontend.Control, range.At, $"a range from {this.An(first)} to {this.An(end)} is outside the imported subset");
    if (type.IsFloat)
      throw Refuse(KotlinFrontend.Control, range.At, "a for loop over a range of floating-point numbers is outside the imported subset: Kotlin has no such progression");

    // A range of characters counts their codes in Int, which the IR compares.
    var isChar = type == IrType.U16;
    var element = type;
    if (isChar) {
      (first, end, type) = (new IrConvert(IrType.I32, first), new IrConvert(IrType.I32, end), IrType.I32);
    }

    var start = this.Once(Widen(first, type), "first");
    var last = this.Once(Widen(end, type), range.Inclusive ? "last" : "end");
    IrExpr? step = null;
    if (range.Step is { } stepExpression) {
      var stepType = type.IsSigned ? (type == IrType.I64 ? IrType.I64 : IrType.I32) : type == IrType.U64 ? IrType.I64 : IrType.I32;
      step = this.Once(this.Coerce(this.Expression(stepExpression, stepType), stepType, stepExpression), "step");
      this.Flush(into);
      // Kotlin's step must be positive, or it throws an IllegalArgumentException before the loop.
      into.Add(new IrIf(new IrBinary(IrBinaryOp.LessOrEqual, step, new IrConst(step.Type, 0)),
        new IrBlock([new IrThrow(this.NewException(IrExceptionClass.ArgumentException, "Step must be positive."))]), null));
    }

    this.Flush(into);
    var counter = this.NewLocal("counter", type);
    var go = this.NewLocal("more", IrType.Bool);
    IrExpr Counter() => new IrLocalRef(counter);
    var (before, after) = range.Down ? (IrBinaryOp.GreaterOrEqual, IrBinaryOp.Subtract) : (IrBinaryOp.LessOrEqual, IrBinaryOp.Add);
    into.Add(new IrDeclare(counter, start));
    into.Add(new IrDeclare(go, new IrBinary(range.Inclusive ? before : range.Down ? IrBinaryOp.Greater : IrBinaryOp.Less, start, last)));
    var unsigned = type == IrType.I64 || type == IrType.U64 ? IrType.U64 : IrType.U32;
    IrExpr Distance() => new IrConvert(unsigned, range.Down ? new IrBinary(IrBinaryOp.Subtract, Counter(), last) : new IrBinary(IrBinaryOp.Subtract, last, Counter()));
    IrExpr amount = step is null ? new IrConst(type, 1) : this.Coerce(step, type, range.At);
    // There is a next element while the distance to the last one is at least the step; it is measured
    // without the sign, as the counter never passes the last element.
    IrExpr more = range.Inclusive && step is null ? new IrBinary(IrBinaryOp.NotEqual, Counter(), last)
      : range.Inclusive ? new IrBinary(IrBinaryOp.GreaterOrEqual, Distance(), new IrConvert(unsigned, step!))
      : step is null ? new IrBinary(IrBinaryOp.Less, new IrBinary(after, Counter(), amount), last)
      : new IrBinary(IrBinaryOp.Greater, Distance(), new IrConvert(unsigned, step));
    var advance = new IrAssign(counter, new IrBinary(after, Counter(), amount));
    // An exclusive end compares the stepped counter, so the counter steps first.
    IrStmt[] steps = range.Inclusive || step is not null ? [new IrAssign(go, more), advance] : [advance, new IrAssign(go, new IrBinary(IrBinaryOp.Less, Counter(), last))];
    this.Looped(loop.Label, into, () => this.Scoped(() => {
      var variable = this.NewLocal(loop.Variable, element);
      this.Scope.Add(loop.Variable, new Variable(variable, false));
      if (isChar)
        this._charLocals.Add(variable);

      var body = new List<IrStmt> { new IrDeclare(variable, isChar ? new IrConvert(IrType.U16, Counter()) : Counter()) };
      body.AddRange(this.Body(loop.Body).Statements);
      return (IrStmt)new IrFor(new IrLocalRef(go), new IrBlock(body), new IrBlock(steps));
    }));
  }

  #endregion

  #region when

  /// <summary>
  /// <c>when</c>: with a subject whose every condition is a constant integer and no branch of which
  /// jumps, an IR switch; otherwise a chain of <c>if</c>s tested in order, as Kotlin tests its branches.
  /// A condition that needs statements is evaluated only once the conditions before it failed.
  /// </summary>
  private void When(KWhen choice, List<IrStmt> into, Action<KNode, List<IrStmt>> branch, bool value) {
    var outerSubject = this._whenSubject;
    this._whenSubject = choice.Subject switch {
      KName { Name: var subjectName } => subjectName,
      KWhenVariable { Name: var variableName } => variableName,
      _ => null
    };
    try {
      // The variable a subject declares is the when's own.
      this.Scoped(() => {
        this.WhenOf(choice, into, branch, value);
        return 0;
      });
    } finally {
      this._whenSubject = outerSubject;
    }
  }

  /// <summary>
  /// The subject of a <c>when</c>, evaluated once: a temporary, or the <c>val</c> it declares,
  /// <c>when (val x = e)</c>, in the scope of the <c>when</c> so that its branches read it by name.
  /// </summary>
  private IrExpr Subject(KExpression subject) {
    if (subject is not KWhenVariable variable)
      return this.Once(this.Expression(subject, null), "subject");

    var declared = variable.Type is { } type ? this.TypeOf(type) : null;
    var value = this.Expression(variable.Value, declared);
    var local = this.NewLocal(variable.Name, declared ?? value.Type);
    value = this.Coerce(value, local.Type, variable.Value);
    this._pending.Add(new IrDeclare(local, value));
    this.Scope.Add(variable.Name, new Variable(local, false));
    this.MarkChar(local, variable.Type, variable.Value);
    if (variable.Type is null && this.IsChar(value))
      this._charLocals.Add(local);

    return new IrLocalRef(local);
  }

  private void WhenOf(KWhen choice, List<IrStmt> into, Action<KNode, List<IrStmt>> branch, bool value) {
    IrExpr? subject = null;
    if (choice.Subject is { } expression) {
      subject = this.Subject(expression);
      this.Flush(into);
    }

    if (value)
      choice = this.Exhaustive(choice, subject);

    if (value && !choice.Entries.Any(entry => entry.Conditions.Count == 0))
      throw Refuse(KotlinFrontend.Control, choice, "a when whose value is used needs an else branch in the imported subset");

    if (subject is not null && subject.Type.IsInteger && !choice.Entries.Any(entry => Jumps(entry.Body)) && this.Switch(choice, subject, branch) is { } selection) {
      into.Add(selection);
      return;
    }

    into.AddRange(this.Chain(choice.Entries, 0, subject, branch));
  }

  /// <summary>
  /// A <c>when</c> without an else that kotlinc accepted as exhaustive, with its last branch as the one
  /// that is left: over every entry of an enum, or over a sealed hierarchy whose every subtype it names,
  /// an object by its value (#2580), where the subject is still of the type the last branch names.
  /// Any other <c>when</c> as it is.
  /// </summary>
  private KWhen Exhaustive(KWhen choice, IrExpr? subject) {
    if (choice.Entries.Count == 0 || choice.Entries.Any(entry => entry.Conditions.Count == 0))
      return choice;

    if (subject?.Type.EnumType is { } enumeration && this.Covers(choice, subject, enumeration))
      return choice with { Entries = [.. choice.Entries.Take(choice.Entries.Count - 1), choice.Entries[^1] with { Conditions = [] }] };

    if (subject is not { Type.IsObject: true } || this.ContainerOf(subject.Type) is not { IsSealedHierarchy: true }
        || !choice.Entries.All(entry => entry.Conditions.All(condition => condition is KWhenIs { Negated: false } || this.SingletonValue(condition) is not null)))
      return choice;

    var last = choice.Entries[^1] with { Conditions = [] };
    if (choice.Entries[^1].Conditions[0] is KWhenIs test)
      this._leftOver[last] = test;

    return choice with { Entries = [.. choice.Entries.Take(choice.Entries.Count - 1), last] };
  }

  /// <summary>Whether the conditions of a <c>when</c> name every entry of an enum.</summary>
  private bool Covers(KWhen choice, IrExpr subject, IrEnumType enumeration) {
    var named = new HashSet<long>();
    foreach (var condition in choice.Entries.SelectMany(entry => entry.Conditions))
      if (condition is not (KWhenRange or KWhenIs) && this.Probe(() => this.Expression(condition, subject.Type)) is IrConst constant && constant.Type == subject.Type)
        named.Add(constant.Value);

    return named.Count == enumeration.Members.Count;
  }

  /// <summary>Whether a branch has a <c>break</c> or a <c>continue</c>, which an IR switch would take as its own.</summary>
  private static bool Jumps(KNode node) => node switch {
    KBreak or KContinue => true,
    KJumpExpression { Jump: KBreak or KContinue } => true,
    KBlock block => block.Statements.Any(Jumps),
    KExpressionStatement statement => Jumps(statement.Expression),
    KIf conditional => Jumps(conditional.Then) || conditional.Else is { } otherwise && Jumps(otherwise),
    KWhen choice => choice.Entries.Any(entry => Jumps(entry.Body)),
    KTry attempt => Jumps(attempt.Body) || attempt.Catches.Any(clause => Jumps(clause.Body)) || attempt.Finally is { } last && Jumps(last),
    KWhile or KDoWhile or KFor => false,
    _ => false
  };

  /// <summary>The switch of a <c>when</c> whose every condition is a distinct constant of the subject's type; <see langword="null"/> otherwise.</summary>
  private IrSwitch? Switch(KWhen choice, IrExpr subject, Action<KNode, List<IrStmt>> branch) {
    var labels = new List<List<long>>();
    var seen = new HashSet<long>();
    foreach (var entry in choice.Entries) {
      var values = new List<long>();
      foreach (var condition in entry.Conditions) {
        if (condition is KWhenRange or KWhenIs || this.Probe(() => this.Expression(condition, subject.Type)) is not IrConst constant || !seen.Add(this.Coerce(constant, subject.Type, condition) is IrConst typed ? typed.Value : long.MinValue))
          return null;

        values.Add(((IrConst)this.Coerce(constant, subject.Type, condition)).Value);
      }

      labels.Add(values);
    }

    var sections = new List<IrSwitchSection>();
    for (var index = 0; index < choice.Entries.Count; ++index) {
      var body = new List<IrStmt>();
      branch(choice.Entries[index].Body, body);
      sections.Add(new IrSwitchSection(labels[index], choice.Entries[index].Conditions.Count == 0, new IrBlock(body)));
    }

    return new IrSwitch(subject, sections);
  }

  /// <summary>The branches from one on as <c>if</c>/<c>else</c>: the first whose condition holds runs.</summary>
  private List<IrStmt> Chain(IReadOnlyList<KWhenEntry> entries, int from, IrExpr? subject, Action<KNode, List<IrStmt>> branch) {
    var statements = new List<IrStmt>();
    if (from >= entries.Count)
      return statements;

    var entry = entries[from];
    var body = new List<IrStmt>();
    if (entry.Conditions.Count == 0) {
      this.Narrowed(this.Proven(entry, subject is not null), () => branch(entry.Body, body));
      return body;
    }

    IrExpr? condition = null;
    foreach (var test in entry.Conditions) {
      var lowered = this.Test(test, subject);
      condition = condition is null ? lowered : new IrBinary(IrBinaryOp.LogicalOr, condition, lowered);
    }

    this.Flush(statements);
    this.Narrowed(this.Proven(entry, subject is not null), () => branch(entry.Body, body));
    var rest = this.Chain(entries, from + 1, subject, branch);
    statements.Add(new IrIf(condition!, new IrBlock(body), rest.Count == 0 ? null : new IrBlock(rest)));
    return statements;
  }

  /// <summary>One condition of a <c>when</c>: equality with the subject, a range test, or a truth value without a subject.</summary>
  private IrExpr Test(KExpression condition, IrExpr? subject) {
    if (subject is null)
      return this.Condition(condition);

    if (condition is KWhenRange range) {
      var inside = this.SubjectIn(range, subject) ?? this.Contains(range.Range, subject, range);
      return range.Negated ? new IrUnary(IrUnaryOp.LogicalNot, inside) : inside;
    }

    if (condition is KWhenIs typed)
      return this.DomTypeTest(subject, typed.Type, typed.Negated, typed) ?? this.TypeTest(subject, typed.Type, typed.Negated, typed);

    return this.Operator(subject, "==", this.Expression(condition, subject.Type), condition);
  }

  /// <summary>
  /// <c>value in range</c>: <c>first &lt;= value &amp;&amp; value &lt;= last</c> of a range, the end exclusive for
  /// <c>until</c> and <c>..&lt;</c>; of a progression with a step, or one held in a variable or a property,
  /// the elements it steps on (#2922); of a string, an ordinal search for the string or the character.
  /// </summary>
  private IrExpr Contains(KExpression range, IrExpr value, KNode at) {
    if (this.RangeOf(range) is not { Step: null } bounds) {
      if (this.RangeOf(range) is not null)
        return this.ProgressionContains(this.ProgressionValue((KBinary)range), value, at, true);

      var container = this.Value(this.Expression(range, null));
      if (container.Type.IsCollection)
        return this.CollectionContains(container, value, at);

      if (container.Type.IsString)
        return this.StringContains(container, value, at);

      if (this.IsProgression(container.Type))
        return this.ProgressionContains(container, value, at);

      throw Refuse(KotlinFrontend.Control, at, "an in test of anything but a range, a progression, a string or a collection is outside the imported subset");
    }

    var (low, high) = bounds.Down ? (bounds.End, bounds.First) : (bounds.First, bounds.End);
    var lower = this.Operator(this.Expression(low, value.Type), "<=", value, at);
    var upper = this.Operator(value, bounds.Inclusive ? "<=" : "<", this.Expression(high, value.Type), at);
    return new IrBinary(IrBinaryOp.LogicalAnd, lower, upper);
  }

  #endregion

}
