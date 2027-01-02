using System;
using System.Collections.Generic;
using System.Linq;
using Polypiler.Core.Analysis;
using Polypiler.Core.Analysis.FloatDomain;
using Polypiler.Core.Backends.PowerBasic.Syntax;
using Polypiler.Core.IR;

namespace Polypiler.Core.Backends.PowerBasic;

public static partial class PowerBasicEmitter {

  private sealed partial class Writer {

    /// <summary>A loop or a switch the statements written are inside: where a <c>break</c> and a <c>continue</c> go.</summary>
    private sealed class Frame(bool isLoop) {

      public bool IsLoop { get; } = isLoop;

      /// <summary>The label a <c>continue</c> of a loop or a <c>break</c> of a switch jumps to, made when the first one needs it.</summary>
      public string? Label { get; set; }

      /// <summary>The tries open around it, which a <c>break</c> or a <c>continue</c> inside them leaves.</summary>
      public int TryDepth { get; init; }

    }

    private readonly Dictionary<IrLocal, string> _locals = [];
    private readonly HashSet<string> _localNames = new(StringComparer.OrdinalIgnoreCase);
    private readonly List<PbVariable> _temps = [];
    private readonly Stack<Frame> _frames = new();
    private List<PbStatement> _out = [];
    private string _procedure = "";
    private bool _isFunction;

    /// <summary>The array parameter a function that returns an array fills, or <see langword="null"/>.</summary>
    private string? _result;

    /// <summary>The parameters of the procedure being written.</summary>
    private readonly HashSet<IrLocal> _parameters = [];

    /// <summary>Every label of the module: PowerBASIC's labels share one name space.</summary>
    private readonly HashSet<string> _labels = new(StringComparer.OrdinalIgnoreCase);

    /// <summary>Starts the names and the state of a procedure.</summary>
    private void BeginFunction(string name, IEnumerable<string> taken) {
      this._function = name;
      this._locals.Clear();
      this._localNames.Clear();
      this._localNames.UnionWith(this._moduleNames);
      this._localNames.UnionWith(this._labels);
      this._localNames.UnionWith(taken);
      this._temps.Clear();
      this._held.Clear();
      this._frames.Clear();
      this._out = [];
      this._result = null;
      this._parameters.Clear();
      this._floats = null;
      this._point = null;
      this.BeginRegions();
    }

    /// <summary>The name of a local or parameter, the first time it is asked for one that no other name of the procedure has.</summary>
    private string LocalName(IrLocal local) {
      if (this._locals.TryGetValue(local, out var known))
        return known;

      var name = PowerBasicNaming.Free(PowerBasicNaming.Valid(local.Name, "value"), this._localNames.Contains);
      this._localNames.Add(name);
      this._locals[local] = name;
      return name;
    }

    /// <summary>A new variable of the procedure for an intermediate value, declared at its top.</summary>
    private string Temporary(IrType type, string stem = "tmp") {
      var name = PowerBasicNaming.Free(stem, this._localNames.Contains);
      this._localNames.Add(name);
      this._temps.Add(this.LocalVariable(name, type));
      return name;
    }

    /// <summary>A label no other name of the module has.</summary>
    private string Label(string stem) {
      var name = PowerBasicNaming.Free(stem, candidate => this._localNames.Contains(candidate) || this._labels.Contains(candidate));
      this._localNames.Add(name);
      this._labels.Add(name);
      return name;
    }

    /// <summary>Runs an action with the statements it writes collected in a list.</summary>
    private void Into(List<PbStatement> statements, Action action) {
      var saved = this._out;
      this._out = statements;
      try {
        action();
      } finally {
        this._out = saved;
      }
    }

    /// <summary>The statements of a block, written into a list of their own.</summary>
    private List<PbStatement> Statements(IrBlock block, bool last = false) {
      var statements = new List<PbStatement>();
      this.Into(statements, () => this.Block(block, last));
      return statements;
    }

    /// <summary>An expression written with the statements it needs first, which go into a list of their own.</summary>
    private (List<PbStatement> Statements, PbExpression Value) Isolated(IrExpr expression) {
      var statements = new List<PbStatement>();
      PbExpression value = new PbInteger(0);
      this.Into(statements, () => value = this.Expression(expression));
      return (statements, value);
    }

    /// <summary>
    /// A procedure: its parameters (a scalar <c>BYVAL</c>; an array by reference, which the IR shares
    /// with the caller as well), its locals declared at its top, and its body.
    /// </summary>
    private IEnumerable<PbProcedure> Function(IrFunction function, bool callsInit) {
      this.BeginFunction(function.Name, []);
      this._floats = new FloatDomainAnalysis(function);
      var guarded = this._bodies.TryGetValue(function.Name, out var inner);
      this._procedure = guarded ? inner! : this._functions[function.Name];
      // A function that returns an array is a SUB that fills one more parameter, the caller's array.
      var pooledResult = this.ReturnsPooled(function.Name);
      this._isFunction = function.ReturnType.Representation != IrType.Void && (!function.ReturnType.IsArray || pooledResult);
      if (function.ReturnType.IsAsync)
        this.ControlRefused("async function");

      this._parameters.UnionWith(function.Parameters);
      var changed = Changed(function.Body);
      var parameters = new List<PbParameter>();
      foreach (var parameter in function.Parameters) {
        var name = this.LocalName(parameter);
        var type = this.TypeName(parameter.Type);
        if (this.IsPooled(parameter)) {
          // A handle, which the procedure may change as its own.
          parameters.Add(new(true, name, new("LONG")));
        } else if (parameter.Type.IsArray) {
          if (changed.Contains(parameter))
            this.Refuse(InexpressibleDescriptor, $"the array parameter '{parameter.Name}' is assigned, which a PowerBASIC array passed by reference would carry back to the caller");
          parameters.Add(new(false, name, type) { IsArray = true });
        } else {
          parameters.Add(new(true, name, type));
        }
      }

      foreach (var local in function.Locals)
        this.LocalName(local);

      if (function.ReturnType.IsArray && !pooledResult) {
        this._result = PowerBasicNaming.Free("result", this._localNames.Contains);
        this._localNames.Add(this._result);
        parameters.Add(new(false, this._result, this.TypeName(function.ReturnType)) { IsArray = true });
      }

      var body = new List<PbStatement>();
      if (guarded)
        this._stateName = this.Temporary(IrType.I16, "PlyState");
      this.Into(body, () => this.Block(function.Body, true));
      if (guarded)
        body = this.Handled(body);
      // PB-Compiler 0d73acbe reached an array parameter through the block that first named it: an
      // element written or read in two branches found no array in the second. UBOUND in the entry block
      // names every array parameter where each later use sees it. The pin 8e2e3064 reads such arrays
      // in IF, SELECT CASE and loop branches without it; the touch stays for older builds.
      var arrays = parameters.Where(parameter => parameter.IsArray).ToList();
      var touches = new List<PbStatement>();
      if (arrays.Count > 0) {
        var bound = this.Temporary(IrType.I32, "bound");
        touches.AddRange(arrays.Select(array => new PbAssign(new PbName(bound), new PbCall(new PbName("UBOUND"), [new PbName(array.Name)]))));
      }

      var variables = new List<PbVariable>();
      variables.AddRange(function.Locals.Where(local => !function.Parameters.Contains(local)).Distinct().Select(this.LocalOf));
      variables.AddRange(this._temps);
      var declarations = new List<PbStatement>();
      if (variables.Count > 0)
        declarations.Add(new PbLocal(variables));
      if (callsInit)
        declarations.Add(new PbIf([new(new PbUnary("NOT", new PbName(ReadyName)), [new PbCallStatement(InitName, [])])], null));

      var returns = !this._isFunction ? null : pooledResult ? new PbTypeName("LONG") : this.TypeName(function.ReturnType);
      var written = new PbProcedure(this._procedure, parameters, returns, [.. declarations, .. touches, .. body]);
      this.Region(function, this._procedure, declarations.Count + touches.Count);
      List<PbProcedure> procedures = guarded ? [written, this.Wrapper(this._functions[function.Name], written)] : [written];
      if (this._boundaries.ContainsKey(function.Name))
        procedures.Add(this.Boundary(function, procedures[^1]));
      return procedures;
    }

    /// <summary>
    /// The body of a procedure with a try, which handles its errors: the handler armed first; after the
    /// statements, the handler, which takes the error into the exception in flight and resumes at the
    /// dispatch of the region the error comes from, or - from outside every try - leaves the exception
    /// pending for the wrapper; then the finally blocks as subroutines. The handler stays armed to the
    /// end: <c>ON ERROR GOTO 0</c> would make a later error of the procedure end the program rather than
    /// reach its caller's handler.
    /// </summary>
    private List<PbStatement> Handled(List<PbStatement> body) {
      var handler = this.Label("PlyHandler");
      var pending = this.Label("PlyPass");
      var exit = new PbExit(this._isFunction ? "FUNCTION" : "SUB");
      return [
        new PbOnError(handler),
        .. body,
        exit,
        new PbLabel(handler),
        new PbCallStatement(CaughtName, [new PbName("ERR")]),
        .. this._dispatches.Select(dispatch => new PbIf([new(new PbBinary(new PbName(this._stateName!), "=", new PbInteger(dispatch.State)), [new PbResume(dispatch.Label)])], null)),
        new PbResume(pending),
        new PbLabel(pending),
        new PbAssign(new PbName(PendingName), new PbInteger(-1)),
        .. this._subroutines.Count > 0 ? [exit, .. this._subroutines] : (IEnumerable<PbStatement>)[]
      ];
    }

    /// <summary>
    /// The procedure the module calls for a function with a try: it calls the one that handles the
    /// errors, then raises again, into its own caller's handler, the exception that one left pending.
    /// </summary>
    private PbProcedure Wrapper(string name, PbProcedure handled) {
      var arguments = handled.Parameters.Select(parameter => parameter.IsArray ? new PbArrayArgument(parameter.Name) : (PbExpression)new PbName(parameter.Name)).ToList();
      PbStatement call = handled.Returns is null
        ? new PbCallStatement(handled.Name, arguments)
        : new PbAssign(new PbName(name), arguments.Count == 0 ? new PbName(handled.Name) : new PbCall(new PbName(handled.Name), arguments));
      return new PbProcedure(name, handled.Parameters, handled.Returns, [
        call,
        new PbIf([new(new PbName(PendingName), [new PbAssign(new PbName(PendingName), new PbInteger(0)), new PbAssign(new PbName(ThrownName), new PbInteger(-1)), new PbError(new PbName(ErrCodeName))])], null)
      ]);
    }

    /// <summary>The locals a body assigns, and the targets of its steps.</summary>
    private static HashSet<IrLocal> Changed(IrBlock body) {
      var changed = new HashSet<IrLocal>();
      foreach (var statement in Flattened(body).OfType<IrAssign>())
        changed.Add(statement.Local);
      foreach (var step in IrTree.Nodes(body).OfType<IrStep>())
        if (step.Target is IrLocalRef { Local: var stepped })
          changed.Add(stepped);

      return changed;
    }

    /// <summary>A statement and every statement nested in it, blocks left out.</summary>
    private static IEnumerable<IrStmt> Flattened(IrStmt statement) => statement is IrBlock block
      ? block.Statements.SelectMany(Flattened)
      : IrTree.Blocks(statement).SelectMany(Flattened).Prepend(statement);

    private void Block(IrBlock block, bool last) {
      for (var index = 0; index < block.Statements.Count; ++index) {
        this._point = new(block, index);
        this.Statement(block.Statements[index], last && index == block.Statements.Count - 1);
      }

      this._point = null;
    }

    private void Statement(IrStmt statement, bool last) {
      if (this.ArrayStatement(statement) || this.ObjectStatement(statement) || this.ListStatement(statement) || this.FunctionStatement(statement))
        return;

      switch (statement) {
        case IrBlock block:
          this.Block(block, last);
          break;
        case IrDeclare { Initializer: { } initializer } declare:
          this.Assign(declare.Local, initializer);
          break;
        case IrDeclare:
          break;
        case IrAssign assign:
          this.Assign(assign.Local, assign.Value);
          break;
        case IrGlobalAssign assign:
          this.Store(new PbName(this._globals[assign.Global.Name]), assign.Global.Type, assign.Value);
          break;
        case IrStore store:
          this.ElementStore(store);
          break;
        case IrExprStmt { Expression: IrCall call } when this.IsSub(call.Function):
          this._out.Add(new PbCallStatement(this.FunctionName(call.Function), this.Arguments(call)));
          break;
        case IrExprStmt { Expression: IrCall call } when this.ReturnsArray(call.Function):
          this.CallInto(new PbName(this.Temporary(call.Type, "unused")), call.Type, call);
          break;
        case IrExprStmt { Expression: IrStep step }:
          this.Step(step, false);
          break;
        case IrExprStmt { Expression: IrIntrinsic { Type.Kind: IrTypeKind.Void } intrinsic }:
          this.VoidIntrinsic(intrinsic);
          break;
        case IrExprStmt { Expression: IrHost { Op: IrHostOp.WriteOutput, Arguments: [var written] } }:
          // Standard output without the line's end: the text carries its own.
          this._out.Add(new PbPrint(this.Printed(written)) { Continues = true });
          break;
        case IrExprStmt { Expression: var expression }:
          var value = this.Expression(expression);
          if (!Pure(expression))
            this._out.Add(new PbAssign(new PbName(this.Temporary(expression.Type, "discard")), value));
          break;
        case IrWriteLine line:
          this._out.Add(new PbPrint(this.Printed(line.Value)));
          break;
        case IrIf conditional:
          this.If(conditional);
          break;
        case IrWhile loop:
          this.Loop(loop.Condition, true, loop.Body, null);
          break;
        case IrDoWhile loop:
          this.Loop(loop.Condition, false, loop.Body, null);
          break;
        case IrFor loop:
          this.Loop(loop.Condition, true, loop.Body, loop.Step);
          break;
        case IrSwitch choice:
          this.Switch(choice);
          break;
        case IrBreak:
          this.Break();
          break;
        case IrContinue:
          this.Continue();
          break;
        case IrReturn ret:
          this.Return(ret, last);
          break;
        case IrThrow thrown:
          this.Throw(thrown.Exception);
          break;
        case IrTry attempt:
          this.Try(attempt);
          break;
        case IrRethrow:
          this.Rethrow();
          break;
        default:
          this.ControlRefused(statement.GetType().Name[2..]);
          break;
      }
    }

    /// <summary>Whether a function of the module is a <c>SUB</c>: it returns nothing.</summary>
    private bool IsSub(string function) => this._functionsByName.TryGetValue(function, out var called) && called.ReturnType.Representation == IrType.Void;

    /// <summary>Whether a function of the module returns an array, which its SUB writes into the caller's.</summary>
    private bool ReturnsArray(string function) => this._functionsByName.TryGetValue(function, out var called) && called.ReturnType.IsArray && !this.ReturnsPooled(function);

    /// <summary>
    /// The call of a function that returns an array, into an array variable: the variable is given one
    /// element first, because PB-Compiler's pb35 passes no array that was never dimensioned, and the
    /// SUB redimensions it. An array the call also reads goes through a temporary, which is then copied.
    /// </summary>
    private void CallInto(PbExpression target, IrType type, IrCall call) {
      var arguments = this.Arguments(call);
      if (target is PbName { Name: var name } && arguments.Any(argument => argument is PbArrayArgument { Name: var passed } && string.Equals(passed, name, StringComparison.OrdinalIgnoreCase))) {
        var temporary = new PbName(this.Temporary(type, "made"));
        this.Into(temporary, call.Function, arguments);
        this.Copy(target, temporary);
        return;
      }

      this.Into(target, call.Function, arguments);
    }

    private void Into(PbExpression target, string function, List<PbExpression> arguments) {
      this._out.Add(new PbReDim(target, new(new PbInteger(0), new PbInteger(0))));
      this._out.Add(new PbCallStatement(this.FunctionName(function), [.. arguments, new PbArrayArgument(((PbName)target).Name)]));
    }

    /// <summary>An array copied element by element into another, which is redimensioned to its bounds first.</summary>
    private void Copy(PbExpression target, PbExpression source) {
      var bound = new PbName(this.Temporary(IrType.I32, "bound"));
      var index = new PbName(this.Temporary(IrType.I32, "index"));
      this._out.Add(new PbAssign(bound, new PbCall(new PbName("UBOUND"), [source])));
      this._out.Add(new PbReDim(target, new(new PbInteger(0), bound)));
      this._out.Add(new PbAssign(index, new PbInteger(0)));
      this._out.Add(new PbDoLoop(new(false, new PbBinary(index, "<=", bound)), null, [
        new PbAssign(new PbCall(target, [index]), new PbCall(source, [index])),
        new PbAssign(index, new PbBinary(index, "+", new PbInteger(1)))
      ]));
    }

    /// <summary>The run-time error PowerBASIC raises for a library exception, or <see langword="null"/>.</summary>
    private static int? NumberOf(IrClassType type) {
      if (type == IrExceptionClass.DivideByZeroException)
        return 11;
      if (type == IrExceptionClass.OverflowException)
        return 6;
      if (type == IrExceptionClass.IndexOutOfRangeException)
        return 9;
      if (type == IrExceptionClass.ArgumentException || type == IrExceptionClass.ArgumentOutOfRangeException)
        return 5;
      return null;
    }

    /// <summary>An assignment of a local.</summary>
    private void Assign(IrLocal local, IrExpr value) => this.Store(new PbName(this.LocalName(local)), local.Type, value);

    /// <summary>
    /// The assignment of a variable, an element or a member: an array only from a new array, as
    /// <c>REDIM</c> (PowerBASIC copies an array where the IR shares it); a wrapping sum or difference
    /// of 32 bits straight into a variable of its type, whose store wraps it; anything else as its value.
    /// </summary>
    private void Store(PbExpression target, IrType type, IrExpr value) {
      if (type.IsArray) {
        this.ArrayStore(target, type, value);
        return;
      }

      if (this.Direct(type, value) is { } direct) {
        this._out.Add(new PbAssign(target, direct));
        return;
      }

      this._out.Add(new PbAssign(target, this.Expression(value)));
    }

    /// <summary>An array variable given a new array: <c>REDIM</c> with its length, then its elements for an array of values.</summary>
    private void ArrayStore(PbExpression target, IrType type, IrExpr value) {
      switch (value) {
        case IrNewArray created:
          var length = this.Expression(created.Length);
          if (length is not PbInteger { Value: >= 0 }) {
            // A negative length is the IR's overflow; PowerBASIC would stop with an error no handler traps.
            if (length is not PbName) {
              var held = new PbName(this.Temporary(IrType.I32, "length"));
              this._out.Add(new PbAssign(held, length));
              length = held;
            }

            this._out.Add(new PbIf([new(new PbBinary(length, "<", new PbInteger(0)), [new PbError(new PbInteger(ErrorNumbers[IrTrap.IntegerOverflow]))])], null));
          }

          this._out.Add(new PbReDim(target, new(new PbInteger(0), Minus(length, 1))));
          break;
        case IrIntrinsic { Op: IrIntrinsicOp.ArrayOf } made:
          var elements = this.Sequence(made.Arguments);
          this._out.Add(new PbReDim(target, new(new PbInteger(0), new PbInteger(elements.Count - 1))));
          for (var index = 0; index < elements.Count; ++index)
            this._out.Add(new PbAssign(new PbCall(target, [new PbInteger(index)]), elements[index]));
          break;
        case IrCall call when this.ReturnsArray(call.Function):
          this.CallInto(target, type, call);
          break;
        default:
          if (!this.ListIntoArray(target, value))
            this.Refuse(InexpressibleDescriptor, $"an array of type '{type}' assigned from another array, which PowerBASIC would copy where the IR shares it");
          break;
      }
    }

    /// <summary>A value less a constant, folded into a literal.</summary>
    private static PbExpression Minus(PbExpression value, long amount) => value is PbInteger { Hex: false } literal ? literal with { Value = literal.Value - amount } : new PbBinary(value, "-", new PbInteger(amount));

    /// <summary>A variable, an element of one: what an assignment can write; <see langword="null"/> for anything else.</summary>
    private PbExpression? Place(IrExpr expression) {
      switch (expression) {
        case IrLocalRef reference:
          return new PbName(this.LocalName(reference.Local));
        case IrGlobalRef global:
          return new PbName(this._globals[global.Global.Name]);
        case IrArrayLoad load when this.IsPooledValue(load.Array):
          return this.PooledLoad(load);
        case IrArrayLoad load when this.Place(load.Array) is { } array:
          return new PbCall(array, [this.Expression(load.Index)]);
        default:
          return null;
      }
    }

    private void ElementStore(IrStore store) {
      if (this.Place(store.Array) is not { } array) {
        this.Refuse(InexpressibleDescriptor, "a store into an array that is no variable");
        return;
      }

      var operands = this.Sequence([store.Index, store.Value]);
      this._out.Add(new PbAssign(new PbCall(array, [operands[0]]), operands[1]));
    }

    private void If(IrIf conditional) {
      var branches = new List<PbIfBranch> { new(this.Expression(conditional.Condition), this.Statements(conditional.Then)) };
      var otherwise = conditional.Else;
      while (otherwise is { Statements: [IrIf next] }) {
        this._point = new(otherwise, 0);
        var (statements, condition) = this.Isolated(next.Condition);
        if (statements.Count > 0)
          break;

        branches.Add(new(condition, this.Statements(next.Then)));
        otherwise = next.Else;
      }

      var rest = otherwise is { Statements.Count: > 0 } ? this.Statements(otherwise) : null;
      this._out.Add(new PbIf(branches, rest));
    }

    /// <summary>
    /// A loop as a <c>DO</c> loop: the test before every pass (<paramref name="pretest"/>) or after it,
    /// a step after the pass that a <c>continue</c> also reaches. A test that needs statements of its
    /// own is written inside the loop, ending it with <c>EXIT DO</c>.
    /// </summary>
    private void Loop(IrExpr condition, bool pretest, IrBlock body, IrBlock? step)
      => this.Loop(() => this.Isolated(condition), pretest, [], body, () => step is null ? [] : this.Statements(step));

    /// <summary>A loop whose test, statements before the body and step are PowerBASIC already: the loop over a list.</summary>
    private void Loop(Func<(List<PbStatement> Statements, PbExpression Value)> condition, bool pretest, List<PbStatement> head, IrBlock body, Func<List<PbStatement>> step) {
      var frame = new Frame(true) { TryDepth = this._tries.Count };
      // The condition runs at the loop's head, which is no point of a block: the facts before the loop miss what its body changes.
      this._point = null;
      var (testStatements, test) = condition();
      this._frames.Push(frame);
      var pass = new List<PbStatement>(head);
      pass.AddRange(this.Statements(body));
      this._frames.Pop();
      var after = step();
      var always = test is PbInteger { Value: -1 };
      var inline = testStatements.Count == 0 && !always;
      var statements = new List<PbStatement>();
      PbLoopTest? pre = null;
      PbLoopTest? post = null;
      var exit = testStatements.Count > 0 ? new PbIf([new(Negate(test), [new PbExit("DO")])], null) : null;
      if (pretest) {
        if (inline)
          pre = new(false, test);
        else if (exit is not null)
          statements.AddRange([.. testStatements, exit]);
        statements.AddRange(pass);
        if (frame.Label is { } label)
          statements.Add(new PbLabel(label));
        statements.AddRange(after);
      } else {
        statements.AddRange(pass);
        if (frame.Label is { } label)
          statements.Add(new PbLabel(label));
        if (inline)
          post = new(false, test);
        else if (exit is not null)
          statements.AddRange([.. testStatements, exit]);
      }

      this._out.Add(new PbDoLoop(pre, post, statements));
    }

    /// <summary>The negation of a condition, without a double <c>NOT</c>.</summary>
    private static PbExpression Negate(PbExpression condition) => condition is PbUnary { Operator: "NOT" } not ? not.Operand : new PbUnary("NOT", condition);

    /// <summary>
    /// A <c>switch</c>: <c>SELECT CASE</c> with a <c>CASE</c> per section. PB-Compiler takes no <c>QUAD</c>
    /// as the subject of a <c>SELECT CASE</c>, so a switch on a 64-bit integer compares its halves, held
    /// once, with those of each label in an <c>IF</c> chain.
    /// </summary>
    private void Switch(IrSwitch choice) {
      var type = choice.Value.Type;
      var value = this.Expression(choice.Value);
      var quad = type.IsLong ? this.Reinterpreted(type, IrType.I64, value) : value;
      if (!ReferenceEquals(quad, value))
        quad = this.Kept(IrType.I64, quad);
      var halves = type.IsLong ? (High: this.Kept(IrType.U32, this.CallHelper(PowerBasicHelpers.High64, quad)), Low: this.Kept(IrType.U32, this.CallHelper(PowerBasicHelpers.Low64, quad))) : default;
      PbExpression Matches(long label) => new PbBinary(
        new PbBinary(halves.High!, "=", this.Literal(IrType.U32, (long)((ulong)label >> 32))), "AND", new PbBinary(halves.Low!, "=", this.Literal(IrType.U32, (uint)label)));

      var frame = new Frame(false) { TryDepth = this._tries.Count };
      this._frames.Push(frame);
      var cases = new List<PbCase>();
      var branches = new List<PbIfBranch>();
      List<PbStatement>? otherwise = null;
      foreach (var section in choice.Sections) {
        var body = this.Statements(WithoutTrailingBreak(section.Body));
        if (section.IsDefault)
          otherwise = body;
        else if (type.IsLong)
          branches.Add(new(section.Labels.Select(Matches).Aggregate((left, right) => new PbBinary(left, "OR", right)), body));
        else
          cases.Add(new([.. section.Labels.Select(label => new PbCaseClause(this.Literal(type, label)))], body));
      }

      this._frames.Pop();
      if (!type.IsLong)
        this._out.Add(new PbSelect(value, cases, otherwise));
      else if (branches.Count > 0)
        this._out.Add(new PbIf(branches, otherwise));
      else
        this._out.AddRange(otherwise ?? []);
      if (frame.Label is { } label)
        this._out.Add(new PbLabel(label));
    }

    /// <summary>A section's statements without the <c>break</c> that ends it, which PowerBASIC's <c>CASE</c> does not need.</summary>
    private static IrBlock WithoutTrailingBreak(IrBlock block) {
      if (block.Statements.Count == 0)
        return block;

      return block.Statements[^1] switch {
        IrBreak => new IrBlock([.. block.Statements.Take(block.Statements.Count - 1)]),
        IrBlock inner => new IrBlock([.. block.Statements.Take(block.Statements.Count - 1), WithoutTrailingBreak(inner)]),
        _ => block
      };
    }

    private void Break() {
      if (this._frames.Count == 0) {
        this.ControlRefused("break outside a loop");
        return;
      }

      var frame = this._frames.Peek();
      this.Unwind(frame.TryDepth);
      if (frame.IsLoop) {
        this._out.Add(new PbExit("DO"));
        return;
      }

      frame.Label ??= this.Label("EndSelect");
      this._out.Add(new PbGoTo(frame.Label));
    }

    private void Continue() {
      var frame = this._frames.FirstOrDefault(candidate => candidate.IsLoop);
      if (frame is null) {
        this.ControlRefused("continue outside a loop");
        return;
      }

      this.Unwind(frame.TryDepth);
      frame.Label ??= this.Label("Continue");
      this._out.Add(new PbGoTo(frame.Label));
    }

    private void Return(IrReturn ret, bool last) {
      if (ret.Value is { } value) {
        if (this.ReturnsPooled(this._function))
          this._out.Add(new PbAssign(new PbName(this._procedure), this.Handle(value)));
        else if (this._result is null)
          this.Store(new PbName(this._procedure), value.Type, value);
        else if (value is IrLocalRef { Local: var returned } && !this._parameters.Contains(returned))
          // A local array, which nothing reads after the return: a copy shares nothing the IR shares.
          this.Copy(new PbName(this._result), new PbName(this.LocalName(returned)));
        else
          this.ArrayStore(new PbName(this._result), value.Type, value);
      }

      this.Unwind(0);
      if (!last)
        this._out.Add(new PbExit(this._isFunction ? "FUNCTION" : "SUB"));
    }

    /// <summary>
    /// A step by one: the target read, one added or subtracted in its type, the result stored. As an
    /// expression it is the value before (<see cref="IrStep.Postfix"/>) or after, held in a temporary.
    /// </summary>
    private PbExpression Step(IrStep step, bool value) {
      IrExpr target = step.Target;
      if (step.Target is IrArrayLoad load) {
        // The step reads the element and writes it: a shared array is evaluated once, before the index (#4529).
        var array = load.Array;
        if (array is not IrLocalRef && this.IsPooledValue(array)) {
          var handle = new IrLocal(this.Hold(IrType.I32, "handle"), array.Type);
          this._locals[handle] = handle.Name;
          this._pooledArrays.Add(handle);
          this._out.Add(new PbAssign(new PbName(handle.Name), this.Expression(array)));
          array = new IrLocalRef(handle);
        }

        var index = new IrLocal(this.Hold(IrType.I32, "index"), IrType.I32);
        this._locals[index] = index.Name;
        this._out.Add(new PbAssign(new PbName(index.Name), this.Expression(load.Index)));
        target = load with { Array = array, Index = new IrLocalRef(index) };
      }

      var place = this.Place(target);
      if (place is null)
        return this.Inexpressible("a step of something that is no variable");

      string? held = null;
      if (value && step.Postfix) {
        held = this.Hold(step.Type, "before");
        this._out.Add(new PbAssign(new PbName(held), place));
      }

      this.Store(place, step.Type, Stepped(target, step));
      if (value && !step.Postfix) {
        held = this.Hold(step.Type, "after");
        this._out.Add(new PbAssign(new PbName(held), place));
      }

      return held is null ? new PbInteger(0) : new PbName(held);
    }

    /// <summary>The IR of the stepped value: the target plus or minus one in its type, wrapping or trapping as the step says.</summary>
    private static IrExpr Stepped(IrExpr target, IrStep step) {
      var type = step.Type;
      if (type.IsFloat)
        return new IrBinary(step.Increment ? IrBinaryOp.Add : IrBinaryOp.Subtract, target, new IrConst(type, IrOperators.Bits(type, 1.0)));

      var op = step.Increment ? step.Trap ? IrBinaryOp.AddChecked : IrBinaryOp.Add : step.Trap ? IrBinaryOp.SubtractChecked : IrBinaryOp.Subtract;
      if (type.IsWord || type.IsLong)
        return new IrBinary(op, target, new IrConst(type, 1));

      // A narrow integer steps in 32 bits and converts back, wrapping or trapping.
      var widened = new IrConvert(IrType.I32, target);
      return new IrConvert(type, new IrBinary(op, widened, new IrConst(IrType.I32, 1)), step.Trap ? IrConversion.Trap : IrConversion.Wrap);
    }

    /// <summary>An intrinsic without a result as a statement: the copy and the fill of an array, element by element.</summary>
    private void VoidIntrinsic(IrIntrinsic intrinsic) {
      switch (intrinsic.Op) {
        case IrIntrinsicOp.ArrayCopy:
          // An array, a table among them, is written as a variable: its name.
          var copy = this.Sequence(intrinsic.Arguments);
          this.CopyLoop(this.View(intrinsic.Arguments[0], copy[0]), copy[1], this.View(intrinsic.Arguments[2], copy[2]), copy[3], copy[4]);
          break;
        case IrIntrinsicOp.ArrayFill or IrIntrinsicOp.ArrayClear when this.IsPooledValue(intrinsic.Arguments[0]) || this.Place(intrinsic.Arguments[0]) is not null:
          // The IR clears arrays of numbers only.
          var element = intrinsic.Arguments[0].Type.Element!;
          var array = this.View(intrinsic.Arguments[0], this.Expression(intrinsic.Arguments[0]));
          var fill = intrinsic.Op == IrIntrinsicOp.ArrayFill ? this.Expression(intrinsic.Arguments[1]) : this.Literal(element, 0);
          this.FillLoop(array, fill, element);
          break;
        default:
          this.Inexpressible(intrinsic.Op.ToString());
          break;
      }
    }

    /// <summary>
    /// The copy of a range of elements, forward or backward so that an overlapping range of one array
    /// is copied as a whole, after the bounds test of <c>Array.Copy</c>.
    /// </summary>
    private void CopyLoop(ArrayView source, PbExpression from, ArrayView destination, PbExpression to, PbExpression count) {
      var (s, d, n, i) = (this.Hold(IrType.I32, "from"), this.Hold(IrType.I32, "to"), this.Hold(IrType.I32, "count"), this.Temporary(IrType.I32, "i"));
      this._out.Add(new PbAssign(new PbName(s), from));
      this._out.Add(new PbAssign(new PbName(d), to));
      this._out.Add(new PbAssign(new PbName(n), count));
      var outside = new PbBinary(new PbBinary(new PbBinary(new PbName(s), "<", new PbInteger(0)), "OR", new PbBinary(new PbName(d), "<", new PbInteger(0))), "OR",
        new PbBinary(new PbBinary(new PbName(n), "<", new PbInteger(0)), "OR",
          new PbBinary(new PbBinary(new PbBinary(new PbName(s), "+", new PbName(n)), ">", source.Length), "OR", new PbBinary(new PbBinary(new PbName(d), "+", new PbName(n)), ">", destination.Length))));
      this._out.Add(new PbIf([new(outside, [new PbError(new PbInteger(ErrorNumbers[IrTrap.IndexOutOfRange]))])], null));
      PbStatement Move(PbExpression offset) => new PbAssign(destination.At(new PbBinary(new PbName(d), "+", offset)), source.At(new PbBinary(new PbName(s), "+", offset)));
      var forward = new List<PbStatement> {
        new PbAssign(new PbName(i), new PbInteger(0)),
        new PbDoLoop(new(false, new PbBinary(new PbName(i), "<", new PbName(n))), null, [Move(new PbName(i)), new PbAssign(new PbName(i), new PbBinary(new PbName(i), "+", new PbInteger(1)))])
      };
      var backward = new List<PbStatement> {
        new PbAssign(new PbName(i), new PbBinary(new PbName(n), "-", new PbInteger(1))),
        new PbDoLoop(new(false, new PbBinary(new PbName(i), ">=", new PbInteger(0))), null, [Move(new PbName(i)), new PbAssign(new PbName(i), new PbBinary(new PbName(i), "-", new PbInteger(1)))])
      };
      this._out.Add(new PbIf([new(new PbBinary(new PbName(s), ">=", new PbName(d)), forward)], backward));
    }

    /// <summary>Every element of an array set to a value.</summary>
    private void FillLoop(ArrayView array, PbExpression value, IrType element) {
      PbExpression held = value;
      if (!this.IsHeld(value)) {
        held = new PbName(this.Hold(element));
        this._out.Add(new PbAssign(held, value));
      }

      var i = this.Temporary(IrType.I32, "i");
      this._out.Add(new PbAssign(new PbName(i), new PbInteger(0)));
      this._out.Add(new PbDoLoop(new(false, array.Below(new PbName(i))), null,
        [new PbAssign(array.At(new PbName(i)), held), new PbAssign(new PbName(i), new PbBinary(new PbName(i), "+", new PbInteger(1)))]));
    }

    /// <summary>An array as a loop over it sees it: its element at an index, its length and the test of an index within it.</summary>
    private sealed record ArrayView(System.Func<PbExpression, PbExpression> At, PbExpression Length, System.Func<PbExpression, PbExpression> Below);

    /// <summary>The view of an array written: a native array's elements and <c>UBOUND</c>; a handle's elements in its store and its count, the handle held.</summary>
    private ArrayView View(IrExpr array, PbExpression written) {
      if (!this.IsPooledValue(array))
        return new(index => new PbCall(written, [index]), new PbBinary(new PbCall(new PbName("UBOUND"), [written]), "+", new PbInteger(1)),
          index => new PbBinary(index, "<=", new PbCall(new PbName("UBOUND"), [written])));

      var handle = written is PbName ? written : this.Kept(IrType.I32, written);
      var store = this.ArrayStoreOf(array.Type);
      var length = new PbCall(new PbName(this.SequenceProcedure("{Len}")), [handle]);
      return new(index => this.PooledElement(store, handle, index), length, index => new PbBinary(index, "<", length));
    }

  }

}
