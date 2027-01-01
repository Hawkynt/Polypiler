using System;
using System.Collections.Generic;
using System.Collections.Immutable;
using System.Globalization;
using System.Linq;
using System.Text;
using Polypiler.Core.MachineSemantics.Tracing;

namespace Polypiler.Core.Verification.Emulators;

/// <summary>
/// The freestanding i386 Linux program that runs one vector of the x86 oracle (#941), in the Intel
/// syntax of the LLVM assembler. It maps the vector's memory, copies the initial bytes there, sets the
/// seven modelled flags with <c>PUSH imm32</c> and <c>POPFD</c> and the general registers with
/// <c>MOV</c>, then jumps to the code under test (shape <see cref="HarnessShape.Snippet"/>) or calls it
/// (shape <see cref="HarnessShape.Call"/>). The first instructions after it store the registers and,
/// on a stack of the harness's own, <c>PUSHFD</c>; only then does the harness touch anything else. It
/// writes the capture to file descriptor 1 as the lines <c>regs=</c>, one <c>mem=</c> per observed
/// range and <c>ext=</c>, each a run of upper-case hexadecimal bytes in memory order, and exits with
/// status 0. A trap reaches a handler on an alternate stack that writes the <c>ext=</c> line and exits
/// with status 128 + the signal number, which is what a shell reports for a process the signal killed,
/// without the core dump.
/// </summary>
/// <remarks>
/// Sourcing: rung 3 of the ladder — the Linux i386 system-call ABI (<c>int 0x80</c>; <c>exit</c> = 1,
/// <c>write</c> = 4, <c>rt_sigaction</c> = 174, <c>sigaltstack</c> = 186, <c>mmap2</c> = 192; the
/// kernel's <c>struct sigaction</c> and <c>stack_t</c> of <c>arch/x86</c> and <c>SA_ONSTACK</c> =
/// 0x08000000) and the Intel SDM for <c>POPFD</c>/<c>PUSHFD</c>. Nothing is taken from QEMU.
/// </remarks>
internal static class X86HarnessTemplate {

  /// <summary>The address the harness's own sections start at.</summary>
  public const uint HarnessBase = 0x7F000000;

  /// <summary>The first address above the harness.</summary>
  public const ulong HarnessEnd = 0x80000000;

  /// <summary>The address assembled code under test is placed at.</summary>
  public const uint CodeAddress = 0x7E000000;

  /// <summary>The lowest address a vector may place memory at: the kernel's default <c>mmap_min_addr</c>.</summary>
  public const ulong LowestAddress = 0x00010000;

  /// <summary>The page size the ranges are mapped in.</summary>
  public const uint Page = 0x1000;

  /// <summary>The most bytes the observed ranges of one vector may hold together.</summary>
  public const long ObservedLimit = 1 << 20;

  /// <summary>The most external calls one run logs.</summary>
  public const int CallLimit = 256;

  /// <summary>The exit status of a run whose memory could not be mapped where the vector placed it.</summary>
  public const int MapFailed = 3;

  /// <summary>The exit status of a run that made more external calls than <see cref="CallLimit"/>.</summary>
  public const int LogFull = 4;

  /// <summary>The exit status of a run whose capture could not be written.</summary>
  public const int WriteFailed = 5;

  /// <summary>The signals the harness turns into a trap report: SIGILL, SIGTRAP, SIGFPE and SIGSEGV.</summary>
  public static readonly ImmutableArray<int> Signals = [4, 5, 8, 11];

  /// <summary>The general registers in the order the capture stores them.</summary>
  public static readonly ImmutableArray<string> Registers = ["eax", "ecx", "edx", "ebx", "esp", "ebp", "esi", "edi"];

  /// <summary>The registers a vector may set; <c>esp</c> belongs to the harness.</summary>
  public static readonly ImmutableArray<string> Settable = ["eax", "ecx", "edx", "ebx", "ebp", "esi", "edi"];

  /// <summary>The seven modelled flags and their bits in EFLAGS (Intel SDM volume 1, §3.4.3).</summary>
  public static readonly ImmutableDictionary<string, int> FlagBits = new Dictionary<string, int>(StringComparer.Ordinal) {
    ["cf"] = 0, ["pf"] = 2, ["af"] = 4, ["zf"] = 6, ["sf"] = 7, ["df"] = 10, ["of"] = 11
  }.ToImmutableDictionary(StringComparer.Ordinal);

  /// <summary>The bytes of the <c>regs=</c> line: the eight registers, then EFLAGS, each a little-endian doubleword.</summary>
  public const int RegisterBytes = 9 * 4;

  /// <summary>The name of the code file a harness includes: assembly text or the image's bytes.</summary>
  public const string CodeSource = "code.s";

  /// <summary>The name of the code file of an image.</summary>
  public const string CodeImage = "code.bin";

  /// <summary>The harness's own source file.</summary>
  public const string HarnessSource = "harness.s";

  /// <summary>The linker script of a harness.</summary>
  public const string LinkerScript = "harness.ld";

  /// <summary>
  /// The linker script: the code under test at its address, below the harness, and the harness's own
  /// sections from <see cref="HarnessBase"/>, each kind of section in a segment of its own that starts
  /// on a page, so that no page loses the execute or write permission it needs. A script rather than
  /// <c>--section-start</c>, because lld refuses a section below the image base, and an image may lie
  /// anywhere from <see cref="LowestAddress"/>.
  /// </summary>
  /// <param name="code">The address of the code under test.</param>
  public static string Script(ulong code) => string.Create(CultureInfo.InvariantCulture,
    $"ENTRY(_start)\nPHDRS {{ code PT_LOAD FLAGS(5); text PT_LOAD FLAGS(5); rodata PT_LOAD FLAGS(4); data PT_LOAD FLAGS(6); }}\nSECTIONS {{\n  .snippet 0x{code:X} : {{ *(.snippet) }} :code\n  .text 0x{HarnessBase:X} : {{ *(.text) }} :text\n  .rodata ALIGN(0x1000) : {{ *(.rodata) }} :rodata\n  .data ALIGN(0x1000) : {{ *(.data) }} :data\n  .bss : {{ *(.bss) }} :data\n  /DISCARD/ : {{ *(.note.GNU-stack) *(.comment) }}\n}}\n");

  /// <summary>The page-aligned ranges a vector's memory occupies, merged where they touch.</summary>
  /// <param name="blocks">The initial blocks and the observed ranges, as start and length.</param>
  public static IReadOnlyList<(ulong Start, ulong End)> Pages(IEnumerable<(ulong Start, ulong Length)> blocks) {
    var merged = new List<(ulong Start, ulong End)>();
    foreach (var (start, length) in blocks.Where(block => block.Length > 0).OrderBy(block => block.Start)) {
      var first = start & ~(ulong)(Page - 1);
      var end = (start + length + Page - 1) & ~(ulong)(Page - 1);
      if (merged.Count > 0 && first <= merged[^1].End)
        merged[^1] = (merged[^1].Start, Math.Max(merged[^1].End, end));
      else
        merged.Add((first, end));
    }

    return merged;
  }

  /// <summary>The harness source of one vector.</summary>
  /// <param name="vector">The vector.</param>
  /// <param name="call">The call of shape <see cref="HarnessShape.Call"/>, or <see langword="null"/> for a snippet.</param>
  /// <param name="entry">The label or address expression the code under test is entered at.</param>
  /// <param name="image">Whether the code is an image (<see cref="CodeImage"/>) rather than assembly text (<see cref="CodeSource"/>).</param>
  /// <param name="observe">The observed ranges.</param>
  /// <param name="stubs">The external routines the code may call, in log order.</param>
  public static string Source(MachineVector vector, X86CallContract? call, string entry, bool image, ImmutableArray<AddressSpan> observe, IReadOnlyList<X86Stub> stubs) {
    var text = new StringBuilder();
    void Line(string line) => text.Append(line).Append('\n');
    void Format(FormattableString line) => Line(line.ToString(CultureInfo.InvariantCulture));

    Line(".intel_syntax noprefix");
    Line(".text");
    Line(".globl _start");
    Line("_start:");
    Line("  lea esp, [.Lrun_stack_end]");
    Line("  mov eax, 186");
    Line("  lea ebx, [.Laltstack]");
    Line("  xor ecx, ecx");
    Line("  int 0x80");
    foreach (var signal in Signals) {
      Line("  mov eax, 174");
      Format($"  mov ebx, {signal}");
      Line("  lea ecx, [.Lsigaction]");
      Line("  xor edx, edx");
      Line("  mov esi, 8");
      Line("  int 0x80");
    }

    var pages = Pages(vector.Initial.Memory.Select(block => (block.Address, (ulong)block.Bytes.Length)).Concat(observe.Select(span => (span.Address, (ulong)span.Length))));
    foreach (var (start, end) in pages) {
      Line("  mov eax, 192");
      Format($"  mov ebx, 0x{start:X}");
      Format($"  mov ecx, 0x{end - start:X}");
      Line("  mov edx, 7");
      Line("  mov esi, 0x32");
      Line("  mov edi, -1");
      Line("  xor ebp, ebp");
      Line("  int 0x80");
      Format($"  cmp eax, 0x{start:X}");
      Line("  jne .Lmap_failed");
    }

    Line("  cld");
    for (var index = 0; index < vector.Initial.Memory.Length; ++index) {
      var block = vector.Initial.Memory[index];
      if (block.Bytes.IsEmpty)
        continue;
      Format($"  lea esi, [.Linitial{index}]");
      Format($"  mov edi, 0x{block.Address:X}");
      Format($"  mov ecx, {block.Bytes.Length}");
      Line("  rep movsb");
    }

    Line("  lea eax, [.Llog]");
    Line("  mov dword ptr [.Llog_at], eax");
    Line("  lea esp, [.Lin_stack_end]");
    if (call is not null)
      for (var index = call.Arguments - 1; index >= call.RegisterArguments; --index)
        Format($"  push 0x{vector.Call!.Arguments[index]:X}");

    var flags = 0x202;
    foreach (var (name, bit) in FlagBits)
      if (vector.Initial.Flags.GetValueOrDefault(name) == true)
        flags |= 1 << bit;
    Format($"  push 0x{flags:X}");
    Line("  popfd");
    foreach (var name in Settable) {
      var value = vector.Initial.Registers.GetValueOrDefault(name);
      if (call is not null && call.ArgumentRegister(name) is { } argument)
        value = vector.Call!.Arguments[argument];
      Format($"  mov {name}, 0x{value:X}");
    }

    if (call is null) {
      Format($"  jmp {entry}");
    } else {
      Format($"  call {entry}");
    }

    Line(".Lcapture:");
    for (var index = 0; index < Registers.Length; ++index)
      Format($"  mov dword ptr [.Ldump+{index * 4}], {Registers[index]}");
    Line("  lea esp, [.Lrun_stack_end]");
    Line("  pushfd");
    Line("  pop dword ptr [.Ldump+32]");
    Line("  mov eax, dword ptr [.Ldump+16]");
    Line("  sub eax, offset .Lin_stack_end");
    if (call?.CallerCleanup is > 0 and var cleanup)
      Format($"  add eax, {cleanup}");
    Line("  mov dword ptr [.Ldump+16], eax");
    Line("  cld");
    Line("  lea edi, [.Lout]");
    Line("  lea esi, [.Lregs_prefix]");
    Line("  mov ecx, 5");
    Line("  rep movsb");
    Line("  lea esi, [.Ldump]");
    Format($"  mov ecx, {RegisterBytes}");
    Line("  call .Lhex");
    foreach (var span in observe) {
      Line("  lea esi, [.Lmem_prefix]");
      Line("  mov ecx, 4");
      Line("  rep movsb");
      Format($"  mov esi, 0x{span.Address:X}");
      Format($"  mov ecx, {span.Length}");
      Line("  call .Lhex");
    }

    Line("  call .Lext");
    Line("  lea ecx, [.Lout]");
    Line("  mov edx, edi");
    Line("  sub edx, ecx");
    Line("  call .Lwrite");
    Line("  mov eax, 1");
    Line("  xor ebx, ebx");
    Line("  int 0x80");

    Line(".Lmap_failed:");
    Format($"  mov ebx, {MapFailed}");
    Line(".Lexit:");
    Line("  mov eax, 1");
    Line("  int 0x80");

    // The trap handler: on the alternate stack, the signal number is its first argument.
    Line(".Lhandler:");
    Line("  mov eax, dword ptr [esp+4]");
    Line("  mov dword ptr [.Lsignal], eax");
    Line("  cld");
    Line("  lea edi, [.Lout]");
    Line("  call .Lext");
    Line("  lea ecx, [.Lout]");
    Line("  mov edx, edi");
    Line("  sub edx, ecx");
    Line("  call .Lwrite");
    Line("  mov ebx, dword ptr [.Lsignal]");
    Line("  add ebx, 128");
    Line("  jmp .Lexit");

    // .Lext: appends "ext=" and the log's bytes and a line feed at edi.
    Line(".Lext:");
    Line("  lea esi, [.Lext_prefix]");
    Line("  mov ecx, 4");
    Line("  rep movsb");
    Line("  lea esi, [.Llog]");
    Line("  mov ecx, dword ptr [.Llog_at]");
    Line("  sub ecx, esi");
    Line("  jmp .Lhex");

    // .Lhex: appends ecx bytes from esi as hexadecimal digits and a line feed at edi.
    Line(".Lhex:");
    Line("  test ecx, ecx");
    Line("  jz .Lhex_done");
    Line("  movzx eax, byte ptr [esi]");
    Line("  mov edx, eax");
    Line("  shr eax, 4");
    Line("  and edx, 15");
    Line("  mov al, byte ptr [.Ldigits+eax]");
    Line("  mov byte ptr [edi], al");
    Line("  mov dl, byte ptr [.Ldigits+edx]");
    Line("  mov byte ptr [edi+1], dl");
    Line("  add edi, 2");
    Line("  inc esi");
    Line("  dec ecx");
    Line("  jmp .Lhex");
    Line(".Lhex_done:");
    Line("  mov byte ptr [edi], 10");
    Line("  inc edi");
    Line("  ret");

    // .Lwrite: writes edx bytes from ecx to file descriptor 1, however many write calls that takes.
    Line(".Lwrite:");
    Line("  test edx, edx");
    Line("  jz .Lwrite_done");
    Line("  mov eax, 4");
    Line("  mov ebx, 1");
    Line("  int 0x80");
    Line("  test eax, eax");
    Format($"  mov ebx, {WriteFailed}");
    Line("  jle .Lexit");
    Line("  add ecx, eax");
    Line("  sub edx, eax");
    Line("  jmp .Lwrite");
    Line(".Lwrite_done:");
    Line("  ret");

    for (var index = 0; index < stubs.Count; ++index)
      Stub(text, index, stubs[index]);

    Line(".section .rodata");
    Line(".Ldigits: .ascii \"0123456789ABCDEF\"");
    Line(".Lregs_prefix: .ascii \"regs=\"");
    Line(".Lmem_prefix: .ascii \"mem=\"");
    Line(".Lext_prefix: .ascii \"ext=\"");
    for (var index = 0; index < vector.Initial.Memory.Length; ++index) {
      var block = vector.Initial.Memory[index];
      if (block.Bytes.IsEmpty)
        continue;
      Format($".Linitial{index}:");
      foreach (var chunk in block.Bytes.Chunk(32))
        Line("  .byte " + string.Join(", ", chunk.Select(value => "0x" + value.ToString("X2", CultureInfo.InvariantCulture))));
    }

    Line(".data");
    Line(".balign 4");
    Line(".Lsigaction:");
    Line("  .long .Lhandler");
    Line("  .long 0x08000000");
    Line("  .long 0");
    Line("  .long 0, 0");
    Line(".Laltstack:");
    Line("  .long .Lalt_stack");
    Line("  .long 0");
    Line("  .long 16384");

    var logBytes = stubs.Count == 0 ? 4 : CallLimit * (4 + 4 * stubs.Max(stub => stub.Contract.Arguments));
    var outBytes = 5 + RegisterBytes * 2 + 1 + observe.Sum(span => 4 + span.Length * 2 + 1) + 4 + logBytes * 2 + 1;
    Line(".bss");
    Line(".balign 16");
    Line(".Lalt_stack: .zero 16384");
    Line(".Lrun_stack: .zero 4096");
    Line(".Lrun_stack_end:");
    Line(".Lin_stack: .zero 65536");
    Line(".Lin_stack_end:");
    Line(".Ldump: .zero 64");
    Line(".Lsignal: .zero 4");
    Line(".Llog_at: .zero 4");
    Format($".Llog: .zero {logBytes}");
    Line(".Llog_end:");
    Format($".Lout: .zero {outBytes}");

    Line(".section .snippet,\"ax\",@progbits");
    Line(".Lcode:");
    if (image) {
      Format($"  .incbin \"{CodeImage}\"");
    } else {
      Format($"  .include \"{CodeSource}\"");
      Line(".intel_syntax noprefix");
    }

    if (call is null)
      Line("  jmp .Lcapture");
    Line(".section .note.GNU-stack,\"\",@progbits");
    return text.ToString();
  }

  // A stub logs its index and its arguments, then returns its scripted result under its convention.
  private static void Stub(StringBuilder text, int index, X86Stub stub) {
    void Line(string line) => text.Append(line).Append('\n');
    void Format(FormattableString line) => Line(line.ToString(CultureInfo.InvariantCulture));

    var contract = stub.Contract;
    Format($"{stub.Symbol}:");
    Line("  push ebx");
    Line("  mov ebx, dword ptr [.Llog_at]");
    Format($"  cmp ebx, offset .Llog_end - {4 + 4 * contract.Arguments}");
    Format($"  ja .Lstub_full{index}");
    Format($"  mov dword ptr [ebx], {index}");
    var stackArgument = 0;
    for (var argument = 0; argument < contract.Arguments; ++argument) {
      if (contract.RegisterOf(argument) is { } register) {
        Format($"  mov dword ptr [ebx+{4 + 4 * argument}], {register}");
        continue;
      }

      Format($"  mov eax, dword ptr [esp+{8 + 4 * stackArgument++}]");
      Format($"  mov dword ptr [ebx+{4 + 4 * argument}], eax");
    }

    Format($"  add ebx, {4 + 4 * contract.Arguments}");
    Line("  mov dword ptr [.Llog_at], ebx");
    Line("  pop ebx");
    Format($"  mov eax, 0x{stub.Result:X}");
    var calleeCleanup = (contract.Arguments - contract.RegisterArguments) * 4;
    Line(contract.CallerCleanup == 0 && calleeCleanup > 0 ? $"  ret {calleeCleanup.ToString(CultureInfo.InvariantCulture)}" : "  ret");
    Format($".Lstub_full{index}:");
    Format($"  mov ebx, {LogFull}");
    Line("  jmp .Lexit");
  }

}
