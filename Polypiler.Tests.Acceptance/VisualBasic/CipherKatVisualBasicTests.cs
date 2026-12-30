using System;
using System.Collections.Generic;
using System.IO;
using System.Linq;
using NUnit.Framework;
using Polypiler.Prototype.Testing;
using Polypiler.Tests.Acceptance.Infra;
using Polypiler.Tooling.Cipher;
using Polypiler.Tooling.Toolchains;

namespace Polypiler.Tests.Acceptance.VisualBasic;

/// <summary>
/// The Visual Basic .NET target of <c>polypiler-tooling cipher kat</c> (#3238) on the pinned SDK, beside
/// the scenarios of <c>tests/features/infra/infra-cipher-kat-visualbasic.feature</c>: the recorded kinds
/// of value reach the stand-in translation of <c>tests/fixtures/infra/cipher-mini/visualbasic</c> as the
/// type it declares, or are refused; and a translation the compiler only warns about does not count.
/// </summary>
[TestFixture, Layer("visualbasic")]
[Category("Acceptance"), Category("EndToEnd")]
public sealed class CipherKatVisualBasicTests {

  /// <summary>The fixture: a file of the shape of Cipher's, its golden files and its stand-in translations.</summary>
  internal static readonly string Mini = Path.Combine(PrototypeFixture.RepositoryRoot, "tests", "fixtures", "infra", "cipher-mini");

  private string _work = "";

  [SetUp]
  public void CreateWork() => this._work = Directory.CreateTempSubdirectory("polypiler-cipher-kat-vb-").FullName;

  [TearDown]
  public void DeleteWork() => Directory.Delete(this._work, true);

  /// <summary>Polypiler for the translation, which writes the stand-in project, perhaps with a further member of its module; dotnet as it is.</summary>
  internal sealed class StandIn(string? member = null) : IProcessRunner {

    private readonly ProcessRunner _real = new();

    public ProcessResult Run(IReadOnlyList<string> argv, TimeSpan timeout) {
      if (!argv.Contains("translate"))
        return this._real.Run(argv, timeout);

      var output = argv[argv.ToList().IndexOf("--output") + 1];
      Directory.CreateDirectory(output);
      File.Copy(Path.Combine(Mini, "visualbasic", "xorsum.vbproj"), Path.Combine(output, "xorsum.vbproj"));
      var source = File.ReadAllText(Path.Combine(Mini, "visualbasic", "xorsum.vb")).ReplaceLineEndings("\n");
      Assert.That(source, Does.EndWith("\nEnd Module\n"));
      File.WriteAllText(Path.Combine(output, "xorsum.vb"), source[..^"End Module\n".Length] + member + "\nEnd Module\n");
      return new(0, "", "", false);
    }

  }

  private KatTargetResult Check(string goldens, string? member = null)
    => new KatHarness(new StandIn(member), ["polypiler"], Mini, goldens, Path.Combine(this._work, "work")).Check("checksum/xorsum.js", [KatTarget.VisualBasic]).Targets[0];

  private static string Vector(string steps, string expected)
    => $$$"""{"text":"values","inverse":false,"steps":[{{{steps}}}],"input":{"t":"bytes","v":"00"},"expected":{"t":"bytes","v":"{{{expected}}}"},"node":{"outcome":"passed","deterministic":true}}""";

  private static string Set(string name, string number) => $$$"""{"set":"{{{name}}}","value":{"t":"number","v":{{{number}}}}}""";

  private static string Mark(string method) => $$$"""{"call":"{{{method}}}","args":[{"t":"number","v":7}]}""";

  /// <summary>5 + 9 + 2 * 1.5 + (2^64 + 1) mod 256 + the length of "abc" is 21, 0x15.</summary>
  private const string Take = """
    {"call":"Take","args":[{"t":"bytes","v":"05"},{"t":"bytes","v":"0109"},{"t":"number","v":1.5},{"t":"bigint","v":"18446744073709551617"},{"t":"string","v":"abc"}]}
    """;

  [Test]
  [RequiresToolchain("dotnet-sdk")]
  public void RecordedValues_ReachTheTranslationAsTheTypeItDeclares_OrAreRefused() {
    var file = KatFile.PathOf(this._work, "checksum/xorsum.js");
    Directory.CreateDirectory(Path.GetDirectoryName(file)!);
    File.WriteAllText(file, $$$"""{"schema":1,"file":"algorithms/checksum/xorsum.js","algorithms":[{"name":"XorSum-0","vectors":[{{{string.Join(",",
      Vector(Take, "15"), Vector(Set("limit", "255"), "ff"), Vector(Set("width", "18"), "12"), Vector(Set("limit", "256"), "00"), Vector(Set("seed", "1.5"), "00"), Vector(Set("level", "3"), "03"),
      Vector(Mark("setMark"), "07"), Vector(Mark("unmark"), "00"))}}}]}]}""");
    var result = this.Check(this._work);
    Assert.That((result.Stage, result.Reason, result.Passed), Is.EqualTo((KatStage.Ran, (string?)null, 5)), string.Join("; ", result.Failures));
    Assert.That(result.Failures, Has.Count.EqualTo(3));
    Assert.That(result.Failures[0], Does.StartWith("XorSum-0 #4: ").And.Contains("OverflowException"));
    Assert.That(result.Failures[1], Is.EqualTo("XorSum-0 #5: the number 1.5 is given where the translation takes an integer Int32"));
    Assert.That(result.Failures[2], Is.EqualTo("XorSum-0 #8: the translation of XorSumInstance has no method 'unmark' of 1 arguments"));
  }

  /// <summary>The project the backend writes makes warnings errors, and the harness keeps it so.</summary>
  [Test]
  [RequiresToolchain("dotnet-sdk")]
  public void TranslationTheCompilerWarnsAbout_IsNotRun() {
    var result = this.Check(Path.Combine(Mini, "goldens"), "    Public Sub Idle()\n        Dim unused As Integer\n    End Sub\n");
    Assert.That((result.Stage, result.Passed), Is.EqualTo((KatStage.BuildFailed, 0)));
    Assert.That(result.Reason, Does.StartWith("BC42024: "));
  }

}
