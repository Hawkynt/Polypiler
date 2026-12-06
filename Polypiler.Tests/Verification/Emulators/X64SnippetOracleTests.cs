using System;
using System.Buffers.Binary;
using System.Collections.Immutable;
using System.Linq;
using System.Text;
using NUnit.Framework;
using Polypiler.Core;
using Polypiler.Core.MachineSemantics.Tracing;
using Polypiler.Core.Verification.Emulators;
using Polypiler.Core.Verification.Running;
using static Polypiler.Tests.Verification.Oracles.Support.OracleTesting;

namespace Polypiler.Tests.Verification.Emulators;

[TestFixture]
public sealed class X64SnippetOracleTests {

  private const ulong Address = 0x500000;

  private static readonly byte[] _code = [0x89, 0xF8, 0xF9, 0xFD];

  private static EmulatorProgram Program => new(_code, Address, Address, "long64");

  private static TraceProjection Projection => TraceProjection.Nothing with { Registers = ["rax", "rdi", "r8"], Flags = ["cf", "df", "of"] };

  private static MachineSnapshot Initial => MachineSnapshot.Empty with {
    Registers = ImmutableDictionary<string, ulong>.Empty.Add("rax", ulong.MaxValue).Add("rdi", 0x1234567880000001).Add("r8", 0x1122334455667788)
  };

  private static ObservableTrace Expected(ulong rax) => new(MachineSnapshot.Empty with {
    Registers = ImmutableDictionary<string, ulong>.Empty.Add("rax", rax).Add("rdi", 0x1234567880000001).Add("r8", 0x1122334455667788),
    Flags = ImmutableDictionary<string, bool?>.Empty.Add("cf", true).Add("df", true).Add("of", false)
  }, [], TraceOutcome.Returned);

  private static MachineVector Vector(string name = "write-eax", ulong rax = 0x80000001) => new(name, null, Initial, Expected(rax));

  private static MachineVectorFile Vectors(TraceProjection observe, params MachineVector[] vectors)
    => new("x64-snippet.fixture", "x64", new("reference-run", "qemu-user", "pinned original fixture"), observe, null, [.. vectors]);

  [Test]
  public void BuildsUntrustedPlansAndReturnsProjectedTracesInOrder() {
    var first = Vector();
    var second = Vector("second", 0x1234);
    var vectors = Vectors(Projection, first, second);
    var runner = new ScriptedRunner(Completed(Capture(0x80000001)), Completed(Capture(0x1234)));
    var oracle = new X64SnippetOracle(runner);
    var diagnostics = new DiagnosticBag();

    var traces = oracle.Run(vectors, Program, diagnostics);

    Assert.That(oracle.Isa, Is.EqualTo("x64"));
    Assert.That(diagnostics.Items, Is.Empty);
    Assert.That(traces, Has.Length.EqualTo(2));
    Assert.That(traces[0], Is.EqualTo(first.Expected));
    Assert.That(traces[1], Is.EqualTo(second.Expected));
    foreach (var plan in runner.Plans) {
      Assert.That(plan.Trust, Is.EqualTo(TrustLevel.Untrusted));
      Assert.That(plan.Build.Select(step => step.Toolchain), Is.EqualTo(new[] { "clang", "lld" }));
      Assert.That(plan.Build[1].Arguments, Does.Contain("--section-start=.snippet=0x500000"));
      Assert.That(plan.Execute.Toolchain, Is.EqualTo("qemu-user"));
      Assert.That(plan.Execute.Arguments.Take(2), Is.EqualTo(new[] { "-cpu", "max" }));
      Assert.That(plan.Files["snippet.bin"].ToArray(), Is.EqualTo(_code));
      var wrapper = Encoding.ASCII.GetString(plan.Files["wrapper.s"].Span);
      Assert.That(wrapper, Does.Contain(".incbin \"snippet.bin\"").And.Contain("pushfq").And.Contain("0xFFFFFFFFFFFFFFFF"));
    }
  }

  [Test]
  public void LoadsAnExplicitModeledFlagBeforeItsSnippet() {
    var vector = Vector() with { Initial = Initial with { Flags = ImmutableDictionary<string, bool?>.Empty.Add("of", true) } };
    var runner = new ScriptedRunner(Completed(Capture(0x80000001)));
    var diagnostics = new DiagnosticBag();

    Assert.That(new X64SnippetOracle(runner).Run(Vectors(Projection, vector), Program, diagnostics), Has.Length.EqualTo(1));
    var wrapper = Encoding.ASCII.GetString(runner.Plans.Single().Files["wrapper.s"].Span);
    Assert.That(wrapper, Does.Contain("pushq $2562\n  popfq"));
  }

  [Test]
  public void ACompletedRunStillNeedsVerifiedIsolation() {
    var runner = new ScriptedRunner(Completed(Capture(0x80000001)) with { Isolation = IsolationLevel.Limited });
    var diagnostics = new DiagnosticBag();

    Assert.That(new X64SnippetOracle(runner).Run(Vectors(Projection, Vector()), Program, diagnostics), Is.Empty);
    Assert.That(diagnostics.Items.Select(item => item.Code), Is.EqualTo(new[] { "PLY0050" }));
  }

  [TestCase(0, false)]
  [TestCase(1, true)]
  [TestCase(511, true)]
  [TestCase(512, true)]
  [TestCase(513, false)]
  public void SnippetsEnforceTheByteLimit(int size, bool admitted) {
    var waiting = new ScriptedRunner(Completed(Capture(0x80000001)));
    var diagnostics = new DiagnosticBag();
    var program = Program with { Image = new byte[size] };

    var traces = new X64SnippetOracle(waiting).Run(Vectors(Projection, Vector()), program, diagnostics);

    Assert.That(waiting.Plans, Has.Count.EqualTo(admitted ? 1 : 0));
    Assert.That(traces, Has.Length.EqualTo(admitted ? 1 : 0));
    Assert.That(diagnostics.ErrorCount, Is.EqualTo(admitted ? 0 : 1));
  }

  [TestCase("call", "call")]
  [TestCase("memory", "memory")]
  [TestCase("cycles", "cycles")]
  [TestCase("max-cycles", "cycles")]
  [TestCase("steps", "instruction")]
  [TestCase("event", "event")]
  [TestCase("isa", "x64")]
  [TestCase("mode", "long64")]
  [TestCase("load-address", "0x500000")]
  [TestCase("address", "0x500000")]
  [TestCase("register", "rsp")]
  [TestCase("flag", "if")]
  [TestCase("initial-register", "eax")]
  [TestCase("initial-flag", "cf")]
  [TestCase("initial-unknown-flag", "if")]
  [TestCase("initial-memory", "memory")]
  public void RefusesUnsupportedRequestsBeforeRunningAnyTool(string kind, string detail) {
    var runner = new ScriptedRunner();
    var diagnostic = new DiagnosticBag();
    var vector = Vector();
    var projection = Projection;
    var program = Program;
    var isa = "x64";
    MachineLimits? limits = null;
    switch (kind) {
      case "call": vector = vector with { Call = new("sysv () -> i32", []) }; break;
      case "memory": projection = projection with { Memory = [new(Address, 1)] }; break;
      case "cycles": projection = projection with { Cycles = true }; break;
      case "max-cycles": limits = new(10, null); break;
      case "steps": limits = new(null, 10); break;
      case "event": projection = projection with { EventKinds = ["external"] }; break;
      case "isa": isa = "i386"; break;
      case "mode": program = program with { Mode = "protected32" }; break;
      case "load-address": program = program with { LoadAddress = Address + 1 }; break;
      case "address": program = program with { Entry = Address + 1 }; break;
      case "register": projection = projection with { Registers = ["rsp"] }; break;
      case "flag": projection = projection with { Flags = ["if"] }; break;
      case "initial-register":
        vector = vector with { Initial = Initial with { Registers = Initial.Registers.Add("eax", 0) } };
        break;
      case "initial-flag":
        vector = vector with { Initial = Initial with { Flags = Initial.Flags.Add("cf", null) } };
        break;
      case "initial-unknown-flag":
        vector = vector with { Initial = Initial with { Flags = Initial.Flags.Add("if", true) } };
        break;
      case "initial-memory":
        vector = vector with { Initial = Initial with { Memory = [new(Address, [0])] } };
        break;
    }

    var vectors = new MachineVectorFile("unsupported", isa, new("reference-run", "hand", "test"), projection, limits, [Vector(), vector]);
    Assert.That(new X64SnippetOracle(runner).Run(vectors, program, diagnostic), Is.Empty);
    Assert.That(runner.Plans, Is.Empty);
    Assert.That(diagnostic.Items, Has.Exactly(1).Matches<Diagnostic>(item => item.Code == "PLY0050" && item.Message.Contains(detail, StringComparison.OrdinalIgnoreCase)));
  }

  [Test]
  public void ProjectsAllSupportedRegistersAndModeledFlags() {
    string[] registers = ["rax", "rcx", "rdx", "rbx", "rbp", "rsi", "rdi", "r8", "r9", "r10", "r11", "r12", "r13", "r14", "r15"];
    string[] flags = ["cf", "pf", "af", "zf", "sf", "df", "of"];
    var capture = new byte[16 * sizeof(ulong)];
    var expectedRegisters = ImmutableDictionary.CreateBuilder<string, ulong>(StringComparer.Ordinal);
    for (var index = 0; index < registers.Length; ++index) {
      var value = 0x1000UL + (ulong)index;
      BinaryPrimitives.WriteUInt64LittleEndian(capture.AsSpan(index * sizeof(ulong)), value);
      expectedRegisters[registers[index]] = value;
    }

    // Set CF(0), PF(2), AF(4), ZF(6), SF(7), DF(10), OF(11) plus reserved bit 1 and IF(9).
    BinaryPrimitives.WriteUInt64LittleEndian(capture.AsSpan(15 * sizeof(ulong)), 0x0ED7UL);
    var expectedFlags = flags.ToImmutableDictionary(name => name, _ => (bool?)true, StringComparer.Ordinal);
    var projection = TraceProjection.Nothing with { Registers = [.. registers], Flags = [.. flags] };
    var runner = new ScriptedRunner(Completed(capture));
    var diagnostics = new DiagnosticBag();

    var trace = new X64SnippetOracle(runner).Run(Vectors(projection, Vector()), Program, diagnostics).Single();

    Assert.That(diagnostics.Items, Is.Empty);
    Assert.That(trace.Final.Registers, Is.EqualTo(expectedRegisters.ToImmutable()));
    Assert.That(trace.Final.Flags, Is.EqualTo(expectedFlags));
    Assert.That(trace.Outcome, Is.EqualTo(TraceOutcome.Returned));
  }

  [Test]
  public void GuardsAgainstNullArguments() {
    Assert.That(() => new X64SnippetOracle(null!), Throws.TypeOf<ArgumentNullException>());
    var oracle = new X64SnippetOracle(new ScriptedRunner());
    var vectors = Vectors(Projection, Vector());
    var diagnostics = new DiagnosticBag();
    Assert.That(() => oracle.Run(null!, Program, diagnostics), Throws.TypeOf<ArgumentNullException>());
    Assert.That(() => oracle.Run(vectors, null!, diagnostics), Throws.TypeOf<ArgumentNullException>());
    Assert.That(() => oracle.Run(vectors, Program, null!), Throws.TypeOf<ArgumentNullException>());
  }

  [Test]
  public void NonCompletedIsolatedOutcomeProducesNoTrace() {
    var runner = new ScriptedRunner(Run(RunOutcome.TimedOut, -1) with { Isolation = IsolationLevel.Isolated });
    var diagnostics = new DiagnosticBag();

    Assert.That(new X64SnippetOracle(runner).Run(Vectors(Projection, Vector()), Program, diagnostics), Is.Empty);
    Assert.That(diagnostics.Items.Select(item => item.Code), Is.EqualTo(new[] { "PLY0050" }));
  }

  [TestCase(1, 0)]
  [TestCase(-1, 0)]
  [TestCase(0, 132)]
  [TestCase(0, 1)]
  public void NoTraceIsPublishedForBadLengthOrGuestExit(int lengthChange, int exit) {
    var capture = Capture(0x80000001);
    Array.Resize(ref capture, capture.Length + lengthChange);
    var runner = new ScriptedRunner(Completed(Capture(0x80000001)), Completed(capture) with { ExitCode = exit });
    var diagnostics = new DiagnosticBag();

    var traces = new X64SnippetOracle(runner).Run(Vectors(Projection, Vector(), Vector("second")), Program, diagnostics);

    Assert.That(traces, Is.Empty);
    Assert.That(diagnostics.Items.Select(item => item.Code), Is.EqualTo(new[] { "PLY0050" }));
  }

  [Test]
  public void PreservesTheExistingIsolationRefusal() {
    var problem = Diagnostic.Create(RunnerDiagnostics.IsolationUnavailable, null);
    var runner = new ScriptedRunner(Run(RunOutcome.Refused, -1, diagnostics: [problem]));
    var diagnostics = new DiagnosticBag();

    Assert.That(new X64SnippetOracle(runner).Run(Vectors(Projection, Vector()), Program, diagnostics), Is.Empty);
    Assert.That(runner.Plans.Single().Trust, Is.EqualTo(TrustLevel.Untrusted));
    Assert.That(diagnostics.Items, Is.EqualTo(new[] { problem }));
  }

  private static RunResult Completed(byte[] bytes)
    => Run(RunOutcome.Completed, 0) with { Isolation = IsolationLevel.Isolated, Stdout = bytes };

  private static byte[] Capture(ulong rax) {
    // Format: RAX, RCX, RDX, RBX, RBP, RSI, RDI, R8..R15, RFLAGS.
    var values = new ulong[16];
    values[0] = rax;
    values[6] = 0x1234567880000001;
    values[7] = 0x1122334455667788;
    values[15] = 0x603;
    var bytes = new byte[values.Length * sizeof(ulong)];
    for (var index = 0; index < values.Length; ++index)
      BinaryPrimitives.WriteUInt64LittleEndian(bytes.AsSpan(index * sizeof(ulong)), values[index]);
    return bytes;
  }

}
