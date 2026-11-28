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

namespace Polypiler.Tests.Frontends.VBScript;

/// <summary>
/// The translations of every VBScript fixture (<c>tests/fixtures/vbscript</c>), recorded before the
/// frontend moved its values onto the shared framework (#1592) and changed by the golden rule only:
/// to C#, JavaScript, Python and VBScript, each byte for byte, a refusal by its exit code and its
/// diagnostics. One golden file per fixture holds every target: a line <c>#### &lt;target&gt; &lt;file&gt;
/// &lt;length&gt;</c> followed by exactly that many characters of the generated file, or <c>####
/// &lt;target&gt; exit &lt;code&gt; &lt;length&gt;</c> followed by the error output of a refused
/// translation. The manifest is left out.
/// </summary>
[TestFixture]
public sealed class VBScriptGoldenTests {

  private const string Marker = "#### ";

  /// <summary>The fixtures.</summary>
  public static string Folder { get; } = Path.Combine(PrototypeFixture.RepositoryRoot, "tests", "fixtures", "vbscript");

  /// <summary>Where the golden files are.</summary>
  private static string Root { get; } = Path.Combine(Folder, "golden");

  private static readonly string[] _targets = ["csharp", "javascript", "python", "vbscript"];

  /// <summary>Every fixture of the folder.</summary>
  public static IEnumerable<string> Fixtures => Directory.EnumerateFiles(Folder, "*.vbs").Select(path => Path.GetFileName(path)).Order(StringComparer.Ordinal);

  private string _workspace = "";

  [SetUp]
  public void SetUp() {
    this._workspace = Path.Combine(Path.GetTempPath(), "polypiler-vbsgolden-" + Guid.NewGuid().ToString("N"));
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
      using var printed = new StringWriter();
      using var error = new StringWriter();
      var exitCode = TranslateCommand.Run([source, "--from", "vbscript", "--to", target, "--output", output], printed, error);
      if (exitCode != 0) {
        var errors = error.ToString().Replace(source, fixture, StringComparison.Ordinal).Replace("\r\n", "\n", StringComparison.Ordinal);
        text.Append(Marker).Append(target).Append(" exit ").Append(exitCode.ToString(CultureInfo.InvariantCulture)).Append(' ')
          .Append(errors.Length.ToString(CultureInfo.InvariantCulture)).Append('\n').Append(errors);
        continue;
      }

      foreach (var file in Directory.GetFiles(output).Where(file => Path.GetFileName(file) != Manifest.FileName).Order(StringComparer.Ordinal)) {
        var content = File.ReadAllText(file).Replace("\r\n", "\n", StringComparison.Ordinal);
        text.Append(Marker).Append(target).Append(' ').Append(Path.GetFileName(file)).Append(' ')
          .Append(content.Length.ToString(CultureInfo.InvariantCulture)).Append('\n').Append(content);
      }
    }

    return text.ToString();
  }

  private static string PathOf(string fixture) => Path.Combine(Root, Path.GetFileNameWithoutExtension(fixture) + ".golden");

  [TestCaseSource(nameof(Fixtures))]
  public void Translations_AreByteIdenticalToTheRecording(string fixture)
    => Assert.That(this.Translations(fixture), Is.EqualTo(File.ReadAllText(PathOf(fixture)).Replace("\r\n", "\n", StringComparison.Ordinal)), fixture);

  [Test]
  public void EveryFixture_HasItsGoldenFile()
    => Assert.That(Directory.EnumerateFiles(Root, "*.golden").Select(path => Path.GetFileName(path)).Order(StringComparer.Ordinal),
      Is.EqualTo(Fixtures.Select(fixture => Path.GetFileName(PathOf(fixture)))));

  /// <summary>Writes the golden files from the translations of now; run by hand, never by the suite.</summary>
  [Test, Explicit("records the golden files")]
  public void Record() {
    Directory.CreateDirectory(Root);
    foreach (var fixture in Fixtures)
      File.WriteAllText(PathOf(fixture), this.Translations(fixture));
  }

}
