using System;
using Polypiler.Core.Backends.Jvm.Bytecode;
using Polypiler.Core.Backends.Jvm.ClassFile;
using Polypiler.Core.IR;

namespace Polypiler.Core.Backends.Jvm;

/// <content>
/// <c>ToInt32</c> and <c>ToUint32</c> of ECMA-262 (#3147). An <c>int</c> holds the bits of both, so the module has one
/// static method for them, which HotSpot inlines where it is called: it has at most 35 bytes.
/// </content>
public static partial class JvmEmitter {

  private sealed partial class ModuleEmitter {

    private const string ToInt32Descriptor = "(D)I";

    /// <summary>
    /// <c>return Math.abs(x) &lt; 2^63 ? (int) (long) x : (int) (long) (x % 2^32);</c> From 2^63 on a double is a whole
    /// number, whose remainder is exact. That of an infinity and of a NaN is a NaN, which <c>d2l</c> makes 0.
    /// </summary>
    private string EnsureToInt32Helper() {
      const string name = "$to_int32";
      if (!this._helperNames.TryAdd(name, name))
        return name;

      var code = new JvmCodeBuilder(this._pool, [VType.Double]);
      var large = code.DefineLabel();
      code.EmitLoad(0, VType.Double);
      code.EmitInvoke(JvmOpcode.Invokestatic, "java/lang/Math", "abs", "(D)D", 1, VType.Double);
      code.EmitConstDoubleBits(BitConverter.DoubleToInt64Bits(9223372036854775808.0));
      // dcmpg gives 1 for a NaN.
      code.EmitOp(JvmOpcode.Dcmpg, 2, VType.Int);
      code.EmitBranch(JvmOpcode.Ifge, large);
      code.EmitLoad(0, VType.Double);
      code.EmitOp(JvmOpcode.D2l, 1, VType.Long);
      code.EmitOp(JvmOpcode.L2i, 1, VType.Int);
      code.EmitReturn(JvmOpcode.Ireturn);
      code.MarkLabel(large);
      code.EmitLoad(0, VType.Double);
      code.EmitConstDoubleBits(BitConverter.DoubleToInt64Bits(4294967296.0));
      code.EmitOp(JvmOpcode.Drem, 2, VType.Double);
      code.EmitOp(JvmOpcode.D2l, 1, VType.Long);
      code.EmitOp(JvmOpcode.L2i, 1, VType.Int);
      code.EmitReturn(JvmOpcode.Ireturn);
      this._moduleHelpers.Add(new JvmMethodDef(ClassFileWriter.AccStatic, name, ToInt32Descriptor, code.Build()));
      return name;
    }

  }

}
