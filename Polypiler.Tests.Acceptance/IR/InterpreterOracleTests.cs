using System.Diagnostics;
using System.IO;
using System.Linq;
using System.Text.Json;
using NUnit.Framework;
using Polypiler.Prototype.Testing;
using Polypiler.Tests.Acceptance.Infra;

namespace Polypiler.Tests.Acceptance.IR;

/// <summary>
/// Runs the LLVM IR twin of the reference interpreter's structural fixture with <c>lli</c> and compares its output
/// with the committed <c>Structural.expected.json</c>, which the unit tests hold the interpreter's run against (#119).
/// Linux only: the job of the native layer installs the whole of LLVM there, while on macOS and Windows it
/// extracts only the tools it names from the release archive, and lli is not among them.
/// </summary>
[TestFixture, Layer("native"), Category("Acceptance"), Category("ExternalInterop"), Platform("Linux")]
[RequiresToolchain("llvm")]
public sealed class InterpreterOracleTests {

  [Test]
  public void Lli_PrintsTheCommittedExpectation() {
    var folder = Path.Combine(PrototypeFixture.RepositoryRoot, "tests", "fixtures", "ir", "interp");
    var start = new ProcessStartInfo("lli", [Path.Combine(folder, "Structural.ll")]) { RedirectStandardOutput = true, RedirectStandardError = true };
    using var process = Process.Start(start)!;
    var output = process.StandardOutput.ReadToEnd();
    var error = process.StandardError.ReadToEnd();
    process.WaitForExit();
    Assert.That(process.ExitCode, Is.Zero, error);

    using var expected = JsonDocument.Parse(File.ReadAllText(Path.Combine(folder, "Structural.expected.json")));
    var lines = expected.RootElement.GetProperty("cases").EnumerateArray().Select(item =>
      $"{item.GetProperty("function").GetString()} {string.Join(' ', item.GetProperty("arguments").EnumerateArray().Select(argument => argument.GetString()))} -> {item.GetProperty("value").GetString()}");
    Assert.That(output.ReplaceLineEndings("\n").TrimEnd('\n').Split('\n'), Is.EqualTo(lines));
  }

}
