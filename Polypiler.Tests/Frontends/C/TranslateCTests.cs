using System;
using System.IO;
using NUnit.Framework;
using Polypiler.Cli;
using Polypiler.Core;
using Polypiler.Core.Frontends.C;

namespace Polypiler.Tests.Frontends.C;

/// <summary>
/// The command line with <c>--from c</c>: a syntax error is an invalid source at clang's place, C outside
/// the subset is an unsupported construct naming it, and what parses is refused naming the lowering.
/// </summary>
[TestFixture]
public sealed class TranslateCTests {

  private string _directory = "";

  [SetUp]
  public void CreateWorkingDirectory() {
    this._directory = Path.Combine(Path.GetTempPath(), "polypiler-c-cli-" + Guid.NewGuid().ToString("N"));
    Directory.CreateDirectory(this._directory);
  }

  [TearDown]
  public void DeleteWorkingDirectory() {
    if (Directory.Exists(this._directory))
      Directory.Delete(this._directory, true);
  }

  private (int ExitCode, string Error) Translate(string text, params string[] options) {
    var path = Path.Combine(this._directory, "a.c");
    File.WriteAllText(path, text);
    using var output = new StringWriter();
    using var error = new StringWriter();
    var exitCode = Program.Run(["translate", path, "--from", "c", "--to", "csharp", "--output", Path.Combine(this._directory, "out"), .. options], output, error);
    return (exitCode, error.ToString());
  }

  [Test]
  public void WhatParses_IsRefusedNamingTheLowering() {
    var (exitCode, error) = this.Translate("int f(void) { return 1; }\n");
    Assert.That(exitCode, Is.EqualTo((int)ExitCode.UnsupportedConstruct));
    Assert.That(error, Does.Contain(CFrontend.UnsupportedConstruct).And.Contain("lowering"));
  }

  [Test]
  public void ASyntaxError_IsAnInvalidSourceAtClangsPlace() {
    var (exitCode, error) = this.Translate("int f(void) {\n  return 1\n}\n");
    Assert.That(exitCode, Is.EqualTo((int)ExitCode.InvalidSource));
    Assert.That(error, Does.Contain("a.c(2,11)").And.Contain(CFrontend.SyntaxError));
  }

  [Test]
  public void ConstructOutsideTheSubset_IsAnUnsupportedConstructNamingIt() {
    var (exitCode, error) = this.Translate("#define N 1\n");
    Assert.That(exitCode, Is.EqualTo((int)ExitCode.UnsupportedConstruct));
    Assert.That(error, Does.Contain(CFrontend.UnsupportedConstruct).And.Contain("'#define'"));
  }

}
