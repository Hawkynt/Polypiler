using System;
using System.Collections.Generic;
using System.Linq;
using Polypiler.Core.IR;

namespace Polypiler.Core.Backends.Cpp;

public static partial class CppEmitter {

  // Arrays put together (#4334).
  private sealed partial class Writer {

    /// <summary>The functions that join views or copy the elements of one, which are not written.</summary>
    private HashSet<string> _joins = [];

    /// <summary>Whether a join may read what its parts are copies of.</summary>
    private Func<IrCall, bool> _readsOrigins = null!;

    private bool IsJoin(IrExpr expression) => expression is IrCall { Function: var name } && this._joins.Contains(name);

    /// <summary>Arrays put together as one call, which reads each container itself where all of it is a part.</summary>
    private string EmitJoin(IrCall call) {
      if (call.Arguments is [var copied])
        return this.EmitElementCopy(call, CppElementCopies.Origin(Whole(copied)));

      var parts = call.Arguments.Select(Whole);
      if (this._readsOrigins(call))
        parts = parts.Select(this.Origin);
      return $"{this.Helper(CppHelpers.Join)}<{this.ElementTypeOf(call)}>({string.Join(", ", parts.Select(part => CppText.Alone(this.EmitHeld(part))))})";
    }

    /// <summary>What a part of a join is a copy of; the join converts the elements as the copy would (#4365).</summary>
    private IrExpr Origin(IrExpr part) => CppElementCopies.Origin(part) is IrCall { Arguments: [var copied] } made && this.IsJoin(made) ? CppElementCopies.Origin(Whole(copied)) : CppElementCopies.Origin(part);

    /// <summary>A new array of the elements of a container or a view, each converted by the constructor.</summary>
    private string EmitElementCopy(IrCall call, IrExpr source) => this.EmitCopy(call, source, CppText.Alone(this.EmitHeld(source)));

  }

}
