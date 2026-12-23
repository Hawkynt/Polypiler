using System;
using System.Collections.Generic;
using System.Globalization;
using System.IO;
using System.Linq;
using System.Security.Cryptography;
using System.Text;
using System.Threading.Tasks;
using NUnit.Framework;
using Polypiler.Core;
using Polypiler.Core.Backends.DosCom;
using Polypiler.Core.BinaryFormats;
using Polypiler.Core.Frontends.Perl;
using Polypiler.Core.IR;
using Polypiler.Core.MachineSemantics.X86.RealMode;
using Polypiler.Core.Verification.Running;
using Polypiler.Prototype.Testing;
using Polypiler.Tests.Acceptance.Infra;
using Polypiler.Tooling.Toolchains;
using Polypiler.Tests.Verification.Running.Support;
using Reqnroll;

namespace Polypiler.Tests.Acceptance.Retro;

/// <summary>The steps of <c>tests/features/retro/isa-x86-16-perl-exit-com.feature</c>.</summary>
[Binding, Scope(Feature = "Emit a Perl process status as an 8086 DOS COM program")]
public sealed class DosComExitEmitSteps {

  private IrModule _module = null!;
  private int _declared;
  private BinaryResult<GeneratedFile> _emitted = null!;

  [Given("the Perl function Run that returns 42 under the explicit i32 contract")]
  public void Run42() => this.Import(File.ReadAllText(Path.Combine(DosComExitEmit.Fixtures, "RUN.PL")), 42);

  [Given("the same entry returns 256")]
  public void Run256() => this.Import("use strict; use warnings; sub Run { return 256; }\n", 256);

  [When("its IR is emitted as a DOS COM process")]
  public void Emit() => this._emitted = DosComExitEmitter.Emit(this._module, "Run");

  [Then("the artifact matches the NASM reference and the decoder reads its exit routine")]
  public async Task MatchesNasm() {
    var bytes = this.Artifact();
    var nasm = await DosComExitEmit.AssembleAsync(this._declared);
    var listing = await DosComExitEmit.DisassembleAsync(bytes);
    Assert.Multiple(() => {
      Assert.That(bytes, Is.EqualTo(nasm), "NASM assembles EXIT.ASM with STATUS=42 to the same bytes");
      Assert.That(bytes, Is.EqualTo(File.ReadAllBytes(Path.Combine(PrototypeFixture.RepositoryRoot, "tests", "fixtures", "batch", "dos622", "PLYRC.COM"))));
      Assert.That(DosComExitEmit.Decoded(bytes), Is.EqualTo(listing), "the typed decoder reads what NDISASM reads");
      Assert.That(listing, Is.EqualTo(new[] { "mov ax,0x4c2a", "int byte 0x21" }));
    });
  }

  [Then("^a native DOS process exits with status ([0-9]+)$")]
  public async Task ExitsWith(int status) {
    var observed = await DosComExitEmit.RunInDosBoxAsync(new Dictionary<string, byte[]> { ["PROGRAM.COM"] = this.Artifact() });
    Assert.That(observed, Is.EqualTo($"PROGRAM.COM={status}\r\n"));
  }

  [Then("^emission reports \"([^\"]+)\" and creates no artifact$")]
  public void Refused(string code) {
    Assert.That(this._emitted.Value, Is.Null);
    Assert.That(this._emitted.Problems.Select(problem => problem.Code), Is.EqualTo(new[] { code }));
  }

  private void Import(string source, int declared) {
    var imported = PerlFrontend.Import("RUN.PL", source, new PerlImportOptions { Contracts = File.ReadAllText(Path.Combine(DosComExitEmit.Fixtures, "RUN.CONTRACT")) });
    Assert.That(imported.Module, Is.Not.Null, string.Join("\n", imported.Diagnostics));
    this._module = imported.Module!;
    this._declared = declared;
  }

  private byte[] Artifact() {
    Assert.That(this._emitted.Succeeded, Is.True, string.Join("\n", this._emitted.Problems));
    Assert.That(this._emitted.Value!.Path, Is.EqualTo(DosComExitEmitter.Artifact));
    return this._emitted.Value.BinaryContent!;
  }

}

/// <summary>
/// The oracles of #1652, each run through the sandboxed runner: NASM assembles <c>EXIT.ASM</c> for a
/// status and NDISASM disassembles an artifact (toolchain <c>nasm</c>), and DOSBox-X runs COM programs
/// and records the status DOS gives each one through <c>ERRORLEVEL</c> (toolchain <c>dosbox-x</c>).
/// </summary>
public static class DosComExitEmit {

  /// <summary>The fixtures of the issue.</summary>
  public static readonly string Fixtures = Path.Combine(PrototypeFixture.RepositoryRoot, "tests", "fixtures", "retro", "x86-16", "exit-emit");

  private const string _trace = "TRACE.TXT";

  /// <summary>Assembles <c>EXIT.ASM</c> with NASM for a status.</summary>
  /// <param name="status">The status, defined as <c>STATUS</c>.</param>
  /// <returns>The bytes NASM writes.</returns>
  public static async Task<byte[]> AssembleAsync(int status) {
    Require("nasm");
    var run = await RunAsync(new(Files(("EXIT.ASM", File.ReadAllBytes(Path.Combine(Fixtures, "EXIT.ASM")))), [],
      new ProcessSpec("nasm", "-f", "bin", "-DSTATUS=" + status.ToString(CultureInfo.InvariantCulture), "EXIT.ASM", "-o", "EXIT.COM"), RunLimits.Default, TrustLevel.Trusted) { Collect = ["EXIT.COM"] });
    Assert.That((run.Outcome, run.ExitCode), Is.EqualTo((RunOutcome.Completed, 0)), Encoding.UTF8.GetString(run.Stderr.Span));
    return run.Collected["EXIT.COM"].ToArray();
  }

  /// <summary>Disassembles a COM program with NDISASM at offset 0100h; NDISASM is the disassembler of the toolchain <c>nasm</c> and runs beside it, outside the sandbox, as the cc65 oracles do.</summary>
  /// <param name="program">The program.</param>
  /// <returns>The instruction text of each line.</returns>
  public static Task<string[]> DisassembleAsync(byte[] program) {
    Require("nasm");
    var directory = Directory.CreateTempSubdirectory("polypiler-ndisasm-").FullName;
    try {
      var path = Path.Combine(directory, "PROGRAM.COM");
      File.WriteAllBytes(path, program);
      var result = new ProcessRunner().Run(["ndisasm", "-b", "16", "-o", "0x100", path], TimeSpan.FromSeconds(30));
      Assert.That((result.ExitCode, result.TimedOut), Is.EqualTo((0, false)), result.StandardOutput + result.StandardError);
      return Task.FromResult<string[]>([.. result.StandardOutput.Split('\n', StringSplitOptions.RemoveEmptyEntries).Select(line => line[28..].Trim())]);
    } finally {
      Directory.Delete(directory, true);
    }
  }

  /// <summary>The instructions of a COM program as the typed 8086 decoder reads them from PSP:0100h, written as NASM writes them.</summary>
  /// <param name="program">The program.</param>
  /// <returns>One text per instruction, up to the end of the program.</returns>
  public static string[] Decoded(byte[] program) {
    var image = new BinaryImage("com", "i8086", "real16", Polypiler.Core.MachineSemantics.ByteOrder.Little, [new("code", 0x1100, program, (ulong)program.Length, true, false, true)], [], [], [], [0x1100]);
    var decoder = new X86RealModeDecoder();
    var problems = new DiagnosticBag();
    var lines = new List<string>();
    for (ushort offset = 0x100; offset < 0x100 + program.Length;) {
      var instruction = decoder.Decode(image, 0x100, offset, problems);
      Assert.That(instruction, Is.Not.Null, string.Join("\n", problems.Items));
      lines.Add(NasmFormatter.Format(instruction!.Value));
      offset += (ushort)instruction.Value.Bytes.Length;
    }

    return [.. lines];
  }

  /// <summary>
  /// Runs COM programs in DOSBox-X, in the order of their names, and gives the trace of the statuses
  /// DOS reports: one line <c>&lt;name&gt;=&lt;status&gt;</c> per program, CR LF.
  /// </summary>
  /// <param name="programs">The programs by their 8.3 names.</param>
  /// <returns>The trace.</returns>
  public static async Task<string> RunInDosBoxAsync(IReadOnlyDictionary<string, byte[]> programs) {
    Require("dosbox-x");
    var files = programs.ToDictionary(pair => pair.Key, pair => (ReadOnlyMemory<byte>)pair.Value, StringComparer.Ordinal);
    files["STATUS.BAT"] = Encoding.ASCII.GetBytes(StatusBatch(programs.Keys.Order(StringComparer.Ordinal)));
    files["dosbox.conf"] = Encoding.ASCII.GetBytes(string.Join("\r\n",
      "[sdl]", "autolock=false", "[dosbox]", "quit warning=false", "fastbioslogo=true", "startbanner=false",
      "[cpu]", "cycles=max", "[autoexec]", "mount c .", "c:", "CALL STATUS.BAT", "exit", ""));
    var emulator = new ProcessSpec("dosbox-x", "-fastlaunch", "-nomenu", "-conf", "dosbox.conf") {
      Environment = new Dictionary<string, string>(StringComparer.Ordinal) { ["SDL_VIDEODRIVER"] = "dummy", ["SDL_AUDIODRIVER"] = "dummy" }
    };
    var run = await RunAsync(new(files, [], emulator, RunLimits.Default, TrustLevel.Trusted) { Collect = [_trace] });
    Assert.That(run.Outcome, Is.EqualTo(RunOutcome.Completed), Encoding.UTF8.GetString(run.Stderr.Span));
    Assert.That(run.Collected.ContainsKey(_trace), Is.True, "DOSBox-X wrote no trace");
    return Encoding.ASCII.GetString(run.Collected[_trace].Span);
  }

  /// <summary>
  /// A batch file that runs each program and appends the status DOS reports for it: <c>IF ERRORLEVEL n</c>
  /// holds for every status of at least <c>n</c>, so the tests from 255 down to 0 meet the status first.
  /// </summary>
  /// <param name="programs">The programs, in the order they run.</param>
  /// <returns>The batch text, CR LF.</returns>
  public static string StatusBatch(IEnumerable<string> programs) {
    var lines = new List<string> { "@ECHO OFF" };
    var index = 0;
    foreach (var program in programs) {
      lines.Add(program);
      for (var status = DosComExitEmitter.MaxStatus; status >= 0; status--)
        lines.Add($"IF ERRORLEVEL {status} GOTO P{index}S{status}");
      for (var status = DosComExitEmitter.MaxStatus; status >= 0; status--)
        lines.AddRange([$":P{index}S{status}", $"ECHO {program}={status}>> {_trace}", $"GOTO P{index}"]);
      lines.Add($":P{index}");
      index++;
    }

    return string.Join("\r\n", lines) + "\r\n";
  }

  private static void Require(string toolchain) => new RequiresToolchainAttribute(toolchain).Check(Environment.GetEnvironmentVariable("POLYPILER_REQUIRE_TOOLCHAINS"));

  private static Dictionary<string, ReadOnlyMemory<byte>> Files(params (string Name, byte[] Bytes)[] files)
    => files.ToDictionary(file => file.Name, file => (ReadOnlyMemory<byte>)file.Bytes, StringComparer.Ordinal);

  private static Task<RunResult> RunAsync(RunPlan plan) => new CrossLanguageRunner(RunnerTesting.Host, RunnerTesting.Toolchains).RunAsync(plan);

}

/// <summary>
/// #1652 beyond the scenarios: every status NASM assembles from <c>EXIT.ASM</c> is the emitted program,
/// DOSBox-X ends each boundary program with its status, and the licensed MS-DOS 6.22 guest does the
/// same with the trace <c>EXPECTED.TXT</c> pins.
/// </summary>
[TestFixture, Layer("basic"), Category("Acceptance")]
public sealed class DosComExitEmitOracleTests {

  private static readonly int[] _boundaries = [0, 1, 254, 255, 42];

  /// <summary>Test design "All byte values": NASM, run for every status, assembles the emitted bytes.</summary>
  [Test, Category("EndToEnd")]
  public async Task Nasm_AssemblesEveryEmittedStatus([Range(0, DosComExitEmitter.MaxStatus, 51)] int first) {
    for (var status = first; status < Math.Min(first + 51, DosComExitEmitter.MaxStatus + 1); status++)
      Assert.That(await DosComExitEmit.AssembleAsync(status), Is.EqualTo(Emitted(status)), $"status {status}");
  }

  /// <summary>The committed NASM reference is what NASM assembles today.</summary>
  [Test, Category("EndToEnd")]
  public async Task TheGoldenReference_IsWhatNasmAssembles() {
    var golden = File.ReadAllLines(Path.Combine(DosComExitEmit.Fixtures, "golden", "nasm-statuses.txt"));
    Assert.That(golden, Has.Length.EqualTo(DosComExitEmitter.MaxStatus + 1));
    foreach (var status in _boundaries)
      Assert.That(golden[status], Is.EqualTo($"{status} {Convert.ToHexString(await DosComExitEmit.AssembleAsync(status)).Chunk(2).Select(pair => new string(pair)).Aggregate((a, b) => a + " " + b)}"));
  }

  /// <summary>Test design "Lower and upper boundaries": DOS ends each emitted program with its status.</summary>
  [Test, Category("EndToEnd")]
  public async Task DosBox_EndsEachBoundaryProgramWithItsStatus() {
    var programs = _boundaries.ToDictionary(status => $"S{status}.COM", Emitted);
    var trace = await DosComExitEmit.RunInDosBoxAsync(programs);
    Assert.That(trace, Is.EqualTo(string.Concat(programs.Keys.Order(StringComparer.Ordinal).Select(name => $"{name}={name[1..^4]}\r\n"))));
  }

  /// <summary>The batch file tests every status from the highest down, so the first that holds is the status.</summary>
  [Test]
  public void TheStatusBatch_TestsFromTheHighestStatusDown() {
    var lines = DosComExitEmit.StatusBatch(["A.COM"]).Split("\r\n");
    Assert.Multiple(() => {
      Assert.That(lines[..4], Is.EqualTo(new[] { "@ECHO OFF", "A.COM", "IF ERRORLEVEL 255 GOTO P0S255", "IF ERRORLEVEL 254 GOTO P0S254" }));
      Assert.That(lines[257], Is.EqualTo("IF ERRORLEVEL 0 GOTO P0S0"));
      Assert.That(lines[^5..], Is.EqualTo(new[] { ":P0S0", "ECHO A.COM=0>> TRACE.TXT", "GOTO P0", ":P0", "" }));
    });
  }

  /// <summary>The genuine MS-DOS 6.22 guest ends the emitted programs with their statuses.</summary>
  [Test, Category("ExternalInterop")]
  public void NativeDos_ExitsWithTheEmittedStatuses() {
    var guest = Batch.DosCommandOracleTests.Guest();
    var scratch = Directory.CreateTempSubdirectory("polypiler-com-emit-native-").FullName;
    try {
      var files = _boundaries.Select(status => {
        var path = Path.Combine(scratch, $"S{status}.COM");
        File.WriteAllBytes(path, Emitted(status));
        return new Batch.DosCommandOracle.FixtureFile(path, $"S{status}.COM");
      }).ToArray();
      var run = guest.Run(Path.Combine(DosComExitEmit.Fixtures, "NATIVE.BAT"), files, TimeSpan.FromSeconds(20));
      Assert.That(run.TimedOut, Is.False);
      Assert.That(run.Trace, Is.EqualTo(File.ReadAllText(Path.Combine(DosComExitEmit.Fixtures, "EXPECTED.TXT"))));
    } finally {
      Directory.Delete(scratch, true);
    }
  }

  private static byte[] Emitted(int status) {
    var module = new IrModule("run", [new IrFunction("Run", true, IrType.I32, [], [], new IrBlock([new IrReturn(new IrConst(IrType.I32, status))]))]);
    var result = DosComExitEmitter.Emit(module, "Run");
    Assert.That(result.Succeeded, Is.True, string.Join("\n", result.Problems));
    return result.Value!.BinaryContent!;
  }

}
