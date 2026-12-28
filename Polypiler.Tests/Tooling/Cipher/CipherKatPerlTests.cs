using System;
using System.Collections.Generic;
using System.IO;
using System.Linq;
using System.Text.Json;
using System.Text.Json.Nodes;
using NUnit.Framework;
using Polypiler.Prototype.Testing;
using Polypiler.Tests.Tooling.Corpus;
using Polypiler.Tooling.Cipher;
using Polypiler.Tooling.Toolchains;

namespace Polypiler.Tests.Tooling.Cipher;

/// <summary>
/// The Perl side of <c>polypiler-tooling cipher kat</c> (#2436) without perl: the names the driver
/// reaches methods and fields by, the vectors and the driver it writes, the reading of what it reports
/// - an outcome per line, a line cut off, perl's error when the translation does not load - and the
/// harness around it. The real perl runs in <c>Polypiler.Tests.Acceptance/Perl/CipherKatPerlTests</c>.
/// </summary>
[TestFixture]
public sealed class CipherKatPerlTests {

  private static readonly string _mini = Path.Combine(PrototypeFixture.RepositoryRoot, "tests", "fixtures", "infra", "cipher-mini");

  private string _root = "";

  [SetUp]
  public void CreateRoot() => this._root = Scratch.Create("polypiler-cipher-kat-perl-");

  [TearDown]
  public void DeleteRoot() => Scratch.Delete(this._root);

  // --- the names ---------------------------------------------------------------------------------

  [TestCase("Feed", "feed")]
  [TestCase("setKey", "set_key")]
  [TestCase("CreateInstance", "create_instance")]
  [TestCase("set_IV", "set_iv")]
  [TestCase("_rewind", "_rewind")]
  [TestCase("_reset", "_reset_")]
  [TestCase("__", "_member")]
  [TestCase("", "member")]
  [TestCase("print", "print_")]
  [TestCase("2fish", "n_2fish")]
  public void Method_IsTheBackendsNameOfAMethod(string name, string perl) => Assert.That(KatPerl.Method(name), Is.EqualTo(perl));

  [TestCase("key", "key")]
  [TestCase("keySize", "key_size")]
  [TestCase("_rounds_", "rounds")]
  [TestCase("a", "a")]
  [TestCase("$", "$")]
  public void Key_IsTheHashKeyOfAField(string name, string key) => Assert.That(KatPerl.Key(name), Is.EqualTo(key));

  [Test]
  public void Names_OfNothing_AreRefused() {
    Assert.That(() => KatPerl.Method(null!), Throws.ArgumentNullException);
    Assert.That(() => KatPerl.Key(null!), Throws.ArgumentNullException);
    Assert.That(() => KatPerl.ReadResults(null!), Throws.ArgumentNullException);
    Assert.That(() => KatPerl.FirstError(null!), Throws.ArgumentNullException);
  }

  // --- what is written ---------------------------------------------------------------------------

  [Test]
  public void Write_PutsTheDriverAndEveryCheckableVectorBesideTheTranslation() {
    var checkable = KatFile.Load(Path.Combine(_mini, "goldens"), "checksum/xorsum.js").Vectors.Where(entry => entry.Vector.Unchecked is null).ToList();
    var ids = KatPerl.Write(this._root, checkable);
    Assert.That(ids, Is.EqualTo(new[] { "XorSum-0 #1", "XorSum-0 #2", "XorSum-7 #1" }));
    Assert.That(File.ReadAllText(Path.Combine(this._root, KatPerl.Driver)), Does.Contain("sub registered").And.Contain("results.jsonl"));
    using var document = JsonDocument.Parse(File.ReadAllText(Path.Combine(this._root, "kats.json")));
    var second = document.RootElement[1];
    Assert.That((second.GetProperty("algorithm").GetString(), second.GetProperty("answer").GetString(), second.GetProperty("inverse").GetProperty("v").GetBoolean()), Is.EqualTo(("XorSum-0", "ef", false)));
    var step = second.GetProperty("steps")[0];
    Assert.That((step.GetProperty("call").GetBoolean(), step.GetProperty("method").GetString(), step.GetProperty("setter").GetString(), step.GetProperty("key").GetString()),
      Is.EqualTo((true, "set_key", "set_set_key", "set_key")));
    var value = step.GetProperty("values")[0];
    Assert.That((value.GetProperty("t").GetString(), value.GetProperty("v").GetInt32()), Is.EqualTo(("number", 16)));
    var input = document.RootElement[0].GetProperty("input");
    Assert.That((input.GetProperty("t").GetString(), input.GetProperty("v").GetString()), Is.EqualTo(("bytes", "010203")));
  }

  [Test]
  public void Write_OfNoVector_WritesAnEmptyList() {
    Assert.That(KatPerl.Write(this._root, []), Is.Empty);
    Assert.That(File.ReadAllText(Path.Combine(this._root, "kats.json")).Trim(), Is.EqualTo("[]"));
  }

  [Test]
  public void Named_GivesTheStepsOfAnInstanceTheirPerlNames() {
    var aes = """{"t":"instance","algorithm":"AES","inverse":false,"steps":[{"set":"keySize","value":{"t":"int","v":16}},{"call":"setKey","args":[{"t":"bytes","v":"00"}]}]}""";
    var named = KatPerl.Named(JsonNode.Parse(aes))!;
    var steps = named["steps"]!.AsArray();
    Assert.That(steps[0]!.ToJsonString(), Is.EqualTo("""{"call":false,"method":"key_size","setter":"set_key_size","key":"key_size","values":[{"t":"int","v":16}]}"""));
    Assert.That(steps[1]!.ToJsonString(), Is.EqualTo("""{"call":true,"method":"set_key","setter":"set_set_key","key":"set_key","values":[{"t":"bytes","v":"00"}]}"""));

    // An instance in a list, and one inside the steps of another.
    var listed = KatPerl.Named(JsonNode.Parse("""{"t":"list","v":[""" + aes + "]}"))!;
    Assert.That(listed["v"]![0]!["steps"]![0]!["method"]!.GetValue<string>(), Is.EqualTo("key_size"));
    var nested = KatPerl.Named(JsonNode.Parse("""{"t":"instance","algorithm":"CBC","steps":[{"set":"cipher","value":""" + aes + "}]}"))!;
    Assert.That(nested["steps"]![0]!["values"]![0]!["steps"]![1]!["method"]!.GetValue<string>(), Is.EqualTo("set_key"));

    // An instance with no steps, a value of another kind and no object at all stay as they are.
    Assert.That(KatPerl.Named(JsonNode.Parse("""{"t":"instance","algorithm":"AES","steps":[]}"""))!["steps"]!.AsArray(), Is.Empty);
    Assert.That(KatPerl.Named(JsonNode.Parse("""{"t":"instance","algorithm":"AES"}"""))!.ToJsonString(), Is.EqualTo("""{"t":"instance","algorithm":"AES"}"""));
    Assert.That(KatPerl.Named(JsonNode.Parse("""{"t":"bytes","v":"00ff"}"""))!.ToJsonString(), Is.EqualTo("""{"t":"bytes","v":"00ff"}"""));
    Assert.That(KatPerl.Named(JsonNode.Parse("[1]"))!.ToJsonString(), Is.EqualTo("[1]"));
    Assert.That(KatPerl.Named(null), Is.Null);
  }

  // --- what is read ------------------------------------------------------------------------------

  [Test]
  public void Results_AreReadByPosition_AndALineThatIsNoOutcomeIsLeftOut() {
    var text = string.Join("\r\n",
      """{"index":0,"passed":true,"message":""}""",
      """{"index":2,"passed":false,"message":"first differing byte at 0"}""",
      """{"index":3,"passed":false}""",
      """{"index":"4","passed":true}""",
      """{"index":5,"passed":"yes"}""",
      """{"index":6}""",
      """{"passed":true}""",
      """{"index":7.5,"passed":true}""",
      "[1]",
      """{"index":8,"passed":tr""");
    Assert.That(KatPerl.ReadResults(text), Is.EqualTo(new Dictionary<int, (bool, string)> {
      [0] = (true, ""),
      [2] = (false, "first differing byte at 0"),
      [3] = (false, "")
    }));
    Assert.That(KatPerl.ReadResults(""), Is.Empty);
  }

  [TestCase("syntax error at /w/src/lib/Adler.pm line 400, near \"; die\"\nlib/Adler.pm had compilation errors.\nCompilation failed in require at /w/kat.pl line 38.\n", "syntax error at Adler.pm line 400, near \"; die\"")]
  [TestCase("InvalidCast: cannot cast to TestCase\nCompilation failed in require at kat.pl line 38.\n", "InvalidCast: cannot cast to TestCase")]
  [TestCase("Compilation failed in require at /w/kat.pl line 38.\nBEGIN failed--compilation aborted at /w/kat.pl line 2.\n", "Compilation failed in require at kat.pl line 38.")]
  [TestCase("Can't locate Foo.pm in @INC (you may need to install the Foo module) (@INC entries checked: /a /b) at /w/kat.pl line 38.\r\n", "Can't locate Foo.pm in @INC (you may need to install the Foo module) (@INC entries checked: /a /b) at kat.pl line 38.")]
  [TestCase("the line of an error at its end\n", "the line of an error at its end")]
  [TestCase("\n  \n", "no output")]
  [TestCase("", "no output")]
  public void FirstError_IsPerlsFirstLine_WithoutTheFoldersOfTheFile(string text, string error) => Assert.That(KatPerl.FirstError(text), Is.EqualTo(error));

  // --- the harness -------------------------------------------------------------------------------

  /// <summary>Stands in for polypiler, which writes nothing, and perl, which writes the results it is told.</summary>
  private sealed class FakePerl(string? results, ProcessResult? run = null) : IProcessRunner {

    public List<IReadOnlyList<string>> Calls { get; } = [];

    public ProcessResult Run(IReadOnlyList<string> argv, TimeSpan timeout) {
      this.Calls.Add(argv);
      if (argv.Contains("translate"))
        return new(0, "", "", false);

      if (results is not null)
        File.WriteAllText(Path.Combine(Path.GetDirectoryName(argv[1])!, KatPerl.Results), results);
      return run ?? new(0, "", "", false);
    }

    public (TimeSpan Cpu, TimeSpan Wall)? Limits { get; private set; }

    public ProcessResult Run(IReadOnlyList<string> argv, TimeSpan cpuBudget, TimeSpan wallCeiling) {
      this.Limits = (cpuBudget, wallCeiling);
      return this.Run(argv, wallCeiling);
    }

  }

  private KatTargetResult Check(FakePerl runner)
    => new KatHarness(runner, ["polypiler"], _mini, Path.Combine(_mini, "goldens"), Path.Combine(this._root, "work")).Check("checksum/xorsum.js", [KatTarget.Perl]).Targets[0];

  [Test]
  public void Harness_TranslatesIntoSrc_RunsTheDriver_AndCountsEveryVector() {
    var runner = new FakePerl("""
      {"index":0,"passed":true,"message":""}
      {"index":1,"passed":false,"message":"the translation threw User: boom"}

      """);
    var result = this.Check(runner);
    var folder = Path.Combine(this._root, "work", "checksum", "xorsum", "perl");
    Assert.That(runner.Calls[0].Skip(5), Is.EqualTo(new[] { "--to", "perl", "--output", Path.Combine(folder, KatPerl.Sources) }));
    Assert.That(runner.Calls[1], Is.EqualTo(new[] { KatPerl.Executable, Path.Combine(folder, KatPerl.Driver) }));
    Assert.That((result.Stage, result.Reason, result.Passed, result.AllPassed), Is.EqualTo((KatStage.Ran, (string?)null, 1, false)));
    Assert.That(result.Failures, Is.EqualTo(new[] { "XorSum-0 #2: the translation threw User: boom", "XorSum-7 #1: did not run" }));
  }

  [Test]
  public void Harness_AfterATimeout_KeepsTheVectorsDoneBeforeIt() {
    var result = this.Check(new FakePerl("""{"index":0,"passed":true,"message":""}""" + "\n", new(-1, "", "", true)));
    Assert.That((result.Stage, result.Passed), Is.EqualTo((KatStage.Ran, 1)));
    Assert.That(result.Failures, Is.EqualTo(new[] { "XorSum-0 #2: did not run: the tests timed out", "XorSum-7 #1: did not run: the tests timed out" }));
  }

  [Test]
  public void Harness_OfATranslationThatDoesNotLoad_NamesPerlsError_OrTheTimeout() {
    var failed = this.Check(new FakePerl(null, new(255, "", "Undefined subroutine &Xorsum::f called at /w/src/lib/Xorsum.pm line 9.\nCompilation failed in require at /w/kat.pl line 38.\n", false)));
    Assert.That((failed.Stage, failed.Reason, failed.AllPassed), Is.EqualTo((KatStage.BuildFailed, (string?)"Undefined subroutine &Xorsum::f called at Xorsum.pm line 9.", false)));
    var late = this.Check(new FakePerl("", new(-1, "", "", true)));
    Assert.That((late.Stage, late.Reason), Is.EqualTo((KatStage.BuildFailed, (string?)"the tests timed out")));
  }

  /// <summary>
  /// #3786: the driver runs under the processor budget of 15 minutes with a wall ceiling of four times that, and a run killed at
  /// either limit names it - the CPU time used up, or the ceiling of a run that hung.
  /// </summary>
  [TestCase(ProcessLimit.Cpu, "did not run: the tests used their 15 min of CPU time")]
  [TestCase(ProcessLimit.Wall, "did not run: the tests outlived their 60 min wall-clock ceiling (hang guard)")]
  public void Harness_RunsUnderAProcessorBudget_AndNamesTheLimitThatFired(ProcessLimit limit, string failure) {
    var runner = new FakePerl("""{"index":0,"passed":true,"message":""}""" + "\n", new(-1, "", "", true, limit));
    var result = this.Check(runner);
    Assert.That(runner.Limits, Is.EqualTo(((TimeSpan Cpu, TimeSpan Wall)?)(TimeSpan.FromMinutes(15), TimeSpan.FromMinutes(60))));
    Assert.That((KatHarness.TestTimeout, KatHarness.TestWallCeiling), Is.EqualTo((TimeSpan.FromMinutes(15), TimeSpan.FromMinutes(60))));
    Assert.That(result.Failures, Is.EqualTo(new[] { "XorSum-0 #2: " + failure, "XorSum-7 #1: " + failure }));
  }

  /// <summary>Error path: the text of a killed run refuses a missing run; the build and the tests name themselves as such.</summary>
  [Test]
  public void TimedOut_RefusesNull_AndNamesWhatRan() {
    Assert.That(() => KatHarness.TimedOut(null!), Throws.ArgumentNullException);
    Assert.That(KatHarness.TimedOut(new(-1, "", "", true, ProcessLimit.Cpu), "the build and the tests"), Is.EqualTo("the build and the tests used their 15 min of CPU time"));
  }

  [Test]
  public void Target_IsKnownByName_AndTranslatesWithTheDefaultProfile() {
    Assert.That(KatTarget.Known["perl"], Is.SameAs(KatTarget.Perl));
    Assert.That((KatTarget.Perl.Language, KatTarget.Perl.Profile), Is.EqualTo(("perl", (string?)null)));
  }

}
