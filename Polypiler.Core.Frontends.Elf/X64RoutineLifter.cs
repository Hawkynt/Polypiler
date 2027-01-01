using System;
using System.Collections.Generic;
using System.Linq;
using Iced.Intel;
using Polypiler.Core.IR;

namespace Polypiler.Core.Frontends.Elf;

/// <summary>Tracks the defined Int32 values of one straight-line System V native routine.</summary>
internal sealed class X64RoutineLifter(string name, bool entry, Func<ulong, IrFunction> liftCallee) {

  private static readonly Register[] _argumentRegisters = [Register.EDI, Register.ESI];
  private readonly IrLocal[] _arguments = [new("arg0", IrType.I32), new("arg1", IrType.I32)];
  private readonly Dictionary<Register, IrExpr> _registers = [];
  private readonly Dictionary<long, IrExpr> _redZone = [];
  private readonly List<IrDeclare> _declarations = [];
  private int _parameterCount;
  private bool _mayReadArguments = !entry;
  private bool _framed;

  public IrFunction Lift(ulong address, ReadOnlyMemory<byte> bytes) {
    var instructions = Decode(address, bytes);
    var last = instructions.Count - 1;
    var ret = instructions[last];
    if (ret.Code != Code.Retnq)
      throw ElfScalarFrontend.Refuse(ret.IP, "the function must end with a near RET");

    this._framed = last >= 3 && IsFramePush(instructions[0]) && IsFrameMove(instructions[1]);
    if (this._framed && !IsFramePop(instructions[last - 1]))
      throw ElfScalarFrontend.Refuse(ret.IP, "RBP must be restored before RET");

    for (var index = this._framed ? 2 : 0; index < last - (this._framed ? 1 : 0); ++index)
      this.Lower(instructions[index]);

    var result = this.ReadRegister(Register.EAX, ret.IP);
    var declarations = this.LiveDeclarations(result);
    return new(name, entry, IrType.I32, this._arguments[..this._parameterCount],
      declarations.Select(declaration => declaration.Local).ToArray(), new([.. declarations, new IrReturn(result)]));
  }

  private static List<Instruction> Decode(ulong address, ReadOnlyMemory<byte> bytes) {
    var instructions = new List<Instruction>();
    var reader = new ByteArrayCodeReader(bytes.ToArray());
    var decoder = Decoder.Create(64, reader);
    decoder.IP = address;
    while (reader.CanReadByte) {
      decoder.Decode(out var instruction);
      if (instruction.IsInvalid)
        throw new ElfLiftFailure(ElfScalarFrontend.InvalidInstruction, $"0x{instruction.IP:X}");
      if (instruction.HasLockPrefix || instruction.HasRepPrefix || instruction.HasRepnePrefix || instruction.HasSegmentPrefix)
        throw ElfScalarFrontend.Refuse(instruction.IP, "instruction prefix is outside the scalar profile");
      instructions.Add(instruction);
    }

    return instructions;
  }

  private static bool IsFramePush(Instruction instruction) => instruction.Code == Code.Push_r64 && instruction.Op0Register == Register.RBP;

  private static bool IsFrameMove(Instruction instruction) => instruction.Code is Code.Mov_rm64_r64 or Code.Mov_r64_rm64
    && instruction.Op0Register == Register.RBP && instruction.Op1Register == Register.RSP;

  private static bool IsFramePop(Instruction instruction) => instruction.Code == Code.Pop_r64 && instruction.Op0Register == Register.RBP;

  private void Lower(Instruction instruction) {
    switch (instruction.Code) {
      case Code.Mov_r32_imm32 or Code.Mov_rm32_imm32 or Code.Mov_r32_rm32 or Code.Mov_rm32_r32:
        this.Write(instruction, this.Read(instruction, 1));
        break;
      case Code.Add_r32_rm32 or Code.Add_rm32_r32 or Code.Add_rm32_imm8 or Code.Add_rm32_imm32 or Code.Add_EAX_imm32:
        var left = this.Read(instruction, 0);
        var right = this.Read(instruction, 1);
        this.Write(instruction, this.Declare(new IrBinary(IrBinaryOp.Add, left, right)));
        break;
      case Code.Call_rel32_64:
        this.Call(instruction);
        break;
      default:
        throw ElfScalarFrontend.Refuse(instruction.IP, $"instruction '{instruction.Mnemonic}' is outside the scalar profile");
    }
  }

  private void Call(Instruction instruction) {
    if (!this._framed)
      throw ElfScalarFrontend.Refuse(instruction.IP, "a direct call requires an aligned RBP frame");

    var function = liftCallee(instruction.NearBranch64);
    var arguments = _argumentRegisters.Take(function.Parameters.Count)
      .Select(register => this.ReadRegister(register, instruction.IP)).ToArray();

    this._mayReadArguments = false;
    this._registers.Clear();
    this._redZone.Clear();
    this._registers.Add(Register.EAX, this.Declare(new IrCall(function.Name, IrType.I32, arguments)));
  }

  private IrExpr Read(Instruction instruction, int operand) => instruction.GetOpKind(operand) switch {
    OpKind.Register => this.ReadRegister(instruction.GetOpRegister(operand), instruction.IP),
    OpKind.Memory => this.ReadStack(instruction),
    OpKind.Immediate8to32 => new IrConst(IrType.I32, instruction.Immediate8to32),
    _ => new IrConst(IrType.I32, unchecked((int)instruction.Immediate32))
  };

  private void Write(Instruction instruction, IrExpr value) {
    if (instruction.Op0Kind == OpKind.Memory) {
      this._redZone[this.StackOffset(instruction)] = value;
      return;
    }

    var register = instruction.Op0Register;
    RequireGeneralRegister(register, instruction.IP);
    this._registers[register] = value;
  }

  private IrExpr ReadRegister(Register register, ulong address) {
    RequireGeneralRegister(register, address);
    if (this._registers.TryGetValue(register, out var value))
      return value;
    var parameter = Array.IndexOf(_argumentRegisters, register);
    if (!this._mayReadArguments || parameter < 0)
      throw ElfScalarFrontend.Refuse(address, $"uninitialized register {register}");

    this._parameterCount = Math.Max(this._parameterCount, parameter + 1);
    var input = new IrLocalRef(this._arguments[parameter]);
    this._registers.Add(register, input);
    return input;
  }

  private static void RequireGeneralRegister(Register register, ulong address) {
    if (register is not (Register.EAX or Register.ECX or Register.EDX or Register.ESI or Register.EDI
        or Register.R8D or Register.R9D or Register.R10D or Register.R11D))
      throw ElfScalarFrontend.Refuse(address, $"register {register} is outside the scalar profile");
  }

  private IrExpr ReadStack(Instruction instruction) {
    var offset = this.StackOffset(instruction);
    return this._redZone.TryGetValue(offset, out var value)
      ? value
      : throw ElfScalarFrontend.Refuse(instruction.IP, "uninitialized stack slot");
  }

  private long StackOffset(Instruction instruction) {
    var offset = unchecked((long)instruction.MemoryDisplacement64);
    if (!this._framed || instruction.MemoryBase != Register.RBP || instruction.MemoryIndex != Register.None
        || offset is < -128 or > -4 || offset % 4 != 0)
      throw ElfScalarFrontend.Refuse(instruction.IP, "memory operand is outside the aligned dword red-zone slots");
    return offset;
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
