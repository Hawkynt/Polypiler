using System;
using System.Linq;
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
/// The steps of <c>tests/features/lang/vbs/be-vbs-big-integers.feature</c> (#3499, #3504): a function
/// called with constants through the VBScript backend, run by cscript. The answers are CPython's.
/// </summary>
[Binding, Scope(Feature = "Integers past 2^53 in VBScript")]
public sealed class VBScriptBigIntegerSteps(ScenarioWorkspace workspace) {

  private const string Script = """
    /** @param {bigint} b @param {bigint} e @param {bigint} m @returns {bigint} */
    function modPow(b, e, m) {
      let r = 1n;
      b = b % m;
      while (e > 0n) {
        if ((e & 1n) === 1n) r = (r * b) % m;
        b = (b * b) % m;
        e = e >> 1n;
      }
      return r;
    }
    /** @param {bigint} a @returns {bigint} */
    function square(a) { return (a * a) & 0xFFFFFFFFFFFFFFFFn; }

    """;

  private const string Program = """
    public static ulong Triple(ulong a) => a * 3 + 1;
    public static long Sum(long a, long b) => checked(a + b);
    public static long Quotient(long a, long b) => a / b;
    """;

  private bool _script;
  private string _function = "";
  private string _output = "";

  [Given("^the JavaScript function \"(.*)\"$")]
  public void AScript(string function) => (this._script, this._function) = (true, function);

  [Given("^the C# function \"(.*)\"$")]
  public void AProgram(string function) => this._function = function;

  private IrModule Import(string[] arguments) {
    if (this._script) {
      var script = JavaScriptFrontend.Import("bigints.js", $"{Script}/** @returns {{string}} */\nfunction Answer() {{ return {this._function}({string.Join(", ", arguments.Select(argument => argument + "n"))}).toString(); }}\n");
      Assert.That(script.Diagnostics, Is.Empty);
      return script.Module!;
    }

    var program = CSharpFrontend.Import("T.cs", $"public static class T {{ {Program} public static string Answer() => {this._function}({string.Join(", ", arguments)}).ToString(); }}");
    Assert.That(program.Diagnostics, Is.Empty);
    return program.Module!;
  }

  [When("^it is translated to VBScript and run by cscript on (.*)$")]
  public void Run(string arguments) {
    var module = this.Import([.. arguments.Split(", ").Select(argument => argument.Trim('"'))]);
    Assert.That(VBScriptEmitter.Check(module), Is.Empty);
    if (!OperatingSystem.IsWindows() && !WineIsThere())
      Assert.Ignore("No cscript runs on this host.");
    const string Driver = "\nSub Tell()\n  Dim v\n  On Error Resume Next\n  v = Answer()\n  If Err.Number <> 0 Then v = Err.Source\n  WScript.Echo v\nEnd Sub\nTell\n";
    var run = CScriptHost.Run(workspace.Write("t.vbs", VBScriptEmitter.Emit(module)[0].Content + Driver));
    Assert.That((run.TimedOut, run.ExitCode), Is.EqualTo((false, 0)), run.Stderr);
    this._output = run.Stdout.Trim();
  }

  private static bool WineIsThere()
    => Array.Exists((Environment.GetEnvironmentVariable("PATH") ?? "").Split(System.IO.Path.PathSeparator), folder => System.IO.File.Exists(System.IO.Path.Combine(folder, "wine")));

  [Then("^cscript answers \"(.*)\"$")]
  public void Answers(string expected) => Assert.That(this._output, Is.EqualTo(expected));

}
