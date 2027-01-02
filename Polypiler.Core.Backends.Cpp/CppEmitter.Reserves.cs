using System.Collections.Generic;
using System.Globalization;
using System.Text;
using Polypiler.Core.IR;
using Polypiler.Core.Optimize.Passes;

namespace Polypiler.Core.Backends.Cpp;

public static partial class CppEmitter {

  // New lists that a counted loop fills (#3604).
  private sealed partial class Writer {

    /// <summary>The statements in front of the one that is written, in its block; those of the block around it for a loop in a block of its own.</summary>
    private IReadOnlyList<IrStmt> _before = [];

    /// <summary>The lines in front of a loop that give the new lists it fills their capacity.</summary>
    /// <param name="counter">The counter.</param>
    /// <param name="first">The value the counter starts with.</param>
    /// <param name="loop">The loop.</param>
    /// <param name="indent">The depth of the loop.</param>
    private string Reserves(IrLocal counter, IrExpr first, IrFor loop, int indent) {
      var text = new StringBuilder();
      foreach (var growth in ListReserves.Of(this._before, counter, first, loop))
        if (growth.Reserve is { IsFromOutside: false } reserve && !this._capturedLocals.Contains(reserve.List.Local) && this.SizeOf(reserve) is { } size)
          text.Append(Indent(indent)).Append(CppText.Member(this.EmitHeld(reserve.List), $"reserve({size})")).Append(";\n");

      return text.ToString();
    }

    /// <summary>The number of elements a loop appends, or <see langword="null"/> where that is less than two.</summary>
    private string? SizeOf(ListReserve reserve) {
      var (step, appends) = (reserve.Step, reserve.Appends);
      if (reserve.End is IrConst { Value: var end }) {
        var count = (end + step - 1) / step * appends;
        return count < 2 ? null : count.ToString(CultureInfo.InvariantCulture);
      }

      string size;
      if (ListReserves.Measured(reserve.End) is { } sequence) {
        size = CppText.Member(this.EmitHeld(sequence), "size()");
      } else {
        this._sourceIncludes.Add("<cstddef>");
        size = $"static_cast<std::size_t>({this.EmitAlone(reserve.End)})";
      }

      if (step > 1)
        size = string.Create(CultureInfo.InvariantCulture, $"({size} + {step - 1}) / {step}");
      return appends > 1 ? string.Create(CultureInfo.InvariantCulture, $"{size} * {appends}") : size;
    }

  }

}
