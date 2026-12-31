using System;
using System.Collections.Generic;
using System.Linq;
using NUnit.Framework;
using Polypiler.Backends.Testing;
using Polypiler.Core.Backends.Go;
using Polypiler.Core.IR;
using Polypiler.Tests.Acceptance.Infra;
using Polypiler.Tests.IR;
using Polypiler.Tooling.Toolchains;
using Reqnroll;

namespace Polypiler.Tests.Acceptance.Go;

/// <summary>The steps of <c>tests/features/lang/go/be-go-host-files.feature</c> (#4583): the scenarios of the host files, built by the pinned go into one program and run in a directory of its own each.</summary>
[Binding, Scope(Feature = "Go backend: the files of the host")]
public sealed class GoHostFilesSteps {

  private IReadOnlyList<(string Output, IReadOnlyDictionary<string, string> Files)> _runs = [];
  private IrModule? _module;
  private IReadOnlyList<string> _problems = [];

  private static IReadOnlyList<string> Scenarios => [.. HostFilesScenarios.Names];

  [Given("^the program of every scenario of the host files$")]
  public static void Programs() => Assert.That(Scenarios, Has.Count.GreaterThan(15));

  [Given("^a module that opens a file as a stream$")]
  public void OpensAStream() => this._module = new("Streams", [new IrFunction("main", true, IrType.Void, [], [], new IrBlock([
    new IrExprStmt(IrHost.Of(IrHostOp.StreamOpen, new IrStrConst("file"))), new IrReturn(null)]))]);

  [When("^they are translated to Go for \"(.*)\" and run in a directory of their own each$")]
  public void Run(string profile) {
    new RequiresToolchainAttribute("go").Check(Environment.GetEnvironmentVariable(ToolchainLocator.RequireVariable));
    var translations = Scenarios.AsParallel().AsOrdered().Select(name => GoFixtures.Translate(HostFilesScenarios.Module(name, true), GoProfile.Parse(profile))).ToList();
    Assert.That(translations.SelectMany(translation => translation.Problems), Is.Empty);
    this._runs = GoDriver.InDirectories([.. translations.Select(translation => translation.Files!)]);
  }

  [When("^it is checked for Go$")]
  public void Checked() => this._problems = GoFixtures.Translate(this._module!).Problems;

  [Then("^each wrote what CPython wrote and left the files CPython left$")]
  public void DidWhatCPythonDid() => Assert.Multiple(() => {
    foreach (var (name, run) in Scenarios.Zip(this._runs))
      Assert.That(run, Is.EqualTo(HostFilesScenarios.Expected(name, OperatingSystem.IsWindows() ? "windows" : "linux", true)), name);
  });

  [Then("^it is refused with (PLY\\d+) and \"(.*)\"$")]
  public void Refused(string code, string message) => Assert.That(this._problems, Has.Exactly(1).Contains($"{code}: {message}"));

}
