using System;
using System.Collections.Generic;
using System.IO;
using System.Linq;
using System.Text.RegularExpressions;
using System.Threading.Tasks;
using NUnit.Framework;
using Polypiler.Backends.Testing;
using Polypiler.Core.Frontends.Kotlin;
using Polypiler.Core.IR;
using Polypiler.Core.Optimize;
using Polypiler.Core.Recognize;
using Polypiler.Kotlin.Testing;
using Polypiler.Prototype.Testing;
using Polypiler.Tests.Acceptance.Infra;
using Polypiler.Tests.Support;

namespace Polypiler.Tests.Acceptance.Kotlin;

/// <summary>
/// Real Kotlin against <c>kotlinc</c>: the files of MediaDroid's player the frontend translates
/// (<c>mediadroid.kotlin.player</c> of <c>tooling/corpus/corpus.yaml</c>), each compiled together with
/// its driver of <c>tests/fixtures/kotlin/corpus</c>. Every call of a driver has one outcome in the
/// recording the pinned <c>kotlinc</c> made of the file and the driver, in the interpreter of the
/// imported IR and in the C# the C# backend writes from it, built by the C# compiler. The corpus layer
/// holds the recordings, which only the recorder below - with the corpus and <c>kotlinc</c> both at
/// hand - writes.
/// </summary>
[TestFixture]
public sealed class KotlinCorpusTests {

  /// <summary>The files, by the name of the Kotlin file without the extension.</summary>
  public static readonly string[] Files = ["LoadBudget", "LoudnessCurve", "FrameStep", "RefreshPeriod", "Ewa", "FramePacer", "PicturePlacement", "SubtitleLook",
    "ReadBackDemand", "YuvMatrix", "PresentQueue", "PlaybackState", "VideoFormat", "WallMode",
    "MediaRequest", "PlaybackReport", "BlendTimeline", "NeuralUpscaling", "PictureFit", "BurnInDrift",
    "PlayStart", "ProgramStream", "ReadbackRing", "Secrets", "VideoOutput"];

  private const string Fixture = "mediadroid.kotlin.player";

  private static readonly string Directory = Path.Combine(PrototypeFixture.RepositoryRoot, "tests", "fixtures", "kotlin", "corpus");

  private static string RecordingOf(string file) => Path.Combine(Directory, "golden", file + ".recorded.txt");

  /// <summary>
  /// The pinned file and its driver as one source: the file's package, the imports of both, the
  /// declarations of the file, then those of the driver.
  /// </summary>
  public static string Combined(string file) {
    var original = File.ReadAllText(Source(file)).ReplaceLineEndings("\n");
    var driver = File.ReadAllText(Path.Combine(Directory, file + "Driver.kt")).ReplaceLineEndings("\n").Split('\n');
    var imports = driver.Where(line => line.StartsWith("import ", StringComparison.Ordinal));
    var body = driver.Where(line => !line.StartsWith("import ", StringComparison.Ordinal) && !line.StartsWith("package ", StringComparison.Ordinal));
    var package = Regex.Match(original, @"^package [^\n]*\n", RegexOptions.Multiline);
    var at = package.Index + package.Length;
    return original[..at] + string.Concat(imports.Select(line => line + "\n")) + original[at..] + "\n" + string.Join("\n", body);
  }

  /// <summary>The pinned file of a name: the one file of the fixture's repository at its pin with the name.</summary>
  private static string Source(string file) {
    var root = Path.GetDirectoryName(CorpusFixture.Open(Fixture))!;
    while (!Path.GetFileName(root).Contains('@', StringComparison.Ordinal))
      root = Path.GetDirectoryName(root)!;

    return System.IO.Directory.EnumerateFiles(root, file + ".kt", SearchOption.AllDirectories).Single();
  }

  /// <summary>The names of the functions the driver declares, which are the ones called.</summary>
  private static HashSet<string> DriverFunctions(string file)
    => Regex.Matches(File.ReadAllText(Path.Combine(Directory, file + "Driver.kt")), @"^fun (\w+)\(", RegexOptions.Multiline).Select(match => match.Groups[1].Value).ToHashSet(StringComparer.Ordinal);

  private static (IrModule Module, IReadOnlyList<PrototypeCall> Calls) Import(string file) {
    var result = KotlinFrontend.Import(file + ".kt", Combined(file));
    var module = result.Module ?? throw new AssertionException(string.Join(Environment.NewLine, result.Diagnostics));
    var only = DriverFunctions(file);
    // Only the driver's functions are called: a function of the file may take what no call can write, a list or a lambda.
    return (module, KotlinFixture.Cases(module, function => only.Contains(function.Name)));
  }

  /// <summary>
  /// The interpreter and the C# backend do what <c>kotlinc</c> recorded for every call of the driver. It
  /// needs the imported corpus, which the job layer-corpus of ci.yml has and the fast tier does not.
  /// </summary>
  [TestCaseSource(nameof(Files)), Layer("corpus"), Category("EndToEnd")]
  public void TheTranslatedFile_DoesWhatKotlincDid(string file) {
    var (module, calls) = Import(file);
    var recorded = File.ReadAllLines(RecordingOf(file));
    var optimized = Optimizer.Run(module, new OptimizerOptions { Target = RuleTarget.Neutral }).Module;
    var build = GeneratedCSharp.Compile(LegalizedCSharp.Emit(optimized).Single().Content, false);
    var mismatches = new List<string>();
    for (var index = 0; index < calls.Count; ++index) {
      var expected = KotlinFixture.Line(calls[index], build.Outcome(calls[index]));
      var interpreted = KotlinFixture.Interpreted(module, calls[index]);
      if (index >= recorded.Length || recorded[index] != expected || recorded[index] != interpreted)
        mismatches.Add($"kotlinc {(index < recorded.Length ? recorded[index] : "nothing")}; C# {expected}; interpreter {interpreted}");
    }

    TestContext.Out.WriteLine($"{file}: {calls.Count} calls, {mismatches.Count} mismatches");
    Assert.Multiple(() => {
      Assert.That(calls, Has.Count.EqualTo(recorded.Length).And.Count.GreaterThan(0));
      Assert.That(mismatches.Take(30), Is.Empty, $"{mismatches.Count} of {calls.Count} calls differ");
    });
  }

  /// <summary>
  /// Writes the recordings: what the pinned <c>kotlinc</c> and JDK do with the file and its driver.
  /// Run by hand after a driver changed, with the corpus imported; no CI job has both.
  /// </summary>
  [TestCaseSource(nameof(Files)), Explicit("writes the recordings"), Layer("jvm"), Category("EndToEnd")]
  [RequiresToolchain("kotlinc"), RequiresToolchain("jdk")]
  public async Task Record(string file) {
    var (module, calls) = Import(file);
    var package = Regex.Match(Combined(file), @"^package ([\w.]+)", RegexOptions.Multiline).Groups[1].Value;
    var unit = new KotlinUnit(Combined(file), package, module, KotlinFixture.NamesOf(module)) { Only = calls.Select(call => call.Method).ToHashSet(StringComparer.Ordinal) };
    var jar = await KotlinDriver.BuildAsync([unit]);
    var outcomes = await KotlinDriver.OutcomesAsync(jar, package, calls);
    File.WriteAllLines(RecordingOf(file), calls.Select((call, index) => KotlinFixture.Line(call, outcomes[index])));
  }

}
