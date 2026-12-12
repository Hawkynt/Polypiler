using System;
using System.Collections.Generic;
using System.Collections.Immutable;
using System.Linq;
using System.Numerics;
using System.Runtime.CompilerServices;
using System.Runtime.ExceptionServices;
using System.Threading;
using Polypiler.Core.IR.Interpreter;
using Polypiler.Core.IR.Intrinsics;

namespace Polypiler.Core.IR;

public static partial class IrInterpreter {

  /// <summary>
  /// The stack of the thread a run executes on. A call of the IR nests a few frames of the interpreter;
  /// 128 MiB holds the default depth of <see cref="InterpreterOptions.DefaultMaxCallDepth"/> with room to
  /// spare, and a deeper budget ends at the stack's end with <c>PLY0121</c> rather than with the process.
  /// </summary>
  private const int RunStack = 128 << 20;

  /// <summary>
  /// Runs a function of a module and reports what it observed (#119): the value returned, the trap or the
  /// throw that left it, or the diagnostic the run was ended with, together with the trace of its effects,
  /// the steps taken, the allocations made and the deepest nesting of frames. The module is verified first and
  /// nothing of it runs when it does not verify; its globals are initialised for this run. Nothing is thrown
  /// for anything the program does: a budget, an unmodelled external, a value never assigned all end the run
  /// with <see cref="Outcome.Aborted"/>.
  /// </summary>
  /// <param name="module">The module.</param>
  /// <param name="function">The name of the function to run.</param>
  /// <param name="arguments">One value per parameter, of the parameter's very type.</param>
  /// <param name="options">The options; <see langword="null"/> for <see cref="InterpreterOptions.Default"/>.</param>
  /// <returns>What the run observed.</returns>
  /// <exception cref="ArgumentNullException"><paramref name="module"/> or <paramref name="function"/> is <see langword="null"/>.</exception>
  /// <exception cref="ArgumentException">The module has no function of the name, or <paramref name="arguments"/> is the default array.</exception>
  /// <exception cref="ArgumentOutOfRangeException">A budget of <paramref name="options"/> is negative, or the call depth is 0.</exception>
  public static ExecutionResult Run(IrModule module, string function, ImmutableArray<IrValue> arguments, InterpreterOptions? options = null) {
    ArgumentNullException.ThrowIfNull(module);
    ArgumentNullException.ThrowIfNull(function);
    if (arguments.IsDefault)
      throw new ArgumentException("The arguments are the default array.", nameof(arguments));

    options ??= InterpreterOptions.Default;
    ArgumentOutOfRangeException.ThrowIfNegative(options.MaxSteps, nameof(options));
    ArgumentOutOfRangeException.ThrowIfNegativeOrZero(options.MaxCallDepth, nameof(options));
    var target = module.Functions.FirstOrDefault(candidate => candidate.Name == function)
      ?? throw new ArgumentException($"The module '{module.Name}' has no function '{function}'.", nameof(function));

    var problems = _verified.GetValue(module, IrVerifier.Verify);
    if (problems.Count > 0)
      return Refused([Diagnostic.Create(InterpreterDiagnostics.Unverified, null, problems.Count), .. problems]);

    var parameters = target.Parameters.Select(parameter => parameter.Type).ToList();
    if (arguments.Length != parameters.Count || arguments.Where((argument, index) => argument.Type != parameters[index]).Any())
      return Refused([Diagnostic.Create(InterpreterDiagnostics.Arguments, null, InterpreterDiagnostics.Expects(function, string.Join(", ", parameters), string.Join(", ", arguments.Select(argument => argument.Type))))]);

    if (target.ReturnType.Representation != IrType.Void && !IrValue.IsScalar(target.ReturnType))
      return Refused([Diagnostic.Create(InterpreterDiagnostics.Arguments, null, InterpreterDiagnostics.Returns(function, target.ReturnType))]);

    // A thread of its own gives the run the stack its call depth needs, whichever thread asked for it.
    ExecutionResult? result = null;
    ExceptionDispatchInfo? failure = null;
    var worker = new Thread(() => {
      try {
        result = Execute(module, target, arguments, new RunSession(module, options));
      } catch (Exception exception) {
        failure = ExceptionDispatchInfo.Capture(exception);
      }
    }, RunStack) { Name = "IrInterpreter.Run" };
    worker.Start();
    worker.Join();
    failure?.Throw();
    return result!;
  }

  /// <summary>What the verifier found in each module run, kept for as long as the module lives: a module does not change, and a sweep of many runs of one module checks it once.</summary>
  private static readonly ConditionalWeakTable<IrModule, IReadOnlyList<Diagnostic>> _verified = new();

  private static ExecutionResult Refused(ImmutableArray<Diagnostic> diagnostics) => new() { Outcome = Outcome.Aborted, Diagnostics = diagnostics };

  private static ExecutionResult Execute(IrModule module, IrFunction target, ImmutableArray<IrValue> arguments, RunSession session) {
    var program = _programs.GetValue(module, Index);
    var globals = new Dictionary<IrGlobal, object>(ReferenceEqualityComparer.Instance);
    var machine = new Machine(program, globals, null) { Session = session };
    machine.Limit(session.Options.MaxSteps);
    try {
      foreach (var global in module.Globals)
        globals[global] = Initial(machine, global);

      if (module.Initializer is { } start)
        machine.Invoke(program.Functions[start], []);

      var value = machine.Invoke(target, [.. arguments.Select(Carried)]);
      return session.Result(Outcome.Returned, machine.StepsLeft) with { Value = target.ReturnType.Representation == IrType.Void ? null : Crossing(target.ReturnType, value!) };
    } catch (IrException thrown) when (session.Capture()) {
      return session.Result(Outcome.Trapped, machine.StepsLeft) with { Trap = (thrown as IrTrapException)?.Trap, Thrown = thrown.Class, At = session.Captured };
    } catch (UndefinedBehaviour) when (session.Capture()) {
      return session.Result(Outcome.UndefinedBehaviourReached, machine.StepsLeft) with { At = session.Captured };
    } catch (RunAbort abort) {
      return session.Result(Outcome.Aborted, machine.StepsLeft) with { Diagnostics = [abort.Diagnostic], At = abort.At };
    }
  }

  /// <summary>The value a global starts with, as an instance of the module gives it.</summary>
  private static object Initial(Machine machine, IrGlobal global)
    => global.Initializer is { } initializer ? machine.Initial(initializer)
      : global.Type.IsObject || global.Type.IsCollection ? NullReference.Value
      : Constant(global.Type, 0);

  /// <summary>A value that crosses as an <see cref="IrValue"/> as the interpreter carries it.</summary>
  internal static object Carried(IrValue value) => value.Type.Kind switch {
    IrTypeKind.Bool => !value.Bits.IsZero,
    IrTypeKind.F32 => (float)value.Float,
    IrTypeKind.F64 => value.Float,
    IrTypeKind.BigInt => value.Bits,
    _ => (long)(Int128)value.Number
  };

  /// <summary>A carried value of a scalar type as an <see cref="IrValue"/>.</summary>
  internal static IrValue Crossing(IrType type, object value) => value switch {
    bool truth => new IrValue(type, truth ? 1 : 0),
    float single => IrValue.Of(single),
    double number => IrValue.Of(number),
    BigInteger big => IrValue.Of(big),
    _ => new IrValue(type, (ulong)(long)value & (ulong.MaxValue >> (64 - type.Bits)))
  };

  /// <summary>Thrown inside a run to end it with a diagnostic; no catch of the program stops it.</summary>
  private sealed class RunAbort(Diagnostic diagnostic, ExecutionPoint? at) : Exception(diagnostic.Message) {

    public Diagnostic Diagnostic { get; } = diagnostic;

    public ExecutionPoint? At { get; } = at;

  }

  /// <summary>Thrown inside a run by an evaluator whose <c>[undefined]</c> contract was violated; no catch of the program stops it.</summary>
  internal sealed class UndefinedBehaviour : Exception;

  /// <summary>What a run of <see cref="Run"/> keeps besides the machine: its options, its trace and its probes.</summary>
  internal sealed class RunSession(IrModule module, InterpreterOptions options) {

    private const string Lambda = "<lambda>";

    private readonly Dictionary<IrLocal, ImmutableArray<IrValue>.Builder>? _records = options.RecordValues ? new(ReferenceEqualityComparer.Instance) : null;

    public InterpreterOptions Options { get; } = options;

    public List<EffectEvent> Trace { get; } = [];

    public long Allocations { get; set; }

    public int Depth { get; private set; }

    public int MaxFrameDepth { get; private set; }

    /// <summary>The function executing.</summary>
    public string Function { get; private set; } = "";

    /// <summary>The statement executing, or <see langword="null"/> before the first.</summary>
    public IrStmt? Statement { get; set; }

    /// <summary>Where the run was when the exception that ends it was thrown.</summary>
    public ExecutionPoint? Captured { get; private set; }

    /// <summary>Where the run is now.</summary>
    public ExecutionPoint? Point => this.Statement is { } statement ? new(this.Function, statement) : null;

    /// <summary>
    /// Keeps where the run is. Called from an exception filter, which runs before any frame the exception
    /// leaves has unwound, so the point is the one the exception was thrown at.
    /// </summary>
    public bool Capture() {
      this.Captured = this.Point;
      return true;
    }

    /// <summary>The exception that ends the run with a diagnostic, here.</summary>
    public Exception Abort(DiagnosticDescriptor descriptor, params object[] arguments) => new RunAbort(Diagnostic.Create(descriptor, null, arguments), this.Point);

    /// <summary>Enters a frame of a function or, for <see langword="null"/>, of a lambda.</summary>
    /// <returns>What <see cref="Leave"/> restores.</returns>
    public (string Function, IrStmt? Statement) Enter(string? function) {
      if (++this.Depth > this.Options.MaxCallDepth)
        throw this.Abort(InterpreterDiagnostics.Budget, InterpreterDiagnostics.Depth(this.Options.MaxCallDepth));

      if (!RuntimeHelpers.TryEnsureSufficientExecutionStack())
        throw this.Abort(InterpreterDiagnostics.Budget, InterpreterDiagnostics.Depth(this.Depth - 1));

      this.MaxFrameDepth = Math.Max(this.MaxFrameDepth, this.Depth);
      var outer = (this.Function, this.Statement);
      this.Function = function ?? Lambda;
      return outer;
    }

    /// <summary>Leaves a frame: the caller's function and statement are where the run is again.</summary>
    public void Leave((string Function, IrStmt? Statement) outer) {
      --this.Depth;
      (this.Function, this.Statement) = outer;
    }

    /// <summary>Records a value a variable is given.</summary>
    public void Record(IrLocal local, object? value) {
      if (this._records is null || value is null || !IrValue.IsScalar(local.Type))
        return;

      if (!this._records.TryGetValue(local, out var values))
        this._records[local] = values = ImmutableArray.CreateBuilder<IrValue>();

      values.Add(Crossing(local.Type, value));
    }

    /// <summary>The variable read before it was given a value: under a run the end of it.</summary>
    public Exception Undef(IrLocal local) => this.Abort(InterpreterDiagnostics.NoMeaning, InterpreterDiagnostics.Undef(local.Name));

    /// <summary>The evaluator a node is evaluated with in place of the interpreter's own meaning, or <see langword="null"/>.</summary>
    public IOpcodeEvaluator? Evaluator(IrIntrinsic node)
      => this.Options.Evaluators is { } registry
        && (node.Type.Representation == IrType.Void || IrValue.IsScalar(node.Type))
        && node.Arguments.All(argument => IrValue.IsScalar(argument.Type))
        ? registry.Resolve(IntrinsicId.Of(node.Op))
        : null;

    /// <summary>Applies an evaluator to the carried values of a node's operands.</summary>
    public object? Evaluated(IrIntrinsic node, IOpcodeEvaluator evaluator, object[] operands) {
      var context = new EvaluationContext(this, node, [.. operands.Select((operand, index) => Crossing(node.Arguments[index].Type, operand))]);
      var result = evaluator.Evaluate(in context);
      return this.Checked(result, node.Type, got => InterpreterDiagnostics.WrongResult(context.Opcode.Name, got, node.Type), InterpreterDiagnostics.NoMeaning);
    }

    /// <summary>Calls a foreign function through the model of the run.</summary>
    public object? External(IrExpr expression, object[] arguments) {
      if (expression is not IrForeignCall call)
        throw this.Abort(InterpreterDiagnostics.External, InterpreterDiagnostics.Unmodelled(((IrLastError)expression).PInvoke ? "Marshal.GetLastPInvokeError" : "Marshal.GetLastWin32Error"));

      var declaration = module.ForeignFunctions.First(candidate => candidate.Name == call.Function);
      if (this.Options.Externals is not { } model
          || !call.Arguments.All(argument => IrValue.IsScalar(argument.Type))
          || declaration.ReturnType.Representation != IrType.Void && !IrValue.IsScalar(declaration.ReturnType))
        throw this.Abort(InterpreterDiagnostics.External, InterpreterDiagnostics.Unmodelled(call.Function));

      var values = arguments.Select((argument, index) => Crossing(call.Arguments[index].Type, argument)).ToImmutableArray();
      if (!model.TryCall(new ExternalCall(declaration, values, this.Trace.Add), out var result))
        throw this.Abort(InterpreterDiagnostics.External, InterpreterDiagnostics.Unmodelled(call.Function));

      return this.Checked(result, declaration.ReturnType, got => InterpreterDiagnostics.WrongExternalResult(call.Function, got, declaration.ReturnType), InterpreterDiagnostics.External);
    }

    /// <summary>A value an evaluator or a model gave, carried; the end of the run when it is none of the type.</summary>
    private object? Checked(IrValue? result, IrType type, Func<string, string> message, DiagnosticDescriptor descriptor) {
      if (type.Representation == IrType.Void ? result is null : result?.Type == type)
        return result is null ? null : Carried(result);

      throw this.Abort(descriptor, message(result is null ? "nothing" : $"{result.Type} {result}"));
    }

    /// <summary>The result of the run as it ended.</summary>
    public ExecutionResult Result(Outcome outcome, long stepsLeft) => new() {
      Outcome = outcome,
      Trace = [.. this.Trace],
      Steps = this.Options.MaxSteps - Math.Max(stepsLeft, 0),
      Allocations = this.Allocations,
      MaxFrameDepth = this.MaxFrameDepth,
      RecordedValues = this._records?.ToImmutableDictionary(entry => entry.Key, entry => entry.Value.ToImmutable(), (IEqualityComparer<IrLocal>)ReferenceEqualityComparer.Instance)
    };

  }

}
