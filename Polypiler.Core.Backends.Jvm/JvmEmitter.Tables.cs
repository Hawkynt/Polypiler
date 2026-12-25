using System;
using System.Collections.Generic;
using System.Text;
using Polypiler.Core.Backends.Jvm.Bytecode;
using Polypiler.Core.Backends.Jvm.ClassFile;
using Polypiler.Core.IR;

namespace Polypiler.Core.Backends.Jvm;

/// <content>
/// The constant tables of integers (#2969). Stored element by element a table costs seven bytes of code and more
/// each, and a method holds 65,535 (JVMS §4.7.3), so a table from <see cref="DecodedElements"/> elements on is
/// decoded from string constants by a loop: its field is the same <c>static final</c> array of primitives.
/// </content>
public static partial class JvmEmitter {

  /// <summary>The fewest elements a table is decoded with; a shorter one is stored element by element.</summary>
  private const int DecodedElements = 32;

  /// <summary>The bits one character of a constant holds.</summary>
  private const int UnitBits = 16;

  /// <summary>The characters of a constant an element takes, the high one first; 0 for a type that is stored element by element.</summary>
  private static int UnitsOf(IrType element) => element.Integral.Kind switch {
    IrTypeKind.I8 or IrTypeKind.U8 or IrTypeKind.I16 or IrTypeKind.U16 => 1,
    IrTypeKind.I32 or IrTypeKind.U32 => 2,
    IrTypeKind.I64 or IrTypeKind.U64 => 4,
    _ => 0
  };

  /// <summary>
  /// The elements as texts, each with the position of its first element. A text takes at most
  /// <see cref="MaximumConstantBytes"/> bytes as a constant and ends with an element.
  /// </summary>
  private static IEnumerable<(int Start, string Text)> TableTexts(IrType element, IReadOnlyList<long> values) {
    var units = UnitsOf(element);
    var mask = element.Integral.Kind is IrTypeKind.I8 or IrTypeKind.U8 ? byte.MaxValue : ushort.MaxValue;
    var text = new StringBuilder();
    var (start, bytes) = (0, 0);
    for (var index = 0; index < values.Count; ++index) {
      var characters = string.Create(units, (Value: values[index], Mask: mask), static (written, state) => {
        for (var unit = 0; unit < written.Length; ++unit)
          written[unit] = (char)((state.Value >> (UnitBits * (written.Length - 1 - unit))) & state.Mask);
      });
      var size = ConstantPool.EncodeModifiedUtf8(characters).Length;
      if (bytes + size > MaximumConstantBytes) {
        yield return (start, text.ToString());
        text.Clear();
        (start, bytes) = (index, 0);
      }

      text.Append(characters);
      bytes += size;
    }

    yield return (start, text.ToString());
  }

  private sealed partial class ModuleEmitter {

    /// <summary>Whether the table is decoded from string constants rather than stored element by element.</summary>
    private static bool IsDecoded(IrModuleConst table)
      => IsDecoded(table.Type.Element!, table.Values.Count);

    private static bool IsDecoded(IrType element, int count) => UnitsOf(element) != 0 && count >= DecodedElements;

    /// <summary>Fills the array on the stack, which stays there, with the elements of the table.</summary>
    private void EmitDecodedElements(JvmCodeBuilder code, IrType table, IReadOnlyList<long> values) {
      var element = table.Element!;
      var descriptor = this._names.Descriptor(table);
      var helper = this.EnsureTableHelper(element, descriptor);
      foreach (var (start, text) in TableTexts(element, values)) {
        code.EmitConstInt(start);
        code.EmitConstString(text);
        code.EmitInvoke(JvmOpcode.Invokestatic, this._internalClassName, helper, TableHelperDescriptor(descriptor), 3, this._names.VerificationType(table, this._pool));
      }
    }

    private static string TableHelperDescriptor(string array) => $"({array}IL{StringClass};){array}";

    /// <summary>
    /// The decoder of one array type: <c>for (int i = 0; i &lt; text.length();) table[at++] = …text.charAt(i++)…;
    /// return table;</c>, an element of several characters shifted together from the high one on.
    /// </summary>
    private string EnsureTableHelper(IrType element, string descriptor) {
      var name = "$table_" + descriptor.TrimStart('[');
      if (!this._helperNames.TryAdd(name, name))
        return name;

      var array = VType.Object(this._pool.AddClass(descriptor));
      var code = new JvmCodeBuilder(this._pool, [array, VType.Int, VType.Object(this._pool.AddClass(StringClass))]);
      var body = new HelperBody(code);
      const ushort table = 0, at = 1, text = 2;
      var (length, next) = (body.Local(VType.Int), body.Local(VType.Int));
      var (units, wide) = (UnitsOf(element), JvmTypeMapper.SlotCount(element) == 2);
      body.Length(text);
      body.SetInt(length);
      var done = body.Label();
      var loop = body.Here();
      body.Ints(next, length);
      code.EmitBranch(JvmOpcode.IfIcmpge, done);
      code.EmitLoad(table, array);
      body.Ints(at);
      for (var unit = 0; unit < units; ++unit) {
        if (unit > 0) {
          code.EmitConstInt(UnitBits);
          code.EmitOp(wide ? JvmOpcode.Lshl : JvmOpcode.Ishl, 2, wide ? VType.Long : VType.Int);
        }

        body.CharAt(text, next, unit);
        if (wide)
          code.EmitOp(JvmOpcode.I2l, 1, VType.Long);
        if (unit > 0)
          code.EmitOp(wide ? JvmOpcode.Lor : JvmOpcode.Ior, 2, wide ? VType.Long : VType.Int);
      }

      code.EmitOp(JvmTypeMapper.ArrayStoreOpcode(element), 3);
      body.Step(at, 1);
      body.Step(next, units);
      code.EmitGoto(loop);
      body.Mark(done);
      code.EmitLoad(table, array);
      code.EmitReturn(JvmOpcode.Areturn);
      this._moduleHelpers.Add(new JvmMethodDef(ClassFileWriter.AccStatic, name, TableHelperDescriptor(descriptor), code.Build()));
      return name;
    }

  }

}
