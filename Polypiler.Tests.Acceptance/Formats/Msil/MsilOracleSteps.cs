using System;
using System.Collections.Generic;
using System.Globalization;
using System.Linq;
using System.Reflection.Metadata;
using System.Text;
using NUnit.Framework;
using Polypiler.Core.Verification.Oracles;
using Polypiler.Core.Verification.Oracles.Msil;
using Polypiler.Tests.Acceptance.Infra;
using Polypiler.Tests.Acceptance.Support.Msil;
using Reqnroll;

namespace Polypiler.Tests.Acceptance.Formats.Msil;

/// <summary>Binds the scenarios of the CLR oracle (#867) to the real <c>dotnet-sdk</c> and <c>ilverify</c>.</summary>
[Binding, Scope(Feature = "MSIL oracle runner on the real CLR")]
public sealed class MsilOracleSteps {

  private ReadOnlyMemory<byte> _assembly;
  private string _export = "";
  private OracleResult? _result;
  private IlVerifyReport? _report;

  private static void Require(string toolchain)
    => new RequiresToolchainAttribute(toolchain).Check(Environment.GetEnvironmentVariable("POLYPILER_REQUIRE_TOOLCHAINS"));

  [Given("^the fixture assembly built from \"([^\"]+)\\.cs\" by dotnet-sdk$")]
  public void FixtureAssembly(string name) {
    Require(ClrOracle.Toolchain);
    this._assembly = MsilFixtureBuilder.Build(name);
  }

  [Given("^a hand-assembled method \"int F\\(\\)\" with the IL bytes ((?:[0-9A-F]{2} ?)+)$")]
  public void HandAssembled(string bytes)
    => this._assembly = MsilHandAssembler.Assemble(new("F", PrimitiveTypeCode.Int32, [], Convert.FromHexString(bytes.Replace(" ", "", StringComparison.Ordinal))));

  [Given("^a fixture method \"static int F\\(string s\\)\"$")]
  public void StringMethod() {
    Require(ClrOracle.Toolchain);
    var build = MsilFixtureBuilder.Build("Strings", "namespace Fixtures;\npublic static class Strings {\n  public static int F(string s) => s.Length;\n}\n");
    Assert.That(build.Diagnostics, Is.Empty, string.Join("\n", build.Diagnostics));
    this._assembly = build.Assembly;
    this._export = "Fixtures.Strings::F";
  }

  [When("^the CLR oracle evaluates \"([^\"]+)\" with the bytes ((?:[0-9a-f]{2} ?)+)$")]
  public void EvaluateBytes(string export, string bytes) {
    var data = Convert.FromHexString(bytes.Replace(" ", "", StringComparison.Ordinal));
    this.Evaluate(export, [.. BitConverter.GetBytes((uint)data.Length), .. data]);
  }

  [When("^the CLR oracle evaluates \"([^\"]+)\" with (-?\\d+) and (-?\\d+)$")]
  public void EvaluateInts(string export, int first, int second)
    => this.Evaluate(export, [.. BitConverter.GetBytes(first), .. BitConverter.GetBytes(second)]);

  [When("^the CLR oracle evaluates it$")]
  public void EvaluateIt() => this.Evaluate(this._export, BitConverter.GetBytes(0));

  [When("^ilverify runs over it$")]
  public void Verify() {
    Require(IlVerifyRunner.Toolchain);
    this._report = IlVerifyRunner.Verify(MsilFixtureBuilder.Runner, this._assembly);
  }

  [Then("^the output image is \"([0-9a-f]+)\", the little-endian bytes of the u32 0x([0-9A-F]{8})$")]
  public void OutputImage(string image, string value) {
    Assert.That(image, Is.EqualTo(Convert.ToHexStringLower(BitConverter.GetBytes(uint.Parse(value, NumberStyles.HexNumber, CultureInfo.InvariantCulture)))));
    Assert.That(this.Outputs(), Is.EqualTo(new[] { image }));
  }

  [Then("^the trap line is \"([^\"]+)\"$")]
  public void TrapLine(string line) => Assert.That(this.Outputs(), Is.EqualTo(new[] { line }));

  [Then("^the report is verifiable with (\\d+) findings$")]
  public void Verifiable(int findings) => Assert.That((this._report!.Verifiable, this._report.Findings.Count), Is.EqualTo((true, findings)));

  [Then("^diagnostic PLY3091 names method \"([^\"]+)\" and IL offset ([0-9a-f]{4})$")]
  public void Unverifiable(string method, string offset) {
    var diagnostic = this._report!.Diagnostics("Hand.dll").Single();
    Assert.That(this._report.Verifiable, Is.False);
    Assert.That(diagnostic.Code, Is.EqualTo("PLY3091"));
    Assert.That(diagnostic.Message, Does.Contain($"Hand.T::{method}() at IL_{offset}:"));
  }

  [Then("^diagnostic PLY3092 names parameter (\\d+) and type \"([^\"]+)\"$")]
  public void Unsupported(int index, string type) {
    var diagnostic = this._result!.Diagnostics.Single();
    Assert.That(diagnostic.Code, Is.EqualTo("PLY3092"));
    Assert.That(diagnostic.Message, Does.EndWith($"parameter {index} has type {type}"));
  }

  [Then("^no result line is produced$")]
  public void NoResult() => Assert.That(this._result!.Outputs, Is.Empty);

  private void Evaluate(string export, byte[] input)
    => this._result = new ClrOracle(MsilFixtureBuilder.Runner, this._assembly, export).EvaluateAsync(new("formats/msil", [new TestVector("v0", input, null)])).GetAwaiter().GetResult();

  private IEnumerable<string> Outputs() {
    Assert.That(this._result!.Diagnostics, Is.Empty, string.Join("\n", this._result.Diagnostics));
    return this._result.Outputs.Select(output => output.Length > 0 && output[0] == (byte)'!' ? Encoding.UTF8.GetString(output) : Convert.ToHexStringLower(output));
  }

}
