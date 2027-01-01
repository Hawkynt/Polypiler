using System;
using System.Collections.Generic;

namespace Polypiler.Core.IR;

public static partial class IrInterpreter {

  /// <summary>
  /// The operation semantics of the interpreter for an evaluator of another form of the IR: one operation,
  /// an expression or a statement whose operands are variables, evaluated with values the evaluator
  /// holds as the interpreter carries them. Every operator, trap and host effect is the interpreter's own,
  /// so the other form has no second definition of them.
  /// </summary>
  public sealed class Semantics {

    private readonly Machine _machine;

    /// <summary>Creates the semantics of operations that reach the host through <paramref name="host"/>.</summary>
    /// <param name="host">The host of the host operations; <see langword="null"/> when they are not used.</param>
    public Semantics(IIrHost? host = null)
      => this._machine = new Machine(new Program([], new(ReferenceEqualityComparer.Instance), []), [], null) { Host = host };

    /// <summary>Evaluates an expression whose operands are the variables <paramref name="operands"/>.</summary>
    /// <param name="operation">The expression, which reads nothing but <paramref name="operands"/>.</param>
    /// <param name="operands">The variables the expression reads.</param>
    /// <param name="values">One value per variable, as the interpreter carries a value of its type.</param>
    /// <returns>The value, as the interpreter carries it.</returns>
    /// <exception cref="IrTrapException">The operation trapped.</exception>
    public object Evaluate(IrExpr operation, IReadOnlyList<IrLocal> operands, IReadOnlyList<object> values)
      => this._machine.Operate(operation, Bound(operands, values));

    /// <summary>Executes a statement whose operands are the variables <paramref name="operands"/>.</summary>
    /// <param name="operation">The statement, which reads nothing but <paramref name="operands"/>.</param>
    /// <param name="operands">The variables the statement reads.</param>
    /// <param name="values">One value per variable, as the interpreter carries a value of its type.</param>
    /// <exception cref="IrTrapException">The operation trapped.</exception>
    public void Execute(IrStmt operation, IReadOnlyList<IrLocal> operands, IReadOnlyList<object> values)
      => this._machine.Perform(operation, Bound(operands, values));

    /// <summary>A constant as the interpreter carries a value of its type.</summary>
    /// <param name="type">The type: an integer, <c>bool</c>, <c>f32</c> or <c>f64</c>.</param>
    /// <param name="bits">The value, the bits of a floating-point number.</param>
    /// <returns>The value.</returns>
    public static object Constant(IrType type, long bits) {
      ArgumentNullException.ThrowIfNull(type);
      return IrInterpreter.Constant(type, bits);
    }

    /// <summary>Takes a value across the boundary as <see cref="Call(IrModule, string, object[])"/> takes an argument.</summary>
    /// <param name="type">The type of the value.</param>
    /// <param name="value">The value, of the .NET type of <paramref name="type"/>.</param>
    /// <returns>The value as the interpreter carries it.</returns>
    /// <exception cref="ArgumentException">The value is not one of <paramref name="type"/>.</exception>
    public static object Accept(IrType type, object? value) {
      ArgumentNullException.ThrowIfNull(type);
      return Accepted(type, value) ?? throw new ArgumentException($"The value is not one of {type}.", nameof(value));
    }

    /// <summary>Gives a value back across the boundary as <see cref="Call(IrModule, string, object[])"/> returns one.</summary>
    /// <param name="type">The type of the value.</param>
    /// <param name="value">The value as the interpreter carries it.</param>
    /// <returns>The value, of the .NET type of <paramref name="type"/>.</returns>
    public static object? Return(IrType type, object? value) {
      ArgumentNullException.ThrowIfNull(type);
      return ToHost(type, value);
    }

    private static Frame Bound(IReadOnlyList<IrLocal> operands, IReadOnlyList<object> values) {
      ArgumentNullException.ThrowIfNull(operands);
      ArgumentNullException.ThrowIfNull(values);
      if (operands.Count != values.Count)
        throw new ArgumentException($"{operands.Count} operands take {operands.Count} values, not {values.Count}.", nameof(values));

      var frame = new Frame();
      for (var index = 0; index < operands.Count; ++index)
        frame.Declare(operands[index], values[index]);

      return frame;
    }

  }

  private sealed partial class Machine {

    /// <summary>An expression evaluated for <see cref="Semantics"/>.</summary>
    public object Operate(IrExpr operation, Frame frame) => this.Evaluate(operation, frame);

    /// <summary>A statement executed for <see cref="Semantics"/>.</summary>
    public void Perform(IrStmt operation, Frame frame) => this.Run(operation, frame);

  }

}
