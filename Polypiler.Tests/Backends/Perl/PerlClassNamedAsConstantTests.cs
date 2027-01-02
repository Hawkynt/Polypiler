using System;
using System.Diagnostics;
using System.IO;
using NUnit.Framework;
using Polypiler.Cli;

namespace Polypiler.Tests.Backends.Perl;

/// <summary>
/// A class whose package has the name of a constant of the module (#4060): perl reads the bareword
/// <c>Snippet::X86-&gt;</c> as a call of the constant, so the package stands in quotes there.
/// The expected values are those of .NET for the same source.
/// </summary>
[TestFixture]
public sealed class PerlClassNamedAsConstantTests {

  private const string Factory = """
    public enum Kind { X86, Arm }
    public abstract class C {
      public abstract int V();
      public static C Make(Kind k) { if (k == Kind.X86) return new X86(5); return new Arm(); }
      private sealed class X86 : C { private readonly int _v; public X86(int v) { this._v = v; } public override int V() => this._v; }
      private sealed class Arm : C { public override int V() => 6; }
    }
    public static class Snippet { public static int F(int n) => C.Make((Kind)(n & 1)).V(); }
    """;

  private string _directory = "";

  [SetUp]
  public void CreateWorkingDirectory() {
    this._directory = Path.Combine(Path.GetTempPath(), "polypiler-perl-4060-" + Guid.NewGuid().ToString("N"));
    Directory.CreateDirectory(this._directory);
  }

  [TearDown]
  public void DeleteWorkingDirectory() => Directory.Delete(this._directory, true);

  [TestCase("perl/5", "blessed")]
  [TestCase("perl/5", "inside-out")]
  [TestCase("perl/5.8", "blessed")]
  [TestCase("perl/5.6", "blessed")]
  public void AClassNamedAsAConstant_IsCreated(string profile, string objectModel) {
    var text = this.Translate(Factory, profile, objectModel);

    Assert.Multiple(() => {
      Assert.That(text, Does.Contain("'Snippet::X86'->_ctor_0("));
      Assert.That(this.Run("print join(',', Snippet::f(0), Snippet::f(1));"), Is.EqualTo("5,6"));
    });
  }

  [Test]
  public void AClassNamedAsAConstant_IsQuotedInMooseToo()
    => Assert.That(this.Translate(Factory, "perl/5", "moose"), Does.Contain("'Snippet::X86'->_ctor_0("));

  [Test]
  public void AClassWhoseNameDiffersInCaseOnly_StaysABareword()
    => Assert.That(this.Translate(Factory, "perl/5", "blessed"), Does.Contain("return Snippet::Arm->_ctor_0()").And.Contain("ARM => 1"));

  [Test]
  public void AConstantWrittenWithItsEnum_LeavesTheClassABareword() {
    var text = this.Translate("""
      public enum Kind { X86, Arm }
      public enum Mode { X86 = 3 }
      public sealed class X86 { public int V(Mode m) => (int)m; }
      public static class Snippet { public static int F(int n) => new X86().V((Mode)n) + (int)Mode.X86 + (int)Kind.X86; }
      """, "perl/5", "blessed");

    Assert.Multiple(() => {
      Assert.That(text, Does.Contain("Snippet::X86->_ctor_0()").And.Not.Contain("'Snippet::X86'->"));
      Assert.That(this.Run("print Snippet::f(4);"), Is.EqualTo("7"));
    });
  }

  [Test]
  public void AModuleWithoutAnEnum_KeepsTheBareword() {
    var text = this.Translate("""
      public sealed class X86 { public int V() => 5; }
      public static class Snippet { public static int F() => new X86().V(); }
      """, "perl/5", "blessed");

    Assert.Multiple(() => {
      Assert.That(text, Does.Contain("Snippet::X86->_ctor_0()"));
      Assert.That(this.Run("print Snippet::f();"), Is.EqualTo("5"));
    });
  }

  private string Translate(string source, string profile, string objectModel) {
    var file = Path.Combine(this._directory, "Snippet.cs");
    File.WriteAllText(file, source);
    using var output = new StringWriter();
    using var error = new StringWriter();
    var exitCode = Program.Run(["translate", file, "--from", "csharp", "--to", "perl", "--profile", profile, "--object-model", objectModel, "--output", this._directory], output, error);
    Assert.That(exitCode, Is.Zero, error.ToString());
    return File.ReadAllText(Path.Combine(this._directory, "lib", "Snippet.pm"));
  }

  /// <summary>What perl prints for a script that uses the module; a warning fails the test.</summary>
  private string Run(string script) {
    var start = new ProcessStartInfo(PerlTool.Executable) { RedirectStandardOutput = true, RedirectStandardError = true, UseShellExecute = false };
    string[] arguments = ["-w", "-I", Path.Combine(this._directory, "lib"), "-MSnippet", "-e", script];
    foreach (var argument in arguments)
      start.ArgumentList.Add(argument);
    using var process = Process.Start(start)!;
    var error = process.StandardError.ReadToEndAsync();
    var text = process.StandardOutput.ReadToEnd();
    process.WaitForExit();
    Assert.That((process.ExitCode, error.Result), Is.EqualTo((0, "")));
    return text;
  }

}
