using System;
using System.Buffers.Binary;
using System.IO;
using System.Linq;
using System.Security.Cryptography;
using System.Text;
using NUnit.Framework;
using Polypiler.Core.MachineSemantics;
using Polypiler.Core.MachineSemantics.Tracing;
using Polypiler.Core.Verification.Running;
using Polypiler.Prototype.Testing;
using Polypiler.Tooling;
using Polypiler.Tooling.Machine;
using static Polypiler.Tests.Verification.Oracles.Support.OracleTesting;

namespace Polypiler.Tests.Tooling.MachineVectors;

/// <summary>
/// <c>polypiler-tooling machine vectors</c> (#941) with a scripted runner: the command line, the check
/// of the expected traces, the rewrite with the emulator's provenance and every way a file fails. The
/// run through the real emulator is <c>isa-x86-oracle.feature</c>.
/// </summary>
[TestFixture]
public sealed class VectorsCommandTests {

  private string _root = null!;
  private string _fixtures = null!;

  [SetUp]
  public void CreateRepository() {
    this._root = Directory.CreateTempSubdirectory("polypiler-machine-").FullName;
    Directory.CreateDirectory(Path.Combine(this._root, "spec", "machine"));
    File.Copy(Path.Combine(PrototypeFixture.RepositoryRoot, "spec", "machine", "x86.yaml"), Path.Combine(this._root, "spec", "machine", "x86.yaml"));
    this._fixtures = Path.Combine(this._root, "fixtures");
    Directory.CreateDirectory(Path.Combine(this._fixtures, "nested"));
  }

  [TearDown]
  public void DeleteRepository() => Directory.Delete(this._root, true);

  private static string Regs(uint eax) {
    var bytes = new byte[36];
    BinaryPrimitives.WriteUInt32LittleEndian(bytes, eax);
    BinaryPrimitives.WriteUInt32LittleEndian(bytes.AsSpan(32), 0x202);
    return "regs=" + Convert.ToHexString(bytes) + "\next=\n";
  }

  private static RunResult Ok(string stdout, int exitCode = 0)
    => Run(RunOutcome.Completed, exitCode) with { Isolation = IsolationLevel.Isolated, Stdout = Encoding.ASCII.GetBytes(stdout) };

  private void Fixture(string name, string vectors, string? source = "  nop\n") {
    File.WriteAllText(Path.Combine(this._fixtures, name + ".mvec.json"), vectors);
    if (source is not null)
      File.WriteAllText(Path.Combine(this._fixtures, name + ".s"), source);
  }

  private static string Vectors(uint eax, string call = "", string events = "", string observed = "")
    => $$"""
      {
        "schemaVersion": 1,
        "fixture": "unit",
        "isa": "x86",
        "provenance": { "kind": "published", "producer": "hand", "source": "unit" },
        "observe": { "registers": ["eax"], "flags": [], "memory": [], "events": [{{observed}}], "cycles": false, "mode": "semantic" },
        "vectors": [
          {
            "name": "v",{{call}}
            "initial": { "registers": {}, "flags": {}, "memory": [] },
            "expected": { "registers": { "eax": "0x{{eax:X}}" }, "flags": {}, "memory": [], "events": [{{events}}], "outcome": "returned" }
          }
        ]
      }
      """;

  private (int Exit, string Output, string Error, ScriptedRunner Runner) Invoke(RunResult result, params string[] args) {
    var runner = new ScriptedRunner(result);
    using var output = new StringWriter();
    using var error = new StringWriter();
    var exit = new VectorsCommand(this._root, _ => runner).Run(args, output, error);
    return (exit, output.ToString(), error.ToString(), runner);
  }

  /// <summary>A command line the verb cannot run is a usage error that names the problem.</summary>
  [TestCase(new string[0], "machine needs 'vectors'")]
  [TestCase(new[] { "regenerate" }, "unknown machine command 'regenerate'")]
  [TestCase(new[] { "vectors", "--all" }, "unknown option '--all'")]
  [TestCase(new[] { "vectors", "--isa" }, "option '--isa' requires a value")]
  [TestCase(new[] { "vectors", "--isa", "x86", "--fixture" }, "option '--fixture' requires a value")]
  [TestCase(new[] { "vectors", "--isa", "x86" }, "needs --isa and --fixture")]
  [TestCase(new[] { "vectors", "--fixture", "f" }, "needs --isa and --fixture")]
  [TestCase(new[] { "vectors", "--isa", "mos6502", "--fixture", "f" }, "no emulator oracle for isa 'mos6502'")]
  public void ACommandLineTheVerbCannotRunIsAUsageError(string[] args, string text) {
    var (exit, output, error, runner) = this.Invoke(Ok(""), args);
    Assert.That((exit, output), Is.EqualTo((Program.UsageError, "")));
    Assert.That(error, Does.StartWith("polypiler-tooling: error PLY0003: ").And.Contain(text));
    Assert.That(runner.Plans, Is.Empty);
  }

  /// <summary>The verb is dispatched by the tooling program.</summary>
  [Test]
  public void TheProgramDispatchesTheVerb() {
    using var output = new StringWriter();
    using var error = new StringWriter();
    Assert.That(Program.Run(["machine"], output, error), Is.EqualTo(Program.UsageError));
    Assert.That(error.ToString(), Does.Contain("machine needs 'vectors'"));
  }

  /// <summary>A folder that does not exist fails without running anything.</summary>
  [Test]
  public void AMissingFolderFails() {
    var (exit, _, error, runner) = this.Invoke(Ok(""), "vectors", "--isa", "x86", "--fixture", "absent");
    Assert.That(exit, Is.EqualTo(Program.Failure));
    Assert.That(error, Does.Contain("fixture folder 'absent' does not exist"));
    Assert.That(runner.Plans, Is.Empty);
  }

  /// <summary>Expected traces equal to the emulator's agree; one that differs is named with the difference.</summary>
  [TestCase(0x12345678U, 0, "fixtures/a.mvec.json: 1 vector(s) agree\n1 file(s), 0 differing or failed\n", "")]
  [TestCase(0x1U, 1, "fixtures/a.mvec.json: 1 of 1 vector(s) differ\n1 file(s), 1 differing or failed\n", "fixtures/a.mvec.json: vector 'v' differs: register eax is 0x12345678 in the file, 0x1 in the emulator")]
  public void TheCheckComparesEveryVectorWithTheEmulator(uint produced, int exit, string output, string error) {
    this.Fixture("a", Vectors(0x12345678));
    var result = this.Invoke(Ok(Regs(produced)), "vectors", "--isa", "x86", "--fixture", "fixtures");
    Assert.That((result.Exit, result.Output.Replace("\r\n", "\n")), Is.EqualTo((exit, output)));
    Assert.That(result.Error, error.Length == 0 ? Is.Empty : Does.Contain(error));
    Assert.That(Encoding.ASCII.GetString(result.Runner.Plans.Single().Files["harness.s"].Span), Does.Contain("jmp .Lcode\n"));
  }

  /// <summary>With --write the produced traces become the expected parts, with the emulator's provenance; a file with calls takes the call shape and keeps its scripted stubs.</summary>
  [Test]
  public void WriteRecordsTheProducedTracesWithTheirProvenance() {
    const string external = """{ "kind": "external", "symbol": "ext1", "abi": "cdecl", "arguments": ["0x7"], "result": "0x9" }""";
    var call = """

            "call": { "contract": "cdecl () -> u32", "arguments": [] },
      """;
    this.Fixture("nested/add-two", Vectors(1, call, external));
    var (exit, output, _, runner) = this.Invoke(Ok(Regs(0x77)), "vectors", "--isa", "x86", "--fixture", this._fixtures, "--write");

    Assert.That(exit, Is.EqualTo(Program.Success));
    Assert.That(output, Does.Contain("fixtures/nested/add-two.mvec.json: written, 1 vector(s)"));
    Assert.That(Encoding.ASCII.GetString(runner.Plans.Single().Files["harness.s"].Span), Does.Contain("  call add_two\n").And.Contain("ext1:\n"));
    var profile = IsaProfile.Load(Path.Combine(this._root, "spec", "machine", "x86.yaml"));
    var written = MachineVectorFile.Load(Path.Combine(this._fixtures, "nested", "add-two.mvec.json"), profile);
    var hash = Convert.ToHexStringLower(SHA256.HashData(File.ReadAllBytes(Path.Combine(this._fixtures, "nested", "add-two.s"))));
    Assert.That(written.Provenance, Is.EqualTo(new MachineVectorProvenance("reference-run", "qemu-user", $"add-two.s sha256:{hash}")));
    var vector = written.Vectors.Single();
    Assert.That(vector.Expected.Final.Registers["eax"], Is.EqualTo(0x77UL));
    Assert.That(vector.Expected.Events, Is.EqualTo(new TraceEvent[] { new ExternalCall("ext1", "cdecl", [7], 9) }));
  }

  /// <summary>An observed external call is written as the emulator logged it.</summary>
  [Test]
  public void WriteTakesObservedCallsFromTheLog() {
    const string external = """{ "kind": "external", "symbol": "ext1", "abi": "cdecl", "arguments": ["0x7"], "result": "0x9" }""";
    this.Fixture("a", Vectors(1, "", external, "\"external\""));
    var bytes = new byte[8];
    BinaryPrimitives.WriteUInt32LittleEndian(bytes.AsSpan(4), 5);
    var stdout = Regs(3).Replace("ext=\n", "ext=" + Convert.ToHexString(bytes) + "\n", StringComparison.Ordinal);
    Assert.That(this.Invoke(Ok(stdout), "vectors", "--isa", "x86", "--fixture", "fixtures", "--write").Exit, Is.EqualTo(Program.Success));
    var written = MachineVectorFile.Load(Path.Combine(this._fixtures, "a.mvec.json"), IsaProfile.Load(Path.Combine(this._root, "spec", "machine", "x86.yaml")));
    Assert.That(written.Vectors.Single().Expected.Events, Is.EqualTo(new TraceEvent[] { new ExternalCall("ext1", "cdecl", [5], 9) }));
  }

  /// <summary>A file without its assembly, a file that is not a vector file and a run the oracle refuses each fail on their own.</summary>
  [Test]
  public void EachBrokenFileFailsOnItsOwn() {
    this.Fixture("a-missing", Vectors(1), source: null);
    this.Fixture("b-invalid", "{ not json");
    this.Fixture("c-crash", Vectors(1));
    var (exit, output, error, _) = this.Invoke(Ok("", 1), "vectors", "--isa", "x86", "--fixture", "fixtures");
    Assert.That(exit, Is.EqualTo(Program.Failure));
    Assert.That(output, Does.EndWith("3 file(s), 3 differing or failed" + Environment.NewLine));
    Assert.That(error, Does.Contain("fixtures/a-missing.mvec.json: no assembly file 'a-missing.s' beside it"));
    Assert.That(error, Does.Contain("PLY4030"));
    Assert.That(error, Does.Contain("fixtures/c-crash.mvec.json: error PLY0050").And.Contain("exited with 1"));
  }

  /// <summary>The command needs a directory and a runner.</summary>
  [Test]
  public void TheCommandNeedsADirectoryAndARunner() {
    Assert.That(() => new VectorsCommand(null!, _ => new ScriptedRunner()), Throws.ArgumentNullException);
    Assert.That(() => new VectorsCommand(this._root, null!), Throws.ArgumentNullException);
  }

  /// <summary>The default runner of a repository root is the host's sandbox over the lock's toolchains.</summary>
  [Test]
  public void TheHostRunnerUsesTheLockOfTheRoot()
    => Assert.That(VectorsCommand.HostRunner(PrototypeFixture.RepositoryRoot), Is.InstanceOf<CrossLanguageRunner>());

}
