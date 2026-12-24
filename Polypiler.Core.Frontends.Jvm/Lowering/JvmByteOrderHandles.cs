using System;
using System.Collections.Generic;
using System.Linq;
using Polypiler.Core.Frontends.Jvm.Bytecode;
using Polypiler.Core.Frontends.Jvm.ClassFile;
using Polypiler.Core.IR;

namespace Polypiler.Core.Frontends.Jvm.Lowering;

/// <summary>A <c>VarHandle</c> that reads and writes values of a type in a byte array, in one byte order.</summary>
/// <param name="descriptor">The descriptor of the type: <c>S</c>, <c>C</c>, <c>I</c>, <c>J</c>, <c>F</c> or <c>D</c>.</param>
/// <param name="isLittle">Whether the lowest byte comes first.</param>
internal sealed class JvmByteOrderHandle(char descriptor, bool isLittle) {

  public const string VarHandleClass = "java/lang/invoke/VarHandle";

  public char Descriptor { get; } = descriptor;

  public bool IsLittle { get; } = isLittle;

  /// <summary>The type of the values.</summary>
  public IrType Type { get; } = JvmDescriptor.TryParseField(descriptor.ToString())!.IrType;

  /// <summary>
  /// The type of this handle alone on the operand stack: a use needs no variable, as its type says which handle it is,
  /// also behind the jumps of an index. No variable and no expression of the module has it.
  /// </summary>
  public IrType Marker { get; } = IrType.Object(new IrClassType("VarHandle"));

}

/// <summary>
/// The static final fields the class initializers set to <c>MethodHandles.byteArrayViewVarHandle(T[].class, order)</c>
/// (#3062). They are no variables of the module, and only a <c>get</c> or <c>set</c> of one is read.
/// </summary>
internal sealed class JvmByteOrderHandles {

  private const string OrderClass = "java/nio/ByteOrder";
  private const string OrderDescriptor = "L" + OrderClass + ";";

  private static readonly (string Owner, string Name, string Descriptor) _factory = (
    "java/lang/invoke/MethodHandles", "byteArrayViewVarHandle", $"(Ljava/lang/Class;{OrderDescriptor})L{JvmByteOrderHandle.VarHandleClass};");

  /// <summary>The classes the factory takes.</summary>
  private static readonly HashSet<string> _arrays = ["[S", "[C", "[I", "[J", "[F", "[D"];

  /// <summary>The constants of the byte orders, with whether the lowest byte comes first.</summary>
  private static readonly Dictionary<(string Owner, string Name, string Descriptor), bool> _orders = new() {
    [(OrderClass, "LITTLE_ENDIAN", OrderDescriptor)] = true,
    [(OrderClass, "BIG_ENDIAN", OrderDescriptor)] = false
  };

  /// <summary>What follows the class: the order, the factory and the field.</summary>
  private static readonly byte[] _calls = [JvmOpcodes.Getstatic, JvmOpcodes.Invokestatic, JvmOpcodes.Putstatic];

  private readonly Dictionary<(string Owner, string Name, string Descriptor), JvmByteOrderHandle> _handles = [];

  /// <summary>The handle in a field, or <see langword="null"/> for any other field.</summary>
  public JvmByteOrderHandle? Find((string Owner, string Name, string Descriptor) field) => this._handles.GetValueOrDefault(field);

  /// <summary>The handle whose <see cref="JvmByteOrderHandle.Marker"/> a type is, or <see langword="null"/> for any other type.</summary>
  public JvmByteOrderHandle? Of(IrType type) => this._handles.Values.FirstOrDefault(handle => handle.Marker == type);

  /// <summary>Notes the handles of a class: those made before the first jump of its initializer, which no path leaves out.</summary>
  public void Read(JvmClassFile cls, IReadOnlyList<JvmInstruction> initializer) {
    var straight = initializer.TakeWhile(instruction => !IsJump(instruction.Opcode)).ToList();
    for (var at = 0; at + 3 < straight.Count; ++at)
      if (TryRead(cls, straight, at) is { } made)
        this._handles[made.Field] = made.Handle;
  }

  /// <summary>The instructions of a class initializer, with nothing where it makes the handles.</summary>
  public IReadOnlyList<JvmInstruction> Without(JvmClassFile cls, IReadOnlyList<JvmInstruction> initializer) {
    var kept = initializer.ToArray();
    for (var at = 0; at + 3 < kept.Length; ++at)
      if (TryRead(cls, initializer, at) is { } made && this._handles.ContainsKey(made.Field))
        for (var part = at; part < at + 4; ++part)
          kept[part] = kept[part] with { Opcode = JvmOpcodes.Nop };

    return kept;
  }

  private static bool IsJump(byte opcode)
    => opcode is >= JvmOpcodes.Ifeq and <= JvmOpcodes.Return or JvmOpcodes.Athrow or JvmOpcodes.Ifnull or JvmOpcodes.Ifnonnull or JvmOpcodes.GotoW;

  /// <summary>The four instructions <c>ldc T[].class</c>, <c>getstatic</c> of the order, <c>invokestatic</c> of the factory and <c>putstatic</c> of the field.</summary>
  private static ((string Owner, string Name, string Descriptor) Field, JvmByteOrderHandle Handle)? TryRead(JvmClassFile cls, IReadOnlyList<JvmInstruction> instructions, int at) {
    if (instructions[at].Opcode is not (JvmOpcodes.Ldc or JvmOpcodes.LdcW)
        || !_calls.SequenceEqual([instructions[at + 1].Opcode, instructions[at + 2].Opcode, instructions[at + 3].Opcode]))
      return null;

    var pool = cls.ConstantPool;
    var array = pool.TryGetClassName(instructions[at].Operand1) ?? "";
    var field = pool.TryGetMemberRef(instructions[at + 3].Operand1).GetValueOrDefault();
    var isFixed = cls.Fields.Any(declared => (declared.AccessFlags & JvmAccessFlags.Final) != 0 && field == (cls.ThisClass, declared.Name, declared.Descriptor));
    return isFixed && _arrays.Contains(array) && pool.TryGetMemberRef(instructions[at + 2].Operand1) == _factory
        && _orders.TryGetValue(pool.TryGetMemberRef(instructions[at + 1].Operand1).GetValueOrDefault(), out var isLittle)
      ? (field, new(array[1], isLittle))
      : null;
  }

}
