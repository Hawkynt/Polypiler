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
/// A number or a truth value that both <c>null</c> and <c>undefined</c> reach (#2029, step 2b): an
/// optional of both missing values, which stays a number where it holds one and says which absent
/// value it holds otherwise - for <c>===</c>, <c>typeof</c>, <c>String</c>, ToNumber and a variant.
/// Each row gives what node prints for the same calls.
/// </summary>
[TestFixture]
public sealed class JavaScriptMissingSetTests {

  private const string Pick = "function pick(n) { let x = 1; if (n > 0) x = null; if (n > 1) x = undefined; if (n > 2) x = n; return x; }\n";

  /// <summary>The script, the function called, its arguments and what node gave for each.</summary>
  private static readonly object[] _rows = [
    // Happy path and every equivalence class: a number, null, undefined and a number again, through every operator that tells them apart.
    new object[] {
      Pick + "export function a(n) { const x = pick(n); return String(x) + typeof x + String(x === null) + String(x === undefined) + String(x == null) + String(x + 1) + String(x ?? 9); }",
      "a", new object[] { 0.0, 1.0, 2.0, 3.0 },
      new[] { "1numberfalsefalsefalse21", "nullobjecttruefalsetrue19", "undefinedundefinedfalsetruetrueNaN9", "3numberfalsefalsefalse43" }
    },
    // A strict test proves nothing present: the other absent value may still be there.
    new object[] {
      "export function b(n) { let x = 1; if (n > 0) x = null; if (n > 1) x = undefined; if (x === null) return 'null'; return x === undefined ? 'u' : String(x * 2); }",
      "b", new object[] { 0.0, 1.0, 2.0 }, new[] { "2", "null", "u" }
    },
    // Into a variant: each absent value keeps its own tag.
    new object[] { Pick + "export function c(n) { let v = 'a'; if (n > 0) v = pick(n); return String(v) + typeof v; }", "c", new object[] { 0.0, 1.0, 2.0, 3.0 }, new[] { "astring", "nullobject", "undefinedundefined", "3number" } },
    // A parameter a call leaves out is undefined; a null from elsewhere is null.
    new object[] {
      "function g(p, q) { return q; }\nexport function d(n) { const r = n > 0 ? g(1) : n < 0 ? null : g(1, n); return String(r) + typeof r; }",
      "d", new object[] { 1.0, -1.0, 0.0 }, new[] { "undefinedundefined", "nullobject", "0number" }
    },
    // A string both reach is a variant (ADR 0300): a reference has one null, a variant a tag for each.
    new object[] {
      "export function s(n) { let x = 'a'; if (n > 0) x = null; if (n > 1) x = undefined; return String(x) + typeof x + String(x === null) + String(x === undefined) + String(x == null) + (x ?? 'z'); }",
      "s", new object[] { 0.0, 1.0, 2.0 }, new[] { "astringfalsefalsefalsea", "nullobjecttruefalsetruez", "undefinedundefinedfalsetruetruez" }
    },
    // A truth value both reach: ToBoolean makes false of both, ToNumber 0 of null and a NaN of undefined.
    new object[] {
      "export function e(n) { let t = true; if (n > 0) t = null; if (n > 1) t = undefined; return String(t) + String(t ? 1 : 0) + String(t + 1) + typeof t; }",
      "e", new object[] { 0.0, 1.0, 2.0 }, new[] { "true12boolean", "null01object", "undefined0NaNundefined" }
    }
  ];

  private static IrModule Imported(string source) {
    var result = JavaScriptFrontend.Import("snippet.mjs", source);
    Assert.That(result.Diagnostics, Is.Empty, string.Join("\n", result.Diagnostics));
    return result.Module!;
  }

  /// <summary>The place is an optional of both missing values, not a variant: the number stays typed.</summary>
  [Test]
  public void ThePlace_IsAnOptionalOfBoth() {
    var module = Imported(Pick + "export function a(n) { return String(pick(n)); }");
    Assert.That(module.Functions.Single(function => function.Name == "pick").ReturnType.ToString(), Is.EqualTo("f64?{null|undefined}"));
    Assert.That(module.DynamicSemantics, Is.Null);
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
    var folder = Path.Combine(Path.GetTempPath(), "polypiler-jsmissing-" + Guid.NewGuid().ToString("N"));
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
      Assert.That(arguments.Select(argument => method.Invoke(null, [argument])), Is.EqualTo(node), csharp);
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

  /// <summary>A string both reach is a variant, which tells null, undefined and a string apart.</summary>
  [Test]
  public void AStringBothReach_IsAVariant() {
    var module = Imported("export function s(n) { let x = 'a'; if (n > 0) x = null; if (n > 1) x = undefined; return String(x); }");
    Assert.That(module.Functions.Single(function => function.Name == "s").Locals.Where(local => local.Name == "x").Select(local => local.Type), Is.Not.Empty.And.All.EqualTo(IrType.Variant));
  }

  /// <summary>
  /// Error path and boundary: arithmetic of a <c>BigInt</c> both reach adds where it holds the BigInt and traps where it holds
  /// <c>null</c> or <c>undefined</c>, where node throws its TypeError (#2850).
  /// </summary>
  [TestCase(0, "2")]
  [TestCase(1, null)]
  [TestCase(2, null)]
  public void ABigIntBothReach_InArithmetic_TrapsWhereNodeThrows(double n, string? expected) {
    var module = Imported("export function f(n) { let x = 1n; if (n > 0) x = null; if (n > 1) x = undefined; return String(x + 1n); }");
    if (expected is null)
      Assert.That(() => IrInterpreter.Call(module, "f", [n]), Throws.Exception);
    else
      Assert.That(IrInterpreter.Call(module, "f", [n]), Is.EqualTo(expected));
  }

}
