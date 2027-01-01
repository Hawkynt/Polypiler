using System;
using System.Collections.Generic;
using System.Globalization;
using System.IO;
using System.Linq;
using System.Text;
using NUnit.Framework;
using Polypiler.Cli;
using Polypiler.Core.Verification.Manifests;
using Polypiler.Prototype.Testing;

namespace Polypiler.Tests.Frontends.Perl;

/// <summary>
/// The translations of every Perl frontend fixture (<c>tests/fixtures/perl/frontend</c>), recorded
/// before the frontend handed its scalars to the shared framework as variants (#1595) and changed by
/// the golden rule only: to C#, JavaScript, Python and Perl, each byte for byte with its static-typing
/// report, a refusal by its exit code and its diagnostics. One golden file per fixture holds every
/// target: a line <c>#### &lt;target&gt; &lt;file&gt; &lt;length&gt;</c> followed by exactly that many
/// characters of the generated file, or <c>#### &lt;target&gt; exit &lt;code&gt; &lt;length&gt;</c>
/// followed by the error output of a refused translation. The manifest is left out.
/// </summary>
[TestFixture]
public sealed class PerlTypingGoldenTests {

  private const string Marker = "#### ";

  private const string Report = "types.json";

  /// <summary>The fixtures.</summary>
  public static string Folder { get; } = Path.Combine(PrototypeFixture.RepositoryRoot, "tests", "fixtures", "perl", "frontend");

  /// <summary>Where the golden files are.</summary>
  private static string Root { get; } = Path.Combine(PrototypeFixture.RepositoryRoot, "tests", "fixtures", "perl", "golden", "translations");

  private static readonly string[] _targets = ["csharp", "javascript", "python", "perl"];

  /// <summary>Every fixture of the folder.</summary>
  public static IEnumerable<string> Fixtures => Directory.EnumerateFiles(Folder).Select(path => Path.GetFileName(path)).Order(StringComparer.Ordinal);

  private string _workspace = "";

  [SetUp]
  public void SetUp() {
    this._workspace = Path.Combine(Path.GetTempPath(), "polypiler-perlgolden-" + Guid.NewGuid().ToString("N"));
    Directory.CreateDirectory(this._workspace);
  }

  [TearDown]
  public void TearDown() => Directory.Delete(this._workspace, true);

  /// <summary>Every translation of a fixture, as one golden file holds them.</summary>
  private string Translations(string fixture) {
    var source = Path.Combine(Folder, fixture);
    var text = new StringBuilder();
    foreach (var target in _targets) {
      var output = Path.Combine(this._workspace, target + "-" + Guid.NewGuid().ToString("N"));
      var report = Path.Combine(this._workspace, Guid.NewGuid().ToString("N") + ".json");
      using var printed = new StringWriter();
      using var error = new StringWriter();
      var exitCode = TranslateCommand.Run([source, "--from", "perl", "--to", target, "--output", output, "--type-report", report], printed, error);
      if (exitCode != 0) {
        var errors = error.ToString().Replace(source, fixture, StringComparison.Ordinal).Replace("\r\n", "\n", StringComparison.Ordinal);
        text.Append(Marker).Append(target).Append(" exit ").Append(exitCode.ToString(CultureInfo.InvariantCulture)).Append(' ')
          .Append(errors.Length.ToString(CultureInfo.InvariantCulture)).Append('\n').Append(errors);
        continue;
      }

      var files = Directory.GetFiles(output).Where(file => Path.GetFileName(file) != Manifest.FileName).Order(StringComparer.Ordinal)
        .Select(file => (Name: Path.GetFileName(file), Content: File.ReadAllText(file)))
        .Append((Name: Report, Content: File.ReadAllText(report)));
      foreach (var (name, content) in files)
        text.Append(Marker).Append(target).Append(' ').Append(name).Append(' ')
          .Append(content.Length.ToString(CultureInfo.InvariantCulture)).Append('\n').Append(content);
    }

    return text.ToString();
  }

  private static string PathOf(string fixture) => Path.Combine(Root, fixture + ".golden");

  [TestCaseSource(nameof(Fixtures))]
  public void Translations_AreByteIdenticalToTheRecording(string fixture)
    => Assert.That(this.Translations(fixture), Is.EqualTo(File.ReadAllText(PathOf(fixture))), fixture);

  [Test]
  public void EveryFixture_HasItsGoldenFile()
    => Assert.That(Directory.EnumerateFiles(Root, "*.golden").Select(path => Path.GetFileName(path)).Order(StringComparer.Ordinal),
      Is.EqualTo(Fixtures.Select(fixture => Path.GetFileName(PathOf(fixture))).Order(StringComparer.Ordinal)));

  /// <summary>Writes the golden files from the translations of now; run by hand, never by the suite.</summary>
  [Test, Explicit("records the golden files")]
  public void Record() {
    Directory.CreateDirectory(Root);
    foreach (var fixture in Fixtures)
      File.WriteAllText(PathOf(fixture), this.Translations(fixture));
  }

}
