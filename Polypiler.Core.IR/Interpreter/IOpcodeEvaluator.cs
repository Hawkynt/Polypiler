using System;
using System.Collections.Generic;
using System.Collections.Immutable;
using System.Diagnostics.CodeAnalysis;
using Polypiler.Core.IR.Intrinsics;

namespace Polypiler.Core.IR.Interpreter;

/// <summary>
/// One application of an operation during a run, as its evaluator sees it: the operands, evaluated left to
/// right, the options of the run, and the ways to emit an effect, trap, report an access outside its region or
/// reach undefined behaviour.
/// </summary>
public readonly struct EvaluationContext {

  private readonly IrInterpreter.RunSession _session;

  internal EvaluationContext(IrInterpreter.RunSession session, IrIntrinsic node, ImmutableArray<IrValue> operands) {
    this._session = session;
    this.Node = node;
    this.Operands = operands;
  }

  /// <summary>The node evaluated.</summary>
  public IrIntrinsic Node { get; }

  /// <summary>The operation.</summary>
  public IntrinsicId Opcode => IntrinsicId.Of(this.Node.Op);

  /// <summary>The type of the result; <c>void</c> for an operation without one.</summary>
  public IrType Type => this.Node.Type;

  /// <summary>The operands, in order.</summary>
  public ImmutableArray<IrValue> Operands { get; }

  /// <summary>The options of the run, unchanged.</summary>
  public InterpreterOptions Options => this._session.Options;

  /// <summary>The bounds mode of the run.</summary>
  public BoundsMode Bounds => this.Options.Bounds;

  /// <summary>The byte order of the run.</summary>
  public ByteOrder ByteOrder => this.Options.ByteOrder;

  /// <summary>The memory model of the run.</summary>
  public IMemoryModel Memory => this.Options.MemoryModel;

  /// <summary>The schedule of the run.</summary>
  public ISchedule Schedule => this.Options.ScheduleInEffect;

  /// <summary>An operand.</summary>
  /// <param name="index">Its position, from 0.</param>
  /// <returns>Its value.</returns>
  public IrValue Operand(int index) => this.Operands[index];

  /// <summary>Appends an event to the trace of the run.</summary>
  /// <param name="effect">The event.</param>
  /// <exception cref="ArgumentException">The channel or the kind is empty.</exception>
  public void Emit(EffectEvent effect) {
    ArgumentNullException.ThrowIfNull(effect);
    this._session.Trace.Add(effect.Checked());
  }

  /// <summary>Raises a trap, which the program's handlers see as they see every trap.</summary>
  /// <param name="trap">The trap.</param>
  [DoesNotReturn]
  public void Trap(IrTrap trap) => throw new IrTrapException(trap);

  /// <summary>Ends the run with <see cref="Outcome.UndefinedBehaviourReached"/> at this operation: its <c>[undefined]</c> contract was violated (#122).</summary>
  [DoesNotReturn]
  public void Undefined() => throw new IrInterpreter.UndefinedBehaviour();

  /// <summary>
  /// Reports an access outside its region. Under <see cref="BoundsMode.CheckAll"/> the run aborts with
  /// <c>PLY0142</c>; under <see cref="BoundsMode.Contract"/> the evaluator goes on as the access's contract says.
  /// </summary>
  /// <param name="access">What was accessed, for the message, such as <c>byte 8 of a region of 8</c>.</param>
  public void OutOfBounds(string access) {
    ArgumentException.ThrowIfNullOrEmpty(access);
    if (this.Bounds == BoundsMode.CheckAll)
      throw this._session.Abort(InterpreterDiagnostics.OutOfRegion, this.Opcode.Name, access);
  }

}

/// <summary>The meaning of an operation in a run (#119), supplied by the family that owns it.</summary>
public interface IOpcodeEvaluator {

  /// <summary>Evaluates the operation.</summary>
  /// <param name="context">The application.</param>
  /// <returns>The result, a value of <see cref="EvaluationContext.Type"/>; <see langword="null"/> for an operation without one.</returns>
  IrValue? Evaluate(in EvaluationContext context);

}

/// <summary>
/// The evaluators a run uses in place of the interpreter's own meaning of an operation (#119). The operations
/// of the tree IR are its intrinsics, so an evaluator is registered for an <see cref="IntrinsicId"/>; it applies
/// to a node whose operands and result are scalar (<see cref="IrValue.IsScalar"/>) or <c>void</c>. An evaluator
/// registered for an operation wins over the resolvers, which are asked in the order they were added; with none,
/// the interpreter's own meaning stays.
/// </summary>
public sealed class OpcodeEvaluatorRegistry {

  private readonly Dictionary<IntrinsicId, IOpcodeEvaluator> _registered = [];

  private readonly List<Func<IntrinsicId, IOpcodeEvaluator?>> _resolvers = [];

  /// <summary>Registers the evaluator of an operation.</summary>
  /// <param name="opcode">The operation.</param>
  /// <param name="evaluator">Its evaluator.</param>
  /// <returns>This registry.</returns>
  /// <exception cref="ArgumentException">The operation has an evaluator already.</exception>
  public OpcodeEvaluatorRegistry Register(IntrinsicId opcode, IOpcodeEvaluator evaluator) {
    ArgumentNullException.ThrowIfNull(evaluator);
    if (!this._registered.TryAdd(opcode, evaluator))
      throw new ArgumentException($"The operation '{opcode}' has an evaluator already.", nameof(opcode));

    return this;
  }

  /// <summary>
  /// Adds a late-bound resolver, asked for an operation that has no registered evaluator: the plug-in point
  /// through which a family adapts evaluators of its own kind, the intrinsics' among them.
  /// </summary>
  /// <param name="resolver">Gives the evaluator of an operation, or <see langword="null"/> for one it does not know.</param>
  /// <returns>This registry.</returns>
  public OpcodeEvaluatorRegistry AddResolver(Func<IntrinsicId, IOpcodeEvaluator?> resolver) {
    ArgumentNullException.ThrowIfNull(resolver);
    this._resolvers.Add(resolver);
    return this;
  }

  /// <summary>The evaluator of an operation: the registered one, else the first a resolver gives.</summary>
  /// <param name="opcode">The operation.</param>
  /// <returns>The evaluator, or <see langword="null"/> when there is none.</returns>
  public IOpcodeEvaluator? Resolve(IntrinsicId opcode) {
    if (this._registered.TryGetValue(opcode, out var registered))
      return registered;

    foreach (var resolver in this._resolvers)
      if (resolver(opcode) is { } resolved)
        return resolved;

    return null;
  }

}
