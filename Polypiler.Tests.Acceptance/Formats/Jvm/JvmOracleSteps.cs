using System;
using System.Collections.Generic;
using System.Globalization;
using System.Linq;
using System.Text;
using NUnit.Framework;
using Polypiler.Core.Verification.Oracles;
using Polypiler.Core.Verification.Oracles.Jvm;
using Polypiler.Tests.Acceptance.Infra;
using Polypiler.Tests.Acceptance.Support.Jvm;
using Reqnroll;

namespace Polypiler.Tests.Acceptance.Formats.Jvm;

/// <summary>Binds the scenarios of the JVM oracle (#843) to the real <c>jdk</c>.</summary>
[Binding, Scope(Feature = "JVM oracle runner")]
public sealed class JvmOracleSteps {

  private IReadOnlyDictionary<string, ReadOnlyMemory<byte>> _classes = new Dictionary<string, ReadOnlyMemory<byte>>();
  private string _className = "";
  private string _export = "";
  private OracleResult? _result;
  private JvmVerifyReport? _report;

  private static void Require()
    => new RequiresToolchainAttribute(JvmOracle.Toolchain).Check(Environment.GetEnvironmentVariable("POLYPILER_REQUIRE_TOOLCHAINS"));

  [Given("^the class built from \"([^\"]+)\\.java\" by jdk with release (\\d+)$")]
  public void FixtureClass(string name, int release) {
    Require();
    this._classes = JvmFixtureBuilder.Build(name, release);
    this._className = "fixtures." + name;
  }

  [Given("^the class file \"([^\"]+)\"$")]
  public void ClassFile(string path) {
    Require();
    var bytes = JvmFixtureBuilder.Hex(path);
    var name = JavapRunner.Describe(bytes).ClassName;
    this._classes = new Dictionary<string, ReadOnlyMemory<byte>>(StringComparer.Ordinal) { [name.Replace('.', '/') + ".class"] = bytes };
    this._className = name;
  }

  [Given("^a fixture method \"static int f\\(String s\\)\"$")]
  public void StringMethod() {
    Require();
    var build = JvmFixtureBuilder.Build("Strings.java", "package fixtures;\npublic final class Strings {\n  public static int f(String s) { return s.length(); }\n}\n", 21);
    Assert.That(build.Diagnostics, Is.Empty, string.Join("\n", build.Diagnostics));
    this._classes = build.Classes;
    this._export = "fixtures.Strings.f";
  }

  [When("^the JVM oracle evaluates \"([^\"]+)\" with the bytes ((?:[0-9a-f]{2} ?)+)$")]
  public void EvaluateBytes(string export, string bytes) {
    var data = Convert.FromHexString(bytes.Replace(" ", "", StringComparison.Ordinal));
    this.Evaluate(export, [.. BitConverter.GetBytes((uint)data.Length), .. data]);
  }

  [When("^the JVM oracle evaluates \"([^\"]+)\" with (-?\\d+) and (-?\\d+)$")]
  public void EvaluateInts(string export, int first, int second)
    => this.Evaluate(export, [.. BitConverter.GetBytes(first), .. BitConverter.GetBytes(second)]);

  [When("^the JVM oracle evaluates it$")]
  public void EvaluateIt() => this.Evaluate(this._export, [.. BitConverter.GetBytes(0)]);

  [When("^it is loaded under full verification$")]
  public void Verify() {
    Require();
    this._report = JvmVerifyRunner.Verify(JvmFixtureBuilder.Runner, this._classes, this._className, null, JvmFixtureBuilder.Environment);
  }

  [Then("^the output image is \"([0-9a-f]+)\", the little-endian bytes of the i32 0x([0-9A-F]{8})$")]
  public void OutputImage(string image, string value) {
    Assert.That(image, Is.EqualTo(Convert.ToHexStringLower(BitConverter.GetBytes(int.Parse(value, NumberStyles.HexNumber, CultureInfo.InvariantCulture)))));
    Assert.That(this.Outputs(), Is.EqualTo(new[] { image }));
  }

  [Then("^the trap line is \"([^\"]+)\"$")]
  public void TrapLine(string line) => Assert.That(this.Outputs(), Is.EqualTo(new[] { line }));

  [Then("^the report is accepted$")]
  public void Accepted() => Assert.That(this._report, Is.EqualTo(new JvmVerifyReport(true, null, null)));

  [Then("^diagnostic PLY3192 carries the error class \"([^\"]+)\"$")]
  public void Rejected(string errorClass) {
    var diagnostic = this._report!.Diagnostics(this._className).Single();
    Assert.That((this._report.Accepted, this._report.ErrorClass), Is.EqualTo((false, errorClass)));
    Assert.That(diagnostic.Code, Is.EqualTo("PLY3192"));
    Assert.That(diagnostic.Message, Does.StartWith($"the JVM rejects class '{this._className}': {errorClass}: "));
  }

  [Then("^diagnostic PLY3191 names parameter (\\d+) and the descriptor \"([^\"]+)\"$")]
  public void Unsupported(int index, string descriptor) {
    var diagnostic = this._result!.Diagnostics.Single();
    Assert.That(diagnostic.Code, Is.EqualTo("PLY3191"));
    Assert.That(diagnostic.Message, Does.EndWith($"parameter {index} has type {descriptor}"));
  }

  [Then("^no result line is produced$")]
  public void NoResult() => Assert.That(this._result!.Outputs, Is.Empty);

  private void Evaluate(string export, byte[] input)
    => this._result = new JvmOracle(JvmFixtureBuilder.Runner, this._classes, export, null, environment: JvmFixtureBuilder.Environment)
      .EvaluateAsync(new("formats/jvm", [new TestVector("v0", input, null)])).GetAwaiter().GetResult();

  private IEnumerable<string> Outputs() {
    Assert.That(this._result!.Diagnostics, Is.Empty, string.Join("\n", this._result.Diagnostics));
    return this._result.Outputs.Select(output => output.Length > 0 && output[0] == (byte)'!' ? Encoding.UTF8.GetString(output) : Convert.ToHexStringLower(output));
  }

}
