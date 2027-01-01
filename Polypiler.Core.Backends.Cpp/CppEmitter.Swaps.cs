using System;
using System.Collections.Generic;
using System.Linq;
using System.Text;
using Polypiler.Core.IR;

namespace Polypiler.Core.Backends.Cpp;

public static partial class CppEmitter {

  // Two values that change places (#4709).
  private sealed partial class Writer {

    /// <summary>Writes the statements that exchange two values as <c>std::swap</c>.</summary>
    /// <param name="statements">The statements of a block.</param>
    /// <param name="index">The position of the first one.</param>
    /// <param name="text">What is written.</param>
    /// <param name="indent">The depth of the block.</param>
    /// <returns>The number of statements written; 0 where they are no exchange.</returns>
    private int EmitSwap(IReadOnlyList<IrStmt> statements, int index, StringBuilder text, int indent) {
      if (CppSwaps.At(statements, index) is not var (one, other, length) || this.TypeOf(one) != this.TypeOf(other))
        return 0;

      this._sourceIncludes.Add("<utility>");
      var (first, second) = (this.EmitAlone(one), this.EmitAlone(other));
      var pad = Indent(indent);
      // C++ evaluates the arguments of a call in any order.
      if (this.HasToBeFirst(first, second, other)) {
        var name = this.Temp("ply_swapped");
        text.Append(pad).Append("auto& ").Append(name).Append(" = ").Append(first).Append(";\n");
        first = name;
      }

      text.Append(pad).Append("std::swap(").Append(first).Append(", ").Append(second).Append(");\n");
      return length;
    }

    /// <summary>
    /// Whether a place has to be evaluated before the other one: where it tests what the other one relies on, or where its
    /// exception is of another kind than that of the other one.
    /// </summary>
    private bool HasToBeFirst(string first, string second, IrExpr other) {
      if (MayThrow(first))
        return true;

      var (isElement, isListed) = (first.Contains(CppHelpers.ArrayAt, StringComparison.Ordinal), this.ReadsList(first));
      return (isElement || isListed) && (MayThrow(second) || isListed != this.ReadsList(second) || IrTree.Nodes(other).OfType<IrExpr>().Any(this.IsShownInside));
    }

    private bool ReadsList(string place) => this.ListElement != CppHelpers.ArrayAt && place.Contains(this.ListElement, StringComparison.Ordinal);

    /// <summary>Whether an element is read without a test because something ahead of it had one.</summary>
    private bool IsShownInside(IrExpr node) => node switch {
      IrArrayLoad load => this._known.IsInside(load.Array, load.Index, this._proven),
      IrCollection { Op: IrCollectionOp.ListGet, Arguments: [var list, var index] } => this._known.IsInside(list, index, this._proven),
      _ => false
    };

  }

}
