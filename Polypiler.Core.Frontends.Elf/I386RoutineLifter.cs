using System;
using System.Collections.Generic;
using System.Linq;
using Polypiler.Core.IR;

namespace Polypiler.Core.Frontends.Elf;

/// <summary>
/// Tracks the defined Int32 values of one straight-line Linux i386 cdecl routine (#1654). Admitted are a frameless leaf
/// that uses registers only, and a routine framed by <c>push ebp; mov ebp, esp</c> … <c>pop ebp; ret</c>, which may
/// reserve the eight-byte outgoing area of the writer (<c>sub esp, 8</c> right after the frame, <c>add esp, 8</c> right
/// before its end) for direct calls. Up to two Int32 parameters are the defined reads of <c>[ebp+8]</c> and
/// <c>[ebp+12]</c>; a call takes its arguments from the defined dwords at <c>[esp]</c> and <c>[esp+4]</c>, leaves
/// <c>EAX</c>, <c>ECX</c>, <c>EDX</c> and the outgoing slots undefined and defines <c>EAX</c> as its typed result.
/// Between them, <c>mov</c> and wrapping <c>add</c> on <c>EAX</c>, <c>ECX</c>, <c>EDX</c> and those slots. The
/// instruction semantics follow the Intel SDM, the frame and argument layout the i386 System V psABI.
/// </summary>
internal sealed class I386RoutineLifter(string name, bool entry, Func<ulong, IrFunction> liftCallee) {

  private const int OutgoingBytes = 8;

  private readonly IrLocal[] _arguments = [new("arg0", IrType.I32), new("arg1", IrType.I32)];
  private readonly Dictionary<string, IrExpr> _registers = new(StringComparer.Ordinal);
  private readonly Dictionary<long, IrExpr> _outgoing = [];
  private readonly List<IrDeclare> _declarations = [];
  private int _parameterCount;
  private bool _framed;
  private bool _area;

  public IrFunction Lift(IReadOnlyList<Protected32Instruction> instructions) {
    var last = instructions.Count - 1;
    var ret = instructions[last];
    if (ret.Mnemonic != "ret" || !ret.Operands.IsEmpty)
      throw ElfScalarFrontend.Refuse(ret.Address, "the function must end with a near RET that pops no arguments");

    this._framed = last >= 3 && IsRegister(instructions[0], "push", "ebp") && IsMove(instructions[1], "ebp", "esp");
    var first = 0;
    var end = last;
    if (this._framed) {
      if (!IsRegister(instructions[last - 1], "pop", "ebp"))
        throw ElfScalarFrontend.Refuse(ret.Address, "EBP must be restored before RET");
      (first, end) = (2, last - 1);
      if (end - first >= 2 && IsAdjust(instructions[first], "sub") && IsAdjust(instructions[end - 1], "add")) {
        this._area = true;
        (first, end) = (first + 1, end - 1);
      }
    }

    for (var index = first; index < end; ++index)
      this.Lower(instructions[index]);

    var result = this.ReadRegister("eax", ret.Address);
    var declarations = this.LiveDeclarations(result);
    return new(name, entry, IrType.I32, this._arguments[..this._parameterCount],
      declarations.Select(declaration => declaration.Local).ToArray(), new([.. declarations, new IrReturn(result)]));
  }

  private static bool IsRegister(Protected32Instruction instruction, string mnemonic, string register)
    => instruction.Mnemonic == mnemonic && instruction.Operands is [NativeOperand.Register(var name, 32)] && name == register;

  private static bool IsMove(Protected32Instruction instruction, string target, string source)
    => instruction.Mnemonic == "mov" && instruction.Operands is [NativeOperand.Register(var to, 32), NativeOperand.Register(var from, 32)] && to == target && from == source;

  private static bool IsAdjust(Protected32Instruction instruction, string mnemonic)
    => instruction.Mnemonic == mnemonic && instruction.Operands is [NativeOperand.Register("esp", 32), NativeOperand.Immediate(OutgoingBytes, _)];

  private void Lower(Protected32Instruction instruction) {
    switch (instruction.Mnemonic, instruction.Operands.Length) {
      case ("mov", 2):
        this.Write(instruction, this.Read(instruction, 1));
        break;
      case ("add", 2):
        var left = this.Read(instruction, 0);
        var right = this.Read(instruction, 1);
        this.Write(instruction, this.Declare(new IrBinary(IrBinaryOp.Add, left, right)));
        break;
      case ("call", 1) when instruction.Operands[0] is NativeOperand.Relative(var target):
        this.Call(instruction, target);
        break;
      case ("call", _):
        throw ElfScalarFrontend.Refuse(instruction.Address, "only direct near calls are admitted");
      default:
        throw ElfScalarFrontend.Refuse(instruction.Address, $"instruction '{instruction.Mnemonic}' is outside the scalar profile");
    }
  }

  private void Call(Protected32Instruction instruction, ulong target) {
    if (!this._area)
      throw ElfScalarFrontend.Refuse(instruction.Address, "a direct call requires the EBP frame and its eight-byte outgoing area");

    var function = liftCallee(target);
    var arguments = Enumerable.Range(0, function.Parameters.Count).Select(slot => this._outgoing.TryGetValue(4 * slot, out var value)
      ? value
      : throw ElfScalarFrontend.Refuse(instruction.Address, $"outgoing argument [esp+{4 * slot}] is undefined")).ToArray();

    this._registers.Clear();
    this._outgoing.Clear();
    this._registers.Add("eax", this.Declare(new IrCall(function.Name, IrType.I32, arguments)));
  }

  private IrExpr Read(Protected32Instruction instruction, int operand) => instruction.Operands[operand] switch {
    NativeOperand.Register(var register, 32) => this.ReadRegister(register, instruction.Address),
    NativeOperand.Memory memory => this.ReadMemory(memory, instruction.Address),
    NativeOperand.Immediate(var value, _) => new IrConst(IrType.I32, unchecked((int)(uint)value)),
    var other => throw ElfScalarFrontend.Refuse(instruction.Address, $"operand {other} is outside the scalar profile")
  };

  private void Write(Protected32Instruction instruction, IrExpr value) {
    switch (instruction.Operands[0]) {
      case NativeOperand.Memory memory:
        if (this.SlotOf(memory, instruction.Address) is not (Slot.Outgoing, var offset))
          throw ElfScalarFrontend.Refuse(instruction.Address, "an incoming parameter slot is read-only");
        this._outgoing[offset] = value;
        break;
      case NativeOperand.Register(var register, 32):
        RequireVolatile(register, instruction.Address);
        this._registers[register] = value;
        break;
      default:
        throw ElfScalarFrontend.Refuse(instruction.Address, $"operand {instruction.Operands[0]} is outside the scalar profile");
    }
  }

  private IrExpr ReadRegister(string register, ulong address) {
    RequireVolatile(register, address);
    return this._registers.TryGetValue(register, out var value) ? value : throw ElfScalarFrontend.Refuse(address, $"uninitialized register {register.ToUpperInvariant()}");
  }

  private static void RequireVolatile(string register, ulong address) {
    if (register is not ("eax" or "ecx" or "edx"))
      throw ElfScalarFrontend.Refuse(address, $"register {register.ToUpperInvariant()} is outside the scalar profile");
  }

  private IrExpr ReadMemory(NativeOperand.Memory memory, ulong address) {
    switch (this.SlotOf(memory, address)) {
      case (Slot.Incoming, var offset):
        if (entry)
          throw ElfScalarFrontend.Refuse(address, "the selected entry takes no parameters");
        var parameter = (int)(offset - 8) / 4;
        this._parameterCount = Math.Max(this._parameterCount, parameter + 1);
        return new IrLocalRef(this._arguments[parameter]);
      case (_, var offset):
        return this._outgoing.TryGetValue(offset, out var value) ? value : throw ElfScalarFrontend.Refuse(address, $"outgoing slot [esp+{offset}] is undefined");
    }
  }

  private enum Slot { Incoming, Outgoing }

  /// <summary>
  /// The slot of a dword operand: <c>[ebp+8]</c>/<c>[ebp+12]</c> are the incoming parameters; <c>[esp]</c>/<c>[esp+4]</c>,
  /// or <c>[ebp-8]</c>/<c>[ebp-4]</c>, the outgoing area (as an offset from <c>ESP</c>). Anything else is refused.
  /// </summary>
  private (Slot Kind, long Offset) SlotOf(NativeOperand.Memory memory, ulong address) {
    if (this._framed && memory is { Index: null, Segment: null or "ss" or "ds", Bits: 32 }) {
      switch (memory.Base, memory.Displacement) {
        case ("ebp", 8 or 12):
          return (Slot.Incoming, memory.Displacement);
        case ("ebp", -8 or -4) when this._area:
          return (Slot.Outgoing, memory.Displacement + OutgoingBytes);
        case ("esp", 0 or 4) when this._area:
          return (Slot.Outgoing, memory.Displacement);
      }
    }

    throw ElfScalarFrontend.Refuse(address, "memory operand is outside the aligned incoming parameter and outgoing argument dwords");
  }

  private IrExpr Declare(IrExpr expression) {
    var local = new IrLocal($"v{this._declarations.Count}", IrType.I32);
    this._declarations.Add(new(local, expression));
    return new IrLocalRef(local);
  }

  // Every admitted routine is pure and acyclic. Keep only the intermediate values
  // that contribute to its return, including the arguments of each contributing call.
  private List<IrDeclare> LiveDeclarations(IrExpr result) {
    var live = new HashSet<IrLocal>();
    var needed = new List<IrDeclare>();
    Mark(result);
    for (var index = this._declarations.Count - 1; index >= 0; --index) {
      var declaration = this._declarations[index];
      if (!live.Remove(declaration.Local))
        continue;
      needed.Add(declaration);
      Mark(declaration.Initializer!);
    }

    needed.Reverse();
    return needed;

    void Mark(IrExpr expression) {
      foreach (var reference in IrTree.Nodes(expression).OfType<IrLocalRef>())
        live.Add(reference.Local);
    }
  }

}
