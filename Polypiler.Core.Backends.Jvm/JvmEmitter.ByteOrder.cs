using System.Collections.Generic;
using System.Linq;
using Polypiler.Core.Backends.Jvm.Bytecode;
using Polypiler.Core.Backends.Jvm.ClassFile;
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

    /// <summary>The signed integer of 2, 4 or 8 bytes a value is read and written as.</summary>
    private static IrType WordTypeOf(IrType type) => type.Size switch { 2 => IrType.I16, 4 => IrType.I32, _ => IrType.I64 };

    private static VType StackTypeOf(IrType word) => word.IsLong ? VType.Long : VType.Int;

    private bool HasWordHandle(IrType word, bool isLittle) => this._byteOrderFields.ContainsKey((WordOf(word.Size), isLittle));

    /// <summary>
    /// Pushes the handle of an access; an array, an index and, for a store, the value follow. The handle refuses an
    /// index outside the array itself, with an <c>IndexOutOfBoundsException</c> and before it writes.
    /// </summary>
    private void EmitWordHandle(JvmCodeBuilder code, IrType word, bool isLittle)
      => code.EmitStaticField(JvmOpcode.Getstatic, this._internalClassName, this._byteOrderFields[(WordOf(word.Size), isLittle)], VarHandleDescriptor, VType.Object(code.Pool.AddClass(VarHandleClass)));

    private static void EmitWordGet(JvmCodeBuilder code, IrType word)
      => code.EmitInvoke(JvmOpcode.Invokevirtual, VarHandleClass, "get", $"([BI){WordOf(word.Size)}", 2, StackTypeOf(word));

    private static void EmitWordSet(JvmCodeBuilder code, IrType word)
      => code.EmitInvoke(JvmOpcode.Invokevirtual, VarHandleClass, "set", $"([BI{WordOf(word.Size)})V", 3);

    // --------------------------------------------------------- The single bytes, before Java 9

    /// <summary>Turns the array and the index on the stack into the word there.</summary>
    private static void EmitWordOfBytes(JvmCodeBuilder code, IrType word, bool isLittle) {
      var array = VType.Object(code.Pool.AddClass("[B"));
      var indexSlot = code.AllocateLocal(VType.Int);
      var arraySlot = code.AllocateLocal(array);
      code.EmitStore(indexSlot, VType.Int);
      code.EmitStore(arraySlot, array);
      for (var i = 0; i < word.Size; ++i) {
        EmitByteAt(code, array, arraySlot, indexSlot, i);
        code.EmitOp(JvmOpcode.Baload, 2, VType.Int);
        code.EmitConstInt(0xFF);
        code.EmitOp(JvmOpcode.Iand, 2, VType.Int);
        if (word.IsLong)
          code.EmitOp(JvmOpcode.I2l, 1, VType.Long);
        if (ShiftOf(word, isLittle, i) is > 0 and var shift) {
          code.EmitConstInt(shift);
          code.EmitOp(word.IsLong ? JvmOpcode.Lshl : JvmOpcode.Ishl, 2, StackTypeOf(word));
        }

        if (i > 0)
          code.EmitOp(word.IsLong ? JvmOpcode.Lor : JvmOpcode.Ior, 2, StackTypeOf(word));
      }

      if (word.Size == 2)
        code.EmitOp(JvmOpcode.I2s, 1, VType.Int);
    }

    /// <summary>Writes the word on the stack to the array and the index below it.</summary>
    private static void EmitBytesOfWord(JvmCodeBuilder code, IrType word, bool isLittle) {
      var array = VType.Object(code.Pool.AddClass("[B"));
      var wordSlot = code.AllocateLocal(StackTypeOf(word));
      var indexSlot = code.AllocateLocal(VType.Int);
      var arraySlot = code.AllocateLocal(array);
      code.EmitStore(wordSlot, StackTypeOf(word));
      code.EmitStore(indexSlot, VType.Int);
      code.EmitStore(arraySlot, array);
      for (var i = 0; i < word.Size; ++i) {
        EmitByteAt(code, array, arraySlot, indexSlot, i);
        code.EmitLoad(wordSlot, StackTypeOf(word));
        if (ShiftOf(word, isLittle, i) is > 0 and var shift) {
          code.EmitConstInt(shift);
          code.EmitOp(word.IsLong ? JvmOpcode.Lushr : JvmOpcode.Iushr, 2, StackTypeOf(word));
        }

        if (word.IsLong)
          code.EmitOp(JvmOpcode.L2i, 1, VType.Int);
        code.EmitOp(JvmOpcode.Bastore, 3);
      }
    }

    private static int ShiftOf(IrType word, bool isLittle, int at) => (isLittle ? at : word.Size - 1 - at) * 8;

    private static void EmitByteAt(JvmCodeBuilder code, VType array, ushort arraySlot, ushort indexSlot, int at) {
      code.EmitLoad(arraySlot, array);
      code.EmitLoad(indexSlot, VType.Int);
      if (at == 0)
        return;

      code.EmitConstInt(at);
      code.EmitOp(JvmOpcode.Iadd, 2, VType.Int);
    }

    /// <summary>A static method that reads a word of an array byte by byte, or writes one: an index whose word does not lie in the array is refused before it writes.</summary>
    /// <returns>The name and the descriptor of the method.</returns>
    private (string Name, string Descriptor) EnsureWordHelper(IrType word, bool isLittle, bool isStore) {
      var letter = WordOf(word.Size);
      var name = $"${(isStore ? "set" : "get")}_{(isLittle ? "le" : "be")}_{letter}";
      var descriptor = isStore ? $"([BI{letter})V" : $"([BI){letter}";
      if (!this._helperNames.TryAdd(name, name))
        return (name, descriptor);

      var array = VType.Object(this._pool.AddClass("[B"));
      var code = new JvmCodeBuilder(this._pool, isStore ? [array, VType.Int, StackTypeOf(word)] : [array, VType.Int]);
      var outside = code.DefineLabel();
      code.EmitLoad(1, VType.Int);
      code.EmitLoad(0, array);
      code.EmitOp(JvmOpcode.Arraylength, 1, VType.Int);
      code.EmitConstInt(word.Size);
      code.EmitOp(JvmOpcode.Isub, 2, VType.Int);
      code.EmitBranch(JvmOpcode.IfIcmpgt, outside);
      code.EmitLoad(1, VType.Int);
      code.EmitBranch(JvmOpcode.Iflt, outside);
      code.EmitLoad(0, array);
      code.EmitLoad(1, VType.Int);
      if (isStore) {
        code.EmitLoad(2, StackTypeOf(word));
        EmitBytesOfWord(code, word, isLittle);
        code.EmitReturn(JvmOpcode.Return);
      } else {
        EmitWordOfBytes(code, word, isLittle);
        code.EmitReturn(JvmTypeMapper.ReturnOpcode(word));
      }

      code.MarkLabel(outside);
      ThrowIndexOutOfBounds(code, "Byte buffer access out of range.");
      this._moduleHelpers.Add(new(ClassFileWriter.AccStatic, name, descriptor, code.Build()));
      return (name, descriptor);
    }

    /// <summary>
    /// The view and the index a word at the start of a slice made for it lies at (#4831): the checks of the slice and of the
    /// word, <c>0 &lt;= start &lt;= length</c> and <c>0 &lt;= length - start - size</c>, are the one of a word at the start, and
    /// both throw the same exception. A length the slice is given has to be the size of the word, whose end it would check.
    /// </summary>
    private static (IrExpr View, IrExpr Index) WordPlace(IrExpr source, IrExpr index, int size)
      => index is IrConst { Value: 0 } && source is IrIntrinsic { Op: IrIntrinsicOp.Slice } slice
        && (slice.Arguments.Count == 2 || slice.Arguments[2] is IrConst length && length.Value == size)
        ? (slice.Arguments[0], slice.Arguments[1])
        : (source, index);

    private sealed partial class MethodContext {

      private void EmitEndianLoad(IrExpr source, IrExpr index, IrType type, bool littleEndian) {
        var word = WordTypeOf(type);
        (source, index) = WordPlace(source, index, word.Size);
        var hasHandle = !source.Type.IsView && this._owner.HasWordHandle(word, littleEndian);
        if (hasHandle)
          this._owner.EmitWordHandle(this.Code, word, littleEndian);
        this.EmitExpr(source);
        this.EmitExpr(index);
        if (source.Type.IsView)
          this._owner.ViewClassOf(IrType.U8).LoadWord(this.Code, word, littleEndian);
        else if (hasHandle)
          EmitWordGet(this.Code, word);
        else {
          var (name, descriptor) = this._owner.EnsureWordHelper(word, littleEndian, false);
          this.EmitHelperCall(name, descriptor, 2, StackTypeOf(word));
        }

        this.EmitWordToValue(type);
      }

      private void EmitEndianStore(IrExpr source, IrExpr index, IrExpr value, bool littleEndian) {
        var word = WordTypeOf(value.Type.Integral);
        // The slice fails before a value that throws or has an effect is computed.
        if (IrPurity.IsPure(value))
          (source, index) = WordPlace(source, index, word.Size);
        var hasHandle = !source.Type.IsView && this._owner.HasWordHandle(word, littleEndian);
        if (hasHandle)
          this._owner.EmitWordHandle(this.Code, word, littleEndian);
        this.EmitExpr(source);
        this.EmitExpr(index);
        this.EmitExpr(value);
        this.EmitValueToWord(value.Type.Integral);
        if (source.Type.IsView)
          this._owner.ViewClassOf(IrType.U8).StoreWord(this.Code, word, littleEndian);
        else if (hasHandle)
          EmitWordSet(this.Code, word);
        else {
          var (name, descriptor) = this._owner.EnsureWordHelper(word, littleEndian, true);
          this.Code.EmitInvoke(JvmOpcode.Invokestatic, this._owner._internalClassName, name, descriptor, 3);
        }
      }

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
