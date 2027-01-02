using System.Globalization;
using System.Linq;
using Polypiler.Core.Backends.Go.Syntax;
using Polypiler.Core.IR;

namespace Polypiler.Core.Backends.Go;

public static partial class GoEmitter {

  private sealed partial class Writer {

    /// <summary>The unsigned integer type of the width of an integer type.</summary>
    private static IrType Unsigned(IrType type) => type.Bits switch {
      8 => IrType.U8,
      16 => IrType.U16,
      32 => IrType.U32,
      _ => IrType.U64
    };

    /// <summary>A value as its unsigned type of the same width: Go's <c>math/bits</c> takes those.</summary>
    private GoExpr AsUnsigned(IrType type, GoExpr value) => type.IsSigned ? this.Conversion(Unsigned(type), value) : this.Typed(value, type);

    /// <summary>A result of Go's <c>int</c> or of an unsigned type converted to the IR's result type.</summary>
    private GoExpr Result(IrType type, GoExpr value) => this.Conversion(type, value);

    /// <summary>
    /// An operation of the IR the backend writes with Go: <c>math/bits</c> for the rotates, counts and
    /// reversals, <c>math</c> for the exact operations on floating-point numbers (an <c>f32</c> widened
    /// and narrowed, which is exact for each), the built-in <c>min</c> and <c>max</c> from Go 1.21, and
    /// the text of strings and integers. Legalization has replaced every other one by the call of its
    /// helper of the library or its portable implementation; what is left without a form is refused.
    /// </summary>
    private GoExpr Intrinsic(IrIntrinsic intrinsic) {
      var type = intrinsic.Arguments.Count > 0 ? intrinsic.Arguments[0].Type : intrinsic.Type;
      var result = intrinsic.Type;
      switch (intrinsic.Op) {
        case IrIntrinsicOp.FloatBits when type.IsFloat: {
          var value = this.Expression(intrinsic.Arguments[0]);
          return this.Result(result, Call(Member("math", type.Representation == IrType.F64 ? "Float64bits" : "Float32bits"), this.Typed(value, type)));
        }
        case IrIntrinsicOp.BitsFloat when type.IsInteger: {
          var value = this.Expression(intrinsic.Arguments[0]);
          return type.IsLong
            ? Call(Member("math", "Float64frombits"), this.AsUnsigned(type, value)) with { Type = result }
            : Call(Member("math", "Float32frombits"), this.AsUnsigned(type, value)) with { Type = result };
        }
        case IrIntrinsicOp.Sqrt or IrIntrinsicOp.Abs or IrIntrinsicOp.Floor or IrIntrinsicOp.Ceiling or IrIntrinsicOp.Truncate
          or IrIntrinsicOp.RoundEven or IrIntrinsicOp.RoundAway when type.IsFloat: {
          var value = this.Expression(intrinsic.Arguments[0]);
          var name = intrinsic.Op switch {
            IrIntrinsicOp.Sqrt => "Sqrt",
            IrIntrinsicOp.Abs => "Abs",
            IrIntrinsicOp.Floor => "Floor",
            IrIntrinsicOp.Ceiling => "Ceil",
            IrIntrinsicOp.Truncate => "Trunc",
            IrIntrinsicOp.RoundEven => "RoundToEven",
            _ => "Round"
          };
          return this.Wide(type, wide => Call(Member("math", name), wide(value)));
        }
        case IrIntrinsicOp.RoundDigits when type.IsFloat: {
          var operands = this.Operands([.. intrinsic.Arguments.Take(2)]);
          var round = ((IrConst)intrinsic.Arguments[2]).Value switch {
            FloatOperations.RoundToEven => "RoundToEven",
            FloatOperations.RoundAwayFromZero => "Round",
            FloatOperations.RoundToZero => "Trunc",
            FloatOperations.RoundToNegativeInfinity => "Floor",
            _ => "Ceil"
          };
          return this.CallHelper(type.Representation == IrType.F32 ? GoHelpers.RoundSingleDigits : GoHelpers.RoundDigits, result, operands[0], operands[1], Member("math", round));
        }
        case IrIntrinsicOp.RoundHalfUp when type.IsFloat: {
          var value = this.Expression(intrinsic.Arguments[0]);
          return this.Wide(type, wide => this.CallHelper(GoHelpers.RoundHalfUp, IrType.F64, wide(value)));
        }
        case IrIntrinsicOp.Min or IrIntrinsicOp.Max when type.IsFloat: {
          // Go's built-in min and max give a NaN where an operand is one, as the IR's do; math.Max(+Inf, NaN) is +Inf.
          var operands = this.Operands(intrinsic.Arguments);
          var minimum = intrinsic.Op == IrIntrinsicOp.Min;
          if (this.Has(GoCapabilities.MinMax))
            return new GoCall(Name(minimum ? "min" : "max"), [this.Typed(operands[0], type), operands[1]]) { Type = result };

          return this.Wide(type, wide => this.CallHelper(minimum ? GoHelpers.FloatMinimum : GoHelpers.FloatMaximum, IrType.F64, wide(operands[0]), wide(operands[1])));
        }
        case IrIntrinsicOp.CarryOut or IrIntrinsicOp.BorrowOut when type.IsInteger && !type.IsSigned && !type.IsLong: {
          // The exact sum or difference with the carry or borrow in, on 64 bits, compared with the range of the type.
          var operands = this.Operands(intrinsic.Arguments);
          var carry = Name(this.Temporary());
          this._prelude.Add(new GoVarStmt(new GoValueSpec([carry.Name], Name("uint64"), [])));
          this._prelude.Add(new GoIf(null, operands[2], new GoBlock([new GoAssign([carry], "=", [new GoInt(1)])]), null));
          GoExpr Wide(GoExpr value) => this.Conversion(IrType.U64, value);
          return intrinsic.Op == IrIntrinsicOp.CarryOut
            ? new GoBinary(new GoBinary(new GoBinary(Wide(operands[0]), "+", Wide(operands[1])), "+", carry), ">", new GoInt((ulong)IrOperators.Maximum(type))) { Type = IrType.Bool }
            : new GoBinary(Wide(operands[0]), "<", new GoBinary(Wide(operands[1]), "+", carry)) { Type = IrType.Bool };
        }
        case IrIntrinsicOp.Sign when type.IsFloat: {
          var value = this.Expression(intrinsic.Arguments[0]);
          var call = this.CallHelper(GoHelpers.Sign, IrType.I32, type.Representation == IrType.F32 ? this.Conversion(IrType.F64, value) : value);
          return result.Representation == IrType.I32 ? call : this.Result(result, call);
        }
        case IrIntrinsicOp.Min or IrIntrinsicOp.Max when type.IsInteger: {
          var operands = this.Operands(intrinsic.Arguments);
          var minimum = intrinsic.Op == IrIntrinsicOp.Min;
          if (this.Has(GoCapabilities.MinMax))
            return new GoCall(Name(minimum ? "min" : "max"), [this.Typed(operands[0], type), operands[1]]) { Type = result };

          return this.CallHelper(GoHelpers.Bound(minimum, type), result, operands);
        }
        case IrIntrinsicOp.Clamp when type.IsInteger: {
          var operands = this.Operands(intrinsic.Arguments);
          GoExpr Bound(bool minimum, GoExpr a, GoExpr b) => this.Has(GoCapabilities.MinMax)
            ? new GoCall(Name(minimum ? "min" : "max"), [this.Typed(a, type), b]) { Type = result }
            : this.CallHelper(GoHelpers.Bound(minimum, type), result, a, b);
          return Bound(true, Bound(false, operands[0], operands[1]), operands[2]);
        }
        case IrIntrinsicOp.Clamp when type.IsFloat: {
          var operands = this.Operands(intrinsic.Arguments);
          return this.Has(GoCapabilities.MinMax) && intrinsic.Arguments is [_, IrConst low, IrConst high] && AreBounds(low, high)
            ? new GoCall(Name("min"), [new GoCall(Name("max"), [this.Typed(operands[0], type), operands[1]]) { Type = result }, operands[2]]) { Type = result }
            : this.CallHelper(GoHelpers.Clamp(type), result, operands);
        }
        case IrIntrinsicOp.RotateLeft or IrIntrinsicOp.RotateRight when type.IsInteger: {
          var operands = this.Operands(intrinsic.Arguments);
          // A constant is an int as it stands.
          var count = operands[1] is GoInt { Value.Sign: > 0 } ? operands[1] : new GoCall(Name("int"), [operands[1]]);
          if (intrinsic.Op == IrIntrinsicOp.RotateRight)
            count = new GoUnary("-", count);

          var rotated = Call(Member("bits", "RotateLeft" + Width(type)), this.AsUnsigned(type, operands[0]), count);
          return type.IsSigned ? this.Result(result, rotated) : rotated with { Type = result };
        }
        case IrIntrinsicOp.PopCount or IrIntrinsicOp.LeadingZeroCount or IrIntrinsicOp.TrailingZeroCount when type.IsInteger: {
          var value = this.Expression(intrinsic.Arguments[0]);
          var name = intrinsic.Op switch {
            IrIntrinsicOp.PopCount => "OnesCount",
            IrIntrinsicOp.LeadingZeroCount => "LeadingZeros",
            _ => "TrailingZeros"
          };
          return this.Result(result, Call(Member("bits", name + Width(type)), this.AsUnsigned(type, value)));
        }
        case IrIntrinsicOp.ByteSwap or IrIntrinsicOp.BitReverse when type.IsInteger: {
          var value = this.Expression(intrinsic.Arguments[0]);
          if (intrinsic.Op == IrIntrinsicOp.ByteSwap && type.Bits == 8)
            return value;

          var reversed = Call(Member("bits", (intrinsic.Op == IrIntrinsicOp.ByteSwap ? "ReverseBytes" : "Reverse") + Width(type)), this.AsUnsigned(type, value));
          return type.IsSigned ? this.Result(result, reversed) : reversed with { Type = result };
        }
        case IrIntrinsicOp.ArrayOf when result.IsArray && intrinsic.Arguments.Count == 0:
          return this.EmptyArray(this.ArrayType(intrinsic));
        case IrIntrinsicOp.ArrayOf when result.IsArray: {
          var held = this.ArrayType(intrinsic);
          var operands = this.Operands([.. intrinsic.Arguments.Select(argument => this.As(argument, held.Element!))]);
          return new GoComposite(this.TypeOf(held), operands) { Type = result, PerLine = operands.Length > 8 ? 8 : 0 };
        }
        case IrIntrinsicOp.HighWord: {
          var value = this.Expression(intrinsic.Arguments[0]);
          return this.Conversion(result, new GoBinary(this.AsUnsigned(type, value), ">>", new GoInt(32)) { Type = IrType.U64 });
        }
        case IrIntrinsicOp.JoinWords: {
          var operands = this.Operands(intrinsic.Arguments);
          GoExpr Wide(GoExpr word) => this.Conversion(IrType.U64, word);
          var joined = new GoBinary(new GoBinary(Wide(operands[0]), "<<", new GoInt(32)) { Type = IrType.U64 }, "|", Wide(operands[1])) { Type = IrType.U64 };
          return this.Conversion(result, joined);
        }
        case IrIntrinsicOp.StrConcat when intrinsic.Arguments.Count >= 2: {
          var operands = this.Operands(intrinsic.Arguments);
          return operands.Skip(1).Aggregate(operands[0], (all, next) => new GoBinary(all, "+", next) { Type = IrType.String });
        }
        case IrIntrinsicOp.FormatDotNet or IrIntrinsicOp.FormatEcma when type.IsInteger && intrinsic.Arguments.Count == 1: {
          var value = this.Expression(intrinsic.Arguments[0]);
          return Length(value) is var length && length != value ? Call(Member("strconv", "Itoa"), length) with { Type = IrType.String }
            : type.IsSigned
            ? Call(Member("strconv", "FormatInt"), type.Kind == IrTypeKind.I64 ? value : this.Conversion(IrType.I64, value), new GoInt(10)) with { Type = IrType.String }
            : Call(Member("strconv", "FormatUint"), this.Conversion(IrType.U64, value), new GoInt(10)) with { Type = IrType.String };
        }
        case IrIntrinsicOp.FormatBoolDotNet or IrIntrinsicOp.FormatBoolEcma when intrinsic.Arguments.Count == 1: {
          var value = this.Expression(intrinsic.Arguments[0]);
          var (yes, no) = intrinsic.Op == IrIntrinsicOp.FormatBoolDotNet ? ("True", "False") : ("true", "false");
          var name = Name(this.Temporary());
          this._prelude.Add(new GoAssign([name], ":=", [new GoString(no)]));
          this._prelude.Add(new GoIf(null, value, new GoBlock([new GoAssign([name], "=", [new GoString(yes)])]), null));
          return name with { Type = IrType.String };
        }
        default:
          return this.XmlOperation(intrinsic) ?? this.StreamOperation(intrinsic) ?? this.EnumOperation(intrinsic) ?? this.TextOperation(intrinsic) ?? this.SearchOperation(intrinsic) ?? this.ViewOperation(intrinsic) ?? this.ArrayOperation(intrinsic) ?? this.Inexpressible(intrinsic.Op.ToString() + (intrinsic.Arguments.Count > 0 ? " of " + type : ""));
      }
    }

    /// <summary>
    /// Whether Go's <c>min</c> and <c>max</c> clamp between two constants as .NET does. They give a NaN where a
    /// bound is one, which .NET ignores, and of the two zeros the smaller or larger, where .NET keeps the value.
    /// </summary>
    private static bool AreBounds(IrConst low, IrConst high) {
      var (least, most) = (IrOperators.Float(low.Type, low.Value), IrOperators.Float(high.Type, high.Value));
      return least <= most && least != 0 && most != 0;
    }

    private static string Width(IrType type) => type.Bits.ToString(CultureInfo.InvariantCulture);

  }

}
