using System;
using System.Collections.Generic;
using System.IO;
using System.Linq;
using NUnit.Framework;
using Polypiler.Tests.Acceptance.Infra;
using Polypiler.Tests.Tooling.Corpus;
using Polypiler.Tooling.Cipher;
using Polypiler.Tooling.Corpus;
using Polypiler.Tooling.Toolchains;

namespace Polypiler.Tests.Acceptance.Formats.Jvm;

/// <summary>
/// The JVM driver of the C# corpus harness (#3116) on the pinned JDK, beside the scenarios of
/// <c>tests/features/infra/infra-corpus-csharp-jvm.feature</c>: every integer type, a class named like
/// one of Java's, a crash that is no rejection, and a jar the driver cannot load.
/// </summary>
[TestFixture, Layer("jvm")]
[Category("Acceptance"), Category("EndToEnd")]
public sealed class CSharpCorpusJvmTests {

  private const string Condition = "if (used != length)";

  private string _root = "";

  [SetUp]
  public void CreateRoot() => this._root = Directory.CreateTempSubdirectory("polypiler-corpus-csharp-jvm-").FullName;

  [TearDown]
  public void DeleteRoot() => Directory.Delete(this._root, true);

  /// <summary>Runs every process for real; the C# file is changed before polypiler translates it, or the jar after it.</summary>
  private sealed class Changing(string text, string by, Action<string>? jar = null) : IProcessRunner {

    private readonly ProcessRunner _real = new();

    public ProcessResult Run(IReadOnlyList<string> argv, TimeSpan timeout) {
      var translate = argv.ToList().IndexOf("translate");
      if (translate < 0)
        return this._real.Run(argv, timeout);

      var source = File.ReadAllText(argv[translate + 1]);
      Assert.That(source, Does.Contain(text));
      File.WriteAllText(argv[translate + 1], source.Replace(text, by, StringComparison.Ordinal));
      var result = this._real.Run(argv, timeout);
      jar?.Invoke(Directory.EnumerateFiles(argv[argv.ToList().IndexOf("--output") + 1], "*.jar").Single());
      return result;
    }

  }

  private CSharpCorpusRow Check(IProcessRunner runner, CSharpCorpusEntry? entry = null, string further = "") {
    var manifest = CSharpMiniCorpus.Create(this._root);
    File.AppendAllText(CorpusImporter.FilePath(this._root, manifest.Fixtures[0].Repository, manifest.Repositories[0].Commit, manifest.Fixtures[0].Path), further);
    var harness = new CSharpCorpusHarness(runner, CSharpCorpusSteps.Polypiler(), manifest, this._root, Path.Combine(this._root, "work"));
    return harness.Check(entry ?? CSharpCorpusList.Load(this._root).Entries.Single(listed => listed.Id == "mini.codec"), [KatTarget.Jvm]);
  }

  /// <summary>Test design 3, 4 and 5: both ends of every integer type go in and come out as in C#, and the class hides none of Java's.</summary>
  [Test]
  [RequiresToolchain("jdk")]
  public void EveryIntegerType_KeepsItsValue_InAClassNamedLikeOneOfJava() {
    string[] types = ["byte", "sbyte", "ushort", "short", "uint", "int", "ulong", "long"];
    var methods = types.Select(type => $"  public static {type} Same_{type}({type} value) => value;\n");
    var row = this.Check(new ProcessRunner(), new("mini.string", "mini.csharp", "String", [.. types.Select(type => new CSharpCorpusMethod($"Same_{type}", []))]),
      $"\npublic static class String {{\n\n{string.Join('\n', methods)}\n}}\n");
    Assert.That(row.Targets[0].AllPassed, Is.True, KatReport.Status(row.Targets[0]));
    var folder = Path.Combine(this._root, "work", "mini.string", "jvm");
    var calls = File.ReadLines(Path.Combine(folder, CSharpCorpusDriver.Cases)).Zip(File.ReadLines(Path.Combine(folder, CSharpCorpusDriver.Results)));
    Assert.That(calls, Is.SupersetOf(new[] {
      ("Same_byte 255", "255"), ("Same_sbyte -128", "-128"), ("Same_ushort 65535", "65535"), ("Same_short -32768", "-32768"),
      ("Same_uint 4294967295", "4294967295"), ("Same_int -2147483648", "-2147483648"), ("Same_ulong 18446744073709551615", "18446744073709551615"), ("Same_long -9223372036854775808", "-9223372036854775808")
    }));
  }

  /// <summary>Test design 7: the original rejects the length 4 too, but not because its program is wrong. The cases that do not come there pass.</summary>
  [TestCase("int[]? none = length == 4 ? null : [0];\n    used += none![0];\n    ", "? java.lang.NullPointerExcepti")]
  [TestCase("if (length == 4)\n      return Decode(data, length);\n    ", "? java.lang.StackOverflowError")]
  [RequiresToolchain("jdk")]
  public void CrashOfTheProgram_IsNoRejection(string crash, string written) {
    var row = this.Check(new Changing(Condition, crash + Condition));
    Assert.That(row.Targets[0].Failures, Has.Some.StartsWith($"Decode(0307, 4): expected ! InvalidOperationException: the stream is shorter than its length, got {written}"));
    Assert.That(row.Targets[0].Failures, Has.All.Match(@"^Decode\([^)]+, 4\): "));
    Assert.That((row.Targets[0].Stage, row.Targets[0].Passed), Is.EqualTo((KatStage.Ran, row.Cases - row.Targets[0].Failures.Count)));
  }

  [Test]
  [RequiresToolchain("jdk")]
  public void MethodTheTranslationDoesNotHave_IsNamed() {
    var result = this.Check(new Changing("int Size(", "int Sizes(")).Targets[0];
    Assert.That((result.Stage, result.Reason), Is.EqualTo((KatStage.BuildFailed, "java.lang.NoSuchMethodException: Pairs.Size")));
  }

  /// <summary>Test design 8: a class file with another first byte is refused before a case runs.</summary>
  [Test]
  [RequiresToolchain("jdk")]
  public void ClassTheJvmRefuses_IsNotRun() {
    var result = this.Check(new Changing(Condition, Condition, Damage)).Targets[0];
    Assert.That((result.Stage, result.Reason), Is.EqualTo((KatStage.BuildFailed, result.Reason)));
    Assert.That(result.Reason, Does.StartWith("java.lang.ClassFormatError: "));

    static void Damage(string jar) {
      using var archive = System.IO.Compression.ZipFile.Open(jar, System.IO.Compression.ZipArchiveMode.Update);
      using var content = archive.GetEntry("Pairs.class")!.Open();
      content.WriteByte(0);
    }
  }

  /// <summary>What a class throws while it is initialized, and not the error the JVM wraps it in.</summary>
  [Test]
  [RequiresToolchain("jdk")]
  public void ClassThatThrowsWhileItLoads_IsNotRun() {
    var result = this.Check(new Changing("public static int Size(", "private static readonly int[] _table = Table(0);\n\n  private static int[] Table(int size) => size == 0 ? throw new InvalidOperationException(\"no table\") : new int[size];\n\n  public static int Size(")).Targets[0];
    Assert.That((result.Stage, result.Reason), Is.EqualTo((KatStage.BuildFailed, "java.lang.IllegalStateException: no table")));
  }

}
