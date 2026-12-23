using System;
using System.Buffers.Binary;
using System.Collections.Generic;
using System.Collections.Immutable;
using System.Globalization;
using System.Text;
using Polypiler.Core.MachineSemantics.Tracing;

namespace Polypiler.Core.Verification.Emulators;

/// <summary>The freestanding ELF wrapper and its fixed-width, little-endian capture.</summary>
internal static class X64SnippetAssembly {

  private static readonly string[] _registers = ["rax", "rcx", "rdx", "rbx", "rbp", "rsi", "rdi", "r8", "r9", "r10", "r11", "r12", "r13", "r14", "r15"];

  // Intel SDM volume 1 §3.4.3 and the x64 machine profile give the positions in RFLAGS.
  private static readonly Dictionary<string, int> _flagBits = new(StringComparer.Ordinal) {
    ["cf"] = 0, ["pf"] = 2, ["af"] = 4, ["zf"] = 6, ["sf"] = 7, ["df"] = 10, ["of"] = 11
  };

  private const int Word = sizeof(ulong);
  private static readonly int _flagsOffset = _registers.Length * Word;
  private static readonly int _captureSize = _flagsOffset + Word;

  public static bool HasRegister(string name) => Array.IndexOf(_registers, name) >= 0;

  public static bool HasFlag(string name) => _flagBits.ContainsKey(name);

  public static byte[] Wrapper(MachineSnapshot initial) {
    var flags = 0x202; // Reserved bit 1 plus the normal Linux user-mode interrupt flag.
    foreach (var (name, bit) in _flagBits)
      if (initial.Flags.GetValueOrDefault(name) == true)
        flags |= 1 << bit;

    var source = new StringBuilder();
    source.Append(".text\n.globl _start\n_start:\n  leaq .Linput_stack_end(%rip), %rsp\n");
    source.Append(CultureInfo.InvariantCulture, $"  pushq ${flags}\n  popfq\n");
    foreach (var name in _registers)
      source.Append(CultureInfo.InvariantCulture, $"  movabsq $0x{initial.Registers.GetValueOrDefault(name):X}, %{name}\n");
    source.Append("  jmp .Lsnippet\n.Lcapture:\n");

    // Save registers and flags before the system calls replace registers and change flags.
    for (var index = 0; index < _registers.Length; ++index)
      source.Append(CultureInfo.InvariantCulture, $"  movq %{_registers[index]}, .Ldump+{index * Word}(%rip)\n");
    source.Append("  leaq .Lcapture_stack_end(%rip), %rsp\n  pushfq\n");
    source.Append(CultureInfo.InvariantCulture, $"  popq .Ldump+{_flagsOffset}(%rip)\n");
    source.Append("  cld\n  movl $1, %eax\n  movl $1, %edi\n  leaq .Ldump(%rip), %rsi\n");
    source.Append(CultureInfo.InvariantCulture, $"  movl ${_captureSize}, %edx\n");
    source.Append("  syscall\n  movl $60, %eax\n  movl $0, %edi\n  syscall\n");
    source.Append("\n.section .snippet,\"ax\",@progbits\n.Lsnippet:\n  .incbin \"snippet.bin\"\n  jmp .Lcapture\n");
    source.Append("\n.bss\n.balign 16\n.Linput_stack:\n  .zero 4096\n.Linput_stack_end:\n.Lcapture_stack:\n  .zero 4096\n.Lcapture_stack_end:\n.Ldump:\n");
    source.Append(CultureInfo.InvariantCulture, $"  .zero {_captureSize}\n");
    source.Append(".section .note.GNU-stack,\"\",@progbits\n");
    return Encoding.ASCII.GetBytes(source.ToString());
  }

  public static ObservableTrace? Capture(ReadOnlySpan<byte> bytes, TraceProjection projection) {
    if (bytes.Length != _captureSize)
      return null;

    var registers = ImmutableDictionary.CreateBuilder<string, ulong>(StringComparer.Ordinal);
    foreach (var register in projection.Registers) {
      var offset = Array.IndexOf(_registers, register) * Word;
      registers[register] = BinaryPrimitives.ReadUInt64LittleEndian(bytes[offset..]);
    }

    var flagWord = BinaryPrimitives.ReadUInt64LittleEndian(bytes[_flagsOffset..]);
    var flags = ImmutableDictionary.CreateBuilder<string, bool?>(StringComparer.Ordinal);
    foreach (var flag in projection.Flags)
      flags[flag] = (flagWord & (1UL << _flagBits[flag])) != 0;

    return new(new(registers.ToImmutable(), flags.ToImmutable(), []), [], TraceOutcome.Returned);
  }

}
