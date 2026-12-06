using System;
using System.IO;
using System.Linq;
using System.Security.Cryptography;
using System.Text;
using NUnit.Framework;
using Polypiler.Cli;
using Polypiler.Prototype.Testing;
using Polypiler.Tests.Acceptance.Infra;
using Reqnroll;

namespace Polypiler.Tests.Acceptance.Batch;

/// <summary>Binds the end-to-end FINDSTR pipeline lifting scenarios (#1468).</summary>
[Binding, Scope(Feature = "Lift a known Batch pipeline")]
public sealed class BatchFindstrSteps {

  private readonly DirectoryInfo _directory = Directory.CreateTempSubdirectory();
  private string _source = "";
  private string _errors = "";
  private int _status;
  private (int ExitCode, byte[] StandardOutput, string StandardError) _native;

  private string Output => Path.Combine(this._directory.FullName, "out");

  [Given("^a Batch script pipes \"([^\"]*)\" to the declared literal FINDSTR adapter$")]
  public void MatchingPipeline(string text) {
    Assert.That(text, Is.EqualTo("alpha"));
    this._source = ReadPinned("findstr-hit.bat", "4206a27985a9be884b9706321b2fb6d4282644c15ac151900201b32e8d2f5e68");
  }

  [Given("^a Batch script pipes to a program without a declared adapter$")]
  public void UnknownStage()
    => this._source = ReadPinned("unknown-stage.bat", "81bd208b00f5ccd71d1b2a01af8f4cb091ae6a0903e1076d96da72b646ded880");

  [When("^the native and translated scripts run separately$")]
  public void RunNativeAndTranslated() {
    this.Lift();
    new RequiresToolchainAttribute("cmd").Check(Environment.GetEnvironmentVariable("POLYPILER_REQUIRE_TOOLCHAINS"));
    var script = Path.Combine(this._directory.FullName, "native.bat");
    File.WriteAllBytes(script, Encoding.ASCII.GetBytes(this._source));
    this._native = BatchBackendTests.NativeRun(this._directory.FullName, "native.bat");
  }

  [When("^the script is lifted$")]
  public void Lift() {
    var source = Path.Combine(this._directory.FullName, "kernel.bat");
    File.WriteAllBytes(source, Encoding.ASCII.GetBytes(this._source));
    using var errors = new StringWriter();
    this._status = Program.Run(["translate", source, "--from", "batch", "--to", "csharp", "--opt", "none",
      "--output", this.Output], TextWriter.Null, errors);
    this._errors = errors.ToString();
  }

  [Then("^both emit the bytes \"([^\"]*)\" and return status ([0-9]+)$")]
  public void CompareBytesAndStatus(string escapedExpected, int expectedStatus) {
    var expected = escapedExpected.Replace("\\r", "\r", StringComparison.Ordinal).Replace("\\n", "\n", StringComparison.Ordinal);
    var expectedBytes = Encoding.ASCII.GetBytes(expected);

    Assert.That(this._status, Is.Zero, this._errors);
    var generated = File.ReadAllText(Directory.EnumerateFiles(this.Output, "*.cs").Single());
    var compiled = GeneratedCSharp.Compile(generated, checkOverflow: true);
    var captured = CaptureConsole(() => (int)compiled.Method("Run").Invoke(null, null)!);
    var translatedBytes = Encoding.ASCII.GetBytes(captured.Output.Replace("\r\n", "\n", StringComparison.Ordinal).Replace("\n", "\r\n", StringComparison.Ordinal));

    Assert.That(captured.Status, Is.EqualTo(expectedStatus));
    Assert.That(translatedBytes, Is.EqualTo(expectedBytes));
    Assert.That(this._native.ExitCode, Is.EqualTo(expectedStatus));
    Assert.That(this._native.StandardOutput, Is.EqualTo(expectedBytes));
    Assert.That(this._native.StandardError, Is.Empty);
  }

  [Then("^a diagnostic identifies that stage and no file is emitted$")]
  public void Refused() {
    Assert.That(this._status, Is.EqualTo(TranslateCommand.UnsupportedConstruct));
    Assert.That(this._errors, Does.Contain("PLY2802").And.Contain("polypiler-test-unregistered"));
    Assert.That(Directory.Exists(this.Output), Is.False);
  }

  private static string ReadPinned(string name, string sha256) {
    var bytes = File.ReadAllBytes(Path.Combine(PrototypeFixture.RepositoryRoot, "tests", "fixtures", "batch", name));
    Assert.That(Convert.ToHexStringLower(SHA256.HashData(bytes)), Is.EqualTo(sha256));
    return Encoding.ASCII.GetString(bytes);
  }

  private static (int Status, string Output) CaptureConsole(Func<int> run) {
    var original = Console.Out;
    using var writer = new StringWriter { NewLine = "\r\n" };
    Console.SetOut(writer);
    try {
      return (run(), writer.ToString());
    } finally {
      Console.SetOut(original);
    }
  }

  [AfterScenario]
  public void CleanUp() => this._directory.Delete(recursive: true);

}
