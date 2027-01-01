using System;
using System.Collections.Generic;
using System.Diagnostics;
using System.IO;
using System.Linq;
using NUnit.Framework;
using Polypiler.Backends.Testing;
using Polypiler.Cli;
using Polypiler.Core;
using Polypiler.Core.Backends.CSharp;
using Polypiler.Core.Backends.Rust;
using Polypiler.Core.Frontends.JavaScript;
using Polypiler.Core.IR;
using Polypiler.Prototype.Testing;

namespace Polypiler.Tests.Frontends.JavaScript;

/// <summary>
/// A view a variable holds and passes to a constructor or a method that keeps it in a field (#2851), as asymmetric/cross.js's
/// <c>ExpandSk</c> passes <c>seedPk = seeds.subarray(…)</c> to <c>new CrossSecretKey</c>: the variable is the memory the field keeps,
/// made where the view is, so a write through the field reaches the array. The expected values are node's.
/// </summary>
[TestFixture]
public sealed class JavaScriptKeptViewTests {

  private const string Source = """
    class Key {
      /** @param {uint8[]} seed @param {int32} m */
      constructor(seed, m) {
        /** @type {uint8[]} */
        this.seed = seed;
        this.m = m;
      }
    }
    class Holder {
      constructor() { /** @type {uint8[]|null} */ this.kept = null; }
      /** @param {uint8[]} view */
      keep(view) { this.kept = view; }
    }
    /** @param {uint8[]} x @returns {int32} */
    function len(x) { return x.length; }
    /** @param {int32} n @returns {uint8[]} */
    function made(n) { const d = new Uint8Array(n + 2); for (let i = 0; i < d.length; ++i) d[i] = i + 1; return d; }
    /** @param {uint8[]} s @param {int32} m @returns {Key} */
    function wrap(s, m) { return new Key(s, m); }
    /** @param {int32} n @param {int32} way @returns {int32} */
    export function kept(n, way) {
      const d = made(n);
      const s = d.subarray(1, n + 1);
      const k = way === 0 ? new Key(s, 1) : way === 1 ? new Key(s, len(s)) : wrap(s, 3);
      if (k.seed.length > 0) k.seed[0] = 9;
      return k.seed.length * 1000 + d[1] * 100 + (k.seed.length > 0 ? k.seed[k.seed.length - 1] : 0) * 10 + k.m;
    }
    /** @param {int32} n @returns {int32} */
    export function fresh(n) {
      const d = new Uint8Array(n + 2);
      const s = d.subarray(0, n);
      const k = new Key(s, 2);
      if (n > 0) k.seed[n - 1] = 7;
      return k.seed.length * 100 + (n > 0 ? d[n - 1] : 0) * 10 + k.m;
    }
    /** @param {int32} n @returns {int32} */
    export function held(n) {
      const d = made(n);
      const s = d.subarray(1);
      const h = new Holder();
      h.keep(s);
      const kept = h.kept;
      if (kept !== null && kept.length > 0) kept[0] = 5;
      return kept === null ? -1 : kept.length * 100 + d[1] * 10 + len(s);
    }
    """;

  private static ImportResult _imported = null!;
  private static GeneratedCSharp _compiled = null!;

  [OneTimeSetUp]
  public static void Import() {
    _imported = JavaScriptFrontend.Import("views.mjs", Source);
    Assert.That(_imported.Diagnostics.Where(diagnostic => diagnostic.Severity == DiagnosticSeverity.Error), Is.Empty, string.Join("; ", _imported.Diagnostics));
    Assert.That(IrVerifier.Verify(_imported.Module!), Is.Empty);
    _compiled = GeneratedCSharp.Compile(LegalizedCSharp.Emit(_imported.Module!, CSharpProfile.Default)[0].Content, false);
  }

  private static double Call(string function, params object[] arguments) {
    var interpreted = Convert.ToDouble(IrInterpreter.Call(_imported.Module!, function, arguments));
    Assert.That(Convert.ToDouble(_compiled.Method(function).Invoke(null, arguments)), Is.EqualTo(interpreted), "C#");
    return interpreted;
  }

  /// <summary>
  /// Happy path, boundaries and equivalence: the view of a typed array a function returns, kept by a constructor called directly, beside
  /// a call that reads it, and through a function that passes it on; empty, of one element and of three. The write through the
  /// field is seen by the array.
  /// </summary>
  [TestCase(0, 0, 201)]
  [TestCase(0, 1, 200)]
  [TestCase(0, 2, 203)]
  [TestCase(1, 0, 1991)]
  [TestCase(1, 1, 1991)]
  [TestCase(1, 2, 1993)]
  [TestCase(3, 0, 3941)]
  [TestCase(3, 1, 3943)]
  [TestCase(3, 2, 3943)]
  public void AViewAVariableHolds_KeptByAConstructor(int n, int way, int node) => Assert.That(Call("kept", n, way), Is.EqualTo(node));

  /// <summary>Equivalence: the view of a typed array the function makes, from its start.</summary>
  [TestCase(0, 2)]
  [TestCase(1, 172)]
  [TestCase(3, 372)]
  public void AViewOfANewTypedArray_KeptByAConstructor(int n, int node) => Assert.That(Call("fresh", n), Is.EqualTo(node));

  /// <summary>Equivalence: a method keeps the view in a field that may be null, and the variable is read again after.</summary>
  [TestCase(0, 151)]
  [TestCase(1, 252)]
  [TestCase(3, 454)]
  public void AViewAVariableHolds_KeptByAMethod(int n, int node) => Assert.That(Call("held", n), Is.EqualTo(node));

  /// <summary>
  /// Equivalence: a class the module exports has no copy of its constructor for views (#2839), so the parameter it keeps in a
  /// field is the memory of what it is given - a view of the file, a typed array from outside - as asymmetric/cross.js's
  /// CrossRoot and CrossSecretKey of a script are.
  /// </summary>
  [TestCase("kept", 3, 0, 3941)]
  [TestCase("kept", 1, 2, 1993)]
  [TestCase("fresh", 3, -1, 372)]
  public void AnExportedClass_KeepsTheMemory(string function, int n, int way, int node) {
    var imported = JavaScriptFrontend.Import("exported.mjs", Source.Replace("class Key {", "export class Key {", StringComparison.Ordinal));
    Assert.That(imported.Diagnostics.Where(diagnostic => diagnostic.Severity == DiagnosticSeverity.Error), Is.Empty, string.Join("; ", imported.Diagnostics));
    object[] arguments = way < 0 ? [n] : [n, way];
    Assert.That(Convert.ToDouble(IrInterpreter.Call(imported.Module!, function, arguments)), Is.EqualTo(node));
    var compiled = GeneratedCSharp.Compile(LegalizedCSharp.Emit(imported.Module!, CSharpProfile.Default)[0].Content, false);
    Assert.That(Convert.ToDouble(compiled.Method(function).Invoke(null, arguments)), Is.EqualTo(node), "C#");
  }

  /// <summary>
  /// More ways a kept view and its array are read and written after: the view assigned again before and after it is kept, captured
  /// by a function, kept in a loop, written by another function, kept in part, kept beside the array it is of, kept by an exported
  /// function and of 32-bit elements. Each entry is <c>f(4)</c> of node.
  /// </summary>
  private const string Shapes = """
    class Key {
      /** @param {uint8[]} seed */
      constructor(seed) { /** @type {uint8[]} */ this.seed = seed; }
    }
    class Part {
      /** @param {uint8[]} seed */
      constructor(seed) { /** @type {uint8[]} */ this.seed = seed.subarray(1); }
    }
    class Wide {
      /** @param {int32[]} v */
      constructor(v) { /** @type {int32[]} */ this.v = v; }
    }
    class Box { constructor() { /** @type {uint8[]} */ this.v = new Uint8Array(1); } }
    /** @param {int32} n @returns {uint8[]} */
    function made(n) { const d = new Uint8Array(n + 6); for (let i = 0; i < d.length; ++i) d[i] = i + 1; return d; }
    /** @param {uint8[]} x */
    function written(x) { x[0] = 66; x.fill(3, 1); }
    /** @param {Box} b @param {uint8[]} v */
    export function put(b, v) { b.v = v; }
    /** @param {int32} n @returns {int32} */
    export function before(n) { const d = made(n); let s = d.subarray(1, 5); s = d.subarray(2, 4); const k = new Key(s); k.seed[0] = 77; return d[2] * 100 + s[0] + k.seed.length; }
    /** @param {int32} n @returns {int32} */
    export function after(n) { const d = made(n); let s = d.subarray(1, 5); const k = new Key(s); s = d.subarray(3); s[0] = 55; k.seed[2] += 1; return d[3] * 100 + k.seed.length * 10 + s.length; }
    /** @param {int32} n @returns {int32} */
    export function captured(n) { const d = made(n); const s = d.subarray(1, 5); const g = () => s[0]; const k = new Key(s); k.seed[0] = 77; return g() * 100 + k.seed.length; }
    /** @param {int32} n @returns {int32} */
    export function loop(n) {
      const d = made(n), keys = [];
      for (let i = 0; i < 3; ++i) { const s = d.subarray(i, i + 2); keys.push(new Key(s)); }
      keys[1].seed[0] = 77;
      let t = 0;
      for (const k of keys) t += k.seed[0] + k.seed[1];
      return t;
    }
    /** @param {int32} n @returns {int32} */
    export function writer(n) { const d = made(n); const s = d.subarray(1, 5); const k = new Key(s); written(s); return k.seed[0] * 100 + k.seed[1] * 10 + d[5]; }
    /** @param {int32} n @returns {int32} */
    export function part(n) { const d = made(n); const s = d.subarray(1, 5); const k = new Part(s); k.seed[0] = 77; return d[2] * 100 + k.seed.length * 10 + s.length; }
    /** @param {int32} n @returns {int32} */
    export function beside(n) { const d = made(n); const s = d.subarray(1, 5); const k = new Key(s), l = new Key(d); l.seed[1] = 99; return k.seed[0] * 100 + l.seed.length + k.seed.length; }
    /** @param {int32} n @returns {int32} */
    export function outside(n) { const d = made(n); const s = d.subarray(1, 5); const b = new Box(); put(b, s); b.v[0] = 77; return d[1] * 100 + b.v.length; }
    /** @param {int32} n @returns {int32} */
    export function wide(n) { const d = new Int32Array(n + 4); const s = d.subarray(2, 6); const k = new Wide(s); k.v[1] = -5; s[0] = 1000; return d[3] * 100 + d[2] + k.v.length; }
    """;

  private static readonly (string Name, int Node)[] _shapes = [
    ("before", 7779), ("after", 5647), ("captured", 7704), ("loop", 165), ("writer", 6636), ("part", 7734), ("beside", 9914), ("outside", 7704), ("wide", 504),
  ];

  private static readonly Lazy<IrModule> _shaped = new(() => {
    var imported = JavaScriptFrontend.Import("shapes.mjs", Shapes);
    Assert.That(imported.Diagnostics.Where(diagnostic => diagnostic.Severity == DiagnosticSeverity.Error), Is.Empty, string.Join("; ", imported.Diagnostics));
    Assert.That(IrVerifier.Verify(imported.Module!), Is.Empty);
    return imported.Module!;
  });

  private static readonly Lazy<GeneratedCSharp> _shapedCSharp = new(() => GeneratedCSharp.Compile(LegalizedCSharp.Emit(_shaped.Value, CSharpProfile.Default)[0].Content, false));

  private static IEnumerable<TestCaseData> ShapeCases() => _shapes.Select(shape => new TestCaseData(shape.Name, shape.Node));

  /// <summary>Equivalence: the kept view and the array it is of stay one memory whatever is done with the variable beside it.</summary>
  [TestCaseSource(nameof(ShapeCases))]
  public void AKeptView_StaysTheMemoryOfItsArray(string function, int node) {
    Assert.That(Convert.ToDouble(IrInterpreter.Call(_shaped.Value, function, [4])), Is.EqualTo(node));
    Assert.That(Convert.ToDouble(_shapedCSharp.Value.Method(function).Invoke(null, [4])), Is.EqualTo(node), "C#");
  }

  /// <summary>Happy path in the targets themselves: CPython and perl compute what node computes.</summary>
  [TestCase("python", "py"), TestCase("perl", "pm"), Category("EndToEnd")]
  public void TheTargets_ComputeWhatNodeComputes(string target, string extension) {
    var directory = Directory.CreateTempSubdirectory("polypiler-kept-view-").FullName;
    try {
      var source = Path.Combine(directory, "shapes.mjs");
      File.WriteAllText(source, Shapes);
      using var messages = new StringWriter();
      Assert.That(Program.Run(["translate", source, "--from", "javascript", "--to", target, "--output", directory], messages, messages), Is.Zero, messages.ToString());
      var written = Directory.GetFiles(directory, "*." + extension, SearchOption.AllDirectories).Single();
      var text = File.ReadAllText(written);
      var names = _shapes.Select(shape => shape.Name);
      var run = target == "python"
        ? Run("python3", ["-I", "-c", text + "\n\nprint(" + string.Join(", ", names.Select(name => $"int({name}(4))")) + ")\n"])
        : Run(Polypiler.Tests.Backends.Perl.PerlTool.Executable, ["-e", $"require '{written.Replace('\\', '/')}'; print join(' ', {string.Join(", ", names.Select(name => $"{PerlPackage(text)}::{name}(4)"))});"]);
      Assert.That(run, Is.EqualTo(string.Join(" ", _shapes.Select(shape => shape.Node))), text);
    } finally {
      Directory.Delete(directory, true);
    }
  }

  private static string PerlPackage(string text) => text.Split('\n').First(line => line.StartsWith("package ", StringComparison.Ordinal))["package ".Length..].Trim(' ', ';', '\r', '{');

  private static string Run(string program, IEnumerable<string> arguments) {
    var start = new ProcessStartInfo(program) { RedirectStandardOutput = true, RedirectStandardError = true };
    foreach (var argument in arguments)
      start.ArgumentList.Add(argument);
    using var process = Process.Start(start)!;
    var errors = process.StandardError.ReadToEndAsync();
    var output = process.StandardOutput.ReadToEnd();
    process.WaitForExit();
    Assert.That(process.ExitCode, Is.Zero, errors.Result);
    return output.Trim();
  }

  /// <summary>Equivalence class: Rust, which has no type for a memory, refuses the kept view by name.</summary>
  [Test]
  public void Rust_RefusesTheKeptViewByName()
    => Assert.That(RustEmitter.Check(_shaped.Value, RustProfile.Default).Select(problem => problem.Message), Has.Some.Contains("memory<u8>"));

  /// <summary>Error path: a view given by a conditional, a view of an Array and the identity of two views are refused by name, never copied.</summary>
  [TestCase("const d = made(n); const s = n > 0 ? d.subarray(1, 3) : d; const k = new Key(s, 1); return k.seed.length;", "kept in a field, which is a view not made of a typed array here")]
  [TestCase("const d = made(n); const s = d.subarray(1, 3); const k = new Key(s, 1); return k.seed === s ? 1 : 0;", "===")]
  [TestCase("/** @type {float64[]} */ const d = [1, 2, 3]; const s = d.subarray(1); const k = new Key(s, 1); return k.seed.length;", "subarray")]
  public void WhatIsNoViewOfATypedArray_IsRefusedByName(string body, string named) {
    var imported = JavaScriptFrontend.Import("refused.mjs", Source + "\n/** @param {int32} n @returns {int32} */\nexport function refused(n) { " + body + " }\n");
    Assert.That(imported.Diagnostics.Where(diagnostic => diagnostic.Severity == DiagnosticSeverity.Error).Select(diagnostic => diagnostic.Message), Has.Some.Contains(named));
  }

}
