using System;
using System.Collections.Generic;
using System.Linq;
using System.Runtime.CompilerServices;
using Polypiler.Core.IR;

namespace Polypiler.Core.DataFlow;

/// <summary>
/// Runs DIR functions directly: the executable meaning of DIR, against which a conversion or a DIR pass is
/// checked with <see cref="IrInterpreter"/> as the oracle.
/// <para>
/// Every operation is the tree's: an instruction is evaluated as the tree node of the same name over its
/// arguments by <see cref="IrInterpreter.Semantics"/>, so arithmetic, conversions, traps and host effects
/// have one definition. The interpreter adds only what DIR has and the tree has not: block parameters,
/// terminators and the step budget. Values cross the boundary as they cross <see cref="IrInterpreter.Call(IrModule, string, object[])"/>.
/// </para>
/// </summary>
public static class DirInterpreter {

  /// <summary>Runs a function of a module.</summary>
  /// <param name="module">The module; calls resolve against its functions.</param>
  /// <param name="function">The name of the function to run.</param>
  /// <param name="arguments">One value per parameter, as <see cref="IrInterpreter.Call(IrModule, string, object[])"/> takes it.</param>
  /// <param name="options">The budget and the host; <see langword="null"/> for <see cref="DirInterpreterOptions.Default"/>.</param>
  /// <returns>The value returned, or <see langword="null"/> for a function that returns nothing.</returns>
  /// <exception cref="ArgumentException">The function does not exist or the arguments do not fit it.</exception>
  /// <exception cref="IrTrapException">An operation or a <see cref="DirTrap"/> trapped.</exception>
  /// <exception cref="DirException"><c>PLY4105</c>: the run needs more steps than <see cref="DirInterpreterOptions.MaxSteps"/>.</exception>
  /// <exception cref="InvalidOperationException">A call names no function of the module, a block has no terminator, or an indirect jump ran.</exception>
  /// <exception cref="InsufficientExecutionStackException">Calls nest deeper than the stack of the thread holds.</exception>
  public static object? Run(DirModule module, string function, IReadOnlyList<object> arguments, DirInterpreterOptions? options = null) {
    ArgumentNullException.ThrowIfNull(module);
    ArgumentNullException.ThrowIfNull(function);
    ArgumentNullException.ThrowIfNull(arguments);
    var target = module.Find(function) ?? throw new ArgumentException($"The module '{module.Name}' has no function '{function}'.", nameof(function));
    var parameters = target.Parameters;
    if (arguments.Count != parameters.Count)
      throw new ArgumentException($"'{function}' takes {parameters.Count} arguments, not {arguments.Count}.", nameof(arguments));

    var values = new object[parameters.Count];
    for (var index = 0; index < values.Length; ++index)
      values[index] = IrInterpreter.Semantics.Accept(target.TypeOf(parameters[index]), arguments[index]);

    options ??= DirInterpreterOptions.Default;
    var machine = new Machine(module, options);
    var result = machine.Invoke(target, values);
    return target.ReturnType.Representation == IrType.Void ? null : IrInterpreter.Semantics.Return(target.ReturnType, result);
  }

  /// <summary>An instruction as the tree node that means it, over one variable per argument.</summary>
  private sealed record Template(IrExpr? Expression, IrStmt? Statement, IrLocal[] Operands);

  private sealed class Machine(DirModule module, DirInterpreterOptions options) {

    private readonly IrInterpreter.Semantics _semantics = new(options.Host);

    private readonly Dictionary<DirFunction, Template?[]> _templates = new(ReferenceEqualityComparer.Instance);

    private long _steps = options.MaxSteps;

    public object? Invoke(DirFunction function, object[] arguments) {
      // Calls nest on the stack of the thread: a recursion too deep for it is refused before it overflows.
      RuntimeHelpers.EnsureSufficientExecutionStack();
      var values = new object?[function.ValueCount];
      var templates = this.TemplatesOf(function);
      var block = function.Entry;
      var incoming = arguments;
      while (true) {
        var parameters = function.ParametersOf(block);
        for (var index = 0; index < parameters.Count; ++index)
          values[parameters[index].Index] = incoming[index];

        foreach (var value in function.InstructionsOf(block)) {
          this.Step(function);
          values[value.Index] = this.Execute(function, function.InstructionOf(value), templates, values);
        }

        this.Step(function);
        var terminator = function.TerminatorOf(block)
          ?? throw new InvalidOperationException($"The block {function.NameOf(block) ?? block.ToString()} of '{function.Name}' has no terminator.");
        switch (terminator) {
          case DirReturn ending:
            return ending.Value is { } returned ? Read(function, values, returned) : null;
          case DirTrap:
            throw new IrTrapException(IrTrap.InvalidOperation);
          case DirIndirectJump:
            throw new InvalidOperationException($"'{function.Name}' jumps to a machine address, which only the machine level gives a meaning.");
        }

        var edge = Taken(terminator, function, values);
        block = edge.Target;
        incoming = [.. edge.Arguments.Select(argument => Read(function, values, argument)!)];
      }
    }

    /// <summary>The edge a jump, branch or switch takes.</summary>
    private static DirEdge Taken(DirTerminator terminator, DirFunction function, object?[] values) {
      switch (terminator) {
        case DirBranch branch:
          return (bool)Read(function, values, branch.Condition)! ? branch.Then : branch.Else;
        case DirSwitch choice:
          var selector = (long)Read(function, values, choice.Value)!;
          return choice.Cases.FirstOrDefault(candidate => candidate.Label == selector)?.Edge ?? choice.Default;
        default:
          return ((DirJump)terminator).Target;
      }
    }

    private object? Execute(DirFunction function, DirInstruction instruction, Template?[] templates, object?[] values) {
      var operands = new object[instruction.Arguments.Count];
      for (var index = 0; index < operands.Length; ++index)
        operands[index] = Read(function, values, instruction.Arguments[index])!;

      if (instruction.Operation is DirCall call) {
        var callee = module.Find(call.Callee)
          ?? throw new InvalidOperationException($"'{function.Name}' calls '{call.Callee}', which the module '{module.Name}' does not have.");
        return this.Invoke(callee, operands);
      }

      var template = templates[instruction.Result.Index] ??= Translate(instruction, function);
      if (template.Statement is { } statement) {
        this._semantics.Execute(statement, template.Operands, operands);
        return null;
      }

      return this._semantics.Evaluate(template.Expression!, template.Operands, operands);
    }

    /// <summary>The tree node an instruction means, over one variable per argument.</summary>
    private static Template Translate(DirInstruction instruction, DirFunction function) {
      var operands = instruction.Arguments.Select((argument, index) => new IrLocal($"o{index}", function.TypeOf(argument))).ToArray();
      var reads = operands.Select(IrExpr (operand) => new IrLocalRef(operand)).ToArray();
      return instruction.Operation switch {
        DirStoreElement => new Template(null, new IrStore(reads[0], reads[1], reads[2]), operands),
        var operation => new Template(operation switch {
          DirBinary binary => new IrBinary(binary.Op, reads[0], reads[1]),
          DirUnary unary => new IrUnary(unary.Op, reads[0]),
          DirConvert conversion => new IrConvert(instruction.Type, reads[0], conversion.Mode),
          DirIntrinsic intrinsic => new IrIntrinsic(intrinsic.Op, instruction.Type, reads),
          DirLoadElement => new IrArrayLoad(reads[0], reads[1]),
          DirArrayLength => new IrArrayLength(reads[0]),
          DirNewArray => new IrNewArray(instruction.Type, reads[0]),
          _ => new IrHost(((DirHost)operation).Op, instruction.Type, reads)
        }, null, operands)
      };
    }

    private Template?[] TemplatesOf(DirFunction function) {
      if (!this._templates.TryGetValue(function, out var templates))
        this._templates[function] = templates = new Template?[function.ValueCount];

      return templates;
    }

    /// <summary>A value of the function: a constant as the tree carries it, any other as it was computed.</summary>
    private static object? Read(DirFunction function, object?[] values, DirValue value)
      => function.KindOf(value) == DirValueKind.Constant
        ? IrInterpreter.Semantics.Constant(function.TypeOf(value), function.ConstantBits(value))
        : values[value.Index];

    /// <summary>Takes one step of the budget.</summary>
    private void Step(DirFunction function) {
      if (--this._steps < 0)
        throw new DirException(DataFlowDiagnostics.BudgetExhausted(options.MaxSteps, function.Name));
    }

  }

}
