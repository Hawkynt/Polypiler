using System;
using System.Collections.Generic;
using System.IO;
using System.Linq;
using System.Text;
using NUnit.Framework;
using Polypiler.Cli;
using Polypiler.Prototype.Testing;

namespace Polypiler.Tests.Frontends.Python;

/// <summary>
/// The translations of the Python fixtures, held to the ones recorded before the migration of #1594:
/// a value of several types became a variant the shared framework types, and every fixture of only
/// static values must translate to the very same C#, JavaScript and Python as before, with the type
/// report it had.
/// </summary>
[TestFixture]
public sealed class PythonTranslationGoldenTests {

  private static readonly string Fixtures = Path.Combine(PrototypeFixture.RepositoryRoot, "tests", "fixtures", "prototype", "python");

  private static readonly string Goldens = Path.Combine(PrototypeFixture.RepositoryRoot, "tests", "fixtures", "python", "golden", "translations");

  private static readonly string[] Targets = ["csharp", "javascript", "python"];

  /// <summary>The fixtures a translation starts from: every module but the oracle and the library <c>modules.py</c> imports.</summary>
  private static IEnumerable<string> FixtureNames()
    => Directory.GetFiles(Fixtures, "*.py").Select(Path.GetFileNameWithoutExtension).OfType<string>()
      .Where(name => name is not ("oracle" or "helpers_lib")).Order(StringComparer.Ordinal);

  private static IEnumerable<TestCaseData> Cases()
    => FixtureNames().SelectMany(name => Targets.Select(target => new TestCaseData(name, target).SetName($"{name}_To_{target}_IsTheRecordedTranslation")));

  private static string GoldenOf(string name, string target) => Path.Combine(Goldens, $"{name}.{target}.golden");

  /// <summary>Every file the translation writes, in the order of their paths, each under a line naming it, and the type report last.</summary>
  private static string Translation(string name, string target) {
    var directory = Directory.CreateTempSubdirectory("polypiler-python-golden-").FullName;
    try {
      var output = Path.Combine(directory, "out");
      var report = Path.Combine(directory, "types.json");
      using var standard = new StringWriter();
      using var error = new StringWriter();
      var source = Path.Combine(Fixtures, name + ".py");
      var exitCode = Program.Run(["translate", source, "--from", "python", "--to", target, "--output", output, "--type-report", report], standard, error);
      Assert.That(exitCode, Is.Zero, error.ToString());
      var text = new StringBuilder();
      foreach (var file in Directory.GetFiles(output, "*", SearchOption.AllDirectories).Select(path => Path.GetRelativePath(output, path).Replace('\\', '/')).Order(StringComparer.Ordinal))
        text.Append("=== ").Append(file).Append('\n').Append(File.ReadAllText(Path.Combine(output, file)).ReplaceLineEndings("\n"));

      // The manifest names the source relative to the output directory, which depends on where the
      // checkout and the temporary directory are; the recording names it by its file name. A path
      // with a space is quoted in the build line, written \"…\" in the JSON; one without is not.
      var path = TranslateCommand.InputPath(output, source);
      return text.Append("=== type report\n").Append(File.ReadAllText(report).ReplaceLineEndings("\n")).ToString()
        .Replace($"\\\"{path}\\\"", $"{name}.py", StringComparison.Ordinal)
        .Replace($"translate {path} ", $"translate {name}.py ", StringComparison.Ordinal)
        .Replace($"\"{path}\"", $"\"{name}.py\"", StringComparison.Ordinal);
    } finally {
      Directory.Delete(directory, true);
    }
  }

  [TestCaseSource(nameof(Cases)), Category("Slow")]
  public void EveryFixture_TranslatesAsRecorded(string name, string target)
    => Assert.That(Translation(name, target), Is.EqualTo(File.ReadAllText(GoldenOf(name, target)).ReplaceLineEndings("\n")));

  /// <summary>Every recorded translation belongs to a fixture and a target.</summary>
  [Test]
  public void EveryRecordedTranslation_HasItsFixture()
    => Assert.That(Directory.GetFiles(Goldens).Select(Path.GetFileName).Order(StringComparer.Ordinal),
      Is.EqualTo(FixtureNames().SelectMany(name => Targets.Select(target => Path.GetFileName(GoldenOf(name, target)))).Order(StringComparer.Ordinal)));

  /// <summary>Writes the translations of the frontend of now; run by hand, never by the suite.</summary>
  [Test, Explicit("records the translation goldens")]
  public void Record() {
    Directory.CreateDirectory(Goldens);
    foreach (var name in FixtureNames())
      foreach (var target in Targets)
        File.WriteAllText(GoldenOf(name, target), Translation(name, target));
  }

}
