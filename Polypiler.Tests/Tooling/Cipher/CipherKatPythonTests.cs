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
/// The Python side of <c>polypiler-tooling cipher kat</c> (#2433) without a toolchain: the names the
/// driver calls, the driver and the vectors written beside a translation, the outcomes it writes, the
/// error of a translation that does not load, and the harness with a runner that stands in for
/// polypiler and CPython - every vector passing, failing, not run, a timeout before and after the first
/// outcome. The real CPython runs in <c>Polypiler.Tests.Acceptance/Python/CipherKatPythonTests</c>.
/// </summary>
[TestFixture]
public sealed class CipherKatPythonTests {

  private static readonly string _mini = Path.Combine(PrototypeFixture.RepositoryRoot, "tests", "fixtures", "infra", "cipher-mini");

  private string _root = "";

  [SetUp]
  public void CreateRoot() => this._root = Scratch.Create("polypiler-cipher-kat-python-");

  [TearDown]
  public void DeleteRoot() => Scratch.Delete(this._root);

  private static IReadOnlyList<(KatAlgorithm Algorithm, KatVector Vector)> Checkable(string goldens)
    => [.. KatFile.Load(Path.Combine(_mini, goldens), "checksum/xorsum.js").Vectors.Where(entry => entry.Vector.Unchecked is null)];

  [TestCase("setKey", "set_key")]
  [TestCase("Feed", "feed")]
  [TestCase("CreateInstance", "create_instance")]
  [TestCase("key", "key")]
  [TestCase("_key", "_key")]
  [TestCase("__proto__", "proto")]
  [TestCase("__x", "_x")]
  [TestCase("IV", "iv")]
  [TestCase("class", "class_")]
  [TestCase("3way", "n_3way")]
  [TestCase("___", "_member")]
  [TestCase("Member", "member")]
  [TestCase("len", "len")]
  public void Member_IsTheNameTheBackendGivesAPublicMember(string name, string python)
    => Assert.That(KatPython.Member(name), Is.EqualTo(python));

  [Test]
  public void Write_PutsTheDriverAndTheVectorsWithPythonNamesBesideTheTranslation() {
    var ids = KatPython.Write(this._root, Checkable("goldens"));
    Assert.That(ids, Is.EqualTo(new[] { "XorSum-0 #1", "XorSum-0 #2", "XorSum-7 #1" }));
    Assert.That(File.ReadAllText(Path.Combine(this._root, KatPython.Driver)), Is.EqualTo(KatHarness.Template("kat.py.txt")).And.Contain("SOURCES = os.path.join(HERE, \"src\")"));
    using var document = JsonDocument.Parse(File.ReadAllText(Path.Combine(this._root, "kats.json")));
    var second = document.RootElement[1];
    Assert.That(second.GetProperty("steps")[0].GetProperty("name").GetString(), Is.EqualTo("set_key"));
    Assert.That(second.GetProperty("steps")[0].GetProperty("call").GetBoolean(), Is.True);
    Assert.That(Compact(second.GetProperty("steps")[0].GetProperty("values")[0]), Is.EqualTo("""{"t":"number","v":16}"""));
    Assert.That((second.GetProperty("algorithm").GetString(), second.GetProperty("answer").GetString(), Compact(second.GetProperty("inverse"))),
      Is.EqualTo(("XorSum-0", "ef", """{"t":"bool","v":false}""")));
    Assert.That(Compact(document.RootElement[2].GetProperty("input")), Is.EqualTo("""{"t":"bytes","v":"010203"}"""));
  }

  private static string Compact(JsonElement element) => JsonSerializer.Serialize(element);

  /// <summary>#2556: the steps of an instance a vector is given - the block cipher of a mode - name the members of the translation, in nested values too.</summary>
  [Test]
  public void Named_GivesTheStepsOfAnInstanceTheirPythonNames_InNestedValuesToo() {
    var node = JsonNode.Parse("""
      {"t":"array","v":[{"t":"instance","algorithm":"AES","inverse":false,"steps":[{"set":"keySize","value":{"t":"number","v":16}},{"call":"setKey","args":[{"t":"instance","algorithm":"X","steps":[{"call":"init","args":[]}]}]},{"other":"keepMe"}]}]}
      """);
    Assert.That(KatPython.Named(node)!.ToJsonString(),
      Is.EqualTo("""{"t":"array","v":[{"t":"instance","algorithm":"AES","inverse":false,"steps":[{"set":"key_size","value":{"t":"number","v":16}},{"call":"set_key","args":[{"t":"instance","algorithm":"X","steps":[{"call":"init","args":[]}]}]},{"other":"keepMe"}]}]}"""));
    // A value of another kind, an instance without steps and nothing at all stay as they are.
    Assert.That(KatPython.Named(JsonNode.Parse("""{"t":"bytes","v":"00","steps":[{"set":"keySize"}]}"""))!.ToJsonString(), Is.EqualTo("""{"t":"bytes","v":"00","steps":[{"set":"keySize"}]}"""));
    Assert.That(KatPython.Named(JsonNode.Parse("""{"t":"instance","algorithm":"X"}"""))!.ToJsonString(), Is.EqualTo("""{"t":"instance","algorithm":"X"}"""));
    Assert.That(KatPython.Named(JsonNode.Parse("""{"t":"instance","steps":[{"set":3}]}"""))!.ToJsonString(), Is.EqualTo("""{"t":"instance","steps":[{"set":3}]}"""));
    Assert.That(KatPython.Named(JsonNode.Parse("""{"t":5,"steps":[{"set":"keySize"}]}"""))!.ToJsonString(), Is.EqualTo("""{"t":5,"steps":[{"set":"keySize"}]}"""));
    Assert.That(KatPython.Named(null), Is.Null);
  }

  [Test]
  public void Write_OfNoVector_WritesAnEmptyList() {
    Assert.That(KatPython.Write(this._root, []), Is.Empty);
    Assert.That(File.ReadAllText(Path.Combine(this._root, "kats.json")).Trim(), Is.EqualTo("[]"));
  }

  [Test]
  public void ReadResults_TakesEveryOutcome_AndLeavesOutWhatIsNone() {
    var outcomes = KatPython.ReadResults("""
      {"index": 0, "passed": true, "message": ""}
      {"index": 1, "passed": false, "message": "first differing byte at 0"}
      {"index": 2, "passed": false}
      [1, 2]
      {"index": "3", "passed": true}
      {"index": 4, "passed": "yes"}
      {"index": 5}
      {"passed": true}
      {"index": 6, "passed": false, "message": null}
      {"index": 1.5, "passed": true}
      {"index": 8, "passed": true, "message": 3}
      {"index": 7, "pass
      """);
    Assert.That(outcomes.OrderBy(pair => pair.Key).Select(pair => (pair.Key, pair.Value.Passed, pair.Value.Message)),
      Is.EqualTo(new[] { (0, true, ""), (1, false, "first differing byte at 0"), (2, false, ""), (6, false, ""), (8, true, "") }));
    Assert.That(KatPython.ReadResults(""), Is.Empty);
  }

  [Test]
  public void FirstError_IsTheLastLineOfTheTraceback() {
    const string text = """
      Traceback (most recent call last):
        File "/w/kat.py", line 200, in <module>
          main()
        File "/w/src/a.py", line 3, in <module>
          x = missing
      NameError: name 'missing' is not defined
      """;
    Assert.That(KatPython.FirstError(text), Is.EqualTo("NameError: name 'missing' is not defined"));
  }

  [Test]
  public void FirstError_OfASyntaxError_NamesTheFileAndLine() {
    const string text = """
      Traceback (most recent call last):
        File "/w/kat.py", line 200, in <module>
          main()
        File "/w/src/a.py", line 12
          def f(:
                ^
      SyntaxError: invalid syntax
      """;
    Assert.That(KatPython.FirstError(text), Is.EqualTo("SyntaxError: invalid syntax (a.py:12)"));
    Assert.That(KatPython.FirstError("Traceback (most recent call last):\n  File \"/w/src/b.py\"\nSyntaxError: bad"), Is.EqualTo("SyntaxError: bad (b.py)"));
    Assert.That(KatPython.FirstError("Traceback (most recent call last):\nSyntaxError: bad"), Is.EqualTo("SyntaxError: bad"));
  }

  [TestCase("", "no output")]
  [TestCase("\n  python3: can't open file 'kat.py'\nmore\n", "python3: can't open file 'kat.py'")]
  [TestCase("Traceback (most recent call last):\n  File \"a.py\", line 1\n", "Traceback (most recent call last):")]
  public void FirstError_WithoutAnError_IsTheFirstLine(string text, string error)
    => Assert.That(KatPython.FirstError(text), Is.EqualTo(error));

  [Test]
  public void Executable_IsTheCPythonOfThePlatform()
    => Assert.That(KatPython.Executable, Is.EqualTo(OperatingSystem.IsWindows() ? "python" : "python3"));

  [Test]
  public void Target_IsKnown_WithTheProfileOfThePinnedVersion() {
    Assert.That(KatTarget.Known["python"], Is.SameAs(KatTarget.Python));
    Assert.That((KatTarget.Python.Language, KatTarget.Python.Profile), Is.EqualTo(("python", "py3.14")));
  }

  // --- the harness ------------------------------------------------------------------------------

  /// <summary>Stands in for polypiler and CPython: the translation succeeds, and the driver writes the outcomes it is given.</summary>
  private sealed class FakeRunner(string? results, ProcessResult run) : IProcessRunner {

    public List<IReadOnlyList<string>> Calls { get; } = [];

    public ProcessResult Run(IReadOnlyList<string> argv, TimeSpan timeout) {
      this.Calls.Add(argv);
      if (argv.Contains("translate"))
        return new(0, "", "", false);

      if (results is not null)
        File.WriteAllText(Path.Combine(Path.GetDirectoryName(argv[^1])!, KatPython.Results), results);
      return run;
    }

  }

  private KatTargetResult Check(FakeRunner runner)
    => new KatHarness(runner, ["polypiler"], _mini, Path.Combine(_mini, "goldens"), this._root).Check("checksum/xorsum.js", [KatTarget.Python]).Targets[0];

  private static string Outcome(int index, bool passed, string message = "") => $$"""{"index": {{index}}, "passed": {{(passed ? "true" : "false")}}, "message": "{{message}}"}""" + "\n";

  [Test]
  public void EveryVectorPassing_IsARun_ThroughTheDriverOnCPython() {
    var runner = new FakeRunner(Outcome(0, true) + Outcome(1, true) + Outcome(2, true), new(0, "", "", false));
    var result = this.Check(runner);
    Assert.That((result.Stage, result.Reason, result.Passed, result.Failures, result.AllPassed), Is.EqualTo((KatStage.Ran, (string?)null, 3, new List<string>(), true)));
    var folder = Path.Combine(this._root, "checksum", "xorsum", "python");
    Assert.That(runner.Calls[0], Is.EqualTo(new[] {
      "polypiler", "translate", Path.Combine(_mini, "algorithms", "checksum", "xorsum.js"), "--from", "javascript", "--to", "python",
      "--output", Path.Combine(folder, KatPython.Sources), "--profile", "py3.14"
    }));
    Assert.That(runner.Calls[1], Is.EqualTo(new[] { KatPython.Executable, "-I", "-X", "utf8", "-B", Path.Combine(folder, KatPython.Driver) }));
  }

  [Test]
  public void FailedAndMissingVectors_AreFailuresWithTheirReason() {
    var result = this.Check(new FakeRunner(Outcome(0, false, "first differing byte at 0") + Outcome(2, true), new(1, "", "", false)));
    Assert.That((result.Stage, result.Passed, result.AllPassed), Is.EqualTo((KatStage.Ran, 1, false)));
    Assert.That(result.Failures, Is.EqualTo(new[] { "XorSum-0 #1: first differing byte at 0", "XorSum-0 #2: did not run" }));
  }

  [Test]
  public void Timeout_AfterTheFirstOutcome_KeepsTheOutcomesBeforeIt() {
    var result = this.Check(new FakeRunner(Outcome(0, true), new(-1, "", "", true)));
    Assert.That((result.Stage, result.Passed), Is.EqualTo((KatStage.Ran, 1)));
    Assert.That(result.Failures, Is.EqualTo(new[] { "XorSum-0 #2: did not run: the tests timed out", "XorSum-7 #1: did not run: the tests timed out" }));
  }

  [Test]
  public void Timeout_BeforeAnyOutcome_IsATestRunThatDidNotFinish() {
    var result = this.Check(new FakeRunner(null, new(-1, "", "", true)));
    Assert.That((result.Stage, result.Reason, result.Passed), Is.EqualTo((KatStage.BuildFailed, "the tests timed out", 0)));
  }

  [Test]
  public void TranslationThatDoesNotLoad_NamesPythonsError() {
    var result = this.Check(new FakeRunner("", new(1, "", "Traceback (most recent call last):\n  File \"x.py\", line 1, in <module>\nImportError: cannot import name 'y'\n", false)));
    Assert.That((result.Stage, result.Reason), Is.EqualTo((KatStage.BuildFailed, "ImportError: cannot import name 'y'")));
  }

}
