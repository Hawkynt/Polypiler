using System;
using System.Diagnostics;
using System.IO;
using System.Linq;
using NUnit.Framework;
using Polypiler.Core;
using Polypiler.Core.Backends.Perl;
using Polypiler.Core.Frontends.JavaScript;
using Polypiler.Core.Optimize;
using Polypiler.Core.Recognize;
using Polypiler.Core.IR;
using static Polypiler.Tests.Backends.Perl.PerlIr;

namespace Polypiler.Tests.Backends.Perl;

/// <summary>
/// A store into a typed array under its own length guard (#3650), as the JavaScript frontend lowers <c>t[i] = v</c>,
/// which JavaScript ignores outside the array: where the guard is unsigned, or the range analysis proves the index
/// never negative, Perl writes a plain element store, and keeps the checked one otherwise. Every function runs under
/// perl against node's values for the same JavaScript.
/// </summary>
[TestFixture]
public sealed class PerlGuardedStoreTests {

  private static readonly IrType _words = IrType.Array(IrType.U32);

  private static IrModule Module() {
    var t = L("t", _words);
    var i = L("i", IrType.I32);
    var v = L("v", IrType.U32);
    var ft = L("t", _words);
    var n = L("n", IrType.I32);
    var k = L("k", IrType.I32);
    var at = L("t", _words);
    var ai = L("i", IrType.I32);
    var av = L("v", IrType.U32);
    var bt = L("t", _words);
    var bi = L("i", IrType.I32);
    var bv = L("v", IrType.U32);
    return new IrModule("Guarded", [
      // if ((uint)t.length > (uint)i) t[i] = v;
      Function("unsigned", _words, [t, i, v],
        new IrIf(Bin(IrBinaryOp.Greater, new IrConvert(IrType.U32, new IrArrayLength(R(t))), new IrConvert(IrType.U32, R(i))),
          Block(new IrStore(R(t), R(i), R(v))), null),
        new IrReturn(R(t))),
      // for (let k = 0; k < n; k++) if (t.length > k) t[k] = k;
      Function("filled", _words, [ft, n],
        new IrDeclare(k, I(0)),
        new IrWhile(Bin(IrBinaryOp.Less, R(k), R(n)), Block(
          new IrIf(Bin(IrBinaryOp.Less, R(k), new IrArrayLength(R(ft))), Block(new IrStore(R(ft), R(k), new IrConvert(IrType.U32, R(k)))), null),
          new IrAssign(k, Bin(IrBinaryOp.AddChecked, R(k), I(1))))),
        new IrReturn(R(ft))),
      // if (t.length > i) t[i] = v; of an i of any sign: the checked store stays.
      Function("any", _words, [at, ai, av],
        new IrIf(Bin(IrBinaryOp.Greater, new IrArrayLength(R(at)), R(ai)), Block(new IrStore(R(at), R(ai), R(av))), null),
        new IrReturn(R(at))),
      // A guard of another array: the checked store stays.
      Function("other", _words, [bt, bi, bv],
        new IrIf(Bin(IrBinaryOp.Greater, new IrConvert(IrType.U32, new IrArrayLength(R(bt))), new IrConvert(IrType.U32, I(0))),
          Block(new IrStore(R(bt), R(bi), R(bv))), null),
        new IrReturn(R(bt))),
    ]);
  }

  /// <summary>The body of one emitted sub, from its <c>sub</c> line to the next.</summary>
  private static string Sub(string source, string name) {
    var start = source.IndexOf($"sub {name} ", StringComparison.Ordinal);
    Assert.That(start, Is.GreaterThanOrEqualTo(0), source);
    var end = source.IndexOf("\nsub ", start + 1, StringComparison.Ordinal);
    return end < 0 ? source[start..] : source[start..end];
  }

  /// <summary>Happy path and equivalence classes: an unsigned guard and a signed one of a counter are plain stores; any other stays checked.</summary>
  [Test]
  public void Emission_IsAPlainStoreWhereTheGuardProvesIt() {
    var source = Legalized(Module());
    TestContext.Out.WriteLine(source);
    Assert.Multiple(() => {
      Assert.That(Sub(source, "unsigned"), Does.Not.Contain("IndexOutOfRange"), "an unsigned guard admits no negative index");
      Assert.That(Sub(source, "filled"), Does.Not.Contain("IndexOutOfRange"), "a counter from 0 is never negative");
      Assert.That(Sub(source, "any"), Does.Contain("IndexOutOfRange"), "an index of any sign keeps the check");
      Assert.That(Sub(source, "other"), Does.Contain("IndexOutOfRange"), "a guard of another index keeps the check");
    });
  }

  /// <summary>
  /// Boundaries: i = 0 and length - 1 store, length and -1 are ignored without a trap, as node ignores them; of an index
  /// of any sign the IR's checked store traps on -1. Node: <c>t = Uint32Array.of(1, 2, 3); t[i] = 9</c>.
  /// </summary>
  [Test]
  public void Values_AgreeWithNode() {
    var module = Module();
    Assert.That(PerlEmitter.Check(module), Is.Empty);
    RunPerl(Legalized(module), "Guarded", """
      sub is { my ($got, $want, $what) = @_; die "$what: got $got, want $want\n" unless $got eq $want; }
      sub dies { my ($code, $what) = @_; die "$what: did not die\n" if eval { $code->(); 1 }; }
      is(join(',', @{Guarded::unsigned([1, 2, 3], 0, 9)}), '9,2,3', 'first');
      is(join(',', @{Guarded::unsigned([1, 2, 3], 2, 9)}), '1,2,9', 'last');
      is(join(',', @{Guarded::unsigned([1, 2, 3], 3, 9)}), '1,2,3', 'one past the end is ignored');
      is(join(',', @{Guarded::unsigned([1, 2, 3], -1, 9)}), '1,2,3', 'before the start is ignored');
      is(join(',', @{Guarded::unsigned([], 0, 9)}), '', 'empty');
      is(join(',', @{Guarded::filled([7, 7, 7], 5)}), '0,1,2', 'past the length is ignored');
      is(join(',', @{Guarded::filled([7, 7, 7], 2)}), '0,1,7', 'inside');
      is(join(',', @{Guarded::any([1, 2, 3], 1, 9)}), '1,9,3', 'any sign, inside');
      is(join(',', @{Guarded::any([1, 2, 3], 3, 9)}), '1,2,3', 'any sign, past the end');
      dies(sub { Guarded::any([1, 2, 3], -1, 9) }, 'any sign, negative traps as the IR says');
      is(join(',', @{Guarded::other([1, 2, 3], 1, 9)}), '1,9,3', 'another guard, inside');
      dies(sub { Guarded::other([1, 2, 3], 3, 9) }, 'another guard, past the end traps as the IR says');
      """);
  }

  /// <summary>
  /// The frontend's own shape: <c>t[i &gt;&gt;&gt; 0] = v</c>, which the frontend guards by the unsigned index it computes
  /// once, is a plain element store, as is one at a constant index under its guard. Node: of <c>new Uint32Array(3)</c>, i = 0 and 2 store,
  /// 3 and -1 are ignored, and <c>t[2]</c> grows by 8.
  /// </summary>
  private const string Script = """
    /** @param {number} i @param {number} v @returns {number} */
    export function guard(i, v) {
      const t = new Uint32Array(3);
      t[i >>> 0] = v;
      t[2] = t[2] + 8;
      return t[0] + 2 * t[1] + 4 * t[2];
    }
    """;

  private static string Imported() {
    var imported = JavaScriptFrontend.Import("guard.mjs", Script);
    Assert.That(imported.Diagnostics.Where(diagnostic => diagnostic.Severity == DiagnosticSeverity.Error), Is.Empty, string.Join("; ", imported.Diagnostics));
    return Legalized(Optimizer.Run(imported.Module!, new OptimizerOptions { Target = RuleTarget.Neutral }).Module);
  }

  /// <summary>Happy path of the imported shape: no checked store is left, and the values are node's on 0, length - 1, length and -1.</summary>
  [Test]
  public void TheImportedStore_IsPlain_AndGivesNodesValues() {
    var source = Imported();
    Assert.That(Sub(source, "guard"), Does.Not.Contain("my ($_a, $_i, $_x)"), source);
    RunPerl(source, "Guard", """
      sub is { my ($got, $want, $what) = @_; die "$what: got $got, want $want\n" unless $got == $want; }
      is(Guard::guard(0, 1), 33, 'first');
      is(Guard::guard(2, 1), 36, 'last');
      is(Guard::guard(3, 1), 32, 'one past the end is ignored');
      is(Guard::guard(-1, 1), 32, 'before the start is 2^32 - 1, ignored');
      """);
  }

  private static void RunPerl(string moduleSource, string packageName, string driverBody) {
    var dir = Path.Combine(Path.GetTempPath(), "polypiler-perl-guarded-" + Guid.NewGuid().ToString("N"));
    Directory.CreateDirectory(dir);
    try {
      File.WriteAllText(Path.Combine(dir, packageName + ".pm"), moduleSource);
      var script = Path.Combine(dir, "run.pl");
      File.WriteAllText(script, $"use strict;\nuse warnings;\nuse lib '.';\nuse {packageName};\n{driverBody}\nprint \"ok\\n\";\n");
      var psi = new ProcessStartInfo(PerlTool.Executable) {
        WorkingDirectory = dir,
        RedirectStandardOutput = true,
        RedirectStandardError = true,
        UseShellExecute = false
      };
      psi.ArgumentList.Add(script);
      using var process = Process.Start(psi)!;
      var stdout = process.StandardOutput.ReadToEnd();
      var stderr = process.StandardError.ReadToEnd();
      process.WaitForExit();
      Assert.That((process.ExitCode, stdout.Trim(), stderr), Is.EqualTo((0, "ok", "")), $"{stderr}\n--- pm ---\n{moduleSource}");
    } finally {
      Directory.Delete(dir, true);
    }
  }

}
