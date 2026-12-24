using System;
using System.Collections.Generic;
using System.IO;
using System.Linq;
using System.Text.Json;
using NUnit.Framework;
using Polypiler.Prototype.Testing;
using Polypiler.Tests.Tooling.Corpus;
using Polypiler.Tooling.Cipher;
using Polypiler.Tooling.Toolchains;

namespace Polypiler.Tests.Tooling.Cipher;

/// <summary>
/// The Go side of <c>polypiler-tooling cipher kat</c> (#2885) without go: the test file with the
/// variables of the package, the vectors, the reading of what go reports, and the harness around it;
/// and the C++ target, which has no test project yet. The real go runs in
/// <c>Polypiler.Tests.Acceptance/Go/CipherKatGoTests</c>.
/// </summary>
[TestFixture]
public sealed class CipherKatGoTests {

  private static readonly string _mini = Path.Combine(PrototypeFixture.RepositoryRoot, "tests", "fixtures", "infra", "cipher-mini");

  private string _root = "";

  [SetUp]
  public void CreateRoot() => this._root = Scratch.Create("polypiler-cipher-kat-go-");

  [TearDown]
  public void DeleteRoot() => Scratch.Delete(this._root);

  // --- what is written ---------------------------------------------------------------------------

  [Test]
  public void TestSource_NamesThePackageAndEveryVariableOfIt() {
    var text = KatGo.TestSource([
      "package adler\n\nvar algorithms []int\n\nvar a, b = 1, 2\n\nvar _ = a\n\nconst c = 1\n\nfunc f() {\n\tvar local int\n\t_ = local\n}\n",
      "package adler\n\nvar (\n\tx int\n\ty string\n)\n"
    ]);
    Assert.That(text, Does.Contain("\npackage adler\n").And.Not.Contain("katpackage"));
    Assert.That(text, Does.EndWith("var katGlobals = []any{\n\t&algorithms,\n\t&a,\n\t&b,\n\t&x,\n\t&y,\n}\n"));
    Assert.That(text, Does.Not.Contain("\r"));
  }

  [Test]
  public void TestSource_OfAPackageWithoutVariables_HasAnEmptyList()
    => Assert.That(KatGo.TestSource(["package p\n"]), Does.Contain("\npackage p\n").And.EndWith("var katGlobals = []any{}\n"));

  /// <summary>A file that does not parse, or nests too deep to, is left to the compiler; the others still count.</summary>
  [Test]
  public void TestSource_LeavesOutAFileThatDoesNotParse() {
    var deep = "package p\n\nvar z = " + new string('(', 1100) + "1" + new string(')', 1100) + "\n";
    Assert.That(KatGo.TestSource(["package p\n\nvar a int\n", "package p\n\nvar = 1\n", deep]), Does.Contain("\npackage p\n").And.EndWith("{\n\t&a,\n}\n"));
    Assert.That(KatGo.TestSource([]), Does.Contain("\npackage main\n"));
  }

  [Test]
  public void Write_PutsTheTestFileAndEveryVectorIntoThePackage() {
    File.WriteAllText(Path.Combine(this._root, "xorsum.go"), "package xorsum\n\nvar algorithms []int\n");
    // The test file of an earlier run is no file of the package.
    File.WriteAllText(Path.Combine(this._root, KatGo.TestFile), "package old\n\nvar old int\n");
    var altered = KatFile.Load(Path.Combine(_mini, "altered"), "checksum/xorsum.js").Vectors.ToList();
    var ids = KatGo.Write(this._root, [.. KatFile.Load(Path.Combine(_mini, "goldens"), "checksum/xorsum.js").Vectors, altered[2]]);
    Assert.That(ids, Is.EqualTo(new[] { "XorSum-0 #1", "XorSum-0 #2", "XorSum-7 #1", "XorSum-0 #3" }));
    Assert.That(File.ReadAllText(Path.Combine(this._root, KatGo.TestFile)), Does.Contain("\npackage xorsum\n").And.EndWith("{\n\t&algorithms,\n}\n"));
    using var document = JsonDocument.Parse(File.ReadAllText(Path.Combine(this._root, KatGo.Vectors)));
    var second = document.RootElement[1];
    Assert.That((second.GetProperty("algorithm").GetString(), second.GetProperty("answer").GetString(), second.GetProperty("inverse").GetBoolean()), Is.EqualTo(("XorSum-0", "ef", false)));
    Assert.That(second.GetProperty("input").GetProperty("t").GetString(), Is.EqualTo("bytes"));
    var call = second.GetProperty("steps")[0];
    Assert.That((call.GetProperty("call").GetString(), call.GetProperty("args")[0].GetProperty("v").GetInt32()), Is.EqualTo(("setKey", 16)));
    var set = document.RootElement[3].GetProperty("steps")[0];
    Assert.That((set.GetProperty("set").GetString(), set.GetProperty("value").GetProperty("v").GetInt32(), set.TryGetProperty("call", out _)), Is.EqualTo(("rounds", 8, false)));
  }

  [Test]
  public void Write_OfNoVector_WritesAnEmptyList() {
    Assert.That(KatGo.Write(Path.Combine(this._root, "new"), []), Is.Empty);
    Assert.That(File.ReadAllText(Path.Combine(this._root, "new", KatGo.Vectors)).Trim(), Is.EqualTo("[]"));
  }

  // --- what is read ------------------------------------------------------------------------------

  [Test]
  public void Results_AreReadByPosition_AndALineCutOffIsLeftOut()
    => Assert.That(KatGo.ReadResults("""{"index":0,"message":"","passed":true}""" + "\n" + """{"index":1,"message":"no","passed":false}""" + "\n" + """{"index":2,"mess"""),
      Is.EqualTo(new Dictionary<int, (bool, string)> { [0] = (true, ""), [1] = (false, "no") }));

  [TestCase("# adler [adler.test]\n./adler.go:12:3: undefined: foo\n./adler.go:14:3: other\nFAIL\tadler [build failed]\n", "undefined: foo")]
  [TestCase("# adler\r\nC:\\w\\src\\adler.go:12:3: undefined: foo\r\n", "undefined: foo")]
  [TestCase("go: errors parsing go.mod:\ngo.mod:3: invalid go version 'x'\n", "go: errors parsing go.mod:")]
  [TestCase("panic: boom\n\ngoroutine 1 [running]:\nadler.init.0()\n\t/w/src/adler.go:9 +0x1d\nFAIL\tadler\t0.002s\n", "panic: boom")]
  [TestCase("# adler\nlink: out of memory\n", "link: out of memory")]
  [TestCase("# adler\n\n", "no output")]
  [TestCase("", "no output")]
  public void FirstError_IsTheCompilersMessage_ElseWhatEndedThePackage(string text, string error) => Assert.That(KatGo.FirstError(text), Is.EqualTo(error));

  [TestCase("runtime: goroutine stack exceeds 268435456-byte limit\nfatal error: stack overflow\n", "fatal error: stack overflow")]
  [TestCase("--- FAIL: TestKat (0.00s)\n    kat_test.go:80: A #1: the translation panicked: panic: x\nFAIL\n", null)]
  public void Stop_IsThePanicOrTheFatalErrorThatEndedTheProgram(string text, string? stop) => Assert.That(KatGo.Stop(text), Is.EqualTo(stop));

  [Test]
  public void Nothing_IsRefused() {
    Assert.That(() => KatGo.TestSource(null!), Throws.ArgumentNullException);
    Assert.That(() => KatGo.FirstError(null!), Throws.ArgumentNullException);
    Assert.That(() => KatGo.Stop(null!), Throws.ArgumentNullException);
  }

  // --- the harness -------------------------------------------------------------------------------

  /// <summary>Stands in for polypiler, which writes nothing, and go, which writes the results it is told.</summary>
  private sealed class FakeGo(string? results, ProcessResult? run = null) : IProcessRunner {

    public List<IReadOnlyList<string>> Calls { get; } = [];

    public ProcessResult Run(IReadOnlyList<string> argv, TimeSpan timeout) {
      this.Calls.Add(argv);
      if (argv.Contains("translate"))
        return new(0, "", "", false);

      if (results is not null)
        File.WriteAllText(Path.Combine(argv[3], KatGo.Results), results);
      return run ?? new(0, "", "", false);
    }

  }

  private KatTargetResult Check(FakeGo runner, KatTarget? target = null)
    => new KatHarness(runner, ["polypiler"], _mini, Path.Combine(_mini, "goldens"), Path.Combine(this._root, "work")).Check("checksum/xorsum.js", [target ?? KatTarget.Go]).Targets[0];

  private const string FirstPassed = """{"index":0,"passed":true,"message":""}""" + "\n";

  [Test]
  public void Harness_TranslatesIntoThePackage_RunsGoTest_AndCountsEveryVector() {
    var runner = new FakeGo(FirstPassed + """{"index":1,"passed":false,"message":"the translation panicked: boom"}""" + "\n");
    var result = this.Check(runner);
    var package = Path.Combine(this._root, "work", "checksum", "xorsum", "go", KatGo.Sources);
    Assert.That(runner.Calls[0].Skip(5), Is.EqualTo(new[] { "--to", "go", "--output", package }));
    Assert.That(runner.Calls[1], Is.EqualTo(new[] { "go", "test", "-C", package, "-count=1", "-vet=off", "-timeout=840s", "." }));
    Assert.That((result.Stage, result.Reason, result.Passed, result.AllPassed), Is.EqualTo((KatStage.Ran, (string?)null, 1, false)));
    Assert.That(result.Failures, Is.EqualTo(new[] { "XorSum-0 #2: the translation panicked: boom", "XorSum-7 #1: did not run" }));
  }

  [TestCase(true, "", "the tests timed out")]
  [TestCase(false, "fatal error: stack overflow\n", "fatal error: stack overflow")]
  public void Harness_KeepsTheVectorsDoneBeforeTheTestsStopped(bool timedOut, string error, string reason) {
    var result = this.Check(new FakeGo(FirstPassed, new(2, "", error, timedOut)));
    Assert.That((result.Stage, result.Passed), Is.EqualTo((KatStage.Ran, 1)));
    Assert.That(result.Failures, Is.EqualTo(new[] { $"XorSum-0 #2: did not run: {reason}", $"XorSum-7 #1: did not run: {reason}" }));
  }

  [TestCase(false, "undefined: foo")]
  [TestCase(true, "the build and the tests timed out")]
  public void Harness_WithoutAnOutcome_NamesTheCompilersMessage_OrTheTimeout(bool timedOut, string reason) {
    var result = this.Check(new FakeGo(null, new(1, "FAIL\n", "./a.go:1:2: undefined: foo\n", timedOut)));
    Assert.That((result.Stage, result.Reason, result.AllPassed), Is.EqualTo((KatStage.BuildFailed, (string?)reason, false)));
  }

  [Test]
  public void Targets_AreKnownByName_AndTranslateWithTheDefaultProfile() {
    Assert.That(KatTarget.Known["go"], Is.SameAs(KatTarget.Go));
    Assert.That(KatTarget.Known["cpp"], Is.SameAs(KatTarget.Cpp));
    Assert.That((KatTarget.Go.Language, KatTarget.Go.Profile, KatTarget.Cpp.Language, KatTarget.Cpp.Profile), Is.EqualTo(("go", (string?)null, "cpp", (string?)null)));
  }

  [Test]
  public void Cpp_IsTranslated_AndNotRunYet() {
    var runner = new FakeGo(null);
    var result = this.Check(runner, KatTarget.Cpp);
    Assert.That((result.Stage, result.Reason), Is.EqualTo((KatStage.Translated, "no test project for cpp yet")));
    Assert.That(runner.Calls.Single(), Does.Contain("cpp").And.Not.Contain("--profile"));
  }

}
