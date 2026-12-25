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
using Polypiler.Core.Backends.JavaScript;
using Polypiler.Core.Backends.Perl;
using Polypiler.Core.Backends.Rust;
using Polypiler.Core.Frontends.JavaScript;
using Polypiler.Core.IR;
using Polypiler.Prototype.Testing;

namespace Polypiler.Tests.Frontends.JavaScript;

/// <summary>
/// A view a variable or a field keeps that may be null (#2848, ADR 0305), as <c>asymmetric/faest.js</c> declares
/// <c>let message = null</c> and assigns <c>sm.subarray(...)</c> to it: an optional memory, which a read unwraps and which traps
/// where it holds none, as node throws a TypeError. The expected values are node's (22.23.3).
/// </summary>
[TestFixture]
public sealed class JavaScriptOptionalViewTests {

  private const string Source = """
    /** @param {Uint8Array} v @returns {int32} */
    function total(v) { let s = 0; for (let i = 0; i < v.length; ++i) s += v[i]; v[0] = 0; return s; }
    /** @param {int32} k @returns {int32} */
    export function local(k) {
      const sm = new Uint8Array([1, 2, 3, 4]);
      /** @type {Uint8Array} */
      let message = null;
      if (k > 0) message = sm.subarray(k - 1);
      if (message === null) return -1;
      return message.length * 1000 + total(message) * 10 + sm[k - 1];
    }
    /** @param {int32} k @returns {int32} */
    export function thrown(k) {
      /** @type {Uint8Array} */
      let m = null;
      const a = new Uint8Array(k);
      if (k > 0) m = a.subarray(1);
      return m.length;
    }
    class Holder {
      constructor() {
        /** @type {Uint8Array} */
        this.m = null;
      }
      /** @param {Uint8Array} b @returns {int32} */
      take(b) { this.m = b.subarray(1); return this.m === null ? -1 : this.m.length; }
    }
    /** @param {int32} k @returns {int32} */
    export function field(k) { const h = new Holder(); const before = h.m === null ? 1 : 0; return before * 100 + h.take(new Uint8Array(k + 1)); }
    /** @param {int32} k @returns {boolean} */
    export function loose(k) {
      /** @type {Uint8Array} */
      let m = null;
      const a = new Uint8Array(2);
      if (k > 1) m = a.subarray(2);
      return m == undefined;
    }
    """;

  private static readonly Lazy<ImportResult> _imported = new(() => JavaScriptFrontend.Import("m.mjs", Source));

  private static IrModule Module {
    get {
      Assert.That(_imported.Value.Module, Is.Not.Null, string.Join("; ", _imported.Value.Diagnostics));
      Assert.That(IrVerifier.Verify(_imported.Value.Module!), Is.Empty);
      return _imported.Value.Module!;
    }
  }

  private static readonly Lazy<GeneratedCSharp> _compiled = new(() => GeneratedCSharp.Compile(LegalizedCSharp.Emit(Module, CSharpProfile.Default)[0].Content, false));

  /// <summary>What node prints for k of 0, 1, 2 and 4: local, thrown (a TypeError where null), field and loose.</summary>
  private static readonly (int K, double Local, double? Thrown, double Field, bool Loose)[] _node =
    [(0, -1, null, 100, true), (1, 4100, 0, 101, true), (2, 3090, 1, 102, false), (4, 1040, 3, 104, false)];

  private static object Call(string function, int k) {
    var result = IrInterpreter.Call(Module, function, [k]);
    Assert.That(_compiled.Value.Method(function).Invoke(null, [k]), Is.EqualTo(result), "C#");
    return result!;
  }

  /// <summary>Happy path and boundaries: a local declared null and assigned a view on one branch, a view of all of the array and of its end.</summary>
  [TestCase(0)]
  [TestCase(1)]
  [TestCase(2)]
  [TestCase(4)]
  public void ALocalViewThatMayBeNull_ReadsAsNodeDoes(int k) {
    var node = _node.Single(row => row.K == k);
    Assert.That(Convert.ToDouble(Call("local", k)), Is.EqualTo(node.Local));
    Assert.That(Convert.ToDouble(Call("field", k)), Is.EqualTo(node.Field));
    Assert.That(Call("loose", k), Is.EqualTo(node.Loose));
    var local = Module.Functions.Single(function => function.Name == "local").Locals.Single(variable => variable.Name == "message");
    Assert.That(local.Type, Is.EqualTo(IrType.Optional(IrType.Memory(IrType.U8))));
  }

  /// <summary>Error path: the length of a view that is null traps where node throws a TypeError; an empty view is none.</summary>
  [Test]
  public void TheLengthOfANullView_Traps() {
    Assert.That(() => IrInterpreter.Call(Module, "thrown", [0]), Throws.Exception);
    Assert.That(() => _compiled.Value.Method("thrown").Invoke(null, [0]), Throws.Exception);
    Assert.That(Convert.ToDouble(Call("thrown", 1)), Is.EqualTo(0));
    Assert.That(Convert.ToDouble(Call("thrown", 4)), Is.EqualTo(3));
  }

  /// <summary>Error path: an optional span is no type of a variable, since a span may be of the stack; an optional memory is.</summary>
  [Test]
  public void AnOptionalSpan_IsNoStorableType() {
    Assert.That(IrType.Optional(IrType.Span(IrType.U8)).IsStorable, Is.False);
    Assert.That(IrType.Optional(IrType.Memory(IrType.U8)).IsStorable, Is.True);
    Assert.That(IrType.Memory(IrType.U8).IsOptionalValue, Is.True);
    Assert.That(IrType.Span(IrType.U8).IsOptionalValue, Is.False);
  }

  /// <summary>Equivalence class: Rust, which keeps no memory, refuses the optional memory by name.</summary>
  [Test]
  public void Rust_RefusesTheOptionalMemoryByName()
    => Assert.That(RustEmitter.Check(Module, RustProfile.Default).Select(problem => problem.Message), Has.Some.Contains("memory<u8>?"));

  /// <summary>Equivalence classes: Python holds None, Perl undef and JavaScript null where the view is none.</summary>
  [Test]
  public void TheOtherTargets_SpellNoneAsTheirAbsentValue() {
    Assert.That(Python(), Does.Contain("message: _PlyView | None = None"));
    Assert.That(Perl(), Does.Contain("my $message = undef;"));
    Assert.That(Script(), Does.Contain("message = null"));
  }

  /// <summary>Happy path in the targets themselves: CPython, perl and node compute what node computes of the source.</summary>
  [Test, Category("EndToEnd")]
  public void TheTargets_ComputeWhatNodeComputes() {
    var expected = string.Join("\n", _node.Select(row => $"{row.Local} {(row.Thrown is { } length ? length.ToString(System.Globalization.CultureInfo.InvariantCulture) : "trap")} {row.Field} {(row.Loose ? "true" : "false")}"));
    var ks = string.Join(", ", _node.Select(row => row.K));
    var python = Python() + $$"""


      for k in [{{ks}}]:
          try:
              t = str(int(thrown(k)))
          except Exception:
              t = "trap"
          print(int(local(k)), t, int(field_(k)), "true" if loose(k) else "false")
      """;
    Assert.That(Run("python3", ["-I", "-c", python]), Is.EqualTo(expected), python);
    var module = Perl();
    // The script runs the module's code itself, which ends at __END__.
    var perl = module[..module.IndexOf("\n__END__", StringComparison.Ordinal)] + $$"""

      package main;
      for my $k ({{ks}}) {
        my $t = eval { M::thrown($k) }; $t = defined $t ? $t : "trap";
        print M::local_($k), " ", $t, " ", M::field($k), " ", (M::loose($k) ? "true" : "false"), "\n";
      }
      """;
    Assert.That(Run(PerlTool(), ["-e", perl]), Is.EqualTo(expected), perl);
    var script = Script() + $$"""

      for (const k of [{{ks}}]) { let t; try { t = String(thrown(k)); } catch (e) { t = "trap"; } console.log(local(k), t, field(k), loose(k)); }
      """;
    var file = Path.Combine(TestContext.CurrentContext.WorkDirectory, "optional-view-" + Guid.NewGuid().ToString("N") + ".mjs");
    File.WriteAllText(file, script);
    try {
      Assert.That(Run("node", [file]), Is.EqualTo(expected), script);
    } finally {
      File.Delete(file);
    }
  }

  private static string Python() {
    var translated = PythonFixtures.Translate(Module);
    Assert.That(translated.Source, Is.Not.Null, string.Join("; ", translated.Problems));
    return translated.Source!;
  }

  private static string Perl() {
    var legalized = PerlEmitter.Legalize(Module, () => PrecomputedImplementations.Module, PerlProfile.Default, FloatMode.Accurate);
    Assert.That(PerlEmitter.Check(legalized, PerlProfile.Default), Is.Empty);
    return PerlEmitter.Emit(legalized, PerlProfile.Default).Single(file => file.Path.EndsWith(".pm", StringComparison.Ordinal)).Content;
  }

  private static string Script() => LegalizedJavaScript.Emit(Module, JavaScriptProfile.Default).Single().Content;

  private static string PerlTool() => Polypiler.Tests.Backends.Perl.PerlTool.Executable;

  private static string Run(string program, IEnumerable<string> arguments) {
    var start = new ProcessStartInfo(program, arguments) { RedirectStandardOutput = true, RedirectStandardError = true };
    using var process = Process.Start(start)!;
    var output = process.StandardOutput.ReadToEnd();
    var error = process.StandardError.ReadToEnd();
    process.WaitForExit();
    Assert.That(process.ExitCode, Is.Zero, error);
    return output.ReplaceLineEndings("\n").TrimEnd('\n');
  }
}
