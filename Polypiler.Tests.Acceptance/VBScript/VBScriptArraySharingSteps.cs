using System;
using System.Collections.Generic;
using System.IO;
using System.Linq;
using NUnit.Framework;
using Polypiler.Backends.Testing;
using Polypiler.Core;
using Polypiler.Core.Backends.VBScript;
using Polypiler.Core.IR;
using Polypiler.Prototype.Testing;
using Polypiler.Tests.Acceptance.Support;
using Reqnroll;

namespace Polypiler.Tests.Acceptance.VBScript;

/// <summary>
/// The steps of <c>tests/features/lang/vbs/be-vbs-array-sharing.feature</c> (#1772): a C# method through
/// the frontend and the VBScript backend, its refusal, or the script run by cscript (<c>cscript.exe</c> on
/// Windows, <c>wine cscript</c> elsewhere).
/// </summary>
[Binding, Scope(Feature = "VBScript keeps an array shared by two variables")]
public sealed class VBScriptArraySharingSteps(ScenarioWorkspace workspace) {

  private IrModule? _module;
  private IReadOnlyList<Diagnostic> _problems = [];
  private string _output = "";

  [Given("^the C# method body \"(.*)\"$")]
  public void TheMethodBody(string body)
    => this._module = PrototypeFixture.Import("Snippet.cs", PrototypeFixture.Wrap($"public static int F() {{ {body} }}"));

  [Given("^the C# class body \"(.*)\"$")]
  public void TheClassBody(string body) => this._module = PrototypeFixture.Import("Snippet.cs", PrototypeFixture.Wrap(body));

  [When("^it is translated to VBScript$")]
  public void Translated() => this._problems = VBScriptEmitter.Check(this._module!);

  [When("^it is translated to VBScript and run by cscript$")]
  public void TranslatedAndRun() {
    this.Translated();
    Assert.That(this._problems, Is.Empty);
    var script = workspace.Write("t.vbs", VBScriptEmitter.Emit(this._module!)[0].Content + "\nWScript.Echo F()\n");
    CScriptRun? run;
    try {
      run = CScriptHost.Run(script);
    } catch (System.ComponentModel.Win32Exception) {
      run = null;
    }

    if (run is null)
      Assert.Ignore("No cscript runs on this host.");
    Assert.That(run!.TimedOut, Is.False, () => CScriptHost.TimeoutMessage(run, script));
    this._output = run.Stdout;
    Assert.That(run.ExitCode, Is.Zero, run.Stderr);
  }

  [Then("^the translation is refused with (PLY\\d{4}) naming \"(.*)\"$")]
  public void Refused(string code, string copy)
    => Assert.That(this._problems.Select(problem => $"{problem.Code} {problem.Message}"), Has.Some.StartsWith(code).And.Contain(copy));

  [Then("^it prints (-?\\d+) and no diagnostic is reported$")]
  public void Prints(string value) {
    Assert.That(this._problems, Is.Empty);
    Assert.That(this._output.Replace("\r\n", "\n", StringComparison.Ordinal).TrimEnd('\n').Split('\n').Last(), Is.EqualTo(value));
  }

}
