using System;
using System.Diagnostics;
using System.IO;
using System.Linq;
using System.Reflection;
using NUnit.Framework;
using Polypiler.Backends.Testing;
using Polypiler.Cli;
using Polypiler.Core;
using Polypiler.Core.Backends.CSharp;
using Polypiler.Core.Backends.JavaScript;
using Polypiler.Core.Backends.Perl;
using Polypiler.Core.Frontends.JavaScript;
using Polypiler.Core.IR;
using Polypiler.Prototype.Testing;

namespace Polypiler.Tests.Frontends.JavaScript;

/// <summary>
/// The operations on a whole view that may be null (#4792, ADR 0305): <c>Array.from</c> and a spread of it, and its
/// <c>slice</c>, <c>subarray</c>, <c>fill</c> and <c>set</c>, as <c>asymmetric/faest.js</c> returns <c>Array.from(message)</c> of a
/// <c>message</c> that starts as null. Each traps where the view is none, as node throws a TypeError. The expected values are
/// node's (22.23.3), which the end-to-end test runs on the source itself.
/// </summary>
[TestFixture]
public sealed class JavaScriptOptionalViewOperationTests {

  /// <summary>Each function takes k: 0 for a view that is null, otherwise a view of the last k - 1 elements of 1, 2, 3, 4.</summary>
  private const string Source = """
    /** @param {uint8[]} r @returns {int32} */
    function digest(r) { let h = 1; for (let i = 0; i < r.length; ++i) h = (h * 11 + r[i]) % 1000003; return h; }
    /** @param {int32} k @returns {uint8} */
    function late(k) { if (k < 9) throw new Error("the argument ran"); return 1; }
    /** @param {int32} k @returns {int32} */
    export function from(k) {
      const a = new Uint8Array([1, 2, 3, 4]);
      /** @type {Uint8Array} */
      let m = null;
      if (k > 0) m = a.subarray(5 - k);
      return digest(Array.from(m));
    }
    /** @param {int32} k @returns {int32} */
    export function spread(k) {
      const a = new Uint8Array([1, 2, 3, 4]);
      /** @type {Uint8Array} */
      let m = null;
      if (k > 0) m = a.subarray(5 - k);
      return digest([...m]);
    }
    /** @param {int32} k @returns {int32} */
    export function joined(k) {
      const a = new Uint8Array([1, 2, 3, 4]);
      /** @type {Uint8Array} */
      let m = null;
      if (k > 0) m = a.subarray(5 - k);
      return digest([7, ...m, 9]);
    }
    /** @param {int32} k @returns {int32} */
    export function pushed(k) {
      const a = new Uint8Array([1, 2, 3, 4]);
      /** @type {Uint8Array} */
      let m = null;
      if (k > 0) m = a.subarray(5 - k);
      /** @type {uint8[]} */
      const r = [9];
      r.push(...m);
      return digest(r);
    }
    /** @param {int32} k @returns {int32} */
    export function sliced(k) {
      const a = new Uint8Array([1, 2, 3, 4]);
      /** @type {Uint8Array} */
      let m = null;
      if (k > 0) m = a.subarray(5 - k);
      const copy = m.slice();
      a[3] = 8;
      return digest(Array.from(copy));
    }
    /** @param {int32} k @returns {int32} */
    export function part(k) {
      const a = new Uint8Array([1, 2, 3, 4]);
      /** @type {Uint8Array} */
      let m = null;
      if (k > 0) m = a.subarray(5 - k);
      const copy = m.slice(1, -1);
      return digest(Array.from(copy));
    }
    /** @param {int32} k @returns {int32} */
    export function cut(k) {
      const a = new Uint8Array([1, 2, 3, 4]);
      /** @type {Uint8Array} */
      let m = null;
      if (k > 0) m = a.subarray(5 - k);
      const rest = m.subarray(1);
      a[3] = 8;
      return digest(Array.from(rest));
    }
    /** @param {int32} k @returns {int32} */
    export function filled(k) {
      const a = new Uint8Array([1, 2, 3, 4]);
      /** @type {Uint8Array} */
      let m = null;
      if (k > 0) m = a.subarray(5 - k);
      m.fill(7);
      return digest(Array.from(a));
    }
    /** @param {int32} k @returns {int32} */
    export function written(k) {
      const a = new Uint8Array([1, 2, 3, 4]);
      /** @type {Uint8Array} */
      let m = null;
      if (k > 0) m = a.subarray(5 - k);
      m.set(new Uint8Array([6]), k > 1 ? k - 2 : 0);
      return digest(Array.from(a));
    }
    /** @param {int32} k @returns {int32} */
    export function read(k) {
      const a = new Uint8Array([1, 2, 3, 4]);
      /** @type {Uint8Array} */
      let m = null;
      if (k > 0) m = a.subarray(5 - k);
      const b = new Uint8Array(4);
      b.set(m);
      return digest(Array.from(b));
    }
    /** @param {int32} k @returns {int32} */
    export function setLate(k) {
      const a = new Uint8Array([1, 2, 3, 4]);
      /** @type {Uint8Array} */
      let m = null;
      if (k > 0) m = a.subarray(5 - k);
      m.set(new Uint8Array([late(k)]));
      return 0;
    }
    /** @param {int32} k @returns {int32} */
    export function fillLate(k) {
      const a = new Uint8Array([1, 2, 3, 4]);
      /** @type {Uint8Array} */
      let m = null;
      if (k > 0) m = a.subarray(5 - k);
      m.fill(late(k));
      return 0;
    }
    """;

  private static readonly string[] _functions = ["from", "spread", "joined", "pushed", "sliced", "part", "cut", "filled", "written", "read"];

  private static readonly Lazy<ImportResult> _imported = new(() => JavaScriptFrontend.Import("m.mjs", Source));

  private static IrModule Module {
    get {
      Assert.That(_imported.Value.Module, Is.Not.Null, string.Join("; ", _imported.Value.Diagnostics));
      Assert.That(IrVerifier.Verify(_imported.Value.Module!), Is.Empty);
      return _imported.Value.Module!;
    }
  }

  private static readonly Lazy<GeneratedCSharp> _compiled = new(() => GeneratedCSharp.Compile(LegalizedCSharp.Emit(Module, CSharpProfile.Default)[0].Content, false));

  private static double CSharp(string function, int k) => Convert.ToDouble(_compiled.Value.Method(function).Invoke(null, [k]));

  /// <summary>
  /// Happy path and boundaries: a view of no element, of one, of two and of the whole array. What <c>fill</c>, <c>set</c> and a
  /// store into the array write is seen through the array and through <c>subarray</c>, never through the copy of <c>slice</c>.
  /// </summary>
  [TestCase("from", 1, 15, 158, 16251)]
  [TestCase("spread", 1, 15, 158, 16251)]
  [TestCase("joined", 207, 2231, 24374, 916631)]
  [TestCase("pushed", 20, 224, 2457, 294430)]
  [TestCase("sliced", 1, 15, 158, 16251)]
  [TestCase("part", 1, 1, 1, 146)]
  [TestCase("cut", 1, 1, 19, 1614)]
  [TestCase("filled", 16251, 16254, 16298, 24889)]
  [TestCase("written", null, 16253, 16253, 16253)]
  [TestCase("read", 14641, 19965, 19118, 16251)]
  public void AnOperationOnAViewThatIsThere_GivesWhatNodeGives(string function, int? none, int one, int two, int all) {
    foreach (var (k, expected) in new (int, int?)[] { (1, none), (2, one), (3, two), (5, all) })
      if (expected is { } value) {
        Assert.That(Convert.ToDouble(IrInterpreter.Call(Module, function, [k])), Is.EqualTo(value), $"{function}({k})");
        Assert.That(CSharp(function, k), Is.EqualTo(value), $"{function}({k}) in C#");
      } else {
        // set of one element into a view of none is node's RangeError.
        Assert.That(() => IrInterpreter.Call(Module, function, [k]), Throws.Exception);
        Assert.That(() => CSharp(function, k), Throws.Exception);
      }
  }

  /// <summary>Error path: every operation traps where the view is none, where node throws a TypeError.</summary>
  [TestCaseSource(nameof(_functions))]
  public void AnOperationOnANullView_Traps(string function) {
    Assert.That(() => IrInterpreter.Call(Module, function, [0]), Throws.InstanceOf<IrTrapException>().With.Property("Trap").EqualTo(IrTrap.MissingValue));
    Assert.That(() => CSharp(function, 0), Throws.InstanceOf<TargetInvocationException>().With.InnerException.InstanceOf<InvalidOperationException>());
  }

  /// <summary>Error path: a method of null throws before its arguments run; of a view that is there, the argument's own error is thrown.</summary>
  [TestCase("setLate")]
  [TestCase("fillLate")]
  public void TheArgumentsOfAMethodOfANullView_DoNotRun(string function) {
    Assert.That(() => CSharp(function, 0), Throws.InstanceOf<TargetInvocationException>().With.InnerException.InstanceOf<InvalidOperationException>());
    Assert.That(() => CSharp(function, 2), Throws.InstanceOf<TargetInvocationException>().With.InnerException.Message.Contains("the argument ran"));
  }

  /// <summary>
  /// Boundary: a variable of the module that an argument of <c>set</c> replaces (#3938) is written where it pointed before the argument ran,
  /// and one that is null throws before the argument runs: node gives 942, and a TypeError with <c>ran</c> still 0.
  /// </summary>
  [Test]
  public void AViewOfTheModuleAnArgumentReplaces_IsTheOneBeforeTheArguments() {
    const string Replacing = """
      const A = new Uint8Array([1, 2, 3, 4]);
      /** @type {Uint8Array} */
      let M = null;
      let ran = 0;
      /** @param {int32} k */
      function open(k) { M = null; if (k > 0) M = A.subarray(1); }
      /** @returns {uint8} */
      function swap() { ran = 1; M = A.subarray(2); return 9; }
      /** @param {int32} k @returns {int32} */
      export function swapped(k) {
        open(k);
        M.set(new Uint8Array([swap()]), 1);
        return A[2] * 100 + A[3] * 10 + M.length;
      }
      /** @returns {int32} */
      export function hasRun() { return ran; }
      """;
    var module = JavaScriptFrontend.Import("m.mjs", Replacing).Module!;
    Assert.That(IrVerifier.Verify(module), Is.Empty);
    var compiled = GeneratedCSharp.Compile(LegalizedCSharp.Emit(module, CSharpProfile.Default)[0].Content, false);
    Assert.That(() => compiled.Method("swapped").Invoke(null, [0]), Throws.InstanceOf<TargetInvocationException>().With.InnerException.InstanceOf<InvalidOperationException>());
    Assert.That(Convert.ToDouble(compiled.Method("hasRun").Invoke(null, [])), Is.Zero);
    Assert.That(Convert.ToDouble(compiled.Method("swapped").Invoke(null, [1])), Is.EqualTo(942));
    Assert.That(Convert.ToDouble(compiled.Method("hasRun").Invoke(null, [])), Is.EqualTo(1));
  }

  /// <summary>Happy path in the targets themselves: CPython, perl and JavaScript compute what node computes of the source.</summary>
  [Test, Category("EndToEnd")]
  public void TheTargets_ComputeWhatNodeComputes() {
    const string Rows = """

      for (const f of [FUNCTIONS]) for (const k of [0, 1, 2, 3, 5]) { let t; try { t = String(f(k)); } catch (e) { t = "trap"; } console.log(t); }
      """;
    var script = Rows.Replace("FUNCTIONS", string.Join(", ", _functions), StringComparison.Ordinal);
    var expected = Node(Source + script);
    Assert.That(expected.Split('\n'), Has.Length.EqualTo(_functions.Length * 5).And.Some.EqualTo("916631"));
    Assert.That(Node(LegalizedJavaScript.Emit(Module, JavaScriptProfile.Default).Single().Content + script), Is.EqualTo(expected));

    var translated = PythonFixtures.Translate(Module);
    Assert.That(translated.Source, Is.Not.Null, string.Join("; ", translated.Problems));
    var python = translated.Source + $$"""


      for f in [{{string.Join(", ", _functions.Select(name => name == "from" ? "from_" : name))}}]:
          for k in [0, 1, 2, 3, 5]:
              try:
                  t = str(int(f(k)))
              except Exception:
                  t = "trap"
              print(t)
      """;
    Assert.That(RunFile("python3", ".py", python), Is.EqualTo(expected), python);

    var legalized = PerlEmitter.Legalize(Module, () => PrecomputedImplementations.Module, PerlProfile.Default, FloatMode.Accurate);
    Assert.That(PerlEmitter.Check(legalized, PerlProfile.Default), Is.Empty);
    var module = PerlEmitter.Emit(legalized, PerlProfile.Default).Single(file => file.Path.EndsWith(".pm", StringComparison.Ordinal)).Content;
    // The script runs the module's code itself, which ends at __END__.
    var perl = module[..module.IndexOf("\n__END__", StringComparison.Ordinal)] + $$"""

      package main;
      for my $f (qw({{string.Join(" ", _functions)}})) {
        my $code = M->can($f) || M->can($f . "_");
        for my $k (0, 1, 2, 3, 5) { my $t = eval { $code->($k) }; print defined $t ? $t : "trap", "\n"; }
      }
      """;
    Assert.That(RunFile(Polypiler.Tests.Backends.Perl.PerlTool.Executable, ".pl", perl), Is.EqualTo(expected), perl);
  }

  private static string Node(string script) => RunFile("node", ".mjs", script);

  /// <summary>Runs a script from a file: Windows' perl cuts a program of this size off when it comes with <c>-e</c>.</summary>
  private static string RunFile(string program, string extension, string script) {
    var file = Path.Combine(TestContext.CurrentContext.WorkDirectory, "optional-view-operations-" + Guid.NewGuid().ToString("N") + extension);
    File.WriteAllText(file, script);
    try {
      return Run(program, file);
    } finally {
      File.Delete(file);
    }
  }

  private static string Run(string program, string file) {
    var start = new ProcessStartInfo(program, [file]) { RedirectStandardOutput = true, RedirectStandardError = true };
    using var process = Process.Start(start)!;
    var output = process.StandardOutput.ReadToEnd();
    var error = process.StandardError.ReadToEnd();
    process.WaitForExit();
    Assert.That(process.ExitCode, Is.Zero, error);
    return output.ReplaceLineEndings("\n").TrimEnd('\n');
  }
}
