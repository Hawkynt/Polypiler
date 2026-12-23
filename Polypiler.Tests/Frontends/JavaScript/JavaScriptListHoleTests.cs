using System.Linq;
using NUnit.Framework;
using Polypiler.Backends.Testing;
using Polypiler.Core;
using Polypiler.Core.Backends.CSharp;
using Polypiler.Core.Backends.Perl;
using Polypiler.Core.Backends.Python;
using Polypiler.Core.Backends.Rust;
using Polypiler.Core.Frontends.JavaScript;
using Polypiler.Core.IR;
using Polypiler.Prototype.Testing;

namespace Polypiler.Tests.Frontends.JavaScript;

/// <summary>
/// The holes of an Array built by index (#2732): a store past the length grows the Array, and the elements it skips read
/// <c>undefined</c>. A list of integers a store may leave holes in holds optional integers and grows with holes up to the index;
/// one whose stores are proven at or inside its length keeps its integers. The expected values are node's.
/// </summary>
[TestFixture]
public sealed class JavaScriptListHoleTests {

  private const string Source = """
    export function past() { const a = []; a[3] = 7; return a.length * 10 + a[3]; }
    export function hole() { const a = []; a[3] = 7; return a[1] === undefined; }
    export function atLength() { const a = []; a[0] = 5; a[1] = 6; return a.length * 10 + a[1]; }
    export function justPast() { const a = [1, 2]; a[3] = 4; return a.length * 10 + (a[2] === undefined ? 1 : 0); }
    export function onLength() { const a = [1, 2]; a[2] = 4; return a.length * 10 + a[2]; }
    export function far() { const a = []; a[100] = 1; return a.length; }
    export function inside() { const a = [1, 2, 3]; a[2] = 9; return a[2] + a.length; }
    export function counted() { const a = []; for (let i = 0; i < 5; i++) a[i] = i * 2; return a[4] + a.length; }
    export function appended() { const a = []; let p = 0; for (const x of [3, 4, 5]) a[p++] = x; return a.length * 10 + a[2]; }
    export function conditional() { const a = []; for (let i = 0; i < 6; i++) if (i % 2 === 0) a[i] = i; return a.length * 10 + (a[1] === undefined ? 1 : 0); }
    export function remainder() { const a = []; a[2] = 9; return a[0] % 26; }
    export function chosen(n) { const a = []; a[2] = 1; const t = new Int32Array(2); const r = n > 0 ? a : t; return r.length; }
    class Table { constructor() { this.forward = [2, 0, 2]; this.reverse = []; for (let i = 0; i < 3; i++) this.reverse[this.forward[i]] = i; } }
    export function reversed() { const t = new Table(); return t.reverse.length * 10 + t.reverse[0] + (t.reverse[1] === undefined ? 100 : 0); }
    """;

  private static IrModule Imported(string source = Source) {
    var result = JavaScriptFrontend.Import("holes.mjs", source);
    Assert.That(result.Diagnostics.Where(diagnostic => diagnostic.Severity == DiagnosticSeverity.Error), Is.Empty, string.Join("; ", result.Diagnostics));
    Assert.That(IrVerifier.Verify(result.Module!), Is.Empty);
    return result.Module!;
  }

  /// <summary>The element type of the list a function holds in its local <c>a</c>.</summary>
  private static IrType? ElementOf(string source)
    => Imported(source).Functions.Single().Locals.FirstOrDefault(local => local.Name == "a")?.Type.Element;

  /// <summary>
  /// Happy path, boundaries and equivalence classes in the interpreter and in C#: a store past the end of an empty Array, a hole
  /// compared with undefined, stores on the length, just past it and far past it, one inside, a counted and an appending fill, a
  /// conditional fill that leaves holes, a hole under <c>%</c>, which is a NaN, and a reverse table a field holds.
  /// </summary>
  [TestCase("past", 47.0)]
  [TestCase("hole", true)]
  [TestCase("atLength", 26.0)]
  [TestCase("justPast", 41.0)]
  [TestCase("onLength", 34.0)]
  [TestCase("far", 101)]
  [TestCase("inside", 12.0)]
  [TestCase("counted", 13.0)]
  [TestCase("appended", 35.0)]
  [TestCase("conditional", 51.0)]
  [TestCase("remainder", double.NaN)]
  [TestCase("reversed", 131.0)]
  public void TheInterpreterAndCSharp_ComputeWhatNodeComputes(string function, object expected) {
    var module = Imported();
    var compiled = GeneratedCSharp.Compile(LegalizedCSharp.Emit(module, CSharpProfile.Default)[0].Content, false);
    Assert.That(IrInterpreter.Call(module, function, []), Is.EqualTo(expected));
    Assert.That(compiled.Method(function).Invoke(null, []), Is.EqualTo(expected));
  }

  /// <summary>Equivalence class of the boundary: a typed array chosen where a list with holes is expected is copied into it, each element present.</summary>
  [TestCase(1.0, 3)]
  [TestCase(0.0, 2)]
  public void ATypedArrayChosenForAListWithHoles_IsCopiedIntoIt(double argument, int expected) {
    var module = Imported();
    Assert.That(IrInterpreter.Call(module, "chosen", [argument]), Is.EqualTo(expected));
    Assert.That(GeneratedCSharp.Compile(LegalizedCSharp.Emit(module, CSharpProfile.Default)[0].Content, false).Method("chosen").Invoke(null, [argument]), Is.EqualTo(expected));
  }

  /// <summary>Python and Perl write the module.</summary>
  [Test]
  public void PythonAndPerl_WriteTheModule() {
    var module = Imported();
    Assert.That(PythonEmitter.Check(IrBlockValues.Lower(module, PythonEmitter.BlockValueForms), PythonProfile.Default), Is.Empty);
    Assert.That(PerlEmitter.Check(IrBlockValues.Lower(module, IrBlockValueForms.Lambda)), Is.Empty);
  }

  /// <summary>Error path: Rust, which has no lists of optional numbers yet, refuses one by name, never by an ill-typed module.</summary>
  [Test]
  public void Rust_RefusesAListWithHolesByName()
    => Assert.That(RustEmitter.Check(Imported(Source.Split('\n')[0]), RustProfile.Default).Select(problem => problem.Message), Has.Some.Contains("a list of f64?"));

  /// <summary>
  /// Equivalence class: a field its own class grows by <c>push</c>, stored into through a field of another object, keeps its elements
  /// present, and so does a field of the name that one class grows and another stores past its length - what pushes it may be either.
  /// </summary>
  [TestCase("""
    class P { constructor(n) { /** @type {number[]} */ this.S = []; for (let i = 0; i < n; ++i) this.S.push(0); } }
    class H { constructor(n) { this.c = new P(n); } /** @param {number} i */ set(i) { this.c.S[i * 2] = 1; return this.c.S[0]; } }
    export function f(i) { return new H(4).set(i); }
    """)]
  [TestCase("""
    class P { constructor() { /** @type {number[]} */ this.S = []; this.S.push(1); } }
    class Q { constructor() { /** @type {number[]} */ this.S = []; } /** @param {number} i */ put(i) { this.S[i * 2] = 1; return this.S.length; } }
    export function f(i) { return new P().S.length + new Q().put(i); }
    """)]
  public void AFieldOfANameSomethingPushes_KeepsItsElements(string source)
    => Assert.That(RustEmitter.Check(Imported(source), RustProfile.Default).Select(problem => problem.Message), Has.None.Contains("f64?"));

  /// <summary>
  /// Error path of the read-first proof: an element read past the length traps, as every read past the length of a list does, before
  /// the store that JavaScript would run past it; inside the length the store writes what node writes.
  /// </summary>
  [TestCase(1.0, 3.0)]
  [TestCase(0.0, 2.0)]
  public void AnElementReadFirst_IsInsideTheLength(double argument, double expected)
    => Assert.That(System.Convert.ToDouble(IrInterpreter.Call(Imported("/** @param {number} i */ export function f(i) { const a = [0, 0]; a[i] = a[i] ^ 1; return a[0] + a[1] * 2 + a.length - 1; }"), "f", [argument])), Is.EqualTo(expected));

  [Test]
  public void AnElementReadFirstPastTheLength_Traps()
    => Assert.That(Assert.Throws<IrTrapException>(() => IrInterpreter.Call(Imported("/** @param {number} i */ export function f(i) { const a = [0, 0]; a[i] = a[i] ^ 1; return a.length; }"), "f", [2.0]))!.Trap, Is.EqualTo(IrTrap.ArgumentOutOfRange));

  /// <summary>
  /// Equivalence classes of the proof: a store a fill proves at or inside the length keeps the elements present, an unproven one
  /// makes them optional; an Array that also grows otherwise, a parameter and a store of a value that is no number leave them as they were.
  /// </summary>
  [TestCase("export function f() { const a = []; for (let i = 0; i < 5; i++) a[i] = i; return a; }", false)]
  [TestCase("export function f() { const a = []; let p = 0; for (let i = 0; i < 5; i++) { a[p++] = i; } return a; }", false)]
  [TestCase("export function f() { const a = new Array(4); for (let i = 0; i < 4; i++) a[i] = i; return a; }", false)]
  [TestCase("export function f() { const a = []; a[a.length] = 1; return a; }", false)]
  [TestCase("export function f() { const a = []; for (let i = 0; i < 5; i++) { if (i === 2) continue; a[i] = i; } return a; }", true)]
  [TestCase("export function f() { const a = []; for (let i = 0; i < 5; i++) { a[i] = i; a[i] = 2; } return a; }", false)]
  [TestCase("export function f() { const a = []; for (let i = 0; i < 5; i++) { a[i] = i; i++; } return a; }", true)]
  [TestCase("export function f() { const a = []; for (let i = 1; i < 5; i++) a[i] = i; return a; }", true)]
  [TestCase("export function f() { const a = []; let p = 1; for (let i = 0; i < 5; i++) a[p++] = i; return a; }", true)]
  [TestCase("export function f() { const a = []; let p = 0; for (let i = 0; i < 5; i++) { a[p++] = i; p++; } return a; }", true)]
  [TestCase("export function f() { const a = [1]; a.push(2); a[1] = 3; return a; }", false)]
  [TestCase("export function f() { const a = new Array(2); a[3] = 1; return a; }", false)]
  [TestCase("export function f() { const T = [3, 1, 2, 0]; const a = [0, 0, 0, 0]; for (let i = 0; i < 4; ++i) a[T[i]] = i; return a; }", false)]
  [TestCase("export function f() { const T = [2, 1, 0]; const a = [0, 0, 0, 0]; for (let i = 0; i < 3; ++i) a[T[i]] = i; return a; }", false)]
  [TestCase("export function f() { const T = [4, 1, 2, 0]; const a = [0, 0, 0, 0]; for (let i = 0; i < 4; ++i) a[T[i]] = i; return a; }", true)]
  [TestCase("export function f() { const T = [3, 1, 2, 0]; const a = [0, 0, 0]; for (let i = 0; i < 4; ++i) a[T[i]] = i; return a; }", true)]
  [TestCase("/** @param {number[]} s */ export function f(s) { const a = [0, 0, 0]; for (let i = 0; i < s.length; i++) a[i] = s[i]; return a; }", false)]
  [TestCase("/** @param {number[]} s */ export function f(s) { const a = [0, 0, 0]; let p = 0; for (let i = 0; i < s.length; i++) a[p++] = s[i]; return a; }", false)]
  [TestCase("/** @param {number[]} s */ export function f(s) { const a = [0, 0, 0]; for (let i = 1; i < s.length; i++) a[i] = s[i]; return a; }", true)]
  [TestCase("export function f() { const a = []; for (var i = 0; i < 4; ++i) { a[i] = i; } for (var i = 0; i < 2; ++i) { a[4 + i] = 9; } for (var i = 4 + 2; i < 8; ++i) { a[i] = 1; } return a; }", false)]
  [TestCase("export function f(n) { const a = []; for (let i = 0; i < n; ++i) { a[i] = 2; } a[n] = 128; for (let i = n + 1; i < 6; ++i) { a[i] = 0; } return a; }", false)]
  [TestCase("export function f(n) { const a = []; for (let i = 0; i < n; ++i) { a[i] = 2; } a[n + 1] = 5; return a; }", true)]
  [TestCase("export function f(n) { const a = []; for (let i = 0; i < n; ++i) { a[i] = 2; if (i === 1) break; } a[n] = 1; return a; }", true)]
  [TestCase("export function f(n) { const a = []; for (let i = 0; i <= n; ++i) { a[i] = 2; } a[n] = 1; a[n + 2] = 1; return a; }", true)]
  [TestCase("export function f(n) { const a = []; for (let i = 0; i < n; ++i) { a[i] = 2; n--; } a[n] = 1; return a; }", true)]
  [TestCase("const T = [3, 1, 2, 0]; export function f() { const a = [0, 0, 0, 0]; for (let i = 0; i < 4; ++i) a[T[i]] = i; return a; }", false)]
  [TestCase("const T = [4, 1, 2, 0]; export function f() { const a = [0, 0, 0, 0]; for (let i = 0; i < 4; ++i) a[T[i]] = i; return a; }", true)]
  [TestCase("/** @param {number[]} s */ export function f(s) { const a = [0, 0]; for (let i = 4; i < s.length; ++i) { a[i - 4] = s[i]; } return a; }", false)]
  [TestCase("/** @param {number[]} s */ export function f(s) { const a = []; for (let i = 4; i < s.length; ++i) { a[i - 3] = s[i]; } return a; }", true)]
  [TestCase("const T = [3, 1, 2, 0]; export function f() { const a = [0, 0, 0, 0]; for (let i = 0; i < 4; ++i) a[(T[i] + 1) % 4] = i; return a; }", false)]
  [TestCase("const T = [3, 1, 2, 0]; export function f() { const a = [0, 0, 0, 0]; for (let i = 0; i < 4; ++i) a[(T[i] + 1) % 5] = i; return a; }", true)]
  [TestCase("const T = [3, 1, 2, 0]; export function f() { const a = [0, 0, 0, 0]; for (let i = 0; i < 4; ++i) a[T[i] % 9] = i; return a; }", false)]
  [TestCase("const T = [3, 1, 2, 0]; export function f() { const a = [0, 0, 0, 0]; for (let i = 0; i < 4; ++i) { const b = (T[i] + 1) % 4; a[b] = i; } return a; }", false)]
  [TestCase("/** @param {number} i */ export function f(i) { const a = [0, 0]; a[i] = a[i] ^ 1; return a; }", false)]
  [TestCase("/** @param {number} i @param {number} j */ export function f(i, j) { const a = [1, 2, 3]; const t = a[i]; a[i] = a[j]; a[j] = t; return a; }", false)]
  [TestCase("/** @param {number} i */ export function f(i) { const a = [0, 0]; a[i] = i > 0 ? a[i] : 1; return a; }", true)]
  [TestCase("/** @param {number} i */ export function f(i) { const a = [0, 0]; const t = a[i]; i++; a[i] = t; return a; }", true)]
  [TestCase("/** @param {number} i */ export function f(i) { const a = [0, 0]; if (i > 0) { a[0] = a[i]; } a[i] = 1; return a; }", true)]
  [TestCase("/** @param {number} n */ export function f(n) { const a = []; for (let i = 0; i < 4; i++) a[i] = 0; let p = 0; for (let k = 0; k < n; k++) { a[p++] = k; a[p++] = 1; } return a; }", false)]
  [TestCase("/** @param {number} n */ export function f(n) { const a = []; let p = 0; for (let k = 0; k < n; k++) { a[p++] = k; p++; } return a; }", true)]
  [TestCase("/** @param {number} n */ export function f(n) { const a = []; let p = 0; function put(v) { a[p++] = v; } for (let k = 0; k < n; k++) put(k); return a; }", false)]
  public void TheProof_DecidesWhetherTheElementsAreOptional(string source, bool optional)
    => Assert.That(ElementOf(source)?.IsOptional, Is.EqualTo(optional));

  /// <summary>
  /// Statements that fill an Array in sequence against node: loops from the length the one before reached, a store at the bound of
  /// the loop before, on and past the bound of the loop after it, and a store one past what the loop filled, which leaves a hole.
  /// </summary>
  [TestCase("seq", 3.0, 891.0)]
  [TestCase("padded", 2.0, 6128.0)]
  [TestCase("padded", 5.0, 6256.0)]
  [TestCase("padded", 0.0, 6128.0)]
  [TestCase("gap", 2.0, 47.0)]
  public void StatementsThatFillInSequence_StoreWhatNodeStores(string function, double argument, double expected) {
    var module = JavaScriptFrontend.Import("fills.mjs", """
      export function seq(n) { const t = []; for (var i = 0; i < 4; ++i) { t[i] = i + n; } for (var i = 0; i < 2; ++i) { t[4 + i] = 9; } for (var i = 4 + 2; i < 8; ++i) { t[i] = 1; } return t.length * 100 + t[5] * 10 + t[7]; }
      export function padded(n) { const b = []; for (let i = 0; i < n; ++i) { b[i] = 2; } b[n] = 128; for (let i = n + 1; i < 6; ++i) { b[i] = 0; } return b.length * 1000 + b[n] + b[5]; }
      export function gap(n) { const b = []; for (let i = 0; i < n; ++i) { b[i] = 2; } b[n + 1] = 5; return b.length * 10 + (b[n] === undefined ? 7 : 0); }
      """).Module!;
    Assert.That(System.Convert.ToDouble(IrInterpreter.Call(module, function, [argument])), Is.EqualTo(expected));
  }

  /// <summary>
  /// Boundary of the range proof against node: indices of a table whose largest is the last position of the literal keep its elements
  /// present; one past it leaves holes, which read undefined.
  /// </summary>
  [TestCase("inside", 4001.0)]
  [TestCase("past", 500.0)]
  public void ATableOfPositions_StoresWhatNodeStores(string function, double expected) {
    var module = JavaScriptFrontend.Import("positions.mjs", """
      const T = [3, 1, 2, 0];
      const U = [4, 1, 2, 0];
      export function inside() { const out = [0, 0, 0, 0]; for (let i = 0; i < 4; ++i) out[T[i]] = i + 1; return out[0] * 1000 + out[3]; }
      export function past() { const out = [0, 0, 0, 0]; for (let i = 0; i < 4; ++i) out[U[i]] = i + 1; return out.length * 100 + (out[3] === undefined ? 7 : 0); }
      """).Module!;
    Assert.That(System.Convert.ToDouble(IrInterpreter.Call(module, function, [])), Is.EqualTo(expected));
  }
}
