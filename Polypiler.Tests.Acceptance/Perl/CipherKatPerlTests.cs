using System;
using System.Collections.Generic;
using System.IO;
using System.Linq;
using NUnit.Framework;
using Polypiler.Core.Verification.Runners;
using Polypiler.Prototype.Testing;
using Polypiler.Tests.Acceptance.Infra;
using Polypiler.Tests.Acceptance.Infra.Ci;
using Polypiler.Tests.Acceptance.Rust;
using Polypiler.Tooling.Cipher;
using Polypiler.Tooling.Commands;
using Polypiler.Tooling.Corpus;
using Polypiler.Tooling.Toolchains;

namespace Polypiler.Tests.Acceptance.Perl;

/// <summary>
/// The Perl target of <c>polypiler-tooling cipher kat</c> (#2436) on the pinned perl. A stand-in
/// translation of <c>tests/fixtures/infra/cipher-mini</c>, the form the driver reaches a translation
/// through, passes every vector; an altered byte, an exception of the translation, a property it lacks
/// and an algorithm it does not register fail with their reason; every recorded kind of value reaches
/// the translation as Perl holds it; a translation that does not load names perl's error. Then files
/// of the corpus go through polypiler itself and pass every checked vector.
/// </summary>
[TestFixture, Category("Acceptance"), Category("EndToEnd")]
[Layer("pyperl")]
public sealed class CipherKatPerlTests {

  private static readonly string _mini = Path.Combine(PrototypeFixture.RepositoryRoot, "tests", "fixtures", "infra", "cipher-mini");

  private string _work = "";

  [SetUp]
  public void CreateWork() => this._work = Directory.CreateTempSubdirectory("polypiler-cipher-kat-perl-").FullName;

  [TearDown]
  public void DeleteWork() => Directory.Delete(this._work, true);

  /// <summary>Polypiler for the translation, which writes the stand-in module, perhaps changed; perl as it is.</summary>
  private sealed class StandIn(Action<string>? change = null) : IProcessRunner {

    private readonly ProcessRunner _real = new();

    public ProcessResult Run(IReadOnlyList<string> argv, TimeSpan timeout) {
      if (!argv.Contains("translate"))
        return this._real.Run(argv, timeout);

      var output = argv[argv.ToList().IndexOf("--output") + 1];
      foreach (var file in Directory.EnumerateFiles(Path.Combine(_mini, "perl"), "*", SearchOption.AllDirectories)) {
        var target = Path.Combine(output, Path.GetRelativePath(Path.Combine(_mini, "perl"), file));
        Directory.CreateDirectory(Path.GetDirectoryName(target)!);
        File.Copy(file, target);
      }

      change?.Invoke(output);
      return new(0, "", "", false);
    }

  }

  private KatTargetResult Check(string goldens, Action<string>? change = null)
    => new KatHarness(new StandIn(change), ["polypiler"], _mini, Path.Combine(_mini, goldens), this._work).Check("checksum/xorsum.js", [KatTarget.Perl]).Targets[0];

  [Test]
  [RequiresToolchain(PerlRunner.Toolchain)]
  public void Translation_PassesEveryKnownAnswerTest() {
    var result = this.Check("goldens");
    Assert.That((result.Stage, result.Reason, result.Passed, result.Failures, result.AllPassed), Is.EqualTo((KatStage.Ran, (string?)null, 3, new List<string>(), true)), string.Join("; ", result.Failures));
  }

  [Test]
  [RequiresToolchain(PerlRunner.Toolchain)]
  public void WrongAnswer_AnException_AMissingPropertyAndAMissingAlgorithm_FailLoudly() {
    var result = this.Check("altered");
    Assert.That(result.Failures, Is.EqualTo(new[] {
      "XorSum-0 #1: first differing byte at 0: expected 0x01, got 0x00 (1 bytes expected, 1 given)",
      "XorSum-0 #2: the translation threw User: boom",
      "XorSum-0 #3: the translation of Xorsum::XorSumInstance has no property 'rounds' to set",
      "XorSum-9 #1: the translation registers no algorithm named 'XorSum-9'"
    }));
    Assert.That((result.Stage, result.Passed, result.AllPassed), Is.EqualTo((KatStage.Ran, 0, false)));
  }

  /// <summary>Every recorded kind of value: the stand-in dies where a value does not arrive as Perl holds it.</summary>
  [Test]
  [RequiresToolchain(PerlRunner.Toolchain)]
  public void RecordedValues_ReachTheTranslationAsPerlHoldsThem() {
    var result = this.Check("perl-values");
    Assert.That(result.Failures, Is.EqualTo(new[] {
      "XorSum-0 #5: the translation of Xorsum::XorSumInstance has no property 'size' to set",
      "XorSum-0 #6: the translation of Xorsum::XorSumInstance has no method 'shrink' of 1 arguments",
      "XorSum-0 #7: a recorded value of the kind 'symbol' cannot be given to the translation"
    }));
    Assert.That((result.Stage, result.Passed), Is.EqualTo((KatStage.Ran, 5)));
  }

  [Test]
  [RequiresToolchain(PerlRunner.Toolchain)]
  public void ResultThatIsNoBytes_Fails() {
    var result = this.Check("goldens", output => {
      var module = Path.Combine(output, "lib", "Xorsum.pm");
      File.WriteAllText(module, File.ReadAllText(module).Replace("return [$sum];", "return $this->{seed} ? [$sum + 0.5] : 7;", StringComparison.Ordinal));
    });
    Assert.That(result.Failures, Is.EqualTo(new[] {
      "XorSum-0 #1: result gave a scalar, not a sequence of bytes",
      "XorSum-0 #2: result gave a scalar, not a sequence of bytes",
      "XorSum-7 #1: result gave 7.5 at 0, which is no byte"
    }));
  }

  [Test]
  [RequiresToolchain(PerlRunner.Toolchain)]
  public void ResultOfBytesInAString_IsRead() {
    var result = this.Check("goldens", output => {
      var module = Path.Combine(output, "lib", "Xorsum.pm");
      File.WriteAllText(module, File.ReadAllText(module).Replace("return [$sum];", "my $bytes = pack('C', $sum); return \\$bytes;", StringComparison.Ordinal));
    });
    Assert.That((result.Passed, result.Failures), Is.EqualTo((3, new List<string>())));
  }

  [Test]
  [RequiresToolchain(PerlRunner.Toolchain)]
  public void TranslationThatDoesNotLoad_NamesPerlsError() {
    var result = this.Check("goldens", output => File.WriteAllText(Path.Combine(output, "lib", "Broken.pm"), "package Broken;\nuse strict;\nsub f { $undeclared = 1; }\n1;\n"));
    Assert.That((result.Stage, result.Reason), Is.EqualTo((KatStage.BuildFailed, (string?)"Global symbol \"$undeclared\" requires explicit package name (did you forget to declare \"my $undeclared\"?) at Broken.pm line 3.")));
  }

  /// <summary>Files of the corpus through polypiler and perl: each translates and passes every checked vector of its golden file.</summary>
  [TestCase("checksum/adler.js", 11)]
  [RequiresToolchain(PerlRunner.Toolchain)]
  public void CorpusFile_PassesEveryVector(string file, int checkable) {
    var root = PrototypeFixture.RepositoryRoot;
    var manifest = CorpusManifest.Load(Path.Combine(root, CorpusManifest.RepositoryPath));
    var fixture = manifest.Fixture(CipherCommand.Fixture)!;
    var pin = fixture.PinOf(manifest.Repository(fixture.Repository)!);
    var corpus = Path.GetDirectoryName(CorpusImporter.FilePath(root, pin.Name, pin.Commit, fixture.Path))!;
    // The cases of every target share one checkout: one imports it, the others wait for it.
    lock (CipherKatRustTests.Import)
      if (!Directory.Exists(Path.Combine(corpus, "algorithms"))) {
        using var output = new StringWriter();
        using var error = new StringWriter();
        Assert.That(new CorpusCommand(new GitProcess(), root).Run(["import", "--fixture", CipherCommand.Fixture], output, error), Is.EqualTo(0), error.ToString());
      }

    var configuration = new DirectoryInfo(Path.GetDirectoryName(typeof(CipherKatPerlTests).Assembly.Location)!).Parent!.Name;
    var polypiler = CipherCommand.Command(Path.Combine(root, "Polypiler.Cli", "bin", configuration, "net10.0", "polypiler.dll"));
    var row = new KatHarness(new ProcessRunner(), polypiler, corpus, Path.Combine(root, CipherCommand.Goldens), this._work).Check(file, [KatTarget.Perl]);
    var result = row.Targets[0];
    TestContext.Out.WriteLine($"{row.File}: {row.Checkable} / {row.Vectors} KATs checkable; perl {KatReport.Status(result)}");
    Assert.That(row.Checkable, Is.EqualTo(checkable), "the golden file's vectors a translation can be checked on");
    Assert.That((result.Stage, result.Passed, result.AllPassed, result.Failures), Is.EqualTo((KatStage.Ran, checkable, true, new List<string>())), KatReport.Status(result));
  }

}
