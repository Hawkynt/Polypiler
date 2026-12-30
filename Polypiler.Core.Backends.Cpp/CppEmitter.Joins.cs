using System.Collections.Generic;
using System.Linq;
using Polypiler.Core.IR;

namespace Polypiler.Core.Backends.Cpp;

public static partial class CppEmitter {

  // Arrays put together (#4334).
  private sealed partial class Writer {

    /// <summary>The functions that join views, which are not written.</summary>
    private HashSet<string> _joins = [];

    private bool IsJoin(IrExpr expression) => expression is IrCall { Function: var name } && this._joins.Contains(name);

    /// <summary>Arrays put together as one call, which reads each container itself where all of it is a part.</summary>
    private string EmitJoin(IrCall call) => $"{this.Helper(CppHelpers.Join)}<{this.ElementTypeOf(call)}>({string.Join(", ", call.Arguments.Select(part => CppText.Alone(this.EmitHeld(Whole(part)))))})";

  }

}
