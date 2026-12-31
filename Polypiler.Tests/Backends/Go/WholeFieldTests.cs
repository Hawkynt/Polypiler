using System;
using System.Collections.Generic;
using System.Globalization;
using System.Linq;
using NUnit.Framework;
using Polypiler.Cli;
using Polypiler.Core.Backends.Go;
using Polypiler.Core.Backends.Go.Passes;
using Polypiler.Core.Frontends.CSharp;
using Polypiler.Core.Frontends.JavaScript;
using Polypiler.Core.IR;
using Polypiler.Core.IR.Interpreter;
using Polypiler.Core.Optimize;
using Polypiler.Core.Optimize.Target;

namespace Polypiler.Tests.Backends.Go;

/// <summary>
/// Private fields that are <c>f64</c> in the IR and integers in Go, since every value written to them is a whole number
/// (#4059). Every module is run by the interpreter before and after. The packages are built and run in
/// <c>tests/features/lang/go/be-go-float-counters.feature</c>.
/// </summary>
[TestFixture]
public sealed class WholeFieldTests {

  /// <summary>The block every hash of the corpus fills: what is taken fits the block and the data.</summary>
  private const string Absorber = """
    class Absorber {
      /** @param {int32} size @param {function(uint8[]):void} process */
      constructor(size, process) {
        if (!(size > 0)) throw new Error('size');
        /** @type {int32} */ this._size = size;
        /** @type {function(uint8[]):void} */ this._process = process;
        /** @type {uint8[]} */ this._held = new Uint8Array(size);
        this._pending = 0;
        this._length = 0;
      }
      /** @param {uint8[]} data */
      absorb(data) {
        const size = this._size, total = data.length;
        let offset = 0;
        while (offset < total) {
          if (this._pending === size) { this._process(this._held); this._pending = 0; }
          const take = Math.min(size - this._pending, total - offset);
          for (let i = 0; i < take; i++) this._held[this._pending + i] = data[offset + i];
          this._pending += take;
          offset += take;
          this._length += take;
        }
      }
      left() { return this._held[this._pending - 1] + this._pending * 256 + this._length * 65536; }
    }
    /** @param {int32} n */
    export function f(n) {
      const data = new Uint8Array(n & 63);
      for (let i = 0; i < data.length; i++) data[i] = i * 7;
      let sum = 0;
      const a = new Absorber(16, block => { sum = (sum * 31 + block[0] + block[15]) | 0; });
      a.absorb(data); a.absorb(data);
      return ((n & 63) === 0 ? sum : sum + a.left()) | 0;
    }
    """;

  private static readonly int[] _numbers = [0, 1, 2, 5, 15, 16, 17, 40, 63];

  private static IrModule Script(string source) {
    var imported = JavaScriptFrontend.Import("Fields.mjs", source);
    Assert.That(imported.Module, Is.Not.Null, string.Join("; ", imported.Diagnostics.Select(diagnostic => diagnostic.Message)));
    return imported.Module! with { Name = "Fields" };
  }

  /// <summary>A class with a field <c>_p</c>, a list of numbers and a method <c>run</c>.</summary>
  private static string Class(string run, string first = "0", string more = "", string call = "") => $$"""
    const SIZE = 5, EVEN = SIZE * 2, HALF = SIZE / 2;
    /** @param {number} a @param {number} b @returns {uint32} */
    function and(a, b) { return (a & b) >>> 0; }
    /** @param {number} a @returns {number} */
    function next(a) { return Math.min(a + 3, 40); }
    /** @param {number} a @returns {number} */
    function half(a) { return a / 2; }
    /** @param {int32} a @returns {int32} */
    function deep(a) { return deeper(a) + 1; }
    /** @param {int32} a @returns {int32} */
    function deeper(a) { let t = 0; for (let i = 0; i < 3; i++) t += a & i; return t; }
    let moving = 1;
    /** @param {number} a */
    export function move(a) { moving = a; }
    class Box {
      constructor() { this._p = {{first}}; /** @type {int32[]} */ this._t = [3, 1, 4, 1, 5, 9, 2, 6]; }
      {{more}}
      /** @param {int32} n */
      run(n) { {{run}} }
      show() { return this._p; }
    }
    /** @param {int32} n */
    export function f(n) { const b = new Box(); {{call}} b.run(n); b.run((n + 1) | 0); return b.show(); }
    """;

  private static string Called(IrModule module, int argument) {
    try {
      return Convert.ToString(module.Globals.Count > 0 ? IrInterpreter.Call(module, "f", [argument]) : IrInterpreter.Call(module, "f", [argument], 2_000_000), CultureInfo.InvariantCulture)!;
    } catch (Exception thrown) when (thrown is IrTrapException or IrException or IrBudgetException or NullReferenceException or InvalidOperationException) {
      return thrown.GetType().Name + ": " + thrown.Message;
    }
  }

  /// <summary>The module with its fields lowered, well typed and with the results and traps of before.</summary>
  private static IrModule Same(IrModule module) {
    Assert.That(IrVerifier.Verify(module), Is.Empty);
    var lowered = GoWholeFields.Run(module);
    Assert.That(IrVerifier.Verify(lowered), Is.Empty);
    foreach (var number in _numbers)
      Assert.That(Called(lowered, number), Is.EqualTo(Called(module, number)), $"f({number})");
    return lowered;
  }

  private static IrType TypeOf(IrModule module, string field = "_p") => module.Types.OfType<IrClassType>().SelectMany(type => type.Fields).Single(candidate => candidate.Name == field).Type;

  /// <summary>The types of the variables of a function, by their names.</summary>
  private static string Locals(IrModule module, string function) => string.Join(" ", module.Functions.Single(candidate => candidate.Name == function).Locals.Select(local => $"{local.Name}:{local.Type}"));

  private static string Text(IrModule module, TargetPassOptions? passes = null)
    => string.Concat(GoEmitter.Emit(GoEmitter.Legalize(module, () => PrecomputedImplementations.Module, GoProfile.Default, FloatMode.Accurate, passes: passes), GoProfile.Default).Select(file => file.Content));

  [Test]
  public void TheBlockOfAHash_IsCountedWithIntegers() {
    var lowered = Same(Script(Absorber));
    Assert.That(TypeOf(lowered, "_pending"), Is.EqualTo(IrType.I32));
    Assert.That(TypeOf(lowered, "_length"), Is.EqualTo(IrType.F64), "nothing bounds how much is absorbed");
    Assert.That(Locals(lowered, "Absorber.absorb"), Does.Contain("offset:i32").And.Contains("take:i32").And.Contains("i:i32"));
  }

  [TestCase("this._p = n & 7;", true, TestName = "Whole field: a mask")]
  [TestCase("this._p = n >>> 0;", true, TestName = "Whole field: a word without a sign")]
  [TestCase("this._p = n;", true, TestName = "Whole field: an integer")]
  [TestCase("this._p = and(this._p + 1, 255);", true, TestName = "Whole field: a function that is a mask")]
  [TestCase("this._p = (this._p + 1) % SIZE;", true, TestName = "Whole field: goes round")]
  [TestCase("this._p = EVEN;", true, TestName = "Whole field: a constant of the module")]
  [TestCase("this._p = Math.floor((n & 63) / 4);", true, TestName = "Whole field: a quotient rounded")]
  [TestCase("this._p = Math.min(this._p + 3, 40);", true, TestName = "Whole field: a minimum")]
  [TestCase("this._p = Math.max(this._p - 3, 0);", true, TestName = "Whole field: a maximum")]
  [TestCase("this._p = this._p > 6 ? 0 : this._p + 1;", true, TestName = "Whole field: a choice")]
  [TestCase("if (this._p >= 7) this._p = 0; else this._p++;", true, TestName = "Whole field: a test in front of a step")]
  [TestCase("if (this._p === 7) this._p = 0; this._p += 1;", false, TestName = "Float stays: only the number at the end is tested")]
  [TestCase("if (!(this._p < 7) || n < 0) this._p = 0; this._p += 1;", true, TestName = "Whole field: one of two tests")]
  [TestCase("if (this._p > 6) return; this._p++;", true, TestName = "Whole field: behind a return")]
  [TestCase("if (this._p > 0) this._p--;", true, TestName = "Whole field: a step down")]
  [TestCase("for (this._p = 1; this._p < 8; ++this._p) if (this._t[this._p - 1] > n) break;", true, TestName = "Whole field: the counter of a loop")]
  [TestCase("this._p = 0; while (this._p < this._t.length) { if (this._t[this._p] === 4) { this._p += 2; continue; } this._p++; }", true, TestName = "Whole field: a loop that is continued")]
  [TestCase("this._p = 0; do { this._p++; } while (this._p < (n & 7));", false, TestName = "Float stays: a loop that tests at its end")]
  [TestCase("if (this._p >= 8) this._p = 0; this._t[0] = this._t[this._p++];", true, TestName = "Whole field: a step in an index")]
  [TestCase("let q = this._p; q = (q + 9) & 15; this._p = q;", true, TestName = "Whole field: through a variable")]
  [TestCase("switch (n & 3) { case 0: this._p = 1; break; case 1: this._p = 2; break; default: this._p = 3; }", true, TestName = "Whole field: a switch")]
  [TestCase("try { this._p = n & 3; if (n > 5) throw new Error('x'); } catch (e) { this._p = 9; }", true, TestName = "Whole field: a clause that catches")]
  [TestCase("this._p = n / 2;", false, TestName = "Fraction stays: a quotient")]
  [TestCase("this._p = HALF;", false, TestName = "Fraction stays: a constant that is one")]
  [TestCase("this._p = 0.5; this._p = 0;", false, TestName = "Fraction stays: written over")]
  [TestCase("this._p = -(n & 7);", false, TestName = "Fraction stays: may be -0")]
  [TestCase("this._p = (0 - (n & 7)) % 4;", false, TestName = "Fraction stays: a remainder that may be -0")]
  [TestCase("this._p = (this._p + (n & 7)) % (n & 3);", false, TestName = "Fraction stays: a remainder by what may be 0")]
  [TestCase("this._p++;", false, TestName = "Fraction stays: nothing bounds the step")]
  [TestCase("this._p -= 1;", false, TestName = "Fraction stays: nothing bounds the step down")]
  [TestCase("this._p = this._p * 3 + 1;", false, TestName = "Fraction stays: nothing bounds the product")]
  [TestCase("if (this._p < 8) { this.other(); this._p++; }", true, TestName = "Whole field: a call between the test and the step")]
  [TestCase("const g = () => { this._p = 0.5; }; g(); this._p = 1;", false, TestName = "Fraction stays: a closure writes one")]
  [TestCase("this._p = next(this._p);", true, TestName = "Whole field: what a function gives")]
  [TestCase("for (const v of this._t) if (this._p < 9) this._p++; else this._p = 0;", true, TestName = "Whole field: a loop over a list")]
  [TestCase("if (n > 1) { let q = this._p; this._p = Math.min(q + 1, 9); } else { let q = 3 | 0; this._t[0] = q; }", true, TestName = "Whole field: two variables of one name")]
  [TestCase("if (n > 1) { let q = this._p; this._p = Math.min(q + 1, 9); } else { let q = this._p; this._p = Math.min(q + 2, 9); }", true, TestName = "Whole field: two variables of one name and type")]
  [TestCase("const q = this._p; this._t[1] = q > 100 ? 1 : 2; if (q >= 0) this._p = Math.min(Math.floor(q) + 1, 9);", true, TestName = "Whole field: a choice that is decided")]
  [TestCase("const q = this._p; this._t[1] = q < 100 ? 1 : 2; if (q <= 50 && q < 60) this._p = Math.min(Math.ceil(q) + 1, 9);", true, TestName = "Whole field: an order that is decided")]
  [TestCase("let q = 0; const r = (q = Math.min(this._p + 1, 9)) > 5 ? 0 : q; this._p = r;", true, TestName = "Whole field: a variable set in an expression")]
  [TestCase("let q = 0; const r = (q = this._p + 1) > 5 ? 0 : q; this._p = r;", false, TestName = "Float stays: a variable set and tested in one expression")]
  [TestCase("const q = this._p++ + this._p++; this._p = q > 9 ? 0 : 1;", false, TestName = "Float stays: two steps in one statement")]
  [TestCase("if (this._p !== 0) this._p = 0; else this._p = 3;", true, TestName = "Whole field: a test for another number")]
  [TestCase("this._p = this._p > 3 ? half(this._p) : 7;", false, TestName = "Fraction stays: what a function gives")]
  [TestCase("this._p = moving;", false, TestName = "Fraction stays: a variable of the module something writes")]
  [TestCase("if (this._p < 8) { console.log(\"x\" + n); this._p++; }", true, TestName = "Whole field: a line written in between")]
  [TestCase("if (this._p < 8) { [1, 2].forEach(v => { this._t[0] = v; }); this._p++; }", false, TestName = "Float stays: what is called in between is not known")]
  [TestCase("const q = this; q._p = 3; if (q._p < 8) q._p++;", true, TestName = "Whole field: through another variable")]
  [TestCase("if (this._p < 8) { const o = new Box(); this._t[0] = o._t[1]; this._p++; }", false, TestName = "Float stays: another object is made in between")]
  [TestCase("if (this._p < 8) { this._t[0] = deep(n); this._p++; }", true, TestName = "Whole field: a function that calls another one in between")]
  [TestCase("if (this._p < 8) { if (n < 0) throw new Error(\"x\"); this._p++; }", true, TestName = "Whole field: an exception in between")]
  [TestCase("if (this._p < 8) { this._t[0] = Math.abs(n) & 7; this._p++; }", true, TestName = "Whole field: a function of the library in between")]
  [TestCase("if (n > 3) { this._p = 1; return; } else { this._p = 2; return; }", true, TestName = "Whole field: both arms return")]
  [TestCase("if (n > 3) this._p = 1; else { this._p = 2; return; } this._p++;", true, TestName = "Whole field: one arm returns")]
  [TestCase("for (let i = 0; i < 6; i++) { if (i === n) continue; this._p = i; }", true, TestName = "Whole field: the counter of a loop that is continued")]
  [TestCase("let i = 0; do { if (i === n) continue; this._p = Math.min(this._p + 1, 9); } while (++i < 6);", true, TestName = "Whole field: a continued loop that tests at its end")]
  [TestCase("for (;;) { if (this._p > 7) { this._p = 0; break; } this._p++; }", true, TestName = "Whole field: a loop that only a break ends")]
  [TestCase("do { this._p = 4; break; } while (n > 0);", true, TestName = "Whole field: a loop that runs once")]
  [TestCase("this._p = 9007199254740990; this._p++; this._p = 0;", true, TestName = "Whole field: a step to the last whole number")]
  [TestCase("this._p = 9007199254740991; this._p++; this._p = 0;", false, TestName = "Float stays: a step beyond the last whole number")]
  [TestCase("this._p = Math.floor((n & 63) / (n & 3));", false, TestName = "Fraction stays: a quotient by what may be 0")]
  [TestCase("this._p = Math.floor((3 - (n & 63)) / 4);", false, TestName = "Float stays: a quotient below 0")]
  [TestCase("this._p = Math.min(this._p + 1, n / 2);", false, TestName = "Fraction stays: the smaller of a whole number and a fraction")]
  [TestCase("this._p = Math.min(this._p + (n & 1) + (n & 5) + (n & 7), 50);", true, TestName = "Whole field: a sum of many")]
  [TestCase("this._p = -5; this._p = (this._p & 12) + (this._p & -4) + 8;", true, TestName = "Whole field: a mask of a number below 0")]
  [TestCase("const q = this._p - this._t[0]; if (q < 5 && this._p > q) this._p = 3; else this._p = 4;", true, TestName = "Whole field: a difference that is compared")]
  [TestCase("const q = this._p; this._t[1] = (Math.floor(q) / 2) | 0; this._t[2] = (Math.ceil(q) / 3) | 0; this._p = Math.min(q + 1, 9);", true, TestName = "Whole field: a rounding of a whole number in a float")]
  [TestCase("const s = new Set([1, 2]); for (const v of s) if (this._p < 9) this._p += v & 1;", true, TestName = "Whole field: a loop over a set")]
  [TestCase("const s = new Map([[1, 2]]); if (this._p < 9) { for (const [k, v] of s) this._t[k] = v; this._p++; }", true, TestName = "Whole field: a loop over a map in between")]
  [TestCase("if (this._p < 8) { try { this._t[0] = deep(n); } catch (e) { this._t[0] = 1; } this._p++; }", true, TestName = "Whole field: a clause in between")]
  [TestCase("this._t[0] = 0; this._p = Math.min(this._p + (this._t[0] & n), 9) & n;", true, TestName = "Whole field: a mask of two numbers of any sign")]
  [TestCase("for (let i = 0; i < 6; i++) { if (this._p < 7) { this._p++; continue; } this._p = 0; }", true, TestName = "Whole field: a loop whose steps continue it")]
  [TestCase("for (let i = 0; i < 6; i++) { this._p = i; return; }", true, TestName = "Whole field: a loop that returns")]
  [TestCase("this._p = Math.min(0.5, this._p + 1);", false, TestName = "Fraction stays: a fraction or a whole number")]
  [TestCase("this._p = -9007199254740990; this._p--; this._p = 0;", true, TestName = "Whole field: a step to the first whole number")]
  [TestCase("this._p = -9007199254740991; this._p--; this._p = 0;", false, TestName = "Float stays: a step beyond the first whole number")]
  public void AField_IsWhatIsWrittenToIt(string run, bool isWhole)
    => Assert.That(TypeOf(Same(Script(Class(run, more: run.Contains("other", StringComparison.Ordinal) ? "other() { this._p = Math.min(this._p * 2 + 1, 1000); }" : "")))).IsInteger, Is.EqualTo(isWhole));

  /// <summary>The limits of the numbers a double and an <c>i32</c> hold.</summary>
  [TestCase("2147483647", "i32")]
  [TestCase("2147483648", "u32")]
  [TestCase("4294967296", "i64")]
  [TestCase("-2147483648", "i32")]
  [TestCase("-2147483649", "i64")]
  [TestCase("9007199254740991", "i64")]
  [TestCase("9007199254740992", "f64")]
  [TestCase("-0", "f64")]
  [TestCase("NaN", "f64")]
  public void TheLimits_GiveTheType(string first, string type) => Assert.That(TypeOf(Same(Script(Class("if (n === 3) this._p = 0;", first)))).ToString(), Is.EqualTo(type));

  /// <summary>What a method leaves in its object is known behind its call.</summary>
  [TestCase("fill() { this._t[0] = 1; this._p = 0; }", true, TestName = "Behind a call: the field is 0")]
  [TestCase("fill() { if (this._t[0] > 1) { this._p = 2; return; } this._p = 0; }", true, TestName = "Behind a call: one of two numbers")]
  [TestCase("fill() { if (this._t[0] > 100) this._p = 0; }", false, TestName = "Behind a call: only sometimes")]
  [TestCase("fill() { this._t[0] = 1; const g = () => { return 0; }; this._p = g(); }", true, TestName = "Behind a call: the return of a closure is none of the method")]
  public void ACall_LeavesWhatItWrote(string fill, bool isWhole)
    => Assert.That(TypeOf(Same(Script(Class("if (this._p >= 8) this.fill(); this._t[1] = this._t[this._p++];", "8", fill)))).IsInteger, Is.EqualTo(isWhole));

  /// <summary>A step has the type of what it steps, so that nothing converts it.</summary>
  [Test]
  public void AStep_IsOfTheTypeOfItsPlace() {
    var lowered = Same(Script(Class("let x = 0; if (this._p < 9) x++; this._t[1] = x++ & 7; this._p = Math.min(x + 1, 12); this._t[2] = this._p++ & 7;")));
    var steps = lowered.Functions.SelectMany(function => IrTree.Nodes(function.Body)).OfType<IrStep>().ToList();
    Assert.That(steps, Is.Not.Empty);
    Assert.That(steps.Select(step => step.Type), Is.All.EqualTo(IrType.I32));
    Assert.That(steps.Select(step => step.Target.Type), Is.All.EqualTo(IrType.I32));
  }

  /// <summary>A method of a derived class runs where the one of its base is called.</summary>
  [TestCase("this._p = 2;", true, TestName = "Overridden: writes a whole number")]
  [TestCase("this._p = 0.5;", false, TestName = "Overridden: writes a fraction")]
  [TestCase("if (this._p > 1000) this._p = 0;", true, TestName = "Overridden: leaves the field")]
  public void AnOverriddenMethod_IsOneThatMayRun(string body, bool isWhole) => Assert.That(TypeOf(Same(CSharp($$"""
    public class Box {
      internal double _p;
      public virtual void Change() { _p = 1; }
      public void Run(int n) { Change(); if (_p < 8) _p++; else _p = 0; }
      public double Show() { return _p; }
    }
    public class Other : Box { public override void Change() { {{body.Replace("this.", "", StringComparison.Ordinal)}} } }
    public static class Program { public static double f(int n) { Box b = new Box(); if ((n & 1) != 0) b = new Other(); b.Run(n); b.Run(n); return b.Show(); } }
    """))).IsInteger, Is.EqualTo(isWhole));

  /// <summary>C# hands on references, runs iterators and writes statements of its own.</summary>
  [TestCase("if (_p < 9) _p++;", true, TestName = "C#: a step")]
  [TestCase("_p = Math.Floor(_p) + 1; if (_p > 9) _p = 0;", false, TestName = "C#: stepped before it is tested")]
  [TestCase("_p = Size;", false, TestName = "C#: a public variable any caller writes")]
  [TestCase("_p = Fixed;", false, TestName = "C#: a variable that is set when the program starts")]
  [TestCase("if (_p < 9) { _sum++; _p++; } _sum--;", true, TestName = "C#: steps of an integer beside it")]
  [TestCase("Set(ref _p);", false, TestName = "C#: a reference to the field")]
  [TestCase("double q = 0; Set(ref q); _p = q;", false, TestName = "C#: a reference to a variable")]
  [TestCase("if (_p < 9) { foreach (var v in new[] { 1, 2 }) _sum += v; _p++; }", true, TestName = "C#: a loop over an array")]
  [TestCase("if (_p < 9) { Console.WriteLine(\"x\"); _p++; }", true, TestName = "C#: a line written in between")]
  [TestCase("if (_p < 9) { foreach (var v in Count(n & 3)) _sum += v; _p++; }", false, TestName = "C#: an iterator in between")]
  [TestCase("if (_p < 9) { try { _sum = 100 / n; } catch (DivideByZeroException thrown) { _sum = thrown.Message.Length; } _p++; }", true, TestName = "C#: a clause that catches")]
  [TestCase("if (_p < 9) { Func<int, int> g = v => v + 1; _sum = g(n); _p++; }", false, TestName = "C#: a delegate in between")]
  [TestCase("double q; if (n > 2) q = 1; else q = 2; _p = q;", true, TestName = "C#: a variable without a value")]
  public void ASourceOfCSharp_IsReadTheSameWay(string run, bool isWhole) => Assert.That(TypeOf(Same(CSharp($$"""
    using System;
    using System.Collections.Generic;
    public class Box {
      private double _p;
      private int _sum;
      public static double Size = 5;
      public static readonly double Fixed = 5;
      private static void Set(ref double place) { place = 0.5; }
      private IEnumerable<int> Count(int n) { for (var i = 0; i < n; ++i) { _p = 3; yield return i; } }
      public void Run(int n) { {{run}} }
      public double Show() { return _p * 3 + _sum; }
    }
    public static class Program { public static double f(int n) { var b = new Box(); b.Run(n); b.Run(n); return b.Show(); } }
    """))).IsInteger, Is.EqualTo(isWhole));

  private static IrModule CSharp(string source) {
    var imported = CSharpFrontend.Import("Fields.cs", source);
    Assert.That(imported.Module, Is.Not.Null, string.Join("; ", imported.Diagnostics.Select(diagnostic => diagnostic.Message)));
    return imported.Module!;
  }

  /// <summary>A comparison is not written where the numbers of the field, -3 to 9, answer it.</summary>
  [TestCase("q < 10", true)]
  [TestCase("q < 9", false)]
  [TestCase("q < -2", false)]
  [TestCase("q < -3", true)]
  [TestCase("q <= 9", true)]
  [TestCase("q <= 8", false)]
  [TestCase("q <= -3", false)]
  [TestCase("q <= -4", true)]
  [TestCase("q > -4", true)]
  [TestCase("q > -3", false)]
  [TestCase("q > 8", false)]
  [TestCase("q > 9", true)]
  [TestCase("q >= -3", true)]
  [TestCase("q >= -2", false)]
  [TestCase("q >= 9", false)]
  [TestCase("q >= 10", true)]
  [TestCase("q === 2", false)]
  [TestCase("q !== 30", false)]
  [TestCase("10 > q", true)]
  [TestCase("q + 1 === 1 + q", true)]
  [TestCase("q + 1 === q", false)]
  public void AComparison_IsAnsweredByWhatTheFieldHolds(string test, bool isAnswered) {
    var module = Script(Class($"const q = this._p; this._t[0] = {test} ? 1 : 2; this._p = Math.max(Math.min(this._p + n, 9), -3);", "2"));
    var lowered = Same(module);
    Assert.That(TypeOf(lowered).IsInteger, Is.True);
    Assert.That(Choices(lowered) < Choices(module), Is.EqualTo(isAnswered));

    static int Choices(IrModule module) => IrTree.Nodes(module.Functions.Single(function => function.Name == "Box.run").Body).OfType<IrConditional>().Count();
  }

  /// <summary>The field and its bound are written in any order, and what is taken is the smaller of any two.</summary>
  [TestCase("this._p = 0; this._size = size;", "this._p = Math.min(this._p + 1, this._size);", true)]
  [TestCase("this._size = 9; this._p = 0; this._size = size;", "if (this._p !== this._size) this._p++;", true)]
  [TestCase("this._size = size; this._p = 0;", "if (this._steps < 9 && this._p < this._size) this._p++; this._steps--;", true)]
  [TestCase("this._size = size; this._p = size;", "this._p = this._p === this._size ? 0 : this._p + 1;", true)]
  [TestCase("this._size = size; this._p = this._size;", "this._p = Math.min(this._size, this._p + (total & 3));", true)]
  [TestCase("this._p = 5; this._size = size;", "this._p = Math.min(this._p + 1, this._size);", true)]
  [TestCase("this._size = size; this._p = 0;", "this._p = this._size + 1; this._p = this._p + 1;", true)]
  [TestCase("this._size = size; this._p = 0;", "if (this._size === this._p) this._p = 0; else this._p++;", true)]
  [TestCase("this._size = size; this._p = 0;", "if (this._size === this._p) this._p = 0; this._p++;", false)]
  [TestCase("this._size = size; this._p = 0;", "if (this._p !== this._size) this._p++;", true)]
  [TestCase("this._size = size; this._p = 0;", "if (this._p !== this._steps) this._p++;", false)]
  public void ABound_IsWrittenInAnyOrder(string constructor, string run, bool isWhole) => Assert.That(TypeOf(Same(Script($$"""
    class Box {
      /** @param {int32} size */
      constructor(size) { if (size < 1) throw new Error('size'); /** @type {int32} */ this._size = 1; /** @type {int32} */ this._steps = 0; {{constructor}} }
      /** @param {int32} total */
      run(total) { this._steps++; {{run}} }
      show() { return this._p * 100 + this._steps; }
    }
    /** @param {int32} n */
    export function f(n) { const b = new Box(7); b.run(n); b.run((n + 1) | 0); return b.show(); }
    """))).IsInteger, Is.EqualTo(isWhole));

  /// <summary>Two variables may hold one object.</summary>
  [Test]
  public void AnotherObject_MayBeTheSame() => Assert.Multiple(() => {
    Assert.That(TypeOf(Same(Script(Class("if (this._p < 8) { this.with(this); this._p++; }", more: "/** @param {Box} o */ with(o) { o._p = 100; o._p = Math.min(o._p, 9); }")))), Is.EqualTo(IrType.F64), "nothing bounds it behind the call");
    Assert.That(TypeOf(Same(Script(Class("this.with(this);", more: "/** @param {Box} o */ with(o) { if (this._p < 8) { o._p = 7; this._p++; } }")))), Is.EqualTo(IrType.F64), "the write of one object reaches the other");
  });

  /// <summary>A bound that is another field holds of every object: neither may be written past the other.</summary>
  [TestCase("this._p = 0;", "size", "i32", TestName = "A field that bounds: written in the constructor alone")]
  [TestCase("this._p = 0; this._size = 3;", "size", "f64", TestName = "A field that bounds: written again")]
  [TestCase("this._p = 0;", "size - 100", "f64", TestName = "A field that bounds: may lie below 0")]
  public void ABoundOfTheObject_HoldsAsLongAsNothingWritesIt(string reset, string size, string type) {
    var module = Script($$"""
      class Box {
        /** @param {int32} size */
        constructor(size) { if (size < 1) throw new Error('size'); /** @type {int32} */ this._size = {{size}}; this._p = 0; }
        /** @param {int32} total */
        run(total) {
          let offset = 0;
          while (offset < total) {
            if (this._p === this._size) this.reset();
            const take = Math.min(this._size - this._p, total - offset);
            this._p += take;
            offset += take;
            if (take < 1) return;
          }
        }
        reset() { {{reset}} }
        show() { return this._p; }
      }
      /** @param {int32} n */
      export function f(n) { const b = new Box(7); b.run(n); b.run((n + 1) | 0); return b.show(); }
      """);
    var lowered = Same(module);
    Assert.That(Locals(lowered, "Box.run").Contains("offset:i32"), Is.EqualTo(type == "i32"));
  }

  [Test]
  public void WhatACallerSees_Stays() => Assert.Multiple(() => {
    Assert.That(TypeOf(Same(Script(Class("this._p = Math.min(this._p + 3, 40);").Replace("_p", "place", StringComparison.Ordinal))), "place"), Is.EqualTo(IrType.F64), "a public field");
    var none = Script("/** @param {int32} n */ export function f(n) { return n; }");
    Assert.That(GoWholeFields.Run(none), Is.SameAs(none));
    var fraction = Script(Class("this._p = n / 2;"));
    Assert.That(GoWholeFields.Run(fraction), Is.SameAs(fraction));
    Assert.That(() => GoWholeFields.Run(null!), Throws.ArgumentNullException);
  });

  [Test]
  public void TheFields_ArePartOfO0030_AndDoneOnce() {
    var module = Script(Absorber);
    Assert.That(Text(module), Does.Contain("take := min(size-a.pending, total-offset)").And.Match(@"pending +int32").And.Contains("a.pending + i\n"));
    Assert.That(Text(module, new TargetPassOptions { Disabled = new HashSet<string> { "O0030" } }), Does.Match(@"pending +float64"));
    Assert.That(Text(module, new TargetPassOptions { Level = OptimizationLevel.None }), Does.Match(@"pending +float64"));
    var once = GoWholeFields.Run(module);
    Assert.That(IrPrinter.Print(GoWholeFields.Run(once)), Is.EqualTo(IrPrinter.Print(once)));
  }

  /// <summary>Classes drawn at random give what they gave before.</summary>
  [TestCase(0, 6)]
  [TestCase(20, 220, Category = "Slow")]
  [TestCase(220, 420, Category = "Slow")]
  [TestCase(420, 620, Category = "Slow")]
  public void DrawnClasses_KeepTheirValues(int first, int end) {
    var whole = 0;
    for (var round = first; round < end; ++round) {
      var source = new Drawn(new Random(round)).Source();
      try {
        whole += Same(Script(source)).Types.OfType<IrClassType>().SelectMany(type => type.Fields).Count(field => field.Name is "_p" or "_q" && field.Type.IsInteger);
      } catch (Exception) {
        TestContext.Out.WriteLine($"{round}: {source}");
        throw;
      }
    }

    Assert.That(whole, Is.GreaterThan((end - first) / 4), "too few of the fields are integers");
  }

  /// <summary>A class with two fields that are stepped, compared, copied and handed to each other.</summary>
  private sealed class Drawn(Random random) {

    private int _loops;

    private string Pick(params string[] choices) => choices[random.Next(choices.Length)];

    private string Place() => this.Pick("this._p", "this._q", "this._p", "x", "y", "o._p");

    private string Value(int depth) => depth == 0 ? this.Pick(this.Place(), this.Place(), "n", "this._size", "0", "1", "3", "7") : random.Next(9) switch {
      0 => $"Math.min({this.Value(depth - 1)}, {this.Value(depth - 1)})",
      1 => $"Math.max({this.Value(depth - 1)}, 0)",
      2 => $"({this.Value(depth - 1)} & 15)",
      3 => $"(({this.Value(depth - 1)} & 63) % 5)",
      4 => $"({this.Test()} ? {this.Value(depth - 1)} : {this.Value(depth - 1)})",
      5 => $"Math.floor(({this.Value(depth - 1)} & 63) / 3)",
      _ => $"({this.Value(depth - 1)} {this.Pick("+", "-", "-", "+", "*")} {this.Value(0)})"
    };

    private string Test() => random.Next(5) switch {
      0 => $"!({this.Value(0)} {this.Pick("<", ">", "===")} {this.Value(0)})",
      1 => $"({this.Value(0)} < {this.Value(0)} {this.Pick("&&", "||")} {this.Value(0)} >= {this.Value(0)})",
      _ => $"{this.Value(0)} {this.Pick("<", "<=", ">", ">=", "===", "!==")} {this.Value(random.Next(2))}"
    };

    private string Statement(int depth) {
      switch (random.Next(depth == 0 ? 6 : 10)) {
        case 0:
          return $"if ({this.Place()} < {this.Pick("7", "this._size", "n")}) {this.Place()}++;";
        case 1:
          return $"t = (t * 31 + ({this.Pick("this._p++", "this._q--", "x++", "this._p")} & 1023)) | 0;";
        case 2:
          return $"{this.Place()} {this.Pick("+=", "-=")} Math.min({this.Value(0)} - {this.Place()}, {this.Value(0)});";
        case 6:
          return $"if ({this.Test()}) {{ {this.Block(depth - 1)} }} else {{ {this.Block(depth - 1)} }}";
        case 7:
          var name = "i" + this._loops++;
          return $"for (let {name} = 0; {name} < {this.Pick("6", "this._size", "x", "this._p")} && {name} < 9; {name}++) {{ {this.Block(depth - 1)} {this.Pick("", $"if ({this.Test()}) continue;", $"if ({this.Test()}) break;")} {this.Statement(0)} }}";
        case 8:
          return this.Pick("this.reset();", "o.reset();", "if (this._p >= 7) this.reset();");
        case 9:
          return this.Pick("{ const g = () => { this._q = 2; }; g(); }", "o = this;", "{ const z = this._p; this._p = z + 1; }");
        default:
          return $"{this.Place()} = {this.Value(random.Next(3))};";
      }
    }

    private string Block(int depth) => string.Join(" ", Enumerable.Range(0, random.Next(1, 4)).Select(_ => this.Statement(depth)));

    public string Source() => $$"""
      class Box {
        /** @param {int32} size */
        constructor(size) { if (!(size > 0)) throw new Error('size'); /** @type {int32} */ this._size = size; this._p = {{this.Pick("0", "0", "3", "size")}}; this._q = 0; }
        reset() { {{this.Pick("this._p = 0;", "this._q = 0; this._p = 1;", "if (this._q > 3) { this._q = 0; return; } this._p = 0;")}} }
        /** @param {Box} b @param {int32} n */
        run(b, n) {
          let o = b, t = 0, x = 0, y = {{this.Pick("0", "n & 7", "this._p")}};
          {{this.Block(2)}} {{this.Block(2)}} {{this.Block(1)}}
          return (t + x * 3 + y) | 0;
        }
        show() { return (this._p * 65537 + this._q * 257) | 0; }
      }
      /** @param {int32} n */
      export function f(n) { const a = new Box(5), b = new Box(9); let t = a.run(b, n); t = (t * 7 + a.run(a, (n + 1) | 0)) | 0; t = (t * 7 + b.run(a, 3)) | 0; return (t * 31 + a.show() * 7 + b.show()) | 0; }
      """;

  }

}
