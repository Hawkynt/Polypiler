using System;
using System.Buffers.Binary;
using System.Collections.Generic;
using System.Linq;
using Polypiler.Core.Backends.Jvm.ClassFile;

namespace Polypiler.Core.Backends.Jvm.Bytecode;

/// <summary>A symbolic jump or exception-handler target within a <see cref="JvmCodeBuilder"/>.</summary>
internal sealed class JvmLabel {

  internal bool IsBranchTarget { get; set; }
  internal bool IsThisUninitialized { get; set; }
  internal VType[]? ExpectedStack { get; set; }
  internal int InstructionIndex { get; set; } = -1;

}

/// <summary>
/// Two-pass symbolic JVM bytecode builder that tracks exact operand-stack types, computes exact
/// <c>max_stack</c> and <c>max_locals</c>, prunes unreachable code after unconditional transfers,
/// patches branch and switch offsets (with 4-byte alignment), writes a jump that 16 bits do not reach
/// in its long form (JVMS §6.5 <c>goto_w</c>, #2988), and emits verifier-clean JVMS §4.7.4
/// <c>StackMapTable</c> (<c>full_frame</c>) entries for every branch target and exception handler. A local has no type
/// in a frame before every path wrote it, and a zero to start with only where a path reads it before that (#3119).
/// </summary>
internal sealed partial class JvmCodeBuilder {

  private readonly ConstantPool _pool;
  private readonly List<VType> _paramTypes;
  private readonly List<(int Slot, VType Type)> _allocatedLocals = [];
  private readonly List<Instruction> _instructions = [];
  private readonly List<JvmLabel> _labels = [];
  private readonly List<(JvmLabel Start, JvmLabel End, JvmLabel Handler, ushort CatchType)> _exceptions = [];
  private readonly List<VType> _stack = [];
  private readonly Dictionary<int, (bool IsThisUninitialized, VType[] Stack)> _conditions = [];
  private ushort _nextLocalSlot;
  private int _maxStack;
  private bool _reachable = true;
  private bool _thisUninitialized;

  /// <summary>Initializes a method bytecode builder with the method's parameter verification types.</summary>
  public JvmCodeBuilder(ConstantPool pool, IReadOnlyList<VType> paramTypes, bool isConstructor = false) {
    this._pool = pool;
    this._paramTypes = [.. paramTypes];
    this._thisUninitialized = isConstructor;
    foreach (var param in paramTypes)
      this._nextLocalSlot = (ushort)(this._nextLocalSlot + param.Slots);
  }

  /// <summary>The constant pool backing this method builder.</summary>
  public ConstantPool Pool => this._pool;

  /// <summary>Whether control can currently reach the emission cursor.</summary>
  public bool IsReachable => this._reachable;

  /// <summary>Allocates a typed local-variable slot. A read that comes before the first write gives the zero of the type.</summary>
  public ushort AllocateLocal(VType type) {
    var slot = this._nextLocalSlot;
    this._allocatedLocals.Add((slot, type));
    this._nextLocalSlot = (ushort)(this._nextLocalSlot + type.Slots);
    return slot;
  }

  /// <summary>Defines a new symbolic label.</summary>
  public JvmLabel DefineLabel() {
    var label = new JvmLabel();
    this._labels.Add(label);
    return label;
  }

  /// <summary>Binds a label at the current instruction index, restoring or merging stack state.</summary>
  public void MarkLabel(JvmLabel label) {
    if (label.ExpectedStack is { } expected) {
      if (this._reachable) {
        for (var i = 0; i < expected.Length; ++i)
          this._stack[i] = this.MergeVType(this._stack[i], expected[i]);
        label.ExpectedStack = [.. this._stack];
      } else {
        this._reachable = true;
        this._stack.Clear();
        this._stack.AddRange(expected);
        this.UpdateMaxStack();
      }
    }

    label.InstructionIndex = this._instructions.Count;
  }

  /// <summary>Binds an exception handler entry label with the caught exception on the operand stack.</summary>
  public void MarkHandler(JvmLabel label, ushort catchTypeCpIndex) {
    var exType = VType.Object(catchTypeCpIndex == 0 ? this._pool.AddClass("java/lang/Throwable") : catchTypeCpIndex);
    label.IsBranchTarget = true;
    label.IsThisUninitialized = this._thisUninitialized;
    label.ExpectedStack = [exType];
    this._reachable = true;
    this._stack.Clear();
    this._stack.Add(exType);
    this.UpdateMaxStack();
    label.InstructionIndex = this._instructions.Count;
  }

  /// <summary>Records an exception handler table range covering <c>[start, end)</c>.</summary>
  public void AddExceptionRange(JvmLabel start, JvmLabel end, JvmLabel handler, ushort catchTypeCpIndex)
    => this._exceptions.Add((start, end, handler, catchTypeCpIndex));

  /// <summary>Emits the shortest instruction pushing a 32-bit integer constant.</summary>
  public void EmitConstInt(int value) {
    if (!this._reachable)
      return;

    if (value is >= -1 and <= 5)
      this.Append(Instruction.Op((JvmOpcode)((int)JvmOpcode.Iconst0 + value)));
    else if (value is >= sbyte.MinValue and <= sbyte.MaxValue)
      this.Append(Instruction.U1(JvmOpcode.Bipush, (byte)(sbyte)value));
    else if (value is >= short.MinValue and <= short.MaxValue)
      this.Append(Instruction.U2(JvmOpcode.Sipush, (ushort)(short)value));
    else
      this.EmitLdcIndex(this._pool.AddInteger(value));

    this.Push(VType.Int);
  }

  /// <summary>Emits the shortest instruction pushing a 64-bit integer constant.</summary>
  public void EmitConstLong(long value) {
    if (!this._reachable)
      return;

    if (value == 0L)
      this.Append(Instruction.Op(JvmOpcode.Lconst0));
    else if (value == 1L)
      this.Append(Instruction.Op(JvmOpcode.Lconst1));
    else
      this.Append(Instruction.U2(JvmOpcode.Ldc2W, this._pool.AddLong(value)));

    this.Push(VType.Long);
  }

  /// <summary>Emits the shortest instruction pushing a 32-bit float constant from its exact IEEE 754 bits.</summary>
  public void EmitConstFloatBits(int bits) {
    if (!this._reachable)
      return;

    if (bits == 0)
      this.Append(Instruction.Op(JvmOpcode.Fconst0));
    else if (bits == 0x3F800000)
      this.Append(Instruction.Op(JvmOpcode.Fconst1));
    else if (bits == 0x40000000)
      this.Append(Instruction.Op(JvmOpcode.Fconst2));
    else
      this.EmitLdcIndex(this._pool.AddFloatBits(bits));

    this.Push(VType.Float);
  }

  /// <summary>Emits the shortest instruction pushing a 64-bit double constant from its exact IEEE 754 bits.</summary>
  public void EmitConstDoubleBits(long bits) {
    if (!this._reachable)
      return;

    if (bits == 0L)
      this.Append(Instruction.Op(JvmOpcode.Dconst0));
    else if (bits == 0x3FF0000000000000L)
      this.Append(Instruction.Op(JvmOpcode.Dconst1));
    else
      this.Append(Instruction.U2(JvmOpcode.Ldc2W, this._pool.AddDoubleBits(bits)));

    this.Push(VType.Double);
  }

  /// <summary>Emits <c>ldc</c>/<c>ldc_w</c> for a string literal, or the read of its field where a constant does not hold it (#3029).</summary>
  public void EmitConstString(string value) {
    if (!this._reachable)
      return;

    var type = VType.Object(this._pool.AddClass("java/lang/String"));
    if (this._pool.LongTexts is { } texts && JvmLongTexts.IsLong(value)) {
      this.EmitStaticField(JvmOpcode.Getstatic, texts.Owner, texts.FieldOf(value), JvmLongTexts.Descriptor, type);
      return;
    }

    this.EmitLdcIndex(this._pool.AddString(value));
    this.Push(type);
  }

  /// <summary>Emits <c>ldc</c>/<c>ldc_w</c> of a class literal, such as <c>int[].class</c> for the descriptor <c>[I</c>.</summary>
  /// <param name="internalName">The internal name of the class, or the descriptor of an array class.</param>
  public void EmitConstClass(string internalName) {
    if (!this._reachable)
      return;

    this.EmitLdcIndex(this._pool.AddClass(internalName));
    this.Push(VType.Object(this._pool.AddClass("java/lang/Class")));
  }

  /// <summary>Emits <c>aconst_null</c>.</summary>
  public void EmitNull() {
    if (!this._reachable)
      return;

    this.Append(Instruction.Op(JvmOpcode.AconstNull));
    this.Push(VType.Null);
  }

  /// <summary>Emits a local-variable load instruction for the given slot and verification type.</summary>
  public void EmitLoad(ushort slot, VType type) {
    if (!this._reachable)
      return;

    var effectiveType = slot == 0 && this._thisUninitialized ? VType.UninitializedThis : type;
    this.Append(LoadOf(slot, effectiveType));
    this.Push(effectiveType);
  }

  /// <summary>Emits a local-variable store instruction for the given slot and verification type.</summary>
  public void EmitStore(ushort slot, VType type) {
    if (!this._reachable)
      return;

    this.Pop(1);
    this.Append(StoreOf(slot, type));
  }

  /// <summary>Emits <c>iinc</c>, which adds a constant to an <c>int</c> in a slot, in its <c>wide</c> form where a byte cannot hold the slot or the constant (#3308).</summary>
  public void EmitIncrement(ushort slot, short amount) {
    if (this._reachable)
      this.Append(Instruction.Increment(slot, amount));
  }

  /// <summary>Emits a simple 1-byte opcode with explicit stack pop/push effects.</summary>
  public void EmitOp(JvmOpcode opcode, int popCount, VType? pushType = null) {
    if (!this._reachable)
      return;

    this.Pop(popCount);
    this.Append(Instruction.Op(opcode));
    if (pushType is { } pushed)
      this.Push(pushed);
  }

  /// <summary>Emits <c>dup</c> (1-slot top value) or <c>dup2</c> (2-slot top value).</summary>
  public void EmitDup() {
    if (!this._reachable)
      return;

    var top = this._stack[^1];
    this.Append(Instruction.Op(top.Slots == 2 ? JvmOpcode.Dup2 : JvmOpcode.Dup));
    this.Push(top);
  }

  /// <summary>Emits <c>dup2</c> for the two values on top, each of one slot, such as an array and an index (#3530).</summary>
  public void EmitDupPair() {
    if (!this._reachable)
      return;

    var (below, top) = (this._stack[^2], this._stack[^1]);
    this.Append(Instruction.Op(JvmOpcode.Dup2));
    this.Push(below);
    this.Push(top);
  }

  /// <summary>Copies the top value below the two one-slot values under it (#3530): <c>dup_x2</c>, or <c>dup2_x2</c> where it has two slots.</summary>
  public void EmitDupBelowPair() {
    if (!this._reachable)
      return;

    var top = this._stack[^1];
    this.Append(Instruction.Op(top.Slots == 2 ? JvmOpcode.Dup2X2 : JvmOpcode.DupX2));
    this._stack.Insert(this._stack.Count - 3, top);
    this.UpdateMaxStack();
  }

  /// <summary>Emits <c>pop</c> (1-slot top value) or <c>pop2</c> (2-slot top value).</summary>
  public void EmitPop() {
    if (!this._reachable)
      return;

    var top = this._stack[^1];
    this.Pop(1);
    this.Append(Instruction.Op(top.Slots == 2 ? JvmOpcode.Pop2 : JvmOpcode.Pop));
  }

  /// <summary>Emits a return instruction and marks subsequent code unreachable.</summary>
  public void EmitReturn(JvmOpcode opcode) {
    if (!this._reachable)
      return;

    if (opcode != JvmOpcode.Return)
      this.Pop(1);
    this.Append(Instruction.Op(opcode));
    this._reachable = false;
    this._stack.Clear();
  }

  /// <summary>Emits <c>athrow</c> and marks subsequent code unreachable.</summary>
  public void EmitAthrow() {
    if (!this._reachable)
      return;

    this.Pop(1);
    this.Append(Instruction.Op(JvmOpcode.Athrow));
    this._reachable = false;
    this._stack.Clear();
  }

  /// <summary>Emits an unconditional <c>goto</c> to <paramref name="target"/> and marks subsequent code unreachable.</summary>
  public void EmitGoto(JvmLabel target) {
    if (!this._reachable)
      return;

    this.RecordBranchTarget(target);
    this.Append(Instruction.Branch(JvmOpcode.Goto, target));
    this._reachable = false;
    this._stack.Clear();
  }

  /// <summary>Emits a conditional branch opcode (<c>ifeq</c>, <c>if_icmp*</c>, <c>if_acmp*</c>, <c>ifnull</c>, etc.).</summary>
  public void EmitBranch(JvmOpcode opcode, JvmLabel target) {
    if (!this._reachable)
      return;

    var popCount = opcode is >= JvmOpcode.IfIcmpeq and <= JvmOpcode.IfAcmpne ? 2 : 1;
    this.Pop(popCount);
    this.RecordBranchTarget(target);
    this._conditions.Add(this._instructions.Count, (this._thisUninitialized, [.. this._stack]));
    this.Append(Instruction.Branch(opcode, target));
  }

  /// <summary>Emits a <c>tableswitch</c> instruction and marks subsequent code unreachable.</summary>
  public void EmitTableSwitch(JvmLabel defaultTarget, int low, IReadOnlyList<JvmLabel> targets) {
    if (!this._reachable)
      return;

    this.Pop(1);
    this.RecordBranchTarget(defaultTarget);
    foreach (var target in targets)
      this.RecordBranchTarget(target);

    this.Append(Instruction.TableSwitch(defaultTarget, low, [.. targets]));
    this._reachable = false;
    this._stack.Clear();
  }

  /// <summary>Emits a <c>lookupswitch</c> instruction (pairs sorted ascending by key) and marks subsequent code unreachable.</summary>
  public void EmitLookupSwitch(JvmLabel defaultTarget, IReadOnlyList<(int Key, JvmLabel Target)> pairs) {
    if (!this._reachable)
      return;

    this.Pop(1);
    var sorted = pairs.OrderBy(p => p.Key).ToArray();
    this.RecordBranchTarget(defaultTarget);
    foreach (var (_, target) in sorted)
      this.RecordBranchTarget(target);

    this.Append(Instruction.LookupSwitch(defaultTarget, sorted));
    this._reachable = false;
    this._stack.Clear();
  }

  /// <summary>Emits <c>getstatic</c> or <c>putstatic</c>.</summary>
  public void EmitStaticField(JvmOpcode opcode, string owner, string name, string descriptor, VType fieldType) {
    if (!this._reachable)
      return;

    var index = this._pool.AddFieldref(owner, name, descriptor);
    if (opcode == JvmOpcode.Putstatic)
      this.Pop(1);
    this.Append(Instruction.U2(opcode, index));
    if (opcode == JvmOpcode.Getstatic)
      this.Push(fieldType);
  }

  /// <summary>Emits <c>getfield</c> or <c>putfield</c>.</summary>
  public void EmitField(JvmOpcode opcode, string owner, string name, string descriptor, VType fieldType) {
    if (!this._reachable)
      return;

    var index = this._pool.AddFieldref(owner, name, descriptor);
    this.Pop(opcode == JvmOpcode.Putfield ? 2 : 1);
    this.Append(Instruction.U2(opcode, index));
    if (opcode == JvmOpcode.Getfield)
      this.Push(fieldType);
  }

  /// <summary>Emits <c>invokestatic</c>, <c>invokevirtual</c>, or <c>invokespecial</c>.</summary>
  public void EmitInvoke(JvmOpcode opcode, string owner, string name, string descriptor, int argCount, VType? returnType = null) {
    if (!this._reachable)
      return;

    var index = this._pool.AddMethodref(owner, name, descriptor);
    var pops = opcode == JvmOpcode.Invokestatic ? argCount : argCount + 1;
    if (this._thisUninitialized && opcode == JvmOpcode.Invokespecial && name == "<init>"
        && this._stack[this._stack.Count - pops].Tag == VType.UninitializedThisTag)
      this._thisUninitialized = false;

    this.Pop(pops);
    this.Append(Instruction.U2(opcode, index));
    if (returnType is { } ret)
      this.Push(ret);
  }

  /// <summary>Emits <c>invokeinterface</c> with a <c>CONSTANT_InterfaceMethodref_info</c> entry.</summary>
  public void EmitInvokeInterface(string owner, string name, string descriptor, int argCount, int argSlots, VType? returnType = null) {
    if (!this._reachable)
      return;

    var index = this._pool.AddInterfaceMethodref(owner, name, descriptor);
    this.Pop(argCount + 1);
    this.Append(Instruction.InvokeInterface(index, (byte)(argSlots + 1)));
    if (returnType is { } ret)
      this.Push(ret);
  }

  /// <summary>Emits <c>instanceof</c> for an internal class or interface name.</summary>
  public void EmitInstanceOf(string internalClassName) {
    if (!this._reachable)
      return;

    var classIdx = this._pool.AddClass(internalClassName);
    this.Pop(1);
    this.Append(Instruction.U2(JvmOpcode.Instanceof, classIdx));
    this.Push(VType.Int);
  }

  /// <summary>Widens the tracked verification type of the top stack entry without emitting bytecode (for upcast merges).</summary>
  public void CoerceStackTop(VType targetType) {
    if (this._reachable && this._stack.Count > 0)
      this._stack[^1] = targetType;
  }

  /// <summary>
  /// Moves every entry of the operand stack into a local variable of its own, the top first. The object under
  /// construction has its place in local 0 already and is only popped (JVMS 4.10.1.9 lets nobody copy it into a typed local).
  /// </summary>
  /// <returns>The locals in the order <see cref="RestoreStack"/> loads them; empty when nothing was on the stack.</returns>
  public IReadOnlyList<(ushort Slot, VType Type)> SpillStack() {
    var spilled = new List<(ushort Slot, VType Type)>(this._stack.Count);
    while (this._stack.Count > 0) {
      var type = this._stack[^1];
      if (type.Tag == VType.UninitializedThisTag) {
        this.EmitPop();
        spilled.Add((0, type));
        continue;
      }

      var slot = this.AllocateLocal(type);
      this.EmitStore(slot, type);
      spilled.Add((slot, type));
    }

    spilled.Reverse();
    return spilled;
  }

  /// <summary>Loads what <see cref="SpillStack"/> moved away, in its order.</summary>
  /// <param name="spilled">The locals it gave.</param>
  public void RestoreStack(IReadOnlyList<(ushort Slot, VType Type)> spilled) {
    foreach (var (slot, type) in spilled)
      this.EmitLoad(slot, type);
  }

  /// <summary>Emits <c>new</c> for an internal class name.</summary>
  public void EmitNew(string internalClassName) {
    if (!this._reachable)
      return;

    var classIdx = this._pool.AddClass(internalClassName);
    this.Append(Instruction.U2(JvmOpcode.New, classIdx));
    this.Push(VType.Object(classIdx));
  }

  /// <summary>Emits <c>newarray</c> for a primitive array type.</summary>
  public void EmitNewPrimitiveArray(JvmArrayType arrayType, string arrayDescriptor) {
    if (!this._reachable)
      return;

    this.Pop(1);
    this.Append(Instruction.U1(JvmOpcode.Newarray, (byte)arrayType));
    this.Push(VType.Object(this._pool.AddClass(arrayDescriptor)));
  }

  /// <summary>Emits <c>anewarray</c> for a reference array type.</summary>
  public void EmitNewObjectArray(string elementInternalName, string arrayDescriptor) {
    if (!this._reachable)
      return;

    this.Pop(1);
    this.Append(Instruction.U2(JvmOpcode.Anewarray, this._pool.AddClass(elementInternalName)));
    this.Push(VType.Object(this._pool.AddClass(arrayDescriptor)));
  }

  /// <summary>Emits <c>checkcast</c> to an internal class name.</summary>
  public void EmitCheckCast(string internalClassName) {
    if (!this._reachable)
      return;

    var classIdx = this._pool.AddClass(internalClassName);
    this.Pop(1);
    this.Append(Instruction.U2(JvmOpcode.Checkcast, classIdx));
    this.Push(VType.Object(classIdx));
  }

  /// <summary>Finalizes the method body, laying out offsets, patching jumps, and building the <c>StackMapTable</c>.</summary>
  public JvmMethodCode Build() {
    var assignment = new LocalAssignment(this);
    var prologue = this.BuildPrologue(assignment, out var prologueStack);
    var hasZeroTarget = prologue.Count == 0 && this._labels.Any(l => l.IsBranchTarget && l.InstructionIndex == 0);
    if (hasZeroTarget)
      prologue.Add(Instruction.Op(JvmOpcode.Nop));

    var shift = prologue.Count;
    var all = new List<Instruction>(shift + this._instructions.Count);
    all.AddRange(prologue);
    all.AddRange(this._instructions);

    var offsets = LayOut(all, shift);
    var bytecode = new byte[offsets[^1]];
    for (var i = 0; i < all.Count; ++i)
      all[i].Write(bytecode, offsets[i], label => offsets[label.InstructionIndex + shift]);

    var exceptions = new List<JvmExceptionEntry>();
    foreach (var (start, end, handler, catchType) in this._exceptions) {
      var startPc = offsets[start.InstructionIndex + shift];
      var endPc = offsets[end.InstructionIndex + shift];
      var handlerPc = offsets[handler.InstructionIndex + shift];
      if (endPc > startPc)
        exceptions.Add(new JvmExceptionEntry((ushort)startPc, (ushort)endPc, (ushort)handlerPc, catchType));
    }

    var framesByOffset = new SortedDictionary<int, (VType[] Locals, VType[] Stack)>();
    foreach (var label in this._labels) {
      if (!label.IsBranchTarget || label.ExpectedStack is null || label.InstructionIndex < 0)
        continue;

      var targetPc = offsets[label.InstructionIndex + shift];
      if (targetPc > 0 && targetPc < bytecode.Length)
        framesByOffset[targetPc] = (LocalsAt(label.InstructionIndex, label.IsThisUninitialized), label.ExpectedStack);
    }

    // The opposite condition of a long form jumps to the next instruction. A label there has merged this stack already.
    foreach (var (index, (isThisUninitialized, stack)) in this._conditions)
      if (all[index + shift].IsLongCondition)
        framesByOffset.TryAdd(offsets[index + shift + 1], (LocalsAt(index + 1, isThisUninitialized), stack));

    var frames = framesByOffset.Select(kvp => new JvmStackMapFrame(kvp.Key, kvp.Value.Locals, kvp.Value.Stack)).ToList();
    var maxStack = (ushort)Math.Max(this._maxStack, prologueStack);
    return new JvmMethodCode(maxStack, this._nextLocalSlot, bytecode, exceptions, frames);

    VType[] LocalsAt(int index, bool isThisUninitialized) {
      var locals = new List<VType>(this._paramTypes);
      if (isThisUninitialized)
        locals[0] = VType.UninitializedThis;

      var end = locals.Count;
      for (var i = 0; i < this._allocatedLocals.Count; ++i) {
        var type = this._allocatedLocals[i].Type;
        if (assignment.IsAssignedAt(index, i)) {
          locals.Add(type);
          end = locals.Count;
        } else {
          locals.AddRange(Enumerable.Repeat(VType.Top, type.Slots));
        }
      }

      // What follows the last type is top without being written (JVMS §4.10.1.4).
      return [.. locals.Take(end)];
    }
  }

  /// <summary>
  /// The offset of every instruction and of the end. A jump that 16 bits do not reach gets its long form, which moves
  /// what follows it, until every jump reaches its target; a long form stays, so the passes end.
  /// </summary>
  private static int[] LayOut(List<Instruction> all, int shift) {
    var offsets = new int[all.Count + 1];
    bool changed;
    do {
      for (var i = 0; i < all.Count; ++i)
        offsets[i + 1] = offsets[i] + all[i].SizeAt(offsets[i]);

      changed = false;
      for (var i = 0; i < all.Count; ++i)
        if (all[i].ShortTarget is { } target && offsets[target.InstructionIndex + shift] - offsets[i] is < short.MinValue or > short.MaxValue) {
          all[i] = all[i].ToLong();
          changed = true;
        }
    } while (changed);

    return offsets;
  }

  /// <summary>The zeros of the locals a path reads before it writes them.</summary>
  private List<Instruction> BuildPrologue(LocalAssignment assignment, out int prologueStack) {
    var list = new List<Instruction>();
    prologueStack = 0;
    for (var i = 0; i < this._allocatedLocals.Count; ++i) {
      if (!assignment.IsReadBeforeWrite(i))
        continue;

      var (slot, type) = this._allocatedLocals[i];
      var (constOp, storeOp, compactStore, slots) = type.Tag switch {
        VType.IntegerTag => (JvmOpcode.Iconst0, JvmOpcode.Istore, JvmOpcode.Istore0, 1),
        VType.LongTag => (JvmOpcode.Lconst0, JvmOpcode.Lstore, JvmOpcode.Lstore0, 2),
        VType.FloatTag => (JvmOpcode.Fconst0, JvmOpcode.Fstore, JvmOpcode.Fstore0, 1),
        VType.DoubleTag => (JvmOpcode.Dconst0, JvmOpcode.Dstore, JvmOpcode.Dstore0, 2),
        _ => (JvmOpcode.AconstNull, JvmOpcode.Astore, JvmOpcode.Astore0, 1)
      };
      list.Add(Instruction.Op(constOp));
      list.Add(MakeLocalInstruction(storeOp, compactStore, (ushort)slot));
      if (slots > prologueStack)
        prologueStack = slots;
    }

    return list;
  }

  private void EmitLdcIndex(ushort index) {
    if (index <= 255)
      this.Append(Instruction.U1(JvmOpcode.Ldc, (byte)index));
    else
      this.Append(Instruction.U2(JvmOpcode.LdcW, index));
  }

  private static Instruction LoadOf(ushort slot, VType type) => type.Tag switch {
    VType.IntegerTag => MakeLocalInstruction(JvmOpcode.Iload, JvmOpcode.Iload0, slot),
    VType.LongTag => MakeLocalInstruction(JvmOpcode.Lload, JvmOpcode.Lload0, slot),
    VType.FloatTag => MakeLocalInstruction(JvmOpcode.Fload, JvmOpcode.Fload0, slot),
    VType.DoubleTag => MakeLocalInstruction(JvmOpcode.Dload, JvmOpcode.Dload0, slot),
    _ => MakeLocalInstruction(JvmOpcode.Aload, JvmOpcode.Aload0, slot)
  };

  private static Instruction StoreOf(ushort slot, VType type) => type.Tag switch {
    VType.IntegerTag => MakeLocalInstruction(JvmOpcode.Istore, JvmOpcode.Istore0, slot),
    VType.LongTag => MakeLocalInstruction(JvmOpcode.Lstore, JvmOpcode.Lstore0, slot),
    VType.FloatTag => MakeLocalInstruction(JvmOpcode.Fstore, JvmOpcode.Fstore0, slot),
    VType.DoubleTag => MakeLocalInstruction(JvmOpcode.Dstore, JvmOpcode.Dstore0, slot),
    _ => MakeLocalInstruction(JvmOpcode.Astore, JvmOpcode.Astore0, slot)
  };

  private static Instruction MakeLocalInstruction(JvmOpcode baseOp, JvmOpcode compactBase, ushort slot)
    => slot <= 3
      ? Instruction.Op((JvmOpcode)((int)compactBase + slot))
      : slot <= 255
        ? Instruction.U1(baseOp, (byte)slot)
        : Instruction.WideLocal(baseOp, slot);

  private void Append(Instruction instruction) => this._instructions.Add(instruction);

  private void Push(VType type) {
    this._stack.Add(type);
    this.UpdateMaxStack();
  }

  private void Pop(int count) {
    for (var i = 0; i < count; ++i)
      this._stack.RemoveAt(this._stack.Count - 1);
  }

  private void UpdateMaxStack() {
    var words = 0;
    foreach (var item in this._stack)
      words += item.Slots;
    if (words > this._maxStack)
      this._maxStack = words;
  }

  private void RecordBranchTarget(JvmLabel target) {
    target.IsBranchTarget = true;
    if (this._thisUninitialized)
      target.IsThisUninitialized = true;

    if (target.ExpectedStack is null) {
      target.ExpectedStack = [.. this._stack];
    } else {
      for (var i = 0; i < target.ExpectedStack.Length; ++i)
        target.ExpectedStack[i] = this.MergeVType(target.ExpectedStack[i], this._stack[i]);
    }
  }

  private VType MergeVType(VType a, VType b) {
    if (a == b)
      return a;
    if (a.Tag == VType.NullTag)
      return b;
    if (b.Tag == VType.NullTag)
      return a;

    return VType.Object(this._pool.AddClass("java/lang/Object"));
  }

  private readonly struct Instruction {

    private readonly JvmOpcode _opcode;
    private readonly byte _kind;
    private readonly ushort _operand;
    private readonly JvmLabel? _target;
    private readonly int _low;
    private readonly JvmLabel[]? _tableTargets;
    private readonly (int Key, JvmLabel Target)[]? _lookupPairs;

    private Instruction(JvmOpcode opcode, byte kind, ushort operand = 0, JvmLabel? target = null, int low = 0, JvmLabel[]? tableTargets = null, (int, JvmLabel)[]? lookupPairs = null) {
      this._opcode = opcode;
      this._kind = kind;
      this._operand = operand;
      this._target = target;
      this._low = low;
      this._tableTargets = tableTargets;
      this._lookupPairs = lookupPairs;
    }

    public static Instruction Op(JvmOpcode op) => new(op, 0);
    public static Instruction U1(JvmOpcode op, byte arg) => new(op, 1, arg);
    public static Instruction U2(JvmOpcode op, ushort arg) => new(op, 2, arg);
    public static Instruction WideLocal(JvmOpcode op, ushort slot) => new(op, 3, slot);
    public static Instruction Branch(JvmOpcode op, JvmLabel target) => new(op, 4, target: target);
    public static Instruction TableSwitch(JvmLabel def, int low, JvmLabel[] targets) => new(JvmOpcode.Tableswitch, 5, target: def, low: low, tableTargets: targets);
    public static Instruction LookupSwitch(JvmLabel def, (int, JvmLabel)[] pairs) => new(JvmOpcode.Lookupswitch, 6, target: def, lookupPairs: pairs);
    public static Instruction InvokeInterface(ushort cpIndex, byte count) => new(JvmOpcode.Invokeinterface, 7, operand: cpIndex, low: count);

    public static Instruction Increment(ushort slot, short amount) => new(JvmOpcode.Iinc, (byte)(slot <= byte.MaxValue && amount is >= sbyte.MinValue and <= sbyte.MaxValue ? 10 : 11), slot, low: amount);

    /// <summary>The target of a jump in its short form, whose offset has 16 bits; <see langword="null"/> for any other instruction.</summary>
    public JvmLabel? ShortTarget => this._kind == 4 ? this._target : null;

    /// <summary>Whether this is a conditional jump in its long form.</summary>
    public bool IsLongCondition => this._kind == 9;

    /// <summary>The labels this jump or switch may go to.</summary>
    public IEnumerable<JvmLabel> Targets => this._kind switch {
      4 => [this._target!],
      5 => [this._target!, .. this._tableTargets!],
      6 => [this._target!, .. this._lookupPairs!.Select(pair => pair.Target)],
      _ => []
    };

    /// <summary>Whether control never runs on to the next instruction.</summary>
    public bool EndsFlow => this._opcode is JvmOpcode.Goto or JvmOpcode.Tableswitch or JvmOpcode.Lookupswitch or JvmOpcode.Athrow
      or (>= JvmOpcode.Ireturn and <= JvmOpcode.Return);

    /// <summary>The local a load or a store works on; <see langword="null"/> for any other instruction. An increment reads first: behind it nothing is known that was not before.</summary>
    public (int Slot, bool IsWrite)? LocalAccess => this._opcode switch {
      JvmOpcode.Iinc => (this._operand, false),
      >= JvmOpcode.Iload and <= JvmOpcode.Aload => (this._operand, false),
      >= JvmOpcode.Iload0 and < JvmOpcode.Iaload => ((this._opcode - JvmOpcode.Iload0) & 3, false),
      >= JvmOpcode.Istore and <= JvmOpcode.Astore => (this._operand, true),
      >= JvmOpcode.Istore0 and < JvmOpcode.Iastore => ((this._opcode - JvmOpcode.Istore0) & 3, true),
      _ => null
    };

    /// <summary>The jump with an offset of 32 bits: <c>goto_w</c>, or the opposite condition over one.</summary>
    public Instruction ToLong() => new(this._opcode, (byte)(this._opcode == JvmOpcode.Goto ? 8 : 9), target: this._target);

    public int SizeAt(int pc) => this._kind switch {
      0 => 1,
      1 => 2,
      2 => 3,
      3 => 4,
      4 => 3,
      5 => 1 + Padding(pc) + 12 + (this._tableTargets!.Length * 4),
      6 => 1 + Padding(pc) + 8 + (this._lookupPairs!.Length * 8),
      9 => 8,
      10 => 3,
      11 => 6,
      _ => 5
    };

    public void Write(byte[] code, int pc, Func<JvmLabel, int> resolve) {
      switch (this._kind) {
        case 0:
          code[pc] = (byte)this._opcode;
          break;
        case 1:
          code[pc] = (byte)this._opcode;
          code[pc + 1] = (byte)this._operand;
          break;
        case 2:
          code[pc] = (byte)this._opcode;
          BinaryPrimitives.WriteUInt16BigEndian(code.AsSpan(pc + 1, 2), this._operand);
          break;
        case 3:
          code[pc] = (byte)JvmOpcode.Wide;
          code[pc + 1] = (byte)this._opcode;
          BinaryPrimitives.WriteUInt16BigEndian(code.AsSpan(pc + 2, 2), this._operand);
          break;
        case 4:
          code[pc] = (byte)this._opcode;
          BinaryPrimitives.WriteInt16BigEndian(code.AsSpan(pc + 1, 2), (short)(resolve(this._target!) - pc));
          break;
        case 10:
          code[pc] = (byte)this._opcode;
          code[pc + 1] = (byte)this._operand;
          code[pc + 2] = (byte)(sbyte)this._low;
          break;
        case 11:
          code[pc] = (byte)JvmOpcode.Wide;
          code[pc + 1] = (byte)this._opcode;
          BinaryPrimitives.WriteUInt16BigEndian(code.AsSpan(pc + 2, 2), this._operand);
          BinaryPrimitives.WriteInt16BigEndian(code.AsSpan(pc + 4, 2), (short)this._low);
          break;
        case 5: {
          code[pc] = (byte)JvmOpcode.Tableswitch;
          var pos = pc + 1 + Padding(pc);
          BinaryPrimitives.WriteInt32BigEndian(code.AsSpan(pos, 4), resolve(this._target!) - pc);
          BinaryPrimitives.WriteInt32BigEndian(code.AsSpan(pos + 4, 4), this._low);
          BinaryPrimitives.WriteInt32BigEndian(code.AsSpan(pos + 8, 4), this._low + this._tableTargets!.Length - 1);
          pos += 12;
          foreach (var t in this._tableTargets) {
            BinaryPrimitives.WriteInt32BigEndian(code.AsSpan(pos, 4), resolve(t) - pc);
            pos += 4;
          }

          break;
        }
        case 6: {
          code[pc] = (byte)JvmOpcode.Lookupswitch;
          var pos = pc + 1 + Padding(pc);
          BinaryPrimitives.WriteInt32BigEndian(code.AsSpan(pos, 4), resolve(this._target!) - pc);
          BinaryPrimitives.WriteInt32BigEndian(code.AsSpan(pos + 4, 4), this._lookupPairs!.Length);
          pos += 8;
          foreach (var (key, t) in this._lookupPairs) {
            BinaryPrimitives.WriteInt32BigEndian(code.AsSpan(pos, 4), key);
            BinaryPrimitives.WriteInt32BigEndian(code.AsSpan(pos + 4, 4), resolve(t) - pc);
            pos += 8;
          }

          break;
        }
        case 8:
          WriteGotoW(code, pc, resolve(this._target!));
          break;
        case 9:
          code[pc] = (byte)Opposite(this._opcode);
          BinaryPrimitives.WriteInt16BigEndian(code.AsSpan(pc + 1, 2), 8);
          WriteGotoW(code, pc + 3, resolve(this._target!));
          break;
        default:
          code[pc] = (byte)JvmOpcode.Invokeinterface;
          BinaryPrimitives.WriteUInt16BigEndian(code.AsSpan(pc + 1, 2), this._operand);
          code[pc + 3] = (byte)this._low;
          code[pc + 4] = 0;
          break;
      }
    }

    private static void WriteGotoW(byte[] code, int pc, int target) {
      code[pc] = (byte)JvmOpcode.GotoW;
      BinaryPrimitives.WriteInt32BigEndian(code.AsSpan(pc + 1, 4), target - pc);
    }

    /// <summary>The conditions come in pairs of opposites (JVMS §6.5): from the odd <c>ifeq</c> on, and from the even <c>ifnull</c> on.</summary>
    private static JvmOpcode Opposite(JvmOpcode condition)
      => condition >= JvmOpcode.Ifnull ? (JvmOpcode)((int)condition ^ 1) : (JvmOpcode)((((int)condition - 1) ^ 1) + 1);

    private static int Padding(int pc) => (4 - ((pc + 1) % 4)) % 4;

  }

}
