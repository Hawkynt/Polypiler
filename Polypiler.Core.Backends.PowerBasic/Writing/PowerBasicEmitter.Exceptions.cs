using System;
using System.Collections.Generic;
using System.Linq;
using Polypiler.Core.Backends.PowerBasic.Passes;
using Polypiler.Core.Backends.PowerBasic.Syntax;
using Polypiler.Core.IR;

namespace Polypiler.Core.Backends.PowerBasic;

public static partial class PowerBasicEmitter {

  /// <summary>
  /// The run-time error number a throw raises for an exception class PowerBASIC has no error of: a class
  /// of the module, or a library class no trap raises.
  /// </summary>
  public const int UserErrorNumber = 255;

  private sealed partial class Writer {

    // The exception in flight, shared by every procedure: its class, the run-time error it is raised
    // as, its message, whether a throw (rather than PowerBASIC) raised it, and whether a procedure
    // that handles errors left it to its wrapper to raise again.
    private const string ErrClassName = "PlyErrClass";
    private const string ErrCodeName = "PlyErrCode";
    private const string ErrTextName = "PlyErrText";
    private const string ThrownName = "PlyThrown";
    private const string PendingName = "PlyPending";
    private const string CaughtName = "PlyCaught";

    /// <summary>The names of the exception state, which nothing of the module may have.</summary>
    private static readonly string[] ExceptionNames = [ErrClassName, ErrCodeName, ErrTextName, ThrownName, PendingName, CaughtName];

    /// <summary>
    /// A try the statements written are inside: the state of the procedure outside it, and its finally
    /// block - a subroutine the label names, or written in place where it holds a try of its own.
    /// </summary>
    private sealed record TryRegion(int Parent, IrBlock? Finally, string? Subroutine);

    /// <summary>The exception a catch clause took, held where its body rethrows it, or <see langword="null"/>.</summary>
    private sealed record Held(string Class, string Code, string Text);

    /// <summary>Every exception class the module may throw or catch, the library's first, with its number.</summary>
    private readonly Dictionary<IrClassType, int> _classIds = new(ReferenceEqualityComparer.Instance);

    /// <summary>The functions of the module's classes, which are no procedures: an exception is its class and its message.</summary>
    private readonly HashSet<string> _members = new(StringComparer.Ordinal);

    /// <summary>The procedure that handles the errors of a function with a try, by the function's name; the function itself is a wrapper that raises again what the procedure left.</summary>
    private readonly Dictionary<string, string> _bodies = new(StringComparer.Ordinal);

    /// <summary>Whether the module catches: its procedures share the exception in flight.</summary>
    private bool _handles;

    /// <summary>Whether a throw writes the exception in flight.</summary>
    private bool _raises;

    // The state of the procedure being written: the variable that says which region an error comes
    // from, the region of the statements written, the label each region's error goes to.
    private readonly List<TryRegion> _tries = [];
    private readonly List<(int State, string Label)> _dispatches = [];
    private readonly List<PbStatement> _subroutines = [];
    private readonly Stack<Held?> _caught = new();
    private string? _stateName;
    private int _state;
    private int _states;

    /// <summary>Clears the state of exception handling of a procedure.</summary>
    private void BeginRegions() {
      this._tries.Clear();
      this._dispatches.Clear();
      this._subroutines.Clear();
      this._caught.Clear();
      this._stateName = null;
      this._state = 0;
      this._states = 0;
    }

    /// <summary>
    /// The exception classes: every library class, and every class of the module that derives from one,
    /// declares no member of its own and whose constructors each only call one of its base class with
    /// their own parameters or constants. Any other class is refused.
    /// </summary>
    private void ExceptionClasses(IrModule module) {
      foreach (var library in IrExceptionClass.All)
        this._classIds[library] = this._classIds.Count + 1;
      var functions = module.Functions.ToDictionary(function => function.Name, StringComparer.Ordinal);
      var others = new List<IrTypeDeclaration>();
      foreach (var declaration in module.Types) {
        if (declaration is IrClassType type && IrExceptionClass.IsException(type) && this.IsPlain(type, functions))
          this._classIds[type] = this._classIds.Count + 1;
        else
          others.Add(declaration);
      }

      // A field no code reads or writes has no place in its record (O0334, #2821).
      foreach (var node in module.Functions.SelectMany(function => IrTree.Nodes(function.Body)))
        if (node is IrFieldLoad load)
          this._touchedFields.Add(load.Field.Name);
      this._nullStrings = module.Functions.SelectMany(function => IrTree.Nodes(function.Body)).Concat(module.Globals.Select(global => global.Initializer).OfType<IrExpr>().SelectMany(IrTree.Nodes))
        .Any(node => node is IrNull { Type.IsString: true } or IrIsNull { Value.Type.IsString: true });
      foreach (var (store, _) in module.Functions.SelectMany(function => PowerBasicUnreadFields.Stores(function.Body, false)))
        this._touchedFields.Add(store.Field.Name);

      foreach (var declaration in this.ObjectClasses(others, module.Types, functions))
        this.Refuse(TypeUnsupportedDescriptor, $"the type '{declaration.Name}' ({declaration.GetType().Name[2..]}) has no PowerBASIC representation in profile '{profile.Name}'");

      this._handles = module.Functions.Any(function => !this._classIds.Keys.Any(type => type.Functions.Contains(function.Name)) && Flattened(function.Body).OfType<IrTry>().Any());
    }

    /// <summary>Whether an exception class of the module is nothing but its class and its message.</summary>
    private bool IsPlain(IrClassType type, Dictionary<string, IrFunction> functions)
      => type.Lineage.TakeWhile(ancestor => !ancestor.IsLibrary).All(ancestor => ancestor.Fields.Count == 0 && ancestor.Methods.Count == 0 && ancestor.Properties.Count == 0 && ancestor.StaticFields.Count == 0)
        && type.Constructors.All(constructor => BaseCall(functions[constructor.Function]) is not null);

    /// <summary>The one statement of a constructor: the call of a base constructor with the object and the constructor's parameters or constants; otherwise <see langword="null"/>.</summary>
    private static IrCall? BaseCall(IrFunction constructor)
      => constructor.Body.Statements is [IrExprStmt { Expression: IrCall call }] && call.Arguments.Count > 0 && call.Arguments[0] is IrLocalRef self && self.Local == constructor.Parameters[0]
        && call.Arguments.Skip(1).All(argument => argument is IrStrConst || argument is IrLocalRef { Local: var local } && constructor.Parameters.Contains(local))
        ? call : null;

    /// <summary>
    /// The message of a new exception: what its constructors pass down to the library's, the parameters
    /// replaced by the arguments; <see langword="null"/> for the default message; refused for an inner exception.
    /// </summary>
    private IrExpr? MessageOf(string constructor, IReadOnlyList<IrExpr> arguments) {
      while (IrExceptionClass.ConstructorOf(constructor) is null) {
        var function = this._functionsByName[constructor];
        var call = BaseCall(function)!;
        var passed = arguments;
        arguments = [.. call.Arguments.Skip(1).Select(argument => argument is IrLocalRef { Local: var local } ? passed[function.Parameters.ToList().IndexOf(local) - 1] : argument)];
        constructor = call.Function;
      }

      if (arguments.Count > 1)
        this.Refuse(InexpressibleDescriptor, "an exception with an inner exception cannot be expressed in PowerBASIC");
      return arguments.Count == 0 ? null : arguments[0];
    }

    /// <summary>The number of an exception class.</summary>
    private PbInteger ClassId(IrClassType type) => new(this._classIds[type]);

    /// <summary>The run-time error a throw of a class raises: that of its nearest library class a trap raises, otherwise <see cref="UserErrorNumber"/>.</summary>
    private static int ErrorOf(IrClassType type) => type.Lineage.Select(NumberOf).FirstOrDefault(number => number is not null) ?? UserErrorNumber;

    /// <summary>Whether a type is an exception class the module carries: a variable of one holds its message.</summary>
    private bool IsExceptionType(IrType type) => type.ClassType is { } declared && this._classIds.ContainsKey(declared);

    /// <summary>
    /// A throw. A new exception of a carried class: its message, class and error into the exception in
    /// flight, then <c>ERROR</c> with its number; in a module that catches nothing, with arguments that
    /// cannot change anything, only the <c>ERROR</c>, since nothing reads the rest.
    /// </summary>
    private void Throw(IrExpr exception) {
      if (exception is not IrNew { Type.ClassType: { } type } created || !this._classIds.ContainsKey(type)) {
        this.Refuse(InexpressibleDescriptor, "the throw of an exception other than a new one cannot be expressed in PowerBASIC");
        return;
      }

      var number = ErrorOf(type);
      if (!this._handles && created.Arguments.All(Pure)) {
        this._out.Add(new PbError(new PbInteger(number)));
        return;
      }

      var message = this.MessageOf(created.Constructor.Function, created.Arguments);
      this._raises = true;
      this._out.Add(new PbAssign(new PbName(ErrTextName), message is null ? this.Text(IrExceptionClass.DefaultMessage(type)) : this.Expression(message)));
      this._out.Add(new PbAssign(new PbName(ErrClassName), this.ClassId(type)));
      this._out.Add(new PbAssign(new PbName(ErrCodeName), new PbInteger(number)));
      this.Raise();
    }

    /// <summary>Raises the exception in flight: its error, marked as a throw's.</summary>
    private void Raise() {
      this._out.Add(new PbAssign(new PbName(ThrownName), new PbInteger(-1)));
      this._out.Add(new PbError(new PbName(ErrCodeName)));
    }

    /// <summary>
    /// A rethrow: the exception the innermost catch clause took, raised again. The verifier allows one
    /// only inside a clause, which holds the exception for it.
    /// </summary>
    private void Rethrow() {
      this.Restore(this._caught.Peek()!);
      this.Raise();
    }

    /// <summary>The exception in flight, copied into variables of the procedure.</summary>
    private Held Hold() {
      var held = new Held(this.Temporary(IrType.I16, "PlyClass"), this.Temporary(IrType.I16, "PlyCode"), this.Temporary(IrType.String, "PlyText"));
      this._out.Add(new PbAssign(new PbName(held.Class), new PbName(ErrClassName)));
      this._out.Add(new PbAssign(new PbName(held.Code), new PbName(ErrCodeName)));
      this._out.Add(new PbAssign(new PbName(held.Text), new PbName(ErrTextName)));
      return held;
    }

    /// <summary>The exception in flight, copied back from variables of the procedure.</summary>
    private void Restore(Held held) {
      this._out.Add(new PbAssign(new PbName(ErrClassName), new PbName(held.Class)));
      this._out.Add(new PbAssign(new PbName(ErrCodeName), new PbName(held.Code)));
      this._out.Add(new PbAssign(new PbName(ErrTextName), new PbName(held.Text)));
    }

    /// <summary>Sets the region an error of the statements after it comes from.</summary>
    private void Enter(int state) {
      this._state = state;
      var set = new PbAssign(new PbName(this._stateName!), new PbInteger(state));
      // A region left before any statement of it ran needs no setting of its own.
      if (this._out.Count > 0 && this._out[^1] is PbAssign { Target: PbName { Name: var name } } && name == this._stateName)
        this._out[^1] = set;
      else
        this._out.Add(set);
    }

    /// <summary>
    /// Leaves the tries from the innermost down to <paramref name="depth"/> by a jump: each one's region
    /// left and its finally block run, the innermost first.
    /// </summary>
    private void Unwind(int depth) {
      var saved = this._state;
      for (var index = this._tries.Count - 1; index >= depth; --index)
        this.Finish(index);
      this._state = saved;
    }

    /// <summary>
    /// Leaves the try at an index of the open ones: its outer region set, its finally block run - as a
    /// subroutine, or in place with the tries outside it open, an error in it going where theirs go.
    /// </summary>
    private void Finish(int index) {
      var region = this._tries[index];
      this.Enter(region.Parent);
      if (region.Subroutine is { } label) {
        this._out.Add(new PbGoSub(label));
      } else if (region.Finally is { } final) {
        var open = this._tries.Skip(index).ToList();
        this._tries.RemoveRange(index, open.Count);
        this.Block(final, false);
        this._tries.AddRange(open);
        this._state = region.Parent;
      }
    }

    /// <summary>Whether a finally block may catch, and so replace the exception in flight that runs it: it holds a try or calls a procedure, by name, as a method, as a constructor or through a function value.</summary>
    private static bool MayCatch(IrBlock final) => IrTree.Nodes(final).Any(node => node is IrCall or IrMethodCall or IrNew or IrInvoke) || Flattened(final).OfType<IrTry>().Any();

    /// <summary>
    /// The exception in flight leaves a try that does not take it: its finally block runs, the
    /// exception held across it when the block might replace it, and it is raised again in the outer region.
    /// </summary>
    private void PassOn() {
      var region = this._tries[^1];
      var held = region.Finally is { } final && MayCatch(final) ? this.Hold() : null;
      this.Finish(this._tries.Count - 1);
      if (held is not null)
        this.Restore(held);
      this.Raise();
    }

    /// <summary>
    /// A try. Its body is a region of its own: an error there goes to the handler of the procedure,
    /// which resumes at the try's dispatch. The dispatch tests the catch clauses in order - the class
    /// of the exception, then the filter - and runs the first that takes it; when none does, the finally
    /// block runs and the exception is raised again in the outer region. The finally block, a
    /// subroutine unless it holds a try (a <c>RESUME</c> forgets the <c>GOSUB</c>), runs on every way out.
    /// </summary>
    private void Try(IrTry attempt) {
      var parent = this._state;
      var subroutine = attempt.Finally is { } final && !Flattened(final).OfType<IrTry>().Any() ? this.Subroutine(final) : null;
      var region = new TryRegion(parent, attempt.Finally, subroutine);
      var end = this.Label("PlyTried");

      this._tries.Add(region);
      var body = ++this._states;
      this.Enter(body);
      this.Block(attempt.Body, false);
      this.Finish(this._tries.Count - 1);
      this._out.Add(new PbGoTo(end));
      this.Dispatch(body);
      if (attempt.Catches.Count > 0) {
        var taken = this.Label("PlyTaken");
        // The clauses' bodies are a region of their own only where a finally block must run after them.
        var catching = attempt.Finally is null ? parent : ++this._states;
        this.Enter(catching);
        foreach (var clause in attempt.Catches)
          this.Clause(attempt, clause, taken);

        this.PassOn();
        this._out.Add(new PbLabel(taken));
        this.Finish(this._tries.Count - 1);
        if (catching != parent) {
          this._out.Add(new PbGoTo(end));
          this.Dispatch(catching);
          this.PassOn();
        }
      } else {
        this.PassOn();
      }

      this._tries.RemoveAt(this._tries.Count - 1);
      this._state = parent;
      this._out.Add(new PbLabel(end));
    }

    /// <summary>The label an error of a region resumes at, written where the statements stand.</summary>
    private void Dispatch(int state) {
      var label = this.Label("PlyCatch");
      this._dispatches.Add((state, label));
      this._out.Add(new PbLabel(label));
    }

    /// <summary>
    /// A catch clause: skipped unless the class of the exception derives from its class and its filter
    /// holds; its local takes the message. A filter that must run before the finally blocks inside the
    /// try is refused, as the clauses are tested after they ran.
    /// </summary>
    private void Clause(IrTry attempt, IrCatch clause, string taken) {
      if (!IrExceptionFilter.MayRunLate(attempt, clause))
        this.Refuse(InexpressibleDescriptor, $"the exception filter of a catch of {clause.Class.Name} runs before finally blocks; it cannot be expressed in PowerBASIC profile '{profile.Name}'");

      var next = this.Label("PlyNext");
      if (clause.Class != IrExceptionClass.Exception) {
        // A class the module cannot carry is refused, and its clause takes nothing.
        var others = this._classIds.Where(pair => pair.Key.DerivesFrom(clause.Class)).Select(pair => (PbExpression)new PbBinary(new PbName(ErrClassName), "<>", new PbInteger(pair.Value)));
        this._out.Add(new PbIf([new(others.DefaultIfEmpty(new PbInteger(-1)).Aggregate((left, right) => new PbBinary(left, "AND", right)), [new PbGoTo(next)])], null));
      }

      if (clause.Local is { } local)
        this._out.Add(new PbAssign(new PbName(this.LocalName(local)), new PbName(ErrTextName)));
      if (clause.Filter is { } filter)
        this._out.Add(new PbIf([new(Negate(this.Expression(filter)), [new PbGoTo(next)])], null));

      this._caught.Push(Flattened(clause.Body).OfType<IrRethrow>().Any() ? this.Hold() : null);
      this.Block(clause.Body, false);
      this._caught.Pop();
      this._out.Add(new PbGoTo(taken));
      this._out.Add(new PbLabel(next));
    }

    /// <summary>
    /// The procedure every handler calls first: an error a throw raised is the exception in flight
    /// already; one PowerBASIC raised becomes the exception of the IR's trap that error stands for, with
    /// the default message of its class, and any other error an <c>Exception</c>.
    /// </summary>
    private PbProcedure Caught() {
      var number = new PbName("number");
      PbCase Case(int error, IrClassType type) => new([new(new PbInteger(error))], [
        new PbAssign(new PbName(ErrClassName), this.ClassId(type)),
        new PbAssign(new PbName(ErrTextName), this.Text(IrExceptionClass.DefaultMessage(type)))
      ]);
      return new PbProcedure(CaughtName, [new(true, number.Name, new("INTEGER"))], null, [
        new PbIf([new(new PbName(ThrownName), [new PbAssign(new PbName(ThrownName), new PbInteger(0)), new PbExit("SUB")])], null),
        new PbAssign(new PbName(ErrCodeName), number),
        new PbSelect(number, [.. ErrorNumbers.Select(pair => Case(pair.Value, IrExceptionClass.Of(pair.Key)))], [
          new PbAssign(new PbName(ErrClassName), this.ClassId(IrExceptionClass.Exception)),
          new PbAssign(new PbName(ErrTextName), this.Text(IrExceptionClass.DefaultMessage(IrExceptionClass.Exception)))
        ])
      ]) { IsHelper = true };
    }

    /// <summary>A finally block as a subroutine of the procedure, an error in it going where one of the try's outer region goes.</summary>
    private string Subroutine(IrBlock final) {
      var label = this.Label("PlyFinally");
      var statements = new List<PbStatement> { new PbLabel(label) };
      var frames = this._frames.ToArray();
      this._frames.Clear();
      this.Into(statements, () => this.Block(final, false));
      foreach (var frame in frames.Reverse())
        this._frames.Push(frame);
      statements.Add(new PbReturn());
      this._subroutines.AddRange(statements);
      return label;
    }

  }

}
