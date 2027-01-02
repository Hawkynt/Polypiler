using System;
using System.IO;
using NUnit.Framework;
using Polypiler.Cli;
using Polypiler.Core;

namespace Polypiler.Tests.Cli;

/// <summary>What ends <c>translate</c> between the import and the files: each stage says so, and no output directory is made.</summary>
[TestFixture]
public sealed class TranslateRefusalTests {

  private string _directory = "";

  [SetUp]
  public void CreateWorkingDirectory() {
    this._directory = Directory.CreateTempSubdirectory("polypiler-refusals-").FullName;
    File.WriteAllText(Path.Combine(this._directory, "A.cs"), "public static class A { public static int F(int x) => x; }");
  }

  [TearDown]
  public void DeleteWorkingDirectory() => Directory.Delete(this._directory, true);

  [TestCase(ExitCode.EnvironmentError, "--to", "go", "--type-report", "none/types.json")]
  [TestCase(ExitCode.EnvironmentError, "--to", "go", "--remarks", "none/remarks.json")]
  [TestCase(ExitCode.UsageError, "--to", "javascript", "--bind", "sodium=esm:sodium")]
  public void AStageThatFails_LeavesNoOutput(ExitCode code, params string[] options) {
    using var written = new StringWriter();
    using var error = new StringWriter();
    var exitCode = Program.Run(["translate", "A.cs", "--from", "csharp", "--output", "out", .. options], written, error, Program.CreateRegistry(), this._directory);
    Assert.That((exitCode, written.ToString()), Is.EqualTo(((int)code, "")), error.ToString());
    Assert.That(Directory.Exists(Path.Combine(this._directory, "out")), Is.False);
  }

  /// <summary>Reports that can be written are, beside the translation.</summary>
  [Test]
  public void TheReports_AreWritten() {
    using var written = new StringWriter();
    using var error = new StringWriter();
    Assert.That(Program.Run(["translate", "A.cs", "--from", "csharp", "--to", "go", "--output", "out", "--type-report", "types.json", "--remarks", "remarks.json"], written, error, Program.CreateRegistry(), this._directory), Is.Zero, error.ToString());
    Assert.That(File.Exists(Path.Combine(this._directory, "types.json")) && File.Exists(Path.Combine(this._directory, "remarks.json")), Is.True);
  }

}
