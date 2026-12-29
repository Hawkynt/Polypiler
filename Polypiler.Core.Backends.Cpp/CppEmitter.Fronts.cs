using System.Collections.Generic;
using System.Linq;
using System.Text;
using Polypiler.Core.IR;

namespace Polypiler.Core.Backends.Cpp;

public static partial class CppEmitter {

  // Loops that take blocks from the front of a list (#3749).
  private sealed partial class Writer {

    /// <summary>The loops being written, the innermost first, and what C++ calls the front of their lists.</summary>
    private readonly Stack<(CppFront Front, string Name)> _taking = new();

    /// <summary>Writes a loop over the front of a list, whose clause is the scope that shortens the list in the end.</summary>
    /// <param name="loop">The loop.</param>
    /// <param name="front">What it takes from.</param>
    /// <param name="text">What is written.</param>
    /// <param name="indent">The depth of the loop.</param>
    private void EmitFront(IrWhile loop, CppFront front, StringBuilder text, int indent) {
      this.UseHelper(CppHelpers.ListFront);
      var name = this.Temp("ply_front");
      text.Append(Indent(indent)).Append($"for ({CppHelpers.ListFront}<{this.ElementTypeOf(front.List)}> {name}({CppText.Alone(this.EmitHeld(front.List))}); ");
      this._taking.Push((front, name));
      text.Append(this.EmitCondition(loop.Condition)).Append(";) {\n");
      this.EmitBlockStatements(loop.Body, text, indent + 1);
      this._taking.Pop();
      text.Append(Indent(indent)).Append("}\n");
    }

    /// <summary>The front of a list that stands for it in the loop being written, or <see langword="null"/>.</summary>
    private string? FrontOf(IrExpr list) => this._taking.FirstOrDefault(taking => taking.Front.List == list).Name;

    /// <summary>A block taken from the front of a list, or <see langword="null"/> for any other expression.</summary>
    private string? EmitTake(IrExpr expression)
      => expression is IrCall or IrMethodCall && this._taking.FirstOrDefault(taking => taking.Front.Takes.Contains(expression)).Name is { } name
        ? $"{name}.take({this.EmitAlone(this._fronts.CountOf(expression))})" : null;

  }

}
