using System;
using System.Diagnostics;
using System.IO;
using System.Linq;
using NUnit.Framework;
using Polypiler.Backends.Testing;
using Polypiler.Cli;
using Polypiler.Core;
using Polypiler.Core.Backends.CSharp;
using Polypiler.Core.Backends.JavaScript;
using Polypiler.Core.Backends.Python;
using Polypiler.Core.Frontends.JavaScript;
using Polypiler.Core.IR;
using Polypiler.Prototype.Testing;

namespace Polypiler.Tests.Frontends.JavaScript;

/// <summary>
/// #1994: an assignment and the comma inside an expression, and a step under <c>&amp;&amp;</c> or
/// <c>?:</c>, run where JavaScript evaluates them and only then - in the interpreter, in C# and back in
/// JavaScript. The expected values are node's.
/// </summary>
[TestFixture]
public sealed class JavaScriptBlockValueTests {

  private const string Source = """
    let calls = 0;
    function f(t) { calls = calls + 1; return t; }
    export function andStep(t) { let x = 2; let y = 0; if (f(t) && (x++ > 2)) { y = 1; } return x * 10 + y; }
    export function choice(a) { let b = 4; let c = 7; const r = a ? b++ : c; return r * 10 + b; }
    export function drain(n) { let i = 0; let k = 0; while ((k = i * 2) < n) { i = i + 1; } return i * 100 + k; }
    export function comma(a) { let x = 0; const y = (x = a + 1, x * 3); return y + x; }
    export function inCall(a) { let x = 1; return Math.max(x, (x = a, x + 1)) * 10 + x; }
    """;

  /// <summary>Each call with what node gives for it.</summary>
  private static readonly (string Function, double Argument, double Expected)[] _calls = [
    ("andStep", 1.0, 30), ("andStep", 0.0, 20), ("choice", 1.0, 45), ("choice", 0.0, 74),
    ("drain", 7.0, 408), ("drain", 0.0, 0), ("comma", 4.0, 20), ("inCall", 0.0, 10), ("inCall", 5.0, 65)
  ];

  private static IrModule Imported() {
    var result = JavaScriptFrontend.Import("bv.mjs", Source);
    Assert.That(result.Diagnostics, Is.Empty, string.Join("; ", result.Diagnostics));
    Assert.That(IrVerifier.Verify(result.Module!), Is.Empty);
    Assert.That(result.Module!.Functions.Select(function => function.Name).Where((_, index) => IrBlockValues.Holds(result.Module!.Functions[index])), Is.EquivalentTo(new[] { "drain", "comma", "inCall" }), "legalization, not the frontend, takes them out");
    return result.Module!;
  }

  [Test]
  public void TheInterpreterAndCSharp_ComputeWhatNodeComputes() {
    var module = Imported();
    var text = LegalizedCSharp.Emit(module, CSharpProfile.Default)[0].Content;
    var compiled = GeneratedCSharp.Compile(text, false);
    foreach (var (function, argument, expected) in _calls) {
      Assert.That(IrInterpreter.Call(module, function, [argument]), Is.EqualTo(expected), $"{function}({argument})");
      Assert.That(compiled.Method(function).Invoke(null, [argument]), Is.EqualTo(expected), $"C# {function}({argument})");
    }
  }

  [Test]
  public void AStepFirstInItsStatement_StaysAStatement() {
    var comma = LegalizedCSharp.Helpers(Imported(), CSharpProfile.Default, null).Functions.Single(function => function.Name == "comma");
    Assert.That(IrTree.Nodes(comma.Body).OfType<IrLambda>(), Is.Empty, "the comma's assignment runs in front of the declaration");
    Assert.That(IrBlockValues.Holds(comma), Is.False);
  }

  /// <summary>Python legalization takes out the step that runs first and leaves the others, which Python writes as assignment expressions (#2444); a target without the form refuses them.</summary>
  [Test]
  public void PythonLegalization_TakesOutTheStepThatRunsFirst_AndLeavesTheOthersToTheAssignmentsForm() {
    var legalized = PythonEmitter.Legalize(Imported(), () => PrecomputedImplementations.Module, PythonProfile.Default, FloatMode.Accurate);
    Assert.That(legalized.Functions.Where(IrBlockValues.Holds).Select(function => function.Name), Is.EquivalentTo(new[] { "drain", "inCall" }));
    Assert.That(IrBlockValues.Refusals(legalized, "python", PythonEmitter.BlockValueForms), Is.Empty);
    Assert.That(IrBlockValues.Refusals(legalized, "go").Select(problem => problem.Code), Is.All.EqualTo("PLY0102"));
  }

  /// <summary>The Python the command writes computes what node computes of the source (#2444).</summary>
  [Test, Category("EndToEnd")]
  public void TheCommand_WritesPython_ThatComputesWhatNodeComputes() {
    var (exitCode, _, error, work) = Translate(Source, "--to", "python");
    try {
      Assert.That(exitCode, Is.EqualTo((int)ExitCode.Success), error);
      var list = string.Join(", ", _calls.Select(call => $"(\"{call.Function}\", {call.Argument.ToString(System.Globalization.CultureInfo.InvariantCulture)})"));
      File.WriteAllText(Path.Combine(work, "out", "run.py"), $$"""
        import bv
        for name, argument in [{{list}}]:
            print(repr(getattr(bv, {"andStep": "and_step", "inCall": "in_call"}.get(name, name))(argument)))
        """);
      var start = new ProcessStartInfo(OperatingSystem.IsWindows() ? "python" : "python3", ["-B", "run.py"]) { WorkingDirectory = Path.Combine(work, "out"), RedirectStandardOutput = true, RedirectStandardError = true };
      using var process = Process.Start(start)!;
      var output = process.StandardOutput.ReadToEnd();
      var problem = process.StandardError.ReadToEnd();
      process.WaitForExit();
      Assert.That(process.ExitCode, Is.Zero, problem);
      Assert.That(output.ReplaceLineEndings("\n").TrimEnd('\n').Split('\n'), Is.EqualTo(_calls.Select(call => call.Expected.ToString("0.0", System.Globalization.CultureInfo.InvariantCulture))));
    } finally {
      Directory.Delete(work, true);
    }
  }

  /// <summary>The JavaScript written from the module computes what node computes of the source.</summary>
  [Test, Category("EndToEnd")]
  public void TheJavaScriptWritten_ComputesWhatNodeComputes() {
    var text = LegalizedJavaScript.Emit(Imported(), JavaScriptProfile.Default).Single().Content;
    var work = Directory.CreateTempSubdirectory("polypiler-block-values-").FullName;
    try {
      File.WriteAllText(Path.Combine(work, "bv.mjs"), text);
      var list = string.Join(", ", _calls.Select(call => $"[\"{call.Function}\", {call.Argument.ToString(System.Globalization.CultureInfo.InvariantCulture)}]"));
      File.WriteAllText(Path.Combine(work, "run.mjs"), $$"""
        const m = await import("./bv.mjs");
        for (const [name, argument] of [{{list}}]) console.log(String(m[name](argument)));
        """);
      var start = new ProcessStartInfo("node", ["run.mjs"]) { WorkingDirectory = work, RedirectStandardOutput = true, RedirectStandardError = true };
      using var process = Process.Start(start)!;
      var output = process.StandardOutput.ReadToEnd();
      var error = process.StandardError.ReadToEnd();
      process.WaitForExit();
      Assert.That(process.ExitCode, Is.Zero, error);
      Assert.That(output.ReplaceLineEndings("\n").TrimEnd('\n').Split('\n'), Is.EqualTo(_calls.Select(call => call.Expected.ToString(System.Globalization.CultureInfo.InvariantCulture))), text);
    } finally {
      Directory.Delete(work, true);
    }
  }

  private static (int ExitCode, string Output, string Error, string Directory) Translate(string source, params string[] options) {
    var work = Directory.CreateTempSubdirectory("polypiler-block-values-cli-").FullName;
    File.WriteAllText(Path.Combine(work, "bv.mjs"), source);
    using var output = new StringWriter();
    using var error = new StringWriter();
    var exitCode = Program.Run(["translate", Path.Combine(work, "bv.mjs"), "--from", "javascript", "--output", Path.Combine(work, "out"), .. options], output, error);
    return (exitCode, output.ToString(), error.ToString(), work);
  }

  /// <summary>The whole command - the de-dynamicization and the optimizer see the block values, legalization takes them out - writes C# that computes what node computes.</summary>
  [Test]
  public void TheCommand_WritesCSharp_ThatComputesWhatNodeComputes() {
    var (exitCode, _, error, work) = Translate(Source, "--to", "csharp");
    try {
      Assert.That(exitCode, Is.EqualTo((int)ExitCode.Success), error);
      var compiled = GeneratedCSharp.Compile(File.ReadAllText(Directory.GetFiles(Path.Combine(work, "out"), "*.cs").Single()), false);
      foreach (var (function, argument, expected) in _calls)
        Assert.That(compiled.Method(function).Invoke(null, [argument]), Is.EqualTo(expected), $"C# {function}({argument})");
    } finally {
      Directory.Delete(work, true);
    }
  }

  /// <summary>Batch has no form for a step that runs only sometimes: the command names the function and the target, and writes nothing; a step that runs first translates.</summary>
  [Test]
  public void TheCommand_RefusesAStepATargetHasNoFormFor_ByName() {
    var (exitCode, _, error, work) = Translate(Source, "--to", "batch");
    Directory.Delete(work, true);
    Assert.That(exitCode, Is.EqualTo((int)ExitCode.UnsupportedConstruct));
    Assert.That(error, Does.Contain("PLY0102: 'drain': batch has no form yet"));
    var (written, _, message, again) = Translate("export function comma(a) { let x = 0; const y = (x = a + 1, x * 3); return y + x; }\n", "--to", "batch");
    Directory.Delete(again, true);
    Assert.That(written, Is.EqualTo((int)ExitCode.Success), message);
  }

  /// <summary>A function that writes a variable of the module only inside an expression still writes it: an initializer that calls it before the variable is declared is refused (#2652).</summary>
  [Test]
  public void AWriteOfTheModuleInsideAnExpression_MakesTheFunctionImpure() {
    var result = JavaScriptFrontend.Import("g.mjs", "function set(a) { const y = (g = a, 1); return y; }\nconst h = set(2);\nlet g = 0;\nexport function f() { return h + g; }\n");
    Assert.That(result.Diagnostics.Select(diagnostic => diagnostic.ToString()), Has.Some.Contains("set"));
  }

  /// <summary>An assignment to an element inside an expression yields what it stores (#2681).</summary>
  [Test]
  public void AnAssignmentToAnElementInsideAnExpression_YieldsItsValue() {
    var result = JavaScriptFrontend.Import("e.mjs", "/** @param {number} n @returns {number} */ export function g(n) { const a = [1]; let y = 0; y = (a[0] = n) + 1; return y * 10 + a[0]; }");
    Assert.That(result.Diagnostics.Where(diagnostic => diagnostic.Severity == DiagnosticSeverity.Error), Is.Empty, string.Join("; ", result.Diagnostics));
    Assert.That(System.Convert.ToDouble(IrInterpreter.Call(result.Module!, "g", [4.0])), Is.EqualTo(54.0));
  }

}
