using System;
using System.Collections.Generic;
using System.IO;
using System.Linq;
using System.Security.Cryptography;
using System.Threading.Tasks;
using NUnit.Framework;
using Polypiler.Core.Backends.Python;
using Polypiler.Core.BinaryFormats;
using Polypiler.Core.IR;
using Polypiler.Core.Recovery.Dos;
using Polypiler.Prototype.Testing;
using Polypiler.Tests.Acceptance.Python;
using Reqnroll;

namespace Polypiler.Tests.Acceptance.Retro;

/// <summary>The steps of <c>tests/features/retro/isa-x86-16-com-exit-python.feature</c>.</summary>
[Binding, Scope(Feature = "Recover a DOS COM process status to Python")]
public sealed class DosComExitPythonSteps : IDisposable {

  /// <summary>The directory of the exit-status fixtures.</summary>
  public static readonly string Fixtures = Path.Combine(PrototypeFixture.RepositoryRoot, "tests", "fixtures", "retro", "x86-16", "exit-status");

  private readonly string _scratch = Directory.CreateTempSubdirectory("polypiler-com-exit-").FullName;
  private BinaryManifest _manifest = null!;
  private BinaryResult<IrModule> _recovered = null!;
  private (int ExitCode, string Stdout, string Stderr) _run;

  [Given("the pinned DOS exit COM and its manifest")]
  public void Pinned() {
    var image = Path.Combine(Fixtures, "ES42.COM");
    Assert.That(Convert.ToHexStringLower(SHA256.HashData(File.ReadAllBytes(image))), Is.EqualTo("e0544bceab8fe6f1f2b7d70023e30d724daa9e419732363d4529a3453145b2a8"));
    this._manifest = Load(Path.Combine(Fixtures, "ES42.json"));
  }

  [Given("a COM file whose first instruction is CD 21")]
  public void UnknownService() {
    byte[] bytes = [0xcd, 0x21];
    File.WriteAllBytes(Path.Combine(this._scratch, "SERVICE.COM"), bytes);
    File.WriteAllText(Path.Combine(this._scratch, "service.json"), $$"""
      { "schemaVersion": 1, "image": { "path": "SERVICE.COM", "sha256": "{{Convert.ToHexStringLower(SHA256.HashData(bytes))}}" },
        "container": "com", "isa": "i8086", "mode": "real16", "loadAddress": "0x1100",
        "entries": [ { "name": "start", "address": "0x1100", "abi": "dos () -> u8" } ] }
      """);
    this._manifest = Load(Path.Combine(this._scratch, "service.json"));
  }

  /// <summary>Emits the recovered module and runs it as the issue states: <c>runpy</c> loads it, and the process exits with what <c>exit_status</c> returns.</summary>
  [When("the recovered module is emitted to Python and run")]
  public async Task EmittedAndRun() {
    this.Recovered();
    Assert.That(this._recovered.Succeeded, Is.True, string.Join("\n", this._recovered.Problems));
    var source = PythonEmitter.Emit(this._recovered.Value!).Single().Content;
    this._run = await PythonDriver.RunAsync(new Dictionary<string, string> {
      ["es42.py"] = source,
      ["run.py"] = "import runpy\nimport sys\n\nmodule = runpy.run_path(\"es42.py\")\nsys.exit(module[\"exit_status\"]())\n"
    }, "run.py");
    Assert.That(PythonEmitter.Emit(DosComExitRecovery.Recover(this._manifest).Value!).Single().Content, Is.EqualTo(source), "the emitted module is used as written");
  }

  [When("the process is recovered")]
  public void Recovered() => this._recovered = DosComExitRecovery.Recover(this._manifest);

  [Then("^the Python process exits with status ([0-9]+)$")]
  public void ExitsWith(int status) => Assert.That(this._run.ExitCode, Is.EqualTo(status), this._run.Stderr);

  [Then("the process produces no output")]
  public void Silent() => Assert.That((this._run.Stdout, this._run.Stderr), Is.EqualTo(("", "")));

  [Then("^recovery reports \"([^\"]+)\" at PSP:0100h and produces no module$")]
  public void Refused(string code) {
    Assert.That(this._recovered.Value, Is.Null);
    var problem = this._recovered.Problems.Single();
    Assert.That(problem.Code, Is.EqualTo(code));
    Assert.That(problem.Message, Does.StartWith("0100:0100: "));
  }

  /// <inheritdoc/>
  public void Dispose() => Directory.Delete(this._scratch, true);

  private static BinaryManifest Load(string path) {
    var manifest = BinaryManifest.Load(path);
    Assert.That(manifest.Succeeded, Is.True, string.Join("\n", manifest.Problems));
    return manifest.Value!;
  }

}

/// <summary>
/// The four exit-status programs under the licensed MS-DOS 6.22 guest: the statuses DOS observes are
/// the ones <c>EXPECTED.TXT</c> pins, the ones the recovered Python functions return.
/// </summary>
[TestFixture, Layer("basic"), Category("Acceptance"), Category("ExternalInterop")]
public sealed class DosComExitNativeTests {

  [Test]
  public void NativeDos_ExitsWithTheRecoveredStatuses() {
    string[] programs = ["ES0.COM", "ES1.COM", "ES255.COM", "ES42.COM"];
    var script = Path.Combine(DosComExitPythonSteps.Fixtures, "NATIVE.BAT");
    var expected = File.ReadAllText(Path.Combine(DosComExitPythonSteps.Fixtures, "EXPECTED.TXT"));
    var run = Batch.DosCommandOracleTests.Guest().Run(script, [.. programs.Select(name => new Batch.DosCommandOracle.FixtureFile(Path.Combine(DosComExitPythonSteps.Fixtures, name), name))], TimeSpan.FromSeconds(20));
    Assert.That(run.TimedOut, Is.False);
    Assert.That(run.Trace, Is.EqualTo(expected));
  }

}
