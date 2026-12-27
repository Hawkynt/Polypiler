using System.Collections.Generic;
using Polypiler.Core.IR;

namespace Polypiler.Core.Backends.VisualBasic.Net;

internal sealed partial class VbNetWriter {

  /// <summary>One code unit as a <c>Char</c>: a literal for a printable ASCII character, else a conversion of its number.</summary>
  private static VnExpression Letter(char unit)
    => unit is >= ' ' and <= '~' and not '"' ? new VnLiteral($"\"{unit}\"c") : Character(new VnLiteral(((int)unit).ToString(System.Globalization.CultureInfo.InvariantCulture)));

  /// <summary>
  /// A split of ECMA-262 (#3329): <c>String.Split</c> without a limit at a separator that is known not
  /// to be empty, where the framework makes the same parts, and <c>PlySplit</c> for any other.
  /// </summary>
  private VnExpression Split(IrIntrinsic split, List<VnExpression> arguments) {
    var isUnit = split.Arguments[1].Type.Representation == IrType.U16;
    if (split.Arguments[2] is IrConst { Value: < 0 }) {
      if (isUnit)
        return Method(arguments[0], "Split", Character(arguments[1]));
      if (split.Arguments[1] is IrStrConst { Value: { Length: 1 } letter })
        return Method(arguments[0], "Split", Letter(letter[0]));
      if (split.Arguments[1] is IrStrConst { Value.Length: > 1 })
        return Method(arguments[0], "Split", new VnNewArray("String", null, [arguments[1]]), new VnName("System.StringSplitOptions.None"));
    }

    return new VnInvoke(this.Helper(VbNetHelpers.Split), [arguments[0], isUnit ? new VnNew("System.String", [Character(arguments[1]), new VnLiteral("1")]) : arguments[1], arguments[2]]);
  }

  /// <summary>
  /// A padding of ECMA-262 (#3329): <c>PadLeft</c> or <c>PadRight</c> by one known code unit, which throw
  /// for a negative length where the IR keeps the string, and <c>PlyPad</c> by any other filler.
  /// </summary>
  private VnExpression Pad(IrIntrinsic pad, List<VnExpression> arguments) {
    var atStart = pad.Op == IrIntrinsicOp.StrPadStart;
    if (pad.Arguments[2] is not IrStrConst { Value: { Length: 1 } filler })
      return new VnInvoke(this.Helper(VbNetHelpers.Pad), [.. arguments, new VnLiteral(atStart ? "True" : "False")]);

    var length = pad.Arguments[1] is IrConst { Value: >= 0 } ? arguments[1] : Call("System.Math.Max", arguments[1], new VnLiteral("0"));
    return Method(arguments[0], atStart ? "PadLeft" : "PadRight", length, Letter(filler[0]));
  }

}
