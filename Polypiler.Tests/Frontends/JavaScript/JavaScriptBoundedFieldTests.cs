using System.Diagnostics;
using System.IO;
using System.Linq;
using NUnit.Framework;
using Polypiler.Backends.Testing;
using Polypiler.Core.Backends.CSharp;
using Polypiler.Core.Backends.JavaScript;
using Polypiler.Core.Frontends.JavaScript;
using Polypiler.Core.IR;
using Polypiler.Prototype.Testing;

namespace Polypiler.Tests.Frontends.JavaScript;

/// <summary>
/// The int32 fields of an object parameter that an int32 copy reads bounded (#3405): cross.js's FpVecByMatrix computes
/// <c>p.n - p.k</c>, <c>i * nk</c> and <c>row + j</c> of int32 fields, whose differences and products leave the int32 in doubles. The copy
/// reads them as integers of [0, 2^15 - 1], so all of them are int32, and the guard tests that the fields hold such integers; any other
/// object runs the function itself. Every value as node gives it.
/// </summary>
[TestFixture]
public sealed class JavaScriptBoundedFieldTests {

  private const string Source = """
    class Params {
      /** @param {int32} n @param {int32} k */
      constructor(n, k) {
        /** @type {int32} */
        this.n = n;
        /** @type {int32} */
        this.k = k;
      }
    }
    class Moving {
      /** @param {int32} n */
      constructor(n) {
        /** @type {int32} */
        this.n = n;
      }
      grow() { this.n = this.n + 1; }
    }
    /** @param {Params} p @param {int32[]} e @returns {number} */
    function mul(p, e) {
      const nk = p.n - p.k;
      const acc = new Float64Array(nk);
      for (let i = 0; i < p.k; ++i) {
        const row = i * nk;
        for (let j = 0; j < nk; ++j) acc[j] += e[i] * ((row + j) % 7);
      }
      let sum = 0;
      for (let j = 0; j < nk; ++j) sum += acc[j] % 127;
      return sum;
    }
    /** @param {Moving} m @param {int32[]} e @returns {number} */
    function moved(m, e) { const half = m.n - 1; let s = 0; for (let j = 0; j < half; ++j) s += e[j & 1]; return s; }
    export function run(which) {
      const p = which === 0 ? new Params(5, 3) : which === 1 ? new Params(32767, 1) : which === 2 ? new Params(32768, 1) : which === 3 ? new Params(3, 3) : new Params(40000, 2);
      return mul(p, [3, 5, 7]);
    }
    export function step(n) { const m = new Moving(4); if (n > 0) m.grow(); return moved(m, [2, 9]); }
    class Early {
      /** @param {int32} n */
      constructor(n) {
        /** @type {number} */
        this.first = early(this, [3, 5, 7, 9]);
        /** @type {int32} */
        this.n = n;
      }
    }
    /** @param {Early} p @param {int32[]} t @returns {number} */
    function early(p, t) { const half = p.n - 1; let s = 0; for (let j = 0; j < half; ++j) s += t[j & 3]; return s; }
    export function made(n) { const p = new Early(n); return early(p, [3, 5, 7, 9]); }
    class Linked {
      /** @param {int32} n @param {Linked|null} other */
      constructor(n, other) {
        /** @type {int32} */
        this.n = n;
        if (other !== null) other.n = 3;
      }
    }
    /** @param {Linked} p @param {int32[]} t @returns {number} */
    function linked(p, t) {
      let s = 0;
      const half = p.n - 1;
      for (let j = 0; j < half; ++j) s += t[j & 3];
      const q = new Linked(1, p);
      return s * 10 + p.n + q.n;
    }
    export function relinked() { const p = new Linked(5, null); return linked(p, [3, 5, 7, 9]); }
    class Options {
      constructor() {
        /** @type {int32} */
        this.n = 4;
        /** @type {int32} */
        this.k = 2;
      }
    }
    /** @param {Options} into @param {Options} from */
    function copyKeys(into, from) { for (const key of Object.keys(from)) into[key] = from[key]; }
    /** @param {Options} p @param {int32[]} t @returns {number} */
    function keyed(p, t) { const half = p.n - p.k; let s = 0; for (let j = 0; j < half; ++j) s += t[j & 3]; return s; }
    export function copied() { const p = new Options(), q = new Options(); copyKeys(p, q); return keyed(p, [3, 5, 7, 9]); }
    /** @param {int32} which @returns {Params|null} */
    function pickParams(which) { return which === 0 ? new Params(6, 2) : which === 1 ? new Params(50000, 49996) : null; }
    /** @param {Params} p @param {int32[]} t @returns {number} */
    export function wide(p, t) { const half = p.n - p.k; let s = 0; for (let j = 0; j < half; ++j) s += t[j & 3] * j; return s; }
    export function widened(which) { const p = pickParams(which); return p === null ? -1 : wide(p, [3, 5, 7, 9]); }
    export function passed(which) { return wide(pickParams(which), [3, 5, 7, 9]); }
    /** @param {Params} p @param {int32} at @param {int32[]} t @returns {number} */
    function both(p, at, t) { const half = p.n - p.k; let s = at; for (let j = 0; j < half; ++j) s += t[(at + j) & 3]; return s; }
    export function mixed(at) { return both(new Params(6, 3), at, [3, 5, 7, 9]); }
    """;

  private static readonly System.Lazy<IrModule> _module = new(() => {
    var imported = JavaScriptFrontend.Import("bounded.mjs", Source);
    Assert.That(imported.Diagnostics, Is.Empty);
    return imported.Module!;
  });

  private static readonly System.Lazy<GeneratedCSharp> _compiled = new(() => GeneratedCSharp.Compile(LegalizedCSharp.Emit(_module.Value, CSharpProfile.Default)[0].Content, false));

  private static IrFunction? Named(string name) => _module.Value.Functions.SingleOrDefault(function => function.Name == name);

  private static int Conversions(IrFunction function) => IrTree.Nodes(function.Body).OfType<IrConvert>().Count(convert => convert is { Type.IsInteger: true, Operand.Type.IsFloat: true });

  [Test]
  public void AFunctionOfBoundedFields_GetsAnInt32CopyThatConvertsFewerDoubles() {
    Assert.That(Named("mulBounded"), Is.Not.Null);
    // The counters bounded by nk are int32, so no index converts a double: only the length of the new array still does.
    Assert.That(Named("mulBounded")!.Locals.Where(local => local.Name == "j").Select(local => local.Type), Is.All.EqualTo(IrType.I32));
    Assert.That(Conversions(Named("mulBounded")!), Is.EqualTo(1));
    Assert.That(Conversions(Named("mul")!), Is.EqualTo(5));
    Assert.That(IrTree.Nodes(Named("mulGuarded")!.Body).OfType<IrIsNull>(), Has.Exactly(1).Items);
    Assert.That(IrTree.Nodes(Named("run")!.Body).OfType<IrCall>().Select(call => call.Function), Does.Contain("mulGuarded"));
  }

  /// <summary>A field a method writes may change while the copy runs: no copy.</summary>
  [Test]
  public void AFieldAMethodWrites_IsNotBounded() {
    Assert.That(Named("moved<int32>"), Is.Null);
    Assert.That(Named("movedBounded"), Is.Null);
    Assert.That(Named("movedGuarded"), Is.Null);
  }

  /// <summary>
  /// A constructor that hands its object to a call before it stores the field: JavaScript reads undefined there, which no int32 holds
  /// and the guard could not tell from 0, so the field is not bounded and the function gets no copy.
  /// </summary>
  [Test]
  public void AFieldOfAnObjectItsConstructorHandsOn_IsNotBounded() {
    Assert.That(Named("early<int32>"), Is.Null);
    Assert.That(Named("earlyBounded"), Is.Null);
    Assert.That(Named("earlyGuarded"), Is.Null);
  }

  /// <summary>A constructor that stores the field of another object may change one the copy reads: only its stores into <c>this</c> leave the field bounded.</summary>
  [Test]
  public void AFieldAConstructorStoresIntoAnotherObject_IsNotBounded() {
    Assert.That(Named("linked<int32>"), Is.Null);
    Assert.That(Named("linkedBounded"), Is.Null);
    Assert.That(Named("linkedGuarded"), Is.Null);
    Assert.That(IrInterpreter.Call(_module.Value, "relinked", []), Is.EqualTo(244.0));
  }

  /// <summary>A step and a delete write the field as a store does; without either the function gets its copy.</summary>
  [TestCase("", true)]
  [TestCase("m.n++;", false)]
  [TestCase("delete m.n;", false)]
  public void AFieldSteppedOrDeleted_IsNotBounded(string write, bool copied) {
    var imported = JavaScriptFrontend.Import("written.mjs", $$"""
      class M {
        /** @param {int32} n */
        constructor(n) {
          /** @type {int32} */
          this.n = n;
        }
      }
      /** @param {M} m */
      function change(m) { {{write}} }
      /** @param {M} m @param {int32[]} e @returns {number} */
      function read(m, e) { const half = m.n - 1; let s = 0; for (let j = 0; j < half; ++j) s += e[j & 1]; return s; }
      export function run() { const m = new M(4); const before = read(m, [2, 9]); change(m); return before; }
      """);
    Assert.That(imported.Diagnostics, Is.Empty);
    Assert.That(imported.Module!.Functions.Any(function => function.Name == "readBounded"), Is.EqualTo(copied));
    Assert.That(IrInterpreter.Call(imported.Module!, "run", []), Is.EqualTo(13.0));
  }

  /// <summary>A key loop stores every field of its object, which no store in the file names.</summary>
  [Test]
  public void AFieldAKeyLoopStores_IsNotBounded() {
    Assert.That(Named("keyed<int32>"), Is.Null);
    Assert.That(Named("keyedBounded"), Is.Null);
    Assert.That(Named("keyedGuarded"), Is.Null);
    Assert.That(IrInterpreter.Call(_module.Value, "copied", []), Is.EqualTo(8.0));
  }

  /// <summary>
  /// A copy that takes no parameter as another type has the signature of the function: it has a name of its own, as a target with
  /// overloads would write two functions of one name and one signature.
  /// </summary>
  [Test]
  public void ACopyOfTheSameSignature_HasANameOfItsOwn() {
    var functions = _module.Value.Functions;
    Assert.That(functions.Select(function => (IrGenerics.SourceName(function.Name), string.Join(",", function.Parameters.Select(parameter => parameter.Type)))), Is.Unique);
    Assert.That(Named("mul<int32>"), Is.Null);
    // One that takes a widened parameter as int32 is the overload it was (#3410).
    Assert.That(Named("both<int32>"), Is.Not.Null);
    Assert.That(Named("bothBounded"), Is.Null);
  }

  /// <summary>
  /// A caller that may pass null makes the parameter of the copy, which no caller outside reaches, one that may be null, and that of the
  /// exported function not: the copy takes all the function takes, so it is made, as for cross.js's FpVecByMatrix.
  /// </summary>
  [Test]
  public void AnExportedFunctionAMaybeNullObjectReaches_GetsACopy() {
    Assert.That(Named("wideBounded"), Is.Not.Null);
    Assert.That(Named("wideGuarded"), Is.Not.Null);
  }

  /// <summary>The bounded copy and the guard of a copy by kind are instances, <c>readBounded&lt;1&gt;</c>, a name every target writes (#3410).</summary>
  [TestCase(4.0, 291723.0)]
  [TestCase(40000.0, 4024209291.0)]
  public void TheBoundedCopyOfACopyByKind_HasANameEveryTargetWrites(double n, double expected) {
    var imported = JavaScriptFrontend.Import("kinds.mjs", """
      class P {
        /** @param {int32} n */
        constructor(n) {
          /** @type {int32} */
          this.n = n;
        }
      }
      /** @param {P} p @param {uint8[]} t @returns {number} */
      function read(p, t) { const half = p.n - 1; let s = 0; for (let j = 0; j < half; ++j) s += t[j & 1]; return s; }
      export function run(n) {
        const p = n > 10 ? new P(40000) : new P(4), u = new Uint8Array([5, 7, 9]);
        return read(p, u.subarray(1)) + 100 * read(p, u) + 10000 * read(p, [9, 11]);
      }
      """);
    Assert.That(imported.Diagnostics, Is.Empty);
    Assert.That(imported.Module!.Functions.Select(function => function.Name), Does.Contain("readBounded<1>").And.Contain("readGuarded<1>"));
    Assert.That(GeneratedJavaScript.Problems(LegalizedJavaScript.Emit(imported.Module!, JavaScriptProfile.Default).Single().Content, JavaScriptProfile.Default), Is.Empty);
    Assert.That(IrInterpreter.Call(imported.Module!, "run", [n]), Is.EqualTo(expected));
    Assert.That(GeneratedCSharp.Compile(LegalizedCSharp.Emit(imported.Module!, CSharpProfile.Default)[0].Content, false).Method("run").Invoke(null, [n]), Is.EqualTo(expected));
  }

  // The copy, the function itself past 2^15 - 1, and null, which the caller tests; as node gives them.
  [TestCase("widened", 0.0, 46.0)]
  [TestCase("widened", 1.0, 46.0)]
  [TestCase("widened", 2.0, -1.0)]
  [TestCase("passed", 0.0, 46.0)]
  [TestCase("mixed", 3.0, 20.0)]
  [TestCase("mixed", 3.5, 20.5)]
  public void TheGuardedFunction_InCSharp_IsNodes(string function, double argument, double expected) {
    Assert.That(IrInterpreter.Call(_module.Value, function, [argument]), Is.EqualTo(expected));
    Assert.That(_compiled.Value.Method(function).Invoke(null, [argument]), Is.EqualTo(expected));
  }

  /// <summary>Null reaches the function itself, whose first read throws, as JavaScript's does.</summary>
  [Test]
  public void TheGuardedFunction_OfNull_Throws()
    => Assert.That(() => _compiled.Value.Method("passed").Invoke(null, [2.0]), Throws.InnerException.TypeOf<System.NullReferenceException>());

  // The copy: small, n at 2^15 - 1, no iteration; the function itself: n at 2^15 and past it.
  [TestCase(0, 91.0)]
  [TestCase(1, 294885.0)]
  [TestCase(3, 0.0)]
  [TestCase(2, 294903.0)]
  [TestCase(4, 959952.0)]
  public void TheGuardedFunction_IsNodes(int which, double expected)
    => Assert.That(IrInterpreter.Call(_module.Value, "run", [(double)which]), Is.EqualTo(expected));

  [TestCase(1, 294885.0)]
  [TestCase(4, 959952.0)]
  public void TheGuardedFunction_Compiled_IsNodes(int which, double expected)
    => Assert.That(_compiled.Value.Method("run").Invoke(null, [(double)which]), Is.EqualTo(expected));

  [TestCase(0, 13.0)]
  [TestCase(1, 22.0)]
  public void TheUnboundedFunction_IsNodes(int n, double expected)
    => Assert.That(IrInterpreter.Call(_module.Value, "step", [(double)n]), Is.EqualTo(expected));

  /// <summary>
  /// JavaScript has no overloads: the function, its copy, with fields bounded (<c>mulBounded</c>) or a parameter as int32 as well
  /// (<c>both$int32</c>), and its guard are declared once each, and the module gives what the source gives in node.
  /// </summary>
  [Test, Category("EndToEnd")]
  public void TheGuardedFunctions_InJavaScript_RunAsTheSource() {
    const string calls = "\nconsole.log([run(0), run(1), run(2), run(3), run(4), widened(0), widened(1), widened(2), passed(0), mixed(3), mixed(3.5), mixed(-0), relinked(), copied(), step(0), step(1)].join());\n";
    var profile = JavaScriptProfile.Default;
    var written = LegalizedJavaScript.Emit(_module.Value, profile).Single().Content;
    Assert.That(GeneratedJavaScript.Problems(written, profile), Is.Empty, written);
    foreach (var name in new[] { "mul", "mulBounded", "mulGuarded", "both", "both$int32", "bothGuarded" })
      Assert.That(written.Split($"function {name}("), Has.Length.EqualTo(2), $"{name}\n{written}");

    var directory = Directory.CreateTempSubdirectory("polypiler-bounded-").FullName;
    try {
      Assert.That(Printed(Path.Combine(directory, "translated.mjs"), written + calls), Is.EqualTo(Printed(Path.Combine(directory, "source.mjs"), Source + calls)));
    } finally {
      Directory.Delete(directory, true);
    }
  }

  private static string Printed(string file, string text) {
    File.WriteAllText(file, text);
    using var process = Process.Start(new ProcessStartInfo("node", [file]) { RedirectStandardOutput = true, RedirectStandardError = true })!;
    var error = process.StandardError.ReadToEndAsync();
    var output = process.StandardOutput.ReadToEnd();
    process.WaitForExit();
    Assert.That(process.ExitCode, Is.Zero, error.Result);
    return output;
  }

}
