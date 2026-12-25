using System;
using Polypiler.Core.Backends.Jvm.Bytecode;
using Polypiler.Core.Backends.Jvm.ClassFile;
using Polypiler.Core.IR;

namespace Polypiler.Core.Backends.Jvm;

/// <content>
/// The conversion of a float to an integer that traps outside its range (#3141). <c>d2i</c> and <c>d2l</c> saturate and
/// give 0 for a NaN, and the JDK has no checked form for a <c>double</c>, so the module has a static method for each
/// integer type it converts to. Where such a conversion stands there is one call, which HotSpot inlines: a method of at
/// most 35 bytes always, one of more where it is hot.
/// </content>
public static partial class JvmEmitter {

  private sealed partial class ModuleEmitter {

    private const string CheckedFloatPrefix = "$checked_";

    /// <summary>
    /// <c>if (value &lt;= low || value &gt;= high) throw …; return (int) value;</c>, where a NaN fails the first comparison.
    /// </summary>
    /// <param name="type">The integer type.</param>
    /// <returns>The name of the static method; it takes a <c>double</c>.</returns>
    private string EnsureCheckedFloatHelper(IrType type) {
      var name = CheckedFloatPrefix + type;
      if (!this._helperNames.TryAdd(name, name))
        return name;

      var code = new JvmCodeBuilder(this._pool, [VType.Double]);
      var trap = code.DefineLabel();
      void Compare(double limit, JvmOpcode compare, JvmOpcode fails) {
        code.EmitLoad(0, VType.Double);
        code.EmitConstDoubleBits(BitConverter.DoubleToInt64Bits(limit));
        code.EmitOp(compare, 2, VType.Int);
        code.EmitBranch(fails, trap);
      }

      // No double lies between the minimum of i64 and the next one below it, so that limit is the minimum itself.
      // dcmpl gives -1 for a NaN.
      if (type == IrType.I64)
        Compare(long.MinValue, JvmOpcode.Dcmpl, JvmOpcode.Iflt);
      else
        Compare((double)IrOperators.Minimum(type) - 1, JvmOpcode.Dcmpl, JvmOpcode.Ifle);

      // The maximum and 1 is a power of two, which a double holds; the maximum of 64 bits is rounded to it.
      Compare((double)IrOperators.Maximum(type) + 1, JvmOpcode.Dcmpl, JvmOpcode.Ifge);
      code.EmitLoad(0, VType.Double);
      EmitTruncation(code, type);
      code.EmitReturn(type.IsLong ? JvmOpcode.Lreturn : JvmOpcode.Ireturn);
      code.MarkLabel(trap);
      this.Throw(code, IrExceptionClass.OverflowException, $"Floating-point value out of range for '{type}'.");
      this._moduleHelpers.Add(new(ClassFileWriter.AccStatic, name, CheckedFloatDescriptor(type), code.Build()));
      return name;
    }

    private static string CheckedFloatDescriptor(IrType type) => type.IsLong ? "(D)J" : "(D)I";

    /// <summary>The integer of a double the type holds, in the form the type has on the stack.</summary>
    private static void EmitTruncation(JvmCodeBuilder code, IrType type) {
      if (type == IrType.U64) {
        EmitTruncationToU64(code);
        return;
      }

      if (type.Size < 4 || type == IrType.I32) {
        code.EmitOp(JvmOpcode.D2i, 1, VType.Int);
        return;
      }

      code.EmitOp(JvmOpcode.D2l, 1, VType.Long);
      if (type == IrType.U32)
        code.EmitOp(JvmOpcode.L2i, 1, VType.Int);
    }

    /// <summary>The unsigned 64-bit integer of a double, 0 below it and for a NaN, the maximum above it: from 2^63 on in two halves.</summary>
    private static void EmitTruncationToU64(JvmCodeBuilder code) {
      var dSlot = code.AllocateLocal(VType.Double);
      code.EmitStore(dSlot, VType.Double);
      var zeroLabel = code.DefineLabel();
      var maxLabel = code.DefineLabel();
      var highLabel = code.DefineLabel();
      var endLabel = code.DefineLabel();

      code.EmitLoad(dSlot, VType.Double);
      code.EmitConstDoubleBits(0L);
      code.EmitOp(JvmOpcode.Dcmpl, 2, VType.Int);
      code.EmitBranch(JvmOpcode.Ifle, zeroLabel);

      code.EmitLoad(dSlot, VType.Double);
      code.EmitConstDoubleBits(BitConverter.DoubleToInt64Bits(18446744073709551616.0));
      code.EmitOp(JvmOpcode.Dcmpl, 2, VType.Int);
      code.EmitBranch(JvmOpcode.Ifge, maxLabel);

      code.EmitLoad(dSlot, VType.Double);
      code.EmitConstDoubleBits(BitConverter.DoubleToInt64Bits(9223372036854775808.0));
      code.EmitOp(JvmOpcode.Dcmpl, 2, VType.Int);
      code.EmitBranch(JvmOpcode.Ifge, highLabel);

      code.EmitLoad(dSlot, VType.Double);
      code.EmitOp(JvmOpcode.D2l, 1, VType.Long);
      code.EmitGoto(endLabel);

      code.MarkLabel(zeroLabel);
      code.EmitConstLong(0L);
      code.EmitGoto(endLabel);

      code.MarkLabel(maxLabel);
      code.EmitConstLong(-1L);
      code.EmitGoto(endLabel);

      code.MarkLabel(highLabel);
      code.EmitLoad(dSlot, VType.Double);
      code.EmitConstDoubleBits(BitConverter.DoubleToInt64Bits(9223372036854775808.0));
      code.EmitOp(JvmOpcode.Dsub, 2, VType.Double);
      code.EmitOp(JvmOpcode.D2l, 1, VType.Long);
      code.EmitConstLong(long.MinValue);
      code.EmitOp(JvmOpcode.Lor, 2, VType.Long);

      code.MarkLabel(endLabel);
    }

  }

}
