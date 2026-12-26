using System.Collections.Generic;
using System.Linq;
using System.Text;
using Polypiler.Core.IR;

namespace Polypiler.Core.Backends.Cpp;

public static partial class CppEmitter {

  // Loops that move a range of a list to another (#3610).
  private sealed partial class Writer {

    /// <summary>Writes a loop as one removal, whose counter is declared in front of it in the same block.</summary>
    /// <param name="statements">The statements of a block.</param>
    /// <param name="index">The position of the loop.</param>
    /// <param name="text">What is written.</param>
    /// <param name="indent">The depth of the block.</param>
    /// <returns>Whether the loop is written.</returns>
    private bool TryEmitRemoval(IReadOnlyList<IrStmt> statements, int index, StringBuilder text, int indent)
      => CppCounters.CounterOf(statements[index]) is { } counter && !this._capturedLocals.Contains(counter)
        && statements.Take(index).Any(statement => statement is IrDeclare declare && declare.Local == counter)
        && !statements.Skip(index + 1).SelectMany(IrClosures.Named).Contains(counter)
        && CppCounters.LoopOf(statements[index], counter) is { } loop && this.TryEmitRemoval(statements[index], counter, new IrLocalRef(counter), loop, text, indent);

    /// <summary>
    /// Writes a loop as one removal. What may be <c>null</c> is not touched by a loop without a pass.
    /// </summary>
    /// <param name="statement">The loop as the block has it.</param>
    /// <param name="counter">The counter, which nothing after the loop names.</param>
    /// <param name="first">The value it starts with, which may be evaluated twice.</param>
    /// <param name="loop">The loop.</param>
    /// <param name="text">What is written.</param>
    /// <param name="indent">The depth of the block.</param>
    /// <returns>Whether the loop is written.</returns>
    private bool TryEmitRemoval(IrStmt statement, IrLocal counter, IrExpr first, IrFor loop, StringBuilder text, int indent) {
      if (CppRemovals.Of(counter, loop) is not { } removal || this.ElementTypeOf(removal.Into) != this.ElementTypeOf(removal.List))
        return false;

      // What a pass shows is not known in front of the first one.
      this._appending = statement;
      var (into, list) = (this.EmitHeld(removal.Into), this.EmitHeld(removal.List));
      this._appending = null;
      var count = this.EmitExpr(first);
      text.Append(Indent(indent));
      if (MayThrow(into) || MayThrow(list))
        text.Append($"if ({count} > 0)\n").Append(Indent(indent + 1));
      this.UseHelper(CppHelpers.ArrayAt);
      this.UseHelper(CppHelpers.ListRemoveAt);
      this.UseHelper(CppHelpers.ListTake);
      text.Append($"{CppHelpers.ListTake}({CppText.Alone(into)}, {CppText.Alone(list)}, {this.EmitAlone(removal.Index)}, {CppText.Alone(count)});\n");
      return true;
    }

  }

}
