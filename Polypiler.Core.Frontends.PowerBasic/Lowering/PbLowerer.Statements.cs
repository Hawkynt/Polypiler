using System;
using System.Collections.Generic;
using System.Linq;
using Polypiler.Core.Frontends.PowerBasic.Parsing;
using Polypiler.Core.IR;

namespace Polypiler.Core.Frontends.PowerBasic.Lowering;

/// <summary>
/// The statements. A body without labels and jumps lowers to the IR's structured statements: <c>IF</c>
/// to an if, the loops to the IR's loops, <c>EXIT</c> to a break. A body with labels, <c>GOTO</c>,
/// <c>GOSUB</c>, <c>RETURN</c>, <c>ON … GOTO</c>, <c>EXIT IF</c> or <c>EXIT SELECT</c> lowers to a
/// state machine: a loop around a switch on a state variable, each label the start of a section, a jump
/// an assignment of the state and a continue, <c>GOSUB</c> a push of the section it returns to on a
/// stack of the function. Only the statements a jump leaves or enters are taken apart into sections;
/// the others stay structured inside their section.
/// </summary>
internal sealed partial class PbLowerer {

  /// <summary>A loop or a block an <c>EXIT</c> or an <c>ITERATE</c> reaches: structured, or taken apart into sections with the sections it exits to and continues at.</summary>
  private sealed record PbLoopContext(string Kind, bool Flat, int Exit, int Continue);

  private readonly List<PbLoopContext> _loops = [];

  /// <summary>The state machine of the body being lowered, or <see langword="null"/> for a structured one.</summary>
  private PbMachine? _machine;

  private sealed class PbMachine(IrLocal state, Dictionary<string, int> labels) {

    public IrLocal State { get; } = state;

    public Dictionary<string, int> Labels { get; } = labels;

    public List<(int Id, List<IrStmt> Body)> Sections { get; } = [];

    /// <summary>The section being written, <see langword="null"/> after a jump until the next label.</summary>
    public List<IrStmt>? Current { get; private set; }

    /// <summary>The id of the section placed last.</summary>
    public int CurrentId { get; private set; }

    /// <summary>The stack of the sections <c>RETURN</c> goes back to, and its depth.</summary>
    public (IrLocal Stack, IrLocal Depth)? Returns { get; set; }

    private int _next = labels.Count + 1;

    public int NewId() => this._next++;

    /// <summary>Where statements go: the current section, or a new one no jump reaches after a jump.</summary>
    public List<IrStmt> Here {
      get {
        if (this.Current is null)
          this.Place(this.NewId());
        return this.Current!;
      }
    }

    public IrStmt[] Goto(int id) => [new IrAssign(this.State, Int32(id)), new IrContinue()];

    /// <summary>Starts the section of an id; the section before it continues there.</summary>
    public void Place(int id) {
      this.Current?.AddRange(this.Goto(id));
      this.Current = [];
      this.CurrentId = id;
      this.Sections.Add((id, this.Current));
    }

    /// <summary>Ends the current section with a jump.</summary>
    public void Jump(int id) {
      this.Here.AddRange(this.Goto(id));
      this.Current = null;
    }

    /// <summary>Ends the current section with statements that leave it.</summary>
    public void End(IEnumerable<IrStmt> statements) {
      this.Here.AddRange(statements);
      this.Current = null;
    }

  }

  #region Control flow analysis

  /// <summary>Whether a body needs a state machine: a statement of it jumps.</summary>
  private static bool NeedsMachine(IReadOnlyList<PbStatement> statements) => statements.Any(MustFlatten);

  /// <summary>Whether a statement is taken apart into sections: it holds a label or a jump, or an <c>EXIT</c> or <c>ITERATE</c> that a break or a continue of the IR does not express.</summary>
  private static bool MustFlatten(PbStatement statement) => Jumps([statement], []);

  private static bool Jumps(IReadOnlyList<PbStatement> statements, List<string> loops) {
    foreach (var statement in statements) {
      switch (statement) {
        case PbLabel or PbGoTo or PbGoSub or PbReturn or PbOnJump or PbJumpTo or PbOnError or PbResume or PbExitFar { Label: not null }:
          return true;
        case PbExit { Kind: "FOR" or "DO" } exit when loops.Count == 0 || loops[^1] != exit.Kind:
          return true;
        case PbExit { Kind: "IF" or "SELECT" }:
          return true;
        case PbIterate iterate when loops.Count == 0 || (iterate.Kind.Length > 0 && loops[^1] != iterate.Kind):
          return true;
        case PbIf conditional when conditional.Branches.Any(branch => Jumps(branch.Body, loops)) || (conditional.Else is { } otherwise && Jumps(otherwise, loops)):
          return true;
        case PbSelect select when select.Cases.Any(arm => Jumps(arm.Body, loops)) || (select.Else is { } otherwise && Jumps(otherwise, loops)):
          return true;
        case PbFor loop when Jumps(loop.Body, [.. loops, "FOR"]):
          return true;
        case PbDo loop when Jumps(loop.Body, [.. loops, "DO"]):
          return true;
      }
    }

    return false;
  }

  #endregion

  #region Bodies

  /// <summary>Statements lowered structured.</summary>
  private List<IrStmt> Block(IReadOnlyList<PbStatement> statements) {
    var block = new List<IrStmt>();
    for (var index = 0; index < statements.Count; ++index) {
      // pb36's DEFER (#4194) runs its statement when the rest of the block is left, whichever way
      if (statements[index] is PbDefer defer) {
        var rest = this.Block([.. statements.Skip(index + 1)]);
        var deferred = this.Block([defer.Statement]);
        block.Add(new IrTry(new IrBlock(rest), [], new IrBlock(deferred)));
        return block;
      }

      this.Lower(statements[index], block);
    }

    return block;
  }

  /// <summary>A body as a state machine.</summary>
  private List<IrStmt> Machine(IReadOnlyList<PbStatement> statements, PbSignature? signature) {
    var labels = new Dictionary<string, int>(StringComparer.OrdinalIgnoreCase);
    foreach (var label in Walk(statements).OfType<PbLabel>())
      if (!labels.TryAdd(label.Name, labels.Count + 1))
        throw this.Unresolved(label.At, $"the label '{label.Name}' is defined twice");

    var state = this._scope.NewLocal("PlyState", IrType.I32, Int32(0));
    var machine = new PbMachine(state, labels);
    var saved = this._machine;
    var savedTrap = this._trap;
    var trap = this.TrapState(statements);
    this._machine = machine;
    this._trap = trap;
    try {
      machine.Place(0);
      foreach (var statement in statements)
        this.Flat(statement);
      // The last section returns, unless it ends with a return already or no section is left open.
      if (machine.Current is { } last && last is not [.., IrReturn]) {
        if (this._scope.IsMain)
          last.AddRange(this.CloseAll());
        last.Add(this.Leave(signature));
      }
    } finally {
      this._machine = saved;
      this._trap = savedTrap;
    }

    var sections = machine.Sections.Select(section => new IrSwitchSection([section.Id], false, new IrBlock(section.Body))).ToList();
    var dispatch = new IrSwitch(new IrLocalRef(state), sections);
    return [trap is null ? new IrWhile(Truth(true), new IrBlock([dispatch])) : this.TrapLoop(trap, state, dispatch)];
  }

  /// <summary>The return from the procedure being lowered, with a function's result.</summary>
  private IrReturn Leave(PbSignature? signature) => new(signature?.IsFunction == true ? this._scope.Result!.Load() : null);

  private int LabelId(string name, PbAt at)
    => this._machine!.Labels.TryGetValue(name, out var id) ? id : throw this.Unresolved(at, $"the label '{name}' is not defined in this procedure");

  #endregion

  #region Structured statements

  private void Lower(PbStatement statement, List<IrStmt> into) {
    var at = statement.At;
    this._current = at;
    if (statement is PbAssign { Compound: not null } compound)
      this.RefuseBareProcedure(compound);

    switch (statement) {
      case PbDefer:
        throw this.Unsupported(at, "DEFER in a body that jumps (a label, GOTO, GOSUB, ON ERROR or RESUME)");
      case PbAssign assign when this.ConstructorOf(assign) is { } constructor:
        this.CallStatement(constructor, into);
        break;
      case PbAssign assign when this.SetterOf(assign) is { } setter:
        this.CallStatement(setter, into);
        break;
      case PbAssign assign:
        this.Assign(assign, into);
        break;
      case PbCallStatement call:
        this.CallStatement(call, into);
        break;
      case PbMemberCall call:
        this.CallStatement(this.MemberStatement(call), into);
        break;
      case PbIf conditional:
        into.AddRange(this.If(conditional.Branches, 0, conditional.Else));
        break;
      case PbSelect select:
        this.Select(select, into);
        break;
      case PbFor loop:
        this.For(loop, into);
        break;
      case PbDo loop:
        this.Do(loop, into);
        break;
      case PbExit exit:
        into.AddRange(this.Exit(exit));
        break;
      case PbIterate iterate:
        into.AddRange(this.Iterate(iterate));
        break;
      case PbEnd:
        into.AddRange(this.CloseAll());
        into.Add(this._scope.IsMain ? new IrReturn(null) : new IrExprStmt(IrHost.Of(IrHostOp.Exit, Int32(0))));
        break;
      case PbPrint print:
        this.Print(print, into);
        break;
      case PbIncrement increment: {
        var place = this.Target(increment.Target);
        if (place.Fields is not null)
          throw this.Unresolved(at, $"type mismatch: {(increment.Decrement ? "DECR" : "INCR")} of a {place.Type}");
        var amount = increment.Amount is { } written ? this.Expression(written) : new PbValue(new IrConst(IrType.I16, 1), PbType.Integer);
        var value = this.Operate(increment.Decrement ? "-" : "+", this.Read(place), amount, at);
        this.Store(place, value, at, into);
        break;
      }

      case PbSwap swap: {
        var left = this.Target(swap.Left);
        var right = this.Target(swap.Right);
        if (left.Type.Stored != right.Type.Stored)
          throw this.Unresolved(at, $"type mismatch: SWAP of a {left.Type} and a {right.Type}");
        into.AddRange(this.TakePending());
        foreach (var (a, b) in Leaves(left).Zip(Leaves(right))) {
          var temporary = this._scope.Temporary(a.Type.Stored.Ir);
          into.Add(new IrAssign(temporary, a.Load()));
          into.Add(a.Store(b.Load()));
          into.Add(b.Store(new IrLocalRef(temporary)));
        }

        break;
      }

      case PbShift shift:
        this.Shift(shift, into);
        break;
      case PbMidAssign mid: {
        var place = this.Target(mid.Target);
        if (!place.Type.IsString)
          throw this.Unresolved(at, "MID$ assigns into a string");
        var value = this.CallHelper("PlyMidSet", new(place.Load(), PbType.String), new(this.Index(mid.Start), PbType.Long),
          new(mid.Length is { } length ? this.Index(length) : Int32(-1), PbType.Long), this.Text(mid.Value));
        this.Store(place, value, at, into);
        break;
      }

      case PbRead read:
        this.Read(read, into);
        break;
      case PbRestore restore:
        into.Add(this.DataPointer.Store(Int32(restore.Label is null ? 0
          : this._dataLabels.TryGetValue(restore.Label, out var position) ? position : throw this.Unresolved(at, $"the label '{restore.Label}' is not defined"))));
        break;
      case PbDim dim:
        this.Dim(dim, into);
        break;
      case PbErase erase:
        this.Erase(erase, into);
        break;
      case PbBitStatement bit:
        this.BitStatement(bit, into);
        break;
      case PbField field:
        this.Field(field, into);
        break;
      case PbArrayStatement array:
        this.ArrayStatement(array, into);
        break;
      case PbReplace or PbJustify or PbAscAssign or PbDirectory:
        this.StringStatement(statement, into);
        break;
      case PbRuntimeStatement runtime:
        this.RuntimeStatement(runtime, into);
        break;
      case PbDefSeg defSeg:
        this.DefSeg(defSeg, into);
        break;
      case PbUnsupported unsupported:
        throw this.Unsupported(at, unsupported.Construct);
      case PbAsm asm:
        this.Asm(asm, into);
        break;
      case PbRaise or PbErrClear or PbExitFar:
        this.ErrorStatement(statement, into);
        break;
      case PbOpen or PbClose or PbWrite or PbInputFile or PbRecordIo or PbGetBytes or PbPutBytes or PbSeek or PbSetEof or PbKill or PbRename:
        this.FileStatement(statement, into);
        break;
      case PbMeta { Name: "LINK" }:
        throw this.Unsupported(at, "$LINK of an object file, or of a unit whose source is not beside it");
      case PbData or PbMeta or PbOptionBase or PbProcedure or PbTypeDeclaration or PbDeclare or PbDefType or PbEquate or PbTypeAlias or PbEnum:
        break;
      default:
        throw this.Unsupported(at, statement.GetType().Name);
    }
  }

  private PbValue Text(PbExpr expression) {
    var value = this.Expression(expression);
    return value.Type.IsString ? value : throw this.Unresolved(expression.At, $"type mismatch: a string is expected, not a {value.Type}");
  }

  /// <summary>Stores a value into a place, after the statements its expressions need.</summary>
  private void Store(PbPlace place, PbValue value, PbAt at, List<IrStmt> into) {
    var converted = this.Converted(value, place.Type, at);
    into.AddRange(this.TakePending());
    into.Add(place.Store(converted));
  }

  /// <summary>Whether a name is the result of the function it stands in, a <c>FUNCTION</c> member's by the member's own name.</summary>
  private bool IsOwnResult(PbName name) => this._scope.Signature is { IsFunction: true } function && ResultName(function).Equals(name.Name, StringComparison.OrdinalIgnoreCase);

  /// <summary>Refuses the bare name of a procedure after <c>+=</c> and <c>-=</c>, whatever the target is, a property too.</summary>
  private void RefuseBareProcedure(PbAssign assign) {
    // pb36 reads a bare procedure name after += and -= only on an EVENT, as arithmetic on a silent call is no
    // more than a slip (#4233, docs/PB36-LANGUAGE.md "Compound assignment"); a variable of the name is read.
    if (assign is { Compound: "+=" or "-=", Value: PbBinary { Right: var addend } } && Bare(addend) is PbName read && !this.IsVariable(read) && !this.IsOwnResult(read) && this.ProcedureOf(read.Name) is { } procedure) {
      var target = assign.Target is PbName name ? name.Name + name.Suffix : "the target";
      var instead = procedure.IsFunction ? $"{read.Name}() to use its result, or CODEPTR32({read.Name}) for its address" : $"CODEPTR32({read.Name}) for its address";
      throw this.Unresolved(assign.At, $"'{assign.Compound}' takes a bare procedure name only on an EVENT, and '{target}' is not one: write {instead}");
    }
  }

  private void Assign(PbAssign assign, List<IrStmt> into) {
    // the first assignment to the name of an ENUM's member makes the variable: what pbc binds of its value before that still reads the member
    if (assign.Target is PbName name && this.IsMember(name)) {
      var before = new HashSet<PbName>(BoundBefore(assign.Value).Where(this.IsMember), ReferenceEqualityComparer.Instance);
      var made = this.Target(assign.Target);
      this._stillMembers = before;
      var first = this.Expression(assign.Value);
      this._stillMembers = [];
      this.Store(made, first, assign.At, into);
      return;
    }

    var place = this.Target(assign.Target);
    if (IsNullable(place)) {
      this.AssignNullable(place, assign, into);
      return;
    }

    if (place.Fields is not null) {
      // A record is assigned field by field, a pb36 nullable's value once it is known to hold one.
      var source = this.WholeRecord(assign.Value);
      if (source?.Place.Type.Record != place.Type.Record)
        throw this.Unresolved(assign.At, $"type mismatch: a {place.Type} is assigned something else");
      into.AddRange(this.TakePending());
      into.AddRange(source!.Value.Check);
      CopyRecord(source.Value.Place, place, into);
      return;
    }

    var value = this.Expression(assign.Value);
    this.Store(place, value, assign.At, into);
  }

  private void CallStatement(PbCallStatement call, List<IrStmt> into) {
    if (this._helper && call.Name.Equals("PLYWRITE", StringComparison.OrdinalIgnoreCase)) {
      var text = this.Text(call.Arguments[0]);
      into.AddRange(this.TakePending());
      into.Add(new IrExprStmt(IrHost.Of(IrHostOp.WriteOutput, text.Expr)));
      return;
    }

    if (this._helper && this.HostStatement(call, into))
      return;

    if (this._helper && call.Name.Equals("PLYRAISE", StringComparison.OrdinalIgnoreCase)) {
      this.Raise(call, into);
      return;
    }

    if (this.Poke(call, into))
      return;

    if (call.Name.Equals("CHAIN", StringComparison.OrdinalIgnoreCase)) {
      this.Chain(call, into);
      return;
    }

    if (this.ProcedureOf(call.Name) is not { } procedure)
      throw _unimportedStatements.Contains(call.Name) ? this.Unsupported(call.At, call.Name.ToUpperInvariant()) : this.Unresolved(call.At, $"the SUB '{call.Name}' is not defined");
    var after = new List<IrStmt>();
    var value = this.Call(procedure, call.Arguments, call.At, after);
    into.AddRange(this.TakePending());
    into.Add(new IrExprStmt(value.Expr));
    into.AddRange(after);
  }

  /// <summary>Statements of PowerBASIC's screen, sound and machine that the frontend does not import yet.</summary>
  private static readonly HashSet<string> _unimportedStatements = new(StringComparer.OrdinalIgnoreCase) {
    "CLS", "COLOR", "LOCATE", "BEEP", "SOUND", "PLAY", "SCREEN", "WIDTH", "VIEW", "WINDOW", "PALETTE", "PSET", "PRESET", "CIRCLE",
    "DRAW", "PAINT", "KEY", "DELAY", "SLEEP", "OUT", "WAIT", "SHELL", "CHDIR", "MKDIR", "RMDIR", "NAME", "FILES", "RANDOMIZE",
    "MTIMER", "PCOPY", "BLOAD", "BSAVE", "RUN", "LPRINT", "TRON", "TROFF", "ARRAY", "STRIG", "PEN", "COM", "TIMER"
  };

  /// <summary>An <c>IF</c> from one of its branches on: the condition's statements, then an if whose else holds the branches after it.</summary>
  private List<IrStmt> If(IReadOnlyList<PbIfBranch> branches, int index, IReadOnlyList<PbStatement>? otherwise) {
    var branch = branches[index];
    var condition = this.Condition(branch.Condition);
    var statements = this.TakePending();
    var then = new IrBlock(this.Block(branch.Body));
    IrBlock? rest = index + 1 < branches.Count ? new IrBlock(this.If(branches, index + 1, otherwise))
      : otherwise is { Count: > 0 } ? new IrBlock(this.Block(otherwise)) : null;
    statements.Add(new IrIf(condition, then, rest));
    return statements;
  }

  /// <summary><c>SELECT CASE</c> as a chain of ifs on the subject, evaluated once.</summary>
  private void Select(PbSelect select, List<IrStmt> into) {
    var subject = this.Subject(select.Subject, into);
    var branches = select.Cases.Select(arm => (Condition: (Func<IrExpr>)(() => this.Clauses(subject, arm.Clauses, select.At)), arm.Body)).ToList();
    if (branches.Count == 0) {
      into.AddRange(this.Block(select.Else ?? []));
      return;
    }

    into.AddRange(this.Chain(branches, 0, select.Else));
  }

  private List<IrStmt> Chain(List<(Func<IrExpr> Condition, IReadOnlyList<PbStatement> Body)> branches, int index, IReadOnlyList<PbStatement>? otherwise) {
    var condition = branches[index].Condition();
    var statements = this.TakePending();
    var then = new IrBlock(this.Block(branches[index].Body));
    IrBlock? rest = index + 1 < branches.Count ? new IrBlock(this.Chain(branches, index + 1, otherwise))
      : otherwise is { Count: > 0 } ? new IrBlock(this.Block(otherwise)) : null;
    statements.Add(new IrIf(condition, then, rest));
    return statements;
  }

  /// <summary>The subject of a <c>SELECT CASE</c>: a constant or a variable as it is, anything else in a temporary.</summary>
  private PbValue Subject(PbExpr expression, List<IrStmt> into) {
    var value = this.Expression(expression);
    if (value.Expr is IrConst or IrStrConst or IrLocalRef)
      return value;
    into.AddRange(this.TakePending());
    var temporary = this._scope.Temporary(value.Expr.Type);
    into.Add(new IrAssign(temporary, value.Expr));
    return new(new IrLocalRef(temporary), value.Type);
  }

  /// <summary>Whether the subject matches one of the clauses of a <c>CASE</c>.</summary>
  private IrExpr Clauses(PbValue subject, IReadOnlyList<PbCaseClause> clauses, PbAt at) {
    IrExpr? result = null;
    foreach (var clause in clauses) {
      var value = this.Expression(clause.Value);
      IrExpr test;
      if (clause.Upper is { } upper) {
        var top = this.Expression(upper);
        test = new IrBinary(IrBinaryOp.LogicalAnd, Truth(this.Operate(">=", subject, value, at), this), Truth(this.Operate("<=", subject, top, at), this));
      } else {
        test = Truth(this.Operate(clause.Relation ?? "=", subject, value, at), this);
      }

      result = result is null ? test : new IrBinary(IrBinaryOp.LogicalOr, result, test);
    }

    return result!;
  }

  /// <summary>The parts of a <c>FOR</c> loop: the counter, its start, and the limit and the step, evaluated once.</summary>
  private (PbPlace Counter, IrExpr Condition, IrStmt Step) ForParts(PbFor loop, List<IrStmt> into) {
    var counter = this.Target(loop.Counter);
    var type = counter.Type.Stored;
    if (!type.IsNumeric)
      throw this.Unresolved(loop.At, "the counter of a FOR loop is no number");
    this.Store(counter, this.Expression(loop.Start), loop.At, into);

    IrExpr Once(PbExpr expression) {
      var value = this.Converted(this.Expression(expression), type, expression.At);
      into.AddRange(this.TakePending());
      if (value is IrConst)
        return value;
      var temporary = this._scope.Temporary(type.Ir);
      into.Add(new IrAssign(temporary, value));
      return new IrLocalRef(temporary);
    }

    var limit = Once(loop.End);
    var step = loop.Step is { } written ? Once(written) : this.Converted(new(new IrConst(IrType.I16, 1), PbType.Integer), type, loop.At);
    IrExpr Compare(string op, IrExpr left, IrExpr right) => Truth(this.Operate(op, new(left, type), new(right, type), loop.At), this);
    IrExpr condition = Sign(step) switch {
      > 0 => Compare("<=", counter.Load(), limit),
      < 0 => Compare(">=", counter.Load(), limit),
      0 when step is IrConst => Compare("<=", counter.Load(), limit),
      _ => new IrBinary(IrBinaryOp.LogicalOr,
        new IrBinary(IrBinaryOp.LogicalAnd, Compare(">=", step, Zero(type.Ir)), Compare("<=", counter.Load(), limit)),
        new IrBinary(IrBinaryOp.LogicalAnd, Compare("<", step, Zero(type.Ir)), Compare(">=", counter.Load(), limit)))
    };
    // Under $ERROR NUMERIC a counter that passes the end of its type is error 6, else it wraps.
    var next = this.Converted(this.Operate("+", new(counter.Load(), type), new(step, type), loop.At), type, loop.At, this.Checks(PbChecks.Numeric) && type.IsInteger);
    return (counter, condition, counter.Store(next));
  }

  /// <summary>The sign of a constant step, 0 for one that is no constant or zero.</summary>
  private static int Sign(IrExpr step) => step switch {
    IrConst { Type.IsFloat: true } real => Math.Sign(real.Type == IrType.F32 ? BitConverter.Int32BitsToSingle((int)real.Value) : BitConverter.Int64BitsToDouble(real.Value)),
    IrConst integer => Math.Sign(integer.Value),
    _ => 0
  };

  private void For(PbFor loop, List<IrStmt> into) {
    var (_, condition, step) = this.ForParts(loop, into);
    this._loops.Add(new("FOR", false, 0, 0));
    List<IrStmt> body;
    try {
      body = this.Block(loop.Body);
    } finally {
      this._loops.RemoveAt(this._loops.Count - 1);
    }

    if (step is IrRefStore) {
      // The step of an IR for cannot write through a reference: the loop is a while with the step at its end.
      if (Walk(loop.Body).OfType<PbIterate>().Any())
        throw this.Unsupported(loop.At, "ITERATE in a FOR loop whose counter is a parameter");
      into.Add(new IrWhile(condition, new IrBlock([.. body, step])));
      return;
    }

    into.Add(new IrFor(condition, new IrBlock(body), new IrBlock([step])));
  }

  private IrExpr LoopCondition(PbDo loop) {
    var condition = this.Condition(loop.Condition!);
    return loop.Until ? Not(condition) : condition;
  }

  private static IrExpr Not(IrExpr condition) => condition switch {
    IrUnary { Op: IrUnaryOp.LogicalNot } not => not.Operand,
    IrBinary { Op: IrBinaryOp.Equal } binary when !binary.Left.Type.IsFloat => binary with { Op = IrBinaryOp.NotEqual },
    IrBinary { Op: IrBinaryOp.NotEqual } binary when !binary.Left.Type.IsFloat => binary with { Op = IrBinaryOp.Equal },
    IrBinary { Op: IrBinaryOp.Less } binary when !binary.Left.Type.IsFloat => binary with { Op = IrBinaryOp.GreaterOrEqual },
    IrBinary { Op: IrBinaryOp.LessOrEqual } binary when !binary.Left.Type.IsFloat => binary with { Op = IrBinaryOp.Greater },
    IrBinary { Op: IrBinaryOp.Greater } binary when !binary.Left.Type.IsFloat => binary with { Op = IrBinaryOp.LessOrEqual },
    IrBinary { Op: IrBinaryOp.GreaterOrEqual } binary when !binary.Left.Type.IsFloat => binary with { Op = IrBinaryOp.Less },
    _ => new IrUnary(IrUnaryOp.LogicalNot, condition)
  };

  private void Do(PbDo loop, List<IrStmt> into) {
    this._loops.Add(new("DO", false, 0, 0));
    try {
      if (loop.Condition is null) {
        into.Add(new IrWhile(Truth(true), new IrBlock(this.Block(loop.Body))));
        return;
      }

      // The statements a condition needs run each time it is tested.
      var tested = this.LoopCondition(loop);
      var condition = After(this.TakePending(), tested);
      var body = new IrBlock(this.Block(loop.Body));
      into.Add(loop.PreTest ? new IrWhile(condition, body) : new IrDoWhile(body, condition));
    } finally {
      this._loops.RemoveAt(this._loops.Count - 1);
    }
  }

  /// <summary><c>EXIT</c>: a return from the procedure, a break of a structured loop, a jump out of one taken apart.</summary>
  private IEnumerable<IrStmt> Exit(PbExit exit) {
    switch (exit.Kind) {
      case "SUB" or "FUNCTION" or "DEF":
        if (this._scope.IsMain)
          throw this.Unresolved(exit.At, $"EXIT {exit.Kind} outside a procedure");
        return [this.Leave(this._scope.Signature)];
      case "FOR" or "DO" or "IF" or "SELECT":
        var target = this._loops.LastOrDefault(loop => loop.Kind == exit.Kind) ?? throw this.Unresolved(exit.At, $"EXIT {exit.Kind} outside a {exit.Kind} block");
        return target.Flat ? this._machine!.Goto(target.Exit) : [new IrBreak()];
      default:
        throw this.Unsupported(exit.At, "EXIT " + exit.Kind);
    }
  }

  /// <summary><c>ITERATE</c>: the next pass of the loop.</summary>
  private IEnumerable<IrStmt> Iterate(PbIterate iterate) {
    var target = this._loops.LastOrDefault(loop => loop.Kind == iterate.Kind || (iterate.Kind.Length == 0 && loop.Kind is "FOR" or "DO"))
      ?? throw this.Unresolved(iterate.At, $"ITERATE {iterate.Kind} outside a loop");
    return target.Flat ? this._machine!.Goto(target.Continue) : [new IrContinue()];
  }

  private void Shift(PbShift shift, List<IrStmt> into) {
    var place = this.Target(shift.Target);
    var type = place.Type.Stored;
    if (!type.IsInteger)
      throw this.Unresolved(shift.At, $"{(shift.Rotate ? "ROTATE" : "SHIFT")} takes an integer variable");
    var count = this.Index(shift.Count);
    var value = new PbValue(place.Load(), type);
    IrExpr result;
    var bits = type.Ir.Bits;
    var unsigned = bits switch { 8 => IrType.U8, 16 => IrType.U16, 32 => IrType.U32, _ => IrType.I64 };
    // the bits of the variable as an unsigned number, which SHIFT RIGHT and ROTATE move
    var pattern = Widen(new(type.Ir == unsigned ? value.Expr : new IrConvert(unsigned, value.Expr), type), IrType.I64);
    if (shift.Left && !shift.Rotate) {
      result = new IrBinary(IrBinaryOp.ShiftLeft, Widen(value, IsNarrow(type) ? IrType.I32 : IrType.I64), count);
    } else if (!shift.Rotate) {
      // SHIFT RIGHT is logical whatever the variable's sign, as PowerBASIC's SHR is
      // (Hawkynt/PB-Compiler@8e2e306416a9cc53b55e049126cdb5bb4563e66e, Ir/IrLowering.cs, LowerShift; LGPL-3.0-or-later)
      result = new IrBinary(IrBinaryOp.ShiftRightLogical, pattern, count);
    } else {
      var amount = new IrBinary(IrBinaryOp.Remainder, count, Int32(bits));
      var back = new IrBinary(IrBinaryOp.Subtract, Int32(bits), amount);
      var (first, second) = shift.Left ? (amount, (IrExpr)back) : (back, amount);
      result = new IrBinary(IrBinaryOp.Or, new IrBinary(IrBinaryOp.ShiftLeft, pattern, first), new IrBinary(IrBinaryOp.ShiftRightLogical, pattern, second));
    }

    into.AddRange(this.TakePending());
    into.Add(place.Store(result.Type == type.Ir ? result : new IrConvert(type.Ir, result)));
  }

  #endregion

  #region Statements taken apart

  /// <summary>A statement of a state machine: lowered structured in the current section unless a jump leaves or enters it.</summary>
  private void Flat(PbStatement statement) {
    if (!this.TrapStatement(statement))
      this.FlatStatement(statement);
  }

  /// <summary>A statement of a state machine, without the record of where it starts; in a body that handles errors every block is taken apart, so that each statement in it is recorded.</summary>
  private void FlatStatement(PbStatement statement) {
    var machine = this._machine!;
    if (!MustFlatten(statement) && !(this._trap is not null && statement is PbIf or PbSelect or PbFor or PbDo)) {
      this.Lower(statement, machine.Here);
      return;
    }

    var at = statement.At;
    this._current = at;
    switch (statement) {
      case PbLabel label:
        machine.Place(this.LabelId(label.Name, at));
        machine.Here.AddRange(this.LineLabel(label.Name));
        break;
      case PbOnError or PbResume or PbExitFar { Label: not null }:
        this.FlatTrap(statement);
        break;
      case PbGoTo jump:
        machine.Jump(this.LabelId(jump.Label, at));
        break;
      case PbGoSub call: {
        var back = machine.NewId();
        var target = this.LabelId(call.Label, at);
        machine.Here.AddRange(this.Push(back));
        machine.Jump(target);
        machine.Place(back);
        break;
      }

      case PbReturn: {
        var (stack, depth) = this.ReturnStack();
        machine.End([
          new IrAssign(depth, new IrBinary(IrBinaryOp.Subtract, new IrLocalRef(depth), Int32(1))),
          new IrAssign(machine.State, new IrArrayLoad(new IrLocalRef(stack), new IrLocalRef(depth))),
          new IrContinue()
        ]);
        break;
      }

      case PbJumpTo jump:
        this.JumpTo(jump, machine);
        break;

      case PbOnJump jump: {
        var here = machine.Here;
        var selector = this.Converted(this.Expression(jump.Selector), PbType.Long, at);
        here.AddRange(this.TakePending());
        var temporary = this._scope.Temporary(IrType.I32);
        here.Add(new IrAssign(temporary, selector));
        var back = jump.GoSub ? machine.NewId() : -1;
        for (var index = 0; index < jump.Labels.Count; ++index) {
          var target = this.LabelId(jump.Labels[index], at);
          IrStmt[] go = jump.GoSub ? [.. this.Push(back), .. machine.Goto(target)] : machine.Goto(target);
          here.Add(new IrIf(new IrBinary(IrBinaryOp.Equal, new IrLocalRef(temporary), Int32(index + 1)), new IrBlock(go), null));
        }

        if (jump.GoSub)
          machine.Place(back);
        break;
      }

      case PbIf conditional: {
        var end = machine.NewId();
        this._loops.Add(new("IF", true, end, end));
        try {
          foreach (var branch in conditional.Branches) {
            var next = machine.NewId();
            var condition = this.Condition(branch.Condition);
            var here = machine.Here;
            here.AddRange(this.TakePending());
            here.Add(new IrIf(Not(condition), new IrBlock(machine.Goto(next)), null));
            foreach (var inner in branch.Body)
              this.Flat(inner);
            machine.Jump(end);
            machine.Place(next);
          }

          foreach (var inner in conditional.Else ?? [])
            this.Flat(inner);
        } finally {
          this._loops.RemoveAt(this._loops.Count - 1);
        }

        machine.Place(end);
        break;
      }

      case PbSelect select: {
        var end = machine.NewId();
        var subject = this.Subject(select.Subject, machine.Here);
        this._loops.Add(new("SELECT", true, end, end));
        try {
          foreach (var arm in select.Cases) {
            var next = machine.NewId();
            var condition = this.Clauses(subject, arm.Clauses, at);
            var here = machine.Here;
            here.AddRange(this.TakePending());
            here.Add(new IrIf(Not(condition), new IrBlock(machine.Goto(next)), null));
            foreach (var inner in arm.Body)
              this.Flat(inner);
            machine.Jump(end);
            machine.Place(next);
          }

          foreach (var inner in select.Else ?? [])
            this.Flat(inner);
        } finally {
          this._loops.RemoveAt(this._loops.Count - 1);
        }

        machine.Place(end);
        break;
      }

      case PbFor loop: {
        var (top, next, end) = (machine.NewId(), machine.NewId(), machine.NewId());
        var (_, condition, step) = this.ForParts(loop, machine.Here);
        machine.Place(top);
        machine.Here.Add(new IrIf(Not(condition), new IrBlock(machine.Goto(end)), null));
        this.FlatBody(new("FOR", true, end, next), loop.Body);
        machine.Place(next);
        machine.Here.Add(step);
        machine.Jump(top);
        machine.Place(end);
        break;
      }

      case PbDo loop: {
        var (top, next, end) = (machine.NewId(), machine.NewId(), machine.NewId());
        machine.Place(top);
        if (loop.PreTest && loop.Condition is not null) {
          var condition = this.LoopCondition(loop);
          var here = machine.Here;
          here.AddRange(this.TakePending());
          here.Add(new IrIf(Not(condition), new IrBlock(machine.Goto(end)), null));
        }

        this.FlatBody(new("DO", true, end, next), loop.Body);
        machine.Place(next);
        if (!loop.PreTest && loop.Condition is not null) {
          var condition = this.LoopCondition(loop);
          var here = machine.Here;
          here.AddRange(this.TakePending());
          here.Add(new IrIf(condition, new IrBlock(machine.Goto(top)), null));
          machine.Place(end);
        } else {
          machine.Jump(top);
          machine.Place(end);
        }

        break;
      }

      case PbExit or PbIterate:
        machine.End(statement is PbExit exit ? this.Exit(exit) : this.Iterate((PbIterate)statement));
        break;
      default:
        throw this.Unsupported(at, statement.GetType().Name);
    }
  }

  private void FlatBody(PbLoopContext context, IReadOnlyList<PbStatement> body) {
    this._loops.Add(context);
    try {
      foreach (var inner in body)
        this.Flat(inner);
    } finally {
      this._loops.RemoveAt(this._loops.Count - 1);
    }
  }

  /// <summary>The stack <c>GOSUB</c> pushes the section it returns to on, of the function, made on its first use.</summary>
  private (IrLocal Stack, IrLocal Depth) ReturnStack() {
    var machine = this._machine!;
    if (machine.Returns is { } returns)
      return returns;
    var type = IrType.Array(IrType.I32);
    var stack = this._scope.NewLocal("PlyReturns", type, new IrNewArray(type, Int32(256)));
    var depth = this._scope.NewLocal("PlyDepth", IrType.I32, Int32(0));
    machine.Returns = (stack, depth);
    return (stack, depth);
  }

  private IrStmt[] Push(int back) {
    var (stack, depth) = this.ReturnStack();
    return [
      new IrStore(new IrLocalRef(stack), new IrLocalRef(depth), Int32(back)),
      new IrAssign(depth, new IrBinary(IrBinaryOp.Add, new IrLocalRef(depth), Int32(1)))
    ];
  }

  #endregion

  #region Arrays

  /// <summary>
  /// A new array of elements of a type, each with its first value: zero, or of strings an empty or a
  /// fixed one, which the IR makes through <c>PlyNewStrings</c> - it creates no array of strings without them.
  /// </summary>
  private IrExpr NewStorage(PbType element, IrExpr length) {
    var type = IrType.Array(element.Ir);
    if (!element.IsString)
      return new IrNewArray(type, length);
    if (length is IrConst { Value: <= 0 })
      return Intrinsic(IrIntrinsicOp.ArrayOf, type);
    this._newStrings ??= this.ModuleName("PlyNewStrings");
    return new IrCall(this._newStrings, type, [length, new IrStrConst(element.Kind == PbKind.Fixed ? new string('\0', element.Length) : "")]);
  }

  private string? _newStrings;

  /// <summary><c>PlyNewStrings(n, fill)</c>: a new array of <c>n</c> strings, each <c>fill</c>; pure, so that a global's initializer may call it.</summary>
  private IrFunction NewStringsFunction(string name) {
    var length = new IrLocal("n", IrType.I32);
    var fill = new IrLocal("fill", IrType.String);
    var items = new IrLocal("items", IrType.Array(IrType.String));
    var index = new IrLocal("i", IrType.I32);
    var type = IrType.Array(IrType.String);
    return new IrFunction(name, false, type, [length, fill], [items, index], new IrBlock([
      new IrIf(new IrBinary(IrBinaryOp.LessOrEqual, new IrLocalRef(length), Int32(0)), new IrBlock([new IrReturn(Intrinsic(IrIntrinsicOp.ArrayOf, type))]), null),
      // n - 1 separators split into n empty strings
      new IrDeclare(items, Intrinsic(IrIntrinsicOp.StrSplit, type,
        Intrinsic(IrIntrinsicOp.StrRepeat, IrType.String, new IrStrConst(","), new IrBinary(IrBinaryOp.Subtract, new IrLocalRef(length), Int32(1))), new IrStrConst(","), Int32(-1))),
      new IrIf(Intrinsic(IrIntrinsicOp.StrEquals, IrType.Bool, new IrLocalRef(fill), new IrStrConst("")), new IrBlock([new IrReturn(new IrLocalRef(items))]), null),
      new IrDeclare(index, Int32(0)),
      new IrFor(new IrBinary(IrBinaryOp.Less, new IrLocalRef(index), new IrLocalRef(length)),
        new IrBlock([new IrStore(new IrLocalRef(items), new IrLocalRef(index), new IrLocalRef(fill))]),
        new IrBlock([new IrAssign(index, new IrBinary(IrBinaryOp.Add, new IrLocalRef(index), Int32(1)))])),
      new IrReturn(new IrLocalRef(items))
    ]));
  }

  /// <summary>The statements that give every element of an array of strings its first value again; none for numbers, which <c>ERASE</c> fills with zero.</summary>
  private List<IrStmt> Fill(PbArray array, PbAt at) {
    if (array.Fields is not null)
      return [.. array.Leaves.SelectMany(leaf => this.Fill(leaf, at))];
    if (array.Element.IsNumeric)
      return [];
    var index = this._scope.Temporary(IrType.I32);
    var storage = array.Storage.Load();
    return [
      new IrAssign(index, Int32(0)),
      new IrFor(new IrBinary(IrBinaryOp.Less, new IrLocalRef(index), new IrArrayLength(storage)),
        new IrBlock([new IrStore(storage, new IrLocalRef(index), this.DefaultValue(array.Element, at))]),
        new IrBlock([new IrAssign(index, new IrBinary(IrBinaryOp.Add, new IrLocalRef(index), Int32(1)))]))
    ];
  }

  /// <summary><c>DIM</c> of a dynamic array allocates it; <c>REDIM</c> allocates it anew, <c>PRESERVE</c> keeping the elements that fit.</summary>
  private void Dim(PbDim dim, List<IrStmt> into) {
    foreach (var variable in dim.Variables) {
      if (variable.Initializer is { } initializer) {
        // pb36's DIM x [AS type] = value (#4143): the scope has declared the variable, here it takes its value
        if (variable.Type is { IsNullable: true } && this.ConstructedBy(initializer) is { } constructed)
          throw this.Unresolved(variable.At, $"{constructed.Name}(...) constructs a {constructed.Name}, but the AS clause of {variable.Name} names another type: write DIM {variable.Name} = {constructed.Name}(...)");
        this.Lower(new PbAssign(new PbName(variable.Name, variable.Suffix, variable.At), initializer, variable.At), into);
        continue;
      }

      if (dim.Kind == PbDeclareKind.Shared || !(variable.IsArray || dim.Kind == PbDeclareKind.ReDim) || variable.Bounds.Count == 0)
        continue;
      var array = (variable.Type is null ? this.ArrayOf(variable.Name, variable.Suffix) : this._scope.Arrays.GetValueOrDefault(PbScope.Key(variable.Name, this.TypeOf(variable.Name, variable.Suffix, variable.Type, variable.At)))) ?? throw this.Unresolved(variable.At, $"the array '{variable.Name}' is not declared");
      if (array.Variables is not { } bounds)
        continue;
      if (array is { Segment: not null, Allocated: false } && dim.Segment is null)
        throw this.Unsupported(variable.At, "REDIM of an array laid over memory with DIM AT");
      if (array.Allocated && dim.Preserve)
        throw this.Unsupported(variable.At, "REDIM PRESERVE of an array an element of which the program takes the address of");
      if (variable.Bounds.Count != array.Rank)
        throw this.Unresolved(variable.At, $"the array '{variable.Name}' has {array.Rank} dimension(s), not {variable.Bounds.Count}");
      var expanded = this._virtualArrays.Contains(array);
      if (expanded)
        into.Add(this.Expanded("PlyEmsGive", array));

      for (var dimension = 0; dimension < array.Rank; ++dimension) {
        var bound = variable.Bounds[dimension];
        var lower = bound.Lower is { } written ? this.Index(written) : Int32(this.BaseOf(dim));
        var upper = this.Index(bound.Upper);
        into.AddRange(this.TakePending());
        if (dim.Preserve && dimension < array.Rank - 1)
          (lower, upper) = this.KeptBounds(array, bounds[dimension], lower, upper, into);
        into.Add(bounds[dimension].Lower.Store(lower));
        into.Add(bounds[dimension].Upper.Store(upper));
      }

      var length = array.Bounds.Select(pair => Length(pair.Lower, pair.Upper)).Aggregate(Multiply);
      if (array.Segment is { } segment) {
        var at = dim.Segment is { } laid ? this.Converted(this.Expression(laid), PbType.Long, dim.At) : this.Allocation(array, length);
        into.AddRange(this.TakePending());
        into.Add(segment.Store(at));
        continue;
      }

      foreach (var leaf in array.Leaves)
        this.Allocate(leaf, length, dim.Preserve, variable.At, into);
      if (expanded)
        into.Add(this.Expanded("PlyEmsTake", array));
    }
  }

  /// <summary>
  /// The bounds <c>REDIM PRESERVE</c> gives a dimension that is not the last, in temporaries: an array that
  /// has elements keeps them, else it is error 9, as PowerBASIC lets <c>PRESERVE</c> change the last
  /// dimension only.
  /// </summary>
  private (IrExpr Lower, IrExpr Upper) KeptBounds(PbArray array, (PbSlot Lower, PbSlot Upper) old, IrExpr lower, IrExpr upper, List<IrStmt> into) {
    var (newLower, newUpper) = (this._scope.Temporary(IrType.I32), this._scope.Temporary(IrType.I32));
    into.Add(new IrAssign(newLower, lower));
    into.Add(new IrAssign(newUpper, upper));
    var changed = new IrBinary(IrBinaryOp.LogicalOr,
      new IrBinary(IrBinaryOp.NotEqual, old.Lower.Load(), new IrLocalRef(newLower)), new IrBinary(IrBinaryOp.NotEqual, old.Upper.Load(), new IrLocalRef(newUpper)));
    var filled = new IrBinary(IrBinaryOp.Greater, new IrArrayLength(array.Leaves.First().Storage.Load()), Int32(0));
    into.Add(new IrIf(new IrBinary(IrBinaryOp.LogicalAnd, filled, changed),
      new IrBlock([new IrExprStmt(this.CallHelper("PlyError", new PbValue(Int32(9), PbType.Long)).Expr)]), null));
    return (new IrLocalRef(newLower), new IrLocalRef(newUpper));
  }

  private void Allocate(PbArray array, IrExpr length, bool preserve, PbAt at, List<IrStmt> into) {
    {
      var storageType = IrType.Array(array.Element.Ir);
      if (preserve) {
        var old = this._scope.Temporary(storageType);
        var index = this._scope.Temporary(IrType.I32);
        into.Add(new IrAssign(old, array.Storage.Load()));
        into.Add(array.Storage.Store(this.NewStorage(array.Element, length)));
        var storage = array.Storage.Load();
        into.Add(new IrAssign(index, Int32(0)));
        into.Add(new IrFor(
          new IrBinary(IrBinaryOp.LogicalAnd, new IrBinary(IrBinaryOp.Less, new IrLocalRef(index), new IrArrayLength(storage)), new IrBinary(IrBinaryOp.Less, new IrLocalRef(index), new IrArrayLength(new IrLocalRef(old)))),
          new IrBlock([new IrStore(storage, new IrLocalRef(index), new IrArrayLoad(new IrLocalRef(old), new IrLocalRef(index)))]),
          new IrBlock([new IrAssign(index, new IrBinary(IrBinaryOp.Add, new IrLocalRef(index), Int32(1)))])));
      } else {
        into.Add(array.Storage.Store(this.NewStorage(array.Element, length)));
      }
    }
  }

  /// <summary><c>ERASE</c>: a dynamic array is freed, a static one's elements set to their first values.</summary>
  private void Erase(PbErase erase, List<IrStmt> into) {
    foreach (var name in erase.Names) {
      var array = this.ArrayOf(name.Name, name.Suffix) ?? throw this.Unresolved(erase.At, $"ERASE names '{name.Name}{name.Suffix}', which is no array");
      // ERASE of an array laid over memory unmaps it: the memory is not the program's to free or to zero;
      // one that lies in memory for its address gets zeroed bytes of its own
      if (array.Segment is { } segment) {
        into.Add(segment.Store(array.Allocated ? this.Allocation(array, array.Bounds.Select(pair => Length(pair.Lower, pair.Upper)).Aggregate(Multiply)) : Int32(0)));
        continue;
      }
      if (array.Variables is { } bounds) {
        if (this._virtualArrays.Contains(array))
          into.Add(this.Expanded("PlyEmsGive", array));
        foreach (var leaf in array.Leaves)
          into.Add(leaf.Storage.Store(this.NewStorage(leaf.Element, Int32(0))));
        foreach (var (lower, upper) in bounds) {
          into.Add(lower.Store(Int32(0)));
          into.Add(upper.Store(Int32(-1)));
        }

        continue;
      }

      foreach (var leaf in array.Leaves) {
        if (leaf.Element.IsNumeric)
          into.Add(new IrExprStmt(Intrinsic(IrIntrinsicOp.ArrayFill, IrType.Void, leaf.Storage.Load(), Zero(leaf.Element.Ir))));
        else
          into.AddRange(this.Fill(leaf, erase.At));
      }
    }
  }

  #endregion

  #region DATA

  /// <summary>The items of every <c>DATA</c> of the program in order, and the item each label is followed by.</summary>
  private readonly List<string> _data = [];

  private readonly Dictionary<string, int> _dataLabels = new(StringComparer.OrdinalIgnoreCase);

  private IrModuleConst? _dataTable;

  private PbSlot? _dataPointer;

  private PbSlot DataPointer => this._dataPointer ??= this.NewGlobal("PlyDataNext", PbType.Long, Int32(0));

  private void CollectData(IReadOnlyList<PbStatement> statements) {
    foreach (var statement in statements.SelectMany(statement => statement is PbProcedure procedure ? Walk(procedure.Body) : Walk([statement]))) {
      if (statement is PbLabel label)
        this._dataLabels.TryAdd(label.Name, this._data.Count);
      else if (statement is PbData data)
        this._data.AddRange(data.Items.Select(item => item.Text));
    }

    if (this._data.Count > 0)
      this._dataTable = IrModuleConst.OfStrings(this.ModuleName("PlyData"), IrType.Array(IrType.String), [.. this._data]);
  }

  /// <summary><c>READ</c>: the next items of the <c>DATA</c>, a number read from its text as <c>VAL</c> reads it.</summary>
  private void Read(PbRead read, List<IrStmt> into) {
    var table = this._dataTable ?? throw this.Unresolved(read.At, "READ without DATA");
    foreach (var target in read.Targets) {
      var place = this.Target(target);
      // past the last item is error 4, and the target keeps its value
      into.Add(new IrIf(new IrBinary(IrBinaryOp.GreaterOrEqual, this.DataPointer.Load(), Int32(this._data.Count)),
        new IrBlock([new IrExprStmt(this.CallHelper("PlyError", new PbValue(Int32(4), PbType.Long)).Expr)]), null));
      var item = new PbValue(new IrArrayLoad(new IrConstRef(table), this.DataPointer.Load()), PbType.String);
      var value = place.Type.IsString ? item : this.CallHelper("PlyVal", item);
      this.Store(place, value, read.At, into);
      into.Add(this.DataPointer.Store(new IrBinary(IrBinaryOp.Add, this.DataPointer.Load(), Int32(1))));
    }
  }

  #endregion

}
