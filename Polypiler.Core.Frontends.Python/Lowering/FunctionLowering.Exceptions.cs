using System.Collections.Generic;
using System.Linq;
using Polypiler.Core.Frontends.Python.Ast;
using Polypiler.Core.Frontends.Python.Model;
using Polypiler.Core.Frontends.Python.Resolution;
using Polypiler.Core.Frontends.Python.Typing;
using Polypiler.Core.IR;
using static Polypiler.Core.Frontends.Python.Lowering.Ir;

namespace Polypiler.Core.Frontends.Python.Lowering;

/// <summary>
/// Exceptions: <c>raise</c> of a class or of an exception, bare <c>raise</c> in a handler, and
/// <c>try</c> with <c>except</c> clauses tried in order - each catches its class and every class
/// derived from it - <c>else</c>, which runs only when the body ended normally and which the handlers
/// do not protect, and <c>finally</c>, which runs on every exit.
/// </summary>
internal sealed partial class FunctionLowering {

  /// <summary>
  /// <c>raise E</c>, <c>raise E("m")</c>, <c>raise e</c>, and bare <c>raise</c>, which raises the
  /// exception being handled again. <c>raise E from C</c> makes <c>E</c>, then <c>C</c>, and raises
  /// <c>E</c>: the cause shows only in a traceback and in <c>__cause__</c>, which the import does not
  /// take, so a cause is evaluated for what it does and not kept.
  /// </summary>
  private IEnumerable<IrStmt> RaiseStatement(PyNode statement) {
    if (statement.Node("exc") is not { } raised)
      return [new IrRethrow()];

    var exception = this.Raised(raised);
    if (statement.Node("cause") is not { } cause)
      return [new IrThrow(exception)];

    // The cause's own statements and what it does run after the exception is made: it is held first.
    var held = this._prefix.Count;
    var made = this.Cause(cause);
    List<IrStmt> effects = [.. this._prefix.Skip(held), .. made is null ? [] : new IrStmt[] { new IrExprStmt(made) }];
    this._prefix.RemoveRange(held, this._prefix.Count - held);
    if (effects.Count == 0)
      return [new IrThrow(exception)];

    var temporary = this.Fresh("raised", exception.Type);
    return [new IrDeclare(temporary, exception), .. effects, new IrThrow(Ref(temporary))];
  }

  /// <summary>The exception a <c>raise</c> raises: a class of exception made without a message or with one, or an exception.</summary>
  private IrExpr Raised(PyNode raised) {
    var callee = raised.Is("Call") ? raised.Node("func")! : raised;
    if (Classes.IsStructError(this.Scope.Module, callee, this.Scope.Resolve)) {
      var error = this.HandlerClass(callee);
      return raised.Is("Call") ? this.Construct(raised, error).Item1 : this.NewException(error, new IrStrConst(""));
    }

    if (callee.Is("Name") && this.Scope.Resolve(callee) == Binding.Class && this.Scope.Class(callee) is { IsException: true } type)
      // A class raised without arguments: an exception whose message is empty, as str(e) gives it.
      return raised.Is("Call") ? this.Construct(raised, type).Item1 : this.NewException(type, new IrStrConst(""));

    var value = this.Value(raised);
    return value.Type is { Kind: PyKind.Object, Class.IsException: true }
      ? value.Value
      : throw this.Refuse(raised, PythonFrontend.UnsupportedExceptionDescriptor, $"exception construct 'raise of a value of the type {value.Type}, which raises TypeError,' is not supported by the Python frontend");
  }

  /// <summary>
  /// What the cause of <c>raise … from</c> does, or <see langword="null"/> where it does nothing: a
  /// class of exception, an exception made of a message, <c>None</c>, or a value of an exception or
  /// an optional one. Any other cause raises <c>TypeError</c> in CPython and is refused.
  /// </summary>
  private IrExpr? Cause(PyNode cause) {
    var callee = cause.Is("Call") ? cause.Node("func")! : cause;
    if (callee.Is("Name") && this.Scope.Resolve(callee) == Binding.Class)
      return cause.Nodes("args") is [var message] ? Effect(this.Value(message).Value) : null;

    // None, or a call that gives None, is evaluated as a statement is: no value is held.
    var value = this.TypeOf(cause).Kind == PyKind.None ? this.Lower(cause) : this.Value(cause);
    var exception = value.Type.Kind == PyKind.Optional ? value.Type.Element! : value.Type;
    return value.Type.Kind == PyKind.None || exception is { Kind: PyKind.Object, Class.IsException: true }
      ? Effect(value.Value)
      : throw this.Refuse(cause, PythonFrontend.UnsupportedExceptionDescriptor, $"exception construct 'raise … from a value of the type {value.Type}, which raises TypeError,' is not supported by the Python frontend");

    static IrExpr? Effect(IrExpr value) => value is IrConst or IrBigConst or IrLocalRef or IrStrConst or IrConstRef ? null : value;
  }

  /// <summary>
  /// <c>try</c>: the body, a catch clause per class an <c>except</c> names - a tuple of classes is one
  /// clause per class, each with the handler's statements; <c>LookupError</c> also catches the
  /// library's index and key errors - <c>else</c> under a flag the body's last statement sets, and
  /// <c>finally</c> around all of it.
  /// </summary>
  private IEnumerable<IrStmt> Try(PyNode statement) {
    // A yield inside a try with handlers is rewritten by IteratorTries (#1883); one in a finally block no target's iterator takes.
    if (this.Function.IsGenerator && ScopeResolver.ContainsYield(statement.Nodes("finalbody")))
      throw this.Refuse(statement, PythonFrontend.EscapingFunctionDescriptor, SubsetCheck.Escaping(this.Function.Name) + " (a yield inside a finally block: #760)");

    var body = this.Statements(statement.Nodes("body"));
    var orelse = statement.Nodes("orelse");
    var completed = orelse.Count > 0 ? this.Fresh("completed", IrType.Bool) : null;
    if (completed is not null)
      body.Add(Assign(completed, Bool(true)));

    var catches = new List<IrCatch>();
    var selecting = new List<System.Func<IrExpr, IrExpr>?>();
    foreach (var handler in statement.Nodes("handlers")) {
      var classes = handler.Node("type") is not { } named ? [(IrExceptionClass.Exception, null)]
        : (named.Is("Tuple") ? named.Nodes("elts") : [named]).SelectMany(name => {
          var type = this.HandlerClass(name);
          return this.Handled(type);
        }).ToList<(IrClassType Class, System.Func<IrExpr, IrExpr>? Selects)>();
      foreach (var (caught, selects) in classes) {
        IrLocal? local = null;
        var handled = new List<IrStmt>();
        if (handler.Text("name") is { } variableName) {
          // The variable's class holds every class the handler catches: LookupError's is an Exception (#1893).
          var variable = this.Function.Handled(handler);
          local = this.Fresh(variableName + "Caught", IrType.Object(caught));
          handled.Add(Assign(this.Local(variable), new IrCast(PyTypes.Ir(variable.Type), Ref(local))));
        }

        handled.AddRange(this.Statements(handler.Nodes("body")));
        catches.Add(new IrCatch(caught, local, null, new(handled)));
        selecting.Add(selects);
      }
    }

    if (selecting.Any(selects => selects is not null))
      catches = [this.Selected(catches, selecting)];

    var result = new List<IrStmt>();
    if (completed is not null)
      result.Add(new IrDeclare(completed, Bool(false)));

    IrStmt attempt = catches.Count > 0 ? new IrTry(new(body), catches, null) : new IrBlock(body);
    var protectedPart = new List<IrStmt> { attempt };
    if (completed is not null)
      protectedPart.Add(new IrIf(Ref(completed), new(this.Statements(orelse)), null));

    var final = statement.Nodes("finalbody");
    if (final.Count == 0) {
      result.AddRange(protectedPart);
      return result;
    }

    result.Add(new IrTry(new(protectedPart), [], new(this.Statements(final))));
    return result;
  }

  /// <summary>
  /// The IR classes a handler of a class catches, each with what it tests beyond the class (see
  /// <see cref="Selection"/>): those of <see cref="Classes.Caught"/>, and for <c>ValueError</c> in an
  /// import that decodes also the IR's error of invalid data, which is <c>UnicodeDecodeError</c> (#1854).
  /// </summary>
  private IEnumerable<(IrClassType Class, System.Func<IrExpr, IrExpr>? Selects)> Handled(ClassModel type) {
    var caught = Classes.Caught(type).Select(caught => (caught, this.Selection(type, caught)));
    return this._context.Decodes && Classes.IsValueError(type)
      ? caught.Append((IrExceptionClass.IoError, KindIs(IrExceptionClass.IoError, (IrIoErrorKind.InvalidData, true))))
      : caught;
  }

  /// <summary>
  /// Whether a value is of an IR class and holds what a handler tests beyond the class: what
  /// <c>isinstance</c> asks of an exception, as a handler would select it.
  /// </summary>
  private static IrExpr Selecting(IrExpr value, IrClassType type, System.Func<IrExpr, IrExpr>? selects) {
    IrExpr test = new IrTypeTest(value, IrType.Object(type));
    return selects is null ? test : Binary(IrBinaryOp.LogicalAnd, test, selects(value));
  }

  /// <summary>Tests the kind of the IR's error of the host held as an IR class (#1761).</summary>
  private static System.Func<IrExpr, IrExpr> KindIs(IrClassType caught, (IrIoErrorKind Kind, bool Equal) select)
    => error => Binary(select.Equal ? IrBinaryOp.Equal : IrBinaryOp.NotEqual, new IrFieldLoad(new IrCast(IrType.Object(caught), error), IrExceptionClass.Kind), Int32((int)select.Kind));

  /// <summary>
  /// What a handler of a class tests beyond the class, given the exception: the kind of the IR's error
  /// of the host for a subclass of <c>OSError</c> (#1761), and for <c>except Exception</c> that the
  /// exception is no <c>SystemExit</c>, which derives from <c>BaseException</c> only (#1740);
  /// <see langword="null"/> where the class is all.
  /// </summary>
  private System.Func<IrExpr, IrExpr>? Selection(ClassModel type, IrClassType caught) {
    if (Classes.Selects(type) is { } select)
      return KindIs(caught, select);

    if (type is not { Name: "Exception", Kind: ClassKind.BuiltinException } || !this._context.ExitsBySystemExit)
      return null;

    var exit = this.DeclaredException(PySystemExit.Name).Type;
    return error => Not(new IrTypeTest(error, IrType.Object(exit)));
  }

  /// <summary>
  /// The clauses of a <c>try</c> one of whose handlers tests more than its class (see
  /// <see cref="Selection"/>), as the one clause Python's handlers are: every exception caught, then
  /// each handler tested in its order and the exception raised again where none matches. The test runs
  /// when the exception reaches the handlers, after the <c>finally</c> blocks inside the <c>try</c>, as
  /// Python runs it; a filter of the IR would run before them.
  /// </summary>
  private IrCatch Selected(IReadOnlyList<IrCatch> catches, IReadOnlyList<System.Func<IrExpr, IrExpr>?> selecting) {
    var error = this.Fresh("error", IrType.Object(IrExceptionClass.Exception));
    IrStmt chain = new IrRethrow();
    for (var index = catches.Count - 1; index >= 0; --index) {
      var (clause, selects) = (catches[index], selecting[index]);
      var cast = new IrCast(IrType.Object(clause.Class), Ref(error));
      IrExpr test = clause.Class == IrExceptionClass.Exception ? Bool(true) : new IrTypeTest(Ref(error), IrType.Object(clause.Class));
      if (selects is { } select)
        test = clause.Class == IrExceptionClass.Exception ? select(Ref(error)) : Binary(IrBinaryOp.LogicalAnd, test, select(Ref(error)));

      var body = new List<IrStmt>();
      if (clause.Local is { } local)
        body.Add(new IrDeclare(local, cast));

      body.AddRange(clause.Body.Statements);
      chain = new IrIf(test, new(body), new([chain]));
    }

    return new IrCatch(IrExceptionClass.Exception, error, null, new([chain]));
  }

  /// <summary>The class an <c>except</c> names: of the module, or a built-in exception, its IR class declared.</summary>
  private ClassModel HandlerClass(PyNode name) {
    var type = this.Scope.Class(name)!;
    if (type.Ir is null && type.Kind == ClassKind.BuiltinException)
      ClassDeclarations.Exception(type, this._context);

    return type;
  }

  /// <summary>
  /// A nested <c>def</c>: the function value assigned to the local that holds it, made where the
  /// statement runs. The function is a lambda over the variables it shares with the functions it
  /// stands in - captured, never copied, so it sees every later assignment and its own assignments
  /// through <c>nonlocal</c> are seen.
  /// </summary>
  private IEnumerable<IrStmt> NestedDefinition(PyNode statement) {
    var nested = this.Function.Nested[statement.Text("name")!];
    if (nested.IsGenerator)
      return [Assign(this.NestedLocal(nested), this.LiftedGenerator(statement, nested))];

    var lowering = new FunctionLowering(this._context, this._module, nested, this);
    var (parameters, body) = lowering.Body();
    var lambda = IrLambda.Of(parameters, PyTypes.Ir(nested.Returns), lowering._locals, body);
    return [Assign(this.NestedLocal(nested), lambda)];
  }

  /// <summary>
  /// A nested generator (#1883): no target's lambda yields, so it becomes a function of the module whose
  /// first parameters are the variables it captures, and the nested function a lambda that calls it with
  /// their values. That is the generator Python runs only where those values cannot change after the
  /// <c>def</c>: each is assigned before it and never after - a <c>def</c> stands in no loop (PLY1830) -
  /// and the generator assigns none of them. It must not need the functions nested beside it either.
  /// </summary>
  private IrLambda LiftedGenerator(PyNode statement, FunctionModel nested) {
    System.Exception Refused(string reason) => this.Refuse(statement, PythonFrontend.EscapingFunctionDescriptor, SubsetCheck.Escaping(nested.Name) + $" ({reason}: #760)");

    if (nested.Nonlocals.Count > 0)
      throw Refused("a nested generator that assigns a variable of the function around it");

    var captured = new List<Variable>();
    // A name of a comprehension or a lambda is bound in Bound; every other one the function finds.
    foreach (var read in Names(nested.Body).Where(node => node.Kind == "Name" && !this._context.Bound.ContainsKey(node))) {
      if (nested.BindsOwn(read.Text("id")!) || nested.Find(read.Text("id")!) is not { } variable || captured.Contains(variable))
        continue;

      if (!ReferenceEquals(this.Function.Own(variable.Name), variable))
        throw Refused("a nested generator over a variable of a function further out");

      captured.Add(variable);
    }

    foreach (var variable in captured)
      if (this.AssignedAfter(variable, statement))
        throw Refused("a nested generator over a variable assigned after it");

    var lowering = new FunctionLowering(this._context, this._module, nested, this);
    var captures = captured.Select(variable => lowering._variables[variable] = new IrLocal(this.Unique(variable.Name), PyTypes.Ir(variable.Type))).ToList();
    var (parameters, body) = lowering.Body();
    var result = lowering.ResultType();
    if (IrClosures.Free([.. captures, .. parameters], lowering._locals, body).Count > 0)
      throw Refused("a nested generator that calls a function nested beside it");

    var name = this.Unique($"{this.Function.IrName}${nested.Name}");
    this._context.Made.Add(new IrFunction(name, false, result, [.. captures, .. parameters], lowering._locals, body));
    var arguments = parameters.Select(parameter => new IrLocal(this.Unique(parameter.Name), parameter.Type)).ToList();
    var call = new IrCall(name, result, [.. captured.Select(variable => (IrExpr)Ref(this.Local(variable))), .. arguments.Select(argument => (IrExpr)Ref(argument))]);
    return IrLambda.Of(arguments, result, [], Block(Return(call)));
  }

  /// <summary>The blocks of statements a statement holds: its bodies, its handlers' and its cases'.</summary>
  private static IEnumerable<IReadOnlyList<PyNode>> Blocks(PyNode statement)
    => new[] { statement.Nodes("body"), statement.Nodes("orelse"), statement.Nodes("finalbody") }
      .Concat(statement.Nodes("handlers").Select(handler => handler.Nodes("body")))
      .Concat(statement.Nodes("cases").Select(matchCase => matchCase.Nodes("body")));

  /// <summary>Every node of the expressions of statements, comprehensions and lambdas included, not those of the functions nested in them.</summary>
  private static IEnumerable<PyNode> Names(IReadOnlyList<PyNode> statements)
    => statements.Where(statement => statement.Kind != "FunctionDef")
      .SelectMany(statement => ScopeResolver.Expressions(statement).SelectMany(expression => ScopeResolver.Walk(expression, true)).Concat(Blocks(statement).SelectMany(Names)));

  /// <summary>Whether the function assigns a variable at or after a statement, or a function nested in it does through <c>nonlocal</c>.</summary>
  private bool AssignedAfter(Variable variable, PyNode statement) {
    bool After(PyNode node) => node.Line > statement.Line || (node.Line == statement.Line && node.Column >= statement.Column);
    var stores = Names(this.Function.Body).Where(node => node.Kind == "Name" && node.Node("ctx")?.Kind is "Store" or "Del"
      && node.Text("id") == variable.Name && !this._context.Bound.ContainsKey(node));
    return stores.Any(After) || this.Function.Nested.Values.Any(other => other.Nonlocals.Contains(variable.Name));
  }

}
