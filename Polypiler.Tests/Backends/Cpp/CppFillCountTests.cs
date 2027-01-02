using System;
using System.Collections.Generic;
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
  [TestCase("-1 === size", "f64")]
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
  [TestCase("this._size = size;", "const s = size; this._size = s;")]
  [TestCase("const size = this._size;", "const size = 7.5;")]
  [TestCase("const size = this._size;", "const size = -8;")]
  [TestCase("const size = this._size;", "const size = 1e12;")]
  [TestCase("const size = this._size;", "const size = this._length;")]
  public void ASizeThatMayBeNegativeOrChange_IsNone(string part, string other)
    => Assert.That(Field(Lowered(Module(part, other), _pieces)), Is.EqualTo("f64"));

  [TestCase("this._size = size;", "this._size = 8;")]
  [TestCase("this._size = size;", "this._size = this._held0.length;")]
  [TestCase("const size = this._size;", "const size = 8;")]
  public void ASizeByItsForm_NeedsNoTest(string part, string other)
    => Assert.That(Field(Lowered(Imported(Source.Replace(part, other, StringComparison.Ordinal).Replace("if (!(size > 0)) throw new Error('size');", "/** @type {uint8[]} */ this._held0 = [1, 2, 3];", StringComparison.Ordinal)), _pieces)), Is.EqualTo("i32"));

  /// <summary>An absorber in C#, whose classes and constructors have forms JavaScript has not.</summary>
  private const string Sharp = """
    public static class P {
      private sealed class Absorber {
        private readonly int _size;
        private double _pending;
        public Absorber(int size) { if (size <= 0) throw new System.ArgumentException("size"); this._size = size; }
        public void Absorb(int total) {
          double offset = 0;
          byte[] some = { 3 };
          int rounds = 0;
          while (offset < total) {
            if (rounds++ > 9) return;
            if (this._pending == this._size) this._pending = 0;
            double take = System.Math.Min(this._size - this._pending, total - offset);
            this._pending += take;
            offset += take;
          }
        }
        public int State() => (int)this._pending;
      }
      public static int F(int n, int size) { var a = new Absorber(size); a.Absorb(n); a.Absorb(n); return a.State(); }
    }
    """;

  /// <summary>What a class and its constructors are, and what else writes the fields.</summary>
  [TestCase("", "", "i32")]
  [TestCase("private sealed class Absorber", "private sealed record Absorber", "f64")]
  [TestCase("private double _pending;", "public double _pending;", "i32")]
  [TestCase("public Absorber(int size) {", "public Absorber() : this(8) { } public Absorber(int size) {", "f64")]
  [TestCase("public Absorber(int size) {", "public Absorber(Absorber other) { this._size = 3; } public Absorber(int size) {", "i32")]
  [TestCase("throw new System.ArgumentException(\"size\"); this._size = size;", "throw new System.ArgumentException(\"size\"); size -= 1; this._size = size;", "f64")]
  [TestCase("public int State() =>", "private static void Zero(ref double value) { value = 0.5; } public void Half() { Zero(ref this._pending); } public int State() =>", "f64")]
  [TestCase("total - offset);", "some[0]);", "i32")]
  [TestCase("while (offset < total) {", "for (; offset < total; ++rounds) {", "i32")]
  [TestCase("while (offset < total) {", "for (; offset < total; offset += 0.5) {", "f64")]
  [TestCase("this._pending += take;", "try { this._pending += take; } catch (System.Exception) { this._pending = 0; }", "f64")]
  [TestCase("this._pending += take;", "int unset; unset = 1; this._pending += take; rounds += unset - 1;", "i32")]
  [TestCase("int rounds = 0;", "int rounds = 0; double[] more = { 1, 2 }; foreach (double one in more) rounds -= (int)one / 2;", "i32")]
  [TestCase("double take = System.Math.Min(this._size - this._pending, total - offset);", "double take = System.Math.Min(this._size - this._pending, total - offset); double other = 0; double both = other = take; offset += both - other;", "i32")]
  public void AClassOfCSharp_HasTheSameCounts(string part, string other, string type) {
    var source = part.Length == 0 ? Sharp : Sharp.Replace(part, other, StringComparison.Ordinal);
    Assert.That(source == Sharp, Is.EqualTo(part.Length == 0), "the part is in the source");
    var module = ImportCSharp(source);
    var (counted, counts) = CppFillCounts.Run(module);
    Assert.That(IrVerifier.Verify(counted), Is.Empty);
    var name = module.Functions.Single(function => function.Name.EndsWith("F", StringComparison.Ordinal)).Name;
    var lowered = CppWholeNumbers.Run(counted, counts);
    Assert.That(IrVerifier.Verify(lowered), Is.Empty);
    foreach (var pair in _pieces)
      Assert.That(Gives(lowered, pair), Is.EqualTo(Gives(module, pair)), $"F({string.Join(", ", pair)})");
    Assert.That(Field(counted), Is.EqualTo(type));

    string Gives(IrModule which, int[] given) {
      var ran = IrInterpreter.Run(which, name, [.. given.Select(value => IrValue.Of(IrType.I32, value))]);
      return $"{ran.Outcome} {ran.Value} {ran.Trap}";
    }
  }

  // ---- What is written --------------------------------------------------------------------------

  /// <summary>Other writes of the count beside those that fill the block, whose size is a field.</summary>
  [TestCase("this._pending = 0;", "i32")]
  [TestCase("this._pending = 1;", "f64")]
  [TestCase("this._pending = -1;", "f64")]
  [TestCase("this._pending = 0.5;", "f64")]
  [TestCase("this._pending = this._length;", "f64")]
  [TestCase("try { this._pending = 0; } catch (e) { this._pending = 0; }", "i32")]
  [TestCase("for (const x of this._held) this._pending = 0;", "i32")]
  [TestCase("{ this._pending = 0; }", "i32")]
  [TestCase("this._pending = this._length + this._length;", "f64")]
  [TestCase("this._pending = this._pending + this._length;", "f64")]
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
  [TestCase("this._pending += take;", "if (take > 0) this._pending += take; else this._pending = 0;", "i32")]
  [TestCase("this._pending += take;", "this._pending += rounds;", "f64")]
  [TestCase("this._pending += take;", "this._pending += take + 0.5;", "f64")]
  [TestCase("this._pending += take;", "this._pending += 1; this._pending += take - 1;", "f64")]
  [TestCase("this._pending += take;", "this._pending += take; if (take > 60) this._pending += take;", "f64")]
  [TestCase("this._pending += take;", "for (let j = 0; j < 1; j++) this._pending += take;", "f64")]
  [TestCase("for (let i = 0; i < take", "this._take(this._held); for (let i = 0; i < take", "f64")]
  [TestCase("Math.min(size - this._pending, total - offset)", "Math.min(total - offset, size - this._pending)", "i32")]
  [TestCase("Math.min(size - this._pending, total - offset)", "Math.min(this._size - this._pending, total - offset)", "i32")]
  [TestCase("Math.min(size - this._pending, total - offset)", "Math.min(size - this._pending, 3)", "i32")]
  [TestCase("Math.min(size - this._pending, total - offset)", "Math.min(8 - this._pending, total - offset)", "i32")]
  [TestCase("Math.min(size - this._pending, total - offset)", "Math.min(size - this._pending, -3)", "f64")]
  [TestCase("Math.min(size - this._pending, total - offset)", "Math.min(size - this._pending, data[offset])", "f64")]
  [TestCase("Math.min(size - this._pending, total - offset)", "Math.min(size - this._pending, 0.5)", "f64")]
  [TestCase("Math.min(size - this._pending, total - offset)", "Math.min(size - this._pending, total)", "i32")]
  [TestCase("Math.min(size - this._pending, total - offset)", "Math.min(size - this._pending, total + 1 - offset)", "f64")]
  [TestCase("Math.min(size - this._pending, total - offset)", "Math.max(1, total - offset)", "f64")]
  [TestCase("const take = Math.min(size - this._pending, total - offset);", "let take = Math.min(size - this._pending, total - offset); if (offset === 1000) take = 5;", "f64")]
  public void TheBlock_IsFilledByWhatFits(string part, string other, string type)
    => Assert.That(Field(Lowered(Module(part, other), _pieces)), Is.EqualTo(type));

  /// <summary>The absorber whose input grows, which is a list (#4497), with something between what is taken and what is added.</summary>
  private static string Listed(string between) => Source.Replace("const d = new Uint8Array(n); for (let i = 0; i < n; i++) d[i] = i * 7 + k;", "const d = []; for (let i = 0; i < n; i++) d.push((i * 7 + k) & 255);", StringComparison.Ordinal)
    .Replace("this._pending += take;", between + " this._pending += take;", StringComparison.Ordinal)
    .Replace("reset() {", "note(x) { this._seen.push(x); } mapped(x) { this._seen = this._seen.map((y) => y + x); } clear() { this._seen.push(0); this._pending = 0; } reset() {", StringComparison.Ordinal)
    .Replace("this._length = 0;", "this._length = 0; /** @type {number[]} */ this._seen = [];", StringComparison.Ordinal);

  /// <summary>An operation on a list or a map writes no field, a call what the function writes, a function value anything.</summary>
  [TestCase("", "i32")]
  [TestCase("this._seen.push(take);", "i32")]
  [TestCase("this.note(take);", "i32")]
  [TestCase("const m = new Map(); m.set(take, 1); if (m.has(3)) rounds++;", "i32")]
  [TestCase("const o = new Absorber(3, this._take); if (o.state() > take) rounds++;", "f64")]
  [TestCase("const g = (x) => { this._seen.push(x); }; g(take);", "f64")]
  [TestCase("if (take > 1000) throw new Error('take' + this._seen.length);", "i32")]
  [TestCase("this.mapped(take);", "f64")]
  [TestCase("if (offset === 1000) this.clear();", "f64")]
  [TestCase("this._seen.push(take); if (offset === 1000) this._pending = 0;", "f64")]
  [TestCase("const g = (x) => { this._seen.push(x); if (x > 1000) this.clear(); }; g(take);", "f64")]
  public void AnInputThatIsAList_IsCountedWithIntegers(string between, string type) {
    var module = Imported(Listed(between));
    Assert.That(module.Functions.Single(function => function.Name == "Absorber.absorb").Parameters[1].Type.IsList, Is.True);
    var lowered = Lowered(module, _pieces);
    Assert.That(Field(lowered), Is.EqualTo(type));
    if (type == "i32")
      foreach (var name in new[] { "offset", "take", "i" })
        Assert.That(Local(lowered, "Absorber.absorb", name), Is.EqualTo("i32"), name);
  }

  /// <summary>What a statement and an expression may write, where the module they stand in has a function the counts were found without.</summary>
  [Test]
  public void AFunctionNobodyKnows_MayWriteTheCount() {
    var (counted, counts) = CppFillCounts.Run(Imported(Listed("")));
    var count = counted.Types.OfType<IrClassType>().SelectMany(type => type.Fields).Single(field => field.Name == "_pending");
    IrExpr list = new IrCollection(IrCollectionOp.ListCount, IrType.I32, [new IrCollection(IrCollectionOp.ListNew, IrType.List(IrType.I32), [])]);
    IrExpr Called(string name) => Bin(IrBinaryOp.Add, list, new IrCall(name, IrType.I32, []));
    Assert.Multiple(() => {
      Assert.That(counts.MayWrite(list, count), Is.False);
      Assert.That(counts.MayWrite(new IrExprStmt(list), count), Is.False);
      Assert.That(counts.MayWrite(Called("nobody"), count), Is.True);
      Assert.That(counts.MayWrite(new IrExprStmt(Called("Absorber.reset")), count), Is.True);
      Assert.That(counts.MayWrite(Called("Absorber.state"), count), Is.False);
    });
  }

  /// <summary>The comparison that says that something is left, which has to hold where the rest is taken.</summary>
  [TestCase("while (offset < total) {", "while (total > offset) {", "i32")]
  [TestCase("while (offset < total) {", "while (offset < total && offset < 1000) {", "i32")]
  [TestCase("while (offset < total) {", "for (; offset < total;) {", "i32")]
  [TestCase("while (offset < total) {", "while (offset <= total - 1) {", "f64")]
  [TestCase("while (offset < total) {", "while (total >= offset && rounds < 5) {", "i32")]
  [TestCase("while (offset < total) {", "for (; offset < total; rounds++) {", "i32")]
  [TestCase("const total = data.length;", "const total = Math.min(data.length, 5);", "i32")]
  [TestCase("const total = data.length;", "const total = Math.max(data.length, 0.5);", "f64")]
  [TestCase("const total = data.length;", "const total = data.length - 0.5;", "f64")]
  [TestCase("let offset = 0;", "let offset = this._pending - this._pending;", "i32")]
  [TestCase("while (offset < total) {", "while (offset !== total) {", "f64")]
  [TestCase("while (offset < total) {", "while (offset < total || offset < 0) {", "f64")]
  [TestCase("while (offset < total) {", "while (true) { if (!(offset < total)) break;", "f64")]
  [TestCase("while (offset < total) {", "while (offset < total) { if (offset === 999) offset = 2000;", "f64")]
  [TestCase("let offset = 0;", "let offset = 0; const back = () => { offset = offset + 0; }; back();", "f64")]
  [TestCase("let offset = 0;", "let offset = 0.5 - 0.5 * size / size;", "f64")]
  public void TheRest_IsWholeAndNotNegative(string part, string other, string type)
    => Assert.That(Field(Lowered(Module(part, other), _pieces)), Is.EqualTo(type));

  /// <summary>Writes inside of an expression, of the count and of the variable that is what fits.</summary>
  [Test]
  public void AWriteInAnExpression_IsNoneThatIsProven() {
    var module = Module();
    var absorb = module.Functions.Single(function => function.Name == "Absorber.absorb");
    var self = absorb.Parameters[0];
    var field = module.Types.OfType<IrClassType>().Single().Fields.Single(candidate => candidate.Name == "_pending");
    var take = absorb.Locals.Single(local => local.Name == "take");
    var rounds = absorb.Locals.Single(local => local.Name == "rounds");
    var other = L("other", IrType.F64);
    Assert.Multiple(() => {
      Assert.That(Behind(new IrExprStmt(new IrBlockValue(Block(new IrFieldStore(R(self), field, F64(0))), I(1)))), Is.EqualTo("f64"), "the count, wherever it stands");
      Assert.That(Behind(new IrExprStmt(new IrBind(take, F64(5)))), Is.EqualTo("f64"), "what fits");
      Assert.That(Behind(new IrExprStmt(new IrBind(other, F64(5)))), Is.EqualTo("i32"), "another variable");
      Assert.That(With(loop => new IrFor(loop.Condition, loop.Body, Block(new IrAssign(rounds, R(rounds))))), Is.EqualTo("i32"), "the step of a loop");
      Assert.That(With(loop => new IrFor(loop.Condition, loop.Body, Block(new IrFieldStore(R(self), field, F64(0))))), Is.EqualTo("i32"), "an empty block in the step of a loop");
      Assert.That(With(loop => new IrFor(loop.Condition, loop.Body, Block(new IrFieldStore(R(self), field, F64(0.5))))), Is.EqualTo("f64"), "a fraction in the step of a loop");
    });

    // The type of the count with a statement more behind the variable that is what fits.
    string Behind(IrStmt statement) => With(loop => loop with { Body = Block([.. loop.Body.Statements.SelectMany(each => each is IrDeclare declaration && declaration.Local == take ? new[] { each, statement } : [each])]) });

    // And with the loop written otherwise.
    string With(Func<IrWhile, IrStmt> change) {
      var changed = absorb with { Locals = [.. absorb.Locals, other], Body = Block([new IrDeclare(other, F64(0)), .. absorb.Body.Statements.Select(statement => statement is IrWhile loop ? change(loop) : statement)]) };
      return Field(Lowered(module with { Functions = [.. module.Functions.Select(function => ReferenceEquals(function, absorb) ? changed : function)] }, _pieces));
    }
  }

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

  /// <summary>What is computed with a count: the side a choice never takes is not written, where nothing is lost with its test.</summary>
  [TestCase("return this._pending < 0 ? 1 : this._pending;")]
  [TestCase("return this._pending >= 0 ? this._pending : 1;")]
  [TestCase("return this._pending > 3 ? this._pending : 3;")]
  [TestCase("return this._pending - 1 < -1 ? 0.5 : this._pending * 2;")]
  [TestCase("return this._pending < 0.5 ? 1 : this._pending;")]
  [TestCase("return this._pending === 3 ? 1 : this._pending;")]
  [TestCase("return this._pending < 3 && this._length > 2 ? 1 : this._pending;")]
  [TestCase("return this._length < 0 ? 1 : this._length;")]
  [TestCase("return Math.min(this._pending, 3) + Math.max(this._pending, 2);")]
  [TestCase("return Math.floor(this._pending) + 1;")]
  [TestCase("return -this._pending;")]
  [TestCase("const p = this._pending; return p < 0 ? 1 : p + 1;")]
  [TestCase("return (this._pending < 0 ? 1 : this._pending) + 1;")]
  [TestCase("return (this._pending < 0 ? 1 : this._pending) | 0;")]
  [TestCase("return ((this._pending >= 0 ? this._pending - 4 : 0.5) + this._pending) | 0;")]
  [TestCase("return Math.min(this._pending < 0 ? 2 : this._pending, 5) | 0;")]
  public void WhatIsComputedWithACount_GivesWhatItGave(string body)
    => Assert.That(Field(Lowered(Module("return this._pending * 1000 + this._length;", body), _pieces)), Is.EqualTo("i32"));

  /// <summary>The numbers a tree of constants is, and the trees that are none.</summary>
  [Test]
  public void ATreeOfConstants_IsANumber() {
    var global = new IrGlobal("G", IrType.F64, null);
    var constants = new Dictionary<string, double> { ["G"] = 6 };
    double? Of(IrExpr expression) => CppWholeNumbers.Number(expression, constants);
    IrIntrinsic Cut(IrIntrinsicOp op, IrExpr value) => new(op, IrType.F64, [value]);
    Assert.Multiple(() => {
      Assert.That(Of(F64(2.5)), Is.EqualTo(2.5));
      Assert.That(Of(I(-3)), Is.EqualTo(-3));
      Assert.That(Of(I64(3)), Is.Null);
      Assert.That(Of(new IrConvert(IrType.F64, I(4))), Is.EqualTo(4));
      Assert.That(Of(new IrConvert(IrType.F64, I64(4))), Is.Null);
      Assert.That(Of(R(_a)), Is.Null);
      Assert.That(Of(new IrGlobalRef(global)), Is.EqualTo(6));
      Assert.That(CppWholeNumbers.Number(new IrGlobalRef(global), CppWholeNumbers.NoConstants), Is.Null);
      Assert.That(Of(Cut(IrIntrinsicOp.Floor, F64(-2.5))), Is.EqualTo(-3));
      Assert.That(Of(Cut(IrIntrinsicOp.Truncate, F64(-2.5))), Is.EqualTo(-2));
      Assert.That(Of(Cut(IrIntrinsicOp.Floor, R(_a))), Is.Null);
      Assert.That(Of(Cut(IrIntrinsicOp.Truncate, R(_a))), Is.Null);
      foreach (var (op, value) in new[] { (IrBinaryOp.Add, 8.5), (IrBinaryOp.Subtract, 3.5), (IrBinaryOp.Multiply, 15), (IrBinaryOp.Divide, 2.4), (IrBinaryOp.Remainder, 1) })
        Assert.That(Of(Bin(op, F64(6), F64(2.5))), Is.EqualTo(value), op.ToString());
      Assert.That(Of(Minus(R(_a), F64(1))), Is.Null);
      Assert.That(Of(Minus(F64(1), R(_a))), Is.Null);
    });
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

  /// <summary>The element of a loop and what a catch holds are other variables, even where they have the name of one compared.</summary>
  [Test]
  public void AVariableOfTheSameName_EndsAComparison() {
    var error = L("b", IrType.F64);
    Assert.That(error, Is.EqualTo(_b));
    var list = IrType.List(IrType.F64);
    var loop = new IrForEachCollection(new IrCollection(IrCollectionOp.ListNew, list, []), default, _b, null, Block());
    Assert.That(CppWholeNumbers.WrittenOrDeclared([new IrIf(Less(R(_a), R(_b)), Block(loop), null)]), Does.Contain(_b));
    Assert.That(CppWholeNumbers.WrittenOrDeclared([new IrIf(Less(R(_a), R(_b)), Block(), null)]), Is.Empty);
  }

  /// <summary>Random statements over three variables that hold small whole numbers, whose differences and sums are compared.</summary>
  [Test]
  [Category("Slow")]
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
