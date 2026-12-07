using System;
using System.Collections.Generic;
using System.Linq;
using Polypiler.Core.Frontends.VisualBasic.Parsing;
using Polypiler.Core.IR;

namespace Polypiler.Core.Frontends.VisualBasic.Lowering;

internal sealed partial class VbaLowerer {

  /// <summary>A variable of the procedure: a local, a parameter or the function's result.</summary>
  private sealed record Variable(IrLocal Local, VbaType Type, bool IsParameter) {

    /// <summary>The kinds the variable may hold when it is a <c>Variant</c>, of a fixed type or dynamic; none for a typed one.</summary>
    public VbaTags Tags { get; init; }

    /// <summary>Whether the source declares the variable an array, <c>Dim b()</c> or <c>Dim b(n)</c>.</summary>
    public bool IsDeclaredArray { get; init; }

  }

  /// <summary>The module's variables the source declares arrays, <c>Dim g()</c> or <c>Dim g(n)</c>.</summary>
  private readonly HashSet<string> _moduleArrays = new(StringComparer.OrdinalIgnoreCase);

  /// <summary>The locals the source declares arrays, by the declaration: the split of the webs makes new ones.</summary>
  private readonly HashSet<VbaVariable> _declaredArrays = new(ReferenceEqualityComparer.Instance);

  private readonly Dictionary<string, Variable> _locals = new(StringComparer.OrdinalIgnoreCase);
  private readonly Dictionary<string, VbaValue> _localConstants = new(StringComparer.OrdinalIgnoreCase);
  private readonly List<IrLocal> _declared = [];
  private readonly Stack<string> _loops = new();
  private List<IrStmt> _pending = [];
  /// <summary>The handling of an error of the VBScript statements being lowered under <c>On Error Resume Next</c>, or <see langword="null"/>.</summary>
  private IReadOnlyList<IrStmt>? _resuming;
  private IrLocal? _result;
  private string _procedure = "";
  private int _temporaries;

  private void BeginProcedure(string name) {
    this._procedure = name;
    this._calls.Clear();
    this._locals.Clear();
    this._fixedArrays.Clear();
    this._allocated.Clear();
    this._localConstants.Clear();
    this._declared.Clear();
    this._loops.Clear();
    this._pending = [];
    this._resuming = null;
    this._result = null;
    this._temporaries = 0;
    this._class = null;
    this._me = null;
  }

  /// <summary>A new local for an intermediate value, declared where the statement that needs it is.</summary>
  private IrLocal Temporary(IrType type, IrExpr value) {
    var local = new IrLocal($"ply{++this._temporaries}", type);
    this._declared.Add(local);
    this._pending.Add(new IrDeclare(local, value));
    return local;
  }

  private IrFunction LowerProcedure(VbaProcedure procedure, Signature signature) {
    this.BeginProcedure(procedure.Name);
    var parameters = new List<IrLocal>();
    for (var index = 0; index < signature.Parameters.Count; ++index) {
      var (name, type, _, _, _) = signature.Parameters[index];
      var local = new IrLocal(name, type.Ir);
      parameters.Add(local);
      // A parameter declared Variant that a clone types keeps the arithmetic of a Variant.
      var tags = type.IsVariant ? this.Outside : index < signature.DeclaredVariant.Count && signature.DeclaredVariant[index] ? TagOf(type.Kind) : VbaTags.None;
      if (!this._locals.TryAdd(name, new(local, type, true) { Tags = tags }))
        throw this.Unresolved(procedure.Line, $"the parameter '{name}' is declared twice");
    }

    // A parameter passed by reference leaves its value in the procedure's outputs, which the caller writes back.
    var writeBacks = new List<IrStmt>();
    for (var index = 0; index < signature.Parameters.Count; ++index)
      if (signature.ByReferenceAt(index))
        writeBacks.Add(new IrStore(new IrGlobalRef(this.Outputs(procedure)), I32(index), this.Box(new(new IrLocalRef(parameters[index]), signature.Parameters[index].Type), procedure.Line)));

    foreach (var (name, type, byVal, _, _) in signature.Parameters.Where((_, index) => !signature.ByReferenceAt(index)))
      if (!byVal && Assigns(procedure.Body, name, !type.IsArray && !this.Script))
        throw this.Unsupported(procedure.Line, $"the parameter '{name}' of '{procedure.Name}', passed by reference and {(type.IsArray ? "resized" : "assigned")} - the IR passes values; declare it ByVal or return the value");

    var prologue = new List<IrStmt>(this.EnterClass(procedure.Name, parameters));
    this._returns = signature.Returns;
    if (signature.Returns is { } returns) {
      // A result declared Variant is a local of the inference: a fixed type where it has one kind.
      var (type, tags) = signature.DeclaredVariantResult && this._inference?.Candidates.Contains(procedure.ResultName) == true ? this.VariantLocal(procedure.ResultName)
        : (returns, returns.IsVariant ? this.Outside : VbaTags.None);
      this._result = new IrLocal(procedure.ResultName, type.Ir);
      this._locals[procedure.ResultName] = new(this._result, type, false) { Tags = tags };
      this._declared.Add(this._result);
      prologue.Add(new IrDeclare(this._result, this.Default(type, procedure.Line)));
    }

    // Every variable a procedure declares exists, with its initial value, from its first statement on.
    foreach (var dim in Dims(procedure.Body)) {
      foreach (var variable in dim.Variables) {
        var type = this.VariableType(variable, false, procedure.Body);
        if (this._locals.ContainsKey(variable.Name))
          throw this.Unresolved(variable.Line, $"the variable '{variable.Name}' is declared twice");

        var tags = VbaTags.None;
        if (type.IsVariant)
          (type, tags) = this.VariantLocal(variable.Name);
        var local = new IrLocal(variable.Name, type.Ir);
        this._locals[variable.Name] = new(local, type, false) { Tags = tags, IsDeclaredArray = this._declaredArrays.Contains(variable) };
        if (type.IsArray && !variable.IsDynamicArray && variable.Bounds.Count > 0)
          this._fixedArrays.Add(variable.Name);
        this._declared.Add(local);
        this._pending = [];
        var initial = this.Initial(variable, type);
        prologue.AddRange(this._pending);
        this._pending = [];
        prologue.Add(new IrDeclare(local, initial));
      }
    }

    prologue.AddRange(this.DeclareAllocated(procedure));
    // A parameter the procedure may release tells the call whether it leaves the array released (#1914).
    for (var index = 0; index < signature.Parameters.Count; ++index)
      if (this.Releases(procedure.Name, index) && signature.ByReferenceAt(index) && this._allocated.TryGetValue(signature.Parameters[index].Name, out var allocated))
        writeBacks.Add(new IrStore(new IrGlobalRef(this.Released(procedure.Name)), I32(index), new IrConditional(new IrLocalRef(allocated), I32(0), I32(1))));
    var body = this.TopLevel(procedure.Body);
    if (this._result is not null)
      body.Add(this.Return());
    // However the procedure ends, the outputs get the values of its parameters.
    var statements = new List<IrStmt>([.. prologue, .. writeBacks.Count == 0 ? body : [new IrTry(new IrBlock(body), [], new IrBlock(writeBacks))]]);
    var returnType = signature.Returns?.Ir ?? IrType.Void;
    return new IrFunction(signature.Name, signature.IsPublic && !this._raw, returnType, parameters, [.. this._declared.Distinct()], new IrBlock(statements));
  }

  /// <summary>The type the function returns, which its result is converted to.</summary>
  private VbaType? _returns;

  /// <summary>The return of a function's result: a read of it, converted to the type the function returns.</summary>
  private IrStmt Return() {
    var saved = this._pending;
    this._pending = [];
    var value = this.Name(new VbaName(this._result!.Name, "", 0));
    var returned = this.Coerce(value, this._returns!, 0);
    var statements = this._pending;
    this._pending = saved;
    return statements.Count == 0 ? new IrReturn(returned) : new IrBlock([.. statements, new IrReturn(returned)]);
  }

  /// <summary>The initial value of a declared variable: a fixed array has its elements, of the defaults of their type.</summary>
  private IrExpr Initial(VbaVariable variable, VbaType type) {
    if (!type.IsArray || variable.Bounds.Count == 0)
      return this.Default(type, variable.Line);

    if (type.Extents is { } extents)
      return NewArray(type, new IrConst(IrType.I32, extents.Aggregate(1L, (product, extent) => product * extent)));
    var upper = this.ConstantValue(variable.Bounds[0].Upper, variable.Line);
    var length = upper - type.LowerBound + 1;
    if (length < 1)
      throw this.Unresolved(variable.Line, $"the array '{variable.Name}' has an upper bound below its lower bound");
    return NewArray(type, new IrConst(IrType.I32, length));
  }

  /// <summary>A new array of a length: its elements are the defaults of their type, zero and False, as Visual Basic's are.</summary>
  private static IrExpr NewArray(VbaType type, IrExpr length) => new IrNewArray(type.Ir, length);

  /// <summary>Every <c>Dim</c> of a body, also those in its blocks.</summary>
  private static IEnumerable<VbaDim> Dims(IReadOnlyList<VbaStatement> body) {
    foreach (var statement in body) {
      if (statement is VbaDim dim)
        yield return dim;
      foreach (var block in Blocks(statement))
        foreach (var inner in Dims(block))
          yield return inner;
    }
  }

  private static IEnumerable<IReadOnlyList<VbaStatement>> Blocks(VbaStatement statement) => statement switch {
    VbaIf conditional => [.. conditional.Branches.Select(branch => branch.Body), .. conditional.Else is { } otherwise ? [otherwise] : Array.Empty<IReadOnlyList<VbaStatement>>()],
    VbaSelect select => [.. select.Cases.Select(section => section.Body), .. select.Else is { } otherwise ? [otherwise] : Array.Empty<IReadOnlyList<VbaStatement>>()],
    VbaFor loop => [loop.Body],
    VbaForEach each => [[each.Hold, each.Loop]],
    VbaDo loop => [loop.Body],
    _ => []
  };

  /// <summary>Whether a body assigns a variable (as a whole, or a field of it when <paramref name="fields"/> is set), resizes or erases it, or counts a loop with it.</summary>
  private static bool Assigns(IReadOnlyList<VbaStatement> body, string name, bool fields) {
    bool Root(VbaExpr target) => target switch {
      VbaName named => string.Equals(named.Name, name, StringComparison.OrdinalIgnoreCase),
      VbaMember member => fields && Root(member.Target),
      VbaCall call => fields && call.Target is VbaMember && Root(call.Target),
      _ => false
    };

    foreach (var statement in body) {
      var hit = statement switch {
        VbaAssign assign => Root(assign.Target) || assign.Target is VbaMember && fields && Root(assign.Target),
        VbaSet set => Root(set.Target),
        VbaFor loop => string.Equals(loop.Variable, name, StringComparison.OrdinalIgnoreCase),
        VbaReDim redim => redim.Items.Any(item => item.Target is VbaName named && string.Equals(named.Name, name, StringComparison.OrdinalIgnoreCase)),
        VbaErase erase => erase.Targets.Any(target => target is VbaName named && string.Equals(named.Name, name, StringComparison.OrdinalIgnoreCase)),
        _ => false
      };
      if (hit || Blocks(statement).Any(block => Assigns(block, name, fields)))
        return true;
    }

    return false;
  }

  #region Error handling

  /// <summary>The exception classes a handler tells apart, with the number <c>Err.Number</c> reads for each; the last catches every other.</summary>
  private static readonly (IrClassType Class, int Number)[] _errors = [
    (IrExceptionClass.DivideByZeroException, 11),
    (IrExceptionClass.OverflowException, 6),
    (IrExceptionClass.IndexOutOfRangeException, 9),
    (IrExceptionClass.InvalidCastException, 13),
    (IrExceptionClass.NullReferenceException, 91),
    (IrExceptionClass.ArgumentException, 5),
    (IrExceptionClass.InvalidOperationException, 94),
    (IrExceptionClass.Exception, 5)
  ];

  /// <summary>The exception class <c>Err.Raise</c> and <c>Error</c> throw for an error number, or <see langword="null"/> for a number the IR has no class of.</summary>
  private static IrClassType? ClassOf(long number) => number switch {
    11 => IrExceptionClass.DivideByZeroException,
    6 => IrExceptionClass.OverflowException,
    9 => IrExceptionClass.IndexOutOfRangeException,
    13 => IrExceptionClass.InvalidCastException,
    91 => IrExceptionClass.NullReferenceException,
    5 => IrExceptionClass.ArgumentException,
    94 => IrExceptionClass.InvalidOperationException,
    _ => null
  };

  /// <summary>The throw of a library exception, as a trap of the IR is.</summary>
  private static IrStmt Throw(IrClassType type) => new IrThrow(New(type));

  private static IrNew New(IrClassType type) => new(IrType.Object(type), IrExceptionClass.Constructor(type, 0), []);

  /// <summary>The catch clauses of a handler: each sets <c>Err.Number</c> and then runs what follows.</summary>
  private List<IrCatch> Catches(IReadOnlyList<IrStmt> then)
    => [.. _errors.Select(error => new IrCatch(error.Class, null, null, new IrBlock([this.Caught(error.Class, error.Number), .. then])))];

  /// <summary>
  /// The statements of a procedure's body with its error handling: <c>On Error GoTo label</c> with the
  /// handler after the label at the end of the procedure, as a try whose catch clauses set
  /// <c>Err.Number</c> and fall into the handler; a handler that ends with <c>Resume Next</c>, and
  /// <c>On Error Resume Next</c>, as a try around every statement that follows. <c>On Error GoTo 0</c>
  /// ends either; every <c>On Error</c> clears <c>Err</c>.
  /// </summary>
  private List<IrStmt> TopLevel(IReadOnlyList<VbaStatement> body) {
    var result = new List<IrStmt>();
    var resumeNext = false;
    for (var index = 0; index < body.Count; ++index) {
      var statement = body[index];
      if (statement is VbaOnError onError) {
        result.Add(this.SetErr(0));
        if (onError.Label is null) {
          resumeNext = true;
          continue;
        }

        resumeNext = false;
        if (onError.Label == "0")
          continue;

        var label = body.Skip(index + 1).Select((candidate, offset) => (candidate, offset)).FirstOrDefault(pair => pair.candidate is VbaLabel found && string.Equals(found.Name, onError.Label, StringComparison.OrdinalIgnoreCase));
        if (label.candidate is null)
          throw this.Unsupported(onError.Line, $"On Error GoTo {onError.Label} without the label {onError.Label} later at the level of the procedure");

        var guarded = body.Skip(index + 1).Take(label.offset).ToList();
        var handler = body.Skip(index + 2 + label.offset).ToList();
        if (guarded.Any(inner => inner is VbaOnError or VbaLabel))
          throw this.Unsupported(guarded.First(inner => inner is VbaOnError or VbaLabel).Line, "a second On Error or a label before the handler of On Error GoTo");

        result.AddRange(this.Handled(guarded, handler, onError.Line));
        return result;
      }

      if (this._inference is { } inference)
        inference.Weak = resumeNext;
      result.AddRange(resumeNext ? this.Resumed(statement, []) : this.Statement(statement));
    }

    return result;
  }

  /// <summary>The guarded statements and the handler of an <c>On Error GoTo</c>.</summary>
  private List<IrStmt> Handled(IReadOnlyList<VbaStatement> guarded, IReadOnlyList<VbaStatement> handler, int line) {
    var resumes = handler.Where(statement => statement is VbaResume).ToList();
    if (resumes.Count == 0) {
      if (handler.Any(statement => statement is VbaOnError or VbaLabel or VbaGoTo))
        throw this.Unsupported(line, "a handler with On Error, a label or GoTo of its own");

      var protectedBody = guarded.SelectMany(this.Statement).ToList();
      this._inference?.Havoc();
      var handlerBody = handler.SelectMany(this.Statement).ToList();
      return [new IrTry(new IrBlock(protectedBody), this.Catches([]), null), .. handlerBody];
    }

    // A handler that ends with Resume Next and resumes nowhere else runs after the statement that
    // failed and goes on with the next one: a try around every guarded statement.
    if (resumes.Count != 1 || handler[^1] is not VbaResume { Target: "Next" } || guarded.Count == 0 || guarded[^1] is not VbaExit)
      throw this.Unsupported(resumes[0].Line, "Resume other than a Resume Next that ends a handler after an Exit");

    this._inference?.Havoc();
    var handling = handler.Take(handler.Count - 1).SelectMany(this.Statement).Append(this.SetErr(0)).ToList();
    if (this._inference is { } inference)
      inference.Weak = true;
    return [.. guarded.SelectMany(statement => this.Resumed(statement, handling))];
  }

  /// <summary>
  /// A statement under <c>Resume Next</c>: an error in it sets <c>Err.Number</c>, runs the handling and
  /// goes on with the next statement. An error in the condition of an <c>If</c> goes on inside its first
  /// branch, as Visual Basic resumes with the statement after the one that failed. VBScript's blocks
  /// (#1745) resume statement by statement inside, as cscript does: an <c>ElseIf</c> is the <c>If</c> of
  /// its <c>Else</c>; an error in the head of a <c>For</c> or a <c>For Each</c> goes on with the body, once,
  /// and its <c>Next</c> raises 92 or 451; an error in the value of a <c>Select Case</c> skips the block;
  /// an error in the test of a <c>Do</c> enters the body where the test comes first and leaves the loop
  /// where it comes last.
  /// </summary>
  private List<IrStmt> Resumed(VbaStatement statement, IReadOnlyList<IrStmt> handling) {
    var saved = this._resuming;
    this._resuming = this.Script ? handling : null;
    try {
      switch (statement) {
        case VbaIf conditional when conditional.Branches.Count == 1 || this.Script:
          return this.ResumedIf(conditional.Branches, conditional.Else, handling);
        case VbaAssign or VbaSet or VbaCallStatement or VbaError or VbaReDim or VbaErase or VbaDim or VbaLocalConst or VbaExit:
          var lowered = this.Statement(statement);
          return statement is VbaDim or VbaLocalConst or VbaExit ? lowered : [new IrTry(new IrBlock(lowered), this.Catches(handling), null)];
        case VbaFor loop when this.Script:
          return this.ResumedFor(this.Statement(loop), loop, 92, handling);
        case VbaForEach each when this.Script && this.IsHostMember(each.Collection, "Arguments"):
          var counted = OverArguments(each);
          return this.ResumedFor(this.Statement(counted), counted, 92, handling);
        case VbaForEach each when this.Script:
          return this.ResumedForEach(each, handling);
        case VbaSelect when this.Script:
          return this.Guarded(this.Statement(statement), handling);
        case VbaDo loop when this.Script:
          return this.ResumedDo(loop, handling);
        default:
          throw this.Unsupported(statement.Line, $"the statement {Describe(statement)} under On Error Resume Next");
      }
    } finally {
      this._resuming = saved;
    }
  }

  /// <summary>An <c>If</c> under <c>Resume Next</c>: a test that fails is true, and an <c>ElseIf</c> is the <c>If</c> of the <c>Else</c>.</summary>
  private List<IrStmt> ResumedIf(IReadOnlyList<VbaIfBranch> branches, IReadOnlyList<VbaStatement>? otherwise, IReadOnlyList<IrStmt> handling) {
    var test = new IrLocal($"ply{++this._temporaries}", IrType.Bool);
    this._declared.Add(test);
    var saved = this._pending;
    this._pending = [];
    var condition = this.Condition(branches[0].Condition);
    var evaluate = new List<IrStmt>([.. this._pending, new IrAssign(test, condition)]);
    this._pending = saved;
    var then = branches[0].Body.SelectMany(inner => this.Resumed(inner, handling)).ToList();
    var rest = branches.Count > 1 ? this.ResumedIf([.. branches.Skip(1)], otherwise, handling) : otherwise?.SelectMany(inner => this.Resumed(inner, handling)).ToList();
    return [
      new IrDeclare(test, new IrConst(IrType.Bool, 1)),
      new IrTry(new IrBlock(evaluate), this.Catches(handling), null),
      new IrIf(new IrLocalRef(test), new IrBlock(then), rest is null ? null : new IrBlock(rest))
    ];
  }

  /// <summary>
  /// A <c>Select Case</c> under <c>Resume Next</c>, whose cases resume statement by statement: an error in
  /// the value or a case's test leaves the block and goes on after it.
  /// </summary>
  private List<IrStmt> Guarded(List<IrStmt> lowered, IReadOnlyList<IrStmt> handling) => [new IrTry(new IrBlock(lowered), this.Catches(handling), null)];

  /// <summary>
  /// A <c>For</c> under <c>Resume Next</c>, lowered as its head and the loop: an error in the head - the
  /// start, the end, the step, the counter's conversion, or the collection of a <c>For Each</c> -
  /// goes on with the body, as cscript resumes with the statement after the <c>For</c>, and the
  /// <c>Next</c> that ends that pass raises <paramref name="next"/>: 92 (For loop not initialized), 451
  /// for a <c>For Each</c>. The locals the head declares are declared before it, which the loop reads.
  /// </summary>
  private List<IrStmt> ResumedFor(List<IrStmt> lowered, VbaFor loop, int next, IReadOnlyList<IrStmt> handling) {
    var failed = new IrLocal($"ply{++this._temporaries}", IrType.Bool);
    this._declared.Add(failed);
    var declarations = new List<IrStmt> { new IrDeclare(failed, new IrConst(IrType.Bool, 0)) };
    var head = lowered.Take(lowered.Count - 1).Select(statement => {
      if (statement is not IrDeclare { Local: var local, Initializer: { } value })
        return statement;
      declarations.Add(new IrDeclare(local, DefaultOf(local.Type)));
      return new IrAssign(local, value);
    }).ToList();
    var counted = (IrFor)lowered[^1];
    // The loop has no continue, so the step ends its body: the Next of a pass the head failed raises.
    var stepped = new IrIf(new IrLocalRef(failed), new IrBlock([this.RaiseStatement(next)]), counted.Step);
    var resumed = this.Lowered(loop, new IrWhile(new IrBinary(IrBinaryOp.LogicalOr, new IrLocalRef(failed), counted.Condition), new IrBlock([.. counted.Body.Statements, stepped])));
    return [
      .. declarations,
      new IrTry(new IrBlock(head), this.Catches([.. handling, new IrAssign(failed, new IrConst(IrType.Bool, 1))]), null),
      new IrTry(new IrBlock([resumed]), this.Catches(handling), null)
    ];
  }

  /// <summary>The value a local of the head of a loop, a <c>Variant</c> or a number, is declared with before the statement that gives it its own.</summary>
  private static IrExpr DefaultOf(IrType type) => type.IsVariant ? new IrVariantOf(IrVariantTag.Empty, null) : new IrConst(type, 0);

  /// <summary>
  /// A <c>For Each</c> under <c>Resume Next</c>: over an array the <c>For</c> over its holder, whose head
  /// the evaluation of the collection begins; over anything else, which cscript cannot enumerate, the
  /// error of the head, the body once and the 451 of its <c>Next</c>.
  /// </summary>
  private List<IrStmt> ResumedForEach(VbaForEach each, IReadOnlyList<IrStmt> handling) {
    var lowered = this.ForEach(each).ToList();
    var holder = this.Lookup(each.Holder)!.Value;
    if (holder.Type.IsArray)
      return this.ResumedFor(lowered, each.Loop, 451, handling);

    this._loops.Push("For");
    var body = this.Block(each.Body);
    this._loops.Pop();
    return [
      new IrTry(new IrBlock(lowered), this.Catches(handling), null),
      new IrWhile(new IrConst(IrType.Bool, 1), new IrBlock([.. body, new IrBreak()])),
      new IrTry(new IrBlock([this.RaiseStatement(451)]), this.Catches(handling), null)
    ];
  }

  /// <summary>
  /// A <c>Do</c> under <c>Resume Next</c>: its test in the loop, held in a flag that an error leaves as
  /// cscript goes on - true before the body, where the next statement is the body's first, false after it.
  /// </summary>
  private List<IrStmt> ResumedDo(VbaDo loop, IReadOnlyList<IrStmt> handling) {
    if (loop.Condition is null)
      return this.Statement(loop);

    this.EnterLoop(loop);
    var head = this.Snapshot();
    this._loops.Push("Do");
    var body = this.Block(loop.Body);
    this._loops.Pop();
    this.LeaveLoop(loop, head);
    var go = new IrLocal($"ply{++this._temporaries}", IrType.Bool);
    this._declared.Add(go);
    var saved = this._pending;
    this._pending = [];
    var condition = this.Condition(loop.Condition);
    var needed = this._pending;
    this._pending = saved;
    if (loop.Until)
      condition = new IrUnary(IrUnaryOp.LogicalNot, condition);
    IrStmt[] test = [
      new IrAssign(go, new IrConst(IrType.Bool, loop.PreTest ? 1 : 0)),
      new IrTry(new IrBlock([.. needed, new IrAssign(go, condition)]), this.Catches(handling), null),
      new IrIf(new IrUnary(IrUnaryOp.LogicalNot, new IrLocalRef(go)), new IrBlock([new IrBreak()]), null)
    ];
    return [
      new IrDeclare(go, new IrConst(IrType.Bool, 0)),
      this.Lowered(loop, new IrWhile(new IrConst(IrType.Bool, 1), new IrBlock(loop.PreTest ? [.. test, .. body] : [.. body, .. test])))
    ];
  }

  private static string Describe(VbaStatement statement) => statement switch {
    VbaIf => "If with ElseIf",
    VbaSelect => "Select Case",
    VbaFor => "For",
    VbaForEach => "For Each",
    VbaDo => "Do",
    _ => statement.GetType().Name[3..]
  };

  #endregion

  #region Statements

  /// <summary>A statement with the statements its expressions need first.</summary>
  private List<IrStmt> Statement(VbaStatement statement) {
    var saved = this._pending;
    this._pending = [];
    try {
      var lowered = this.Lower(statement);
      return [.. this._pending, .. lowered];
    } finally {
      this._pending = saved;
    }
  }

  /// <summary>The statements of a block; under VBScript's <c>On Error Resume Next</c> each resumes on its own.</summary>
  private List<IrStmt> Block(IReadOnlyList<VbaStatement> statements)
    => this._resuming is { } handling ? [.. statements.SelectMany(statement => this.Resumed(statement, handling))] : [.. statements.SelectMany(this.Statement)];

  private IEnumerable<IrStmt> Lower(VbaStatement statement) {
    switch (statement) {
      case VbaDim:
        return [];
      case VbaLocalConst constant:
        this.Constant(constant.Name, constant.Type, constant.Value, constant.Line, this._localConstants);
        return [];
      case VbaAssign assign:
        return [this.Assign(assign.Target, assign.Value, assign.Line, assign.Binds)];
      case VbaSet set:
        return [this.Set(set.Target, set.Value, set.Line)];
      case VbaCallStatement call:
        return this.CallStatement(call);
      case VbaIf conditional:
        return [this.If(conditional.Branches, conditional.Else)];
      case VbaSelect select:
        return this.Select(select);
      case VbaFor loop:
        return this.For(loop);
      case VbaForEach each:
        return this.ForEach(each);
      case VbaDo loop:
        return [this.Do(loop)];
      case VbaExit exit:
        return [this.Exit(exit)];
      case VbaReDim redim:
        return redim.Items.SelectMany(item => this.ReDim(item, redim.Preserve, redim.Line)).ToList();
      case VbaErase erase:
        return erase.Targets.SelectMany(target => this.Erase(target, erase.Line)).ToList();
      case VbaError error:
        return [this.Raise(error.Number, error.Line)];
      case VbaOnError onError:
        throw this.Unsupported(onError.Line, "On Error inside a block");
      case VbaLabel label:
        throw this.Unsupported(label.Line, $"the label {label.Name} outside an On Error GoTo handler");
      case VbaGoTo jump:
        throw this.Unsupported(jump.Line, "GoTo");
      case VbaResume resume:
        throw this.Unsupported(resume.Line, "Resume outside a handler that ends with it");
      case VbaUnsupported unsupported:
        throw this.Unsupported(unsupported.Line, unsupported.Construct);
      default:
        throw this.Unsupported(statement.Line, statement.GetType().Name);
    }
  }

  /// <summary><c>Err.Raise n</c> and <c>Error n</c>: the throw of the exception class of the number.</summary>
  private IrStmt Raise(VbaExpr number, int line) {
    var value = this.Expression(number);
    if (value.Expr is not IrConst { Type.IsInteger: true } constant || ClassOf(constant.Value) is not { } type)
      throw this.Unsupported(line, "Err.Raise of an error number other than the constants 5, 6, 9, 11, 13, 91 and 94, which the IR's exception classes stand for");
    return Throw(type);
  }

  private IrStmt Assign(VbaExpr target, VbaExpr value, int line, bool binds = false) {
    switch (target) {
      case VbaCall { Target: VbaName multiple, Arguments: var indices } when this.Multidimensional(multiple) is not null:
        return this.MultidimensionalStore(multiple, indices, value, line);
      case VbaName bare when this.IsClassName(bare.Name):
        if (this.Script && this._class!.Fields.TryGetValue(bare.Name, out var arrayField) && arrayField.Variable.IsArray)
          return this.LetIntoArray(value);
        return this.ClassStore(bare.Name, [], value, Access.Let, line, target);
      case VbaCall { Target: VbaName bare, Arguments: var indices } when this.IsClassName(bare.Name) && !this._class!.Fields.ContainsKey(bare.Name):
        return this.ClassStore(bare.Name, indices, value, Access.Let, line, target);
      // A store into a variable that holds an object with arguments is one into its default member.
      case VbaCall { Target: VbaName held, Arguments: var indices } when this.Script && this.Lookup(held.Name) is { Type: { IsVariant: true } or { IsObject: true } } && this.Name(held) is var receiver
          && (receiver.Type.IsObject || (receiver.Tags & VbaTags.Object) != VbaTags.None):
        return this.ArrayOrObject(receiver, indices) ? this.StoreElementOrDefault(receiver, indices, value, line, Access.Let) : this.DefaultStore(receiver, indices, value, line);
      // VBScript has no records: a member is one of an object.
      case VbaMember { Target: var owner } member when this.Script && !IsErr(owner):
        return this.Stored(owner, member.Name, Access.Let, [], value, line, target);
      case VbaCall { Target: VbaMember { Target: var owner } member, Arguments: var indices } when this.Script && !IsErr(owner):
        return this.Stored(owner, member.Name, Access.Let, indices, value, line, target);
      case VbaName name when this.Lookup(name.Name) is { } variable:
        if (this.Script && !binds && (this._locals.TryGetValue(name.Name, out var declared) ? declared.IsDeclaredArray : this._moduleArrays.Contains(name.Name)))
          return this.LetIntoArray(value);
        if (variable.Global is not null && variable.Type.IsArray)
          throw this.Unsupported(line, $"the assignment of the module-level array '{name.Name}', which the IR's globals cannot replace");
        var assigned = binds ? this.Expression(value) : this.LetValue(this.Expression(value));
        // A store of another kind to a local the framework typed is one no read sees: only its effects stay.
        if (this.Record(name.Name, assigned))
          return Pure(assigned.Expr) ? new IrBlock([]) : new IrExprStmt(assigned.Expr);
        if (variable is { Local: { } own, Type.IsVariant: true } && this.AssignedArray(own, assigned, binds) is { } whole)
          return this.Holding(name.Name, whole);
        // The result of a call is the callee's own copy already.
        if (!binds && !this._raw && variable.Type.IsVariant && HoldsArray(assigned) && assigned.Expr is not IrCall)
          assigned = assigned with { Expr = this.CopiedSequence(assigned) };
        var coerced = this.Coerce(binds ? assigned : this.Copied(assigned), variable.Type, line);
        return this.Holding(name.Name, this.Write(variable, coerced));
      case VbaName name:
        throw this.Unresolved(line, $"'{name.Name}' is no variable that can be assigned");
      case VbaMember { Target: VbaName { Name: var err }, Name: var member } when string.Equals(err, "Err", StringComparison.OrdinalIgnoreCase) && string.Equals(member, "Number", StringComparison.OrdinalIgnoreCase):
        return new IrGlobalAssign(this.Err, this.Coerce(this.Expression(value), VbaType.Long, line));
      case VbaMember member:
        var (record, recordType) = this.Place(member.Target, line);
        var (field, fieldType) = this.Field(recordType, member.Name, line);
        return new IrFieldStore(record, field, this.Coerce(this.Copied(this.Expression(value)), fieldType, line));
      case VbaCall { Target: var held, Arguments: [var index] } when this.ArrayHolder(held) is { } holder:
        this.RequireAllocated(held);
        return new IrStore(Payload(holder.Expr), this.Index(index, _sequence, line), this.Coerce(this.LetValue(this.Expression(value)), VbaType.Variant, line));
      case VbaCall { Target: var arrayTarget, Arguments: [var index] }:
        this.RequireAllocated(arrayTarget);
        var (array, arrayType) = this.Place(arrayTarget, line);
        if (!arrayType.IsArray)
          throw this.Unresolved(line, $"'{arrayType}' is no array to assign an element of");
        var position = this.Index(index, arrayType, line);
        return new IrStore(array, position, this.Coerce(this.LetValue(this.Expression(value)), arrayType.Element!, line));
      default:
        throw this.Unsupported(line, "an assignment to something that is no variable, element or field");
    }
  }

  /// <summary>
  /// A whole <c>Let</c> into a variable a script declares an array, <c>Dim b()</c> or <c>Dim b(n)</c>: the
  /// value is evaluated for its effects, then error 13, which Microsoft's cscript raises; the array
  /// stays as it was (#1808). A <c>Variant</c> that holds an array takes any value.
  /// </summary>
  private IrStmt LetIntoArray(VbaExpr value) {
    var evaluated = this.Expression(value);
    return Pure(evaluated.Expr)
      ? Throw(IrExceptionClass.InvalidCastException)
      : new IrBlock([new IrExprStmt(evaluated.Expr), Throw(IrExceptionClass.InvalidCastException)]);
  }

  /// <summary>
  /// <c>Set target = value</c>: the value an object or <c>Nothing</c> (424 otherwise), stored into a
  /// variable, a field, an element or a property of an object.
  /// </summary>
  private IrStmt Set(VbaExpr target, VbaExpr value, int line) {
    this.RefuseErrObject([value], line);
    switch (target) {
      case VbaName bare when this.IsClassName(bare.Name):
        return this.ClassStore(bare.Name, [], value, Access.Set, line, target);
      case VbaMember { Target: var owner } member when !IsErr(owner):
        return this.Stored(owner, member.Name, Access.Set, [], value, line, target);
      case VbaCall { Target: VbaMember { Target: var owner } member, Arguments: var indices } when !IsErr(owner):
        return this.Stored(owner, member.Name, Access.Set, indices, value, line, target);
      // A Set into a variable that holds an object with arguments is one into its default member (#1846).
      case VbaCall { Target: VbaName held, Arguments: var indices } when this.Script && this.Lookup(held.Name) is { Type: { IsVariant: true } or { IsObject: true } }
          && this.Name(held) is var receiver && (receiver.Type.IsObject || (receiver.Tags & VbaTags.Object) != VbaTags.None):
        return this.ArrayOrObject(receiver, indices) ? this.StoreElementOrDefault(receiver, indices, value, line, Access.Set) : this.DefaultStore(receiver, indices, value, line, Access.Set);
      case VbaName name when this.Lookup(name.Name) is { } variable:
        var assigned = this.SetValue(this.Expression(value));
        if (this.Record(name.Name, assigned))
          return Pure(assigned.Expr) ? new IrBlock([]) : new IrExprStmt(assigned.Expr);
        var coerced = this.Coerce(assigned, variable.Type, line);
        return this.Holding(name.Name, this.Write(variable, coerced));
      case VbaCall { Target: var held, Arguments: [var index] } when this.ArrayHolder(held) is { } holder:
        this.RequireAllocated(held);
        return new IrStore(Payload(holder.Expr), this.Index(index, _sequence, line), this.Coerce(this.SetValue(this.Expression(value)), VbaType.Variant, line));
      case VbaCall { Target: var arrayTarget, Arguments: [var index] }:
        this.RequireAllocated(arrayTarget);
        var (array, arrayType) = this.Place(arrayTarget, line);
        if (!arrayType.IsArray)
          throw this.Unresolved(line, $"'{arrayType}' is no array to assign an element of");
        var position = this.Index(index, arrayType, line);
        return new IrStore(array, position, this.Coerce(this.SetValue(this.Expression(value)), arrayType.Element!, line));
      default:
        throw this.Unresolved(line, "Set of something that is no variable, element, field or property");
    }
  }

  /// <summary>A variable, or a global, by name.</summary>
  private (IrLocal? Local, IrGlobal? Global, VbaType Type, IrField? Held)? Lookup(string name) {
    if (this._locals.TryGetValue(name, out var local))
      return (local.Local, null, local.Type, null);
    if (this._globals.TryGetValue(name, out var global))
      return (null, global.Global, global.Type, null);
    if (this._held.TryGetValue(name, out var held))
      return (null, null, held.Type, held.Field);
    return null;
  }

  /// <summary>An array, a record, or an element or a field of one: what an element or a field is stored into.</summary>
  private (IrExpr Expr, VbaType Type) Place(VbaExpr target, int line) {
    switch (target) {
      case VbaName bare when this.IsClassName(bare.Name) && this._class!.Fields.TryGetValue(bare.Name, out var own):
        return (new IrFieldLoad(new IrLocalRef(this._me!), own.Field), own.Type);
      case VbaName name when this.Lookup(name.Name) is { } variable:
        return (this.Read(variable), variable.Type);
      case VbaMember member:
        var (record, recordType) = this.Place(member.Target, line);
        var (field, fieldType) = this.Field(recordType, member.Name, line);
        return (new IrFieldLoad(record, field), fieldType);
      case VbaCall { Target: var arrayTarget, Arguments: [var index] }:
        this.RequireAllocated(arrayTarget);
        var (array, arrayType) = this.Place(arrayTarget, line);
        if (!arrayType.IsArray)
          throw this.Unresolved(line, $"'{arrayType}' is no array");
        return (new IrArrayLoad(array, this.Index(index, arrayType, line)), arrayType.Element!);
      default:
        throw this.Unsupported(line, "a store into something that is no variable");
    }
  }

  private (IrField Field, VbaType Type) Field(VbaType record, string name, int line) {
    if (record.Kind != VbaKind.Record || !this._fields.TryGetValue(Key(record.Record!, name), out var field))
      throw this.Unresolved(line, $"'{record}' has no field '{name}'");
    return field;
  }

  /// <summary>
  /// An array assigned from a variable is copied, as Visual Basic's array assignment copies; the IR's
  /// assignment would share it. A new array, the result of a call, is taken as it is.
  /// </summary>
  private VbaValue Copied(VbaValue value) {
    if (!value.Type.IsArray || value.Expr is not (IrLocalRef or IrGlobalRef or IrFieldLoad))
      return value;

    var source = this.Temporary(value.Type.Ir, value.Expr);
    var length = new IrArrayLength(new IrLocalRef(source));
    var copy = this.Temporary(value.Type.Ir, new IrNewArray(value.Type.Ir, length));
    this._pending.Add(this.CopyElements(value.Type, new IrLocalRef(source), new IrLocalRef(copy), length));
    return new(new IrLocalRef(copy), value.Type);
  }

  /// <summary>
  /// The copy of the first elements of an array into another: <c>ArrayCopy</c> of numbers and of
  /// <c>Variant</c>s, a loop of records, which the IR's copy does not take.
  /// </summary>
  private IrStmt CopyElements(VbaType array, IrExpr source, IrExpr target, IrExpr count) {
    if (array.Element!.Kind != VbaKind.Record)
      return new IrExprStmt(new IrIntrinsic(IrIntrinsicOp.ArrayCopy, IrType.Void, [source, new IrConst(IrType.I32, 0), target, new IrConst(IrType.I32, 0), count]));

    var index = this.Temporary(IrType.I32, new IrConst(IrType.I32, 0));
    var limit = this.Temporary(IrType.I32, count);
    return new IrWhile(new IrBinary(IrBinaryOp.Less, new IrLocalRef(index), new IrLocalRef(limit)), new IrBlock([
      new IrStore(target, new IrLocalRef(index), new IrArrayLoad(source, new IrLocalRef(index))),
      new IrAssign(index, new IrBinary(IrBinaryOp.Add, new IrLocalRef(index), new IrConst(IrType.I32, 1)))
    ]));
  }

  private IEnumerable<IrStmt> CallStatement(VbaCallStatement call) {
    if (this.HostWrite(call) is { } written)
      return [written];
    if (call.Target is VbaMember { Target: VbaName { Name: var objectName }, Name: var method }) {
      if (string.Equals(objectName, "Err", StringComparison.OrdinalIgnoreCase)) {
        if (string.Equals(method, "Clear", StringComparison.OrdinalIgnoreCase) && call.Arguments.Count == 0)
          return [this.SetErr(0)];
        if (IsRaisedAsBase(call))
          return this.RaiseAsBase(call);
        if (string.Equals(method, "Raise", StringComparison.OrdinalIgnoreCase))
          return [this.Raise(call.Arguments[0], call.Line)];
        throw this.Unsupported(call.Line, $"Err.{method}");
      }

      if (this.IsHost(objectName)) {
        if (Is(method, "Quit"))
          return [this.Quit(call.Arguments, call.Line)];
        if (!Is(method, "Echo"))
          throw this.Unsupported(call.Line, $"WScript.{method}, a member of the host other than Echo and Quit");
        return [this.Echo(call.Arguments, call.Line)];
      }

      if (!this.Script && IsDebugPrint(call.Target))
        return this.Print(call.Arguments, call.Line);
      if (string.Equals(objectName, "Debug", StringComparison.OrdinalIgnoreCase) && string.Equals(method, "Print", StringComparison.OrdinalIgnoreCase) && call.Arguments.Count == 1) {
        var printed = this.Expression(call.Arguments[0]);
        if (printed.Type.IsVariant && (printed.Tags & VbaTags.Null) != VbaTags.None)
          throw this.Unsupported(call.Line, "Debug.Print of a Variant that may be Null, which it prints as the word Null");
        return [new IrWriteLine(this.Text(printed, call.Line))];
      }
    }

    if (call.Target is VbaName bare && this.IsClassName(bare.Name))
      return [this.ClassStore(bare.Name, call.Arguments.Select(argument => argument is VbaParenthesized parenthesized ? parenthesized.Inner : argument).ToList(), null, Access.Get, call.Line, call)];
    if (this.Script && call.Target is VbaMember { Target: var owner } member && !IsErr(owner))
      return [this.Stored(owner, member.Name, Access.Get, call.Arguments.Select(argument => argument is VbaParenthesized parenthesized ? parenthesized.Inner : argument).ToList(), null, call.Line, call)];

    if (call.Target is VbaName { Name: var primitive } && primitive.StartsWith("PlyIrDict", StringComparison.OrdinalIgnoreCase) && this.InDictionary)
      return this.DictionaryStatement(primitive, call);
    if (call.Target is VbaName { Name: var host } && host.StartsWith("PlyIrFile", StringComparison.OrdinalIgnoreCase) && this.InFileSystem)
      return this.FileStatement(host, call);
    if (call.Target is VbaName name && this._procedures.TryGetValue(name.Name, out var signature)) {
      // A parenthesized argument is a value: VBScript passes it by value, also to a ByRef parameter.
      var arguments = call.Arguments.Select(argument => argument is VbaParenthesized parenthesized && !this.Script ? parenthesized.Inner : argument).ToList();
      var after = new List<IrStmt>();
      var called = this.Call(signature, arguments, call.Line, call, after);
      return [WritingBack(new IrExprStmt(called), after)];
    }

    if (call.Target is VbaName { Name: var randomize } && Is(randomize, "Randomize"))
      return this.Randomize(call.Arguments, call.Line);
    if (this.Script && call.Target is VbaName { Name: var dialog } && string.Equals(dialog, "MsgBox", StringComparison.OrdinalIgnoreCase) && this.Lookup(dialog) is null)
      return this.MsgBox(call.Arguments, call.Line);

    throw call.Target is VbaName unknown
      ? this.Unresolved(call.Line, $"'{unknown.Name}' is no procedure of the module")
      : this.Unsupported(call.Line, "the call of a member");
  }

  private IrStmt If(IReadOnlyList<VbaIfBranch> branches, IReadOnlyList<VbaStatement>? otherwise) {
    var first = branches[0];
    var condition = this.Condition(first.Condition);
    var entry = this.Snapshot();
    var then = new IrBlock(this.Block(first.Body));
    var afterThen = this.Snapshot();
    this.Restore(entry);
    IrBlock? rest = null;
    if (branches.Count > 1) {
      // An ElseIf whose condition needs statements has them inside the Else, where it is evaluated.
      var inner = this.Statement(new VbaIf(branches.Skip(1).ToList(), otherwise, 0) with { });
      rest = new IrBlock(inner);
    } else if (otherwise is not null) {
      rest = new IrBlock(this.Block(otherwise));
    }

    this.Join(afterThen, this.Snapshot());
    return new IrIf(condition, then, rest);
  }

  /// <summary><c>Select Case</c>: the value once, then an <c>If</c> chain whose tests compare it with each clause in order.</summary>
  private IEnumerable<IrStmt> Select(VbaSelect select) {
    var value = this.Expression(select.Value);
    var held = this.Temporary(value.Type.Ir, value.Expr);
    var subject = value with { Expr = new IrLocalRef(held) };
    var entry = this.Snapshot();
    var ends = new List<Dictionary<string, VbaTags>?>();
    IrStmt? chain = select.Else is null ? null : new IrBlock(this.Block(select.Else));
    ends.Add(this.Snapshot());
    for (var index = select.Cases.Count - 1; index >= 0; --index) {
      var section = select.Cases[index];
      IrExpr? test = null;
      foreach (var clause in section.Clauses.Reverse()) {
        var saved = this._pending;
        this._pending = [];
        var one = this.Clause(subject, clause, select.Line);
        if (this._pending.Count > 0)
          throw this.Unsupported(select.Line, "a Case clause whose value needs statements");
        this._pending = saved;
        test = test is null ? one : new IrBinary(IrBinaryOp.LogicalOr, one, test);
      }

      this.Restore(entry);
      chain = new IrIf(test!, new IrBlock(this.Block(section.Body)), chain is null ? null : chain is IrBlock block ? block : new IrBlock([chain]));
      ends.Add(this.Snapshot());
      this.Restore(entry);
    }

    this.Join([.. ends]);
    return chain is null ? [] : [chain];
  }

  private IrExpr Clause(VbaValue subject, VbaCaseClause clause, int line) {
    if (clause.Is is { } comparison)
      return this.Compare(comparison, subject, this.Expression(clause.Value), line);
    if (clause.Upper is { } upper)
      return new IrBinary(IrBinaryOp.LogicalAnd, this.Compare(">=", subject, this.Expression(clause.Value), line), this.Compare("<=", subject, this.Expression(upper), line));
    return this.Compare("=", subject, this.Expression(clause.Value), line);
  }

  /// <summary>
  /// <c>For v = start To end Step step</c>: the end and the step evaluated once, in the counter's type;
  /// the test by the sign of the step; the step added in the counter's type, which traps on overflow
  /// as Visual Basic's does - also after the last pass.
  /// </summary>
  private IEnumerable<IrStmt> For(VbaFor loop) {
    // The counter is the variable itself, a local or one of the module (#1860): the body and the procedures it calls see it.
    var variable = this.Lookup(loop.Variable);
    if (variable is { Type.IsVariant: true } dynamic)
      return this.VariantFor(loop, dynamic);
    if (variable is not { Type: var type } counter || !type.IsNumeric || type.Kind == VbaKind.Boolean)
      throw this.Unresolved(loop.Line, $"the counter '{loop.Variable}' is no numeric variable of the procedure or the module");

    if (type.IsScaled)
      throw this.Unsupported(loop.Line, $"a For loop over the {type} counter '{loop.Variable}'");

    var startValue = this.Expression(loop.Start);
    var start = this.Temporary(type.Ir, this.Coerce(startValue, type, loop.Line));
    var statements = new List<IrStmt> { this.Write(counter, new IrLocalRef(start)) };
    var endValue = this.Expression(loop.End);
    var end = this.Temporary(type.Ir, this.Coerce(endValue, type, loop.Line));
    var stepValue = loop.Step is null ? new VbaValue(new IrConst(type.Ir, type.IsFloat ? IrOperators.Bits(type.Ir, 1.0) : 1), type) : this.Expression(loop.Step);
    // A Variant counter given a fixed type keeps it only where its last step cannot promote it.
    var variant = this._inference?.Candidates.Contains(loop.Variable) == true;
    if (variant)
      this.Record(loop.Variable, Steady(startValue, endValue, stepValue) == type.Kind ? new(startValue.Expr, type) : new(startValue.Expr, VbaType.Variant) { Tags = this.Outside });
    var step = this.Temporary(type.Ir, this.Coerce(stepValue, type, loop.Line));
    var current = new VbaValue(this.Read(counter), type);
    var limit = new VbaValue(new IrLocalRef(end), type);
    var by = new VbaValue(new IrLocalRef(step), type);
    var zero = new VbaValue(new IrConst(type.Ir, 0), type);
    IrExpr condition = stepValue.Expr is IrConst constant && !type.IsFloat
      ? this.Compare(constant.Value >= 0 ? "<=" : ">=", current, limit, loop.Line)
      : new IrConditional(this.Compare(">=", by, zero, loop.Line), this.Compare("<=", current, limit, loop.Line), this.Compare(">=", current, limit, loop.Line));
    this.EnterLoop(loop);
    var head = this.Snapshot();
    this._loops.Push("For");
    var body = this.Block(loop.Body);
    this._loops.Pop();
    this.LeaveLoop(loop, head);
    var advance = variant
      ? [this.Write(counter, this.Arithmetic("+", type, current, by).Expr)]
      : this.Statement(new VbaAssign(new VbaName(loop.Variable, "", loop.Line), new VbaBinary(new VbaName(loop.Variable, "", loop.Line), "+", new VbaName(this.HoldName(step, type), "", loop.Line), loop.Line), loop.Line));
    statements.Add(this.Lowered(loop, new IrFor(condition, new IrBlock(body), new IrBlock(advance))));
    return statements;
  }

  /// <summary>
  /// <c>For Each</c>: the collection held, then the loop over its elements where it is an array. Over a
  /// value that is no array the loop raises VBScript's error: 438 for an object of a class, which has
  /// no enumerator, 451 (Object not a collection) for any other value.
  /// </summary>
  private IEnumerable<IrStmt> ForEach(VbaForEach each) {
    // The holder is read only by the loop, which an error in the collection skips: what it holds is the collection's.
    if (this.IsHostMember(each.Collection, "Arguments"))
      return this.Statement(OverArguments(each));

    List<IrStmt> statements;
    if (this._inference is { Weak: true } inference) {
      inference.Weak = false;
      statements = this.Statement(each.Hold);
      inference.Weak = true;
    } else {
      statements = this.Statement(each.Hold);
    }
    var holder = this.Lookup(each.Holder)!.Value;
    if (holder.Type.IsArray)
      return [.. statements, .. this.Statement(each.Loop)];

    // A dictionary is walked by the array of its keys (#1846), an ArrayList by that of its elements (#1890).
    // The matches of a regular expression and the groups of a match by the array their PlyItems gives (#1895).
    // The folders and files of a folder by the array their PlyItems gives (#1942).
    if (holder.Type.IsVariant && (this._dictionary is not null || this._arrayList is not null || this._regExp is not null || this._folders is not null)) {
      if (this._dictionary is not null)
        statements.AddRange(this.DictionaryKeysOf(holder.Local!));
      if (this._arrayList is not null)
        statements.AddRange(this.ItemsOf(holder.Local!, this._arrayList, "ToArray"));
      if (this._regExp is not null) {
        statements.AddRange(this.ItemsOf(holder.Local!, this._matches!, "PlyItems"));
        statements.AddRange(this.ItemsOf(holder.Local!, this._subMatches!, "PlyItems"));
      }
      if (this._folders is not null) {
        statements.AddRange(this.ItemsOf(holder.Local!, this._folders, "PlyItems"));
        statements.AddRange(this.ItemsOf(holder.Local!, this._files!, "PlyItems"));
      }
      this.Record(each.Holder, new(new IrLocalRef(holder.Local!), VbaType.Variant) { Tags = this.Name(new VbaName(each.Holder, "", each.Line)).Tags | VbaTags.ArrayFrom0 });
    }

    // A Variant that may hold an array: the loop where it holds one (#1822).
    if (holder.Type.IsVariant && this._hasSequences && HoldsArray(this.Name(new VbaName(each.Holder, "", each.Line)))) {
      var loop = this.Statement(each.Loop);
      var other = new List<IrStmt>();
      if (this._hasClasses)
        other.Add(new IrIf(new IrBinary(IrBinaryOp.Equal, new IrVariantTagOf(new IrLocalRef(holder.Local!)), new IrConst(IrType.I32, 9)), new IrBlock([this.RaiseStatement(438)]), null));
      other.Add(this.RaiseStatement(451));
      statements.Add(new IrIf(new IrBinary(IrBinaryOp.Equal, new IrVariantTagOf(new IrLocalRef(holder.Local!)), I32((int)IrVariantTag.Sequence)), new IrBlock(loop), new IrBlock(other)));
      return statements;
    }

    // The holder is a local the frontend declares in the procedure and assigns, not Sets: an object in it is the Variant's.
    if (holder.Type.IsVariant && this._hasClasses) {
      statements.Add(new IrIf(new IrBinary(IrBinaryOp.Equal, new IrVariantTagOf(new IrLocalRef(holder.Local!)), new IrConst(IrType.I32, 9)), new IrBlock([this.RaiseStatement(438)]), null));
    }

    statements.Add(this.RaiseStatement(451));
    return statements;
  }

  /// <summary>Names a local for the lowering of a synthesized statement, which refers to it by name.</summary>
  private string HoldName(IrLocal local, VbaType type) {
    this._locals[local.Name] = new(local, type, false);
    return local.Name;
  }

  private IrStmt Do(VbaDo loop) {
    this.EnterLoop(loop);
    var head = this.Snapshot();
    this._loops.Push("Do");
    var body = this.Block(loop.Body);
    this._loops.Pop();
    this.LeaveLoop(loop, head);
    if (loop.Condition is null)
      return this.Lowered(loop, new IrWhile(new IrConst(IrType.Bool, 1), new IrBlock(body)));

    var saved = this._pending;
    this._pending = [];
    var condition = this.Condition(loop.Condition);
    var needed = this._pending;
    this._pending = saved;
    if (loop.Until)
      condition = new IrUnary(IrUnaryOp.LogicalNot, condition);
    if (needed.Count == 0)
      return this.Lowered<IrStmt>(loop, loop.PreTest ? new IrWhile(condition, new IrBlock(body)) : new IrDoWhile(new IrBlock(body), condition));

    // A test that needs statements is written into the loop, which it then leaves.
    var exit = new IrIf(new IrUnary(IrUnaryOp.LogicalNot, condition), new IrBlock([new IrBreak()]), null);
    return this.Lowered(loop, loop.PreTest
      ? new IrWhile(new IrConst(IrType.Bool, 1), new IrBlock([.. needed, exit, .. body]))
      : new IrWhile(new IrConst(IrType.Bool, 1), new IrBlock([.. body, .. needed, exit])));
  }

  private IrStmt Exit(VbaExit exit) {
    switch (exit.Kind) {
      case "Do" or "For":
        this.ExitLoop();
        if (this._loops.Count == 0)
          throw this.Unresolved(exit.Line, $"Exit {exit.Kind} outside a {exit.Kind} loop");
        if (this._loops.Peek() != exit.Kind)
          throw this.Unsupported(exit.Line, $"Exit {exit.Kind} out of a {this._loops.Peek()} loop inside it");
        return new IrBreak();
      // Only VBScript's classes have a Property; a standard module's Exit Property stays refused.
      case "Function" when this._result is not null:
      case "Property" when this.Script && this._result is not null:
        return this.Return();
      case "Sub" when this._result is null:
      case "Property" when this.Script && this._result is null:
        return new IrReturn(null);
      default:
        throw this.Unsupported(exit.Line, $"Exit {exit.Kind}");
    }
  }

  /// <summary><c>ReDim</c>: a new array of the bounds, the lower one a constant that is the variable's; <c>Preserve</c> copies what fits.</summary>
  private IEnumerable<IrStmt> ReDim(VbaReDimItem item, bool preserve, int line) {
    if (item.Target is VbaName multiple && this.Multidimensional(multiple) is { } dimensioned) {
      if (dimensioned.Type.Extents is not null)
        throw this.Unsupported(line, $"ReDim of the fixed multidimensional array '{multiple.Name}'");
      return this.MultidimensionalReDim(multiple, dimensioned, item, preserve, line);
    }
    if (item.Bounds.Count != 1)
      throw this.Unsupported(line, "a multidimensional array");
    if (this.VariantLocal(item.Target) is { } held)
      return this.VariantReDim(((VbaName)item.Target).Name, held, item, preserve, line);
    // A parameter of a script is a Variant that ReDim gives an array, written back where it is passed by reference (#1909).
    if (this.Script && item.Target is VbaName { Name: var named } && this._locals.TryGetValue(named, out var parameter) && parameter is { IsParameter: true, Type.IsVariant: true })
      return this.VariantReDim(named, parameter.Local, item, preserve, line);
    // A dynamic array that is a field of the class the procedure belongs to (#1890).
    if (item.Target is VbaName bare && this.IsClassName(bare.Name) && this._class!.Fields.TryGetValue(bare.Name, out var own) && own.Type.IsArray) {
      var me = new IrLocalRef(this._me!);
      return [.. this.Resized(own.Type, item, preserve, line, () => new IrFieldLoad(me, own.Field), created => new IrFieldStore(me, own.Field, created)), .. this.FieldAllocated(me, own.Field, true)];
    }
    if (item.Target is not VbaName name || this.Lookup(name.Name) is not { Type.IsArray: true } variable)
      throw this.Unresolved(line, "ReDim of something that is no array variable");

    if (variable.Global is not null)
      throw this.Unsupported(line, $"ReDim of the module-level array '{name.Name}', which the IR's globals cannot replace");

    return [.. this.Resized(variable.Type, item, preserve, line, () => this.Read(variable), created => this.Write(variable, created)), .. this.Allocated(name.Name, true)];
  }

  /// <summary>The statements of a <c>ReDim</c> of an array of a type, read and written as given.</summary>
  private List<IrStmt> Resized(VbaType type, VbaReDimItem item, bool preserve, int line, Func<IrExpr> old, Func<IrExpr, IrStmt> write) {
    var lower = item.Bounds[0].Lower is { } given ? this.ConstantValue(given, line) : this._optionBase;
    if (lower != type.LowerBound)
      throw this.Unsupported(line, $"ReDim with the lower bound {lower} of an array declared with {type.LowerBound}");

    var upper = this.Coerce(this.Expression(item.Bounds[0].Upper), VbaType.Long, line);
    var length = this.Temporary(IrType.I32, new IrBinary(IrBinaryOp.AddChecked, new IrBinary(IrBinaryOp.SubtractChecked, upper, new IrConst(IrType.I32, lower)), new IrConst(IrType.I32, 1)));
    // An upper bound below the lower one is "Subscript out of range" (error 9): VBA's ReDim makes no
    // empty array. VBScript's does, of the upper bound -1, as cscript's UBound of it shows (#1768); a
    // bound below that is error 9 there too, a hypothesis Wine's cscript cannot confirm.
    var least = this.Script ? 0 : 1;
    this._pending.Add(new IrIf(new IrBinary(IrBinaryOp.Less, new IrLocalRef(length), new IrConst(IrType.I32, least)), new IrBlock([Throw(IrExceptionClass.IndexOutOfRangeException)]), null));
    var created = NewArray(type, new IrLocalRef(length));
    var statements = new List<IrStmt>();
    if (preserve) {
      var fresh = this.Temporary(type.Ir, created);
      if (type.Element!.Kind == VbaKind.Record)
        throw this.Unsupported(line, "ReDim Preserve of an array of records");
      var kept = new IrConditional(new IrBinary(IrBinaryOp.Less, new IrArrayLength(old()), new IrLocalRef(length)), new IrArrayLength(old()), new IrLocalRef(length));
      statements.Add(this.CopyElements(type, old(), new IrLocalRef(fresh), kept));
      created = new IrLocalRef(fresh);
    }

    statements.Add(write(created));
    return statements;
  }

  #endregion

}
