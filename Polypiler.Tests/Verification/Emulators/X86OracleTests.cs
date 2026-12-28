using System;
using System.Buffers.Binary;
using System.Collections.Immutable;
using System.Linq;
using System.Runtime.InteropServices;
using System.Text;
using System.Threading;
using System.Threading.Tasks;
using NUnit.Framework;
using Polypiler.Core;
using Polypiler.Core.MachineSemantics.Tracing;
using Polypiler.Core.Verification.Emulators;
using Polypiler.Core.Verification.Oracles;
using Polypiler.Core.Verification.Running;
using static Polypiler.Tests.Verification.Oracles.Support.OracleTesting;

namespace Polypiler.Tests.Verification.Emulators;

/// <summary>
/// The x86 emulator oracle of #941 without tools: what the harness program contains, which requests
/// are refused before a process starts and how a capture is read back. The runs through the real
/// <c>qemu-i386</c> are the scenarios of <c>isa-x86-oracle.feature</c>.
/// </summary>
[TestFixture]
public sealed class X86OracleTests {

  private static readonly string[] _allFlags = ["af", "cf", "df", "of", "pf", "sf", "zf"];

  private static TraceProjection Observe(params string[] registers) => TraceProjection.Nothing with { Registers = [.. registers] };

  private static MachineSnapshot State(params (string Name, ulong Value)[] registers)
    => MachineSnapshot.Empty with { Registers = registers.ToImmutableDictionary(pair => pair.Name, pair => pair.Value, StringComparer.Ordinal) };

  private static MachineVector Vector(string name = "v", MachineCall? call = null, MachineSnapshot? initial = null, params TraceEvent[] events)
    => new(name, call, initial ?? MachineSnapshot.Empty, new(MachineSnapshot.Empty, [.. events], TraceOutcome.Returned));

  private static MachineVectorFile File(TraceProjection observe, MachineLimits? limits = null, string isa = "x86", params MachineVector[] vectors)
    => new("x86.unit", isa, new("published", "hand", "unit test"), observe, limits, [.. vectors]);

  private static X86OracleRequest Snippet(MachineVectorFile file, X86Code? code = null)
    => new("x86.unit", code ?? new X86AssemblySource("unit.s", "  nop\n"), HarnessShape.Snippet, file);

  private static X86OracleRequest Call(MachineVectorFile file, string? symbol = "routine")
    => new("x86.unit", new X86AssemblySource("unit.s", "routine:\n  ret\n", symbol), HarnessShape.Call, file);

  private static RunResult Ok(string stdout, int exitCode = 0)
    => Run(RunOutcome.Completed, exitCode) with { Isolation = IsolationLevel.Isolated, Stdout = Encoding.ASCII.GetBytes(stdout) };

  private static string Regs(uint eax = 0, uint ecx = 0, uint edx = 0, uint ebx = 0, uint esp = 0, uint ebp = 0, uint esi = 0, uint edi = 0, uint eflags = 0x202) {
    var bytes = new byte[36];
    uint[] words = [eax, ecx, edx, ebx, esp, ebp, esi, edi, eflags];
    for (var index = 0; index < words.Length; ++index)
      BinaryPrimitives.WriteUInt32LittleEndian(bytes.AsSpan(4 * index), words[index]);
    return "regs=" + Convert.ToHexString(bytes) + "\n";
  }

  private static string Log(params uint[] words) {
    var bytes = new byte[4 * words.Length];
    for (var index = 0; index < words.Length; ++index)
      BinaryPrimitives.WriteUInt32LittleEndian(bytes.AsSpan(4 * index), words[index]);
    return "ext=" + Convert.ToHexString(bytes) + "\n";
  }

  private static (ImmutableArray<ObservableTrace> Traces, DiagnosticBag Diagnostics, ScriptedRunner Runner) Execute(X86OracleRequest request, params RunResult[] results) {
    var runner = new ScriptedRunner(results);
    var diagnostics = new DiagnosticBag();
    return (new X86EmulatorOracle(runner, native: false).Run(request, diagnostics), diagnostics, runner);
  }

  // ---- validation ----

  private static X86OracleRequest Refusal(string key) {
    var plain = File(Observe("eax"), null, "x86", Vector());
    var wide = 0x1_0000_0000UL;
    return key switch {
      "isa" => Snippet(File(Observe("rax"), null, "x64", Vector())),
      "cycles" => Snippet(File(Observe("eax") with { Cycles = true }, null, "x86", Vector())),
      "max-cycles" => Snippet(File(Observe("eax"), new(100, null), "x86", Vector())),
      "max-steps" => Snippet(File(Observe("eax"), new(null, 100), "x86", Vector())),
      "device" => Snippet(File(Observe() with { EventKinds = [TraceEvent.DeviceKind] }, null, "x86", Vector())),
      "memory-write" => Snippet(File(Observe() with { EventKinds = [TraceEvent.MemoryWriteKind] }, null, "x86", Vector())),
      "eip" => Snippet(File(Observe("eip"), null, "x86", Vector())),
      "flag" => Snippet(File(Observe() with { Flags = ["if"] }, null, "x86", Vector())),
      "observed-limit" => Snippet(File(Observe() with { Memory = [new(0x10000, (1 << 20) + 1)] }, null, "x86", Vector())),
      "image-empty" => Snippet(plain, new X86Image(Array.Empty<byte>(), 0x400000, 0x400000)),
      "image-low" => Snippet(plain, new X86Image(new byte[] { 0x90 }, 0xF000, 0xF000)),
      "image-high" => Snippet(plain, new X86Image(new byte[] { 0x90, 0x90 }, 0x7DFFFFFF, 0x7DFFFFFF)),
      "entry-before" => Snippet(plain, new X86Image(new byte[] { 0x90 }, 0x400000, 0x3FFFFF)),
      "entry-after" => Snippet(plain, new X86Image(new byte[] { 0x90 }, 0x400000, 0x400001)),
      "symbol" => Call(plain, "1bad"),
      "no-symbol" => Call(plain, null),
      "snippet-call" => Snippet(File(Observe("eax"), null, "x86", Vector(call: new("cdecl () -> u32", [])))),
      "call-missing" => Call(plain),
      "contract" => Call(File(Observe("eax"), null, "x86", Vector(call: new("pascal () -> u32", [])))),
      "arity" => Call(File(Observe("eax"), null, "x86", Vector(call: new("cdecl (u32, u32) -> u32", [1])))),
      "wide-argument" => Call(File(Observe("eax"), null, "x86", Vector(call: new("cdecl (u32) -> u32", [wide])))),
      "esp" => Snippet(File(Observe("eax"), null, "x86", Vector(initial: State(("esp", 4))))),
      "undefined-flag" => Snippet(File(Observe("eax"), null, "x86", Vector(initial: MachineSnapshot.Empty with { Flags = ImmutableDictionary<string, bool?>.Empty.Add("cf", null) }))),
      "unknown-flag" => Snippet(File(Observe("eax"), null, "x86", Vector(initial: MachineSnapshot.Empty with { Flags = ImmutableDictionary<string, bool?>.Empty.Add("if", true) }))),
      "low-memory" => Snippet(File(Observe("eax"), null, "x86", Vector(initial: MachineSnapshot.Empty with { Memory = [new(0xF000, [1])] }))),
      "harness-memory" => Snippet(File(Observe() with { Memory = [new(0x7DFFFFFF, 2)] }, null, "x86", Vector())),
      "image-memory" => Snippet(File(Observe() with { Memory = [new(0x400002, 4)] }, null, "x86", Vector()), new X86Image(new byte[] { 0x90, 0x90, 0x90, 0x90 }, 0x400000, 0x400000)),
      "ext-symbol" => Snippet(File(Observe(), null, "x86", Vector(events: new ExternalCall("bad symbol", "cdecl", [], 1)))),
      "ext-abi" => Snippet(File(Observe(), null, "x86", Vector(events: new ExternalCall("ext", "pascal", [], 1)))),
      "ext-abi-null" => Snippet(File(Observe(), null, "x86", Vector(events: new ExternalCall("ext", null, [], 1)))),
      "ext-result" => Snippet(File(Observe(), null, "x86", Vector(events: new ExternalCall("ext", "cdecl", [], null)))),
      "ext-wide" => Snippet(File(Observe(), null, "x86", Vector(events: new ExternalCall("ext", "cdecl", [wide], 1)))),
      "ext-two" => Snippet(File(Observe(), null, "x86", Vector(events: [new ExternalCall("ext", "cdecl", [], 1), new ExternalCall("ext", "cdecl", [1], 1)]))),
      "ext-two-abi" => Snippet(File(Observe(), null, "x86", Vector(events: [new ExternalCall("ext", "cdecl", [1], 1), new ExternalCall("ext", "stdcall", [1], 1)]))),
      _ => throw new ArgumentOutOfRangeException(nameof(key), key, null)
    };
  }

  /// <summary>Every request the harness cannot run is refused before a process starts, with the code and the cause.</summary>
  [TestCase("isa", "PLY0050", "not 'x64'")]
  [TestCase("cycles", "PLY3730", "observes cycles")]
  [TestCase("max-cycles", "PLY3730", "observes cycles")]
  [TestCase("max-steps", "PLY3730", "instruction counts")]
  [TestCase("device", "PLY3730", "the event kind 'device'")]
  [TestCase("memory-write", "PLY3730", "the event kind 'memory-write'")]
  [TestCase("eip", "PLY3730", "the register 'eip'")]
  [TestCase("flag", "PLY3730", "the flag 'if'")]
  [TestCase("observed-limit", "PLY0050", "more than 1048576 bytes")]
  [TestCase("image-empty", "PLY0050", "at least one byte")]
  [TestCase("image-low", "PLY0050", "at least one byte")]
  [TestCase("image-high", "PLY0050", "at least one byte")]
  [TestCase("entry-before", "PLY0050", "lies outside the image")]
  [TestCase("entry-after", "PLY0050", "lies outside the image")]
  [TestCase("symbol", "PLY0050", "'1bad' is not a label")]
  [TestCase("no-symbol", "PLY0050", "needs the label")]
  [TestCase("snippet-call", "PLY0050", "names a call")]
  [TestCase("call-missing", "PLY0050", "names no call")]
  [TestCase("contract", "PLY0050", "is not a cdecl, stdcall or fastcall contract")]
  [TestCase("arity", "PLY0050", "passes 1 argument(s) to a contract of 2")]
  [TestCase("wide-argument", "PLY0050", "passes an argument wider than 32 bits")]
  [TestCase("esp", "PLY0050", "sets 'esp'")]
  [TestCase("undefined-flag", "PLY0050", "initial flag 'cf'")]
  [TestCase("unknown-flag", "PLY0050", "initial flag 'if'")]
  [TestCase("low-memory", "PLY3731", "0xF000..0xF000, which is not available to the harness (the lowest address")]
  [TestCase("harness-memory", "PLY3731", "0x7DFFFFFF..0x7E000000, which is not available to the harness (the harness occupies 0x7E000000..0x7FFFFFFF)")]
  [TestCase("image-memory", "PLY3731", "(the code under test occupies 0x400000..0x400003)")]
  [TestCase("ext-symbol", "PLY0050", "needs a label")]
  [TestCase("ext-abi", "PLY0050", "needs a label")]
  [TestCase("ext-abi-null", "PLY0050", "needs a label")]
  [TestCase("ext-result", "PLY0050", "needs a label")]
  [TestCase("ext-wide", "PLY0050", "the external call of 'ext' passes an argument wider than 32 bits")]
  [TestCase("ext-two", "PLY0050", "calls 'ext' under two contracts")]
  [TestCase("ext-two-abi", "PLY0050", "calls 'ext' under two contracts")]
  public void ARequestTheHarnessCannotRunIsRefusedBeforeAnyProcess(string key, string code, string text) {
    var request = Refusal(key);
    var problem = X86OracleHarness.Validate(request)!;
    Assert.That((problem.Code, problem.Message), Is.EqualTo((code, problem.Message)));
    Assert.That(problem.Message, Does.Contain(text));

    var diagnostics = new DiagnosticBag();
    Assert.That(new X86EmulatorOracle(new ScriptedRunner(), native: false).Run(request, diagnostics), Is.Empty);
    Assert.That(diagnostics.Items.Single().Code, Is.EqualTo(code));
  }

  /// <summary>The boundaries just inside every limit are accepted.</summary>
  [Test]
  public void TheBoundariesJustInsideTheLimitsAreAccepted() {
    var observe = Observe("eax") with { Memory = [new(0x10000, 1), new(0x7DFFFFFF, 1), new(0x1000, 0), new(0x20000, (1 << 20) - 2)] };
    var vector = Vector(events: [new ExternalCall("ext", "cdecl", [1], 2), new ExternalCall("ext", "cdecl", [3], 2)]);
    Assert.That(X86OracleHarness.Validate(Snippet(File(observe, null, "x86", vector))), Is.Null);
    Assert.That(X86OracleHarness.Validate(Snippet(File(Observe("eax"), null, "x86", Vector()), new X86Image(new byte[] { 0x90, 0xC3 }, 0x10000, 0x10001))), Is.Null);
    Assert.That(X86OracleHarness.Validate(Call(File(Observe("eax"), null, "x86", Vector(call: new("fastcall (u8, i16, i32) -> void", [1, 2, uint.MaxValue]))))), Is.Null);
  }

  // ---- the harness program ----

  /// <summary>A snippet of assembly is included inline at the code address, and the plan builds and runs it untrusted.</summary>
  [Test]
  public void AnAssemblySnippetIsIncludedInlineAtTheCodeAddress() {
    var request = Snippet(File(Observe("eax"), null, "x86", Vector(initial: State(("eax", 0x12), ("edi", 0xFFFFFFFF)))));
    var harness = new X86OracleHarness();
    var plan = harness.Build(request, request.Vectors.Vectors[0]);
    var source = Text(plan, "harness.s");

    Assert.That(plan.Files.Keys, Is.EquivalentTo(new[] { "code.s", "harness.s", "harness.ld" }));
    Assert.That(Text(plan, "code.s"), Is.EqualTo("  nop\n"));
    Assert.That(plan.Trust, Is.EqualTo(TrustLevel.Untrusted));
    Assert.That(plan.Build.Select(step => step.Toolchain), Is.EqualTo(new[] { "clang", "lld" }));
    Assert.That(plan.Build[0].Arguments, Does.Contain("--target=i386-unknown-linux-gnu"));
    Assert.That(plan.Build[1].Arguments, Is.EqualTo(new[] { "-m", "elf_i386", "-static", "-nostdlib", "--build-id=none", "-T", "harness.ld", "-o", "harness.elf", "harness.o" }));
    Assert.That((plan.Execute.Toolchain, string.Join(" ", plan.Execute.Arguments)), Is.EqualTo(("qemu-i386", "-cpu max harness.elf")));
    Assert.That(Text(plan, "harness.ld"), Does.Contain(".snippet 0x7E000000 : { *(.snippet) } :code").And.Contain(".text 0x7F000000"));
    Assert.That(source, Does.Contain("  .include \"code.s\"\n.intel_syntax noprefix\n  jmp .Lcapture"));
    Assert.That(source, Does.Contain("  push 0x202\n  popfd\n  mov eax, 0x12\n"));
    Assert.That(source, Does.Contain("  mov edi, 0xFFFFFFFF\n  jmp .Lcode\n.Lcapture:"));
    Assert.That(source, Does.Not.Contain("mov eax, 192"));
    Assert.That(source, Does.Contain(".Llog: .zero 4\n"));

    var native = harness.Build(request, request.Vectors.Vectors[0], native: true);
    Assert.That(native.Execute.BuiltProgram, Is.EqualTo("harness.elf"));
  }

  /// <summary>An image is placed at its load address and entered at its entry.</summary>
  [Test]
  public void AnImageIsPlacedAtItsLoadAddressAndEnteredAtItsEntry() {
    var request = Snippet(File(Observe("eax"), null, "x86", Vector()), new X86Image(new byte[] { 0x90, 0x90, 0x40 }, 0x500000, 0x500002));
    var plan = new X86OracleHarness().Build(request, request.Vectors.Vectors[0]);
    Assert.That(plan.Files["code.bin"].ToArray(), Is.EqualTo(new byte[] { 0x90, 0x90, 0x40 }));
    Assert.That(Text(plan, "harness.s"), Does.Contain("jmp .Lcode+2\n").And.Contain(".incbin \"code.bin\"\n  jmp .Lcapture"));
    Assert.That(Text(plan, "harness.ld"), Does.Contain(".snippet 0x500000 :"));
  }

  /// <summary>Every flag set initially is one bit of the pushed EFLAGS image, beside the reserved bit and IF.</summary>
  [Test]
  public void EverySetFlagIsOneBitOfThePushedImage() {
    var initial = MachineSnapshot.Empty with { Flags = _allFlags.ToImmutableDictionary(flag => flag, flag => (bool?)true, StringComparer.Ordinal) };
    var request = Snippet(File(Observe("eax"), null, "x86", Vector(initial: initial)));
    Assert.That(Text(new X86OracleHarness().Build(request, request.Vectors.Vectors[0]), "harness.s"), Does.Contain("  push 0xED7\n  popfd\n"));
  }

  /// <summary>Memory is mapped in whole pages, merged where blocks touch, and the initial bytes are copied.</summary>
  [Test]
  public void MemoryIsMappedInMergedPagesAndTheInitialBytesAreCopied() {
    var initial = MachineSnapshot.Empty with { Memory = [new(0x20FFF, [0xAA, 0xBB]), new(0x30000, []), new(0x50000, [0x01])] };
    var observe = Observe() with { Memory = [new(0x20000, 2), new(0x40000, 1), new(0x22000, 1)] };
    var request = Snippet(File(observe, null, "x86", Vector(initial: initial)));
    var source = Text(new X86OracleHarness().Build(request, request.Vectors.Vectors[0]), "harness.s");

    Assert.That(Count(source, "  mov eax, 192\n"), Is.EqualTo(3));
    Assert.That(source, Does.Contain("  mov ebx, 0x20000\n  mov ecx, 0x3000\n"));
    Assert.That(source, Does.Contain("  mov ebx, 0x40000\n  mov ecx, 0x1000\n"));
    Assert.That(source, Does.Contain("  mov ebx, 0x50000\n  mov ecx, 0x1000\n"));
    Assert.That(source, Does.Contain("  lea esi, [.Linitial0]\n  mov edi, 0x20FFF\n  mov ecx, 2\n  rep movsb"));
    Assert.That(source, Does.Not.Contain(".Linitial1"));
    Assert.That(source, Does.Contain(".Linitial0:\n  .byte 0xAA, 0xBB\n"));
    Assert.That(Count(source, "  lea esi, [.Lmem_prefix]\n"), Is.EqualTo(3));
  }

  /// <summary>Each convention pushes, loads and cleans up the way it is defined, and the call returns into the capture.</summary>
  [TestCase("cdecl (u32, u32) -> u32", new ulong[] { 0xFFFFFFFF, 2 }, new[] { "  push 0x2\n  push 0xFFFFFFFF\n", "  add eax, 8\n" }, new[] { "mov ecx, 0x" + "FFFFFFFF" })]
  [TestCase("stdcall (u32, u32) -> u32", new ulong[] { 0xFFFFFFFF, 2 }, new[] { "  push 0x2\n  push 0xFFFFFFFF\n" }, new[] { "  add eax, " })]
  [TestCase("fastcall (u32, u32, u32) -> u32", new ulong[] { 1, 2, 3 }, new[] { "  push 0x3\n  push 0x202\n", "  mov ecx, 0x1\n  mov edx, 0x2\n" }, new[] { "  push 0x2\n", "  add eax, " })]
  [TestCase("fastcall (u32) -> void", new ulong[] { 5 }, new[] { "  mov ecx, 0x5\n  mov edx, 0x0\n" }, new[] { "  add eax, " })]
  public void EachConventionPushesLoadsAndCleansUpItsWay(string contract, ulong[] arguments, string[] present, string[] absent) {
    var request = Call(File(Observe("eax"), null, "x86", Vector(call: new(contract, [.. arguments]))));
    var source = Text(new X86OracleHarness().Build(request, request.Vectors.Vectors[0]), "harness.s");
    Assert.That(source, Does.Contain("  call routine\n.Lcapture:"));
    Assert.That(source, Does.Not.Contain("  jmp .Lcapture"));
    foreach (var text in present)
      Assert.That(source, Does.Contain(text));
    foreach (var text in absent)
      Assert.That(source, Does.Not.Contain(text));
  }

  /// <summary>A stub logs its index and arguments and returns its scripted result, removing what its convention says.</summary>
  [Test]
  public void StubsLogTheirCallsAndReturnUnderTheirConvention() {
    var vector = Vector(events: [
      new ExternalCall("ext1", "cdecl", [7], 9), new ExternalCall("ext2", "stdcall", [1, 2], 3),
      new ExternalCall("ext3", "fastcall", [1, 2, 3], 4), new ExternalCall("ext1", "cdecl", [8], 9)]);
    var request = Snippet(File(Observe() with { EventKinds = [TraceEvent.ExternalKind] }, null, "x86", vector));
    var source = Text(new X86OracleHarness().Build(request, vector), "harness.s");

    Assert.That(X86OracleHarness.Stubs(vector).Select(stub => (stub.Symbol, stub.Contract.Convention, stub.Contract.Arguments, stub.Result)),
      Is.EqualTo(new[] { ("ext1", "cdecl", 1, 9UL), ("ext2", "stdcall", 2, 3UL), ("ext3", "fastcall", 3, 4UL) }));
    Assert.That(source, Does.Contain("ext1:\n  push ebx\n  mov ebx, dword ptr [.Llog_at]\n  cmp ebx, offset .Llog_end - 8\n  ja .Lstub_full0\n  mov dword ptr [ebx], 0\n  mov eax, dword ptr [esp+8]\n  mov dword ptr [ebx+4], eax\n  add ebx, 8\n"));
    Assert.That(source, Does.Contain("  mov eax, 0x9\n  ret\n.Lstub_full0:"));
    Assert.That(source, Does.Contain("  mov eax, 0x3\n  ret 8\n.Lstub_full1:"));
    Assert.That(source, Does.Contain("  mov dword ptr [ebx+4], ecx\n  mov dword ptr [ebx+8], edx\n  mov eax, dword ptr [esp+8]\n  mov dword ptr [ebx+12], eax\n"));
    Assert.That(source, Does.Contain("  mov eax, 0x4\n  ret 4\n.Lstub_full2:"));
    Assert.That(source, Does.Contain($".Llog: .zero {256 * 16}\n"));
  }

  // ---- reading the capture ----

  /// <summary>A returned run gives the observed registers, their views, ESP's change, the flags and the observed bytes.</summary>
  [Test]
  public void AReturnedCaptureGivesRegistersViewsFlagsAndMemory() {
    var observe = Observe("eax", "cx", "cl", "ch", "esp", "edi") with { Flags = [.. _allFlags], Memory = [new(0x20000, 2), new(0x30000, 1)] };
    var request = Snippet(File(observe, null, "x86", Vector()));
    var (traces, diagnostics, runner) = Execute(request, Ok(Regs(eax: 0x12345678, ecx: 0xAABBCCDD, esp: 0xFFFFFFFC, edi: 7, eflags: 0x257) + "mem=4D00\nmem=FF\next=\n"));

    Assert.That(diagnostics.Items, Is.Empty);
    Assert.That(runner.Plans, Has.Count.EqualTo(1));
    var trace = traces.Single();
    Assert.That(trace.Outcome, Is.EqualTo(TraceOutcome.Returned));
    Assert.That(trace.Final.Registers, Is.EquivalentTo(new System.Collections.Generic.Dictionary<string, ulong> {
      ["eax"] = 0x12345678, ["cx"] = 0xCCDD, ["cl"] = 0xDD, ["ch"] = 0xCC, ["esp"] = 0xFFFFFFFC, ["edi"] = 7
    }));
    Assert.That(_allFlags.Select(flag => trace.Final.Flags[flag]), Is.EqualTo(new bool?[] { true, true, false, false, true, false, true }));
    Assert.That(trace.Final.Memory, Is.EqualTo(new[] { new MemoryBytes(0x20000, [0x4D, 0x00]), new MemoryBytes(0x30000, [0xFF]) }));
    Assert.That(trace.Events, Is.Empty);
  }

  /// <summary>A trap exits with 128 + its signal; the kind follows the signal, and the event only where traps are observed.</summary>
  [TestCase(132, "undefined-instruction", true)]
  [TestCase(133, "breakpoint", true)]
  [TestCase(136, "divide-error", true)]
  [TestCase(139, "access-fault", true)]
  [TestCase(139, "access-fault", false)]
  public void ATrapIsReadFromTheExitStatus(int status, string kind, bool observed) {
    var request = Snippet(File(Observe() with { EventKinds = observed ? [TraceEvent.TrapKind] : [] }, null, "x86", Vector()));
    var (traces, diagnostics, _) = Execute(request, Ok("ext=\n", status));
    Assert.That(diagnostics.Items, Is.Empty);
    Assert.That(traces.Single(), Is.EqualTo(new ObservableTrace(MachineSnapshot.Empty, observed ? [new Trap(kind, null, null)] : [], TraceOutcome.Trapped)));
    Assert.That(X86OracleHarness.TrapKind(status - 128), Is.EqualTo(kind));
  }

  /// <summary>The external calls of the log become events in call order, before a trap or the return.</summary>
  [Test]
  public void TheLogBecomesExternalEventsBeforeTheReturn() {
    var vector = Vector(call: new("cdecl () -> u32", []), events: [new ExternalCall("ext1", "cdecl", [7], 9), new ExternalCall("ext2", "stdcall", [], 3)]);
    var observe = Observe("eax") with { EventKinds = [TraceEvent.ExternalKind, TraceEvent.ReturnKind] };
    var (traces, diagnostics, _) = Execute(Call(File(observe, null, "x86", vector)), Ok(Regs(eax: 9) + Log(0, 7, 1, 0, 8)));
    Assert.That(diagnostics.Items, Is.Empty);
    Assert.That(traces.Single().Events, Is.EqualTo(new TraceEvent[] {
      new ExternalCall("ext1", "cdecl", [7], 9), new ExternalCall("ext2", "stdcall", [], 3), new ExternalCall("ext1", "cdecl", [8], 9), new Return(9)
    }));

    var trapped = Execute(Snippet(File(Observe() with { EventKinds = [TraceEvent.ExternalKind, TraceEvent.TrapKind] }, null, "x86", Vector(events: new ExternalCall("ext1", "cdecl", [7], 9)))), Ok(Log(0, 7), 139));
    Assert.That(trapped.Traces.Single().Events, Is.EqualTo(new TraceEvent[] { new ExternalCall("ext1", "cdecl", [7], 9), new Trap("access-fault", null, null) }));
  }

  /// <summary>The return event carries EAX for a routine that returns a value and none otherwise.</summary>
  [TestCase("cdecl () -> u32", 5UL)]
  [TestCase("cdecl () -> void", null)]
  [TestCase(null, null)]
  public void TheReturnEventCarriesEaxOnlyForAValue(string? contract, ulong? value) {
    var observe = Observe() with { EventKinds = [TraceEvent.ReturnKind] };
    var file = File(observe, null, "x86", Vector(call: contract is null ? null : new(contract, [])));
    var (traces, _, _) = Execute(contract is null ? Snippet(file) : Call(file), Ok(Regs(eax: 5) + "ext=\n"));
    Assert.That(traces.Single().Events, Is.EqualTo(new TraceEvent[] { new Return(value) }));
  }

  private static RunResult Failure(string key) => key switch {
    "build-cause" => Run(RunOutcome.BuildFailed, -1, "", "", Diagnostic.Create(RunnerDiagnostics.BuildFailed, null, "clang", 1) with { Cause = "harness.s:3: error: unknown token\n" }),
    "timeout" => Run(RunOutcome.TimedOut, -1, "", "", Diagnostic.Create(RunnerDiagnostics.TimeLimitExceeded, null, "time", 2000)),
    "limited" => Run(RunOutcome.Completed, 0, Regs() + "ext=\n"),
    "sigbus" => Ok("ext=\n", 135),
    "map-no-pages" => Ok("", 3),
    "log-full" => Ok("ext=\n", 4),
    "exit-1" => Ok("", 1),
    "lines" => Ok(Regs()),
    "unterminated" => Ok(Regs() + "ext="),
    "ext-hex" => Ok(Regs() + "ext=ZZ\n"),
    "ext-header" => Ok(Regs() + "ext=0100\n"),
    "ext-index" => Ok(Regs() + Log(5)),
    "ext-negative" => Ok(Regs() + Log(0xFFFFFFFF)),
    "ext-arguments" => Ok(Regs() + Log(0)),
    "ext-prefix" => Ok(Regs() + "log=\n"),
    "regs" => Ok("regs=00\next=\n"),
    "regs-prefix" => Ok(Regs().Replace("regs=", "rx=", StringComparison.Ordinal) + "ext=\n"),
    _ => throw new ArgumentOutOfRangeException(nameof(key), key, null)
  };

  /// <summary>A run that gives no usable capture is an oracle failure that says why, never an empty trace.</summary>
  [TestCase("build-cause", "ended with BuildFailed: PLY0030: target build failed: 'clang' exited with 1: harness.s:3: error: unknown token")]
  [TestCase("timeout", "ended with TimedOut: PLY0031: time limit of 2000 ms exceeded")]
  [TestCase("limited", "did not run in an isolated process")]
  [TestCase("sigbus", "exited with 135")]
  [TestCase("map-no-pages", "exited with 3")]
  [TestCase("log-full", "exited with 4 after more than 256 external calls")]
  [TestCase("exit-1", "exited with 1")]
  [TestCase("lines", "printed 1 line(s) where the capture has 2")]
  [TestCase("unterminated", "printed 1 line(s) where the capture has 2")]
  [TestCase("ext-hex", "malformed external-call log")]
  [TestCase("ext-header", "malformed external-call log")]
  [TestCase("ext-index", "malformed external-call log")]
  [TestCase("ext-negative", "malformed external-call log")]
  [TestCase("ext-arguments", "malformed external-call log")]
  [TestCase("ext-prefix", "malformed external-call log")]
  [TestCase("regs", "malformed register capture")]
  [TestCase("regs-prefix", "malformed register capture")]
  public void ARunWithoutAUsableCaptureIsAnOracleFailure(string key, string text) {
    var vector = Vector(events: new ExternalCall("ext1", "cdecl", [7], 9));
    var (traces, diagnostics, _) = Execute(Snippet(File(Observe("eax"), null, "x86", vector)), Failure(key));
    Assert.That(traces, Is.Empty);
    var problem = diagnostics.Items.Single();
    Assert.That(problem.Code, Is.EqualTo("PLY0050"));
    Assert.That(problem.Message, Does.Contain(text));
  }

  /// <summary>A range the emulator refused to map is PLY3731 over the vector's pages.</summary>
  [Test]
  public void ARefusedMappingIsPly3731OverThePages() {
    var request = Snippet(File(Observe() with { Memory = [new(0x20010, 4), new(0x40000, 1)] }, null, "x86", Vector()));
    var (traces, diagnostics, _) = Execute(request, Ok("", 3));
    Assert.That(traces, Is.Empty);
    Assert.That(diagnostics.Items.Single().Message, Is.EqualTo("fixture 'x86.unit' places memory at 0x20000..0x40FFF, which is not available to the harness (vector 'v': the emulator refused to map its pages)"));
  }

  /// <summary>An observed range printed malformed or at another length is an oracle failure.</summary>
  [TestCase("mem=4D\n")]
  [TestCase("bytes=4D00\n")]
  public void AMalformedRangeIsAnOracleFailure(string line) {
    var request = Snippet(File(Observe() with { Memory = [new(0x20000, 2)] }, null, "x86", Vector()));
    var (traces, diagnostics, _) = Execute(request, Ok(Regs() + line + "ext=\n"));
    Assert.That(traces, Is.Empty);
    Assert.That(diagnostics.Items.Single().Message, Does.Contain("malformed capture of the range at 0x20000"));
  }

  // ---- the oracle ----

  /// <summary>The oracle names itself, its kind and producer, and the fixture's file once bound to one.</summary>
  [Test]
  public void TheOracleNamesItselfAndItsReference() {
    var oracle = new X86EmulatorOracle(new ScriptedRunner(), native: false);
    Assert.That((oracle.Isa, oracle.Id, oracle.Kind, oracle.Producer, oracle.ReferenceFile, oracle.Native), Is.EqualTo(("x86", "qemu-user", OracleKind.Emulator, "qemu-user", (string?)null, false)));
    var file = File(Observe("eax"), null, "x86", Vector());
    Assert.That(oracle.Bind(Snippet(file)).ReferenceFile, Is.EqualTo("unit.s"));
    Assert.That(oracle.Bind(Snippet(file, new X86Image(new byte[] { 0x90 }, 0x10000, 0x10000))).ReferenceFile, Is.Null);
    Assert.That(new X86EmulatorOracle(new ScriptedRunner(), native: true).Native, Is.True);
    Assert.That(() => new X86EmulatorOracle(null!), Throws.ArgumentNullException);
    Assert.That(() => oracle.Bind(null!), Throws.ArgumentNullException);
  }

  /// <summary>The cross-check runs only with the variable set to 1 on an x86 or x64 Linux host.</summary>
  [TestCase(null, false)]
  [TestCase("0", false)]
  [TestCase("1", true)]
  public void TheNativeCrossCheckNeedsTheVariableAndAnX86LinuxHost(string? variable, bool wanted) {
    var host = OperatingSystem.IsLinux() && RuntimeInformation.ProcessArchitecture is System.Runtime.InteropServices.Architecture.X64 or System.Runtime.InteropServices.Architecture.X86;
    Assert.That(X86EmulatorOracle.NativeHost(variable), Is.EqualTo(wanted && host));
  }

  /// <summary>An image runs through the emulator port; a vector file with calls takes the call shape.</summary>
  [Test]
  public void AnImageRunsThroughTheEmulatorPort() {
    var oracle = new X86EmulatorOracle(new ScriptedRunner(Ok(Regs(eax: 3) + "ext=\n")), native: false);
    var diagnostics = new DiagnosticBag();
    var call = File(Observe("eax"), null, "x86", Vector(call: new("stdcall () -> u32", [])));
    var traces = oracle.Run(call, new EmulatorProgram(new byte[] { 0xC3 }, 0x10000, 0x10000, "protected32"), diagnostics);
    Assert.That(diagnostics.Items, Is.Empty);
    Assert.That(traces.Single().Final.Registers["eax"], Is.EqualTo(3UL));

    var snippet = new X86EmulatorOracle(new ScriptedRunner(Ok(Regs(eax: 4) + "ext=\n")), native: false)
      .Run(File(Observe("eax"), null, "x86", Vector()), new EmulatorProgram(new byte[] { 0x40 }, 0x10000, 0x10000, "protected32"), diagnostics);
    Assert.That(snippet.Single().Final.Registers["eax"], Is.EqualTo(4UL));

    var real = oracle.Run(File(Observe("eax"), null, "x86", Vector()), new EmulatorProgram(new byte[] { 0x90 }, 0x10000, 0x10000, "real16"), diagnostics);
    Assert.That(real, Is.Empty);
    Assert.That(diagnostics.Items.Single().Message, Does.Contain("runs mode protected32, not 'real16'"));
  }

  /// <summary>A fixture without vectors starts no process.</summary>
  [Test]
  public void AFixtureWithoutVectorsStartsNoProcess() {
    var (traces, diagnostics, runner) = Execute(Snippet(File(Observe("eax"), null, "x86")));
    Assert.That((traces.Length, diagnostics.Items.Count, runner.Plans.Count), Is.EqualTo((0, 0, 0)));
  }

  /// <summary>The cross-check runs each harness twice and reports PLY3732 for any difference.</summary>
  [Test]
  public void TheCrossCheckReportsADifference() {
    var request = Snippet(File(Observe("eax"), null, "x86", Vector("a"), Vector("b")));
    var same = Ok(Regs(eax: 1) + "ext=\n");
    var runner = new ScriptedRunner(same, same, same, Ok(Regs(eax: 2) + "ext=\n"));
    var diagnostics = new DiagnosticBag();
    var traces = new X86EmulatorOracle(runner, native: true).Run(request, diagnostics);
    Assert.That(traces, Is.Empty);
    Assert.That(runner.Plans.Select(plan => plan.Execute.BuiltProgram), Is.EqualTo(new[] { null, "harness.elf", null, "harness.elf" }));
    var problem = diagnostics.Items.Single();
    Assert.That(problem.Code, Is.EqualTo("PLY3732"));
    Assert.That(problem.Message, Does.StartWith("native and emulated runs of 'x86.unit' vector 'b' differ: the native capture is 'regs="));

    var agreeing = new X86EmulatorOracle(new ScriptedRunner(same), native: true).Run(request, new DiagnosticBag());
    Assert.That(agreeing, Has.Length.EqualTo(2));
  }

  /// <summary>A difference of outcome, exit status or output is named; equal runs have none.</summary>
  [Test]
  public void TheDifferenceNamesWhatDiffers() {
    var emulated = Ok("regs=00\n");
    Assert.That(X86EmulatorOracle.Difference(emulated, emulated), Is.Null);
    Assert.That(X86EmulatorOracle.Difference(emulated, Run(RunOutcome.TimedOut, -1)), Is.EqualTo("the native run ended with TimedOut, the emulated one with Completed"));
    Assert.That(X86EmulatorOracle.Difference(emulated, Ok("regs=00\n", 139)), Is.EqualTo("the native run exited with 139, the emulated one with 0"));
    Assert.That(X86EmulatorOracle.Difference(emulated, Ok("regs=01\nmem=02\n")), Is.EqualTo("the native capture is 'regs=01 | mem=02', the emulated one 'regs=00'"));
  }

  /// <summary>Bound to a fixture, the oracle answers the requested vectors with their encoded traces.</summary>
  [Test]
  public async Task BoundToAFixtureTheOracleEvaluatesItsVectors() {
    var first = Vector("first", initial: State(("eax", 1)));
    var second = Vector("second", initial: State(("eax", 2)));
    var file = File(Observe("eax"), null, "x86", first, second);
    var oracle = new X86EmulatorOracle(new ScriptedRunner(Ok(Regs(eax: 0x22) + "ext=\n")), native: false).Bind(Snippet(file));
    var request = new OracleRequest("x86.unit", [new TestVector("second", MachineVectorCodec.EncodeInput(second), null)]);

    var result = await oracle.EvaluateAsync(request);
    Assert.That(result.Succeeded, Is.True);
    var expected = MachineVectorCodec.EncodeTrace(new(State(("eax", 0x22)), [], TraceOutcome.Returned), file.Observe);
    Assert.That(result.Outputs.Single(), Is.EqualTo(expected));

    var unknown = await oracle.EvaluateAsync(new OracleRequest("x86.unit", [new TestVector("other", [1, 2, 3], null)]));
    Assert.That(unknown.Diagnostics.Single().Message, Does.Contain("vector 'other' is no vector of 'x86.unit'"));

    var failing = await new X86EmulatorOracle(new ScriptedRunner(Ok("", 1)), native: false).Bind(Snippet(file)).EvaluateAsync(request);
    Assert.That((failing.Outputs.Count, failing.Diagnostics.Single().Message), Is.EqualTo((0, failing.Diagnostics.Single().Message)));
    Assert.That(failing.Diagnostics.Single().Message, Does.Contain("exited with 1"));

    var unbound = await new X86EmulatorOracle(new ScriptedRunner(), native: false).EvaluateAsync(request);
    Assert.That(unbound.Diagnostics.Single().Message, Does.Contain("bound to no fixture"));
  }

  // ---- the calling conventions ----

  /// <summary>A contract names one of the three conventions and integer types of at most 32 bits.</summary>
  [TestCase("cdecl (u32, u32) -> u32", "cdecl", 2, true)]
  [TestCase("stdcall () -> void", "stdcall", 0, false)]
  [TestCase("fastcall (i8, u16, i32) -> i16", "fastcall", 3, true)]
  public void AContractIsRead(string text, string convention, int arguments, bool returns)
    => Assert.That(X86CallContract.Parse(text), Is.EqualTo(new X86CallContract(convention, arguments, returns)));

  /// <summary>Anything else is no contract.</summary>
  [TestCase("pascal () -> u32")]
  [TestCase("cdecl (u64) -> u32")]
  [TestCase("cdecl (u32) -> u64")]
  [TestCase("cdecl(u32) -> u32")]
  [TestCase("sysv () -> i32")]
  public void AnythingElseIsNoContract(string text) => Assert.That(X86CallContract.Parse(text), Is.Null);

  /// <summary>Each convention says which arguments travel in registers and who removes the rest.</summary>
  [Test]
  public void EachConventionPlacesAndRemovesItsArguments() {
    var cdecl = new X86CallContract("cdecl", 3, true);
    var fastcall = new X86CallContract("fastcall", 3, true);
    var single = new X86CallContract("fastcall", 1, true);
    Assert.That((cdecl.RegisterArguments, cdecl.CallerCleanup, cdecl.RegisterOf(0), cdecl.ArgumentRegister("ecx")), Is.EqualTo((0, 12, (string?)null, (int?)null)));
    Assert.That((fastcall.RegisterArguments, fastcall.CallerCleanup), Is.EqualTo((2, 0)));
    Assert.That(new[] { fastcall.RegisterOf(0), fastcall.RegisterOf(1), fastcall.RegisterOf(2) }, Is.EqualTo(new[] { "ecx", "edx", null }));
    Assert.That(new[] { fastcall.ArgumentRegister("ecx"), fastcall.ArgumentRegister("edx"), fastcall.ArgumentRegister("eax") }, Is.EqualTo(new int?[] { 0, 1, null }));
    Assert.That((single.ArgumentRegister("ecx"), single.ArgumentRegister("edx")), Is.EqualTo(((int?)0, (int?)null)));
    Assert.That(new X86CallContract("stdcall", 2, false).CallerCleanup, Is.Zero);
    Assert.That((X86CallContract.IsConvention("cdecl"), X86CallContract.IsConvention("sysv"), X86CallContract.IsConvention(null)), Is.EqualTo((true, false, false)));
  }

  /// <summary>The general registers, their 16-bit halves and the byte registers are observable; the rest is not.</summary>
  [TestCase("eax", true)]
  [TestCase("sp", true)]
  [TestCase("bh", true)]
  [TestCase("eip", false)]
  [TestCase("eflags", false)]
  [TestCase("sil", false)]
  public void TheObservableRegisters(string name, bool observable) => Assert.That(X86OracleHarness.Observes(name), Is.EqualTo(observable));

  /// <summary>A signal the harness does not handle has no trap kind.</summary>
  [Test]
  public void AnUnhandledSignalHasNoTrapKind() => Assert.That(X86OracleHarness.TrapKind(7), Is.Null);

  /// <summary>The registry's three codes are the oracle's diagnostics.</summary>
  [Test]
  public void TheDiagnosticsAreRegistered() {
    Assert.That(new[] { X86OracleDiagnostics.Unobservable.Code, X86OracleDiagnostics.Unplaceable.Code, X86OracleDiagnostics.NativeDiffers.Code }, Is.EqualTo(new[] { "PLY3730", "PLY3731", "PLY3732" }));
    Assert.That(new[] { X86OracleDiagnostics.Unobservable, X86OracleDiagnostics.Unplaceable, X86OracleDiagnostics.NativeDiffers }.Select(descriptor => descriptor.ExitCode), Has.All.EqualTo(ExitCode.OracleFailure));
  }

  private static string Text(RunPlan plan, string file) => Encoding.ASCII.GetString(plan.Files[file].Span);

  private static int Count(string text, string part) => (text.Length - text.Replace(part, "", StringComparison.Ordinal).Length) / part.Length;

}
