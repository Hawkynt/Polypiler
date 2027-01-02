using System;
using System.Collections.Generic;
using System.Linq;
using Polypiler.Core.IR;

namespace Polypiler.Core.Backends.Cpp;

public static partial class CppEmitter {

  /// <summary>
  /// Assignments (#3522). One that gives a place an operation on itself names the place once: <c>x ^= y</c>. C++
  /// converts the operands to their common type and the result to that of the place, so the right side of a signed
  /// sum is written in the unsigned type, in which the sum wraps around.
  /// </summary>
  private sealed partial class Writer {

    /// <summary>An assignment without its end.</summary>
    /// <param name="place">The place as an lvalue of C++.</param>
    /// <param name="read">The place as it is read.</param>
    /// <param name="value">What it is given.</param>
    private string EmitAssignment(string place, IrExpr read, IrExpr value) => this.EmitCompound(place, read, value) ?? $"{place} = {this.EmitGiven(value)}";

    /// <summary>The assignment of an operation on the place itself; <see langword="null"/> for any other.</summary>
    private string? EmitCompound(string place, IrExpr read, IrExpr value) {
      if (CppForm.IsText(read.Type))
        return this.EmitJoined(place, read, value);
      if (CppCompound.Of(read, value, this._profile.Standard >= CppStandard.Cpp20) is not { } compound)
        return null;

      var (type, op, operand) = (read.Type, compound.Op, compound.Operand);
      // A constant below zero added is its amount subtracted.
      if (op is IrBinaryOp.Add or IrBinaryOp.Subtract && operand is IrConst { Type.IsInteger: true, Value: < 0 } constant && constant.Type.IsSigned)
        (op, operand) = (op == IrBinaryOp.Add ? IrBinaryOp.Subtract : IrBinaryOp.Add, constant with { Value = unchecked(-constant.Value) });
      var fits = this._proven.Fits(value);
      if (op is IrBinaryOp.Add or IrBinaryOp.Subtract && (fits || !(type.IsSigned && type.IsWideInteger)) && operand is IrConst one && one == CppCounters.One(one.Type))
        return $"{(op == IrBinaryOp.Add ? "++" : "--")}{place}";

      var symbol = op switch {
        IrBinaryOp.Divide => "/",
        IrBinaryOp.ShiftLeft => "<<",
        IrBinaryOp.ShiftRight or IrBinaryOp.ShiftRightLogical => ">>",
        _ => IntegerOperator(op)
      };
      var given = type.IsFloat ? this.EmitAlone(operand)
        : symbol is "<<" or ">>" ? CppText.Alone(this.EmitShiftCount(operand, Math.Max(type.Bits, 32)))
        // A truth value is the int 0 or 1 beside the operator; a signed sum that may overflow needs it unsigned.
        : operand is IrConvert { Operand: { Type.Representation: var kind } truth } && kind == IrType.Bool
          ? fits || !type.IsSigned ? this.EmitAlone(truth) : this.EmitCast(type.Bits == 64 ? IrType.U64 : IrType.U32, truth)
        // Without the conversions around it an operand of 64 bits is an int only where every partial result is one.
        : fits && (operand.Type.Bits < 64 || this._proven.IsNarrow(value)) ? CppText.Alone(this.EmitInt(operand))
        : this.EmitChange(type, op, operand);
      return $"{place} {symbol}= {given}";
    }

    /// <summary>What changes an integer: in the unsigned type of the operation where a signed one may overflow, else with no more casts than its bits need.</summary>
    private string EmitChange(IrType type, IrBinaryOp op, IrExpr operand) {
      var bits = Math.Max(type.Bits, 32);
      var isUnsigned = !type.IsSigned && type.Bits >= 32;
      if (operand is IrConst constant)
        return IsBitwise(op) && !isUnsigned
          ? FormatIntLiteral(bits == 64 ? IrType.I64 : IrType.I32, bits == 64 ? constant.Value : unchecked((int)constant.Value))
          : FormatIntLiteral(bits == 64 ? IrType.U64 : IrType.U32, constant.Value);

      // C++ widens a value itself, as the conversion of the IR does.
      var source = operand is IrConvert widened && IsWrapping(widened) && widened.Operand.Type is { IsInteger: true, IsEnum: false } && IsExact(widened.Operand) ? widened.Operand : operand;
      if (source.Type.Bits < bits && IsExact(source) && (IsBitwise(op) || isUnsigned || (type.Bits < 32 && op != IrBinaryOp.Multiply)))
        return this.EmitAlone(source);

      // The place converts a value of as many bits, whatever its sign.
      return operand.Type.Bits == bits && !IsComputedUnsigned(operand) && (IsBitwise(op) || isUnsigned)
        ? this.EmitAlone(operand)
        : CppText.Alone(this.EmitBits(operand, bits).Text);
    }

    /// <summary>Texts joined to the one of the place, appended to it: nothing of it is copied. One that may be <c>null</c> reads as the empty text, which the operator does not do.</summary>
    private string? EmitJoined(string place, IrExpr read, IrExpr value) {
      var parts = Joined(value).ToList();
      if (parts.Count < 2 || !CppCompound.IsSame(parts[0], read))
        return null;
      // The form is known of the text that is read, not of the place made for the comparison.
      if (this.FormOf(parts[0]) is { IsOptionalText: true })
        return null;

      // One unit is appended as the character it is, without a text of its own (#5016).
      if (parts is [_, IrIntrinsic { Op: IrIntrinsicOp.StrFromCodeUnit } character])
        return $"{place} += static_cast<{(this._isWide ? "char16_t" : "char")}>({this.EmitAlone(character.Arguments[0])})";

      return $"{place} += {(parts is not [_, var single] ? CppText.Alone(this.EmitConcatenation(parts[1..])) : single is IrStrConst text ? this.EmitLiteral(text) : CppText.Alone(this.EmitText(single)))}";
    }

    /// <summary>The texts a text is joined from, from the left.</summary>
    private static IEnumerable<IrExpr> Joined(IrExpr value)
      => value is IrIntrinsic { Op: IrIntrinsicOp.StrConcat } join ? Joined(join.Arguments[0]).Concat(join.Arguments.Skip(1)) : [value];

  }

}
