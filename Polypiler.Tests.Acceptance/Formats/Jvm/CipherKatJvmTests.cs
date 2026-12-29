using System;
using System.Collections.Generic;
using System.IO;
using System.IO.Compression;
using System.Linq;
using NUnit.Framework;
using Polypiler.Prototype.Testing;
using Polypiler.Tests.Acceptance.Infra;
using Polypiler.Tooling.Cipher;
using Polypiler.Tooling.Toolchains;

namespace Polypiler.Tests.Acceptance.Formats.Jvm;

/// <summary>
/// The JVM target of <c>polypiler-tooling cipher kat</c> (#2911) on the pinned JDK, beside the scenarios
/// of <c>tests/features/infra/infra-cipher-kat-jvm.feature</c>: every recorded kind of value reaches the
/// stand-in translation of <c>tests/fixtures/infra/cipher-mini/jvm</c> as the type it declares, or is
/// refused; results that are no bytes, or too many or too few; and a module that throws while it loads.
/// </summary>
[TestFixture, Layer("jvm")]
[Category("Acceptance"), Category("EndToEnd")]
public sealed class CipherKatJvmTests {

  /// <summary>The fixture: a file of the shape of Cipher's, its golden files and its stand-in translations.</summary>
  internal static readonly string Mini = Path.Combine(PrototypeFixture.RepositoryRoot, "tests", "fixtures", "infra", "cipher-mini");

  private string _work = "";

  [SetUp]
  public void CreateWork() => this._work = Directory.CreateTempSubdirectory("polypiler-cipher-kat-jvm-").FullName;

  [TearDown]
  public void DeleteWork() => Directory.Delete(this._work, true);

  /// <summary>
  /// Polypiler for the translation, which compiles the stand-in, with further sources beside it, to a
  /// jar, its classes perhaps changed; java as it is.
  /// </summary>
  internal sealed class StandIn(string? further = null, Action<string>? change = null) : IProcessRunner {

    private readonly ProcessRunner _real = new();

    public ProcessResult Run(IReadOnlyList<string> argv, TimeSpan timeout) {
      if (!argv.Contains("translate"))
        return this._real.Run(argv, timeout);

      var output = argv[argv.ToList().IndexOf("--output") + 1];
      var classes = Path.Combine(output, "classes");
      Directory.CreateDirectory(classes);
      List<string> sources = [Path.Combine(Mini, "jvm", "xorsum.java")];
      if (further is not null) {
        sources.Add(Path.Combine(output, "Further.java"));
        File.WriteAllText(sources[^1], further);
      }

      var java = KatJvm.Executable(Environment.GetEnvironmentVariable(KatJvm.HomeVariable));
      var compiled = this._real.Run([java + "c", "-encoding", "UTF-8", "-d", classes, .. sources], timeout);
      Assert.That(compiled.ExitCode, Is.Zero, compiled.StandardError);
      change?.Invoke(classes);
      ZipFile.CreateFromDirectory(classes, Path.Combine(output, "xorsum.jar"));
      return new(0, "", "", false);
    }

  }

  private KatTargetResult Check(string goldens, string? further = null)
    => new KatHarness(new StandIn(further), ["polypiler"], Mini, Path.Combine(Mini, goldens), this._work).Check("checksum/xorsum.js", [KatTarget.Jvm]).Targets[0];

  [Test]
  [RequiresToolchain("jdk")]
  public void RecordedValuesAndResults_ReachTheOtherSideAsTheyAre_OrAreRefused() {
    var result = this.Check("jvm-values");
    Assert.That(result.Failures, Is.EqualTo(new[] {
      "XorSum-0 #18: the number 256 is given where the translation takes byte",
      "XorSum-0 #19: the number -129 is given where the translation takes byte",
      "XorSum-0 #20: the number 32768 is given where the translation takes short",
      "XorSum-0 #21: the number -1 is given where the translation takes char",
      "XorSum-0 #22: the number 65536 is given where the translation takes char",
      "XorSum-0 #23: the number 4294967296 is given where the translation takes int",
      "XorSum-0 #24: the number 18446744073709551616 is given where the translation takes long",
      "XorSum-0 #25: the number 1.5 is given where the translation takes int",
      "XorSum-0 #26: the number Infinity is given where the translation takes int",
      "XorSum-0 #27: a recorded value of the kind 'number' cannot be given as boolean",
      "XorSum-0 #28: a recorded value of the kind 'null' cannot be given as int",
      "XorSum-0 #29: a recorded value of the kind 'symbol' cannot be given as int",
      "XorSum-0 #30: a recorded value of the kind 'symbol' cannot be given as java.lang.Object",
      "XorSum-0 #31: a recorded value of the kind 'number' cannot be given as java.lang.RuntimeException",
      "XorSum-0 #32: a recorded value of the kind 'bytes' cannot be given as java.lang.RuntimeException",
      "XorSum-0 #33: the translation threw java.lang.ClassCastException: no box is right",
      "XorSum-0 #34: the translation of XorSumInstance has no method 'setKey' of 2 arguments",
      "XorSum-0 #35: the translation of XorSumInstance has no property 'hidden' to set",
      "XorSum-0 #36: the translation of XorSumInstance has no property 'fixed' to set",
      "XorSum-0 #37: the translation threw java.lang.StackOverflowError",
      "XorSum-0 #38: the translation registers no algorithm named 'Nope'",
      "XorSum-0 #39: the instance of XorSum-0, a XorSumInstance, cannot be given as XorSumAlgorithm",
      "XorSum-0 #40: Result gave nothing, not a sequence of bytes",
      "XorSum-0 #41: first differing byte at 0: expected 1 bytes, got 0",
      "XorSum-0 #42: first differing byte at 1: expected 1 bytes, got 2",
      "XorSum-0 #43: Result gave Integer, not a sequence of bytes",
      "XorSum-0 #44: Result gave nothing at 0, which is no byte",
      "XorSum-0 #45: Result gave a at 0, which is no byte",
      "XorSum-0 #46: Result gave 256 at 0, which is no byte",
      "XorSum-0 #47: Result gave -1 at 0, which is no byte",
      "XorSum-0 #48: Result gave 0.5 at 0, which is no byte",
      "XorSum-0 #49: Result gave NaN at 0, which is no byte",
      "XorSum-99 #1: CreateInstance gave no instance"
    }), result.Reason);
    Assert.That((result.Stage, result.Passed), Is.EqualTo((KatStage.Ran, 24)));
  }

  /// <summary>What a class throws while it is initialized, and not the error the JVM wraps it in.</summary>
  [Test]
  [RequiresToolchain("jdk")]
  public void ModuleThatThrowsWhileItLoads_IsNotRun() {
    var result = this.Check("goldens", "class Broken {\n  static int[] table = fill();\n\n  static int[] fill() {\n    throw new IllegalStateException(\"no tables\");\n  }\n}\n");
    Assert.That((result.Stage, result.Reason), Is.EqualTo((KatStage.BuildFailed, (string?)"java.lang.IllegalStateException: no tables")));
  }

}
