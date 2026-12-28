using System;
using System.Collections.Generic;
using System.Linq;
using System.Text;
using NUnit.Framework;
using Polypiler.Core.Backends.Jvm;
using Polypiler.Core.IR;
using static Polypiler.Tests.Backends.Jvm.JvmTestRunner;

namespace Polypiler.Tests.Backends.Jvm;

/// <summary>
/// Lists of numbers that keep the array they are made of (#3699): one nothing else names. Whether an array is copied is read
/// from the class; what the lists hold is run by java and compared with the interpreter, whose lists always copy.
/// </summary>
[TestFixture]
public sealed class JvmOwnArrayTests {

  private static readonly IrType _array = IrType.Array(IrType.I32);
  private static readonly IrType _list = IrType.List(IrType.I32);
  private static readonly IrType _span = IrType.Span(IrType.I32);
  private static readonly IrLocal _p = L("p", _array);
  private static readonly IrLocal _r = L("r", _array);
  private static readonly IrLocal _l = L("l", _list);
  private static readonly IrGlobal _global = new("Kept", _array, Of(1, 2));

  private static IrIntrinsic Of(params int[] values) => new(IrIntrinsicOp.ArrayOf, _array, [.. values.Select(I)]);

  private static IrIntrinsic Intrinsic(IrIntrinsicOp op, IrType type, params IrExpr[] arguments) => new(op, type, arguments);

  private static IrCollection List(IrExpr array) => new(IrCollectionOp.ListFromArray, _list, [array]);

  private static IrExpr View(IrExpr array) => Intrinsic(IrIntrinsicOp.ViewOf, _span, array);

  private static IrCall Make(string name = "Make", params IrExpr[] arguments) => new(name, _array, arguments);

  private static IrStmt Set(IrLocal array, int index, IrExpr value) => new IrStore(R(array), I(index), value);

  private static IrFunction Array(string name, params IrStmt[] body) => Function(name, _array, [], body);

  private static IrModule Module(params IrFunction[] functions) => new("Lists", functions) { Globals = [_global] };

  /// <summary>A module whose <c>Run</c> makes a list of an array, beside the functions that it calls.</summary>
  private static IrModule From(IrExpr array, params IrFunction[] others)
    => Module([Function("Run", _list, [_p], new IrDeclare(_l, List(array)), new IrReturn(R(_l))), .. others]);

  private static bool Copies(IrModule module) {
    Assert.That(JvmEmitter.Check(module), Is.Empty);
    return JvmEmitter.Emit(module, null, new() { PackageFormat = JvmPackageFormat.Class }).Single(file => file.Path == "Lists.class").GetBytes() is var bytes
      && Encoding.Latin1.GetString(bytes).Contains("copyOf", StringComparison.Ordinal);
  }

  private static IEnumerable<TestCaseData> OwnArrays() {
    static TestCaseData Case(string name, IrModule module) => new TestCaseData(module).SetArgDisplayNames(name);
    yield return Case("literal", From(Of(1, 2)));
    yield return Case("empty literal", From(Of()));
    yield return Case("new", From(new IrNewArray(_array, I(3))));
    yield return Case("copy of a view", From(Intrinsic(IrIntrinsicOp.ViewToArray, _array, View(R(_p)))));
    yield return Case("copy of a list", From(new IrCollection(IrCollectionOp.ListCopyToArray, _array, [new IrCollection(IrCollectionOp.ListNew, _list, [])])));
    yield return Case("choice", From(new IrConditional(Bin(IrBinaryOp.Less, new IrArrayLength(R(_p)), I(1)), Of(1), Of(2))));
    yield return Case("function", From(Make(), Array("Make", new IrReturn(Of(1, 2)))));
    yield return Case("function of a function", From(Make(), Array("Make", new IrReturn(Make("Inner"))), Array("Inner", new IrReturn(Of(1, 2)))));
    yield return Case("function with a filled local", From(Make(), Array("Make",
      new IrDeclare(_r, new IrNewArray(_array, I(4))),
      new IrExprStmt(Intrinsic(IrIntrinsicOp.ArrayFill, IrType.Void, R(_r), I(3))),
      new IrExprStmt(Intrinsic(IrIntrinsicOp.ViewCopy, IrType.Void, View(Of(5)), Intrinsic(IrIntrinsicOp.Slice, _span, View(R(_r)), I(1)))),
      Set(_r, 0, Bin(IrBinaryOp.Add, new IrArrayLoad(R(_r), I(1)), new IrArrayLength(R(_r)))),
      new IrIf(Bin(IrBinaryOp.Equal, new IrArrayLoad(R(_r), I(0)), I(0)), Block(new IrAssign(_r, Of(9))), null),
      new IrReturn(new IrConditional(Bin(IrBinaryOp.Less, new IrArrayLoad(R(_r), I(0)), I(100)), R(_r), Of(1))))));
    yield return Case("returned list of a local", Module(Function("Run", _list, [_p], new IrDeclare(_r, Of(1, 2)), Set(_r, 1, new IrArrayLength(R(_p))), new IrReturn(List(R(_r))))));
  }

  [TestCaseSource(nameof(OwnArrays))]
  public void ArrayNothingElseNames_IsKept(IrModule module) => Assert.That(Copies(module), Is.False);

  private static IEnumerable<TestCaseData> SharedArrays() {
    static TestCaseData Case(string name, IrModule module) => new TestCaseData(module).SetArgDisplayNames(name);
    static IrModule Made(params IrStmt[] body) => From(Make("Make", R(_p)), Function("Make", _array, [_p], body));
    var declare = new IrDeclare(_r, Of(1, 2));
    var arrays = L("arrays", IrType.List(_array));
    var function = L("f", IrType.Function(IrType.I32));
    var element = L("e", _array);
    var rows = L("rows", IrType.Array(_array));
    var q = L("q", _array);
    yield return Case("parameter", From(R(_p)));
    yield return Case("global", From(new IrGlobalRef(_global)));
    yield return Case("choice with a parameter", From(new IrConditional(Bin(IrBinaryOp.Less, new IrArrayLength(R(_p)), I(1)), Of(1), R(_p))));
    yield return Case("choice with a parameter first", From(new IrConditional(Bin(IrBinaryOp.Less, new IrArrayLength(R(_p)), I(1)), R(_p), Of(1))));
    yield return Case("function that returns its parameter", Made(new IrReturn(R(_p))));
    yield return Case("function that returns a global", Made(new IrReturn(new IrGlobalRef(_global))));
    yield return Case("function that returns its parameter once", Made(new IrIf(Bin(IrBinaryOp.Less, new IrArrayLength(R(_p)), I(1)), Block(new IrReturn(R(_p))), null), new IrReturn(Of(1))));
    yield return Case("function that calls itself", Made(new IrReturn(Make("Make", R(_p)))));
    yield return Case("local that was the parameter", Made(declare, new IrIf(Bin(IrBinaryOp.Less, new IrArrayLength(R(_p)), I(1)), Block(new IrAssign(_r, R(_p))), null), new IrReturn(R(_r))));
    yield return Case("local with a second name", Made(declare, new IrDeclare(q, R(_r)), new IrReturn(R(_r))));
    yield return Case("local in a list", Made(declare, new IrDeclare(arrays, new IrCollection(IrCollectionOp.ListOf, arrays.Type, [R(_r)])), new IrReturn(R(_r))));
    yield return Case("local bound in an expression", Made(declare, new IrExprStmt(new IrArrayLength(new IrBind(_r, R(_p)))), new IrReturn(R(_r))));
    yield return Case("local a closure captures", Made(declare, new IrDeclare(function, new IrLambda(function.Type, [_r], [], [], Block(new IrReturn(new IrArrayLength(R(_r)))))), new IrReturn(R(_r))));
    yield return Case("local in an array", Made(declare, new IrDeclare(rows, new IrNewArray(rows.Type, I(1))), new IrStore(R(rows), I(0), R(_r)), new IrReturn(R(_r))));
    yield return Case("variable of a loop", Made(
      new IrDeclare(arrays, new IrCollection(IrCollectionOp.ListOf, arrays.Type, [R(_p)])),
      new IrForEachCollection(R(arrays), EnumerationMode.Live, element, null, Block(new IrIf(Bin(IrBinaryOp.Less, new IrArrayLength(R(_p)), I(1)), Block(new IrAssign(element, Of(1))), null), new IrReturn(R(element)))),
      new IrReturn(Of(1))));
    yield return Case("variable of a loop over a sequence", Made(
      new IrDeclare(rows, new IrNewArray(rows.Type, I(1))),
      new IrForEachSequence(element, new IrArraySequence(R(rows)), Block(new IrIf(Bin(IrBinaryOp.Less, new IrArrayLength(R(_p)), I(1)), Block(new IrAssign(element, Of(1))), null), new IrReturn(R(element)))),
      new IrReturn(Of(1))));
    yield return Case("list used before it is returned", Module(Function("Run", _list, [_p], declare, new IrDeclare(_l, List(R(_r))), Set(_r, 0, I(5)), new IrReturn(R(_l)))));
    yield return Case("returned list of the parameter", Module(Function("Run", _list, [_p], new IrReturn(List(R(_p))))));
  }

  [TestCaseSource(nameof(SharedArrays))]
  public void ArrayWithAnotherName_IsCopied(IrModule module) => Assert.That(Copies(module), Is.True);

  /// <summary>One node in two functions, whose locals of one name differ: a copy in both.</summary>
  [Test]
  public void NodeOfTwoFunctions_IsCopied() {
    var made = List(R(_r));
    IrFunction Of(string name, IrExpr first) => Function(name, _list, [_p], new IrDeclare(_r, first), new IrReturn(made));
    Assert.That(Copies(Module(Of("Run", JvmOwnArrayTests.Of(1)))), Is.False);
    Assert.That(Copies(Module(Of("Run", JvmOwnArrayTests.Of(1)), Of("Second", R(_p)))), Is.True);
  }

  /// <summary>A <c>finally</c> runs after the list is made: it may write the array.</summary>
  [Test]
  public void ListBeforeAFinally_KeepsItsNumbers() {
    var module = Module(
      Function("Late", _list, [_p], new IrDeclare(_r, Of(1, 2)), new IrTry(Block(new IrReturn(List(R(_r)))), [], Block(Set(_r, 0, I(9))))),
      Function("Run", IrType.I32, [_p], new IrReturn(At(new IrCall("Late", _list, [R(_p)]), 0))));
    Assert.That(Copies(module), Is.True);
    Assert.That(Java(module), Is.EqualTo(Interpreted(module)).And.EqualTo("1"));
  }

  /// <summary>Lists that keep their array grow, are written and are made twice as those that copy.</summary>
  [Test]
  public void KeptArray_HoldsWhatACopyDoes() {
    var (first, second, i, sum) = (L("first", _list), L("second", _list), L("i", IrType.I32), L("sum", IrType.I32));
    IrStmt Do(IrCollectionOp op, params IrExpr[] arguments) => new IrExprStmt(new IrCollection(op, IrType.Void, arguments));
    IrStmt Add(IrExpr value) => new IrAssign(sum, Bin(IrBinaryOp.Add, Bin(IrBinaryOp.Multiply, R(sum), I(31)), value));
    var module = Module(
      Array("Make", new IrDeclare(_r, new IrNewArray(_array, I(2))), Set(_r, 1, I(4)), new IrReturn(R(_r))),
      Function("Run", IrType.I32, [_p],
        new IrDeclare(sum, I(0)),
        new IrDeclare(first, List(Make())),
        new IrDeclare(second, List(Make())),
        Do(IrCollectionOp.ListSet, R(first), I(1), I(6)),
        new IrDeclare(_l, List(Of())),
        new IrDeclare(i, I(0)),
        new IrWhile(Bin(IrBinaryOp.Less, R(i), I(9)), Block(Do(IrCollectionOp.ListAdd, R(_l), R(i)), Do(IrCollectionOp.ListAdd, R(second), R(i)), new IrAssign(i, Bin(IrBinaryOp.Add, R(i), I(1))))),
        Add(At(R(first), 1)), Add(At(R(second), 1)), Add(At(R(second), 10)), Add(At(R(_l), 8)), Add(new IrCollection(IrCollectionOp.ListCount, IrType.I32, [R(first)])),
        new IrReturn(R(sum))));
    Assert.That(Copies(module), Is.False);
    Assert.That(Java(module), Is.EqualTo(Interpreted(module)));
  }

  private static IrCollection At(IrExpr list, int index) => new(IrCollectionOp.ListGet, IrType.I32, [list, I(index)]);

  private static string Interpreted(IrModule module) => IrInterpreter.Call(module, "Run", [new int[] { 1, 2 }])!.ToString()!;

  private static string Java(IrModule module)
    => RunHarness(JvmEmitter.Emit(module), "public class Harness { public static void main(String[] args) { System.out.println(Lists.Run(new int[] { 1, 2 })); } }").Trim();

}
