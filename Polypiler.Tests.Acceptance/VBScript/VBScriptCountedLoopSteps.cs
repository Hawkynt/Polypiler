using System;
using System.IO;
using NUnit.Framework;
using Polypiler.Backends.Testing;
using Polypiler.Core.Backends.VBScript;
using Polypiler.Core.Frontends.CSharp;
using Polypiler.Core.IR;
using Polypiler.Tests.Acceptance.Support;
using Reqnroll;

namespace Polypiler.Tests.Acceptance.VBScript;

/// <summary>
/// The steps of <c>tests/features/lang/vbs/be-vbs-counted-loops.feature</c> (#3466): a function <c>F</c>
/// without parameters through the VBScript backend, run by cscript.
/// </summary>
[Binding, Scope(Feature = "Counted loops in VBScript")]
public sealed class VBScriptCountedLoopSteps(ScenarioWorkspace workspace) {

  private IrModule? _module;
  private string _script = "";
  private string _output = "";

  [Given("^the C# function \"(.*)\"$")]
  public void AFunction(string function) {
    var imported = CSharpFrontend.Import("T.cs", $"public static class T {{ public {function} }}");
    Assert.That(imported.Diagnostics, Is.Empty);
    this._module = imported.Module;
  }

  [When("^it is translated to VBScript and run by cscript$")]
  public void Run() {
    this._script = VBScriptEmitter.Emit(this._module!)[0].Content;
    if (!OperatingSystem.IsWindows() && !WineIsThere())
      Assert.Ignore("No cscript runs on this host.");
    var run = CScriptHost.Run(workspace.Write("t.vbs", this._script + "\nWScript.Echo F()\n"));
    Assert.That((run.TimedOut, run.ExitCode), Is.EqualTo((false, 0)), run.Stderr);
    this._output = run.Stdout.Trim();
  }

  private static bool WineIsThere()
    => Array.Exists((Environment.GetEnvironmentVariable("PATH") ?? "").Split(Path.PathSeparator), folder => File.Exists(Path.Combine(folder, "wine")));

  [Then("^the script contains \"(.*)\"$")]
  public void Contains(string text) => Assert.That(this._script, Does.Contain(text));

  [Then("^the script does not contain \"(.*)\"$")]
  public void DoesNotContain(string text) => Assert.That(this._script, Does.Not.Contain(text));

  [Then("^cscript answers \"(.*)\"$")]
  public void Answers(string expected) => Assert.That(this._output, Is.EqualTo(expected));

}
