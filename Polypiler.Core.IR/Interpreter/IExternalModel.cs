using System;
using System.Collections.Generic;
using System.Collections.Immutable;
using System.Linq;

namespace Polypiler.Core.IR.Interpreter;

/// <summary>One call of a foreign function during a run, as its model sees it.</summary>
public sealed class ExternalCall {

  private readonly Action<EffectEvent> _emit;

  internal ExternalCall(IrForeignFunction function, ImmutableArray<IrValue> arguments, Action<EffectEvent> emit) {
    this.Function = function;
    this.Arguments = arguments;
    this._emit = emit;
  }

  /// <summary>The declaration called.</summary>
  public IrForeignFunction Function { get; }

  /// <summary>The arguments, evaluated left to right.</summary>
  public ImmutableArray<IrValue> Arguments { get; }

  /// <summary>Appends an event to the trace of the run.</summary>
  /// <param name="effect">The event.</param>
  /// <exception cref="ArgumentException">The channel or the kind is empty.</exception>
  public void Emit(EffectEvent effect) {
    ArgumentNullException.ThrowIfNull(effect);
    this._emit(effect.Checked());
  }

}

/// <summary>
/// What the foreign functions a run calls do (#119). The interpreter has no native library to call: a model
/// says what a call gives and which effects it has, and a call no model covers aborts the run with <c>PLY0123</c>.
/// </summary>
public interface IExternalModel {

  /// <summary>Calls a foreign function, if the model covers it.</summary>
  /// <param name="call">The call.</param>
  /// <param name="result">The value returned, a value of the function's return type; <see langword="null"/> for a <c>void</c> function.</param>
  /// <returns>Whether the model covers the function.</returns>
  bool TryCall(ExternalCall call, out IrValue? result);

}

/// <summary>A model of foreign functions by their names, each a behaviour of its own.</summary>
public sealed class ExternalModel : IExternalModel {

  private readonly Dictionary<string, Func<ExternalCall, IrValue?>> _behaviours = new(StringComparer.Ordinal);

  /// <summary>Gives a foreign function a behaviour.</summary>
  /// <param name="function">The name of the declaration.</param>
  /// <param name="behaviour">What a call does and gives.</param>
  /// <returns>This model.</returns>
  /// <exception cref="ArgumentException">The function has a behaviour already.</exception>
  public ExternalModel On(string function, Func<ExternalCall, IrValue?> behaviour) {
    ArgumentException.ThrowIfNullOrEmpty(function);
    ArgumentNullException.ThrowIfNull(behaviour);
    if (!this._behaviours.TryAdd(function, behaviour))
      throw new ArgumentException($"The foreign function '{function}' has a behaviour already.", nameof(function));

    return this;
  }

  /// <summary>
  /// Gives a <c>void</c> foreign function the behaviour of an event: each call appends one, its payload the
  /// arguments separated by spaces, as <c>Device.Write:vic2 53280 0</c> for <c>poke(53280, 0)</c>.
  /// </summary>
  /// <param name="function">The name of the declaration.</param>
  /// <param name="kind">The kind of the event.</param>
  /// <param name="channel">The channel of the event.</param>
  /// <returns>This model.</returns>
  public ExternalModel Emitting(string function, string kind, string channel) {
    ArgumentException.ThrowIfNullOrEmpty(kind);
    ArgumentException.ThrowIfNullOrEmpty(channel);
    return this.On(function, call => {
      call.Emit(new EffectEvent(channel, kind, string.Join(' ', call.Arguments.Select(argument => argument.ToString()))));
      return null;
    });
  }

  /// <inheritdoc />
  public bool TryCall(ExternalCall call, out IrValue? result) {
    ArgumentNullException.ThrowIfNull(call);
    if (!this._behaviours.TryGetValue(call.Function.Name, out var behaviour)) {
      result = null;
      return false;
    }

    result = behaviour(call);
    return true;
  }

}
