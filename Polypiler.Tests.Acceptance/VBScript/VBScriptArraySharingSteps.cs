using System;
using System.Collections.Generic;
using System.Diagnostics;
using System.IO;
using System.Linq;
using NUnit.Framework;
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

  [When("^it is translated to VBScript$")]
  public void Translated() => this._problems = VBScriptEmitter.Check(this._module!);

  [When("^it is translated to VBScript and run by cscript$")]
  public void TranslatedAndRun() {
    this.Translated();
    Assert.That(this._problems, Is.Empty);
    var script = workspace.Write("t.vbs", VBScriptEmitter.Emit(this._module!)[0].Content + "\nWScript.Echo F()\n");
    var windows = OperatingSystem.IsWindows();
    var start = new ProcessStartInfo(windows ? "cscript.exe" : "wine", windows ? $"//Nologo \"{script}\"" : $"cscript //Nologo \"{script}\"") {
      RedirectStandardOutput = true,
      RedirectStandardError = true,
      UseShellExecute = false
    };
    if (!windows)
      start.Environment["WINEDEBUG"] = "-all";

    Process? process;
    try {
      process = Process.Start(start);
    } catch (System.ComponentModel.Win32Exception) {
      process = null;
    }

    if (process is null)
      Assert.Ignore("No cscript runs on this host.");
    using (process) {
      this._output = process!.StandardOutput.ReadToEnd();
      var error = process.StandardError.ReadToEnd();
      process.WaitForExit();
      Assert.That(process.ExitCode, Is.Zero, error);
    }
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
