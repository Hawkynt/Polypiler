using System;
using System.Collections.Generic;
using System.IO;
using System.Linq;
using System.Text;
using System.Text.Json;
using System.Threading;
using System.Threading.Tasks;
using NUnit.Framework;
using Polypiler.Core;
using Polypiler.Core.Verification.Runners;
using Polypiler.Core.Verification.Running;
using Polypiler.Prototype.Testing;
using Polypiler.Tests.Tooling.Corpus;
using Polypiler.Tooling.Cipher;
using Polypiler.Tooling.Commands;
using Polypiler.Tooling.Toolchains;

namespace Polypiler.Tests.Tooling.Cipher;

/// <summary>
/// The PowerBASIC side of <c>polypiler-tooling cipher kat</c> (#2821) without PB-Compiler and DOSBox-X:
/// the driver that spells every vector out as JavaScript - each kind of recorded value, the steps, the
/// lines it prints -, the program around the translation, the reading of its lines, and the harness
/// against a scripted emulator: a build <c>pbc</c> rejects, one that times out, a run that ends early, one
/// that prints nothing. The real toolchains run in <c>Polypiler.Tests.Acceptance/PowerBasic/CipherKatPowerBasicTests</c>.
/// </summary>
[TestFixture]
public sealed class CipherKatPowerBasicTests {

  private static readonly string _mini = Path.Combine(PrototypeFixture.RepositoryRoot, "tests", "fixtures", "infra", "cipher-mini");

  private string _root = "";

  [SetUp]
  public void CreateRoot() => this._root = Scratch.Create("polypiler-cipher-kat-pb-");

  [TearDown]
  public void DeleteRoot() => Scratch.Delete(this._root);

  private static KatValue Recorded(string json) {
    using var document = JsonDocument.Parse(json);
    return KatValue.Of(document.RootElement);
  }

  // --- the values ------------------------------------------------------------------------------

  /// <summary>Test design 1: one case per kind of recorded value; a scalar stays inline.</summary>
  [TestCase("""{"t":"null"}""", "null")]
  [TestCase("""{"t":"undefined"}""", "undefined")]
  [TestCase("""{"t":"bool","v":true}""", "true")]
  [TestCase("""{"t":"bool","v":false}""", "false")]
  [TestCase("""{"t":"number","v":1.5}""", "1.5")]
  [TestCase("""{"t":"number","v":-0}""", "-0")]
  [TestCase("""{"t":"number","v":"NaN"}""", "NaN")]
  [TestCase("""{"t":"number","v":"-Infinity"}""", "-Infinity")]
  [TestCase("""{"t":"bigint","v":"18446744073709551615"}""", "18446744073709551615n")]
  [TestCase("""{"t":"string","v":"a \"key\""}""", "\"a \\u0022key\\u0022\"")]
  public void Scalar_IsItsLiteral(string json, string literal) {
    var lines = new List<string>();
    Assert.That((KatPowerBasic.Value(Recorded(json), lines), lines.Count), Is.EqualTo((literal, 0)));
  }

  /// <summary>Test design 1 and 3: every value that is no scalar is a constant of its own, the empty one included.</summary>
  [TestCase("""{"t":"bytes","v":"00ff10"}""", "const v0 = [0x00, 0xff, 0x10];")]
  [TestCase("""{"t":"bytes","v":""}""", "const v0 = [];")]
  [TestCase("""{"t":"bytes","v":"01","typed":"Uint8Array"}""", "const v0 = new Uint8Array([0x01]);")]
  [TestCase("""{"t":"typed","kind":"Uint32Array","v":[1,4294967295]}""", "const v0 = new Uint32Array([1, 4294967295]);")]
  [TestCase("""{"t":"typed","kind":"BigUint64Array","v":["18446744073709551615"]}""", "const v0 = new BigUint64Array([18446744073709551615n]);")]
  public void Sequence_IsAConstant(string json, string line) {
    var lines = new List<string>();
    Assert.That((KatPowerBasic.Value(Recorded(json), lines), lines.Single()), Is.EqualTo(("v0", line)));
  }

  [Test]
  public void Array_HoldsItsItems_ThoseThatAreNoScalarAsConstantsBeforeIt() {
    var lines = new List<string>();
    var value = KatPowerBasic.Value(Recorded("""{"t":"array","v":[{"t":"number","v":1},{"t":"bytes","v":"02"}]}"""), lines);
    Assert.That((value, lines), Is.EqualTo(("v1", new List<string> { "const v0 = [0x02];", "const v1 = [1, v0];" })));
  }

  /// <summary>Test design 1: an instance - the block cipher of a mode - is made, set and called as its steps say.</summary>
  [Test]
  public void Instance_IsFoundMadeAndConfigured() {
    var lines = new List<string>();
    var value = KatPowerBasic.Value(Recorded("""
      {"t":"instance","file":"block/aes.js","algorithm":"AES","inverse":true,"steps":[
        {"set":"key","value":{"t":"bytes","v":"0001"}},
        {"call":"reset","args":[{"t":"number","v":3},{"t":"string","v":"x"}]}
      ]}
      """), lines);
    Assert.That((value, lines), Is.EqualTo(("v1", new List<string> {
      "const v0 = AlgorithmFramework.Find(\"AES\");",
      "const v1 = v0.CreateInstance(true);",
      "const v2 = [0x00, 0x01];",
      "v1.key = v2;",
      "v1.reset(3, \"x\");"
    })));
  }

  /// <summary>Test design 2: an object and a function have no form outside node.</summary>
  [TestCase("""{"t":"object","v":"Map"}""", "object")]
  [TestCase("""{"t":"function","v":"f"}""", "function")]
  public void ValueWithoutAForm_IsRefused(string json, string kind)
    => Assert.That(() => KatPowerBasic.Value(Recorded(json), []), Throws.InstanceOf<FormatException>().With.Message.Contains($"'{kind}'"));

  // --- the driver ------------------------------------------------------------------------------

  [Test]
  public void Driver_RequiresTheFramework_AndTheFiles_AndRunsEveryVectorInOrder() {
    var golden = KatFile.Load(Path.Combine(_mini, "goldens"), "checksum/xorsum.js");
    var checkable = golden.Vectors.ToList();
    var corpus = Path.Combine(this._root, "corpus");
    var entry = KatPowerBasic.Write(Path.Combine(this._root, "work"), corpus, ["checksum/xorsum.js", "block/other.js"], checkable);
    Assert.That(entry, Is.EqualTo(Path.Combine(this._root, "work", "entry", KatPowerBasic.Driver)));
    var text = File.ReadAllText(entry);
    Assert.That(text, Does.StartWith("const AlgorithmFramework = require(\"../../corpus/AlgorithmFramework.js\");\nrequire(\"../../corpus/algorithms/checksum/xorsum.js\");\nrequire(\"../../corpus/algorithms/block/other.js\");\n"));
    Assert.That(text, Does.Contain("""
      function katVector1() {
        const v0 = AlgorithmFramework.Find("XorSum-0");
        const v1 = v0.CreateInstance(false);
        v1.setKey(16);
        const v2 = [0xff];
        const v3 = [0xef];
        v1.Feed(v2);
        const actual = v1.Result();
        return katSame(actual, v3);
      }
      """.ReplaceLineEndings("\n")));
    Assert.That(text, Does.Contain("function katCheck2() {\n  try {\n    console.log(\"KAT 2 \" + (katVector2() ? \"pass\" : \"fail\"));\n  } catch (e) {\n    console.log(\"KAT 2 error \" + e.message);\n  }\n}\n"));
    Assert.That(text, Does.Contain("function katRun() {\n  katCheck0();\n  katCheck1();\n  katCheck2();\n}\n"));
    Assert.That(text, Does.EndWith("module.exports = { katRun };\n").And.Not.Contain("katVector3"));
  }

  [Test]
  public void Driver_OfNoVector_OnlyExportsTheRun()
    => Assert.That(KatPowerBasic.Script([]), Does.Contain("function katRun() {\n}\n").And.Not.Contain("katVector"));

  // --- the program and its lines ---------------------------------------------------------------

  [Test]
  public void Source_IsAnExe_CallingTheRunByItsDeclaredName_WithCrLf() {
    var source = KatPowerBasic.Source(["DECLARE SUB katRun(BYVAL a AS LONG)\r\n", "DECLARE SUB other()\n  declare sub KATRUN ()\nSUB KATRUN()\nEND SUB\n\n"]);
    Assert.That(source, Is.EqualTo("$COMPILE EXE\r\nDECLARE SUB katRun(BYVAL a AS LONG)\r\n\r\nDECLARE SUB other()\r\n  declare sub KATRUN ()\r\nSUB KATRUN()\r\nEND SUB\r\n\r\nCALL KATRUN\r\nEND\r\n"));
  }

  [TestCase("DECLARE SUB katRun(BYVAL a AS LONG)\n")]
  [TestCase("DECLARE FUNCTION katRun%()\n")]
  [TestCase("")]
  public void Source_WithoutTheRun_IsNone(string module) => Assert.That(KatPowerBasic.Source([module]), Is.Null);

  [Test]
  public void Results_AreReadByIndex_AndEverythingElseIsLeftOut() {
    var outcomes = KatPowerBasic.ReadResults("KAT 0 pass\r\nKAT 1 fail\nKAT 2 error boom \nKAT 3 error \nKAT 4 skip\n KAT 5 pass\nKAT x pass\nError 9\nKAT 1234567890 pass\n");
    Assert.That(outcomes, Is.EqualTo(new Dictionary<int, (bool, string)> {
      [0] = (true, ""),
      [1] = (false, "the result differs from the answer"),
      [2] = (false, "threw: boom"),
      [3] = (false, "threw: ")
    }));
    Assert.That(() => KatPowerBasic.ReadResults(null!), Throws.ArgumentNullException);
  }

  [TestCase("KAT 0 pass\r\n\r\n  Error 9 in KATRUN  \r\nmore\r\n", "Error 9 in KATRUN")]
  [TestCase("KAT 0 pass\n", null)]
  [TestCase("", null)]
  public void Other_IsTheFirstLineThatIsNoOutcome(string output, string? line) => Assert.That(KatPowerBasic.Other(output), Is.EqualTo(line));

  // --- the harness -----------------------------------------------------------------------------

  /// <summary>Polypiler that writes a program declaring the run, or what it is told to, into the folder of the translation.</summary>
  private sealed class FakePolypiler(string? module = "DECLARE SUB katRun()\nSUB katRun()\nEND SUB\n") : IProcessRunner {

    public List<IReadOnlyList<string>> Calls { get; } = [];

    public ProcessResult Run(IReadOnlyList<string> argv, TimeSpan timeout) {
      this.Calls.Add(argv);
      if (module is not null) {
        var output = argv[argv.ToList().IndexOf("--output") + 1];
        Directory.CreateDirectory(output);
        File.WriteAllText(Path.Combine(output, "KATRUN.BAS"), module);
      }

      return new(0, "", "", false);
    }

  }

  /// <summary>The emulator's plans: the build's result, then the run's.</summary>
  internal sealed class Scripted(params RunResult[] results) : ICrossLanguageRunner {

    public List<RunPlan> Plans { get; } = [];

    public Task<RunResult> RunAsync(RunPlan plan, CancellationToken cancellationToken = default) {
      this.Plans.Add(plan);
      return Task.FromResult(results[Math.Min(this.Plans.Count - 1, results.Length - 1)]);
    }

  }

  private static RunResult Result(RunOutcome outcome, IReadOnlyDictionary<string, string>? collected = null, params Diagnostic[] diagnostics)
    => new(outcome, 0, ReadOnlyMemory<byte>.Empty, ReadOnlyMemory<byte>.Empty, TimeSpan.Zero, TimeSpan.Zero, 0, IsolationLevel.Limited, diagnostics) {
      Collected = (collected ?? new Dictionary<string, string>()).ToDictionary(pair => pair.Key, pair => (ReadOnlyMemory<byte>)Encoding.Latin1.GetBytes(pair.Value), StringComparer.Ordinal)
    };

  internal static RunResult Built => Result(RunOutcome.Completed, new Dictionary<string, string> { ["KAT.EXE"] = "MZ" });

  internal static RunResult Printed(string output)
    => Result(RunOutcome.Completed, new Dictionary<string, string> { [PowerBasicRunner.Output] = output, [PowerBasicRunner.ExitFile] = "0\r\n" });

  private KatTargetResult Check(IProcessRunner polypiler, Scripted? emulator)
    => new KatHarness(polypiler, ["polypiler"], _mini, Path.Combine(_mini, "goldens"), Path.Combine(this._root, "work")) {
      Emulation = emulator is null ? null : () => emulator
    }.Check("checksum/xorsum.js", [KatTarget.PowerBasic]).Targets[0];

  /// <summary>Test design 1 and 3: one build, one emulator run for every vector, the vectors after a run-time error not run.</summary>
  [Test]
  public void Harness_TranslatesTheDriver_BuildsOptimized_RunsOnce_AndCountsEveryVector() {
    var polypiler = new FakePolypiler();
    var emulator = new Scripted(Built, Printed("KAT 0 pass\r\nKAT 1 error boom\r\nError 9 in KATRUN\r\n"));
    var result = this.Check(polypiler, emulator);
    var folder = Path.Combine(this._root, "work", "checksum", "xorsum", "powerbasic");
    Assert.That(polypiler.Calls.Single().Skip(1).Take(6), Is.EqualTo(new[] { "translate", Path.Combine(folder, "entry", KatPowerBasic.Driver), "--from", "javascript", "--to", "powerbasic" }));
    Assert.That(emulator.Plans, Has.Count.EqualTo(2));
    Assert.That(emulator.Plans[0].Execute.Arguments, Is.EqualTo(new[] { "--dialect", "pb35", "--optimize", "KAT.BAS", "-O", "KAT.EXE" }));
    Assert.That(Encoding.Latin1.GetString(emulator.Plans[0].Files["KAT.BAS"].Span), Does.EndWith("\r\nCALL katRun\r\nEND\r\n"));
    Assert.That(emulator.Plans[0].Limits.WallTime, Is.EqualTo(KatHarness.EmulationTimeout));
    Assert.That((result.Stage, result.Reason, result.Passed), Is.EqualTo((KatStage.Ran, (string?)null, 1)));
    Assert.That(result.Failures, Is.EqualTo(new[] { "XorSum-0 #2: threw: boom", "XorSum-7 #1: did not run: Error 9 in KATRUN" }));
  }

  [Test]
  public void Harness_WithoutAnEmulator_OnlyTranslates() {
    var result = this.Check(new FakePolypiler(), null);
    Assert.That((result.Stage, result.Reason), Is.EqualTo((KatStage.Translated, (string?)"no emulator to run the program in")));
  }

  /// <summary>Test design 2: a translation without the run, or without any file, does not build.</summary>
  [TestCase("DECLARE SUB other()\n")]
  [TestCase(null)]
  public void Harness_OfATranslationWithoutTheRun_DoesNotBuild(string? module) {
    var emulator = new Scripted(Built);
    var result = this.Check(new FakePolypiler(module), emulator);
    Assert.That((result.Stage, result.Reason, emulator.Plans.Count), Is.EqualTo((KatStage.BuildFailed, (string?)"the translation declares no SUB katRun", 0)));
  }

  /// <summary>Test design 2: pbc's first error, or how the build ended when nothing says more.</summary>
  [Test]
  public void Harness_OfABuildThatFails_NamesPbcsFirstError_OrHowItEnded() {
    var rejected = Result(RunOutcome.BuildFailed, null, Diagnostic.Create(RunnerDiagnostics.BuildFailed, null, "pb-compiler", 1) with { Cause = "error: KAT.BAS(3,1): unexpected END SUB\nerror: KAT.BAS(9,1): another\n" });
    var failed = this.Check(new FakePolypiler(), new Scripted(rejected));
    Assert.That((failed.Stage, failed.Reason), Is.EqualTo((KatStage.BuildFailed, (string?)"PB-Compiler rejected the input: KAT.BAS(3,1): unexpected END SUB")));
    var late = this.Check(new FakePolypiler(), new Scripted(Result(RunOutcome.TimedOut)));
    Assert.That((late.Stage, late.Reason), Is.EqualTo((KatStage.BuildFailed, (string?)"TimedOut")));
  }

  /// <summary>Test design 2: a run that prints no outcome names its first line, how it ended, or that it ended.</summary>
  [Test]
  public void Harness_OfARunWithoutAnOutcome_NamesWhatEndedIt() {
    var crashed = this.Check(new FakePolypiler(), new Scripted(Built, Printed("RUNTIME ERROR\r\n")));
    Assert.That((crashed.Stage, crashed.Reason), Is.EqualTo((KatStage.BuildFailed, (string?)"no outcome: RUNTIME ERROR")));
    var silent = this.Check(new FakePolypiler(), new Scripted(Built, Printed("")));
    Assert.That((silent.Stage, silent.Reason), Is.EqualTo((KatStage.BuildFailed, (string?)"no outcome: the program ended")));
    var late = this.Check(new FakePolypiler(), new Scripted(Built, Result(RunOutcome.TimedOut)));
    Assert.That((late.Stage, late.Reason), Is.EqualTo((KatStage.BuildFailed, (string?)"no outcome: the program ended with TimedOut")));
  }

  [Test]
  public void Emulator_OfARoot_RunsThePlansOfItsToolchains()
    => Assert.That(CipherCommand.Emulator(PrototypeFixture.RepositoryRoot), Is.InstanceOf<CrossLanguageRunner>());

}
