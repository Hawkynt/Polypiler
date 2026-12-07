using System;
using System.IO;
using System.Linq;
using NUnit.Framework;
using Polypiler.Cli;
using Polypiler.Core;
using Polypiler.Core.Verification.Manifests;
using Polypiler.Prototype.Testing;

namespace Polypiler.Tests.Recognize;

/// <summary>
/// The pipeline options of <c>translate</c> (ADR 0004): <c>--opt none|default</c>, the repeatable
/// list <c>--disable-opt</c>, and <c>--explain-opt</c>, which lists every rule application on the
/// error stream. Test design 9 and 11.
/// </summary>
[TestFixture]
public sealed class OptimizationOptionsTests {

  private const string Rotate = "public static uint F(uint x) => (x << 8) | (x >> 24);";

  private string _directory = "";

  [SetUp]
  public void CreateWorkingDirectory() {
    this._directory = Path.Combine(Path.GetTempPath(), "polypiler-" + Guid.NewGuid().ToString("N"));
    Directory.CreateDirectory(this._directory);
  }

  [TearDown]
  public void DeleteWorkingDirectory() => Directory.Delete(this._directory, true);

  /// <summary>Translates a method to a target; the exit code, the written file or the empty text, and the error stream.</summary>
  private (int ExitCode, string Text, string Error) Translate(string methods, string to, params string[] further) {
    var source = Path.Combine(this._directory, "Snippet.cs");
    File.WriteAllText(source, PrototypeFixture.Wrap(methods));
    var output = Path.Combine(this._directory, "out-" + Guid.NewGuid().ToString("N"));
    using var standard = new StringWriter();
    using var error = new StringWriter();
    var exitCode = Program.Run(["translate", source, "--from", "csharp", "--to", to, "--output", output, .. further], standard, error);
    var text = Directory.Exists(output) ? File.ReadAllText(Directory.GetFiles(output).Single(path => Path.GetFileName(path) != Manifest.FileName)) : "";
    return (exitCode, text, error.ToString());
  }

  [Test]
  public void ByDefault_TheRulesRun() {
    var (exitCode, text, error) = this.Translate(Rotate, "csharp", "--profile", "net10.0");
    Assert.That((exitCode, error), Is.EqualTo(((int)ExitCode.Success, "")));
    Assert.That(text, Does.Contain("BitOperations.RotateLeft(x, 8)").And.Not.Contain("<< 8"));
  }

  [TestCase("none", false)]
  [TestCase("default", true)]
  public void Opt_ChoosesTheLevel(string level, bool rotated) {
    var (exitCode, text, _) = this.Translate(Rotate, "csharp", "--profile", "net10.0", "--opt", level);
    Assert.That(exitCode, Is.EqualTo((int)ExitCode.Success));
    Assert.That(text.Contains("<< 8", StringComparison.Ordinal), Is.EqualTo(!rotated));
  }

  [TestCase("--disable-opt", "O0100")]
  [TestCase("--disable-opt", "O0106,O0100")]
  public void DisableOpt_SwitchesARuleOff(string option, string list) {
    var (exitCode, text, error) = this.Translate(Rotate, "csharp", "--profile", "net10.0", "--explain-opt", option, list);
    Assert.That((exitCode, error), Is.EqualTo(((int)ExitCode.Success, "")));
    Assert.That(text, Does.Contain("<< 8").And.Not.Contain("RotateLeft"));
  }

  [Test]
  public void DisableOpt_MayBeRepeated() {
    var (exitCode, text, _) = this.Translate(Rotate + " public static int G(int x) => x < 0 ? -x : x;", "csharp", "--profile", "net10.0",
      "--disable-opt", "O0100", "--disable-opt", "O0121", "--explain-opt");
    Assert.That(exitCode, Is.EqualTo((int)ExitCode.Success));
    Assert.That(text, Does.Not.Contain("RotateLeft").And.Not.Contain("AbsWrap"));
  }

  [Test]
  public void ExplainOpt_ListsEveryApplicationOnTheErrorStream() {
    var (exitCode, _, error) = this.Translate(Rotate + " public static int G(int x) => x < 0 ? -x : x;", "javascript", "--explain-opt", "--disable-opt", "O0500,O0501");
    Assert.That(exitCode, Is.EqualTo((int)ExitCode.Success));
    var lines = error.Split('\n', StringSplitOptions.RemoveEmptyEntries).Select(line => line.TrimEnd('\r')).ToList();
    // Grouped by rule, in the order the rules first remarked: JavaScript has no native rotate, so O0100 is refused (#2162).
    Assert.That(lines[0], Does.EndWith("Snippet.cs: opt O0100 not applied (target-capability): 'F' statement 1: the target has no native RotateLeft of u32 ('F')"));
    Assert.That(lines[1], Does.EndWith("Snippet.cs: opt O0121 wrapping absolute value from a sign mask or a selection: 'G' statement 1"));
    Assert.That(lines[2], Does.EndWith("Snippet.cs: opt O0121 applied: Abs.i32[wrap] from compare-select [proof: smt-bitvector]"));
    Assert.That(lines.Skip(3), Has.All.Matches<string>(line => System.Text.RegularExpressions.Regex.IsMatch(line, @"Snippet\.cs: opt O00(01|03|05|06|23) ")));
  }

  /// <summary>
  /// <c>--compat</c> chooses the compatibility contract (ADR 0014): under <c>semantic</c>, the default,
  /// two byte stores merge into one; under <c>hardware</c> they stay, and <c>--explain-opt</c> names the contract.
  /// Python has a native endian store; the C# store is a helper in every profile, so C# keeps the bytes (#2162).
  /// </summary>
  [TestCase(null, true)]
  [TestCase("semantic", true)]
  [TestCase("hardware", false)]
  public void Compat_ChoosesTheContract(string? level, bool merged) {
    const string stores = "public static byte[] F(byte[] b, int i, uint v) { b[i] = (byte)v; b[i + 1] = (byte)(v >> 8); return b; }";
    var (exitCode, _, error) = level is null ? this.Translate(stores, "python", "--explain-opt") : this.Translate(stores, "python", "--explain-opt", "--compat", level);
    Assert.That(exitCode, Is.EqualTo((int)ExitCode.Success));
    Assert.That(error.Contains("Snippet.cs: opt O0141 endian store from byte stores", StringComparison.Ordinal), Is.EqualTo(merged));
    Assert.That(error.Contains("Snippet.cs: opt O0141 not applied (contract): 'F' statement 1: the hardware compatibility contract keeps the width of every memory access", StringComparison.Ordinal), Is.EqualTo(!merged));
  }

  /// <summary>
  /// The acceptance case of #1998: one rotate applies, one is blocked; <c>--explain-opt</c> lists both together, the
  /// refused one with its reason code and detail, and the rule with a proof with that proof.
  /// </summary>
  [Test]
  public void ExplainOpt_ListsAppliedAndRefusedRewrites_GroupedByRule() {
    const string methods = Rotate + " public static uint G(uint[] a, int i) => (a[i] << 8) | (a[i] >> 24);" + " public static int H(int x) => x < 0 ? -x : x;";
    var (exitCode, _, error) = this.Translate(methods, "csharp", "--explain-opt", "--disable-opt", "O0006");
    Assert.That(exitCode, Is.EqualTo((int)ExitCode.Success));
    var lines = error.Split('\n', StringSplitOptions.RemoveEmptyEntries).Select(line => line.TrimEnd('\r')).ToList();
    var rotate = lines.FindIndex(line => line.EndsWith("Snippet.cs: opt O0100 rotate from a shift pair: 'F' statement 1", StringComparison.Ordinal));
    Assert.That(rotate, Is.Not.Negative);
    Assert.That(lines[rotate + 1], Does.EndWith("Snippet.cs: opt O0100 not applied (effects): 'G' statement 1: operand may trap or have effects"));
    // C# has no native wrapping absolute value in any profile (#2162); the application with its proof is shown on JavaScript above.
    Assert.That(lines, Has.Some.EndsWith("Snippet.cs: opt O0121 not applied (target-capability): 'H' statement 1: the target has no native AbsWrap of i32 ('H')"));
  }

  /// <summary><c>--remarks</c> writes the remarks as JSON, to standard output for <c>-</c> or to a file, and the manifest's command line leaves it out.</summary>
  [Test]
  public void Remarks_WritesTheRemarksAsJson() {
    var source = Path.Combine(this._directory, "Snippet.cs");
    File.WriteAllText(source, PrototypeFixture.Wrap(Rotate));
    var output = Path.Combine(this._directory, "out");
    var report = Path.Combine(this._directory, "remarks.json");
    using var standard = new StringWriter();
    using var error = new StringWriter();
    Assert.That(Program.Run(["translate", source, "--from", "csharp", "--to", "csharp", "--output", output, "--remarks", report], standard, error), Is.EqualTo((int)ExitCode.Success));
    var json = File.ReadAllText(report);
    Assert.That(json, Does.StartWith("{\n  \"schemaVersion\": 1,\n  \"remarks\": [\n    {\n      \"rule\": \"O0100\",\n      \"function\": \"F\""));
    Assert.That(File.ReadAllText(Path.Combine(output, Manifest.FileName)), Does.Not.Contain("--remarks"));

    var (exitCode, text, _) = this.Translate(Rotate, "csharp", "--remarks", "-");
    Assert.That(exitCode, Is.EqualTo((int)ExitCode.Success));
    Assert.That(text, Does.Not.Contain("schemaVersion"), "the JSON goes to standard output, not into a file of the output");
  }

  [Test]
  public void Remarks_ToAPathThatCannotBeWritten_IsAnEnvironmentError() {
    var (exitCode, _, error) = this.Translate(Rotate, "csharp", "--remarks", Path.Combine(this._directory, "missing", "remarks.json"));
    Assert.That(exitCode, Is.EqualTo((int)ExitCode.EnvironmentError));
    Assert.That(error, Does.Contain("PLY0005"));
  }

  [Test]
  public void WithoutExplainOpt_NothingIsListed() => Assert.That(this.Translate(Rotate, "javascript").Error, Is.Empty);

  /// <summary>O0127 asks the backend's table: C# prefers the remainder from the quotient, JavaScript does not.</summary>
  [TestCase("csharp", true)]
  [TestCase("javascript", false)]
  public void RemainderFromQuotient_FollowsTheTarget(string to, bool fired) {
    var (exitCode, _, error) = this.Translate("public static int F(int a, int b) { int q = a / b; return q + a % b; }", to, "--explain-opt");
    Assert.That(exitCode, Is.EqualTo((int)ExitCode.Success));
    Assert.That(error.Contains("O0127", StringComparison.Ordinal), Is.EqualTo(fired));
  }

  [TestCase("--opt", "fast", "unknown optimization level 'fast'; the levels are none and default")]
  [TestCase("--opt", "None", "unknown optimization level 'None'")]
  [TestCase("--compat", "fast", "unknown compatibility level 'fast'; the levels are semantic and hardware, and timing is reserved")]
  [TestCase("--compat", "Hardware", "unknown compatibility level 'Hardware'")]
  [TestCase("--compat", "timing", "the compatibility level 'timing' is reserved; the levels are semantic and hardware")]
  [TestCase("--disable-opt", "O9999x", "'O9999x' is not an optimization number of the form O####")]
  [TestCase("--disable-opt", "o0100", "'o0100' is not an optimization number")]
  [TestCase("--disable-opt", "O9999", "unknown optimization 'O9999'; the pipeline has O0001, O0002, O0003, O0005, O0006, O0023, O0062, O0063, O0100, O0101")]
  [TestCase("--disable-opt", "", "option '--disable-opt' has an empty list element")]
  [TestCase("--disable-opt", "O0100,,O0106", "option '--disable-opt' has an empty list element")]
  [TestCase("--disable-opt", "O0100,", "option '--disable-opt' has an empty list element")]
  public void MalformedOption_IsAUsageError(string option, string value, string message) {
    var (exitCode, text, error) = this.Translate(Rotate, "javascript", option, value);
    Assert.That((exitCode, text), Is.EqualTo(((int)ExitCode.UsageError, "")));
    Assert.That(error, Does.StartWith("polypiler: error PLY0003: " + message).And.Not.Contain("usage:"));
  }

  [Test]
  public void DisableOpt_WithoutAValue_IsAUsageError() {
    var (exitCode, _, error) = this.Translate(Rotate, "javascript", "--disable-opt");
    Assert.That(exitCode, Is.EqualTo((int)ExitCode.UsageError));
    Assert.That(error, Does.Contain("PLY0003: option '--disable-opt' requires a value"));
  }

  [Test]
  public void PipelineOptions_ApplyToEveryPair() {
    var script = Path.Combine(this._directory, "rotate.js");
    File.WriteAllText(script, "/** @param {int32} x */ export function f(x) { return (x << 8) | (x >>> 24); }");
    using var standard = new StringWriter();
    using var error = new StringWriter();
    var exitCode = Program.Run(["translate", script, "--from", "javascript", "--to", "csharp", "--output", Path.Combine(this._directory, "js"), "--explain-opt"], standard, error);
    Assert.That(exitCode, Is.EqualTo((int)ExitCode.Success));
    Assert.That(error.ToString(), Does.Contain("opt O0100"));
  }

}
