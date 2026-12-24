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
/// <c>Object.freeze</c> of an object of a class of the file that nothing writes afterwards is the object (#2879), as a module
/// constant and as the last statement of a constructor; an optional parameter JSDoc states as a class is the class or undefined.
/// A write to a frozen object throws a <c>TypeError</c> in strict code, so a freeze of an object that may be written is refused.
/// The expected values are node's.
/// </summary>
[TestFixture]
public sealed class JavaScriptObjectFreezeTests {

  private const string Source = """
    'use strict';
    class Profile { constructor(name, a, b) { this.name = name; this.a = a; this.b = b; } score() { return (this.a ? 10 : 0) + (this.b ? 1 : 0) + this.name.length * 100; } }
    const P1 = Object.freeze(new Profile('fips', true, true));
    const P2 = Object.freeze(new Profile('r3', false, true));
    class Modes { constructor() { this.ADD = 0; this.XOR = 3; Object.freeze(this); } }
    /** @type {Modes} */
    const Mode = new Modes();
    /** @param {number} n */
    export function f(n) { const p = n > 0 ? P1 : P2; return p.score() + (n > 1 ? Mode.XOR : Mode.ADD); }
    class Eng {
      /**
       * @param {number} k
       * @param {Profile} [profile] - which profile; P1 by default
       */
      constructor(k, profile) { this.profile = profile ? profile : P1; this.k = k; }
      run() { return this.profile.score() * 10 + this.k; }
    }
    /** @param {boolean} alt */
    export function engine(alt) { return new Eng(1, alt ? P2 : P1).run() * 100000 + new Eng(2).run(); }
    export function left() { return new Eng(3).run(); }
    """;

  private static IrModule Imported(string source = Source) {
    var result = JavaScriptFrontend.Import("freeze.mjs", source);
    Assert.That(result.Diagnostics.Where(diagnostic => diagnostic.Severity == DiagnosticSeverity.Error), Is.Empty, string.Join("; ", result.Diagnostics));
    Assert.That(IrVerifier.Verify(result.Module!), Is.Empty);
    return result.Module!;
  }

  /// <summary>Frozen profiles read through a conditional and a frozen object of modes, in the interpreter and in C#.</summary>
  [TestCase(0.0, 201.0)]
  [TestCase(1.0, 411.0)]
  [TestCase(2.0, 414.0)]
  public void AFrozenObjectNothingWrites_IsTheObject(double n, double expected) {
    var module = Imported();
    var compiled = GeneratedCSharp.Compile(LegalizedCSharp.Emit(module, CSharpProfile.Default)[0].Content, false);
    Assert.That(System.Convert.ToDouble(IrInterpreter.Call(module, "f", [n])), Is.EqualTo(expected));
    Assert.That(System.Convert.ToDouble(compiled.Method("f").Invoke(null, [n])), Is.EqualTo(expected));
  }

  /// <summary>Boundaries: the optional parameter stated as a class, passed and left out, and left out by every call of a function.</summary>
  [TestCase("engine", true, 201104112.0)]
  [TestCase("engine", false, 411104112.0)]
  [TestCase("left", null, 4113.0)]
  public void AnOptionalParameterStatedAsAClass_IsTheClassOrUndefined(string function, bool? alt, double expected) {
    var module = Imported();
    object?[] arguments = alt is { } given ? [given] : [];
    var compiled = GeneratedCSharp.Compile(LegalizedCSharp.Emit(module, CSharpProfile.Default)[0].Content, false);
    Assert.That(System.Convert.ToDouble(IrInterpreter.Call(module, function, arguments)), Is.EqualTo(expected));
    Assert.That(System.Convert.ToDouble(compiled.Method(function).Invoke(null, arguments)), Is.EqualTo(expected));
  }

  /// <summary>Python, Perl and Rust write the module.</summary>
  [Test]
  public void EveryTarget_WritesTheModule() {
    var module = Imported();
    Assert.That(PythonEmitter.Check(IrBlockValues.Lower(module, PythonEmitter.BlockValueForms), PythonProfile.Default), Is.Empty);
    Assert.That(PerlEmitter.Check(IrBlockValues.Lower(module, IrBlockValueForms.Lambda)), Is.Empty);
    Assert.That(RustEmitter.Check(RustEmitter.Legalize(module, () => PrecomputedImplementations.Module, RustProfile.Default), RustProfile.Default), Is.Empty);
  }

  /// <summary>
  /// Error paths: a frozen object a method steps or stores into, a constructor stores into behind its freeze of <c>this</c>, a derived
  /// constructor stores into, or a constructor writes through another object - where node throws a TypeError - is refused by name.
  /// </summary>
  [TestCase("class P { constructor() { this.a = 1; } bump() { this.a++; } } const Q = Object.freeze(new P()); export function f() { Q.bump(); return Q.a; }")]
  [TestCase("class P { constructor() { this.a = 1; } set(v) { this.a = v; } } const Q = Object.freeze(new P()); export function f() { Q.set(2); return Q.a; }")]
  [TestCase("class P { constructor() { this.a = 1; Object.freeze(this); this.a = 2; } } export function f() { return new P().a; }")]
  [TestCase("class P { constructor() { this.a = 1; Object.freeze(this); } } class S extends P { constructor() { super(); this.b = 2; } } export function f() { return new S().a; }")]
  [TestCase("class P { constructor(o) { this.a = 1; if (o) o.a = 5; } } const Q = Object.freeze(new P(null)); export function f() { new P(Q); return Q.a; }")]
  public void AFrozenObjectSomethingWrites_IsRefusedByName(string source) {
    var result = JavaScriptFrontend.Import("freeze.mjs", "'use strict';\n" + source + "\n");
    Assert.That(result.Diagnostics.Select(diagnostic => diagnostic.Message), Has.Some.Contains("Object.freeze of P"));
  }
}
