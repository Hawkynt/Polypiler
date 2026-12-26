using System;
using NUnit.Framework;
using Polypiler.Backends.Testing;
using Polypiler.Core.Backends.VBScript;
using Polypiler.Core.Frontends.CSharp;
using Polypiler.Core.IR;
using Polypiler.Tests.Acceptance.Support;
using Reqnroll;

namespace Polypiler.Tests.Acceptance.VBScript;

/// <summary>
/// The steps of <c>tests/features/lang/vbs/be-vbs-text-and-fills.feature</c> (#3379, #3380, #3381, #3438): a
/// function <c>F</c> of a text through the VBScript backend, run by cscript.
/// </summary>
[Binding, Scope(Feature = "Regular expressions, parseInt and fills in VBScript")]
public sealed class VBScriptTextAndFillSteps(ScenarioWorkspace workspace) {

  private IrModule? _module;
  private string _output = "";

  private static IrModule Of(IrType result, Func<IrExpr, IrExpr> value) {
    var text = new IrLocal("s", IrType.String);
    return new("M", [new IrFunction("F", true, result, [text], [], new IrBlock([new IrReturn(value(new IrLocalRef(text)))]))]);
  }

  private static IrModule Imported(string body) {
    var imported = CSharpFrontend.Import("T.cs", $"using System; public static class T {{ {body} }}");
    Assert.That(imported.Diagnostics, Is.Empty);
    return imported.Module!;
  }

  [Given("^the test of the regular expression \"(.*)\" on its text$")]
  public void ATest(string pattern) => this._module = Of(IrType.Bool, text => RegexOperations.Test(text, pattern, ""));

  [Given(@"^parseInt with the radix (\d+) on its text$")]
  public void AParse(int radix) => this._module = Of(IrType.F64, text => new IrIntrinsic(IrIntrinsicOp.ParseIntEcma, IrType.F64, [text, new IrConst(IrType.I32, radix)]));

  [Given("^a function that fills its array of 3 with 7 and returns it, and a caller that stores 1 into the result$")]
  public void AFill() => this._module = Imported("static int[] G(int[] a) { a.AsSpan().Fill(7); return a; } public static int F(string s) { var a = new int[3]; var b = G(a); b[0] = 1; return a[0] * 100 + a[1] * 10 + a[2]; }");

  [Given("^a fill of 3 elements from index 2 of an array of 4 that returns the array's sum after the error$")]
  public void AFillOutside() => this._module = Imported("public static int F(string s) { var a = new int[4]; try { a.AsSpan(2, 3).Fill(1); a[0] = 9; } catch (Exception) { return a[0] + a[1] + a[2] + a[3]; } return -1; }");

  [Given("^a function that copies 2 elements from index 1 of the array 1, 2, 3, 4, stores 9 into the copy and returns the digits of both$")]
  public void ACopy() => this._module = Imported("public static int F(string s) { var a = new int[] { 1, 2, 3, 4 }; var b = a.AsSpan(1, 2).ToArray(); b[0] = 9; return ((a[0] * 10 + a[1]) * 10 + a[2]) * 1000 + a[3] * 100 + b[0] * 10 + b[1]; }");

  [Given("^a function that copies 2 elements from index 3 of an array of 4$")]
  public void ACopyOutside() => this._module = Imported("public static int F(string s) { var a = new int[4]; return a.AsSpan(3, 2).ToArray().Length; }");

  [When("^it is translated to VBScript and run by cscript on (.*)$")]
  public void Run(string argument) {
    Assert.That(VBScriptEmitter.Check(this._module!), Is.Empty);
    if (!OperatingSystem.IsWindows() && !WineIsThere())
      Assert.Ignore("No cscript runs on this host.");
    var driver = $"\nSub Answer(ByVal s)\n  Dim v\n  On Error Resume Next\n  v = F(s)\n  If Err.Number <> 0 Then v = Err.Source\n  If VarType(v) = 11 Then\n    If v Then v = \"yes\" Else v = \"no\"\n  End If\n  WScript.Echo v\nEnd Sub\nAnswer {argument}\n";
    var run = CScriptHost.Run(workspace.Write("t.vbs", VBScriptEmitter.Emit(this._module!)[0].Content + driver));
    Assert.That((run.TimedOut, run.ExitCode), Is.EqualTo((false, 0)), run.Stderr);
    this._output = run.Stdout.Trim();
  }

  private static bool WineIsThere()
    => Array.Exists((Environment.GetEnvironmentVariable("PATH") ?? "").Split(System.IO.Path.PathSeparator), folder => System.IO.File.Exists(System.IO.Path.Combine(folder, "wine")));

  [Then("^cscript answers \"(.*)\"$")]
  public void Answers(string expected) => Assert.That(this._output, Is.EqualTo(expected));

}
