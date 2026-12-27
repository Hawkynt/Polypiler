using System;
using NUnit.Framework;
using Polypiler.Backends.Testing;
using Polypiler.Core.Backends.VBScript;
using Polypiler.Core.Frontends.CSharp;
using Polypiler.Core.Frontends.JavaScript;
using Polypiler.Core.IR;
using Polypiler.Tests.Acceptance.Support;
using Reqnroll;

namespace Polypiler.Tests.Acceptance.VBScript;

/// <summary>
/// The steps of <c>tests/features/lang/vbs/be-vbs-order-and-names.feature</c> (#3387, #3396): a function
/// <c>F</c> through the VBScript backend, run by cscript.
/// </summary>
[Binding, Scope(Feature = "Evaluation order and names in VBScript")]
public sealed class VBScriptOrderAndNamesSteps(ScenarioWorkspace workspace) {

  private IrModule? _module;
  private string _output = "";

  [Given("^a C# function with the body \"(.*)\" beside a Next that counts its calls and gives 0$")]
  public void ACSharpFunction(string body) {
    var imported = CSharpFrontend.Import("T.cs", $"using System; public static class T {{ static int Calls; static int Next() {{ Calls = Calls + 1; return 0; }} static int Two(int x, int y) {{ return x * 10 + y; }} public static int F() {{ {body} }} }}");
    Assert.That(imported.Diagnostics, Is.Empty);
    this._module = imported.Module;
  }

  private void JavaScript(string source) {
    var imported = JavaScriptFrontend.Import("t.js", source);
    Assert.That(imported.Module, Is.Not.Null, string.Join("\n", imported.Diagnostics));
    this._module = imported.Module;
  }

  [Given("^a JavaScript class with the field \"result\" that overrides the method \"Result\" of its base class$")]
  public void AClass() => this.JavaScript("""
    class Base { Result() { return 1; } }
    class Derived extends Base { constructor() { super(); this.result = 3; } Result() { return (this.result + 10) | 0; } }
    export function F() { const d = new Derived(); return d.Result(); }
    """);

  [Given("^a JavaScript function that copies the constant LIMIT of 9 into its local limit and returns limit \\+ 1$")]
  public void ALocal() => this.JavaScript("const LIMIT = 9;\nexport function F() { const limit = LIMIT; return (limit + 1) | 0; }");

  [When("^it is translated to VBScript and run by cscript$")]
  public void Run() {
    Assert.That(VBScriptEmitter.Check(this._module!), Is.Empty);
    if (!OperatingSystem.IsWindows() && !Array.Exists((Environment.GetEnvironmentVariable("PATH") ?? "").Split(System.IO.Path.PathSeparator), folder => System.IO.File.Exists(System.IO.Path.Combine(folder, "wine"))))
      Assert.Ignore("No cscript runs on this host.");
    var run = CScriptHost.Run(workspace.Write("t.vbs", VBScriptEmitter.Emit(this._module!)[0].Content + "\nWScript.Echo F()\n"));
    Assert.That((run.TimedOut, run.ExitCode, run.Stderr), Is.EqualTo((false, 0, "")));
    this._output = run.Stdout.Trim();
  }

  [Then("^cscript answers \"(.*)\"$")]
  public void Answers(string expected) => Assert.That(this._output, Is.EqualTo(expected));

}
