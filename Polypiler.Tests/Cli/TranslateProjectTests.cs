using System;
using System.IO;
using System.Linq;
using NUnit.Framework;
using Polypiler.Cli;
using Polypiler.Core;
using Polypiler.Core.Verification.Manifests;

namespace Polypiler.Tests.Cli;

/// <summary><c>translate</c> of a C# project, and of what <c>--entry</c> names (#4570).</summary>
[TestFixture]
public sealed class TranslateProjectTests {

  private const string Sdk = "<Project Sdk=\"Microsoft.NET.Sdk\"><PropertyGroup><TargetFramework>net10.0</TargetFramework><ImplicitUsings>enable</ImplicitUsings></PropertyGroup>";

  private string _directory = "";

  [SetUp]
  public void CreateWorkingDirectory() {
    this._directory = SourceFolder.RealPath(Directory.CreateTempSubdirectory("polypiler-projects-").FullName);
    this.Write("a/A.csproj", Sdk + "<ItemGroup><ProjectReference Include=\"..\\b\\B.csproj\"/></ItemGroup></Project>");
    this.Write("a/A.cs", "public static class A { public static int F() => Math.Max(B.N, 2); }");
    this.Write("a/Bad.cs", "public static class Bad { public static object F(dynamic d) => d; }");
    this.Write("b/B.csproj", Sdk + "</Project>");
    this.Write("b/B.cs", "public static class B { public const int N = 7; }");
  }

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

  private void Refuses((int ExitCode, string Error) result, ExitCode code, string message) {
    Assert.That((result.ExitCode, result.Error.Split(Environment.NewLine)[0]), Is.EqualTo(((int)code, message)));
    Assert.That(Directory.Exists(this.At("out")), Is.False, "nothing is written");
  }

  private Manifest Read(string directory) {
    var manifest = ManifestReader.Read(Path.Combine(this.At(directory), Manifest.FileName), new DiagnosticBag());
    return manifest!;
  }

  /// <summary>The manifest has the project files and the sources the entry needs, and its command writes the same output again.</summary>
  [Test]
  public void AProject_IsTranslatedFromItsEntry_AndAgainByItsManifest() {
    Assert.That(this.Translate(["a/A.csproj"], "out", "--entry", "A"), Is.EqualTo((0, "")));
    var manifest = this.Read("out");
    Assert.That(manifest.Inputs.Select(input => input.Path), Is.EquivalentTo(new[] { "../a/A.csproj", "../b/B.csproj", "../a/A.cs", "../b/B.cs" }));
    Assert.That(manifest.Command, Is.EqualTo(new[] { "translate", "../a/A.csproj", "--from", "csharp", "--to", "javascript", "--output", ".", "--entry", "A" }));

    using var written = new StringWriter();
    using var error = new StringWriter();
    var script = File.ReadAllText(this.At("out/A.mjs"));
    File.Delete(this.At("out/A.mjs"));
    Assert.That(Program.Run([.. manifest.Command], written, error, Program.CreateRegistry(), this.At("out")), Is.Zero, error.ToString());
    Assert.That(File.ReadAllText(this.At("out/A.mjs")), Is.EqualTo(script));
  }

  [Test]
  public void WithoutAnEntry_EverythingIsTranslated() {
    File.Delete(this.At("a/Bad.cs"));
    Assert.That(this.Translate(["a/A.csproj"], "out"), Is.EqualTo((0, "")));
    Assert.That(this.Read("out").Inputs, Has.Count.EqualTo(4));
  }

  /// <summary>An entry of files or a folder; the files it does not need are no inputs.</summary>
  [Test]
  public void AnEntry_IsTakenFromFilesToo() {
    Assert.That(this.Translate(["a", "b"], "out", "--implicit-usings", "--entry", "B", "--entry", "A.F"), Is.EqualTo((0, "")));
    var manifest = this.Read("out");
    Assert.That(manifest.Inputs.Select(input => input.Path), Is.EqualTo(new[] { "../a/A.cs", "../b/B.cs" }));
    Assert.That(manifest.Command, Is.SupersetOf(new[] { "--entry", "B,A.F" }));
    Assert.That(manifest.Outputs.Select(output => output.Path), Is.EqualTo(new[] { "B.mjs" }));
  }

  [Test]
  public void ACommandLineThatSaysMoreThanTheProject_IsRefused() {
    this.Refuses(this.Translate(["a/A.csproj", "b/B.cs"], "out"), ExitCode.UsageError, "polypiler: error PLY0003: a project is translated alone; 'b/B.cs' is given beside 'a/A.csproj'");
    this.Refuses(this.Translate(["a/A.csproj", "b/B.csproj"], "out"), ExitCode.UsageError, "polypiler: error PLY0003: a project is translated alone; 'b/B.csproj' is given beside 'a/A.csproj'");
    this.Refuses(this.Translate(["a/A.csproj"], "out", "--implicit-usings"), ExitCode.UsageError, "polypiler: error PLY0003: the option '--implicit-usings' does not apply to a project, which says so itself");
    this.Refuses(this.Translate(["a/A.csproj"], "out", "--exclude", "x"), ExitCode.UsageError, "polypiler: error PLY0003: the option '--exclude' does not apply to a project, which says so itself");
    this.Refuses(this.Translate(["a/A.csproj"], "out", "--entry", "Z"), ExitCode.UsageError, "polypiler: error PLY0003: the entry 'Z' names no type and no member of the C# files");
    this.Refuses(this.Translate(["a/A.csproj"], "out", "--entry", " "), ExitCode.UsageError, "polypiler: error PLY0003: the option '--entry' names no type");
    this.Refuses(this.Translate(["a/A.cs"], "out", "--from", "javascript", "--to", "csharp", "--entry", "A"), ExitCode.UsageError, "polypiler: error PLY0003: the option '--entry' does not apply to the source language 'javascript'");
  }

  /// <summary>Test design 4: a project that is not there, one that names what is not, and one that is not understood.</summary>
  [Test]
  public void AProjectThatIsNotRead_IsRefusedByName() {
    this.Refuses(this.Translate(["no.csproj"], "out"), ExitCode.EnvironmentError, "polypiler: error PLY0004: input 'no.csproj' does not exist or is not readable");
    this.Write("c/C.csproj", Sdk + "\n<ItemGroup><ProjectReference Include=\"../d/D.csproj\"/></ItemGroup></Project>");
    this.Refuses(this.Translate(["c/C.csproj"], "out"), ExitCode.InvalidSource, "c/C.csproj(2,13): error PLY1006: the referenced project 'd/D.csproj' is not there");
    this.Write("d/D.csproj", Sdk + "\n<PropertyGroup Condition=\"Exists('x')\"/></Project>");
    this.Refuses(this.Translate(["d/D.csproj"], "out"), ExitCode.UnsupportedConstruct, "d/D.csproj(2,16): error PLY1005: not understood in a C# project: the condition \"Exists('x')\"");
  }

  /// <summary>A project file the one given needs and nobody may read.</summary>
  [Test]
  public void AReferenceThatMayNotBeRead_IsUnreadable() {
    if (OperatingSystem.IsWindows() || Environment.IsPrivilegedProcess) {
      Assert.Ignore("nothing keeps this user from reading a file");
      return;
    }

    File.SetUnixFileMode(this.At("b/B.csproj"), UnixFileMode.None);
    var (exitCode, error) = this.Translate(["a/A.csproj"], "out");
    Assert.That(exitCode, Is.EqualTo((int)ExitCode.EnvironmentError));
    Assert.That(error, Does.Contain("PLY0004"));
  }

}
