using System;
using System.Collections.Generic;
using System.Globalization;
using System.Linq;
using Polypiler.Core.IR;
using Polypiler.Core.Legalize;

namespace Polypiler.Core.Backends.VisualBasic.Net;

/// <summary>
/// The integer operations the framework has a member of (#3358): rotations and bit counts through
/// <c>BitOperations</c>, byte orders through <c>BinaryPrimitives</c>. Legalization leaves them to the
/// writer where <see cref="WritesInteger"/> holds and makes every other one a helper of the library.
/// </summary>
internal sealed partial class VbNetWriter {

  private const string BitOperations = "System.Numerics.BitOperations.";

  /// <summary>Whether an operation reads or writes a number in bytes, through an array or a view.</summary>
  public static bool IsByteAccess(IrIntrinsicOp op) => op is IrIntrinsicOp.LoadLittle or IrIntrinsicOp.LoadBig or IrIntrinsicOp.StoreLittle or IrIntrinsicOp.StoreBig;

  /// <summary>Whether the writer has a form of an integer operation in a profile.</summary>
  /// <param name="intrinsic">The operation.</param>
  /// <param name="has">Whether the profile has a construct of <see cref="VbNetCapabilities"/>.</param>
  /// <returns>Whether the operation stays as it is.</returns>
  public static bool WritesInteger(IrIntrinsic intrinsic, Func<string, bool> has) => intrinsic.Op switch {
    var op when IsByteAccess(op) => has(VbNetCapabilities.SpanExpressions),
    IrIntrinsicOp.ByteSwap => IntegerLibrary.Operand(intrinsic).Bits > 8 && has(VbNetCapabilities.SpanExpressions),
    IrIntrinsicOp.RotateLeft or IrIntrinsicOp.RotateRight => has(IntegerLibrary.Operand(intrinsic).Bits < 32 ? VbNetCapabilities.NarrowRotation : VbNetCapabilities.BitOperations),
    IrIntrinsicOp.PopCount or IrIntrinsicOp.LeadingZeroCount or IrIntrinsicOp.TrailingZeroCount or IrIntrinsicOp.Log2
      or IrIntrinsicOp.Parity or IrIntrinsicOp.LeadingOneCount or IrIntrinsicOp.TrailingOneCount => has(VbNetCapabilities.BitOperations),
    _ => false
  };

  /// <summary>
  /// Whether a module tells an index outside an array from an argument out of range: it catches, tests or
  /// casts to a class that is one of the two exceptions and not the other. A byte outside its array throws
  /// the first in the IR and the second in <c>BinaryPrimitives</c>, so such a module keeps the helpers.
  /// </summary>
  /// <param name="module">The module.</param>
  public static bool TellsBoundsApart(IrModule module) {
    static bool Tells(IrClassType? type) => type is not null && IrExceptionClass.IndexOutOfRangeException.DerivesFrom(type) != IrExceptionClass.ArgumentOutOfRangeException.DerivesFrom(type);
    return module.Functions.Any(function => Clauses(function.Body).Any(clause => Tells(clause.Class)) || IrTree.Nodes(function.Body).Any(node => node switch {
      IrTypeTest test => Tells(test.Target.ClassType),
      IrCast or IrAsCast => Tells(node.Type.ClassType),
      IrLambda lambda => Clauses(lambda.Body).Any(clause => Tells(clause.Class)),
      IrBlockValue block => Clauses(block.Body).Any(clause => Tells(clause.Class)),
      _ => false
    }));
  }

  /// <summary>The catch clauses of a statement and of the blocks in it.</summary>
  private static IEnumerable<IrCatch> Clauses(IrStmt statement)
    => (statement is IrTry attempt ? attempt.Catches : []).Concat((statement is IrBlock block ? block.Statements : (IEnumerable<IrStmt>)IrTree.Blocks(statement)).SelectMany(Clauses));

  /// <summary>
  /// A load or store of a floating-point number as the one of the integer its bits are, as the library has
  /// helpers for integers alone.
  /// </summary>
  /// <param name="intrinsic">A load or store of an <c>f32</c> or an <c>f64</c>.</param>
  public static IrExpr OfBits(IrIntrinsic intrinsic) {
    var isStore = intrinsic.Op is IrIntrinsicOp.StoreLittle or IrIntrinsicOp.StoreBig;
    var type = isStore ? intrinsic.Arguments[2].Type : intrinsic.Type;
    var bits = Signed(8 * type.Size);
    return isStore
      ? intrinsic with { Arguments = [intrinsic.Arguments[0], intrinsic.Arguments[1], new IrIntrinsic(IrIntrinsicOp.FloatBits, bits, [intrinsic.Arguments[2]])] }
      : new IrIntrinsic(IrIntrinsicOp.BitsFloat, type, [intrinsic with { Type = bits }]);
  }

  /// <summary>An operation <see cref="WritesInteger"/> accepts, other than a load or a store.</summary>
  private VnExpression IntegerMember(IrIntrinsic intrinsic) {
    var value = this.Expression(intrinsic.Arguments[0]);
    var type = intrinsic.Arguments[0].Type;
    switch (intrinsic.Op) {
      case IrIntrinsicOp.ByteSwap:
        return Call(Primitives + "ReverseEndianness", value);
      case IrIntrinsicOp.RotateLeft or IrIntrinsicOp.RotateRight:
        var count = this.Expression(intrinsic.Arguments[1]);
        if (type.Bits < 32)
          return Call($"{this.TypeName(type)}.{intrinsic.Op}", value, count);

        var pattern = Unsigned(type.Bits);
        return this.Convert(pattern, type, Call(BitOperations + intrinsic.Op, this.Convert(type, pattern, value, IrConversion.Wrap), count), IrConversion.Wrap);
      default:
        return Counted(intrinsic.Op, type.Bits, this.Pattern(type, value));
    }
  }

  /// <summary>The bits of an integer as a <c>UInteger</c>, or as a <c>ULong</c> where it has 64.</summary>
  private VnExpression Pattern(IrType type, VnExpression value) {
    var own = Unsigned(type.Bits);
    return this.Convert(own, type.Bits < 32 ? IrType.U32 : own, this.Convert(type, own, value, IrConversion.Wrap), IrConversion.Wrap);
  }

  /// <summary>
  /// A count of the bits of a pattern. A narrower type is counted in 32 bits: its leading zeros are those
  /// less the bits above it, and its trailing zeros stop at a bit set just above its width. The ones are
  /// the zeros of the complement, the leading ones of a pattern shifted to the top.
  /// </summary>
  private static VnExpression Counted(IrIntrinsicOp op, int width, VnExpression pattern) {
    static VnExpression Of(string member, VnExpression bits) => Call(BitOperations + member, bits);
    static VnLiteral Number(int value) => new(value.ToString(CultureInfo.InvariantCulture));
    var above = 32 - width;
    return op switch {
      IrIntrinsicOp.Parity => new VnBinary(Of("PopCount", pattern), "And", Number(1)),
      IrIntrinsicOp.LeadingZeroCount when above > 0 => new VnBinary(Of("LeadingZeroCount", pattern), "-", Number(above)),
      IrIntrinsicOp.TrailingZeroCount when above > 0 => Of("TrailingZeroCount", new VnBinary(pattern, "Or", Literal(IrType.U32, 1L << width))),
      IrIntrinsicOp.LeadingOneCount => Of("LeadingZeroCount", new VnUnary("Not", above > 0 ? new VnBinary(pattern, "<<", Number(above)) : pattern)),
      IrIntrinsicOp.TrailingOneCount => Of("TrailingZeroCount", new VnUnary("Not", pattern)),
      _ => Of(op.ToString(), pattern)
    };
  }

}
