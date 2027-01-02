using System;
using System.IO;
using System.Linq;
using NUnit.Framework;
using Polypiler.Cli;
using Polypiler.Core;
using Polypiler.Core.Verification.Manifests;

namespace Polypiler.Tests.Cli;

/// <summary><c>translate</c> of several files and of folders (#4569).</summary>
[TestFixture]
public sealed class TranslateFolderTests {

  private const string A = "public static class A { public static int F() => B.N; }";
  private const string B = "public static class B { public const int N = 7; }";

  private string _directory = "";

  [SetUp]
  public void CreateWorkingDirectory() => this._directory = SourceFolder.RealPath(Directory.CreateTempSubdirectory("polypiler-folders-").FullName);

  [TearDown]
  public void DeleteWorkingDirectory() => Directory.Delete(this._directory, true);

  private string At(string path) => Path.Combine(this._directory, path);

  private void Write(string path, string text) {
    Directory.CreateDirectory(Path.GetDirectoryName(this.At(path))!);
    File.WriteAllText(this.At(path), text);
  }

  private (int ExitCode, string Error) Translate(string[] operands, string output, params string[] options) {
    using var written = new StringWriter();
    using var error = new StringWriter();
    string[] languages = options.Contains("--from") ? [] : ["--from", "csharp", "--to", "javascript"];
    var exitCode = Program.Run(["translate", .. operands, .. languages, "--output", output, .. options], written, error, Program.CreateRegistry(), this._directory);
    return (exitCode, error.ToString());
  }

  private void Succeeds(string[] operands, string output, params string[] options)
    => Assert.That(this.Translate(operands, output, options), Is.EqualTo(((int)ExitCode.Success, "")));

  /// <summary>Every file of an output directory with its text.</summary>
  private (string Name, string Text)[] Output(string directory)
    => [.. Directory.EnumerateFiles(this.At(directory)).Order(StringComparer.Ordinal).Select(file => (Path.GetFileName(file), File.ReadAllText(file)))];

  private Manifest Read(string directory) {
    var bag = new DiagnosticBag();
    var manifest = ManifestReader.Read(Path.Combine(this.At(directory), Manifest.FileName), bag);
    Assert.That(bag.Items, Is.Empty);
    return manifest!;
  }

  private void Refuses((int ExitCode, string Error) result, ExitCode code, string message) {
    Assert.That((result.ExitCode, result.Error), Is.EqualTo(((int)code, message + Environment.NewLine + "polypiler: 1 error(s), 0 warning(s)" + Environment.NewLine)));
    Assert.That(Directory.Exists(this.At("out")), Is.False, "nothing is written");
  }

  [Test]
  public void AFolder_IsOneModule_AndEveryInputIsInTheManifest() {
    this.Write("p/A.cs", A);
    this.Write("p/deep/B.cs", B);
    this.Succeeds(["p"], "out");
    var manifest = this.Read("out");
    Assert.That(manifest.Inputs, Is.EqualTo(new[] {
      new ManifestInput("../p/A.cs", ManifestWriter.Sha256(File.ReadAllBytes(this.At("p/A.cs"))), null),
      new ManifestInput("../p/deep/B.cs", ManifestWriter.Sha256(File.ReadAllBytes(this.At("p/deep/B.cs"))), null)
    }));
    Assert.That(manifest.Command, Is.EqualTo(new[] { "translate", "../p/A.cs", "../p/deep/B.cs", "--from", "csharp", "--to", "javascript", "--output", "." }));
    Assert.That(manifest.Outputs.Select(output => output.Path), Is.EqualTo(new[] { "A.mjs" }));
  }

  /// <summary>Test design 2: a folder with one file is that file, and a file named twice is read once.</summary>
  [Test]
  public void AFolderOfOneFile_AndAFileNamedTwice_AreTheFileAlone() {
    this.Write("p/B.cs", "public static class B { public static int N() => 7; }");
    this.Succeeds(["p/B.cs"], "alone");
    this.Succeeds(["p"], "folder");
    this.Succeeds(["p/B.cs", "./p/../p/B.cs"], "twice");
    Assert.That(this.Output("folder"), Is.EqualTo(this.Output("alone")));
    Assert.That(this.Output("twice"), Is.EqualTo(this.Output("alone")));
  }

  /// <summary>Test design 3: neither the order of the operands nor how they are spelled reaches the output.</summary>
  [Test]
  public void OrderAndSpellingOfTheOperands_DoNotShow() {
    this.Write("p/A.cs", A);
    this.Write("p/B.cs", B);
    this.Succeeds(["p"], "folder");
    this.Succeeds(["p/B.cs", this.At("p/A.cs")], "files");
    this.Succeeds([this.At("p"), "p/A.cs"], "both");
    Assert.That(this.Output("files"), Is.EqualTo(this.Output("folder")));
    Assert.That(this.Output("both"), Is.EqualTo(this.Output("folder")));
  }

  [Test]
  public void TheRecordedCommand_WritesTheSameOutputAgain() {
    this.Write("p/A.cs", "public static class A { public static int F(List<int> a) => a.Count + B.N; }");
    this.Write("p/B.cs", B);
    this.Write("p/x/C.cs", "nothing of C#");
    this.Succeeds(["p"], "out", "--implicit-usings", "--exclude", "x");
    var before = this.Output("out");
    var command = this.Read("out").Command;
    Assert.That(command.Skip(9), Is.EqualTo(new[] { "--implicit-usings" }));
    using var output = new StringWriter();
    using var error = new StringWriter();
    Assert.That(Program.Run([.. command], output, error, Program.CreateRegistry(), this.At("out")), Is.Zero, error.ToString());
    Assert.That(this.Output("out"), Is.EqualTo(before));
  }

  /// <summary>The output directory in the folder holds no sources, or the second run would read what the first wrote.</summary>
  [Test]
  public void TheOutputDirectoryInTheFolder_IsLeftOut() {
    this.Write("A.cs", A);
    this.Write("B.cs", B);
    this.Succeeds(["."], "out/", "--from", "csharp", "--to", "csharp");
    var before = this.Output("out");
    this.Succeeds(["."], "out/", "--from", "csharp", "--to", "csharp");
    Assert.That(this.Output("out"), Is.EqualTo(before));
  }

  [Test]
  public void WithoutTheImplicitUsings_AFileThatNeedsThem_IsInvalid() {
    this.Write("p/A.cs", "public static class A { public static int F(List<int> a) => a.Count; }");
    var (exitCode, error) = this.Translate(["p"], "out");
    Assert.That((exitCode, error), Is.EqualTo(((int)ExitCode.InvalidSource, error)));
    Assert.That(error, Does.StartWith("p/A.cs(1,"));
  }

  [Test]
  public void ImplicitUsings_BelongToCSharp() {
    this.Write("a.js", "");
    Refuses(this.Translate(["a.js"], "out", "--from", "javascript", "--to", "csharp", "--implicit-usings"), ExitCode.UsageError,
      "polypiler: error PLY0003: the option '--implicit-usings' does not apply to the source language 'javascript'");
  }

  /// <summary>Test design 4: a language of one file names the second, and writes nothing.</summary>
  [Test]
  public void ASecondFile_ForALanguageOfOne_IsRefusedByName() {
    this.Write("p/b.js", "");
    this.Write("p/a.mjs", "");
    Refuses(this.Translate(["p"], "out", "--from", "javascript", "--to", "csharp"), ExitCode.UsageError,
      "polypiler: error PLY0003: the source language 'javascript' takes one file; 'p/b.js' is given beside 'p/a.mjs'");
  }

  [Test]
  public void AFolderWithoutSources_NamesTheExtensions() {
    this.Write("p/readme.txt", "x");
    Refuses(this.Translate(["p"], "out", "--from", "javascript", "--to", "csharp"), ExitCode.EnvironmentError,
      "polypiler: error PLY0004: folder 'p' has no source file; looked for .js, .mjs, .cjs");
  }

  [TestCase("absent.cs")]
  [TestCase("")]
  public void AnInputThatIsNotThere_IsUnreadable(string missing) {
    this.Write("A.cs", A);
    Refuses(this.Translate(["A.cs", missing], "out"), ExitCode.EnvironmentError, $"polypiler: error PLY0004: input '{missing}' does not exist or is not readable");
  }

  /// <summary>Unix only, for the permission bits; root reads everything.</summary>
  [Test, Platform(Exclude = "Win"), System.Runtime.Versioning.UnsupportedOSPlatform("windows")]
  public void WhatMayNotBeRead_InAFolder_IsNamed() {
    if (Environment.UserName == "root")
      Assert.Ignore("root may read every file");

    this.Write("p/A.cs", A);
    File.SetUnixFileMode(this.At("p/A.cs"), UnixFileMode.None);
    Refuses(this.Translate(["p"], "out"), ExitCode.EnvironmentError, "polypiler: error PLY0004: input 'p/A.cs' does not exist or is not readable");

    var closed = this.At("p");
    File.SetUnixFileMode(closed, UnixFileMode.None);
    try {
      Refuses(this.Translate(["p"], "out"), ExitCode.EnvironmentError, "polypiler: error PLY0004: input 'p' does not exist or is not readable");
    } finally {
      File.SetUnixFileMode(closed, UnixFileMode.UserRead | UnixFileMode.UserWrite | UnixFileMode.UserExecute);
    }
  }

  /// <summary>A diagnostic, a note and the dump of the IR of several files are about the file or about the module.</summary>
  [Test]
  public void SeveralFiles_AreNamedByTheModule() {
    this.Write("p/A.cs", "public static class A { public static string F(double x) => x.ToString() + B.N; }");
    this.Write("p/B.cs", B);
    var (exitCode, error) = this.Translate(["p"], "out", "--dump-ir");
    Assert.That((exitCode, error), Is.EqualTo((0, error)));
    Assert.That(error, Does.StartWith("A: note "));
    Assert.That(File.Exists(this.At("out/A.ir.txt")), Is.True);
  }

  [Test]
  public void KotlinFiles_AreOneModule() {
    this.Write("k/Size.kt", "package p\nclass Size(val w: Int, val h: Int) { fun area(): Int = w * h }");
    this.Write("k/Main.kt", "package p\nenum class Color { RED, GREEN }\nfun f(a: Int): Int {\n  val m = HashMap<Color, Int>()\n  m[Color.GREEN] = Size(a, 2).area()\n  var t = 0\n  for (v in m.values) t += v\n  return t\n}");
    var (exitCode, error) = this.Translate(["k"], "out", "--from", "kotlin", "--to", "csharp");
    Assert.That((exitCode, error), Is.EqualTo((0, error)));
    Assert.That(error, Does.StartWith("Main: note "));
    Assert.That(this.Read("out").Inputs.Select(input => input.Path), Is.EqualTo(new[] { "../k/Main.kt", "../k/Size.kt" }));
  }

  /// <summary>The licence of the output is that of every input: joined when they differ, unknown when one has none.</summary>
  [TestCase("MIT", "MIT", "MIT")]
  [TestCase("MIT", "Apache-2.0", "MIT AND Apache-2.0")]
  [TestCase("MIT", "MIT OR Apache-2.0", "MIT AND (MIT OR Apache-2.0)")]
  [TestCase("MIT", null, "NOASSERTION")]
  public void TheLicences_OfTheInputs_AreJoined(string first, string? second, string expected) {
    this.Write("p/A.cs", $"// SPDX-License-Identifier: {first}\n{A}");
    this.Write("p/B.cs", (second is null ? "" : $"// SPDX-License-Identifier: {second}\n") + B);
    this.Succeeds(["p"], "out");
    Assert.That(this.Read("out").Licensing.OutputLicence, Is.EqualTo(expected));
  }

}
