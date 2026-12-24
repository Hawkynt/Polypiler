using System;
using System.Collections.Generic;
using System.Linq;
using Polypiler.Core.Frontends.Jvm.Bytecode;
using Polypiler.Core.Frontends.Jvm.ClassFile;
using Polypiler.Core.IR;
using JvmMember = (string Owner, string Name, string Descriptor);

namespace Polypiler.Core.Frontends.Jvm.Lowering;

/// <summary>
/// The values <c>&lt;clinit&gt;</c> gives the static arrays of the classes read (#2982). An array global holds one array for
/// the life of its module and is never assigned, so the value is the initializer of the global: listed constants, or a call
/// of a method of the classes with constant arguments. An array stored in any other way has no value here.
/// </summary>
internal sealed class JvmStaticArrays {

  private readonly Dictionary<JvmMember, IrExpr> _listed = [];
  private readonly Dictionary<JvmMember, (JvmMember Maker, IrExpr[] Arguments)> _made = [];

  /// <summary>Reads the static initializers of the classes.</summary>
  /// <param name="classes">The classes.</param>
  /// <param name="diagnostics">Takes the problems of bytecode that cannot be decoded.</param>
  /// <returns>The values found.</returns>
  public static JvmStaticArrays Read(IReadOnlyList<JvmClassFile> classes, List<Diagnostic> diagnostics) {
    var read = new JvmStaticArrays();
    var initializers = new List<(JvmClassFile Class, JvmCodeAttribute Code, IReadOnlyList<JvmInstruction> Instructions)>();
    foreach (var cls in classes)
      if (cls.Methods.FirstOrDefault(m => m.Name == "<clinit>" && m.Descriptor == "()V")?.Code is { Code.Length: > 0 } code
          && JvmBytecodeDecoder.Decode(code.Code, cls.SourceName, diagnostics) is { } insts)
        initializers.Add((cls, code, insts));

    // Code between two stores of a field sees the first value, which no initializer of a global can give.
    var once = initializers.SelectMany(each => each.Instructions.Select(inst => StoredArray(each.Class, inst))).OfType<JvmMember>()
      .GroupBy(member => member).Where(stores => stores.Count() == 1).Select(stores => stores.Key).ToHashSet();
    foreach (var (cls, code, insts) in initializers)
      for (var at = 0; at < insts.Count; ++at)
        if (StoredArray(cls, insts[at]) is { } member && member.Owner == cls.ThisClass && once.Contains(member))
          read.ReadCall(cls, code, insts, at, member);

    foreach (var (cls, code, insts) in initializers)
      for (var at = 1; at < insts.Count; ++at)
        if (ReadListed(cls, insts, at) is { } listed && StoredArray(cls, insts[listed.Store]) is { } member && member.Owner == cls.ThisClass && once.Contains(member)
            && RunsOnce(code, insts, at - 1, listed.Store))
          read._listed[member] = listed.Value;

    return read;
  }

  /// <summary>The initializers of the globals of the arrays whose value was read.</summary>
  /// <param name="methods">The methods of the classes that can be called.</param>
  /// <returns>The initializers by field.</returns>
  public IReadOnlyDictionary<JvmMember, IrExpr> Initializers(IReadOnlyDictionary<JvmMember, JvmMethodRef> methods) {
    var initializers = new Dictionary<JvmMember, IrExpr>(this._listed);
    foreach (var (member, (maker, arguments)) in this._made)
      if (methods.TryGetValue(maker, out var method))
        initializers.Add(member, new IrCall(method.IrName, method.Descriptor.ReturnType.IrType, arguments));

    return initializers;
  }

  /// <summary>
  /// The arrays made by a method that does more than make them. The initializer of a global runs before the module's own,
  /// so a method that reads or writes a static field, or prints, would run at another time than in Java.
  /// </summary>
  /// <param name="module">The module lifted.</param>
  /// <param name="fields">The name of the field and the file of its class, in the order of the globals.</param>
  /// <returns>A diagnostic for each such array.</returns>
  public static IEnumerable<Diagnostic> Effects(IrModule module, IEnumerable<(string Name, string Source)> fields) {
    var made = module.Globals.Zip(fields).Where(each => each.First.Initializer is IrCall).ToList();
    if (made.Count == 0)
      yield break;

    var table = IrEffectQuery.Of(module);
    foreach (var (global, (name, source)) in made) {
      var maker = ((IrCall)global.Initializer!).Function;
      var effects = table.Function(maker);
      if (effects.ReadsEverything || effects.WritesEverything
          || effects.Reads.Concat(effects.Writes).Concat(effects.Volatile).Any(place => place.Kind is not (IrPlaceKind.Elements or IrPlaceKind.Field)))
        yield return JvmFrontend.UnsupportedOpcode.At($"the static array '{name}' is made by '{maker}', which has effects beyond its result", source);
    }
  }

  /// <summary>The array field an instruction stores, or <see langword="null"/>.</summary>
  private static JvmMember? StoredArray(JvmClassFile cls, JvmInstruction inst)
    => inst.Opcode == JvmOpcodes.Putstatic && cls.ConstantPool.TryGetMemberRef(inst.Operand1) is { } member && member.Descriptor.StartsWith('[') ? member : null;

  /// <summary>Reads the call in front of a store, if there is one with constant arguments.</summary>
  private void ReadCall(JvmClassFile cls, JvmCodeAttribute code, IReadOnlyList<JvmInstruction> insts, int store, JvmMember member) {
    if (store == 0 || insts[store - 1].Opcode != JvmOpcodes.Invokestatic || cls.ConstantPool.TryGetMemberRef(insts[store - 1].Operand1) is not { } maker
        || JvmDescriptor.TryParseMethod(maker.Descriptor) is not { } descriptor)
      return;

    var first = store - 1 - descriptor.Parameters.Count;
    if (first < 0)
      return;

    var arguments = new IrExpr[descriptor.Parameters.Count];
    for (var i = 0; i < arguments.Length; ++i) {
      if (!TryReadTypedConst(insts[first + i], descriptor.Parameters[i].IrType, cls.ConstantPool, out var argument))
        return;

      arguments[i] = argument!;
    }

    if (RunsOnce(code, insts, first, store))
      this._made[member] = (maker, arguments);
  }

  /// <summary>
  /// Whether the instructions from <paramref name="first"/> to <paramref name="last"/> run exactly once whenever the
  /// initializer ends normally: no jump leads into them, over them or back before them, nothing returns before them, and no
  /// exception handler goes on after them.
  /// </summary>
  private static bool RunsOnce(JvmCodeAttribute code, IReadOnlyList<JvmInstruction> insts, int first, int last) {
    var (start, end) = (insts[first].Offset, insts[last].Offset);
    return !code.ExceptionTable.Any(range => range.StartPc <= end && range.EndPc > start)
      && !insts.Any(inst => inst.Offset < start && inst.Opcode == JvmOpcodes.Return
        || Targets(inst).Any(target => inst.Offset < start ? target > start : target <= end));
  }

  private static IEnumerable<int> Targets(JvmInstruction inst) => inst.Opcode switch {
    >= JvmOpcodes.Ifeq and <= JvmOpcodes.Goto or JvmOpcodes.Ifnull or JvmOpcodes.Ifnonnull or JvmOpcodes.GotoW => [inst.Operand1],
    JvmOpcodes.Tableswitch or JvmOpcodes.Lookupswitch => [inst.Operand1, .. inst.SwitchTargets!],
    _ => []
  };

  /// <summary>
  /// A new array of a constant length with the constants stored in it, by the instruction that makes it: the value, and the
  /// index of the first instruction after it.
  /// </summary>
  private static (int Store, IrExpr Value)? ReadListed(JvmClassFile cls, IReadOnlyList<JvmInstruction> insts, int at) {
    if (insts[at].Opcode is not (JvmOpcodes.Newarray or JvmOpcodes.Anewarray)
        || !TryReadIntConst(insts[at - 1], cls.ConstantPool, out var length) || length < 0)
      return null;

    var arrayType = insts[at].Opcode == JvmOpcodes.Newarray
      ? JvmMethodLifter.MapNewArrayType(insts[at].Operand1)
      : cls.ConstantPool.TryGetClassName(insts[at].Operand1) == "java/lang/String"
        ? IrType.Array(IrType.String)
        : null;
    if (arrayType?.Element is not { } elemType)
      return null;

    var elements = new Dictionary<int, IrExpr>();
    var j = at + 1;
    while (j + 3 < insts.Count && insts[j].Opcode == JvmOpcodes.Dup
        && TryReadIntConst(insts[j + 1], cls.ConstantPool, out var elemIdx)
        && elemIdx >= 0 && elemIdx < length
        && TryReadTypedConst(insts[j + 2], elemType, cls.ConstantPool, out var elemExpr)
        && insts[j + 3].Opcode is >= JvmOpcodes.Iastore and <= JvmOpcodes.Sastore) {
      elements[elemIdx] = elemExpr!;
      j += 4;
    }

    while (TryReadDecodedElements(cls, insts, j, elemType) is { } decoded && decoded.Start + decoded.Elements.Length <= length) {
      for (var i = 0; i < decoded.Elements.Length; ++i)
        elements[decoded.Start + i] = decoded.Elements[i];

      j += 3;
    }

    if (j >= insts.Count)
      return null;

    if (elements.Count == 0 && elemType.IsNumeric)
      return (j, new IrNewArray(arrayType, new IrConst(IrType.I32, length)));

    // A compiler may leave out the stores of zeros; the value of a String without one is the empty text here, not null.
    IrExpr missing = elemType.IsString ? new IrStrConst("") : new IrConst(elemType, 0);
    return (j, new IrIntrinsic(IrIntrinsicOp.ArrayOf, arrayType, [.. Enumerable.Range(0, length).Select(i => elements.GetValueOrDefault(i, missing))]));
  }

  /// <summary>
  /// Elements of a table that Polypiler's JVM backend decodes from a string constant (#2969): the position of the
  /// first, the text and the call of the decoder. A character holds 8 or 16 bits, two hold 32 and four 64, the high one first.
  /// </summary>
  private static (int Start, IrExpr[] Elements)? TryReadDecodedElements(JvmClassFile cls, IReadOnlyList<JvmInstruction> insts, int at, IrType element) {
    var pool = cls.ConstantPool;
    if (at + 2 >= insts.Count
        || !TryReadIntConst(insts[at], pool, out var start) || start < 0
        || EntryOf(pool, insts[at + 1], JvmConstantTag.String) is not { } constant
        || insts[at + 2].Opcode != JvmOpcodes.Invokestatic
        || pool.TryGetMemberRef(insts[at + 2].Operand1) is not { } decoder
        || decoder.Owner != cls.ThisClass || !decoder.Name.StartsWith("$table_", StringComparison.Ordinal))
      return null;

    var units = element.Kind switch { IrTypeKind.I64 => 4, IrTypeKind.I32 => 2, _ => 1 };
    var text = pool.TryGetUtf8(constant.Index1)!;
    return text.Length % units == 0
      ? (start, [.. text.Chunk(units).Select(characters => new IrConst(element, IrOperators.Wrap(element, characters.Aggregate(0L, (bits, unit) => (bits << 16) | unit))))])
      : null;
  }

  /// <summary>The constant a <c>ldc</c> pushes; the operand of any other instruction is no index of a constant.</summary>
  private static JvmCpEntry? EntryOf(JvmConstantPool pool, JvmInstruction inst, JvmConstantTag tag)
    => inst.Opcode is JvmOpcodes.Ldc or JvmOpcodes.LdcW or JvmOpcodes.Ldc2W && pool.GetEntry(inst.Operand1) is { } entry && entry.Tag == tag ? entry : null;

  private static bool TryReadIntConst(JvmInstruction inst, JvmConstantPool pool, out int value) {
    if (inst.Opcode is >= JvmOpcodes.IconstM1 and <= JvmOpcodes.Iconst5) {
      value = inst.Opcode - JvmOpcodes.Iconst0;
      return true;
    }

    if (inst.Opcode is JvmOpcodes.Bipush or JvmOpcodes.Sipush) {
      value = inst.Operand1;
      return true;
    }

    if (EntryOf(pool, inst, JvmConstantTag.Integer) is { } entry) {
      value = (int)entry.IntValue;
      return true;
    }

    value = 0;
    return false;
  }

  private static bool TryReadTypedConst(JvmInstruction inst, IrType elemType, JvmConstantPool pool, out IrExpr? expr) {
    expr = elemType.Kind switch {
      IrTypeKind.String => EntryOf(pool, inst, JvmConstantTag.String) is { } s ? new IrStrConst(pool.TryGetUtf8(s.Index1)!) : null,
      IrTypeKind.I64 => inst.Opcode is JvmOpcodes.Lconst0 or JvmOpcodes.Lconst1
        ? new IrConst(IrType.I64, inst.Opcode - JvmOpcodes.Lconst0)
        : EntryOf(pool, inst, JvmConstantTag.Long) is { } l ? new IrConst(IrType.I64, l.IntValue) : null,
      IrTypeKind.F32 => inst.Opcode is >= JvmOpcodes.Fconst0 and <= JvmOpcodes.Fconst2
        ? new IrConst(IrType.F32, IrOperators.Bits(IrType.F32, inst.Opcode - JvmOpcodes.Fconst0))
        : EntryOf(pool, inst, JvmConstantTag.Float) is { } f ? new IrConst(IrType.F32, IrOperators.Bits(IrType.F32, f.FloatValue)) : null,
      IrTypeKind.F64 => inst.Opcode is JvmOpcodes.Dconst0 or JvmOpcodes.Dconst1
        ? new IrConst(IrType.F64, IrOperators.Bits(IrType.F64, inst.Opcode - JvmOpcodes.Dconst0))
        : EntryOf(pool, inst, JvmConstantTag.Double) is { } d ? new IrConst(IrType.F64, IrOperators.Bits(IrType.F64, d.FloatValue)) : null,
      _ => TryReadIntConst(inst, pool, out var iv) ? new IrConst(elemType, IrOperators.Wrap(elemType, iv)) : null
    };
    return expr is not null;
  }

}
