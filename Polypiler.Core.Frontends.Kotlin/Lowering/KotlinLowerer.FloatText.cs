using System.Collections.Generic;
using Polypiler.Core.IR;

namespace Polypiler.Core.Frontends.Kotlin.Lowering;

/// <summary>
/// The text of a <c>Float</c> or a <c>Double</c> as the JVM writes it (<c>Double.toString</c> of JDK 19
/// on, #2599), for every text of a value - a template, a concatenation, <c>toString()</c>, <c>println</c>, a collection's
/// and a data class's text (#3304): <c>NaN</c>, <c>Infinity</c>, <c>-0.0</c>; between 10⁻³
/// and 10⁷ the digits with a point and at least one digit after it (<c>0.5</c>, <c>100.0</c>); outside
/// it one digit, a point, the rest or <c>0</c>, and the exponent (<c>1.0E10</c>, <c>1.5E-5</c>). The
/// digits are the shortest that read back as the number, which .NET's text gives too (the IR's
/// <see cref="IrIntrinsicOp.FormatDotNet"/>); where those are one digit, the JVM writes the two digits
/// nearest the number that read back as it, which differ from that digit and a 0 for the smallest
/// numbers only (<c>Double.MIN_VALUE</c> is <c>4.9E-324</c>). The rules are the javadoc's; the function
/// agreed with kotlinc 2.4.21 on JDK 27 on 100,000 random numbers of both widths.
/// </summary>
internal sealed partial class KotlinLowerer {

  #region The text of floating point

  private static IrExpr Real(double value) => new IrConst(IrType.F64, IrOperators.Bits(IrType.F64, value));

  private static IrExpr Op(IrBinaryOp op, IrExpr left, IrExpr right) => new IrBinary(op, left, right);

  private static IrExpr Intrinsic(IrIntrinsicOp op, IrType type, params IrExpr[] arguments) => new IrIntrinsic(op, type, arguments);

  private static IrExpr Literal(string text) => new IrStrConst(text);

  private static IrExpr Joined(params IrExpr[] parts) => Intrinsic(IrIntrinsicOp.StrConcat, IrType.String, parts);

  private static IrExpr Substring(IrExpr text, IrExpr start, IrExpr? length = null)
    => length is null ? Intrinsic(IrIntrinsicOp.StrSubstring, IrType.String, text, start) : Intrinsic(IrIntrinsicOp.StrSubstring, IrType.String, text, start, length);

  private static IrExpr UnitAt(IrExpr text, IrExpr index) => Intrinsic(IrIntrinsicOp.StrCodeUnitAt, IrType.U16, text, index);

  private static IrExpr Length(IrExpr text) => Intrinsic(IrIntrinsicOp.StrLength, IrType.I32, text);

  /// <summary>The function of the module that writes a number of a floating-point type as the JVM does.</summary>
  private string FloatText(IrType type) => this.Helper($"text {type}", IrType.String, [new IrLocal("value", type)], parameters => {
    var value = Local(parameters[0]);
    IrLocal Variable(string name, IrType of) => new(name, of);
    var (sign, magnitude, digits, cut, mantissa, exponent) = (Variable("sign", IrType.String), Variable("magnitude", type), Variable("shortest", IrType.String),
      Variable("cut", IrType.I32), Variable("mantissa", IrType.String), Variable("exponent", IrType.I32));
    var (point, kept, lead, end, k, length) = (Variable("point", IrType.I32), Variable("kept", IrType.String), Variable("lead", IrType.I32), Variable("end", IrType.I32),
      Variable("k", IrType.I32), Variable("length", IrType.I32));
    var (j, scaled, n, candidate) = (Variable("j", IrType.I32), Variable("scaled", IrType.F64), Variable("n", IrType.I32), Variable("candidate", IrType.String));
    IrStmt Set(IrLocal local, IrExpr to) => new IrAssign(local, to);
    IrExpr Add(IrExpr left, int right) => Op(IrBinaryOp.Add, left, Integer(right));
    IrExpr Zero(IrExpr unit) => Op(IrBinaryOp.Equal, new IrConvert(IrType.I32, unit), Integer('0'));
    IrExpr Wide(IrExpr number) => type == IrType.F64 ? number : new IrConvert(IrType.F64, number);
    IrExpr Power(IrExpr exponentOfTen) => Intrinsic(IrIntrinsicOp.Pow, IrType.F64, Real(10), new IrConvert(IrType.F64, exponentOfTen));
    IrExpr Bits(IrExpr number) => Intrinsic(IrIntrinsicOp.FloatBits, type == IrType.F32 ? IrType.I32 : IrType.I64, number);
    IrStmt Return(params IrExpr[] parts) => new IrReturn(Joined([Local(sign), .. parts]));

    // Two digits where the shortest are one: the nearest that read back as the number, of its own decade.
    var twoDigits = new List<IrStmt> {
      new IrDeclare(j, Local(k)),
      new IrDeclare(scaled, new IrConditional(Op(IrBinaryOp.Greater, Op(IrBinaryOp.Subtract, Integer(2), Local(j)), Integer(300)),
        Op(IrBinaryOp.Multiply, Op(IrBinaryOp.Multiply, Wide(Local(magnitude)), Real(1e300)), Power(Op(IrBinaryOp.Subtract, Integer(-298), Local(j)))),
        Op(IrBinaryOp.Multiply, Wide(Local(magnitude)), Power(Op(IrBinaryOp.Subtract, Integer(2), Local(j)))))),
      new IrIf(Op(IrBinaryOp.Less, Local(scaled), Real(10)), new IrBlock([Set(j, Add(Local(j), -1)), Set(scaled, Op(IrBinaryOp.Multiply, Local(scaled), Real(10)))]), null),
      new IrDeclare(n, new IrConvert(IrType.I32, Intrinsic(IrIntrinsicOp.Floor, IrType.F64, Op(IrBinaryOp.Add, Local(scaled), Real(0.5))), IrConversion.Saturate)),
      new IrIf(Op(IrBinaryOp.LogicalAnd, Op(IrBinaryOp.NotEqual, Op(IrBinaryOp.Remainder, Local(n), Integer(10)), Integer(0)), Op(IrBinaryOp.Less, Local(n), Integer(100))), new IrBlock([
        new IrDeclare(candidate, Joined(Intrinsic(IrIntrinsicOp.FormatDotNet, IrType.String, Local(n)), Literal("E"), Intrinsic(IrIntrinsicOp.FormatDotNet, IrType.String, Add(Local(j), -2)))),
        new IrIf(Op(IrBinaryOp.Equal, Bits(Intrinsic(IrIntrinsicOp.ParseDotNet, type, Local(candidate))), Bits(Local(magnitude))),
          new IrBlock([Set(kept, Intrinsic(IrIntrinsicOp.FormatDotNet, IrType.String, Local(n))), Set(k, Local(j))]), null)
      ]), null)
    };

    var inside = new IrBlock([
      new IrIf(Op(IrBinaryOp.LessOrEqual, Local(k), Integer(0)), new IrBlock([Return(Literal("0."), Intrinsic(IrIntrinsicOp.StrRepeat, IrType.String, Literal("0"), Op(IrBinaryOp.Subtract, Integer(0), Local(k))), Local(kept))]), null),
      new IrIf(Op(IrBinaryOp.GreaterOrEqual, Local(k), Local(length)),
        new IrBlock([Return(Local(kept), Intrinsic(IrIntrinsicOp.StrRepeat, IrType.String, Literal("0"), Op(IrBinaryOp.Subtract, Local(k), Local(length))), Literal(".0"))]), null),
      Return(Substring(Local(kept), Integer(0), Local(k)), Literal("."), Substring(Local(kept), Local(k)))
    ]);
    return [
      new IrIf(Intrinsic(IrIntrinsicOp.IsNaN, IrType.Bool, value), new IrBlock([new IrReturn(Literal("NaN"))]), null),
      // Infinite where it is either infinity, which every profile of every target compares.
      new IrIf(Op(IrBinaryOp.Equal, value, new IrConst(type, IrOperators.Bits(type, double.PositiveInfinity))), new IrBlock([new IrReturn(Literal("Infinity"))]), null),
      new IrIf(Op(IrBinaryOp.Equal, value, new IrConst(type, IrOperators.Bits(type, double.NegativeInfinity))), new IrBlock([new IrReturn(Literal("-Infinity"))]), null),
      new IrDeclare(sign, new IrConditional(Op(IrBinaryOp.Less, Bits(value), new IrConst(type == IrType.F32 ? IrType.I32 : IrType.I64, 0)), Literal("-"), Literal(""))),
      new IrIf(Op(IrBinaryOp.Equal, value, new IrConst(type, 0)), new IrBlock([Return(Literal("0.0"))]), null),
      new IrDeclare(magnitude, new IrConditional(Op(IrBinaryOp.Less, value, new IrConst(type, 0)), new IrUnary(IrUnaryOp.Negate, value), value)),
      new IrDeclare(digits, Intrinsic(IrIntrinsicOp.FormatDotNet, IrType.String, Local(magnitude))),
      new IrDeclare(cut, Intrinsic(IrIntrinsicOp.StrIndexOf, IrType.I32, Local(digits), Literal("E"), Integer(0))),
      new IrDeclare(mantissa, new IrConditional(Op(IrBinaryOp.Less, Local(cut), Integer(0)), Local(digits), Substring(Local(digits), Integer(0), Local(cut)))),
      new IrDeclare(exponent, new IrConditional(Op(IrBinaryOp.Less, Local(cut), Integer(0)), Integer(0), Intrinsic(IrIntrinsicOp.ParseDotNet, IrType.I32, Substring(Local(digits), Add(Local(cut), 1))))),
      new IrDeclare(point, Intrinsic(IrIntrinsicOp.StrIndexOf, IrType.I32, Local(mantissa), Literal("."), Integer(0))),
      new IrIf(Op(IrBinaryOp.Less, Local(point), Integer(0)), new IrBlock([Set(point, Length(Local(mantissa)))]), null),
      new IrDeclare(kept, Intrinsic(IrIntrinsicOp.StrReplaceAll, IrType.String, Local(mantissa), Literal("."), Literal(""))),
      new IrDeclare(lead, Integer(0)),
      new IrWhile(Zero(UnitAt(Local(kept), Local(lead))), new IrBlock([Set(lead, Add(Local(lead), 1))])),
      Set(kept, Substring(Local(kept), Local(lead))),
      new IrDeclare(end, Length(Local(kept))),
      new IrWhile(Op(IrBinaryOp.LogicalAnd, Op(IrBinaryOp.Greater, Local(end), Integer(1)), Zero(UnitAt(Local(kept), Add(Local(end), -1)))), new IrBlock([Set(end, Add(Local(end), -1))])),
      Set(kept, Substring(Local(kept), Integer(0), Local(end))),
      new IrDeclare(k, Op(IrBinaryOp.Add, Op(IrBinaryOp.Subtract, Local(point), Local(lead)), Local(exponent))),
      new IrIf(Op(IrBinaryOp.Equal, Length(Local(kept)), Integer(1)), new IrBlock(twoDigits), null),
      new IrDeclare(length, Length(Local(kept))),
      new IrIf(Op(IrBinaryOp.LogicalAnd, Op(IrBinaryOp.GreaterOrEqual, Local(k), Integer(-2)), Op(IrBinaryOp.LessOrEqual, Local(k), Integer(7))), inside, null),
      Return(Substring(Local(kept), Integer(0), Integer(1)), Literal("."), new IrConditional(Op(IrBinaryOp.Greater, Local(length), Integer(1)), Substring(Local(kept), Integer(1)), Literal("0")),
        Literal("E"), Intrinsic(IrIntrinsicOp.FormatDotNet, IrType.String, Add(Local(k), -1)))
    ];
  });

  #endregion

}
