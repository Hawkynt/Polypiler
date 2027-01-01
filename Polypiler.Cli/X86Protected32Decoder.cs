using System;
using System.Collections.Immutable;
using System.Linq;
using Polypiler.Core.Frontends.Elf;
using Polypiler.Core.Frontends.X86;

namespace Polypiler.Cli;

/// <summary>
/// The x86 decoder of #932 as the protected32 decoder of the ELF frontend (#1654). The two frontends share a layer and
/// do not reference each other, so the CLI composes them here.
/// </summary>
internal sealed class X86Protected32Decoder : IProtected32Decoder {

  private readonly X86Decoder _decoder = new();

  /// <inheritdoc/>
  public Protected32Decode Decode(ReadOnlySpan<byte> bytes, ulong address) {
    var decoded = this._decoder.Decode(bytes, address, X86Mode.Protected32);
    if (decoded.Instruction is not { } instruction)
      return new(null, decoded.Diagnostics);

    var operands = instruction.Operands.Select(Operand).ToImmutableArray();
    return new(new(instruction.Address, instruction.Length, instruction.Mnemonic.Name, operands, !instruction.Prefixes.Bytes.IsEmpty),
      decoded.Diagnostics);
  }

  internal static NativeOperand Operand(X86Operand operand) => operand switch {
    X86Operand.Register(var name, var bits) => new NativeOperand.Register(name, bits),
    X86Operand.Memory(var @base, var index, var scale, var displacement, var segment, var bits)
      => new NativeOperand.Memory(@base, index, scale, displacement, segment, bits),
    X86Operand.Immediate(var value, var bits) => new NativeOperand.Immediate(value, bits),
    X86Operand.Relative(var target) => new NativeOperand.Relative(target),
    _ => new NativeOperand.Other(operand.ToString())
  };

}
