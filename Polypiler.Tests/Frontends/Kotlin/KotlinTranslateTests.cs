using System;
using System.IO;
using NUnit.Framework;
using Polypiler.Cli;
using Polypiler.Core;
using Polypiler.Core.Frontends.Kotlin;

namespace Polypiler.Tests.Frontends.Kotlin;

/// <summary>The command line with <c>--from kotlin</c>: one file, and several with <c>--kotlin-with</c> (#2364).</summary>
[TestFixture]
public sealed class KotlinTranslateTests {

  private string _directory = "";
  private string _out = "";

  [SetUp]
  public void CreateWorkingDirectory() {
    this._directory = Path.Combine(Path.GetTempPath(), "polypiler-kotlin-cli-" + Guid.NewGuid().ToString("N"));
    this._out = Path.Combine(this._directory, "out");
    Directory.CreateDirectory(this._directory);
  }

  [TearDown]
  public void DeleteWorkingDirectory() {
    if (Directory.Exists(this._directory))
      Directory.Delete(this._directory, true);
  }

  private static (int ExitCode, string Output, string Error) Invoke(params string[] arguments) {
    using var output = new StringWriter();
    using var error = new StringWriter();
    var exitCode = Program.Run(arguments, output, error);
    return (exitCode, output.ToString(), error.ToString());
  }

  private string Source(string name, string text) {
    var path = Path.Combine(this._directory, name);
    File.WriteAllText(path, text);
    return path;
  }

  [Test]
  public void FilesTranslatedTogether_AreOneModule() {
    var main = this.Source("Main.kt", "package p\nfun area(w: Int): Int = Size(w, 2).area()");
    var size = this.Source("Size.kt", "package p\nclass Size(val w: Int, val h: Int) { fun area(): Int = w * h }");
    var limits = this.Source("Limits.kt", "package p\nconst val LIMIT = 4");
    var (exitCode, output, error) = Invoke("translate", main, "--kotlin-with", size, "--kotlin-with", limits, "--from", "kotlin", "--to", "csharp", "--output", this._out);
    Assert.That((exitCode, error), Is.EqualTo(((int)ExitCode.Success, "")));
    Assert.That(output, Does.Contain("Main.cs"));
    Assert.That(File.ReadAllText(Path.Combine(this._out, "Main.cs")), Does.Contain("class Size").And.Contain("LIMIT"));
  }

  /// <summary>A HashMap of enum keys whose order the file reads keeps the order of insertion, one the JVM allows: the import notes it and the file's header names it (#2777).</summary>
  [Test]
  public void TheOrderOfIdentityHashes_IsNoted() {
    var main = this.Source("Main.kt", "package p\nenum class Color { RED, GREEN }\nfun f(a: Int): Int {\n  val m = HashMap<Color, Int>()\n  m[Color.GREEN] = a\n  var t = 0\n  for (v in m.values) t += v\n  return t\n}");
    var (exitCode, _, error) = Invoke("translate", main, "--from", "kotlin", "--to", "csharp", "--output", this._out);
    Assert.That((exitCode, error), Is.EqualTo(((int)ExitCode.Success, $"{main}: note {KotlinFrontend.IdentityHashOrder}: {KotlinFrontend.IdentityHashOrderDescription}" + Environment.NewLine)));
    Assert.That(File.ReadAllText(Path.Combine(this._out, "Main.cs")), Does.Contain($"// Caveats of the import: {KotlinFrontend.IdentityHashOrder}."));
  }

  [Test]
  public void AFileWithoutTheOther_IsRefused() {
    var main = this.Source("Main.kt", "package p\nfun area(w: Int): Int = Size(w, 2).w");
    var (exitCode, _, error) = Invoke("translate", main, "--from", "kotlin", "--to", "csharp", "--output", this._out);
    Assert.That(exitCode, Is.EqualTo((int)ExitCode.UnsupportedConstruct));
    Assert.That(error, Does.Contain("PLY1630"));
  }

  [Test]
  public void AMissingFile_IsAnErrorOfTheEnvironment() {
    var main = this.Source("Main.kt", "fun one(): Int = 1");
    var (exitCode, _, error) = Invoke("translate", main, "--kotlin-with", Path.Combine(this._directory, "Absent.kt"), "--from", "kotlin", "--to", "csharp", "--output", this._out);
    Assert.That(exitCode, Is.EqualTo((int)ExitCode.EnvironmentError));
    Assert.That(error, Does.Contain("Absent.kt"));
  }

  [Test]
  public void ASyntaxErrorOfTheOtherFile_IsInvalidSource() {
    var main = this.Source("Main.kt", "fun one(): Int = 1");
    var broken = this.Source("Broken.kt", "fun two(: Int = 2");
    var (exitCode, _, error) = Invoke("translate", main, "--kotlin-with", broken, "--from", "kotlin", "--to", "csharp", "--output", this._out);
    Assert.That(exitCode, Is.EqualTo((int)ExitCode.InvalidSource));
    Assert.That(error, Does.Contain("Broken.kt"));
  }

  [Test]
  public void TheOption_BelongsToKotlin() {
    var main = this.Source("Calc.cs", "public static class Calc { public static int One() => 1; }");
    var (exitCode, _, error) = Invoke("translate", main, "--kotlin-with", main, "--from", "csharp", "--to", "csharp", "--output", this._out);
    Assert.That(exitCode, Is.EqualTo((int)ExitCode.UsageError));
    Assert.That(error, Does.Contain("--kotlin-with"));
  }

}
