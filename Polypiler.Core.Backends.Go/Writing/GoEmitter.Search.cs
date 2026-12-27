using Polypiler.Core.Backends.Go.Syntax;
using Polypiler.Core.IR;

namespace Polypiler.Core.Backends.Go;

public static partial class GoEmitter {

  private sealed partial class Writer {

    /// <summary>
    /// A search in a string, its parts, a trim, a padding, a code point or its code units as an array
    /// (#3053), or <see langword="null"/> for any other operation: a function of Go's <c>strings</c> where
    /// it answers the same question, a helper where a position is counted or half of a surrogate pair may be left.
    /// </summary>
    private GoExpr? SearchOperation(IrIntrinsic intrinsic) {
      var arguments = intrinsic.Arguments;
      var result = intrinsic.Type;
      switch (intrinsic.Op) {
        case IrIntrinsicOp.StrContains or IrIntrinsicOp.StrStartsWith or IrIntrinsicOp.StrEndsWith:
          return Call(Member("strings", intrinsic.Op switch {
            IrIntrinsicOp.StrContains => "Contains",
            IrIntrinsicOp.StrStartsWith => "HasPrefix",
            _ => "HasSuffix"
          }), this.Operands(arguments[0], TextOf(arguments[1]))) with { Type = result };
        case IrIntrinsicOp.StrIndexOf:
          this.Helper(GoHelpers.Utf16Length);
          return arguments.Count == 2
            ? this.CallHelper(GoHelpers.IndexText, result, this.Operands(arguments[0], TextOf(arguments[1])))
            : this.CallHelper(GoHelpers.IndexTextFrom, result, this.Operands(arguments[0], TextOf(arguments[1]), arguments[2]));
        case IrIntrinsicOp.StrLastIndexOf:
          this.Helper(GoHelpers.Utf16Length);
          return arguments.Count == 2
            ? this.CallHelper(GoHelpers.LastIndexText, result, this.Operands(arguments[0], TextOf(arguments[1])))
            : this.CallHelper(GoHelpers.LastIndexTextFrom, result, this.Operands(arguments[0], TextOf(arguments[1]), arguments[2]));
        case IrIntrinsicOp.StrReplaceAll: {
          var operands = this.Operands(arguments[0], TextOf(arguments[1]), TextOf(arguments[2]));
          return IsNeverEmpty(arguments[1])
            ? Call(Member("strings", "ReplaceAll"), operands) with { Type = result }
            : this.CallHelper(GoHelpers.ReplaceText, result, operands);
        }
        case IrIntrinsicOp.StrReplaceFirst:
          return Call(Member("strings", "Replace"), [.. this.Operands(arguments), new GoInt(1)]) with { Type = result };
        case IrIntrinsicOp.StrSplit: {
          var operands = this.Operands(arguments[0], TextOf(arguments[1]), arguments[2]);
          return IsNeverEmpty(arguments[1]) && arguments[2] is IrConst { Value: < 0 }
            ? Call(Member("strings", "Split"), operands[0], operands[1]) with { Type = result }
            : this.CallHelper(GoHelpers.SplitText, result, operands);
        }
        case IrIntrinsicOp.StrJoin: {
          // Go takes the separator behind the parts and evaluates it there.
          var operands = this.Operands(arguments);
          if (this.Calls(arguments[0]) || this.Calls(arguments[1]))
            operands[0] = this.Settled(operands[0], IrType.String);

          return Call(Member("strings", "Join"), this.Measured(arguments[1], operands[1]), operands[0]) with { Type = result };
        }
        case IrIntrinsicOp.StrTrim or IrIntrinsicOp.StrTrimStart or IrIntrinsicOp.StrTrimEnd: {
          var text = this.Expression(arguments[0]);
          var ecma = StringOperations.SetOf(intrinsic) == WhitespaceSet.Ecma;
          if (intrinsic.Op == IrIntrinsicOp.StrTrim && !ecma)
            return Call(Member("strings", "TrimSpace"), text) with { Type = result };

          return Call(Member("strings", intrinsic.Op switch {
            IrIntrinsicOp.StrTrim => "TrimFunc",
            IrIntrinsicOp.StrTrimStart => "TrimLeftFunc",
            _ => "TrimRightFunc"
          }), text, ecma ? this.Helper(GoHelpers.EcmaSpace) : Member("unicode", "IsSpace")) with { Type = result };
        }
        case IrIntrinsicOp.StrPadStart or IrIntrinsicOp.StrPadEnd:
          this.Helper(GoHelpers.Utf16Length);
          this.Helper(GoHelpers.Utf16Offset);
          this.Helper(GoHelpers.Padding);
          return this.CallHelper(intrinsic.Op == IrIntrinsicOp.StrPadStart ? GoHelpers.PadStart : GoHelpers.PadEnd, result, this.Operands(arguments));
        case IrIntrinsicOp.StrCodePointAt:
          return this.CallHelper(GoHelpers.CodePointAt, result, this.Operands(arguments));
        case IrIntrinsicOp.StrNextCodePoint:
          this.Helper(GoHelpers.CodePointAt);
          return this.CallHelper(GoHelpers.CodePointUnits, result, this.Operands(arguments));
        case IrIntrinsicOp.StrToCodeUnits:
          return Call(Member("utf16", "Encode"), new GoCall(new GoArrayType(null, Name("rune")), [this.Expression(arguments[0])])) with { Type = result };
        case IrIntrinsicOp.StrFromCodeUnits: {
          this.Helper(GoHelpers.TextOfUnits);
          var operands = this.Operands(arguments);
          operands[0] = this.Measured(arguments[0], operands[0]);
          return this.CallHelper(arguments.Count == 1 ? GoHelpers.TextOfUnits : GoHelpers.TextOfUnitRange, result, operands);
        }
        default:
          return null;
      }
    }

    /// <summary>A needle, a separator or a replacement as a string: one code unit is the string of it.</summary>
    private static IrExpr TextOf(IrExpr needle) => needle.Type.IsString ? needle : new IrIntrinsic(IrIntrinsicOp.StrFromCodeUnit, IrType.String, [needle]);

    /// <summary>Whether a needle is known to have a code unit: a literal that has one, or a code unit itself.</summary>
    private static bool IsNeverEmpty(IrExpr needle) => needle is IrStrConst { Value.Length: > 0 } || !needle.Type.IsString;

    /// <summary>
    /// A comparison of the first position of a string in another with a constant that only tells whether there
    /// is one, as Go's own <c>strings.Contains</c>, which counts nothing; <see langword="null"/> for any other.
    /// </summary>
    private GoExpr? PresenceTest(IrBinary binary) {
      var (position, constant, op) = Turned(binary);
      if (position is not IrIntrinsic { Op: IrIntrinsicOp.StrIndexOf, Arguments: var arguments } || constant is not IrConst { Value: var bound }
        || arguments.Count == 3 && arguments[2] is not IrConst { Value: 0 })
        return null;

      bool? found = (op, bound) switch {
        (IrBinaryOp.GreaterOrEqual, 0) or (IrBinaryOp.Greater or IrBinaryOp.NotEqual, -1) => true,
        (IrBinaryOp.Less, 0) or (IrBinaryOp.LessOrEqual or IrBinaryOp.Equal, -1) => false,
        _ => null
      };
      if (found is not { } isFound)
        return null;

      var contains = this.Expression(new IrIntrinsic(IrIntrinsicOp.StrContains, IrType.Bool, [arguments[0], arguments[1]]));
      return isFound ? contains : Not(contains);
    }

    /// <summary>The operands of a comparison with a constant on its right side, the comparison turned around where it stood on the left one.</summary>
    private static (IrExpr Value, IrExpr Constant, IrBinaryOp Op) Turned(IrBinary binary) => binary.Left is not IrConst
      ? (binary.Left, binary.Right, binary.Op)
      : (binary.Right, binary.Left, binary.Op switch {
        IrBinaryOp.Less => IrBinaryOp.Greater,
        IrBinaryOp.LessOrEqual => IrBinaryOp.GreaterOrEqual,
        IrBinaryOp.Greater => IrBinaryOp.Less,
        IrBinaryOp.GreaterOrEqual => IrBinaryOp.LessOrEqual,
        _ => binary.Op
      });

  }

}
