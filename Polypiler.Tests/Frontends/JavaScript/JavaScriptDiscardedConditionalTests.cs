using System;
using System.Globalization;
using System.IO;
using System.Linq;
using NUnit.Framework;
using Polypiler.Cli;
using Polypiler.Core.Frontends.JavaScript;
using Polypiler.Core.IR;
using Polypiler.Prototype.Testing;

namespace Polypiler.Tests.Frontends.JavaScript;

/// <summary>
/// #1699: a conditional whose value is dropped (<c>this._key ? new Uint8Array(this._key) : null;</c>) is a
/// branch, each arm evaluated for its effects alone, so an arm of no value (<c>null</c>, <c>undefined</c>,
/// <c>void 0</c>, a name) gives none to type. Each row gives what node prints for the same calls.
/// </summary>
[TestFixture]
public sealed class JavaScriptDiscardedConditionalTests {

  private const string Holder = "class Holder { constructor(k) { this._key = k; this.made = 0; } init() { this._key ? this.make() : null; return this.made; } make() { this.made = new Uint8Array(this._key).length; return this.made; } }\n";

  /// <summary>The script, the function called, its arguments and what node gave for each.</summary>
  private static readonly object[] _rows = [
    // Happy path: the guard of the corpus, its effect kept where the key is there.
    new object[] { Holder + "export function b(n) { return new Holder(n).init(); }", "b", new object[] { 0.0, 3.0 }, new[] { "0", "3" } },
    // Equivalence: the effect in the first arm, in the second, in both, and a nested conditional with void 0 and undefined.
    new object[] {
      "export function a(n) { let c = 0; n > 0 ? c += 1 : null; n > 1 ? null : c += 10; n > 2 ? c += 100 : c += 1000; n > 3 ? void 0 : n > 0 ? c++ : undefined; return c; }",
      "a", new object[] { 0.0, 1.0, 2.0, 3.0, 4.0 }, new[] { "1010", "1012", "1002", "102", "101" }
    },
    // Boundary: an arm that is a sequence of assignments, the other a name, which has no effect.
    new object[] { "export function d(n) { let s = 'x'; n > 0 ? (s = s + 'y', s = s + 'z') : s; return s; }", "d", new object[] { 0.0, 1.0 }, new[] { "x", "xyz" } }
  ];

  private static IrModule Imported(string source) {
    var result = JavaScriptFrontend.Import("snippet.mjs", source);
    Assert.That(result.Diagnostics, Is.Empty, string.Join("\n", result.Diagnostics));
    return result.Module!;
  }

  /// <summary>The scenario: the statement imports as a branch whose taken arm keeps its effect, and no value is made for it.</summary>
  [Test]
  public void TheGuardShapedTernary_ImportsAsABranch() {
    var module = Imported(Holder + "export function b(n) { return new Holder(n).init(); }");
    var init = module.Functions.Single(function => function.Name.EndsWith("init", StringComparison.Ordinal));
    var branch = init.Body.Statements.OfType<IrIf>().Single();
    Assert.That(branch.Else, Is.Null);
    Assert.That(branch.Then.Statements, Has.Count.EqualTo(1));
    Assert.That(init.Body.Statements.OfType<IrExprStmt>(), Is.Empty);
  }

  /// <summary>The interpreter gives what node gives.</summary>
  [TestCaseSource(nameof(_rows))]
  public void TheInterpreter_GivesWhatNodeGives(string source, string function, object[] arguments, string[] node) {
    var module = Imported(source);
    Assert.That(arguments.Select(argument => PrototypeFixture.InterpretedOutcome(module, new PrototypeCall(function, [argument])).Split(" | ")[0]), Is.EqualTo(node));
  }

  /// <summary>Translated by the command to C#, compiled and called, and to JavaScript, run by node: what node gives of the source.</summary>
  [TestCaseSource(nameof(_rows))]
  [Category("EndToEnd")]
  public void TheTranslations_GiveWhatNodeGives(string source, string function, object[] arguments, string[] node) {
    var folder = Path.Combine(Path.GetTempPath(), "polypiler-jsdropped-" + Guid.NewGuid().ToString("N"));
    Directory.CreateDirectory(folder);
    try {
      var path = Path.Combine(folder, "snippet.mjs");
      File.WriteAllText(path, source);
      string Translated(string target) {
        using var printed = new StringWriter();
        using var error = new StringWriter();
        var output = Path.Combine(folder, target);
        Assert.That(TranslateCommand.Run([path, "--from", "javascript", "--to", target, "--output", output], printed, error), Is.Zero, error.ToString());
        return Directory.GetFiles(output).Single(file => Path.GetFileName(file) != "polypiler.manifest.json");
      }

      var csharp = File.ReadAllText(Translated("csharp"));
      var method = GeneratedCSharp.Compile(csharp, false).Method(function);
      Assert.That(arguments.Select(argument => Convert.ToString(method.Invoke(null, [argument]), CultureInfo.InvariantCulture)), Is.EqualTo(node), csharp);
      var script = Translated("javascript");
      var calls = string.Join("\n", arguments.Select(argument => $"console.log({function}({Convert.ToString(argument, CultureInfo.InvariantCulture)}));"));
      var runner = Path.Combine(folder, "run.mjs");
      File.WriteAllText(runner, $"import {{ {function} }} from './javascript/{Path.GetFileName(script)}';\n{calls}\n");
      var start = new System.Diagnostics.ProcessStartInfo("node", [runner]) { RedirectStandardOutput = true, RedirectStandardError = true };
      using var process = System.Diagnostics.Process.Start(start)!;
      var output = process.StandardOutput.ReadToEnd();
      var error = process.StandardError.ReadToEnd();
      process.WaitForExit();
      Assert.That(output.ReplaceLineEndings("\n").TrimEnd('\n').Split('\n'), Is.EqualTo(node), error + File.ReadAllText(script));
    } finally {
      Directory.Delete(folder, true);
    }
  }

}
