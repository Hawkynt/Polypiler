using System;
using System.Collections.Generic;
using System.Linq;
using System.Runtime.ExceptionServices;

namespace Polypiler.Core.IR;

/// <summary>
/// A module the interpreter has loaded: its globals, initialised once, which every call of the
/// instance reads and writes. <see cref="IrInterpreter.Instantiate(IrModule)"/> makes one.
/// </summary>
public sealed class IrModuleInstance {

  private readonly Func<string, object[], object?> _call;

  internal IrModuleInstance(IrModule module, Func<string, object[], object?> call) {
    this.Module = module;
    this._call = call;
  }

  /// <summary>The module.</summary>
  public IrModule Module { get; }

  /// <summary>Calls a function of the module in this instance; what it does to the globals the next call sees.</summary>
  /// <param name="function">The name of the function to call.</param>
  /// <param name="arguments">One value per parameter, of the parameter's type.</param>
  /// <returns>The value returned, or <see langword="null"/> for a function that returns nothing.</returns>
  /// <exception cref="ArgumentException">The function does not exist or the arguments do not fit it.</exception>
  /// <exception cref="IrTrapException">An operation trapped.</exception>
  /// <exception cref="InvalidOperationException">A write ran without an output sink.</exception>
  public object? Call(string function, params object[] arguments) => this._call(function, arguments);

}

public static partial class IrInterpreter {

  /// <summary>
  /// An instance of a module that <see cref="IrVerifier"/> accepted: its globals initialised once, in
  /// order, and shared by every call of the instance, as a loaded module or class shares them.
  /// </summary>
  /// <param name="module">The module.</param>
  /// <returns>The instance.</returns>
  /// <exception cref="IrTrapException">An initializer trapped.</exception>
  public static IrModuleInstance Instantiate(IrModule module) => InstantiateCore(module, null);

  /// <summary>
  /// Instantiates a module with a standard output sink shared by its initializers and all calls.
  /// </summary>
  /// <param name="module">The module.</param>
  /// <param name="standardOutput">Receives each written line without a terminator. A null string arrives as empty text.</param>
  /// <returns>The instance.</returns>
  /// <exception cref="ArgumentNullException"><paramref name="standardOutput"/> is <see langword="null"/>.</exception>
  /// <exception cref="IrTrapException">An initializer trapped.</exception>
  public static IrModuleInstance Instantiate(IrModule module, Action<string> standardOutput) {
    ArgumentNullException.ThrowIfNull(standardOutput);
    return InstantiateCore(module, standardOutput);
  }

  /// <summary>
  /// Instantiates a module against a host (ADR 0010): its host operations run against it, and a line
  /// <see cref="IrWriteLine"/> writes goes to the host's standard output with <c>\n</c>.
  /// </summary>
  /// <param name="module">The module.</param>
  /// <param name="host">The host.</param>
  /// <returns>The instance.</returns>
  /// <exception cref="ArgumentNullException"><paramref name="host"/> is <see langword="null"/>.</exception>
  /// <exception cref="IrTrapException">An initializer trapped.</exception>
  /// <exception cref="IrExitException">An initializer ended the process.</exception>
  public static IrModuleInstance InstantiateHosted(IrModule module, IIrHost host) {
    ArgumentNullException.ThrowIfNull(host);
    return InstantiateCore(module, line => host.Write(IrHostStream.Output, line + "\n"), host);
  }

  /// <summary>
  /// Calls a function of a module that <see cref="IrVerifier"/> accepted within a budget of steps, in an instance of its own whose
  /// globals its initializers give their values, and says what the globals hold after the call: a compile-time evaluation of an
  /// initializer that reads other globals runs so, and sees whether the call changed any of them (#2754). The module's own
  /// initializer does not run. A list is given as a new list of its elements, each given as a value of its element type is.
  /// </summary>
  /// <param name="module">The module.</param>
  /// <param name="function">The name of the function to call, which takes no arguments.</param>
  /// <param name="steps">The most steps the initializers may take, and the call as many.</param>
  /// <param name="globals">The value of every global after the call.</param>
  /// <returns>The value returned, or <see langword="null"/> for a function that returns nothing.</returns>
  /// <exception cref="ArgumentException">The function does not exist or takes arguments.</exception>
  /// <exception cref="IrTrapException">An operation trapped.</exception>
  /// <exception cref="IrBudgetException">The initializers or the call need more than <paramref name="steps"/> steps.</exception>
  public static object? Call(IrModule module, string function, long steps, out IReadOnlyDictionary<IrGlobal, object?> globals) {
    ArgumentNullException.ThrowIfNull(module);
    var program = _programs.GetValue(module, Index);
    var values = new Dictionary<IrGlobal, object>(ReferenceEqualityComparer.Instance);
    var machine = new Machine(program, values, null);
    machine.Limit(steps);
    foreach (var global in module.Globals)
      values[global] = global.Initializer is { } initializer ? machine.Initial(initializer)
        : global.Type.IsObject || global.Type.IsCollection ? NullReference.Value
        : Constant(global.Type, 0);

    if (!program.Functions.TryGetValue(function, out var target) || target.Parameters.Count > 0)
      throw new ArgumentException($"The module '{module.Name}' has no function '{function}' without parameters.", nameof(function));

    var call = new Machine(program, values, null);
    call.Limit(steps);
    var result = Hosted(target.ReturnType, call.Invoke(target, []));
    globals = module.Globals.ToDictionary(global => global, global => Hosted(global.Type, values[global]), (IEqualityComparer<IrGlobal>)ReferenceEqualityComparer.Instance);
    return result;
  }

  /// <summary>A value taken across the boundary, a list as a new list of its elements, each taken so.</summary>
  private static object? Hosted(IrType type, object? value)
    => value is ListValue list && type.IsList ? list.Items.Select(item => Hosted(type.Element!, item)).ToList() : ToHost(type, value);

  private static IrModuleInstance InstantiateCore(IrModule module, Action<string>? standardOutput, IIrHost? host = null) {
    var program = _programs.GetValue(module, Index);
    var globals = new Dictionary<IrGlobal, object>(ReferenceEqualityComparer.Instance);
    var machine = new Machine(program, globals, standardOutput) { Host = host };
    foreach (var global in module.Globals)
      globals[global] = Initial(program, machine, global);

    // The statements of the module run once, when it is loaded, after its globals have their values.
    if (module.Initializer is { } start)
      Call(program, globals, module, start, [], standardOutput: standardOutput, host: host);

    return new IrModuleInstance(module, (function, arguments) => Call(program, globals, module, function, arguments, standardOutput: standardOutput, host: host));
  }

  /// <summary>The value a global has when the module is loaded: the one its initializer computes, the mark of an instance not made yet, or the default of its type.</summary>
  private static object Initial(Program program, Machine machine, IrGlobal global)
    => program.Instances.ContainsKey(global) ? Unmade.Value
      : global.Initializer is { } initializer ? machine.Initial(initializer)
      : global.Type.IsObject || global.Type.IsCollection ? NullReference.Value
      : Constant(global.Type, 0);

  /// <summary>What the global of the one instance of a class holds before the instance is made, or once its constructor threw (<see cref="IrInstances"/>).</summary>
  /// <param name="Failure">What the constructor threw, which every later read throws again; <see langword="null"/> before it ran.</param>
  private sealed record Unmade(ExceptionDispatchInfo? Failure) {

    public static Unmade Value { get; } = new((ExceptionDispatchInfo?)null);

  }

  private sealed partial class Machine {

    /// <summary>Makes the instance of a class where its global is first read; the constructor itself still finds none.</summary>
    private object Made(IrGlobal global, Unmade unmade) {
      unmade.Failure?.Throw();
      globals[global] = NullReference.Value;
      try {
        return globals[global] = this.Evaluate(program.Instances[global], new Frame());
      } catch (IrException thrown) {
        globals[global] = new Unmade(ExceptionDispatchInfo.Capture(thrown));
        throw;
      }
    }

    /// <summary>The value of the initializer of a global, which reads no variable.</summary>
    public object Initial(IrExpr initializer) => this.Evaluate(initializer, new Frame());

  }

}
