using System.Collections.Generic;
using System.Linq;

namespace Polypiler.Core.IR;

/// <summary>The operations of the process a program runs in (ADR 0010), which <see cref="IrHost"/> names.</summary>
public enum IrHostOp {

  /// <summary>The command-line arguments after the program, a <c>list&lt;string&gt;</c>; without operands.</summary>
  Arguments,

  /// <summary>Writes its one string operand to standard output without a line terminator; a null string writes nothing.</summary>
  WriteOutput,

  /// <summary>Writes its one string operand to standard error without a line terminator; a null string writes nothing.</summary>
  WriteError,

  /// <summary>Ends the process with the status of its one <c>i32</c> operand. It never completes: no finally block and no disposal runs after it.</summary>
  Exit,

  /// <summary>The value of the environment variable its one string operand names, a string; null when the variable is not set.</summary>
  Environment,

  /// <summary>The platform, one of <see cref="IrHostOperations.Platforms"/>; without operands.</summary>
  Platform

}

/// <summary>An operation of the process a program runs in (<see cref="IrHostOp"/>); a write and the exit stand in an <see cref="IrExprStmt"/>.</summary>
/// <param name="Op">The operation.</param>
/// <param name="Type">Its type (<see cref="IrHostOperations.TypeOf"/>).</param>
/// <param name="Arguments">The operands.</param>
public sealed record IrHost(IrHostOp Op, IrType Type, IReadOnlyList<IrExpr> Arguments) : IrExpr(Type) {

  /// <summary>An operation of its own type.</summary>
  /// <param name="op">The operation.</param>
  /// <param name="arguments">The operands.</param>
  /// <returns>The node.</returns>
  public static IrHost Of(IrHostOp op, params IrExpr[] arguments) => new(op, IrHostOperations.TypeOf(op), arguments);

}

/// <summary>The rules of the host operations (ADR 0010): their types, names and the refusal of a target without a process.</summary>
public static class IrHostOperations {

  /// <summary>The names <see cref="IrHostOp.Platform"/> gives: Linux, Windows, macOS, and every other system.</summary>
  public static IReadOnlyList<string> Platforms { get; } = ["linux", "windows", "darwin", "other"];

  /// <summary>The type of an operation.</summary>
  /// <param name="op">The operation.</param>
  /// <returns>Its type.</returns>
  public static IrType TypeOf(IrHostOp op) => op switch {
    IrHostOp.Arguments => IrType.List(IrType.String),
    IrHostOp.Environment or IrHostOp.Platform => IrType.String,
    _ => IrType.Void
  };

  /// <summary>The types of the operands of an operation.</summary>
  /// <param name="op">The operation.</param>
  /// <returns>Their types, in order.</returns>
  public static IReadOnlyList<IrType> OperandsOf(IrHostOp op) => op switch {
    IrHostOp.Arguments or IrHostOp.Platform => [],
    IrHostOp.Exit => [IrType.I32],
    _ => [IrType.String]
  };

  /// <summary>Why an operation does not fit its operands and type, or <see langword="null"/> when it does.</summary>
  /// <param name="operation">The operation.</param>
  /// <returns>The problem, or <see langword="null"/>.</returns>
  public static string? Problem(IrHost operation) {
    var expected = OperandsOf(operation.Op);
    if (operation.Arguments.Count != expected.Count)
      return $"{Name(operation.Op)} takes {expected.Count} operands, not {operation.Arguments.Count}";

    var wrong = operation.Arguments.Select((argument, index) => (Given: argument.Type, Wanted: expected[index])).FirstOrDefault(pair => pair.Given != pair.Wanted);
    if (wrong.Given is not null)
      return $"{Name(operation.Op)} of a {wrong.Given}, expected a {wrong.Wanted}";

    return operation.Type == TypeOf(operation.Op) ? null : $"{Name(operation.Op)} has the type {operation.Type}, expected {TypeOf(operation.Op)}";
  }

  /// <summary>The name of an operation as a diagnostic gives it, for example <c>HostArguments</c>.</summary>
  /// <param name="op">The operation.</param>
  /// <returns>The name.</returns>
  public static string Name(IrHostOp op) => op is IrHostOp.WriteOutput or IrHostOp.WriteError ? "HostWrite" : "Host" + op;

  /// <summary>What a backend says of an operation that a profile without a process cannot express.</summary>
  /// <param name="op">The operation.</param>
  /// <param name="profile">The name of the profile.</param>
  /// <returns>The message.</returns>
  public static string Refusal(IrHostOp op, string profile) => $"host operation '{Name(op)}' cannot be expressed in profile '{profile}': it has no process";

}
