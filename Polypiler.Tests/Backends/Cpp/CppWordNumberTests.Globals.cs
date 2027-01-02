using System.Linq;
using NUnit.Framework;
using Polypiler.Core.Backends.Cpp;
using Polypiler.Core.IR;
using Polypiler.Core.IR.Interpreter;
using static Polypiler.Tests.Backends.Cpp.CppTestHarness;

namespace Polypiler.Tests.Backends.Cpp;

/// <summary>The numbers of arrays and lists in variables of the module (#4840).</summary>
public sealed partial class CppWordNumberTests {

  private static readonly IrGlobal _table = new("T", IrType.Array(IrType.F64), new IrIntrinsic(IrIntrinsicOp.ArrayOf, IrType.Array(IrType.F64), [F64(12), F64(10), F64(3)]));

  private static IrExpr Entry(IrGlobal table, IrExpr index) => table.Type.IsList ? List(IrCollectionOp.ListGet, IrType.F64, new IrGlobalRef(table), index) : new IrArrayLoad(new IrGlobalRef(table), index);

  /// <summary>Reads two elements as words.</summary>
  private static IrReturn Mixed(IrGlobal table) => new(Xor(Word(Entry(table, Bin(IrBinaryOp.And, R(_n), I(1)))), Word(Entry(table, I(0)))));

  /// <summary>The types of the variables of a module in the end, the module run before and after.</summary>
  private static string Globals(IrModule module) => string.Join(", ", Lowered(module).Globals.Select(global => $"{global.Name}:{global.Type}"));

  private static IrModule Tabled(IrGlobal[] globals, IrStmt[] body, params IrFunction[] others) => Module(body, others) with { Globals = globals };

  [Test]
  public void ATableReadAsWordsOrMadeOfWholeNumbers_HoldsIntegers() => Assert.Multiple(() => {
    Assert.That(Globals(Tabled([_table], [Mixed(_table)])), Is.EqualTo("T:i32[]"));
    var list = new IrGlobal("L", _list, List(IrCollectionOp.ListOf, _list, F64(1), F64(7)));
    Assert.That(Globals(Tabled([list], [Mixed(list)])), Is.EqualTo("L:list<i32>"));
    var fractions = _table with { Initializer = ArrayOf(F64(0.5), F64(-7.5)) };
    Assert.That(Globals(Tabled([fractions], [Mixed(fractions)])), Is.EqualTo("T:u32[]"), "only words are read");
    var made = _table with { Initializer = new IrNewArray(_array, I(3)) };
    Assert.That(Globals(Tabled([made], [Mixed(made)])), Is.EqualTo("T:i32[]"), "zeros");
    // Read as the float it is, or by nobody, it saves nothing.
    Assert.That(Globals(Tabled([fractions], [new IrReturn(new IrConditional(Bin(IrBinaryOp.Less, Entry(fractions, I(0)), R(_y)), I(1), Word(Entry(fractions, I(1)))))])), Is.EqualTo("T:f64[]"));
    Assert.That(Globals(Tabled([_table], [new IrReturn(I(1))])), Is.EqualTo("T:f64[]"));
  });

  [TestCase(2147483647.0, "i32[]")]
  [TestCase(2147483648.0, "u32[]")]
  [TestCase(4294967295.0, "u32[]")]
  [TestCase(4294967296.0, "f64[]")]
  [TestCase(-1.0, "i32[]")]
  [TestCase(-2147483648.0, "i32[]")]
  [TestCase(-2147483649.0, "f64[]")]
  [TestCase(-0.0, "f64[]")]
  [TestCase(0.5, "f64[]")]
  [TestCase(double.NaN, "f64[]")]
  public void TheEndsOfTheTypes_InATable(double value, string expected) {
    var table = _table with { Initializer = ArrayOf(F64(value), F64(3)) };
    var below = new IrIf(Bin(IrBinaryOp.Less, Entry(table, I(0)), R(_y)), Block(new IrReturn(I(1))), null);
    Assert.That(Globals(Tabled([table], [below, Mixed(table)])), Is.EqualTo($"T:{expected}"));
  }

  [Test]
  public void ATableIsOneWithWhatItGoesTo() => Assert.Multiple(() => {
    // Given to a function, and one of two in a variable: each has the type of the others.
    var other = new IrGlobal("V", _array, ArrayOf(F64(5), F64(4), F64(2)));
    var read = Own("read", IrType.I32, [_a, _i], new IrReturn(Xor(Word(At(_a, R(_i))), Word(At(_a, I(0))))));
    var module = Tabled([_table, other], [new IrDeclare(_b, new IrConditional(Bin(IrBinaryOp.Less, R(_n), I(0)), new IrGlobalRef(_table), new IrGlobalRef(other))), new IrReturn(Call("read", IrType.I32, R(_b), I(2)))], read);
    Assert.That(Globals(module), Is.EqualTo("T:i32[], V:i32[]"));
    Assert.That(Shapes(module), Is.EqualTo("read(i32[], i32):i32"));
    // A half in one of them keeps both, where it is compared.
    var half = other with { Initializer = ArrayOf(F64(0.5), F64(4), F64(2)) };
    var compared = read with { Body = Block(new IrReturn(new IrConditional(Bin(IrBinaryOp.Less, At(_a, I(0)), R(_y)), I(1), Word(At(_a, R(_i)))))), Parameters = [_a, _i, _y] };
    Assert.That(Globals(Tabled([_table, half], [new IrDeclare(_b, new IrConditional(Bin(IrBinaryOp.Less, R(_n), I(0)), new IrGlobalRef(_table), new IrGlobalRef(half))), new IrReturn(Call("read", IrType.I32, R(_b), I(2), R(_y)))], compared)), Is.EqualTo("T:f64[], V:f64[]"));
  });

  [Test]
  public void AListAFunctionFillsOrSetsAnew_HoldsIntegers() => Assert.Multiple(() => {
    var list = new IrGlobal("L", _list, List(IrCollectionOp.ListNew, _list));
    var fill = Own("fill", IrType.Void, [], new IrExprStmt(List(IrCollectionOp.ListAdd, IrType.Void, new IrGlobalRef(list), F64(6))), new IrExprStmt(List(IrCollectionOp.ListAdd, IrType.Void, new IrGlobalRef(list), F64(9))));
    Assert.That(Globals(Tabled([list], [new IrExprStmt(Call("fill", IrType.Void)), Mixed(list)], fill)), Is.EqualTo("L:list<i32>"));
    var set = Own("set", IrType.Void, [_x], new IrGlobalAssign(list, List(IrCollectionOp.ListOf, _list, F64(6), R(_x))));
    Assert.That(Globals(Tabled([list], [new IrExprStmt(Call("set", IrType.Void, Float(R(_n)))), Mixed(list)], set)), Is.EqualTo("L:list<i32>"));
  });

  [Test]
  public void AFunctionThatMakesATable_ReturnsIntegers() => Assert.Multiple(() => {
    var twice = Own("twice", _array, [_x], new IrReturn(ArrayOf(R(_x), Float(Bin(IrBinaryOp.Multiply, Word(R(_x)), I(2))))));
    var table = _table with { Initializer = Call("twice", _array, F64(21)) };
    var module = Tabled([table], [Mixed(table)], twice);
    Assert.That(Globals(module), Is.EqualTo("T:i32[]"));
    Assert.That(Shapes(module), Is.EqualTo("twice(i32):i32[]"));
    // Others may call it: the table is made by a copy of it, and is one of integers all the same.
    var shared = Tabled([table], [Mixed(table)], twice with { IsPublic = true });
    Assert.That(Globals(shared), Is.EqualTo("T:i32[]"));
    Assert.That(Shapes(shared), Is.EqualTo("twice(f64):f64[]; twice$words(i32):i32[]"));
    // A table made from another one is one with it only where it holds the same array.
    var next = Own("next", _array, [_a], new IrReturn(ArrayOf(At(_a, I(1)), At(_a, I(0)))));
    var turned = new IrGlobal("V", _array, Call("next", _array, new IrGlobalRef(_table)));
    Assert.That(Globals(Tabled([_table, turned], [Mixed(turned)], next)), Is.EqualTo("T:i32[], V:i32[]"));
  });

  [Test]
  public void ATableSomethingElseSees_Stays() => Assert.Multiple(() => {
    var exported = _table with { IsPublic = true };
    Assert.That(Globals(Tabled([exported], [Mixed(exported)])), Is.EqualTo("T:f64[]"), "exported");

    var holder = new IrClassType("C") { IsSealed = true };
    holder.Define([]);
    holder.Inherit(null, []);
    holder.DefineMembers([], [], [], [_table]);
    Assert.That(Globals(Tabled([_table], [Mixed(_table)]) with { Types = [holder] }), Is.EqualTo("T:f64[]"), "a static field");

    var lambda = IrLambda.Of([], IrType.I32, [], Block(new IrReturn(Word(Entry(_table, I(1))))));
    Assert.That(Globals(Tabled([_table], [new IrDeclare(_i, new IrInvoke(IrType.I32, lambda, [])), new IrReturn(Xor(R(_i), Word(Entry(_table, I(0)))))])), Is.EqualTo("T:f64[]"), "a closure reads it");
    var list = new IrGlobal("L", _list, List(IrCollectionOp.ListOf, _list, F64(1), F64(7)));
    var writer = IrLambda.Of([], IrType.I32, [], Block(new IrGlobalAssign(list, List(IrCollectionOp.ListOf, _list, F64(0.5), F64(7))), new IrReturn(I(2))));
    Assert.That(Globals(Tabled([list], [new IrDeclare(_i, new IrInvoke(IrType.I32, writer, [])), new IrReturn(Xor(R(_i), Word(Entry(list, I(0)))))])), Is.EqualTo("L:list<f64>"), "a closure writes it");

    var inner = IrLambda.Of([], IrType.I32, [], Block(new IrReturn(new IrInvoke(IrType.I32, lambda, []))));
    Assert.That(Globals(Tabled([_table], [new IrDeclare(_i, new IrInvoke(IrType.I32, inner, [])), new IrReturn(Xor(R(_i), Word(Entry(_table, I(0)))))])), Is.EqualTo("T:f64[]"), "a closure in a closure reads it");
    var late = IrLambda.Of([], IrType.I32, [], Block(new IrReturn(new IrBlockValue(Block(new IrGlobalAssign(list, List(IrCollectionOp.ListOf, _list, F64(0.5), F64(7)))), I(2)))));
    Assert.That(Globals(Tabled([list], [new IrDeclare(_i, new IrInvoke(IrType.I32, late, [])), new IrReturn(Xor(R(_i), Word(Entry(list, I(0)))))])), Is.EqualTo("L:list<f64>"), "a block in a closure writes it");

    var place = new IrLocal("p", IrType.F64) { Mode = IrLocalMode.Ref };
    var set = Own("set", IrType.Void, [place], new IrRefStore(place, F64(0.5)));
    Assert.That(Globals(Tabled([_table], [new IrExprStmt(Call("set", IrType.Void, new IrRef(Entry(_table, I(1))))), Mixed(_table)], set)), Is.EqualTo("T:f64[]"), "by reference");
  });

  [Test]
  public void TheFirstValueOfAnotherVariable_GivesIntegersToWhatItCalls() {
    // The variable holds one integer and stays; the array that is made for the call does not.
    var mix = Own("mix", IrType.I32, [_a], new IrReturn(Xor(Word(At(_a, I(0))), Word(At(_a, I(1))))));
    var number = new IrGlobal("N", IrType.I32, Call("mix", IrType.I32, ArrayOf(F64(12), F64(10))));
    var module = Tabled([number], [new IrReturn(new IrGlobalRef(number))], mix);
    Assert.That(Globals(module), Is.EqualTo("N:i32"));
    Assert.That(Shapes(module), Is.EqualTo("mix(i32[]):i32"));
  }

  [Test]
  public void AListWithoutAFirstValue_HoldsIntegers() {
    var list = new IrGlobal("L", _list, null);
    var set = Own("set", IrType.Void, [], new IrGlobalAssign(list, List(IrCollectionOp.ListOf, _list, F64(6), F64(9))));
    Assert.That(Globals(Tabled([list], [new IrExprStmt(Call("set", IrType.Void)), Mixed(list)], set)), Is.EqualTo("L:list<i32>"));
  }

  [Test]
  public void AClosureThatNamesAnotherVariable_LeavesTheTableAlone() {
    var number = new IrGlobal("N", IrType.F64, F64(7));
    var lambda = IrLambda.Of([], IrType.I32, [], Block(new IrReturn(Word(new IrGlobalRef(number)))));
    Assert.That(Globals(Tabled([number, _table], [new IrDeclare(_i, new IrInvoke(IrType.I32, lambda, [])), new IrReturn(Xor(R(_i), Word(Entry(_table, I(0)))))])), Is.EqualTo("N:f64, T:i32[]"));
  }

  /// <summary>Nothing but the variable of the module has a number that is followed.</summary>
  [Test]
  public void AModuleWithoutAnyOtherNumber_IsLookedAt() {
    var get = new IrFunction("get", true, IrType.I32, [_i], [], Block(new IrReturn(Word(Entry(_table, R(_i))))));
    var module = new IrModule("M", [get]) { Globals = [_table] };
    var lowered = CppWordNumbers.Run(module);
    Assert.That(IrVerifier.Verify(lowered), Is.Empty);
    Assert.That(lowered.Globals.Single().Type, Is.EqualTo(IrType.Array(IrType.I32)));
    Assert.That(IrInterpreter.Run(lowered, "get", [IrValue.Of(IrType.I32, 1)]).Value, Is.EqualTo(IrInterpreter.Run(module, "get", [IrValue.Of(IrType.I32, 1)]).Value));
    var plain = new IrModule("M", [get with { Body = Block(new IrReturn(R(_i))) }]);
    Assert.That(CppWordNumbers.Run(plain), Is.SameAs(plain));
  }

  /// <summary>A variable of the module that holds one number, and one of integers, are none of these.</summary>
  [Test]
  public void AnyOtherVariableOfTheModule_Stays() {
    var number = new IrGlobal("N", IrType.F64, F64(7));
    var words = new IrGlobal("W", IrType.Array(IrType.I32), new IrNewArray(IrType.Array(IrType.I32), I(2)));
    var unset = new IrGlobal("U", IrType.F64, null);
    Assert.That(Globals(Tabled([number, words, unset], [new IrReturn(Xor(Word(new IrGlobalRef(number)), Xor(Word(new IrGlobalRef(unset)), new IrArrayLoad(new IrGlobalRef(words), I(0)))))])), Is.EqualTo("N:f64, W:i32[], U:f64"));
  }

}
