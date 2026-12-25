using System;
using System.Collections.Generic;
using System.Linq;
using NUnit.Framework;
using Polypiler.Backends.Testing;
using Polypiler.Core.Backends.Go;
using Polypiler.Core.Frontends.JavaScript;
using Polypiler.Core.IR;
using Polypiler.Tests.Acceptance.Infra;
using Polypiler.Tooling.Toolchains;
using Reqnroll;

namespace Polypiler.Tests.Acceptance.Go;

/// <summary>The steps of <c>tests/features/lang/go/be-go-host.feature</c> (#3059): a program built on the package by the pinned go, its streams and exit status as the test that started it sees them.</summary>
[Binding, Scope(Feature = "Go backend: the process, the clock and random numbers of the host")]
public sealed class GoHostSteps {

  private IrModule? _module;
  private (int ExitCode, string Output, string Errors) _run;
  private IReadOnlyList<string> _problems = [];

  private static IrModule Program(params IrStmt[] body) => new("HostProgram", [new IrFunction("main", true, IrType.Void, [], [], new IrBlock([.. body, new IrReturn(null)]))]);

  private static IrExprStmt Asked(IrHostOp op, IrExpr operand) => new(IrHost.Of(op, operand));

  [Given("^a program that writes \"(.*)\" to standard output, \"(.*)\" to standard error and exits with (\\d+) in a try whose finally writes \"(.*)\"$")]
  public void Writes(string output, string error, int status, string late) => this._module = Program(new IrTry(
    new IrBlock([
      Asked(IrHostOp.WriteOutput, new IrStrConst(output)),
      Asked(IrHostOp.WriteError, new IrStrConst(error)),
      Asked(IrHostOp.Exit, new IrConst(IrType.I32, status))
    ]), [], new IrBlock([Asked(IrHostOp.WriteOutput, new IrStrConst(late))])));

  [Given("^the JavaScript program$")]
  public void JavaScript(string source) {
    var imported = JavaScriptFrontend.Import("program.mjs", source);
    Assert.That(imported.Diagnostics, Is.Empty);
    this._module = imported.Module;
  }

  [Given("^a module that tests whether a file exists$")]
  public void TestsAFile() => this._module = Program(Asked(IrHostOp.Exists, new IrStrConst("file")));

  [When("^it is checked for Go$")]
  public void Checked() => this._problems = GoFixtures.Translate(this._module!).Problems;

  [When("^it is translated to Go for \"(.*)\" and run$")]
  public void Run(string profile) {
    new RequiresToolchainAttribute("go").Check(Environment.GetEnvironmentVariable(ToolchainLocator.RequireVariable));
    var translation = GoFixtures.Translate(this._module!, GoProfile.Parse(profile));
    Assert.That(translation.Problems, Is.Empty);
    this._run = GoDriver.Programs(translation.Files!, "package main\n\nimport gen \"polytest/gen\"\n\nfunc main() { gen.Main() }\n", new Dictionary<string, string>(), [[]]).Single();
  }

  [Then("^it wrote \"(.*)\" to standard output and \"(.*)\" to standard error$")]
  public void Wrote(string output, string error)
    => Assert.That((this._run.Output, this._run.Errors), Is.EqualTo((output.Replace("\\n", "\n", StringComparison.Ordinal), error)));

  [Then(@"^its exit status is (\d+)$")]
  public void Exited(int status) => Assert.That(this._run.ExitCode, Is.EqualTo(status));

  [Then("^it is refused with (PLY\\d+) and \"(.*)\"$")]
  public void Refused(string code, string message) => Assert.That(this._problems, Has.Exactly(1).Contains($"{code}: {message}"));

}
