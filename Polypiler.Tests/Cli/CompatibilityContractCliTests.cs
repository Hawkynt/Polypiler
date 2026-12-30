using System;
using System.IO;
using System.Linq;
using System.Text.Json.Nodes;
using NUnit.Framework;
using Polypiler.Cli;
using Polypiler.Core;
using Polypiler.Core.IR;
using Polypiler.Core.Verification.Manifests;
using Polypiler.Prototype.Testing;

namespace Polypiler.Tests.Cli;

/// <summary>
/// The compatibility contract of a translation (ADR 0014, #1999 step 3): the default of each source
/// language, <c>--compat</c> and <c>--float</c> over it, and its record in the manifest.
/// </summary>
[TestFixture]
public sealed class CompatibilityContractCliTests {

  private const string Method = "public static double F(double x) => x * 2.0;";

  private string _directory = "";

  [SetUp]
  public void CreateWorkingDirectory() {
    this._directory = Path.Combine(Path.GetTempPath(), "polypiler-" + Guid.NewGuid().ToString("N"));
    Directory.CreateDirectory(this._directory);
  }

  [TearDown]
  public void DeleteWorkingDirectory() => Directory.Delete(this._directory, true);

  /// <summary>Translates a C# method to C#; the exit code and the compatibility section of the manifest.</summary>
  private (int ExitCode, JsonNode? Compatibility) Translate(params string[] further) {
    var source = Path.Combine(this._directory, "Snippet.cs");
    File.WriteAllText(source, PrototypeFixture.Wrap(Method));
    var output = Path.Combine(this._directory, "out");
    using var standard = new StringWriter();
    using var error = new StringWriter();
    var exitCode = Program.Run(["translate", source, "--from", "csharp", "--to", "csharp", "--output", output, .. further], standard, error);
    var manifest = JsonNode.Parse(File.ReadAllText(Path.Combine(output, Manifest.FileName)))!;
    return (exitCode, manifest["compatibility"]);
  }

  /// <summary>Every source language reads a high-level language whose definition says nothing of access widths: each defaults to <c>semantic</c>.</summary>
  [Test]
  public void EverySourceLanguage_DefaultsToSemantic() {
    var defaults = TranslateCommand.SourceContracts;
    Assert.That(defaults.Keys, Is.SupersetOf(new[] { "batch", "csharp", "javascript", "perl", "python", "rust", "vbscript" }));
    Assert.That(defaults.Values, Has.All.SameAs(CompatibilityContract.Semantic));
  }

  [Test]
  public void ByDefault_TheManifestRecordsTheSourceDefault() {
    var (exitCode, compatibility) = this.Translate();
    Assert.That(exitCode, Is.EqualTo((int)ExitCode.Success));
    Assert.That(compatibility!["level"]!.GetValue<string>(), Is.EqualTo("semantic"));
    Assert.That(compatibility["floatingPoint"]!.GetValue<string>(), Is.EqualTo("accurate"));
    Assert.That(compatibility["kept"]!.AsArray().Select(name => name!.GetValue<string>()),
      Is.EqualTo(new[] { "results", "traps", "memoryAtEffects", "externalEffects", "floatingPoint" }));
  }

  /// <summary><c>--compat</c> overrides the default of the source language, <c>--float</c> sets the floating-point profile of the contract.</summary>
  [TestCase("hardware", "strict")]
  [TestCase("semantic", "strict")]
  [TestCase("hardware", "accurate")]
  public void CompatAndFloat_AreRecorded(string level, string floating) {
    var (exitCode, compatibility) = this.Translate("--compat", level, "--float", floating);
    Assert.That(exitCode, Is.EqualTo((int)ExitCode.Success));
    Assert.That((compatibility!["level"]!.GetValue<string>(), compatibility["floatingPoint"]!.GetValue<string>()), Is.EqualTo((level, floating)));
    Assert.That(compatibility["kept"]!.AsArray().Any(name => name!.GetValue<string>() == "accessWidths"), Is.EqualTo(level == "hardware"));
  }

}
