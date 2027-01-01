using System.Linq;

namespace Polypiler.Core.IR;

public static partial class IrInterpreter {

  /// <summary>The values still ahead of a cursor (<see cref="IrCursorOp.Rest"/>): closing this one leaves the cursor where it is.</summary>
  private sealed class RestCursor(Cursor cursor) : Cursor {

    public override bool MoveNext() {
      if (!cursor.MoveNext())
        return false;

      this.Current = cursor.Current;
      return true;
    }

    public override void Close() {
      // The cursor stays open: a later step goes on after the last value taken.
    }

  }

  private sealed partial class Machine {

    /// <summary>An operation on a cursor (<see cref="IrCursorOp"/>): the arguments in order, then the step.</summary>
    private object CursorOperation(IrCursor operation, Frame frame) {
      var arguments = operation.Arguments.Select(argument => this.Evaluate(argument, frame)).ToArray();
      if (operation.Op == IrCursorOp.Open)
        return ((SequenceValue)NotNull(arguments[0])).Open();

      var cursor = (Cursor)arguments[0]!;
      return operation.Op switch {
        IrCursorOp.MoveNext => cursor.MoveNext(),
        IrCursorOp.Current => cursor.Current,
        IrCursorOp.Next => cursor.MoveNext() ? cursor.Current : throw Empty(IrCursors.NoMoreElements),
        IrCursorOp.NextOr => cursor.MoveNext() ? cursor.Current : arguments[1]!,
        _ => new SequenceValue(false, () => new RestCursor(cursor))
      };
    }

  }

}
