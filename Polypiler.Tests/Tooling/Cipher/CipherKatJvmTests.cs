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
/// The JVM side of <c>polypiler-tooling cipher kat</c> (#2911) without a JDK: the driver and the vectors
/// beside the jar, the reading of what java reports, and the harness around it. The real JDK runs in
/// <c>Polypiler.Tests.Acceptance/Formats/Jvm/CipherKatJvmTests</c>.
/// </summary>
[TestFixture]
public sealed class CipherKatJvmTests {

  private static readonly string _mini = Path.Combine(PrototypeFixture.RepositoryRoot, "tests", "fixtures", "infra", "cipher-mini");

  private string _root = "";

  [SetUp]
  public void CreateRoot() => this._root = Scratch.Create("polypiler-cipher-kat-jvm-");

  [TearDown]
  public void DeleteRoot() => Scratch.Delete(this._root);

  // --- what is written ---------------------------------------------------------------------------

  [Test]
  public void Write_PutsTheDriverAndEveryVectorIntoTheFolder() {
    var altered = KatFile.Load(Path.Combine(_mini, "altered"), "checksum/xorsum.js").Vectors.ToList();
    var ids = KatJvm.Write(this._root, [.. KatFile.Load(Path.Combine(_mini, "goldens"), "checksum/xorsum.js").Vectors, altered[2]]);
    Assert.That(ids, Is.EqualTo(new[] { "XorSum-0 #1", "XorSum-0 #2", "XorSum-7 #1", "XorSum-0 #3" }));
    Assert.That(File.ReadAllText(Path.Combine(this._root, KatJvm.Driver)), Does.Contain("public class PolypilerKat {"));
    using var document = JsonDocument.Parse(File.ReadAllText(Path.Combine(this._root, KatJvm.Vectors)));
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
    Assert.That(KatJvm.Write(Path.Combine(this._root, "new"), []), Is.Empty);
    Assert.That(File.ReadAllText(Path.Combine(this._root, "new", KatJvm.Vectors)).Trim(), Is.EqualTo("[]"));
  }

  // --- what is read ------------------------------------------------------------------------------

  [TestCase("Picked up JAVA_TOOL_OPTIONS: -Dx\r\nkat: java.lang.VerifyError: Bad type on operand stack\r\n", "java.lang.VerifyError: Bad type on operand stack")]
  [TestCase("\nError occurred during initialization of VM\nCould not reserve enough space\n", "Error occurred during initialization of VM")]
  [TestCase("\n\n", "no output")]
  [TestCase("", "no output")]
  public void FirstError_IsWhatTheDriverReports_ElseTheFirstLine(string text, string error) => Assert.That(KatJvm.FirstError(text), Is.EqualTo(error));

  [Test]
  public void FirstError_OfNothing_IsRefused() => Assert.That(() => KatJvm.FirstError(null!), Throws.ArgumentNullException);

  [TestCase(null)]
  [TestCase("")]
  [TestCase(" ")]
  public void Executable_WithoutAHome_IsTheOneOfThePath(string? home) => Assert.That(KatJvm.Executable(home), Is.EqualTo("java"));

  [Test]
  public void Executable_OfAHome_IsItsJava() => Assert.That(KatJvm.Executable("jdk"), Is.EqualTo(Path.Combine("jdk", "bin", "java")));

  // --- the harness -------------------------------------------------------------------------------

  /// <summary>Stands in for polypiler, which writes a jar unless told not to, and java, which writes the results it is told.</summary>
  private sealed class FakeJava(string? results, ProcessResult? run = null, bool folder = true, bool jar = true) : IProcessRunner {

    public List<IReadOnlyList<string>> Calls { get; } = [];

    public ProcessResult Run(IReadOnlyList<string> argv, TimeSpan timeout) {
      this.Calls.Add(argv);
      if (argv.Contains("translate")) {
        var output = argv[argv.ToList().IndexOf("--output") + 1];
        if (folder)
          Directory.CreateDirectory(output);
        if (jar)
          File.WriteAllText(Path.Combine(output, "xorsum.jar"), "");
        return new(0, "", "", false);
      }

      if (results is not null)
        File.WriteAllText(argv[4], results);
      return run ?? new(0, "", "", false);
    }

  }

  private KatTargetResult Check(FakeJava runner)
    => new KatHarness(runner, ["polypiler"], _mini, Path.Combine(_mini, "goldens"), Path.Combine(this._root, "work")).Check("checksum/xorsum.js", [KatTarget.Jvm]).Targets[0];

  private const string FirstPassed = """{"index":0,"passed":true,"message":""}""" + "\n";

  [Test]
  public void Harness_Translates_RunsTheDriverOnTheJar_AndCountsEveryVector() {
    var runner = new FakeJava(FirstPassed + """{"index":1,"passed":false,"message":"the translation threw boom"}""" + "\n" + """{"index":2,"pas""");
    var result = this.Check(runner);
    var folder = Path.Combine(this._root, "work", "checksum", "xorsum", "jvm");
    Assert.That(runner.Calls[0].Skip(5), Is.EqualTo(new[] { "--to", "jvm", "--output", Path.Combine(folder, KatJvm.Sources) }));
    Assert.That(runner.Calls[1], Is.EqualTo(new[] {
      KatJvm.Executable(Environment.GetEnvironmentVariable(KatJvm.HomeVariable)), Path.Combine(folder, KatJvm.Driver), Path.Combine(folder, KatJvm.Sources, "xorsum.jar"),
      Path.Combine(folder, KatJvm.Vectors), Path.Combine(folder, KatJvm.Results)
    }));
    Assert.That((result.Stage, result.Reason, result.Passed, result.AllPassed), Is.EqualTo((KatStage.Ran, (string?)null, 1, false)));
    Assert.That(result.Failures, Is.EqualTo(new[] { "XorSum-0 #2: the translation threw boom", "XorSum-7 #1: did not run" }));
  }

  [Test]
  public void Harness_KeepsTheVectorsDoneBeforeATimeout() {
    var result = this.Check(new FakeJava(FirstPassed, new(-1, "", "", true)));
    Assert.That((result.Stage, result.Passed), Is.EqualTo((KatStage.Ran, 1)));
    Assert.That(result.Failures, Is.EqualTo(new[] { "XorSum-0 #2: did not run: the tests timed out", "XorSum-7 #1: did not run: the tests timed out" }));
  }

  [TestCase(false, "java.lang.VerifyError: Bad")]
  [TestCase(true, "the build and the tests timed out")]
  public void Harness_WithoutAnOutcome_NamesTheError_OrTheTimeout(bool timedOut, string reason) {
    var result = this.Check(new FakeJava(null, new(1, "", "kat: java.lang.VerifyError: Bad\n", timedOut)));
    Assert.That((result.Stage, result.Reason, result.AllPassed), Is.EqualTo((KatStage.BuildFailed, (string?)reason, false)));
  }

  [TestCase(true)]
  [TestCase(false)]
  public void Harness_WithoutAJar_RunsNothing(bool folder) {
    var runner = new FakeJava(FirstPassed, folder: folder, jar: false);
    var result = this.Check(runner);
    Assert.That((result.Stage, result.Reason, runner.Calls.Count), Is.EqualTo((KatStage.BuildFailed, (string?)"the translation wrote no jar", 1)));
  }

  [Test]
  public void Target_IsKnownByName_AndTranslatesWithTheDefaultProfile() {
    Assert.That(KatTarget.Known["jvm"], Is.SameAs(KatTarget.Jvm));
    Assert.That((KatTarget.Jvm.Language, KatTarget.Jvm.Profile), Is.EqualTo(("jvm", (string?)null)));
  }

}
