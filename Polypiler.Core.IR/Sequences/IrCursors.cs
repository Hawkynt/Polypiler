using System;
using System.Collections.Generic;
using System.Linq;

namespace Polypiler.Core.IR;

/// <summary>
/// The operations on a cursor (#1870), a reference to one position in a sequence that stays where the
/// last step left it. A loop over a single-pass sequence closes its cursor however it is left, as a
/// <c>for…of</c> of ECMA-262 closes a generator; a cursor is never closed: a loop over
/// <see cref="Rest"/> that is left early leaves the cursor after the last value it took. That is
/// Python's iterator, which <c>iter</c> makes and <c>next</c> steps. The arguments come in the order
/// given, the cursor first, and are evaluated before the operation.
/// </summary>
public enum IrCursorOp {

  /// <summary><c>seq&lt;T&gt; → cursor&lt;T&gt;</c>: a new cursor before the first value of the sequence - of a single-pass sequence its one cursor.</summary>
  Open,

  /// <summary><c>cursor&lt;T&gt; → bool</c>: goes on to the next value; <see langword="false"/> at the end, and at every step after it.</summary>
  MoveNext,

  /// <summary><c>cursor&lt;T&gt; → T</c>: the value the last <see cref="MoveNext"/> that gave <see langword="true"/> reached; only after one.</summary>
  Current,

  /// <summary>
  /// <c>cursor&lt;T&gt; → T</c>: the next value, past which the cursor moves; at the end it throws an
  /// <c>InvalidOperationException</c> with <see cref="IrCursors.NoMoreElements"/>, at every call.
  /// </summary>
  Next,

  /// <summary><c>(cursor&lt;T&gt;, T) → T</c>: the next value, or the fallback at the end.</summary>
  NextOr,

  /// <summary>
  /// <c>cursor&lt;T&gt; → seq&lt;T, single-pass&gt;</c>: the values still ahead of the cursor, each
  /// pulled when it is reached. Closing the sequence leaves the cursor where it is.
  /// </summary>
  Rest

}

/// <summary>An operation on a cursor (<see cref="IrCursorOp"/>).</summary>
/// <param name="Op">The operation.</param>
/// <param name="Type">The type of its value.</param>
/// <param name="Arguments">The cursor first - for <see cref="IrCursorOp.Open"/> the sequence - then the fallback of <see cref="IrCursorOp.NextOr"/>.</param>
public sealed record IrCursor(IrCursorOp Op, IrType Type, IReadOnlyList<IrExpr> Arguments) : IrExpr(Type);

/// <summary>The types of the operations on cursors, and the refusal of a backend that has none.</summary>
public static class IrCursors {

  /// <summary>The message of the <c>InvalidOperationException</c> of <see cref="IrCursorOp.Next"/> at the end of its cursor.</summary>
  public const string NoMoreElements = "Sequence contains no more elements";

  /// <summary>The type of the value of an operation on operands of the given types, or why there is none: the rule <see cref="IrVerifier"/> checks.</summary>
  /// <param name="op">The operation.</param>
  /// <param name="arguments">The types of the arguments, in order.</param>
  /// <returns>The type, or the reason the operands do not fit.</returns>
  public static (IrType? Type, string? Problem) Signature(IrCursorOp op, IReadOnlyList<IrType> arguments) {
    if (op == IrCursorOp.Open)
      return arguments is [{ IsLazySequence: true } sequence] ? (IrType.Cursor(sequence.Element!), null) : (null, "'Open' takes a sequence");

    var count = op == IrCursorOp.NextOr ? 2 : 1;
    if (arguments.Count != count || !arguments[0].IsCursor)
      return (null, $"'{op}' takes a cursor{(count == 2 ? " and a fallback" : "")}");

    var element = arguments[0].Element!;
    return op switch {
      IrCursorOp.MoveNext => (IrType.Bool, null),
      IrCursorOp.Rest => (IrType.Sequence(element, false), null),
      IrCursorOp.NextOr when arguments[1] != element => (null, $"'NextOr' takes a fallback of {element}, not {arguments[1]}"),
      _ => (element, null)
    };
  }

  /// <summary>Makes the node of an operation with the type its operands give it.</summary>
  /// <param name="op">The operation.</param>
  /// <param name="arguments">The arguments.</param>
  /// <returns>The node.</returns>
  /// <exception cref="ArgumentException">The operands do not fit the operation.</exception>
  public static IrCursor Of(IrCursorOp op, params IrExpr[] arguments) {
    var (type, problem) = Signature(op, [.. arguments.Select(argument => argument.Type)]);
    return type is null ? throw new ArgumentException(problem, nameof(arguments)) : new IrCursor(op, type, arguments);
  }

  /// <summary>
  /// Why a backend without cursors cannot write a module: one refusal per function that operates on a
  /// cursor or keeps one; none for a module without.
  /// </summary>
  /// <param name="module">The module.</param>
  /// <param name="target">The name of the target, as the refusal says it.</param>
  /// <returns>The refusals.</returns>
  public static IEnumerable<string> Refusals(IrModule module, string target) {
    ArgumentNullException.ThrowIfNull(module);
    return module.Functions
      .Where(function => function.Parameters.Concat(function.Locals).Any(local => local.Type.IsCursor) || IrTree.Nodes(function.Body).Any(node => node is IrCursor))
      .Select(function => $"a stateful iterator cannot be expressed in {target}: it has no cursor that a loop leaves open (function '{function.Name}')");
  }

}
