using System;
using System.Collections.Generic;
using System.IO;
using NUnit.Framework;
using Polypiler.Cli;
using Polypiler.Core;
using Polypiler.Core.Backends.Jvm;
using Polypiler.Core.Frontends.JavaScript;
using Polypiler.Core.IR;
using Polypiler.Tests.Acceptance.Infra;
using Polypiler.Tests.Acceptance.VolatileAccess;
using Polypiler.Tooling.Toolchains;
using Reqnroll;

namespace Polypiler.Tests.Acceptance.Formats.Jvm;

/// <summary>The steps of <c>tests/features/formats/fmt-jvm-host.feature</c> (#2937): the emitted jar run as a program.</summary>
[Binding, Scope(Feature = "The process, the clock and random numbers of the host on the JVM")]
public sealed class JvmHostSteps {

  private IrModule? _module;
  private (int ExitCode, string Output, string Error) _run;
  private IReadOnlyList<Diagnostic> _diagnostics = [];

  private static IrModule Program(string name, params IrHost[] operations)
    => new("HostProgram", [new IrFunction(name, true, IrType.Void, [], [], new IrBlock([.. Array.ConvertAll(operations, operation => new IrExprStmt(operation))]))]);

  [Given("^a program that writes \"(.*)\" to standard output, \"(.*)\" to standard error and exits with (\\d+)$")]
  public void Writes(string output, string error, int status) => this._module = Program("main",
    IrHost.Of(IrHostOp.WriteOutput, new IrStrConst(output)),
    IrHost.Of(IrHostOp.WriteError, new IrStrConst(error)),
    IrHost.Of(IrHostOp.Exit, new IrConst(IrType.I32, status)));

  [Given("^the JavaScript program$")]
  public void JavaScript(string source) {
    var imported = JavaScriptFrontend.Import("program.mjs", source);
    Assert.That(imported.Diagnostics, Is.Empty);
    this._module = JvmEmitter.Legalize(imported.Module!, () => PrecomputedImplementations.Module);
  }

  [Given("^a module that tests whether a file exists$")]
  public void TestsAFile() => this._module = Program("Test", IrHost.Of(IrHostOp.Exists, new IrStrConst("file")));

  [When("^it is checked for the JVM$")]
  public void Checked() => this._diagnostics = JvmEmitter.Check(this._module!);

  [When("^it is translated to JVM bytecode and run by java$")]
  public void Run() {
    new RequiresToolchainAttribute("jdk").Check(Environment.GetEnvironmentVariable(ToolchainLocator.RequireVariable));
    var work = Directory.CreateTempSubdirectory("polypiler-jvm-host-").FullName;
    try {
      var jar = JvmEmitter.Emit(this._module!)[0];
      File.WriteAllBytes(Path.Combine(work, jar.Path), jar.BinaryContent!);
      this._run = VolatileSource.Run("java", ["-Xverify:all", "-XX:-UsePerfData", "-jar", jar.Path], work);
    } finally {
      Directory.Delete(work, true);
    }
  }

  [Then("^it wrote \"(.*)\" to standard output and \"(.*)\" to standard error$")]
  public void Wrote(string output, string error)
    => Assert.That((this._run.Output, this._run.Error), Is.EqualTo((output.Replace("\\n", "\n", StringComparison.Ordinal), error)));

  [Then(@"^its exit status is (\d+)$")]
  public void Exited(int status) => Assert.That(this._run.ExitCode, Is.EqualTo(status));

  [Then("^it is refused with (PLY\\d+) and \"(.*)\"$")]
  public void Refused(string code, string what) {
    Assert.That(this._diagnostics, Has.Count.EqualTo(1));
    Assert.That((this._diagnostics[0].Code, this._diagnostics[0].Message), Is.EqualTo((code, $"{what} is not supported by the JVM backend")));
  }

}
