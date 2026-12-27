using System;
using System.IO;
using NUnit.Framework;
using Polypiler.Cli;
using Polypiler.Core;
using Polypiler.Core.Verification.Manifests;
using Polypiler.Prototype.Testing;

namespace Polypiler.Tests.Prototype;

/// <summary>
/// <c>translate --dump-ir</c> (#3429) writes the IR the backend receives as <c>&lt;output&gt;/&lt;file&gt;.ir.txt</c> next to the
/// target's files; without <c>--to</c> it writes the IR after the shared passes and nothing else; a refused file has no IR file.
/// </summary>
[TestFixture]
public sealed class TranslateDumpIrTests {

  private string _directory = "";
  private string _out = "";

  [SetUp]
  public void CreateWorkingDirectory() {
    this._directory = Path.Combine(Path.GetTempPath(), "polypiler-" + Guid.NewGuid().ToString("N"));
    this._out = Path.Combine(this._directory, "out");
    Directory.CreateDirectory(this._directory);
  }

  [TearDown]
  public void DeleteWorkingDirectory() => Directory.Delete(this._directory, true);

  private static (int ExitCode, string Output, string Error) Invoke(params string[] arguments) {
    using var output = new StringWriter();
    using var error = new StringWriter();
    var exitCode = Program.Run(arguments, output, error);
    return (exitCode, output.ToString(), error.ToString());
  }

  /// <summary>Happy path (test design 2): the IR file lies next to the C# output, and standard output names it before the module.</summary>
  [Test]
  public void WithATarget_TheIrLiesNextToTheOutput() {
    var ir = Path.Combine(this._out, "Adler32.ir.txt");
    var (exitCode, output, error) = Invoke("translate", PrototypeFixture.PathOf("Adler32"), "--from", "csharp", "--to", "javascript", "--output", this._out, "--dump-ir");
    Assert.That((exitCode, error), Is.EqualTo(((int)ExitCode.Success, "")));
    Assert.That(output.Split(Environment.NewLine, StringSplitOptions.RemoveEmptyEntries), Is.EqualTo(new[] { ir, Path.Combine(this._out, "Adler32.mjs") }));
    Assert.That(File.ReadAllText(ir), Does.StartWith("module Adler32\n").And.Contain("\nfunction Compute("));
    Assert.That(Directory.GetFiles(this._out), Is.EquivalentTo(new[] { ir, Path.Combine(this._out, "Adler32.mjs"), Path.Combine(this._out, Manifest.FileName) }));
  }

  /// <summary>Equivalence: without --dump-ir no IR file is written.</summary>
  [Test]
  public void WithoutTheOption_NoIrIsWritten() {
    var (exitCode, _, _) = Invoke("translate", PrototypeFixture.PathOf("Adler32"), "--from", "csharp", "--to", "javascript", "--output", this._out);
    Assert.That(exitCode, Is.EqualTo((int)ExitCode.Success));
    Assert.That(File.Exists(Path.Combine(this._out, "Adler32.ir.txt")), Is.False);
  }

  /// <summary>Happy path: without --to the IR after the shared passes is the one file written, and two runs write the same bytes.</summary>
  [Test]
  public void WithoutATarget_TheIrIsTheOneFile() {
    var ir = Path.Combine(this._out, "Adler32.ir.txt");
    var (exitCode, output, error) = Invoke("translate", PrototypeFixture.PathOf("Adler32"), "--from", "csharp", "--output", this._out, "--dump-ir");
    Assert.That((exitCode, error), Is.EqualTo(((int)ExitCode.Success, "")));
    Assert.That(output.Trim(), Is.EqualTo(ir));
    Assert.That(Directory.GetFiles(this._out), Is.EqualTo(new[] { ir }));
    var first = File.ReadAllBytes(ir);
    Invoke("translate", PrototypeFixture.PathOf("Adler32"), "--from", "csharp", "--output", this._out, "--dump-ir");
    Assert.That(File.ReadAllBytes(ir), Is.EqualTo(first));
  }

  /// <summary>Exception (test design 4): a file the frontend refuses has its diagnostics and no IR file.</summary>
  [Test]
  public void ARefusedFile_HasNoIr() {
    var source = Path.Combine(this._directory, "Refused.mjs");
    File.WriteAllText(source, "export function f() { return eval('1'); }\n");
    var (exitCode, _, error) = Invoke("translate", source, "--from", "javascript", "--to", "csharp", "--output", this._out, "--dump-ir");
    Assert.That(exitCode, Is.Not.EqualTo((int)ExitCode.Success));
    Assert.That(error, Does.Contain("error"));
    Assert.That(File.Exists(Path.Combine(this._out, "Refused.ir.txt")), Is.False);
  }

  /// <summary>Exception: without --to and without --dump-ir the target is required, as the grammar says.</summary>
  [Test]
  public void WithoutATargetOrTheOption_TheTargetIsRequired() {
    var (exitCode, output, error) = Invoke("translate", PrototypeFixture.PathOf("Adler32"), "--from", "csharp", "--output", this._out);
    Assert.That((exitCode, output), Is.EqualTo(((int)ExitCode.UsageError, "")));
    Assert.That(error, Does.StartWith("polypiler: error PLY0003: option '--to' is required"));
  }

  /// <summary>Exception: an option of a target language without --to names no target it could apply to.</summary>
  [Test]
  public void AnOptionOfATarget_WithoutATarget_IsAUsageError() {
    var (exitCode, _, error) = Invoke("translate", PrototypeFixture.PathOf("Adler32"), "--from", "csharp", "--output", this._out, "--dump-ir", "--namespace", "X");
    Assert.That(exitCode, Is.EqualTo((int)ExitCode.UsageError));
    Assert.That(error, Does.Contain("the option '--namespace' applies to a target language, and --to names none"));
  }

  /// <summary>Exception: an output that cannot be a directory is an environment error, also without --to.</summary>
  [Test]
  public void AnOutputThatIsAFile_IsAnEnvironmentError() {
    var blocked = Path.Combine(this._directory, "blocked");
    File.WriteAllText(blocked, "");
    var (exitCode, _, _) = Invoke("translate", PrototypeFixture.PathOf("Adler32"), "--from", "csharp", "--output", blocked, "--dump-ir");
    Assert.That(exitCode, Is.EqualTo((int)ExitCode.EnvironmentError));
  }

}
