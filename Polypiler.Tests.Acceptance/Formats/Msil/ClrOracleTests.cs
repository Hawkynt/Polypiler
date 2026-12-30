using System;
using System.Collections.Generic;
using System.IO;
using System.Linq;
using System.Reflection.Metadata;
using System.Security.Cryptography;
using System.Text;
using NUnit.Framework;
using Polypiler.Core.Verification.Images;
using Polypiler.Core.Verification.Oracles;
using Polypiler.Core.Verification.Oracles.Msil;
using Polypiler.Core.Verification.Running;
using Polypiler.Tests.Acceptance.Infra;
using Polypiler.Tests.Acceptance.Support.Msil;
using Polypiler.Tests.Verification.Running.Support;

namespace Polypiler.Tests.Acceptance.Formats.Msil;

/// <summary>
/// The CLR oracle against the real <c>dotnet-sdk</c> and <c>ilverify</c> (#867), along the test design
/// of the work order: the fixtures of <c>tests/fixtures/formats/msil/src</c> run on the CLR in the
/// sandbox and reproduce the vector files of <c>tests/fixtures/formats/msil/oracle</c>, written by hand
/// from RFC 1950 and ECMA-335; every supported parameter kind passes its bits unchanged; what the harness
/// cannot invoke, what does not build, what does not end and what does not verify carries its code.
/// </summary>
[TestFixture, Category("Acceptance"), Category("EndToEnd"), Layer("core")]
[RequiresToolchain(ClrOracle.Toolchain)]
public sealed class ClrOracleTests {

  private static ClrOracle Oracle(string fixture, string export, CallSignature? signature = null, RunLimits? driverLimits = null)
    => new(MsilFixtureBuilder.Runner, MsilFixtureBuilder.Build(fixture), export, driverLimits: driverLimits, signature: signature);

  private static string[] Evaluate(ClrOracle oracle, params string[] inputs) {
    var result = oracle.EvaluateAsync(new("formats/msil", [.. inputs.Select((input, index) => new TestVector($"v{index}", Convert.FromHexString(input), null))])).GetAwaiter().GetResult();
    Assert.That(result.Diagnostics, Is.Empty, string.Join("\n", result.Diagnostics));
    return [.. result.Outputs.Select(output => output.Length > 0 && output[0] == (byte)'!' ? Encoding.UTF8.GetString(output) : Convert.ToHexStringLower(output))];
  }

  private static OracleResult Failure(ClrOracle oracle, params string[] inputs)
    => oracle.EvaluateAsync(new("formats/msil", [.. inputs.Select((input, index) => new TestVector($"v{index}", Convert.FromHexString(input), null))])).GetAwaiter().GetResult();

  private static ComparisonReport Reproduce(string fixture) {
    var vectors = VectorFile.Load(Path.Combine(MsilFixtureBuilder.Vectors, fixture + ".vectors.json"));
    var oracle = Oracle(fixture, vectors.Export!, vectors.Signature);
    return oracle.RunVectors(new(new Dictionary<string, ReadOnlyMemory<byte>>(), vectors.Export!, vectors.Signature!, "msil", TrustLevel.Trusted), vectors);
  }

  /// <summary>Test design 1 and 3: Adler-32 of "abc" and of no bytes, and the vector file of RFC 1950.</summary>
  [Test]
  public void Adler32_ReproducesTheCheckValuesOfRfc1950() {
    Assert.That(Evaluate(Oracle("Adler32", "Fixtures.Adler32::Compute"), "03000000616263", "00000000"), Is.EqualTo(new[] { "27014d02", "01000000" }));

    var report = Reproduce("Adler32");
    Assert.That((report.Total, report.Passed), Is.EqualTo((3, 3)));
  }

  /// <summary>Test design 8: the exception escapes by type; the vector file's trap vector and the vectors around it pass.</summary>
  [Test]
  public void AnEscapingException_IsRecordedByType_AndTheOtherVectorsStillRun() {
    Assert.That(Evaluate(Oracle("Throws", "Fixtures.Throws::Div"), "0100000000000000", "0700000002000000"),
      Is.EqualTo(new[] { "!divide-by-zero System.DivideByZeroException", "03000000" }));

    var report = Reproduce("Throws");
    Assert.That((report.Total, report.Passed), Is.EqualTo((3, 3)));
  }

  /// <summary>Test design 2: an array the method mutates is observed after the call; each vector starts from its own copy.</summary>
  [Test]
  public void AnArrayMutatedInPlace_IsObserved() {
    var signature = new CallSignature([new CallParameter("data", ImageType.Parse("seq<u8>"), ParameterMode.InOut)], null);

    Assert.That(Evaluate(Oracle("Kinds", "Fixtures.Kinds::Increment", signature), "02000000ff00", "02000000ff00"), Is.EqualTo(new[] { "020000000001", "020000000001" }));
  }

  /// <summary>Test design 4 to 6: every supported scalar passes its extreme bits unchanged, a NaN its payload.</summary>
  [TestCase("Bool", "01")]
  [TestCase("Char", "ffff")]
  [TestCase("SByte", "7f")]
  [TestCase("SByte", "80")]
  [TestCase("Byte", "ff")]
  [TestCase("Short", "ff7f")]
  [TestCase("UShort", "ffff")]
  [TestCase("Int", "ffffff7f")]
  [TestCase("UInt", "ffffffff")]
  [TestCase("Long", "ffffffffffffff7f")]
  [TestCase("Long", "0000000000000080")]
  [TestCase("ULong", "ffffffffffffffff")]
  [TestCase("NInt", "ffffffffffffff7f")]
  [TestCase("NUInt", "ffffffffffffffff")]
  [TestCase("Float", "ffff7f7f")]
  [TestCase("Float", "0100c07f")]
  [TestCase("Double", "ffffffffffffef7f")]
  [TestCase("Double", "010000000000f87f")]
  public void EachScalarKind_PassesItsBitsUnchanged(string method, string image)
    => Assert.That(Evaluate(Oracle("Kinds", "Fixtures.Kinds::" + method), image), Is.EqualTo(new[] { image }));

  /// <summary>Test design 7: a span and a read-only span over an array.</summary>
  [TestCase("Sum", "06000000")]
  [TestCase("SumSpan", "0600000003000000010203")]
  public void ASpanParameter_WrapsAnArray(string method, string expected)
    => Assert.That(Evaluate(Oracle("Kinds", "Fixtures.Kinds::" + method), "03000000010203"), Is.EqualTo(new[] { expected }));

  /// <summary>Test design 9: a fixture that does not compile.</summary>
  [Test]
  public void AFixtureThatDoesNotCompile_IsPLY3090WithTheCompilersCode() {
    var build = MsilFixtureBuilder.Build("Broken", "class X {");

    Assert.That(build.Diagnostics.Select(diagnostic => diagnostic.Code), Does.Contain("PLY3090"));
    Assert.That(build.Diagnostics.Single(diagnostic => diagnostic.Code == "PLY3090").Message, Does.Contain("CS1513"));
  }

  /// <summary>Test design 10: a method that never returns ends at the time limit.</summary>
  [Test]
  public void AMethodThatNeverReturns_IsPLY3090AtTheTimeLimit() {
    var result = Failure(Oracle("Kinds", "Fixtures.Kinds::Spin", driverLimits: RunnerTesting.Limits(wallTime: TimeSpan.FromSeconds(5))), "");

    Assert.That(result.Outputs, Is.Empty);
    Assert.That(result.Diagnostics.Single(diagnostic => diagnostic.Code == "PLY3090").Message, Does.EndWith("time limit"));
  }

  /// <summary>Test design 11: a string, an instance method and a generic method are refused, not guessed.</summary>
  [TestCase("Fixtures.Kinds::Length", "0", "System.String")]
  [TestCase("Fixtures.Counter::Next", "this", "Fixtures.Counter")]
  [TestCase("Fixtures.Kinds::Generic", "0", "T")]
  public void AnExportTheHarnessCannotInvoke_IsPLY3092(string export, string index, string type) {
    var result = Failure(Oracle("Kinds", export), "00000000");

    Assert.That(result.Outputs, Is.Empty);
    Assert.That(result.Diagnostics.Select(diagnostic => diagnostic.Message), Is.EqualTo(new[] { $"the CLR harness cannot invoke '{export}': parameter {index} has type {type}" }));
  }

  /// <summary>Test design 12 and the positive case: ilverify accepts what the compiler built and rejects a stack underflow.</summary>
  [Test, RequiresToolchain(IlVerifyRunner.Toolchain)]
  public void Ilverify_AcceptsTheCompilersAssembly_AndRejectsAStackUnderflow() {
    var accepted = IlVerifyRunner.Verify(MsilFixtureBuilder.Runner, MsilFixtureBuilder.Build("Adler32"));
    var rejected = IlVerifyRunner.Verify(MsilFixtureBuilder.Runner, MsilHandAssembler.Assemble(new("F", PrimitiveTypeCode.Int32, [], [0x58, 0x2a])));

    Assert.That((accepted.Verifiable, accepted.Findings.Count), Is.EqualTo((true, 0)));
    Assert.That(rejected.Verifiable, Is.False);
    Assert.That(rejected.Diagnostics("Hand.dll").Select(diagnostic => diagnostic.Message),
      Is.EqualTo(new[] { "ilverify rejects 'Hand.dll': Hand.T::F() at IL_0000: StackUnderflow: Stack underflow." }));
  }

  /// <summary>The hand assembler's IL reaches the CLR as given: a valid method runs and returns its sum.</summary>
  [Test, RequiresToolchain(IlVerifyRunner.Toolchain)]
  public void AHandAssembledMethod_VerifiesAndRuns() {
    // ldarg.0 ldarg.1 add ret
    var assembly = MsilHandAssembler.Assemble(new("G", PrimitiveTypeCode.Int32, [PrimitiveTypeCode.Int32, PrimitiveTypeCode.Int32], [0x02, 0x03, 0x58, 0x2a]));

    Assert.That(IlVerifyRunner.Verify(MsilFixtureBuilder.Runner, assembly).Verifiable, Is.True);
    Assert.That(Evaluate(new ClrOracle(MsilFixtureBuilder.Runner, assembly, "Hand.T::G"), "0200000003000000"), Is.EqualTo(new[] { "05000000" }));
  }

  /// <summary>Test design 13: without ilverify the run is refused with the probe's diagnostic and gives no report.</summary>
  [Test]
  public void AMissingIlverify_IsPLY0021AndNoReport() {
    var runner = new CrossLanguageRunner(RunnerTesting.Host, new MissingToolchain(RunnerTesting.Toolchains, IlVerifyRunner.Toolchain));
    var error = Assert.Throws<ClrOracleException>(() => IlVerifyRunner.Verify(runner, new byte[] { 0x4d, 0x5a }))!;

    Assert.That(error.Diagnostics.Select(diagnostic => diagnostic.Code), Is.EqualTo(new[] { "PLY0021" }));
  }

  /// <summary>The evidence of the work order: the SHA-256 of each fixture assembly, which a deterministic build keeps.</summary>
  [TestCase("Adler32")]
  [TestCase("Throws")]
  public void AFixtureAssembly_IsTheSameOnEachBuild(string fixture) {
    var source = File.ReadAllText(Path.Combine(MsilFixtureBuilder.Sources, fixture + ".cs"));
    var first = MsilFixtureBuilder.Build(fixture);
    var second = MsilFixtureBuilder.Build(fixture, source);
    TestContext.Out.WriteLine($"{fixture}.dll sha256 {Convert.ToHexStringLower(SHA256.HashData(first.Span))}");

    Assert.That(second.Succeeded, Is.True);
    Assert.That(Convert.ToHexStringLower(second.Assembly.Span), Is.EqualTo(Convert.ToHexStringLower(first.Span)));
  }

  /// <summary>Resolves every toolchain as the inner resolver does, but one as absent.</summary>
  private sealed class MissingToolchain(IToolchainResolver inner, string missing) : IToolchainResolver {

    public ToolchainResolution Resolve(string toolchain) => toolchain == missing
      ? ToolchainResolution.Failed(new("PLY0021", Polypiler.Core.DiagnosticSeverity.Error, $"toolchain '{toolchain}' is not installed"))
      : inner.Resolve(toolchain);

  }

}
