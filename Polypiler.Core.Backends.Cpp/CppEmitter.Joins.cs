using System;
using System.Collections.Generic;
using System.Linq;
using Polypiler.Core.IR;

namespace Polypiler.Core.Backends.Cpp;

public static partial class CppEmitter {

  // Arrays put together (#4334).
  private sealed partial class Writer {

    /// <summary>The functions that join views, copy the elements of one or make a filled array, which are not written.</summary>
    private HashSet<string> _joins = [];

    /// <summary>Whether a join may read what its parts are copies of.</summary>
    private Func<IrCall, bool> _readsOrigins = null!;

    private bool IsJoin(IrExpr expression) => expression is IrCall { Function: var name } && this._joins.Contains(name);

    /// <summary>Whether a call the writer has a constructor or a helper for makes an array of a length; the others are given views.</summary>
    private static bool IsFilled(IrCall call) => call.Arguments[0].Type.IsInteger;

    private (IrExpr Length, IrExpr Value) FillOf(IrCall call) => CppFills.Given(this._module.Functions.First(function => function.Name == call.Function), call);

    /// <summary>Whether an expression makes an array of one value in the frame of its function.</summary>
    private bool IsFrameFill(IrExpr made) => this.IsJoin(made) && IsFilled((IrCall)made) && this.FormOf(made) is { Length: not null };

    /// <summary>What the writer has a constructor or a helper for: a filled array, a copy, and arrays put together as one call, which reads each container itself where all of it is a part.</summary>
    private string EmitJoin(IrCall call) {
      if (IsFilled(call)) {
        var (length, value) = this.FillOf(call);
        if (this.IsFrameFill(call))
          return $"{this.Helper(CppHelpers.FilledFrame)}<{this.HeldTypeOf(call)}>({this.EmitGiven(value)})";
        return this.EmitNewArray(this.ElementTypeOf(call), length, value);
      }

      if (call.Arguments is [var copied])
        return this.EmitElementCopy(call, CppElementCopies.Origin(Whole(copied)));

      var parts = call.Arguments.Select(Whole);
      if (this._readsOrigins(call))
        parts = parts.Select(this.Origin);
      return $"{this.Helper(CppHelpers.Join)}<{this.ElementTypeOf(call)}>({string.Join(", ", parts.Select(part => CppText.Alone(this.EmitHeld(part))))})";
    }

    /// <summary>What a part of a join is a copy of; the join converts the elements as the copy would (#4365).</summary>
    private IrExpr Origin(IrExpr part) => CppElementCopies.Origin(part) is IrCall { Arguments: [var copied] } made && this.IsJoin(made) ? CppElementCopies.Origin(Whole(copied)) : CppElementCopies.Origin(part);

    /// <summary>A text of all units of an array (#4774): the constructor of a range over the elements the array is a copy of, or a helper where they have no name.</summary>
    private string EmitText(IrIntrinsic text) {
      var source = this.Origin(text.Arguments[0]);
      if (!IsNamed(source)) {
        this.UseHelper(CppHelpers.StrOfCodeUnits);
        return $"{CppHelpers.StrOfCodeUnits}({this.EmitArguments(text, text.Arguments)[0]})";
      }

      this._sourceIncludes.Add("<string>");
      var held = this.EmitHeld(source);
      return $"{this.TextType}({CppText.Member(held, "begin()")}, {CppText.Member(held, "end()")})";
    }

    /// <summary>A new array of the elements of a container or a view, each converted by the constructor.</summary>
    private string EmitElementCopy(IrCall call, IrExpr source) => this.EmitCopy(call, source, CppText.Alone(this.EmitHeld(source)));

  }

}
