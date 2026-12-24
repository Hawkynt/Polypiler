using System.Linq;
using NUnit.Framework;
using Polypiler.Backends.Testing;
using Polypiler.Cli;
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
/// Typed arrays and Arrays that meet without a copy of their own (#2756): <c>new Uint8Array(x)</c> of an <c>x</c> that may be
/// <c>null</c> or <c>undefined</c>, the spread of arrays into the elements of a typed array, and a typed array handed through a
/// function that only reads it to one where an array of wider numbers is expected. The expected values are node's.
/// </summary>
[TestFixture]
public sealed class JavaScriptTypedArrayMeetingTests {

  private const string Source = """
    /** @param {number} n */
    export function absent(n) { let k = undefined; if (n > 1) k = [1, 2, 3]; else if (n > 0) k = null; return new Uint8Array(k).length; }
    function show(t) { let s = ""; for (let i = 0; i < t.length; i++) s += (i > 0 ? "," : "") + t[i]; return s; }
    export function joined() { const a = new Uint8Array([1]); return show(new Uint8Array([...a, ...[2, 3]])); }
    export function wrapped() { const a = [255, 256, -1]; return show(new Uint8Array([...a, 7])); }
    export function empty() { const a = new Uint8Array(0); return new Uint8Array([...a]).length; }
    /** @param {number} n */
    export function nothing(n) { const a = n > 0 ? [1] : null; return new Uint8Array([...a]).length; }
    class Sum { add(data) { let t = 0; for (let i = 0; i < data.length; i++) t += data[i] / 2; return t; } }
    function feed(s, data) { return s.add(data); }
    export function handed() { const s = new Sum(); return feed(s, [1.5, 2.5]) + feed(s, new Uint8Array([4, 6])); }
    """;

  private static IrModule Imported(string source = Source) {
    var result = JavaScriptFrontend.Import("meeting.mjs", source);
    Assert.That(result.Diagnostics.Where(diagnostic => diagnostic.Severity == DiagnosticSeverity.Error), Is.Empty, string.Join("; ", result.Diagnostics));
    Assert.That(IrVerifier.Verify(result.Module!), Is.Empty);
    return result.Module!;
  }

  /// <summary>
  /// Equivalence classes of the argument of <c>new Uint8Array</c>: an Array, <c>null</c> and <c>undefined</c>, the last two the length
  /// 0 as ToIndex makes them, in the interpreter and in C#.
  /// </summary>
  [TestCase(2.0, 3.0)]
  [TestCase(1.0, 0.0)]
  [TestCase(0.0, 0.0)]
  public void ATypedArrayOfAnAbsentArray_IsEmpty(double n, double expected) {
    var module = Imported();
    var compiled = GeneratedCSharp.Compile(LegalizedCSharp.Emit(module, CSharpProfile.Default)[0].Content, false);
    Assert.That(System.Convert.ToDouble(IrInterpreter.Call(module, "absent", [n])), Is.EqualTo(expected));
    Assert.That(System.Convert.ToDouble(compiled.Method("absent").Invoke(null, [n])), Is.EqualTo(expected));
  }

  /// <summary>
  /// Happy path and boundaries of a spread into a typed array: the parts in order, 255 kept, 256 and -1 wrapped as a store wraps
  /// them.
  /// </summary>
  [TestCase("joined", "1,2,3")]
  [TestCase("wrapped", "255,0,255,7")]
  public void ASpreadIntoATypedArray_GivesWhatNodeGives(string function, string expected) {
    var module = Imported();
    var compiled = GeneratedCSharp.Compile(LegalizedCSharp.Emit(module, CSharpProfile.Default)[0].Content, false);
    Assert.That(IrInterpreter.Call(module, function, []), Is.EqualTo(expected));
    Assert.That(compiled.Method(function).Invoke(null, []), Is.EqualTo(expected));
  }

  /// <summary>Boundary: an empty spread makes an empty typed array.</summary>
  [Test]
  public void AnEmptySpread_MakesAnEmptyTypedArray()
    => Assert.That(System.Convert.ToDouble(IrInterpreter.Call(Imported(), "empty", [])), Is.EqualTo(0.0));

  /// <summary>Error path: a spread of null traps, where node throws a TypeError.</summary>
  [Test]
  public void ASpreadOfNull_Traps()
    => Assert.That(() => IrInterpreter.Call(Imported(), "nothing", [0.0]), Throws.Exception);

  /// <summary>A typed array handed on to a method that only reads it is copied into the wider numbers the method takes.</summary>
  [Test]
  public void ATypedArrayHandedOnToAReader_IsCopied() {
    var module = Imported();
    var compiled = GeneratedCSharp.Compile(LegalizedCSharp.Emit(module, CSharpProfile.Default)[0].Content, false);
    Assert.That(System.Convert.ToDouble(IrInterpreter.Call(module, "handed", [])), Is.EqualTo(7.0));
    Assert.That(System.Convert.ToDouble(compiled.Method("handed").Invoke(null, [])), Is.EqualTo(7.0));
  }

  private const string Overridden = """
    class R { read(x) { return x[0]; } }
    class W extends R { read(x) { OVERRIDE } }
    class G extends W { }
    /** @param {R} r */
    function hand(r, v) { return r.read(v); }
    /** @param {bool} k */
    export function f(k) {
      const t = new Uint8Array([1, 2]);
      /** @type {R} */
      let r = new R();
      if (k) r = new G();
      return hand(r, t) * 100 + t[0];
    }
    """;

  /// <summary>
  /// A typed array handed to a method that only reads it, of a class whose subclass overrides the method and only reads it too,
  /// is copied for either: node gives 301 through the override and 101 through the method.
  /// </summary>
  [TestCase(true, 301.0)]
  [TestCase(false, 101.0)]
  public void ATypedArrayHandedToAMethodWhoseOverrideReads_IsCopied(bool k, double expected) {
    var module = Imported(Overridden.Replace("OVERRIDE", "return x[1] + 1;"));
    var compiled = GeneratedCSharp.Compile(LegalizedCSharp.Emit(module, CSharpProfile.Default)[0].Content, false);
    Assert.That(System.Convert.ToDouble(IrInterpreter.Call(module, "f", [k])), Is.EqualTo(expected));
    Assert.That(System.Convert.ToDouble(compiled.Method("f").Invoke(null, [k])), Is.EqualTo(expected));
  }

  /// <summary>
  /// Error path: a method that only reads the typed array it is handed, overridden by one that writes it, does not only read it -
  /// a copy would lose the write node shows as 909 - so the typed array is refused by name where a list is expected.
  /// </summary>
  [Test]
  public void ATypedArrayHandedToAMethodWhoseOverrideWrites_IsRefusedByName() {
    var result = JavaScriptFrontend.Import("meeting.mjs", Overridden.Replace("OVERRIDE", "x[0] = 9; return x[0];") + "export function g() { const l = [5, 6]; l.push(7); hand(new R(), l); return l[0]; }\n");
    Assert.That(result.Diagnostics.Select(diagnostic => diagnostic.Message), Has.Some.Contains("another place may hold where a list is expected"));
  }

  /// <summary>Python, Perl and Rust write the module.</summary>
  [Test]
  public void EveryTarget_WritesTheModule() {
    var module = Imported();
    Assert.That(PythonEmitter.Check(IrBlockValues.Lower(module, PythonEmitter.BlockValueForms), PythonProfile.Default), Is.Empty);
    Assert.That(PerlEmitter.Check(IrBlockValues.Lower(module, IrBlockValueForms.Lambda)), Is.Empty);
    Assert.That(RustEmitter.Check(RustEmitter.Legalize(module, () => PrecomputedImplementations.Module, RustProfile.Default), RustProfile.Default), Is.Empty);
  }

  /// <summary>Error path: a spread of anything but an array into a typed array is refused by name.</summary>
  [Test]
  public void ASpreadOfAString_IsRefusedByName() {
    var result = JavaScriptFrontend.Import("meeting.mjs", "export function f() { return new Uint8Array([...\"ab\"]).length; }");
    Assert.That(result.Diagnostics.Select(diagnostic => diagnostic.Message), Has.Some.Contains("a spread of string"));
  }
}
