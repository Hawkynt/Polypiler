using System;
using System.Collections.Generic;
using System.IO;
using System.Linq;
using System.Security.Cryptography;
using System.Text;
using NUnit.Framework;
using Polypiler.Core.Verification.Images;
using Polypiler.Core.Verification.Oracles;
using Polypiler.Core.Verification.Oracles.Jvm;
using Polypiler.Core.Verification.Running;
using Polypiler.Tests.Acceptance.Infra;
using Polypiler.Tests.Acceptance.Support.Jvm;
using Polypiler.Tests.Verification.Running.Support;

namespace Polypiler.Tests.Acceptance.Formats.Jvm;

/// <summary>
/// The JVM oracle against the real <c>jdk</c> (#843), along the test design of the work order: the
/// fixtures of <c>tests/fixtures/formats/jvm/src</c> run on the JVM under <c>-Xverify:all</c> in the
/// sandbox and reproduce the vector files of <c>tests/fixtures/formats/jvm/oracle</c>, written by hand from
/// RFC 1950 and the JVMS; every supported parameter kind passes its bits unchanged; what the harness
/// cannot invoke, what does not compile, what does not end and what does not verify carries its code;
/// <c>javap</c> decodes the same class files independently.
/// </summary>
[TestFixture, Category("Acceptance"), Category("EndToEnd"), Layer("jvm")]
[RequiresToolchain(JvmOracle.Toolchain)]
public sealed class JvmOracleTests {

  private static JvmOracle Oracle(string fixture, string export, CallSignature? signature = null, RunLimits? driverLimits = null, int release = 21)
    => new(JvmFixtureBuilder.Runner, JvmFixtureBuilder.Build(fixture, release), export, signature, driverLimits: driverLimits, environment: JvmFixtureBuilder.Environment);

  private static CallSignature Signature(string result, params string[] parameters)
    => new([.. parameters.Select((type, index) => {
      var inOut = type.StartsWith("inout ", StringComparison.Ordinal);
      return new CallParameter($"p{index}", ImageType.Parse(inOut ? type[6..] : type), inOut ? ParameterMode.InOut : ParameterMode.In);
    })], result == "void" ? null : ImageType.Parse(result));

  private static string[] Evaluate(JvmOracle oracle, params string[] inputs) {
    var result = Failure(oracle, inputs);
    Assert.That(result.Diagnostics, Is.Empty, string.Join("\n", result.Diagnostics));
    return [.. result.Outputs.Select(output => output.Length > 0 && output[0] == (byte)'!' ? Encoding.UTF8.GetString(output) : Convert.ToHexStringLower(output))];
  }

  private static OracleResult Failure(JvmOracle oracle, params string[] inputs)
    => oracle.EvaluateAsync(new("formats/jvm", [.. inputs.Select((input, index) => new TestVector($"v{index}", Convert.FromHexString(input), null))])).GetAwaiter().GetResult();

  private static ComparisonReport Reproduce(string fixture) {
    var vectors = VectorFile.Load(Path.Combine(JvmFixtureBuilder.Vectors, fixture + ".vectors.json"));
    var oracle = Oracle(fixture, vectors.Export!, vectors.Signature);
    return oracle.RunVectors(new(new Dictionary<string, ReadOnlyMemory<byte>>(), vectors.Export!, vectors.Signature!, "jvm", TrustLevel.Trusted), vectors);
  }

  /// <summary>Test design 1 and 3: Adler-32 of "abc" and of no bytes, and the vector file of RFC 1950.</summary>
  [Test]
  public void Adler32_ReproducesTheCheckValuesOfRfc1950() {
    Assert.That(Evaluate(Oracle("Adler32", "fixtures.Adler32.compute"), "03000000616263", "00000000"), Is.EqualTo(new[] { "27014d02", "01000000" }));

    var report = Reproduce("Adler32");
    Assert.That((report.Total, report.Passed), Is.EqualTo((3, 3)));
  }

  /// <summary>Test design 3: a <c>null</c> array, passed as an absent <c>opt&lt;seq&lt;i8&gt;&gt;</c>, throws in the method.</summary>
  [Test]
  public void ANullArray_ThrowsNullPointerException()
    => Assert.That(Evaluate(Oracle("Adler32", "fixtures.Adler32.compute", Signature("i32", "opt<seq<i8>>")), "00", "0103000000616263"),
      Is.EqualTo(new[] { "!null java.lang.NullPointerException", "27014d02" }));

  /// <summary>Test design 8: the Throwable escapes by class; the vector file's trap vector and the vectors around it pass.</summary>
  [Test]
  public void AnEscapingException_IsRecordedByClass_AndTheOtherVectorsStillRun() {
    Assert.That(Evaluate(Oracle("Throws", "fixtures.Throws.div"), "0100000000000000", "0700000002000000"),
      Is.EqualTo(new[] { "!divide-by-zero java.lang.ArithmeticException", "03000000" }));

    var report = Reproduce("Throws");
    Assert.That((report.Total, report.Passed), Is.EqualTo((3, 3)));
  }

  /// <summary>Test design 2: an array the method mutates is observed after the call; each vector starts from its own copy.</summary>
  [Test]
  public void AnArrayMutatedInPlace_IsObserved()
    => Assert.That(Evaluate(Oracle("Kinds", "fixtures.Kinds.increment", Signature("void", "inout seq<i8>")), "02000000ff00", "02000000ff00"),
      Is.EqualTo(new[] { "020000000001", "020000000001" }));

  /// <summary>Test design 4 to 6: every primitive type passes its extreme bits unchanged, a NaN its payload.</summary>
  [TestCase("bool", "bool", "01")]
  [TestCase("i8", "i8", "7f")]
  [TestCase("i8", "i8", "80")]
  [TestCase("char16", "char16", "ffff")]
  [TestCase("i16", "i16", "ff7f")]
  [TestCase("i32", "i32", "ffffff7f")]
  [TestCase("i64", "i64", "ffffffffffffff7f")]
  [TestCase("i64", "i64", "0000000000000080")]
  [TestCase("f32", "f32", "ffff7f7f")]
  [TestCase("f32", "f32", "0100c07f")]
  [TestCase("f64", "f64", "ffffffffffffef7f")]
  [TestCase("f64", "f64", "010000000000f87f")]
  public void EachPrimitiveType_PassesItsBitsUnchanged(string method, string type, string image)
    => Assert.That(Evaluate(Oracle("Kinds", "fixtures.Kinds." + method, Signature(type, type)), image), Is.EqualTo(new[] { image }));

  /// <summary>Test design 6: every primitive array type passes its elements' extreme bits unchanged, in and out.</summary>
  [TestCase("bools", "bool", "0100")]
  [TestCase("i8s", "i8", "7f80")]
  [TestCase("char16s", "char16", "ffff0000")]
  [TestCase("i16s", "i16", "ff7f0080")]
  [TestCase("i32s", "i32", "ffffff7f00000080")]
  [TestCase("i64s", "i64", "ffffffffffffff7f0000000000000080")]
  [TestCase("f32s", "f32", "ffff7f7f0100c07f")]
  [TestCase("f64s", "f64", "ffffffffffffef7f010000000000f87f")]
  public void EachPrimitiveArrayType_PassesItsBitsUnchanged(string method, string element, string elements) {
    var image = "02000000" + elements;

    Assert.That(Evaluate(Oracle("Kinds", "fixtures.Kinds." + method), image), Is.EqualTo(new[] { image }));
    var derived = Oracle("Kinds", "fixtures.Kinds." + method).Signature();
    Assert.That((derived.Parameters.Single().Type.ToString(), derived.Parameters.Single().Mode, derived.Result?.ToString()), Is.EqualTo(($"seq<{element}>", ParameterMode.In, $"seq<{element}>")));
  }

  /// <summary>Test design 7: the class files of release 17 and of release 21 compute the same.</summary>
  [Test]
  public void Release17And21_ComputeTheSame() {
    var at17 = Evaluate(Oracle("Adler32", "fixtures.Adler32.compute", release: 17), "03000000616263", "0900000057696b697065646961");
    var at21 = Evaluate(Oracle("Adler32", "fixtures.Adler32.compute", release: 21), "03000000616263", "0900000057696b697065646961");

    Assert.That(at17, Is.EqualTo(at21));
    Assert.That(at21, Is.EqualTo(new[] { "27014d02", "9803e611" }));
    Assert.That((JavapRunner.Describe(JvmFixtureBuilder.Build("Adler32", 17)["fixtures/Adler32.class"]).MajorVersion,
      JavapRunner.Describe(JvmFixtureBuilder.Build("Adler32", 21)["fixtures/Adler32.class"]).MajorVersion), Is.EqualTo((61, 65)));
  }

  /// <summary>Test design 9: a source that does not compile is PLY3190 with javac's message.</summary>
  [Test]
  public void ASourceThatDoesNotCompile_IsPLY3190WithJavacsMessage() {
    var build = JvmFixtureBuilder.Build("X.java", "class X {", 21);

    Assert.That(build.Succeeded, Is.False);
    Assert.That(build.Diagnostics.Single(diagnostic => diagnostic.Code == "PLY3190").Message, Does.Contain("X.java:1: error: reached end of file while parsing"));
  }

  /// <summary>Test design 10: a method that never returns ends at the time limit.</summary>
  [Test]
  public void AMethodThatNeverReturns_IsPLY3190AtTheTimeLimit() {
    var result = Failure(Oracle("Kinds", "fixtures.Kinds.spin", driverLimits: RunnerTesting.Limits(wallTime: TimeSpan.FromSeconds(5))), "");

    Assert.That(result.Outputs, Is.Empty);
    Assert.That(result.Diagnostics.Single(diagnostic => diagnostic.Code == "PLY3190").Message, Does.EndWith("time limit"));
  }

  /// <summary>Test design 11: a String, an instance method and a multi-dimensional array are refused, not guessed.</summary>
  [TestCase("fixtures.Kinds.length", "0", "Ljava/lang/String;")]
  [TestCase("fixtures.Kinds.next", "this", "Lfixtures/Kinds;")]
  [TestCase("fixtures.Kinds.rows", "0", "[[I")]
  public void AnExportTheHarnessCannotInvoke_IsPLY3191(string export, string index, string descriptor) {
    var result = Failure(Oracle("Kinds", export), "00000000");

    Assert.That(result.Outputs, Is.Empty);
    Assert.That(result.Diagnostics.Select(diagnostic => diagnostic.Message), Is.EqualTo(new[] { $"the JVM harness cannot invoke '{export}': parameter {index} has type {descriptor}" }));
  }

  /// <summary>Test design 12 and the positive case: the verifier accepts what javac built and rejects a stack underflow and a malformed class.</summary>
  [Test]
  public void TheVerifier_AcceptsJavacsClass_AndRejectsAStackUnderflowAndABadMagic() {
    var accepted = JvmVerifyRunner.Verify(JvmFixtureBuilder.Runner, JvmFixtureBuilder.Build("Adler32", 17), "fixtures.Adler32", null, JvmFixtureBuilder.Environment);
    var underflow = JvmVerifyRunner.Verify(JvmFixtureBuilder.Runner, Classes("fixtures/BadStack.class", JvmFixtureBuilder.Hex("corrupt/bad-stack.hex")), "fixtures.BadStack", null, JvmFixtureBuilder.Environment);
    var badMagic = JvmVerifyRunner.Verify(JvmFixtureBuilder.Runner, Classes("fixtures/BadMagic.class", [0, 0, 0, 0]), "fixtures.BadMagic", null, JvmFixtureBuilder.Environment);
    TestContext.Out.WriteLine($"bad-stack.hex: {underflow.ErrorClass}: {underflow.Message}");

    Assert.That(accepted, Is.EqualTo(new JvmVerifyReport(true, null, null)));
    Assert.That(accepted.Diagnostics("fixtures.Adler32"), Is.Empty);
    Assert.That((underflow.Accepted, underflow.ErrorClass), Is.EqualTo((false, "java.lang.VerifyError")));
    Assert.That(underflow.Diagnostics("fixtures.BadStack").Select(diagnostic => (diagnostic.Code, diagnostic.Message)),
      Is.EqualTo(new[] { ("PLY3192", "the JVM rejects class 'fixtures.BadStack': java.lang.VerifyError: Operand stack underflow") }));
    Assert.That((badMagic.Accepted, badMagic.ErrorClass), Is.EqualTo((false, "java.lang.ClassFormatError")));
  }

  /// <summary>The hand-made class is what it claims: javap decodes the method that pops from an empty stack.</summary>
  [Test]
  public void TheBadStackClass_PopsFromAnEmptyStack() {
    var method = JavapRunner.Describe(JvmFixtureBuilder.Hex("corrupt/bad-stack.hex")).Method("f");

    Assert.That((method.Descriptor, method.Flags), Is.EqualTo(("()I", "ACC_PUBLIC, ACC_STATIC")));
    Assert.That(method.Code.Select(instruction => (instruction.Pc, instruction.Mnemonic)), Is.EqualTo(new[] { (0, "pop"), (1, "iconst_0"), (2, "ireturn") }));
  }

  /// <summary>Test design 13: the javap listing of Adler32.class: method compute, descriptor ([B)I, a code listing and a StackMapTable.</summary>
  [Test]
  public void TheJavapListing_DecodesTheFixtureClass() {
    var classFile = JvmFixtureBuilder.Build("Adler32", 21)["fixtures/Adler32.class"];
    var listing = JavapRunner.Describe(classFile);
    TestContext.Out.WriteLine(JavapRunner.Text(classFile));

    var compute = listing.Method("compute");
    Assert.That((listing.ClassName, listing.MajorVersion), Is.EqualTo(("fixtures.Adler32", 65)));
    Assert.That(compute.Descriptor, Is.EqualTo("([B)I"));
    Assert.That(compute.Code, Is.Not.Empty);
    Assert.That(compute.Code[^1].Mnemonic, Is.EqualTo("ireturn"));
    Assert.That(compute.StackMapEntries, Is.GreaterThan(0));
    Assert.That(listing.Method("<init>").Descriptor, Is.EqualTo("()V"));
    Assert.That(listing.ConstantPool.Any(constant => constant.Kind == "Integer" && constant.Value == "65521"), Is.True);
  }

  /// <summary>The exception table of a method with a handler is read row by row.</summary>
  [Test]
  public void TheJavapListing_ReadsAnExceptionTable() {
    var build = JvmFixtureBuilder.Build("E.java", "class E { static int f(int a) { try { return 10 / a; } catch (ArithmeticException e) { return -1; } } }", 21);
    var method = JavapRunner.Describe(build.Classes["E.class"]).Method("f");

    Assert.That(method.ExceptionTable, Is.EqualTo(new[] { new JavapHandler(0, 4, 5, "Class java/lang/ArithmeticException") }));
    Assert.That(method.StackMapEntries, Is.EqualTo(1));
  }

  /// <summary>The evidence of the work order: the SHA-256 of each fixture class, the same on each build.</summary>
  [TestCase("Adler32")]
  [TestCase("Throws")]
  public void AFixtureClass_IsTheSameOnEachBuild(string fixture) {
    var path = $"fixtures/{fixture}.class";
    var first = JvmFixtureBuilder.Build(fixture, 21)[path];
    var second = JvmFixtureBuilder.Build(fixture + ".java", File.ReadAllText(Path.Combine(JvmFixtureBuilder.Sources, fixture + ".java")), 21);
    TestContext.Out.WriteLine($"{fixture}.class sha256 {Convert.ToHexStringLower(SHA256.HashData(first.Span))}");

    Assert.That(second.Succeeded, Is.True);
    Assert.That(Convert.ToHexStringLower(second.Classes[path].Span), Is.EqualTo(Convert.ToHexStringLower(first.Span)));
  }

  /// <summary>Without the JDK's <c>java</c> the run is refused with the probe's diagnostic and gives no report.</summary>
  [Test]
  public void AMissingJava_IsPLY0021AndNoReport() {
    var runner = new CrossLanguageRunner(RunnerTesting.Host, new MissingToolchain(new Infra.Ci.JvmCommands(RunnerTesting.Toolchains).Toolchains, "java"));
    var error = Assert.Throws<JvmOracleException>(() => JvmVerifyRunner.Verify(runner, Classes("fixtures/Adler32.class", new byte[] { 0xca, 0xfe }), "fixtures.Adler32"))!;

    Assert.That(error.Diagnostics.Select(diagnostic => diagnostic.Code), Is.EqualTo(new[] { "PLY0021" }));
  }

  private static Dictionary<string, ReadOnlyMemory<byte>> Classes(string path, byte[] bytes) => new(StringComparer.Ordinal) { [path] = bytes };

  /// <summary>Resolves every toolchain as the inner resolver does, but one as absent.</summary>
  private sealed class MissingToolchain(IToolchainResolver inner, string missing) : IToolchainResolver {

    public ToolchainResolution Resolve(string toolchain) => toolchain == missing
      ? ToolchainResolution.Failed(new("PLY0021", Polypiler.Core.DiagnosticSeverity.Error, $"toolchain '{toolchain}' is not installed"))
      : inner.Resolve(toolchain);

  }

}
