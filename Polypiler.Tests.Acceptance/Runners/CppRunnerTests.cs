using System;
using System.Collections.Generic;
using System.IO;
using System.Linq;
using System.Text;
using NUnit.Framework;
using Polypiler.Core;
using Polypiler.Core.Verification.Images;
using Polypiler.Core.Verification.Oracles;
using Polypiler.Core.Verification.Runners;
using Polypiler.Core.Verification.Running;
using Polypiler.Prototype.Testing;
using Polypiler.Tests.Acceptance.Infra;
using Polypiler.Tests.Acceptance.Infra.Ci;
using Polypiler.Tests.Verification.Running.Support;
using Polypiler.Tooling.Toolchains;

namespace Polypiler.Tests.Acceptance.Runners;

/// <summary>
/// The C++ runner (#412) on the pinned <c>gcc</c> and <c>clang</c>: the language-independent contract on
/// <c>conformance.cpp</c>, and every row of the issue's test design on the fixtures of
/// <c>tests/fixtures/cpp/runner</c>. Every unit is built and executed for real, under the sanitizers
/// wherever <c>tooling/ci/layers/native.sanitizers.yaml</c> has them; <c>gcc</c> is used on Linux only,
/// so the class runs there.
/// </summary>
[TestFixture, Category("Acceptance"), Category("EndToEnd"), Layer("native")]
[RequiresToolchain("gcc"), RequiresToolchain("clang")]
public sealed class CppRunnerTests : LanguageRunnerConformance {

  /// <summary>The folder of the runner's fixtures.</summary>
  public static string Fixtures { get; } = Path.Combine(PrototypeFixture.RepositoryRoot, "tests", "fixtures", "cpp", "runner");

  /// <summary>The vendored doctest header.</summary>
  public static string DoctestHeader { get; } = Path.Combine(PrototypeFixture.RepositoryRoot, "Vendored", "doctest", "doctest.h");

  private DirectoryInfo? _directory;

  [SetUp]
  public void CreateWorkspace() => this._directory = Directory.CreateTempSubdirectory("polypiler-cpp-");

  [TearDown]
  public void DeleteWorkspace() => this._directory?.Delete(true);

  /// <summary>The options of this platform: the given ones without the sanitizing builds the sanitizer table does not have.</summary>
  internal static CppRunnerOptions OptionsOf(CppRunnerOptions? options = null) {
    options ??= CppRunnerOptions.Default;
    var without = options.Compilers.Where(compiler => NativeFlags.SanitizersOf(compiler, ToolchainLocator.CurrentPlatform) is null).ToHashSet(StringComparer.Ordinal);
    return options with { WithoutSanitizers = without };
  }

  /// <summary>A runner over the repository lock, keeping its builds in a folder.</summary>
  internal static CppRunner Runner(string workspace, CppRunnerOptions? options = null)
    => new(new CrossLanguageRunner(RunnerTesting.Host, RunnerTesting.Toolchains), workspace, OptionsOf(options), null, DoctestHeader);

  /// <summary>The source of a fixture.</summary>
  internal static string Source(string file) => File.ReadAllText(Path.Combine(Fixtures, file));

  /// <summary>The input of a unit of one fixture file.</summary>
  internal static RunnerInput Input(string file, string export, CallSignature signature, string profile = "cpp/cpp20")
    => new(new Dictionary<string, ReadOnlyMemory<byte>>(StringComparer.Ordinal) { [file] = Encoding.UTF8.GetBytes(Source(file)) }, export, signature, profile, TrustLevel.Trusted);

  /// <summary>A signature in the notation of the issue: <c>(x: u32 in, n: u8 in) -&gt; u32</c>.</summary>
  internal static CallSignature Signature(string text) {
    var arrow = text.LastIndexOf("->", StringComparison.Ordinal);
    var inner = text[(text.IndexOf('(') + 1)..text.LastIndexOf(')', arrow)].Trim();
    var parameters = inner.Length == 0 ? [] : inner.Split(", ").Select(parameter => {
      var colon = parameter.IndexOf(':');
      var parts = parameter[(colon + 1)..].Trim().Split(' ');
      var mode = parts.Length > 1 ? parts[1] switch { "inout" => ParameterMode.InOut, "out" => ParameterMode.Out, _ => ParameterMode.In } : ParameterMode.In;
      return new CallParameter(parameter[..colon].Trim(), ImageType.Parse(parts[0]), mode);
    }).ToList();
    var result = text[(arrow + 2)..].Trim();
    return new(parameters, result == "void" ? null : ImageType.Parse(result));
  }

  /// <summary>Compiles a unit; the build must succeed.</summary>
  internal static CompileResult Built(CppRunner runner, RunnerInput input) {
    var compiled = runner.Compile(input);
    Assert.That(compiled.Outcome, Is.EqualTo(RunOutcome.Completed), string.Join("\n", compiled.Diagnostics));
    return compiled;
  }

  private static byte[][] Images(params string[] hex) => [.. hex.Select(Convert.FromHexString)];

  private static string Line(CallOutcome outcome) => outcome.Trap is { } trap ? $"!{trap} {outcome.NativeTrapName}" : Convert.ToHexStringLower(outcome.Image!);

  private string Workspace => this._directory!.FullName;

  private IReadOnlyList<CallOutcome> Call(string file, string export, string signature, CppRunnerOptions? options, params string[] inputs) {
    var runner = Runner(this.Workspace, options);
    var parsed = Signature(signature);
    var compiled = Built(runner, Input(file, export, parsed));
    return runner.ExecuteFunction(compiled.Directory, export, parsed, Images(inputs));
  }

  private static readonly CppRunnerOptions _gccSanitize = CppRunnerOptions.Default with { Compilers = [CppRunner.Gcc], Configurations = [CppConfiguration.Sanitize] };

  private static readonly CppRunnerOptions _sanitize = CppRunnerOptions.Default with { Configurations = [CppConfiguration.Sanitize] };

  // ---- the conformance suite ----

  protected override string ExportOf(string operation) => "conformance::" + operation;

  protected override (ILanguageRunner Runner, RunnerInput Input) Fixture(VectorFile vectors)
    => (Runner(this.Workspace), Input("conformance.cpp", vectors.Export!, vectors.Signature!));

  protected override (ILanguageRunner Runner, RunnerInput Input, string RejectionCode) BrokenFixture(VectorFile vectors)
    => (Runner(this.Workspace), Input("syntax_error.cpp", vectors.Export!, vectors.Signature!), CppRunnerDiagnostics.Rejected.Code);

  protected override (ILanguageRunner Runner, RunnerInput Input) EndlessFixture(VectorFile vectors)
    => (Runner(this.Workspace, _gccSanitize with { DriverLimits = RunnerTesting.Limits(wallTime: TimeSpan.FromSeconds(3)) }), Input("spin.cpp", vectors.Export!, vectors.Signature!));

  // ---- scenarios and the test design ----

  [Test]
  public void ExecuteFunction_ReturnsTheImagesAndTheShiftTrap_OnEveryBuild() {
    var runner = Runner(this.Workspace);
    var signature = Signature("(x: u32 in, n: u8 in) -> u32");
    var compiled = Built(runner, Input("rotl32.cpp", "rotl32", signature));
    var outcomes = runner.ExecuteFunction(compiled.Directory, "rotl32", signature, Images("0100008001", "7856341208", "7856341200"));

    Assert.That(outcomes.Select(Line), Is.EqualTo(new[] { "03000000", "12785634", "!invalid-shift UndefinedBehaviour" }));
    Assert.That(runner.LastLines.Keys, Is.EquivalentTo(new[] { "driver-gcc-sanitize", "driver-gcc-release", "driver-clang-sanitize", "driver-clang-release" }));
    Assert.That(runner.LastLines.Values.Select(lines => string.Join(",", lines.Take(2))).Distinct(), Is.EqualTo(new[] { "03000000,12785634" }));
    Assert.That(runner.DriverStarts, Is.EqualTo(4), "one start per build: the trapping call is the last");
    Assert.That(runner.LastEvidence[2], Does.Contain("shift exponent 32 is too large"));
  }

  [Test]
  public void RunVectors_PassesEveryVectorOfAdler32() {
    var vectors = VectorFile.Load(Path.Combine(Fixtures, "adler32.vectors.json"));
    var report = Runner(this.Workspace).RunVectors(Input("adler32.cpp", "adler32", vectors.Signature!), vectors);

    Assert.That((report.Total, report.Passed, report.Outcomes.Count(outcome => !outcome.Passed)), Is.EqualTo((3, 3, 0)));
  }

  [Test]
  public void RunVectors_ReproducesTheVectorFiles_OfRotl32AndThrows() {
    foreach (var (file, vectorFile) in new[] { ("rotl32.cpp", "rotl32.vectors.json"), ("throws.cpp", "throws.vectors.json") }) {
      var vectors = VectorFile.Load(Path.Combine(Fixtures, vectorFile));
      var report = Runner(this.Workspace).RunVectors(Input(file, vectors.Export!, vectors.Signature!), vectors);
      Assert.That(report.Verified, Is.True, vectorFile);
    }
  }

  [Test]
  public void AnUncaughtException_IsATrapLine() {
    var runner = Runner(this.Workspace);
    var signature = Signature("(v: seq<i32> in, i: u64 in) -> i32");
    var compiled = Built(runner, Input("throws.cpp", "at", signature));
    var outcomes = runner.ExecuteFunction(compiled.Directory, "at", signature,
      Images("030000000100000002000000030000000200000000000000", "030000000100000002000000030000000300000000000000"));

    Assert.That(runner.LastLines["driver-gcc-sanitize"], Is.EqualTo(new[] { "03000000", "!bounds std::out_of_range" }));
    Assert.That((outcomes[1].Trap!.Kind, outcomes[1].NativeTrapName), Is.EqualTo((TrapKind.Bounds, "std::out_of_range")));
  }

  [TestCase("cpp/cpp20/signed-char", "(c: i8 in) -> i32", "ffffffff")]
  [TestCase("cpp/cpp20/unsigned-char", "(c: u8 in) -> i32", "ff000000")]
  public void TheSignednessOfChar_IsTakenFromTheOptions(string profile, string derived, string expected) {
    var runner = Runner(this.Workspace);
    var files = new Dictionary<string, ReadOnlyMemory<byte>>(StringComparer.Ordinal) { ["char_sign.cpp"] = Encoding.UTF8.GetBytes(Source("char_sign.cpp")) };
    var signature = runner.Derive(files, "widen", profile);
    var compiled = Built(runner, Input("char_sign.cpp", "widen", signature, profile));
    var outcomes = runner.ExecuteFunction(compiled.Directory, "widen", signature, Images("ff"));

    Assert.That(signature.ToString(), Is.EqualTo(derived));
    Assert.That(Line(outcomes[0]), Is.EqualTo(expected));
  }

  [Test]
  public void ASourceThatDoesNotCompile_IsReportedForEveryCompiler() {
    var compiled = Runner(this.Workspace).Compile(Input("syntax_error.cpp", "conformance::add", Signature("(a: u32 in, b: u32 in) -> u32")));

    Assert.That(compiled.Outcome, Is.EqualTo(RunOutcome.BuildFailed));
    Assert.That(compiled.Diagnostics.Count(diagnostic => diagnostic.Code == "PLY0030"), Is.EqualTo(2));
    var rejections = compiled.Diagnostics.Where(diagnostic => diagnostic.Code == CppRunnerDiagnostics.Rejected.Code).Select(diagnostic => diagnostic.Message).ToList();
    Assert.That(rejections, Has.Count.EqualTo(2));
    Assert.That(rejections[0], Does.StartWith("gcc (sanitize) rejected the input: ").And.Contain("error"));
    Assert.That(rejections[1], Does.StartWith("clang (sanitize) rejected the input: ").And.Contain("error"));
    Assert.That(Directory.Exists(compiled.Directory) && Directory.EnumerateFileSystemEntries(compiled.Directory).Any(), Is.False, "no executable is produced");
  }

  [Test]
  public void AHeapOverflow_IsCaughtByTheAddressSanitizer() {
    var outcomes = this.Call("heap_overflow.cpp", "peek", "(i: i32 in) -> i32", null, "03000000", "04000000");

    Assert.That(outcomes.Select(Line), Is.EqualTo(new[] { "28000000", "!bounds MemoryError" }));
  }

  [Test]
  public void ARequestThatDoesNotFitTheDeclaration_IsRefusedBeforeCompiling() {
    var runner = Runner(this.Workspace);
    var error = Assert.Throws<LanguageRunnerException>(() => runner.ExecuteFunction(this.Workspace, "rotl32", Signature("(x: u32 in, n: u8 in) -> u32"), Images("010000800102")))!;
    Assert.That(error.Diagnostics.Select(diagnostic => diagnostic.Code), Is.EqualTo(new[] { CppRunnerDiagnostics.Protocol.Code }));
    Assert.That(runner.DriverStarts, Is.Zero);

    var refused = runner.Compile(Input("rotl32.cpp", "rotl32", Signature("(x: u64 in, n: u8 in) -> u32")));
    Assert.That(refused.Diagnostics.Select(diagnostic => diagnostic.Code), Is.EqualTo(new[] { CppRunnerDiagnostics.Unsupported.Code }), "no build ran: no PLY0030");
    Assert.That(refused.Diagnostics[0].Message, Does.Contain("std::uint32_t").And.Contain("u64"));
  }

  [TestCase("id_bool", "bool", "01")]
  [TestCase("id_char", "i8", "80")]
  [TestCase("id_schar", "i8", "ff")]
  [TestCase("id_uchar", "u8", "ff")]
  [TestCase("id_short", "i16", "0080")]
  [TestCase("id_ushort", "u16", "ffff")]
  [TestCase("id_int", "i32", "00000080")]
  [TestCase("id_uint", "u32", "ffffffff")]
  [TestCase("id_llong", "i64", "0000000000000080")]
  [TestCase("id_ullong", "u64", "ffffffffffffffff")]
  [TestCase("id_i8", "i8", "7f")]
  [TestCase("id_u16", "u16", "3412")]
  [TestCase("id_i64", "i64", "ffffffffffffff7f")]
  [TestCase("id_char8", "u8", "c3")]
  [TestCase("id_char16", "char16", "ac20")]
  [TestCase("id_char32", "u32", "00f60100")]
  [TestCase("id_float", "f32", "0000803f")]
  [TestCase("id_float", "f32", "0100c07f")]
  [TestCase("id_float", "f32", "00000080")]
  [TestCase("id_float", "f32", "0000807f")]
  [TestCase("id_float", "f32", "01000000")]
  [TestCase("id_double", "f64", "000000000000f03f")]
  [TestCase("id_double", "f64", "010000000000f87f")]
  [TestCase("id_vector", "seq<u8>", "03000000010203")]
  [TestCase("id_vector", "seq<u8>", "00000000")]
  [TestCase("id_array", "seq<i32>", "0400000001000000020000000300000004000000")]
  [TestCase("id_view", "bytes", "0300000061620a")]
  [TestCase("id_string", "bytes", "00000000")]
  public void EveryTransportedType_ReturnsItsImageUnchanged(string export, string type, string image) {
    var outcomes = this.Call("transport.cpp", export, $"(v: {type} in) -> {type}", _gccSanitize, image);

    Assert.That(Line(outcomes[0]), Is.EqualTo(image));
  }

  [Test]
  public void ASpan_IsAddedUp() => Assert.That(Line(this.Call("transport.cpp", "sum_span", "(v: seq<u8> in) -> u32", _gccSanitize, "03000000010203")[0]), Is.EqualTo("06000000"));

  [TestCase("reverse", "(data: seq<u8> inout) -> void", "03000000010203", "03000000030201")]
  [TestCase("bump", "(x: i32 inout) -> void", "05000000", "06000000")]
  [TestCase("answer", "(x: i32 out) -> void", "", "2a000000")]
  [TestCase("bump", "(x: i32 in) -> void", "05000000", "")]
  public void ArgumentsTheCallChanges_AreWrittenAfterTheResult(string export, string signature, string input, string output)
    => Assert.That(Line(this.Call("reverse.cpp", export, signature, _gccSanitize, input)[0]), Is.EqualTo(output));

  [Test]
  public void AnArrayOfTheWrongCount_IsAProtocolError() {
    var runner = Runner(this.Workspace, _gccSanitize);
    var signature = Signature("(values: seq<i32> in) -> i32");
    var compiled = Built(runner, Input("reverse.cpp", "sum4", signature));

    Assert.That(Line(runner.ExecuteFunction(compiled.Directory, "sum4", signature, Images("0400000001000000020000000300000004000000"))[0]), Is.EqualTo("0a000000"));
    var error = Assert.Throws<LanguageRunnerException>(() => runner.ExecuteFunction(compiled.Directory, "sum4", signature, Images("03000000010000000200000003000000")))!;
    Assert.That(error.Diagnostics.Select(diagnostic => diagnostic.Code), Does.Contain(CppRunnerDiagnostics.Protocol.Code));
  }

  [TestCase("cpp/cpp17")]
  [TestCase("cpp/cpp23")]
  public void TheStandard_IsTheProfiles(string profile) {
    var runner = Runner(this.Workspace, _gccSanitize);
    var compiled = runner.Compile(Input("adler32.cpp", "adler32", Signature("(data: seq<u8> in) -> u32"), profile));

    if (profile.EndsWith("17", StringComparison.Ordinal)) {
      Assert.That(compiled.Outcome, Is.EqualTo(RunOutcome.BuildFailed), "std::span is C++20");
      Assert.That(compiled.Diagnostics.Select(diagnostic => diagnostic.Code), Does.Contain("PLY0030").And.Contain(CppRunnerDiagnostics.Rejected.Code));
    } else {
      Assert.That(compiled.Outcome, Is.EqualTo(RunOutcome.Completed), string.Join("\n", compiled.Diagnostics));
    }
  }

  [TestCase("throw_out_of_range", "00000000", "!bounds std::out_of_range")]
  [TestCase("throw_invalid_argument", "00000000", "!invalid-argument std::invalid_argument")]
  [TestCase("throw_domain_error", "00000000", "!divide-by-zero std::domain_error")]
  [TestCase("throw_overflow_error", "00000000", "!overflow std::overflow_error")]
  [TestCase("throw_runtime_error", "00000000", "!other:std::runtime_error std::runtime_error")]
  [TestCase("throw_int", "00000000", "!other:UnknownException UnknownException")]
  [TestCase("throw_derived", "00000000", "!bounds past_end")]
  [TestCase("ply_trap_one", "00000000", "!divide-by-zero DivideByZero")]
  [TestCase("add_overflow", "01000000", "!overflow UndefinedBehaviour")]
  [TestCase("divide", "00000000", "!divide-by-zero UndefinedBehaviour")]
  [TestCase("shift", "20000000", "!invalid-shift UndefinedBehaviour")]
  [TestCase("index", "04000000", "!bounds UndefinedBehaviour")]
  [TestCase("deref", "00000000", "!null UndefinedBehaviour")]
  [TestCase("no_return", "00000000", "!unreachable UndefinedBehaviour")]
  [TestCase("terminate_noexcept", "00000000", "!other:Abort Abort")]
  [TestCase("raise_term", "00000000", "!other:Signal Signal")]
  public void EveryRowOfTheTrapTables_GivesItsClass(string export, string input, string line) {
    var options = _sanitize with { TrapCodes = new Dictionary<int, string> { [1] = "DivideByZero" } };
    Assert.That(Line(this.Call("traps.cpp", export, "(x: i32 in) -> i32", options, input)[0]), Is.EqualTo(line));
  }

  [Test]
  public void AFloatCastOutOfRange_IsAnOverflow()
    => Assert.That(Line(this.Call("traps.cpp", "narrow", "(x: f64 in) -> i32", _sanitize, "0000c00b5ae6e641")[0]), Is.EqualTo("!overflow UndefinedBehaviour"));

  [TestCase(0)]
  [TestCase(1)]
  [TestCase(2)]
  public void ATrappingCall_RestartsTheDriverOnTheRemainingLines(int position) {
    var runner = Runner(this.Workspace, _gccSanitize);
    var signature = Signature("(x: u32 in, n: u8 in) -> u32");
    var compiled = Built(runner, Input("rotl32.cpp", "rotl32", signature));
    var inputs = new List<string> { "0100008001", "7856341208" };
    inputs.Insert(position, "7856341200");
    var outcomes = runner.ExecuteFunction(compiled.Directory, "rotl32", signature, Images([.. inputs]));

    Assert.That(outcomes.Select((outcome, index) => outcome.Trap is null ? "image" : index.ToString()), Is.EqualTo(Enumerable.Range(0, 3).Select(index => index == position ? index.ToString() : "image")));
    Assert.That(runner.DriverStarts, Is.EqualTo(position == 2 ? 1 : 2));
  }

  [TestCase(0)]
  [TestCase(1)]
  [TestCase(10_000)]
  public void ManyOrNoCalls_KeepTheirOrderWithOneDriverStart(int count) {
    var runner = Runner(this.Workspace, _gccSanitize);
    var signature = Signature("(x: u32 in, n: u8 in) -> u32");
    var compiled = Built(runner, Input("rotl32.cpp", "rotl32", signature));
    var inputs = Enumerable.Range(0, count).Select(index => BitConverter.GetBytes((uint)index).Append((byte)1).ToArray()).ToList();
    var outcomes = runner.ExecuteFunction(compiled.Directory, "rotl32", signature, inputs);

    Assert.That(outcomes.Select(outcome => BitConverter.ToUInt32(outcome.Image!)), Is.EqualTo(Enumerable.Range(0, count).Select(index => (uint)index << 1)));
    Assert.That(runner.DriverStarts, Is.EqualTo(1));
  }

  [Test]
  public void TheCompilersDisagreeing_IsPly1496() {
    var error = Assert.Throws<LanguageRunnerException>(() => this.Call("compiler_id.cpp", "compiler_id", "() -> i32", _sanitize, ""))!;

    var disagreement = error.Diagnostics.Single(diagnostic => diagnostic.Code == CppRunnerDiagnostics.Disagreement.Code);
    Assert.That(disagreement.Message, Is.EqualTo("tuple 0: gcc/sanitize gives 00000000, clang/sanitize gives 01000000"));
  }

  [TestCase("twice", "(x: i32 in) -> i32", "overloaded")]
  [TestCase("thrice", "(x: i32 in) -> i32", "not declared")]
  [TestCase("first", "(values: seq<i32> in) -> i32", "has no image")]
  [TestCase("kernels::triple", "(x: i32 inout) -> i32", "allows the modes in")]
  [TestCase("kernels::triple", "(x: i32 in, y: i32 in) -> i32", "has 2 parameter(s)")]
  [TestCase("kernels::triple", "(x: i32 in) -> i64", "the result of")]
  public void ADeclarationTheRequestDoesNotFit_IsPly1498(string export, string signature, string reason) {
    var compiled = Runner(this.Workspace, _gccSanitize).Compile(Input("overloads.cpp", export, Signature(signature)));

    Assert.That(compiled.Diagnostics.Select(diagnostic => diagnostic.Code), Is.EqualTo(new[] { CppRunnerDiagnostics.Unsupported.Code }));
    Assert.That(compiled.Diagnostics[0].Message, Does.Contain(reason));
  }

  [Test]
  public void AQualifiedExport_IsCalled()
    => Assert.That(Line(this.Call("overloads.cpp", "kernels::triple", "(x: i32 in) -> i32", _gccSanitize, "05000000")[0]), Is.EqualTo("0f000000"));

  [Test]
  public void AWrongExpectation_IsAMismatchWithItsDetail() {
    var vectors = VectorFile.Parse(Source("adler32.vectors.json").Replace("\"01000000\"", "\"02000000\"", StringComparison.Ordinal), "adler32.vectors.json");
    var runner = Runner(this.Workspace, _gccSanitize);
    var report = runner.RunVectors(Input("adler32.cpp", "adler32", vectors.Signature!), vectors);
    var diagnostics = runner.Explain(report, vectors);

    Assert.That(diagnostics.Select(diagnostic => diagnostic.Code), Is.EqualTo(new[] { "PLY0051", CppRunnerDiagnostics.Mismatch.Code }));
    Assert.That(diagnostics[1].Message, Is.EqualTo("tuple 0: expected 2, actual 1"));
  }

  [Test]
  public void ASanitizerOutcomeWhereAValueIsExpected_IsAlsoPly1497() {
    var vectors = VectorFile.Parse(Source("rotl32.vectors.json").Replace("\"expectedTrap\": \"invalid-shift\"", "\"expected\": { \"hex\": \"78563412\" }", StringComparison.Ordinal), "rotl32.vectors.json");
    var runner = Runner(this.Workspace, _gccSanitize);
    var report = runner.RunVectors(Input("rotl32.cpp", "rotl32", vectors.Signature!), vectors);

    Assert.That(runner.Explain(report, vectors).Select(diagnostic => diagnostic.Code), Is.EqualTo(new[] { "PLY0051", CppRunnerDiagnostics.Mismatch.Code, CppRunnerDiagnostics.Undefined.Code }));
  }

  [Test]
  public void AWrongTrap_FailsTheVector() {
    var vectors = VectorFile.Parse(Source("throws.vectors.json").Replace("\"bounds\"", "\"overflow\"", StringComparison.Ordinal), "throws.vectors.json");
    var runner = Runner(this.Workspace, _gccSanitize);
    var report = runner.RunVectors(Input("throws.cpp", "at", vectors.Signature!), vectors);

    Assert.That((report.Total, report.Passed), Is.EqualTo((2, 1)));
    Assert.That(runner.Explain(report, vectors).Select(diagnostic => diagnostic.Code), Is.EqualTo(new[] { "PLY0051", CppRunnerDiagnostics.Mismatch.Code }));
  }

  [Test]
  public void UndefinedBehaviour_FailsTheRun_WhenItIsNotAllowed() {
    var vectors = VectorFile.Load(Path.Combine(Fixtures, "rotl32.vectors.json"));
    var allowed = Runner(this.Workspace, _gccSanitize).RunVectors(Input("rotl32.cpp", "rotl32", vectors.Signature!), vectors);
    Assert.That(allowed.Verified, Is.True);

    var strict = Runner(this.Workspace, _gccSanitize with { AllowUndefinedBehaviour = false });
    var error = Assert.Throws<LanguageRunnerException>(() => strict.RunVectors(Input("rotl32.cpp", "rotl32", vectors.Signature!), vectors))!;
    var undefined = error.Diagnostics.Single(diagnostic => diagnostic.Code == CppRunnerDiagnostics.Undefined.Code);
    Assert.That(undefined.Message, Does.Contain("shift exponent 32 is too large"));
  }

  [Test]
  public void OutputOfTheFunction_IsAProtocolError() {
    var error = Assert.Throws<LanguageRunnerException>(() => this.Call("prints.cpp", "chatty", "(x: i32 in) -> i32", _gccSanitize, "01000000"))!;

    Assert.That(error.Diagnostics.Select(diagnostic => diagnostic.Code), Does.Contain(CppRunnerDiagnostics.Protocol.Code));
  }

  [Test]
  public void ADeathBeforeTheFirstCall_IsACrash() {
    var error = Assert.Throws<LanguageRunnerException>(() => this.Call("static_abort.cpp", "never", "(x: i32 in) -> i32", _gccSanitize, "01000000"))!;

    Assert.That(error.Diagnostics.Select(diagnostic => diagnostic.Code), Does.Contain(CppRunnerDiagnostics.Crashed.Code));
  }

  [Test]
  public void Execute_RunsTheUnitsOwnMain_AndTheDriverStillCallsTheExport() {
    var runner = Runner(this.Workspace, _gccSanitize);
    var signature = Signature("(x: i32 in) -> i32");
    var compiled = Built(runner, Input("main_program.cpp", "square", signature));
    var run = runner.Execute(compiled, ["a", "b"]);

    Assert.That((Encoding.UTF8.GetString(run.Stdout.Span), run.ExitCode), Is.EqualTo(("arguments: 2\n", 3)));
    Assert.That(Line(runner.ExecuteFunction(compiled.Directory, "square", signature, Images("07000000"))[0]), Is.EqualTo("31000000"));
  }

  [Test]
  public void RunTests_ReadsTheDoctestReport() {
    var report = Runner(this.Workspace, _gccSanitize).RunTests(Path.Combine(Fixtures, "doctest"));

    Assert.That((report.Total, report.Passed, report.Failed, report.Skipped), Is.EqualTo((3, 2, 1, 0)));
    Assert.That(report.Failures.Single().Name, Is.EqualTo("one is two"));
    Assert.That(report.Failures.Single().Message, Does.Contain("1 == 2"));
  }

}
