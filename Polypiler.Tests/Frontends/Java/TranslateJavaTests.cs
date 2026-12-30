using System;
using System.IO;
using NUnit.Framework;
using Polypiler.Cli;
using Polypiler.Core;
using Polypiler.Core.Frontends.Java;

namespace Polypiler.Tests.Frontends.Java;

/// <summary>
/// The command line with <c>--from java</c>: a syntax error is an invalid source at javac's place, what
/// parses is refused naming the lowering, and <c>--java-release</c> takes the releases the grammar reads.
/// </summary>
[TestFixture]
public sealed class TranslateJavaTests {

  private string _directory = "";

  [SetUp]
  public void CreateWorkingDirectory() {
    this._directory = Path.Combine(Path.GetTempPath(), "polypiler-java-cli-" + Guid.NewGuid().ToString("N"));
    Directory.CreateDirectory(this._directory);
  }

  [TearDown]
  public void DeleteWorkingDirectory() {
    if (Directory.Exists(this._directory))
      Directory.Delete(this._directory, true);
  }

  private (int ExitCode, string Error) Translate(string text, params string[] options) {
    var path = Path.Combine(this._directory, "A.java");
    File.WriteAllText(path, text);
    using var output = new StringWriter();
    using var error = new StringWriter();
    var exitCode = Program.Run(["translate", path, "--from", "java", "--to", "csharp", "--output", Path.Combine(this._directory, "out"), .. options], output, error);
    return (exitCode, error.ToString());
  }

  [Test]
  public void WhatParses_IsRefusedNamingTheLowering() {
    var (exitCode, error) = this.Translate("class A { int f() { return 1; } }");
    Assert.That(exitCode, Is.EqualTo((int)ExitCode.UnsupportedConstruct));
    Assert.That(error, Does.Contain(JavaFrontend.UnsupportedConstruct).And.Contain("lowering"));
  }

  [Test]
  public void ASyntaxError_IsAnInvalidSourceAtJavacsPlace() {
    var (exitCode, error) = this.Translate("class A {\n  int f( = 1;\n}\n");
    Assert.That(exitCode, Is.EqualTo((int)ExitCode.InvalidSource));
    Assert.That(error, Does.Contain("A.java(2,10)").And.Contain(JavaFrontend.SyntaxError));
  }

  [TestCase("17", (int)ExitCode.InvalidSource)]
  [TestCase("21", (int)ExitCode.UnsupportedConstruct)]
  public void TheRelease_DecidesWhatParses(string release, int expected)
    => Assert.That(this.Translate("class A { boolean f(Object o) { return o instanceof String s && s.isEmpty(); } int g(Object o) { return switch (o) { case String s -> 1; default -> 0; }; } }", "--java-release", release).ExitCode, Is.EqualTo(expected));

  [TestCase("16")]
  [TestCase("22")]
  [TestCase("x")]
  public void AnotherRelease_IsAMisuse(string release) {
    var (exitCode, error) = this.Translate("class A { }", "--java-release", release);
    Assert.That(exitCode, Is.EqualTo((int)ExitCode.UsageError));
    Assert.That(error, Does.Contain($"unknown Java release '{release}'; the releases are 17 and 21"));
  }

}
