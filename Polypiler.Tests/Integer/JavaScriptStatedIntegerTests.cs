using System;
using System.Linq;
using NUnit.Framework;
using Polypiler.Backends.Testing;
using Polypiler.Core;
using Polypiler.Core.Backends.CSharp;
using Polypiler.Core.Backends.JavaScript;
using Polypiler.Core.Frontends.JavaScript;
using Polypiler.Core.IR;
using Polypiler.Prototype.Testing;

namespace Polypiler.Tests.Integer;

/// <summary>
/// Exact integers stored or passed where JSDoc states an integer type (#1416), as the Cipher
/// framework's <c>BlockAbsorber</c> keeps <c>/** @type {int} */ this._pending</c> and adds
/// <c>Math.min(blockSize - this._pending, total - offset)</c> to it: a sum, a difference and a product of
/// integers, and <c>Math.min</c>, <c>max</c> and <c>abs</c> of them, are integers a double computes as
/// JavaScript does; the stated place converts them, exactly where they fit and trapping with 'integer
/// overflow' where they do not (<c>js-stated-integer</c>). A result keeps its own type whatever
/// <c>@returns</c> states: the uncoerced sum is the double node returns. A value that may have a fraction
/// is refused where it is passed. The expected values are node's on the same source.
/// JSDoc integer types are taken as contracts here (<c>--jsdoc-contracts</c>); by default they are hints (#2450).
/// </summary>
[TestFixture]
public sealed class JavaScriptStatedIntegerTests {

  private const string Source = """
    class Pending {
      constructor() {
        /** @type {int} */
        this.p = 0;
      }
      /**
       * @param {int} b
       * @param {int} t
       */
      add(b, t) { this.p += Math.min(b - this.p, t); }
    }
    /**
     * @param {int} a
     * @returns {int}
     */
    function twice(a) { return a + a; }
    /**
     * @param {int} a
     * @param {int} d
     * @returns {int}
     */
    function shift(a, d) { return id(a + d); }
    /**
     * @param {int} v
     * @returns {int}
     */
    function id(v) { return v; }
    /**
     * @param {int} a
     * @param {int} b
     * @returns {int}
     */
    function ops(a, b) { return Math.max(a - b, 0) + Math.abs(a - b) * 2 - id(a * 3) + Math.min(a, b - 1); }
    /**
     * @param {int} n
     * @returns {number}
     */
    function local(n) {
      /** @type {int} */
      const m = n * n - 1;
      return m;
    }
    /**
     * @param {int} n
     * @returns {uint8[]}
     */
    function counts(n) {
      const out = [];
      out.push(n + 1, n * 1, n - 1);
      return out;
    }
    /**
     * @param {int} big
     * @returns {int}
     */
    function wide(big) {
      let x = big;
      for (let i = 0; i < 3; i++) x = x * 65536;
      return x - x + big;
    }
    export function pending() { const q = new Pending(); q.add(64, 10); q.add(64, 100); return q.p; }
    export function inRange() { return twice(1073741823); }
    export function largest() { return shift(2147483646, 1); }
    export function past() { return shift(2147483647, 1); }
    export function below() { return shift(-2147483648, -1); }
    export function operations() { return ops(7, 10) * 1000 + ops(10, 7); }
    export function quotients() { return id(Math.floor(-7 / 2)) * 100 + id(Math.ceil(7 / 2)); }
    export function square() { return local(1000); }
    export function bytes() { const b = counts(3); return b[0] * 100 + b[1] * 10 + b[2]; }
    export function huge() { return wide(5); }
    """;

  private static IrModule Import(string source) {
    var result = JavaScriptFrontend.Import("m.mjs", source, contracts: true);
    Assert.That(result.Diagnostics.Where(diagnostic => diagnostic.Severity == DiagnosticSeverity.Error), Is.Empty, string.Join("; ", result.Diagnostics));
    Assert.That(IrVerifier.Verify(result.Module!), Is.Empty);
    return result.Module!;
  }

  private static object? Run(string text, string function) {
    try {
      return GeneratedCSharp.Compile(text, false).Method(function).Invoke(null, []);
    } catch (System.Reflection.TargetInvocationException invoked) when (invoked.InnerException is OverflowException) {
      return "integer overflow";
    }
  }

  /// <summary>
  /// Scenario: a pending count (64). Operations: <c>+</c>, <c>-</c>, <c>*</c>, <c>Math.min</c>, <c>max</c>,
  /// <c>abs</c>, the rounding of a quotient; places: a field, an argument, a local, the elements of
  /// a stated <c>uint8[]</c>; a product past 2^53 is still the integer JavaScript computes. Boundaries:
  /// 2147483647 is the value, 2147483648 and -2147483649 trap.
  /// </summary>
  [TestCase("pending", 64.0)]
  [TestCase("inRange", 2147483646.0)]
  [TestCase("largest", 2147483647.0)]
  [TestCase("operations", -8015.0)]
  [TestCase("quotients", -396.0)]
  [TestCase("square", 999999.0)]
  [TestCase("bytes", 432.0)]
  [TestCase("huge", 5.0)]
  public void ExactIntegers_HoldWhatNodeHolds(string function, double expected) {
    var module = Import(Source);
    Assert.That(Convert.ToDouble(IrInterpreter.Call(module, function, [])), Is.EqualTo(expected));
    var text = LegalizedCSharp.Emit(module, CSharpProfile.Default)[0].Content;
    Assert.That(Convert.ToDouble(Run(text, function)), Is.EqualTo(expected), text);
  }

  /// <summary>Scenario: leaving the stated range of a parameter traps, past the largest and below the smallest <c>int</c>, where node keeps 2147483648 and -2147483649.</summary>
  [TestCase("past")]
  [TestCase("below")]
  public void LeavingTheStatedRange_Traps(string function) {
    var module = Import(Source);
    Assert.That(() => IrInterpreter.Call(module, function, []), Throws.TypeOf<IrTrapException>().With.Message.Contains("integer overflow"));
    Assert.That(Run(LegalizedCSharp.Emit(module, CSharpProfile.Default)[0].Content, function), Is.EqualTo("integer overflow"));
  }

  /// <summary>Happy path: the module announces the trap; the places are of the stated types; the JavaScript translation is well-formed.</summary>
  [Test]
  public void StatedPlaces_AreTheStatedIntegers() {
    var result = JavaScriptFrontend.Import("m.mjs", Source, contracts: true);
    Assert.That(result.Caveats.Select(caveat => caveat.Id), Has.Member(JavaScriptFrontend.StatedInteger));
    var text = LegalizedCSharp.Emit(result.Module!, CSharpProfile.Default)[0].Content;
    Assert.That(text, Does.Contain("public int p;").And.Contain("static double twice(int a)").And.Contain("id(checked((int)").And.Contain("List<byte> counts(int n)"));
    var script = LegalizedJavaScript.Emit(result.Module!, JavaScriptProfile.Default).Single().Content;
    Assert.That(GeneratedJavaScript.Problems(script, JavaScriptProfile.Default), Is.Empty, script);
  }

  /// <summary>A sum stored into a place that holds it is no trap: the module has no such caveat.</summary>
  [Test]
  public void SumThatFits_HasNoCaveat() {
    var result = JavaScriptFrontend.Import("m.mjs", "/** @param {uint8} a @returns {uint16} */ export function f(a) { return a + a; }", contracts: true);
    Assert.That(result.Caveats.Select(caveat => caveat.Id), Has.No.Member(JavaScriptFrontend.StatedInteger));
    Assert.That(IrInterpreter.Call(result.Module!, "f", [(byte)255]), Is.EqualTo((ushort)510));
  }

  /// <summary>
  /// A value that may have a fraction - a quotient, a square root, the minimum of a fraction, the maximum of
  /// nothing - passed as a stated integer is checked where it enters (#2339): the module announces it.
  /// </summary>
  [TestCase("return id(Math.sqrt(a));")]
  [TestCase("return id(a / 2);")]
  [TestCase("return id(Math.min(a, 0.5));")]
  [TestCase("return id(Math.abs(a / 2));")]
  [TestCase("return id(Math.max());")]
  public void Fraction_IsChecked(string body) {
    var result = JavaScriptFrontend.Import("m.mjs", $$"""
      /**
       * @param {int} v
       * @returns {int}
       */
      function id(v) { return v; }
      /**
       * @param {int} a
       * @returns {int}
       */
      export function f(a) { {{body}} }
      """, contracts: true);
    Assert.That(result.Module, Is.Not.Null, string.Join("; ", result.Diagnostics));
    Assert.That(result.Caveats.Select(caveat => caveat.Id), Has.Member(JavaScriptFrontend.StatedFraction));
  }

  /// <summary>A result JSDoc states an integer of that may have a fraction stays the double it is, as the recorded fixture <c>contradictedResult</c> says.</summary>
  [Test]
  public void ContradictedResult_StaysADouble() {
    var module = Import("/** @param {int} a @returns {int} */ export function f(a) { return a / 2; }");
    Assert.That(module.Functions[0].ReturnType, Is.EqualTo(IrType.F64));
    Assert.That(IrInterpreter.Call(module, "f", [3]), Is.EqualTo(1.5));
  }

  /// <summary>A whole double that may be a NaN stays the double it is where a function states an integer result, as before.</summary>
  [Test]
  public void WholeThatMayBeNaN_StaysADouble() {
    var module = Import("/** @param {number} v @returns {int} */ export function f(v) { return Math.trunc(v) % 7; }");
    Assert.That(module.Functions[0].ReturnType, Is.EqualTo(IrType.F64));
    Assert.That(IrInterpreter.Call(module, "f", [-15.5]), Is.EqualTo(-1.0));
  }

  /// <summary>A loop over a list in a function value a method is passed, whose element is a local of the function value (#1416, sha256's Finish).</summary>
  [Test]
  public void LoopInAFunctionValue_IsALocalOfIt() {
    var module = Import("""
      class Holder {
        constructor() { /** @type {int} */ this.n = 3; }
        /**
         * @template T
         * @param {function(int):T} finalize
         * @returns {T}
         */
        Finish(finalize) { return finalize(this.n); }
      }
      /**
       * @param {int} n
       * @returns {int[]}
       */
      function parts(n) { const out = []; for (let i = 0; i < n; i++) out.push(i); return out; }
      class User {
        constructor() { /** @type {number} */ this.total = 0; }
        /** @param {number} v */
        add(v) { this.total += v; }
        run() {
          new Holder().Finish(n => {
            for (const p of parts(n))
              this.add(p);
          });
          return this.total;
        }
      }
      export function f() { return new User().run(); }
      """);
    Assert.That(IrInterpreter.Call(module, "f", []), Is.EqualTo(3.0));
  }

  /// <summary>A variable of the module computed by a function that tests a regular expression starts after the expression's field (#1416, sha256's K).</summary>
  [Test]
  public void ModuleVariableOfARegexTest_StartsAfterTheRegex() {
    var module = Import("""
      /**
       * @param {string} s
       * @returns {int}
       */
      function count(s) { if (!/^[a-z]*$/.test(s)) throw new Error('x'); return s.length; }
      const N = count('abc');
      export function f() { return N; }
      """);
    var text = LegalizedCSharp.Emit(module, CSharpProfile.Default)[0].Content;
    Assert.That(Convert.ToDouble(GeneratedCSharp.Compile(text, false).Method("f").Invoke(null, [])), Is.EqualTo(3.0), text);
  }

  private const string More = """
    /**
     * @param {int} v
     * @returns {int}
     */
    function id(v) { return v; }
    /**
     * @param {int} a
     * @param {int} b
     * @returns {int}
     */
    function gcd(a, b) {
      return id(a % (b & 7));
    }
    /**
     * @param {int} a
     * @returns {int}
     */
    function absolutes(a) {
      const big = Math.trunc(a * 1.5);
      return id(Math.abs(0 - a - 1)) + id(Math.abs(a + 1) - Math.abs(-5 + 1)) + id(Math.min(Math.abs(big), 7));
    }
    /**
     * @param {int} n
     * @returns {int}
     */
    function declared(n) {
      /** @type {string} */
      const text = 'x';
      /** @type {int} */
      let a = n + 1, b = n;
      /** @type {int} */
      const c = Math.ceil(n / 3) + Math.floor(-n / 3) + Math.round(n / 1);
      return a + b + c + text.length;
    }
    export function divisor() { return gcd(-47, 18) * 100 + gcd(7, 5); }
    export function zeroDivisor() { return gcd(5, 8); }
    export function abs() { return absolutes(4); }
    export function locals() { return declared(10); }
    """;

  /// <summary>
  /// Equivalence: a remainder by a computed divisor - a NaN where it is 0, else below it - <c>Math.abs</c>
  /// of a negative, a positive and a mixed range and of no bound, the roundings of quotients, stated locals
  /// of an integer (also a declaration of two names and a local of a string, which state nothing). Values: node's.
  /// </summary>
  [TestCase("divisor", -98.0)]
  [TestCase("abs", 12.0)]
  [TestCase("locals", 32.0)]
  public void MoreExactIntegers_HoldWhatNodeHolds(string function, double expected) {
    var module = Import(More);
    Assert.That(Convert.ToDouble(IrInterpreter.Call(module, function, [])), Is.EqualTo(expected));
    var text = LegalizedCSharp.Emit(module, CSharpProfile.Default)[0].Content;
    Assert.That(Convert.ToDouble(Run(text, function)), Is.EqualTo(expected), text);
  }

  /// <summary>Boundary: a remainder by 0 is a NaN, which node returns and the stated parameter traps on (caveat <c>js-nan-store</c>).</summary>
  [Test]
  public void RemainderByZero_Traps() {
    var result = JavaScriptFrontend.Import("m.mjs", More, contracts: true);
    Assert.That(result.Caveats.Select(caveat => caveat.Id), Has.Member(JavaScriptFrontend.NaNStore));
    Assert.That(() => IrInterpreter.Call(result.Module!, "zeroDivisor", []), Throws.TypeOf<IrTrapException>().With.Message.Contains("integer overflow"));
  }

  /// <summary>
  /// A remainder by a divisor that is only ever 0, a rounding of a quotient by 0, by a fraction or of a
  /// fraction are no exact integers: they are checked where they enter the stated place (#2339), and the
  /// ones that are a NaN or an infinity for 3 raise there.
  /// </summary>
  [TestCase("id(a % 0)", true)]
  [TestCase("id(a % (a & 0 & 0) + 0 * Math.floor(a / 0))", true)]
  [TestCase("id(Math.floor(a / 0.5))", false)]
  [TestCase("id(Math.floor(a / 0))", true)]
  [TestCase("id(Math.floor((a + 0.5) / 2))", false)]
  [TestCase("id(Math.floor(a * 2))", false)]
  public void NoExactInteger_IsChecked(string value, bool raises) {
    var result = JavaScriptFrontend.Import("m.mjs", $$"""
      /**
       * @param {int} v
       * @returns {int}
       */
      function id(v) { return v; }
      /**
       * @param {int} a
       * @returns {number}
       */
      export function f(a) { return {{value}}; }
      """, contracts: true);
    Assert.That(result.Module, Is.Not.Null, string.Join("; ", result.Diagnostics));
    Assert.That(result.Caveats.Select(caveat => caveat.Id), Has.Member(JavaScriptFrontend.StatedFraction));
    if (raises)
      Assert.That(() => IrInterpreter.Call(result.Module!, "f", [3]), Throws.InstanceOf<IrException>());
    else
      Assert.That(IrInterpreter.Call(result.Module!, "f", [3]), Is.Not.Null);
  }

  /// <summary>Exception: Math.abs of two arguments is refused by name.</summary>
  [Test]
  public void AbsOfTwoArguments_IsRefused() {
    var result = JavaScriptFrontend.Import("m.mjs", """
      /** @param {int} v @returns {int} */
      function id(v) { return v; }
      /** @param {int} a @returns {number} */
      export function f(a) { return id(Math.abs(a + 1, 2)); }
      """, contracts: true);
    Assert.That(result.Module, Is.Null);
    Assert.That(result.Diagnostics.Select(diagnostic => diagnostic.Message), Has.Member("'Math.abs with 2 arguments' is not supported yet"));
  }

  /// <summary>A catch clause in a function value a method is passed: its variable is a local of the function value.</summary>
  [Test]
  public void CatchInAFunctionValue_IsALocalOfIt() {
    var module = Import("""
      class Holder {
        /**
         * @param {function(int):void} run
         */
        Run(run) { run(1); }
      }
      class User {
        constructor() { /** @type {number} */ this.total = 0; }
        go() {
          new Holder().Run(n => {
            try { throw new Error('x'); } catch (e) { this.total = n + 1; }
          });
          return this.total;
        }
      }
      export function f() { return new User().go(); }
      """);
    Assert.That(IrInterpreter.Call(module, "f", []), Is.EqualTo(2.0));
  }

  private const string Wider = """
    /** @param {uint32} a @param {uint32} b @returns {uint32} */
    function and32(a, b) { return (a & b) >>> 0; }
    /** @param {uint8[]} b @returns {number} */
    function sum(b) { let s = 0; for (let i = 0; i < b.length; i++) s += b[i]; return s; }
    /** @param {uint8} c @returns {number} */
    function twice(c) { return c * 2; }
    class Last {
      constructor() { /** @type {uint8} */ this.b = 0; }
      /** @param {number} x */
      set(x) { this.b = and32(x, 0x1ff); }
    }
    /** @param {number} m @returns {number} */
    export function pushed(m) {
      /** @type {uint8[]} */
      const buf = [];
      for (let i = 0; i < 4; i++) buf.push(and32(i * 100, m));
      return sum(buf);
    }
    /** @param {number} x @returns {number} */
    export function stored(x) {
      /** @type {uint8[]} */
      const s = [...[1, 2]];
      s[0] = and32(x, 0x1ff);
      return sum(s);
    }
    /** @param {number} x @returns {number} */
    export function passed(x) { return twice(and32(x, 0x1ff)); }
    /** @param {number} x @returns {number} */
    export function field(x) { const l = new Last(); l.set(x); return l.b; }
    """;

  /// <summary>
  /// Boundary of #2340 and #2384: an integer of the other signedness - the int32 of <c>a &amp; b</c> passed where JSDoc
  /// states uint32 - is checked into the stated type as a wider one is: a value it holds is the number node computes
  /// with, a negative one traps with 'integer overflow' where JavaScript goes on with it, the deviation js-stated-integer names.
  /// </summary>
  [TestCase(6u, 3u, 1.0)]
  [TestCase(0x7FFFFFFFu, 0xFFFFFFFFu, 1073741823.5)]
  [TestCase(0xFFFFFFFFu, 0xFFFFFFFFu, null)]
  public void IntegerOfTheOtherSignedness_IsChecked(uint a, uint b, double? expected) {
    var result = JavaScriptFrontend.Import("m.mjs", """
      /** @param {uint32} v @returns {number} */
      function half(v) { return v / 2; }
      /** @param {uint32} a @param {uint32} b @returns {number} */
      export function f(a, b) { return half(a & b); }
      """, contracts: true);
    Assert.That(result.Diagnostics.Where(diagnostic => diagnostic.Severity == DiagnosticSeverity.Error), Is.Empty, string.Join("; ", result.Diagnostics));
    if (expected is { } value)
      Assert.That(IrInterpreter.Call(result.Module!, "f", [a, b]), Is.EqualTo(value));
    else
      Assert.That(() => IrInterpreter.Call(result.Module!, "f", [a, b]), Throws.InstanceOf<IrTrapException>().With.Property(nameof(IrTrapException.Trap)).EqualTo(IrTrap.IntegerOverflow));
  }

  /// <summary>
  /// An integer of a wider type stored where JSDoc states narrower integers (#2340), as <c>rijndael.js</c>
  /// pushes <c>OpCodes.And32(b, 0xff)</c> onto a stated <c>uint8[]</c>: the place stays the stated one, the
  /// value converts where it fits - a push, an element, a parameter, a field - and traps with 'integer
  /// overflow' just past it, at 256, where node keeps 256.
  /// </summary>
  [TestCase("pushed", 255.0, 344.0)]
  [TestCase("pushed", 511.0, "integer overflow")]
  [TestCase("stored", 255.0, 257.0)]
  [TestCase("stored", 256.0, "integer overflow")]
  [TestCase("passed", 255.0, 510.0)]
  [TestCase("passed", 256.0, "integer overflow")]
  [TestCase("field", 255.0, 255.0)]
  [TestCase("field", 256.0, "integer overflow")]
  public void WiderInteger_IsCheckedIntoTheStatedPlace(string function, double argument, object expected) {
    var result = JavaScriptFrontend.Import("m.mjs", Wider, contracts: true);
    Assert.That(result.Diagnostics.Where(diagnostic => diagnostic.Severity == DiagnosticSeverity.Error), Is.Empty, string.Join("; ", result.Diagnostics));
    Assert.That(result.Caveats.Select(caveat => caveat.Id), Has.Member(JavaScriptFrontend.StatedInteger));
    object interpreted;
    try {
      interpreted = Convert.ToDouble(IrInterpreter.Call(result.Module!, function, [argument]));
    } catch (IrTrapException trap) when (trap.Message.Contains("integer overflow", StringComparison.Ordinal)) {
      interpreted = "integer overflow";
    }

    Assert.That(interpreted, Is.EqualTo(expected));
    var text = LegalizedCSharp.Emit(result.Module!, CSharpProfile.Default)[0].Content;
    object compiled;
    try {
      compiled = Convert.ToDouble(GeneratedCSharp.Compile(text, false).Method(function).Invoke(null, [argument]));
    } catch (System.Reflection.TargetInvocationException invoked) when (invoked.InnerException is OverflowException) {
      compiled = "integer overflow";
    }

    Assert.That(compiled, Is.EqualTo(expected), text);
    Assert.That(text, Does.Contain("List<byte> buf").Or.Contain("List<byte>()"));
  }

}
