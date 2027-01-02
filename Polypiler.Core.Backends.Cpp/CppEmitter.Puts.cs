using System.Text;
using Polypiler.Core.IR;

namespace Polypiler.Core.Backends.Cpp;

public static partial class CppEmitter {

  // Writes to a list that may append (#4833).
  private sealed partial class Writer {

    /// <summary>
    /// The write to a list an <c>if</c> is; <see langword="null"/> where it is none, or where the module tells an index outside of a
    /// list from one outside of an array, which the helper does not.
    /// </summary>
    private CppPut? PutOf(IrIf statement) => this.TellsRangesApart ? null : CppPut.Of(statement);

    /// <summary>Writes a write to a list that may append as one call.</summary>
    private void EmitPut(CppPut put, StringBuilder text, int indent) {
      var value = put.Append.Arguments[1] is IrConst number ? this.EmitGiven(number) : this.EmitCollectionArguments(put.Append)[1];
      text.Append(Indent(indent)).Append(this.Helper(CppHelpers.ArrayAt, CppHelpers.Put))
        .Append($"({CppText.Alone(this.EmitHeld(put.List))}, {this.EmitAlone(put.Index)}, {value});\n");
    }

  }

}
