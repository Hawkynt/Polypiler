using System.Collections.Generic;
using System.Linq;
using Polypiler.Core.Backends.Jvm.Bytecode;
using Polypiler.Core.IR;

namespace Polypiler.Core.Backends.Jvm;

public static partial class JvmEmitter {

  private sealed partial class ModuleEmitter {

    /// <summary>
    /// The static final <c>VarHandle</c> of each width and byte order the module reads or writes in a byte array (#3062),
    /// by the descriptor of its integer: empty before Java 9, where the bytes are read and written one by one.
    /// </summary>
    private readonly SortedDictionary<(char Word, bool IsLittle), string> _byteOrderFields = [];

    private void NameByteOrderFields() {
      if (this._profile.MajorVersion < VarHandleMajorVersion)
        return;

      foreach (var intrinsic in this._module.Functions.SelectMany(function => IrTree.Nodes(function.Body)).OfType<IrIntrinsic>()) {
        (IrType Type, bool IsLittle)? access = intrinsic.Op switch {
          IrIntrinsicOp.LoadLittle => (intrinsic.Type, true),
          IrIntrinsicOp.LoadBig => (intrinsic.Type, false),
          IrIntrinsicOp.StoreLittle => (intrinsic.Arguments[2].Type, true),
          IrIntrinsicOp.StoreBig => (intrinsic.Arguments[2].Type, false),
          _ => null
        };
        if (access is not { } used)
          continue;

        var word = WordOf(used.Type.Size);
        this._byteOrderFields[(word, used.IsLittle)] = $"$vh_{(used.IsLittle ? "le" : "be")}_{word}";
      }
    }

    /// <summary>The descriptor of the integer of 2, 4 or 8 bytes a value is read and written as.</summary>
    private static char WordOf(int size) => size switch { 2 => 'S', 4 => 'I', _ => 'J' };

    /// <summary>Makes the handles, first of all in the class initializer: what follows may read bytes already.</summary>
    private void EmitByteOrderHandles(JvmCodeBuilder code) {
      const string byteOrder = "java/nio/ByteOrder";
      const string byteOrderDescriptor = "L" + byteOrder + ";";
      var handle = VType.Object(this._pool.AddClass(VarHandleClass));
      foreach (var ((word, isLittle), fieldName) in this._byteOrderFields) {
        code.EmitConstClass("[" + word);
        code.EmitStaticField(JvmOpcode.Getstatic, byteOrder, isLittle ? "LITTLE_ENDIAN" : "BIG_ENDIAN", byteOrderDescriptor, VType.Object(this._pool.AddClass(byteOrder)));
        code.EmitInvoke(JvmOpcode.Invokestatic, "java/lang/invoke/MethodHandles", "byteArrayViewVarHandle", $"(Ljava/lang/Class;{byteOrderDescriptor}){VarHandleDescriptor}", 2, handle);
        code.EmitStaticField(JvmOpcode.Putstatic, this._internalClassName, fieldName, VarHandleDescriptor, handle);
      }
    }

    private sealed partial class MethodContext {

      private static VType StackTypeOf(char word) => word == 'J' ? VType.Long : VType.Int;

      /// <summary>
      /// Pushes the handle of an access; an array, an index and, for a store, the value follow. The handle refuses an
      /// index outside the array itself, with an <c>IndexOutOfBoundsException</c> and before it writes.
      /// </summary>
      private void EmitWordHandle(char word, bool isLittle)
        => this.Code.EmitStaticField(JvmOpcode.Getstatic, this._owner._internalClassName, this._owner._byteOrderFields[(word, isLittle)], VarHandleDescriptor, VType.Object(this.Pool.AddClass(VarHandleClass)));

      private void EmitWordGet(char word)
        => this.Code.EmitInvoke(JvmOpcode.Invokevirtual, VarHandleClass, "get", $"([BI){word}", 2, StackTypeOf(word));

      private void EmitWordSet(char word)
        => this.Code.EmitInvoke(JvmOpcode.Invokevirtual, VarHandleClass, "set", $"([BI{word})V", 3);

      /// <summary>Turns the integer read into the value: a signed integer of 16 bits, or all bits of the wider ones.</summary>
      private void EmitWordToValue(IrType type) {
        if (type.Representation == IrType.U16)
          this.Code.EmitOp(JvmOpcode.I2c, 1, VType.Int);
        else if (type.Representation == IrType.F32)
          this.Code.EmitInvoke(JvmOpcode.Invokestatic, "java/lang/Float", "intBitsToFloat", "(I)F", 1, VType.Float);
        else if (type.Representation == IrType.F64)
          this.Code.EmitInvoke(JvmOpcode.Invokestatic, "java/lang/Double", "longBitsToDouble", "(J)D", 1, VType.Double);
      }

      private void EmitValueToWord(IrType type) {
        if (type.Representation == IrType.F32)
          this.Code.EmitInvoke(JvmOpcode.Invokestatic, "java/lang/Float", "floatToRawIntBits", "(F)I", 1, VType.Int);
        else if (type.Representation == IrType.F64)
          this.Code.EmitInvoke(JvmOpcode.Invokestatic, "java/lang/Double", "doubleToRawLongBits", "(D)J", 1, VType.Long);
      }

    }

  }

}
