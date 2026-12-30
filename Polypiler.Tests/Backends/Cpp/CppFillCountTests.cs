using System;
using System.Linq;
using NUnit.Framework;
using Polypiler.Core.Backends.Cpp;
using Polypiler.Core.Frontends.JavaScript;
using Polypiler.Core.IR;
using Polypiler.Core.IR.Interpreter;
using static Polypiler.Tests.Backends.Cpp.CppTestHarness;

namespace Polypiler.Tests.Backends.Cpp;

/// <summary>
/// Fields that count what a block holds, which are <c>f64</c> in the IR and integers in C++, and the numbers beside them:
/// the smaller of two, the rest behind a comparison, the sum up to one (#4468). Every module is run by the interpreter
/// before and after. The C++ is compiled and run in <c>tests/features/lang/cpp/be-cpp-whole-numbers.feature</c>.
/// </summary>
[TestFixture]
public sealed class CppFillCountTests {

  /// <summary>The absorber of the Cipher corpus, with what it does to a block folded into a number. It gives up after some rounds: a block of 0 bytes is never filled.</summary>
  private const string Source = """
    class Absorber {
      /** @param {int32} size @param {function(uint8[]):void} take */
      constructor(size, take) {
        if (!(size > 0)) throw new Error('size');
        /** @type {int32} */ this._size = size;
        /** @type {function(uint8[]):void} */ this._take = take;
        /** @type {uint8[]} */ this._held = new Array(9).fill(0);
        this._pending = 0;
        this._length = 0;
      }
      /** @param {uint8[]} data */
      absorb(data) {
        const size = this._size;
        const total = data.length;
        let offset = 0;
        let rounds = 0;
        while (offset < total) {
          if (rounds++ > 9) return;
          if (this._pending === size) { this._take(this._held); this._pending = 0; }
          const take = Math.min(size - this._pending, total - offset);
          for (let i = 0; i < take; i++) this._held[this._pending + i] = data[offset + i];
          this._pending += take;
          offset += take;
          this._length += take;
        }
      }
      reset() { this._pending = 0; }
      state() { return this._pending * 1000 + this._length; }
    }
    /** @param {int32} n @param {int32} size */
    export function f(n, size) {
      let sum = 0;
      const a = new Absorber(size, (b) => { for (let i = 0; i < b.length; i++) sum = (sum * 31 + b[i]) | 0; });
      for (let k = 0; k < 3; k++) { const d = new Uint8Array(n); for (let i = 0; i < n; i++) d[i] = i * 7 + k; a.absorb(d); }
      const state = a.state();
      a.reset();
      return (sum + state * 3 + a.state()) | 0;
    }
    """;

  /// <summary>The absorber with one part of it written otherwise.</summary>
  private static IrModule Module(string part = "", string other = "") {
    var source = Source.ReplaceLineEndings("\n");
    if (part.Length > 0) {
      Assert.That(source, Does.Contain(part));
      source = source.Replace(part, other, StringComparison.Ordinal);
    }

    return Imported(source);
  }

  private static IrModule Imported(string source) {
    var imported = JavaScriptFrontend.Import("m.js", source);
    Assert.That(imported.Module, Is.Not.Null, string.Join("; ", imported.Diagnostics));
    return imported.Module!;
  }

  private static string Ran(IrModule module, params int[] arguments) {
    var ran = IrInterpreter.Run(module, "f", [.. arguments.Select(argument => IrValue.Of(IrType.I32, argument))]);
    return $"{ran.Outcome} {ran.Value} {ran.Trap}";
  }

  /// <summary>The module with its counts and the numbers beside them made integers, well typed, with the results of before.</summary>
  private static IrModule Lowered(IrModule module, params int[][] arguments) {
    Assert.That(IrVerifier.Verify(module), Is.Empty);
    var (counted, counts) = CppFillCounts.Run(module);
    Assert.That(IrVerifier.Verify(counted), Is.Empty);
    var lowered = CppWholeNumbers.Run(counted, counts);
    Assert.That(IrVerifier.Verify(lowered), Is.Empty);
    foreach (var given in arguments) {
      Assert.That(Ran(counted, given), Is.EqualTo(Ran(module, given)), $"f({string.Join(", ", given)}), the field alone");
      Assert.That(Ran(lowered, given), Is.EqualTo(Ran(module, given)), $"f({string.Join(", ", given)})");
    }

    return lowered;
  }

  private static readonly int[][] _pieces = [.. from n in new[] { 0, 1, 7, 9 } from size in new[] { -1, 0, 1, 8 } select new[] { n, size }];

  private static string Field(IrModule module, string name = "_pending") => module.Types.OfType<IrClassType>().SelectMany(type => type.Fields).Single(field => field.Name == name).Type.ToString();

  private static string Local(IrModule module, string function, string name) => module.Functions.Single(candidate => candidate.Name == function).Locals.Single(local => local.Name == name).Type.ToString();

  [Test]
  public void TheAbsorberOfACipher_CountsWithIntegers() {
    var lowered = Lowered(Module(), _pieces);
    Assert.Multiple(() => {
      Assert.That(Field(lowered), Is.EqualTo("i32"));
      Assert.That(Field(lowered, "_length"), Is.EqualTo("f64"), "nothing bounds a total");
      foreach (var name in new[] { "offset", "take", "i" })
        Assert.That(Local(lowered, "Absorber.absorb", name), Is.EqualTo("i32"), name);
    });
  }

  // ---- The size ---------------------------------------------------------------------------------

  /// <summary>The tests of a constructor that leave out negative numbers, and those that do not.</summary>
  [TestCase("!(size > 0)", "i32")]
  [TestCase("!(size >= 0)", "i32")]
  [TestCase("!(size > -1)", "i32")]
  [TestCase("!(size > -2)", "f64")]
  [TestCase("!(size >= -1)", "f64")]
  [TestCase("size <= 0", "i32")]
  [TestCase("size <= -1", "i32")]
  [TestCase("size <= -2", "f64")]
  [TestCase("size < 0", "i32")]
  [TestCase("size < -1", "f64")]
  [TestCase("0 >= size", "i32")]
  [TestCase("0 > size", "i32")]
  [TestCase("!(0 < size)", "i32")]
  [TestCase("!(0 <= size)", "i32")]
  [TestCase("!(0 >= size)", "f64")]
  [TestCase("size < 0 || size > 99", "i32")]
  [TestCase("size > 99 || size < 0", "i32")]
  [TestCase("size > 99 || size > 98", "f64")]
  [TestCase("size < 0 && size > -99", "f64")]
  [TestCase("!(size >= 0 && size < 99)", "i32")]
  [TestCase("!(size < 99 && size >= 0)", "i32")]
  [TestCase("!(size >= 0 || size < 99)", "f64")]
  [TestCase("size === -1", "f64")]
  public void TheSize_IsTestedForNegativeNumbers(string test, string type)
    => Assert.That(Field(Lowered(Module("!(size > 0)", test), _pieces)), Is.EqualTo(type));

  [TestCase("if (!(size > 0)) throw new Error('size');", "")]
  [TestCase("if (!(size > 0)) throw new Error('size');", "if (!(size > 0)) { this._length = 0; }")]
  [TestCase("if (!(size > 0)) throw new Error('size');", "if (!(size > 0)) throw new Error('size'); else size = size - 9;")]
  [TestCase("this._size = size;", "this._size = size; if (size > 8) this._size = 8;")]
  [TestCase("this._size = size;", "this._size = size; this._size = 7;")]
  [TestCase("this._size = size;", "this._size = 0; if (size > 8) this._size = size;")]
  [TestCase("this._size = size;", "this._size = -size;")]
  [TestCase("reset() { ", "reset() { this._size = 5; ")]
  public void ASizeThatMayBeNegativeOrChange_IsNone(string part, string other)
    => Assert.That(Field(Lowered(Module(part, other), _pieces)), Is.EqualTo("f64"));

  [TestCase("this._size = size;", "this._size = 8;")]
  [TestCase("this._size = size;", "this._size = this._held0.length;")]
  [TestCase("const size = this._size;", "const size = 8;")]
  public void ASizeByItsForm_NeedsNoTest(string part, string other)
    => Assert.That(Field(Lowered(Imported(Source.Replace(part, other, StringComparison.Ordinal).Replace("if (!(size > 0)) throw new Error('size');", "/** @type {uint8[]} */ this._held0 = [1, 2, 3];", StringComparison.Ordinal)), _pieces)), Is.EqualTo("i32"));

  // ---- What is written --------------------------------------------------------------------------

  /// <summary>Other writes of the count beside those that fill the block, whose size is a field.</summary>
  [TestCase("this._pending = 0;", "i32")]
  [TestCase("this._pending = 1;", "f64")]
  [TestCase("this._pending = -1;", "f64")]
  [TestCase("this._pending = 0.5;", "f64")]
  [TestCase("this._pending = this._length;", "f64")]
  [TestCase("this._pending++;", "f64")]
  [TestCase("const g = () => { this._pending = 0; }; g();", "f64")]
  public void EveryOtherWrite_HasToStayInside(string write, string type)
    => Assert.That(Field(Lowered(Module("reset() { this._pending = 0; }", $"reset() {{ {write} }}"), _pieces)), Is.EqualTo(type));

  /// <summary>The same where the size is 8.</summary>
  [TestCase("8", "i32")]
  [TestCase("9", "f64")]
  [TestCase("7.5", "f64")]
  [TestCase("-0", "f64")]
  public void AConstant_IsNoMoreThanTheSize(string value, string type)
    => Assert.That(Field(Lowered(Imported(Source.Replace("const size = this._size;", "const size = 8;", StringComparison.Ordinal).Replace("reset() { this._pending = 0; }", $"reset() {{ this._pending = {value}; }}", StringComparison.Ordinal)), _pieces)), Is.EqualTo(type));

  /// <summary>What stands in place of the statement that fills the block, or in front of it.</summary>
  [TestCase("this._pending += take;", "this._pending = take + this._pending;", "i32")]
  [TestCase("this._pending += take;", "if (take > 0) this._pending += take;", "i32")]
  [TestCase("this._pending += take;", "this._pending += take + 0.5;", "f64")]
  [TestCase("this._pending += take;", "this._pending += 1; this._pending += take - 1;", "f64")]
  [TestCase("this._pending += take;", "this._pending += take; if (take > 60) this._pending += take;", "f64")]
  [TestCase("this._pending += take;", "for (let j = 0; j < 1; j++) this._pending += take;", "f64")]
  [TestCase("for (let i = 0; i < take", "this._take(this._held); for (let i = 0; i < take", "f64")]
  [TestCase("Math.min(size - this._pending, total - offset)", "Math.min(total - offset, size - this._pending)", "i32")]
  [TestCase("Math.min(size - this._pending, total - offset)", "Math.min(this._size - this._pending, total - offset)", "i32")]
  [TestCase("Math.min(size - this._pending, total - offset)", "Math.min(size - this._pending, 3)", "i32")]
  [TestCase("Math.min(size - this._pending, total - offset)", "Math.min(size - this._pending, 0.5)", "f64")]
  [TestCase("Math.min(size - this._pending, total - offset)", "Math.min(size - this._pending, total)", "i32")]
  [TestCase("Math.min(size - this._pending, total - offset)", "Math.min(size - this._pending, total + 1 - offset)", "f64")]
  [TestCase("Math.min(size - this._pending, total - offset)", "Math.max(1, total - offset)", "f64")]
  [TestCase("const take = Math.min(size - this._pending, total - offset);", "let take = Math.min(size - this._pending, total - offset); if (offset === 1000) take = 5;", "f64")]
  public void TheBlock_IsFilledByWhatFits(string part, string other, string type)
    => Assert.That(Field(Lowered(Module(part, other), _pieces)), Is.EqualTo(type));

  /// <summary>The comparison that says that something is left, which has to hold where the rest is taken.</summary>
  [TestCase("while (offset < total) {", "while (total > offset) {", "i32")]
  [TestCase("while (offset < total) {", "while (offset < total && offset < 1000) {", "i32")]
  [TestCase("while (offset < total) {", "for (; offset < total;) {", "i32")]
  [TestCase("while (offset < total) {", "while (offset !== total) {", "f64")]
  [TestCase("while (offset < total) {", "while (offset < total || offset < 0) {", "f64")]
  [TestCase("while (offset < total) {", "while (true) { if (!(offset < total)) break;", "f64")]
  [TestCase("while (offset < total) {", "while (offset < total) { if (offset === 999) offset = 2000;", "f64")]
  [TestCase("let offset = 0;", "let offset = 0; const back = () => { offset = offset + 0; }; back();", "f64")]
  [TestCase("let offset = 0;", "let offset = 0.5 - 0.5 * size / size;", "f64")]
  public void TheRest_IsWholeAndNotNegative(string part, string other, string type)
    => Assert.That(Field(Lowered(Module(part, other), _pieces)), Is.EqualTo(type));

  [Test]
  public void AModuleWithoutACount_StaysAsItIs() => Assert.Multiple(() => {
    foreach (var source in new[] {
      "/** @param {int32} n @param {int32} k */ export function f(n, k) { return n + k | 0; }",
      "class A { constructor() { this._x = 0.5; } get() { return this._x; } } export function f(n) { return new A().get() * n | 0; }",
      "class A { constructor() { this._x = 0.5; } add(v) { this._x = this._x + v / 2; return this._x; } } export function f(n) { return new A().add(n | 0) | 0; }"
    }) {
      var module = Imported(source);
      var (counted, counts) = CppFillCounts.Run(module);
      Assert.That(counted, Is.SameAs(module));
      Assert.That(counts.IsEmpty, Is.True);
    }
  });

  // ---- The numbers beside a count -----------------------------------------------------------------

  private static string Whole(string body, string name) {
    var module = Imported($"/** @param {{int32}} n @param {{int32}} k */ export function f(n, k) {{ {body} }}");
    var lowered = Lowered(module, [.. from n in new[] { int.MinValue, -3, 0, 1, 7, 20, int.MaxValue } from k in new[] { -2, 0, 1, 3, 8 } select new[] { n, k }]);
    return Local(lowered, "f", name);
  }

  private const string Pieces = "let s = 0; const total = n < 0 ? 0 : n > 99 ? 99 : n; let offset = 0; while (offset < total) { const take = Math.min(4, total - offset); s = (s * 3 + take) | 0; offset += take; } return s;";

  [Test]
  public void APositionMovedByTheRest_EndsAtTheBound() => Assert.Multiple(() => {
    Assert.That(Whole(Pieces, "offset"), Is.EqualTo("i32"));
    Assert.That(Whole(Pieces, "take"), Is.EqualTo("i32"));
    Assert.That(Whole(Pieces.Replace("total - offset", "total - offset + 0.5", StringComparison.Ordinal), "take"), Is.EqualTo("f64"));
  });

  /// <summary>The smaller and the larger of whole numbers, of a fraction and of a zero with a sign.</summary>
  [TestCase("const t = Math.min(n * 2, 7); return a(t);", "i64")]
  [TestCase("const t = Math.max(n * 0.5, 7); return a(t);", "f64")]
  public void TheNearerOfTwoNumbers_IsWholeAsTheyAre(string body, string type) {
    var module = Imported($"/** @param {{number}} v */ function a(v) {{ let s = 0; for (let i = 0; i < v; i++) {{ s = (s + i) | 0; if (i > 9) break; }} return s; }} /** @param {{int32}} n */ export function f(n) {{ {body} }}");
    var lowered = Lowered(module, [-4], [0], [3], [9]);
    Assert.That(Local(lowered, "f", "t"), Is.EqualTo(type));
  }

  // ---- What a comparison says, and how long -------------------------------------------------------

  private static readonly IrLocal _n = L("n", IrType.I32);
  private static readonly IrLocal _k = L("k", IrType.I32);
  private static readonly IrLocal _s = L("s", IrType.I32);
  private static readonly IrLocal _a = L("a", IrType.F64);
  private static readonly IrLocal _b = L("b", IrType.F64);
  private static readonly IrLocal _t = L("t", IrType.F64);

  private static IrBinary Less(IrExpr left, IrExpr right) => Bin(IrBinaryOp.Less, left, right);

  private static IrBinary Minus(IrExpr left, IrExpr right) => Bin(IrBinaryOp.Subtract, left, right);

  private static IrConvert Small(IrLocal local) => new(IrType.F64, Bin(IrBinaryOp.Remainder, R(local), I(50)));

  /// <summary>Folds an answer into the result: a comparison taken for decided that is not gives another one.</summary>
  private static IrIf Tells(IrExpr condition) => new(condition, Block(new IrAssign(_s, Bin(IrBinaryOp.Add, Bin(IrBinaryOp.Multiply, R(_s), I(3)), I(1)))), Block(new IrAssign(_s, Bin(IrBinaryOp.Multiply, R(_s), I(3)))));

  private static IrModule Module(params IrStmt[] body)
    => new("M", [Function("f", IrType.I32, [_n, _k], [new IrDeclare(_s, I(1)), new IrDeclare(_a, Small(_n)), new IrDeclare(_b, Small(_k)), .. body, new IrReturn(Bin(IrBinaryOp.Xor, R(_s), Bin(IrBinaryOp.Xor, Whole(_a), Whole(_b))))])]);

  /// <summary>A variable read as an integer, which makes it one.</summary>
  private static IrConvert Whole(IrLocal local) => new(IrType.I32, R(local), IrConversion.Trap);

  private static readonly int[][] _pairs = [.. from n in new[] { -49, -1, 0, 1, 30 } from k in new[] { -49, 0, 1, 2 } select new[] { n, k }];

  /// <summary>Whether <c>b - a &lt; 0</c> is decided behind <c>a &lt; b</c> and some statements.</summary>
  private static bool Decides(params IrStmt[] between) => DecidesIn(new IrIf(Less(R(_a), R(_b)), Block([.. between, Tells(Less(Minus(R(_b), R(_a)), F64(0)))]), null));

  private static bool DecidesIn(IrStmt statement)
    => IrTree.Nodes(Lowered(Module(statement), _pairs).Functions[0].Body).OfType<IrConst>().Any(constant => constant.Type == IrType.Bool);

  [Test]
  public void AComparison_HoldsUntilOneOfItsSidesIsWritten() => Assert.Multiple(() => {
    Assert.That(Decides(), Is.True);
    Assert.That(Decides(new IrDeclare(_t, R(_a))), Is.True, "another variable");
    Assert.That(Decides(new IrAssign(_b, Minus(R(_b), F64(90)))), Is.False, "the bound");
    Assert.That(Decides(new IrAssign(_a, Bin(IrBinaryOp.Add, R(_a), F64(90)))), Is.False, "the variable");
    Assert.That(Decides(new IrIf(Less(R(_n), I(3)), Block(new IrAssign(_b, F64(-60))), null)), Is.False, "in a branch");
    Assert.That(Decides(new IrFor(Less(R(_s), I(3)), Block(new IrAssign(_s, I(5))), Block(new IrAssign(_b, F64(-60))))), Is.False, "in the step of a loop");
    Assert.That(Decides(new IrExprStmt(new IrBind(_b, F64(-60)))), Is.False, "in an expression");
    Assert.That(DecidesIn(new IrIf(Less(R(_a), R(_b)), Block(), Block(Tells(Less(Minus(R(_b), R(_a)), F64(0)))))), Is.False, "in the other branch");
    Assert.That(DecidesIn(new IrIf(Bin(IrBinaryOp.Greater, R(_b), R(_a)), Block(Tells(Less(Minus(R(_b), R(_a)), F64(1)))), null)), Is.True, "the other way round");
    Assert.That(DecidesIn(new IrIf(Bin(IrBinaryOp.LessOrEqual, R(_a), R(_b)), Block(Tells(Less(Minus(R(_b), R(_a)), F64(1)))), null)), Is.False, "they may be equal");
  });

  /// <summary>Random statements over three variables that hold small whole numbers, whose differences and sums are compared.</summary>
  [Test]
  public void RandomModules_GiveWhatTheyGave([Range(0, 5)] int part) {
    var random = new Random(4468 + part);
    IrLocal[] all = [_a, _b, _t];
    var integers = 0;
    for (var module = 0; module < 100; ++module) {
      var lowered = Lowered(Module([new IrDeclare(_t, Bin(IrBinaryOp.Add, R(_a), R(_b))), .. Statements(3), new IrAssign(_s, Bin(IrBinaryOp.Xor, R(_s), Whole(_t)))]), _pairs);
      integers += Local(lowered, "f", "a") == "f64" ? 0 : 1;
    }

    Assert.That(integers, Is.GreaterThan(20), "enough of them compute with integers");

    IrLocalRef Any() => R(all[random.Next(3)]);

    IrExpr Value() => random.Next(7) switch {
      0 => Minus(Any(), Any()),
      1 => Bin(IrBinaryOp.Add, Any(), Any()),
      2 or 3 => new IrIntrinsic(random.Next(4) == 0 ? IrIntrinsicOp.Max : IrIntrinsicOp.Min, IrType.F64, [random.Next(2) == 0 ? Any() : Minus(Any(), Any()), Minus(Any(), Any())]),
      4 => Bin(IrBinaryOp.Add, Any(), F64(random.Next(-60, 60))),
      5 => F64(random.Next(-60, 60)),
      _ => Any()
    };

    IrBinary Condition() => Bin((IrBinaryOp)random.Next((int)IrBinaryOp.Less, (int)IrBinaryOp.GreaterOrEqual + 1), random.Next(3) == 0 ? Value() : Any(), random.Next(3) == 0 ? Value() : Any());

    IrStmt[] Statements(int depth) => [.. Enumerable.Range(0, random.Next(2, 5)).Select(_ => Statement(depth))];

    // A comparison, a statement that may end it, and the difference it says something of.
    IrIf Asked(int least, int by) => new(Less(R(all[least]), R(all[(least + by) % 3])), Block(Statement(0), Tells(Less(Minus(R(all[(least + by) % 3]), R(all[least])), F64(1)))), null);

    IrStmt Statement(int depth) => random.Next(depth == 0 ? 6 : 10) switch {
      <= 2 => new IrAssign(all[random.Next(3)], Value()),
      <= 5 => Tells(Bin((IrBinaryOp)random.Next((int)IrBinaryOp.Less, (int)IrBinaryOp.GreaterOrEqual + 1), Value(), F64(random.Next(-2, 3)))),
      6 => new IrIf(Condition(), Block(Statements(depth - 1)), Block(Statements(depth - 1))),
      7 => Asked(random.Next(3), random.Next(1, 3)),
      _ => new IrIf(Condition(), Block(Statements(depth - 1)), null)
    };
  }

}
