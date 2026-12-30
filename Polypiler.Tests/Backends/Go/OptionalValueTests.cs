using System.Linq;
using System.Numerics;
using NUnit.Framework;
using Polypiler.Core.Backends.Go;
using Polypiler.Core.IR;
using static Polypiler.Tests.Backends.Go.GoIr;

namespace Polypiler.Tests.Backends.Go;

/// <summary>
/// Structs (#4209) and integers of any size (#4228) that may be missing in Go, and which reads of an optional value are
/// not tested again (#4229). <c>be-go-optional-values.feature</c> compares what the packages compute with .NET and node.
/// </summary>
[TestFixture]
public sealed class OptionalValueTests {

  private const string Test = "panic(\"missing value\")";

  private static readonly IrStructType _pair = Struct("Pair", new IrField("X", IrType.I32, false), new IrField("D", IrType.F64, false));
  private static readonly IrType _struct = IrType.Struct(_pair);
  private static readonly IrType _number = IrType.Optional(IrType.I32);
  private static readonly IrType _either = IrType.Optional(IrType.I32, IrMissing.Null | IrMissing.Undefined);

  private static IrStructType Struct(string name, params IrField[] fields) {
    var structure = new IrStructType(name);
    structure.Define(fields);
    return structure;
  }

  private static IrExpr None(IrExpr value, IrMissing missing = IrMissing.None) => new IrIsNone(value) { Missing = missing };

  private static IrExpr Not(IrExpr value) => new IrUnary(IrUnaryOp.LogicalNot, value);

  private static IrStmt Return(IrExpr value) => new IrReturn(value);

  private static IrCollection On(IrCollectionOp op, IrType result, params IrExpr[] arguments) => new(op, result, arguments);

  private static IrModule Module(params IrFunction[] functions) => new("M", functions) { Types = [_pair] };

  /// <summary>The package of functions the verifier admits, with the target passes.</summary>
  private static string Package(string? profile, params IrFunction[] functions) {
    var module = Module(functions);
    Assert.That(IrVerifier.Verify(module), Is.Empty);
    return string.Join("\n", Legalized(module, profile).Select(file => file.Content));
  }

  /// <summary>The package of <c>f(p)</c>.</summary>
  private static string Of(IrLocal parameter, IrType result, params IrStmt[] body) => Package(null, Function("f", result, [parameter], body));

  /// <summary>How often the package tests a value that may be missing.</summary>
  private static int Tests(string text) => text.Split(Test).Length - 1;

  [TestCase("go1.18", "&[]Pair{p}[0]")]
  [TestCase("go1.25", "&[]Pair{p}[0]")]
  [TestCase("go1.27", "new(p)")]
  public void SomeOfAVariable_IsAPointerToACopy(string profile, string some) {
    var p = L("p", _struct);
    var text = Package(profile, Function("f", IrType.Optional(_struct), [p], Return(new IrSome(R(p)))));
    Assert.That(text, Does.Contain("func F(p Pair) *Pair {").And.Contain($"return {some}"));
  }

  [TestCase("go1.18")]
  [TestCase("go1.27")]
  public void SomeOfAStructMadeThere_IsItsAddress(string profile) {
    var made = new IrStructNew(_struct, [I(1), F64(2)]);
    Assert.That(Package(profile, Function("f", IrType.Optional(_struct), [], Return(new IrSome(made)))), Does.Contain("return &Pair{X: 1, D: 2.0}"));
  }

  [Test]
  public void TheFieldOfAValue_IsReadThroughThePointer() {
    var p = L("p", IrType.Optional(_struct));
    var field = new IrFieldLoad(new IrUnwrap(R(p)), _pair.Fields[0]);
    var text = Of(p, IrType.I32, new IrIf(None(R(p)), Block(Return(I(0))), null), Return(field));
    Assert.That(text, Does.Contain("if p == nil {\n\t\treturn 0\n\t}\n\treturn p.X\n"));
  }

  [Test]
  public void TheValueOfNone_Panics() {
    var p = L("p", IrType.Optional(_struct));
    Assert.That(Of(p, _struct, Return(new IrUnwrap(R(p)))), Does.Contain($"if p == nil {{\n\t\t{Test}\n\t}}\n\treturn *p\n"));
  }

  [Test]
  public void AnIntegerOfAnySize_IsItself() {
    var (give, big) = (L("give", IrType.Bool), IrType.Optional(IrType.BigInt));
    var value = new IrConditional(R(give), new IrSome(new IrBigConst(BigInteger.One << 70)), new IrNone(big));
    var held = L("held", big);
    var text = Of(give, IrType.BigInt, new IrDeclare(held, value), Return(new IrCoalesce(R(held), new IrBigConst(5))));
    Assert.That(text, Does.Contain("var held *big.Int").And.Contain("held != nil").And.Not.Contain("**big.Int").And.Not.Contain("*held"));
    Assert.That(Of(held, IrType.BigInt, Return(new IrUnwrap(R(held)))), Does.Contain(Test).And.Contain("return held\n"));
  }

  [TestCase(false, "d[k]")]
  [TestCase(true, "d.value(k)")]
  public void AnIntegerOfAnySizeOfAMap_IsNilWhereItIsMissing(bool isFloat, string read) {
    var key = isFloat ? IrType.F64 : IrType.I32;
    var (map, k) = (L("d", IrType.Map(key, IrType.BigInt, MapOrder.Insertion)), L("k", key));
    var text = Package(null, Function("f", IrType.Optional(IrType.BigInt), [map, k], Return(On(IrCollectionOp.MapTryGet, IrType.Optional(IrType.BigInt), R(map), R(k)))));
    Assert.That(text, Does.Contain($"return {read}\n").And.Not.Contain("**big.Int"));
  }

  [Test]
  public void TheLastElementOfAList_IsAPointerOnlyToWhatHasNoNil() {
    string Popped(IrType element) {
      var list = L("l", IrType.List(element));
      return Of(list, IrType.Optional(element), Return(On(IrCollectionOp.ListRemoveLast, IrType.Optional(element), R(list))));
    }

    Assert.That(Popped(IrType.BigInt), Does.Contain("*big.Int {").And.Not.Contain("**big.Int").And.Not.Contain("new("));
    Assert.That(Popped(_struct), Does.Contain("*Pair {").And.Contain("= new("));
  }

  /// <summary>The words a list of integers of any size is held in (#3924) lose the bits of a popped element, which nothing else reads.</summary>
  [Test]
  public void AListAnElementIsPoppedOf_KeepsItsIntegers() {
    var (n, list, popped) = (L("n", IrType.I32), L("l", IrType.List(IrType.BigInt)), L("v", IrType.Optional(IrType.BigInt)));
    var big = new IrBinary(IrBinaryOp.ShiftLeft, new IrConvert(IrType.BigInt, R(n), IrConversion.Wrap), I(70));
    var text = Of(n, IrType.BigInt,
      new IrDeclare(list, On(IrCollectionOp.ListNew, list.Type)),
      new IrExprStmt(On(IrCollectionOp.ListAdd, IrType.Void, R(list), big)),
      new IrDeclare(popped, On(IrCollectionOp.ListRemoveLast, popped.Type, R(list))),
      Return(new IrCoalesce(R(popped), new IrBigConst(5))));
    Assert.That(text, Does.Contain("[]*big.Int{").And.Not.Contain("[]uint64"));
  }

  [Test]
  public void AValueTestedBefore_IsNotTestedAgain() {
    var p = L("p", _number);
    Assert.Multiple(() => {
      Assert.That(Tests(Of(p, IrType.I32, Return(new IrUnwrap(R(p))))), Is.EqualTo(1), "not tested");
      Assert.That(Tests(Of(p, IrType.I32, new IrIf(Not(None(R(p))), Block(Return(new IrUnwrap(R(p)))), null), Return(I(0)))), Is.Zero, "if");
      Assert.That(Tests(Of(p, IrType.Bool, Return(Bin(IrBinaryOp.LogicalAnd, Not(None(R(p))), Bin(IrBinaryOp.Less, new IrUnwrap(R(p)), I(3)))))), Is.Zero, "and");
      Assert.That(Tests(Of(p, IrType.Bool, Return(Bin(IrBinaryOp.LogicalOr, None(R(p)), Bin(IrBinaryOp.Less, new IrUnwrap(R(p)), I(3)))))), Is.Zero, "or");
      Assert.That(Tests(Of(p, IrType.I32, Return(Bin(IrBinaryOp.Add, new IrUnwrap(R(p)), new IrUnwrap(R(p)))))), Is.EqualTo(1), "read twice");
      Assert.That(Tests(Of(p, IrType.I32, new IrAssign(p, new IrSome(I(3))), Return(new IrUnwrap(R(p))))), Is.Zero, "some");
    });
  }

  [Test]
  public void AValueThatMayHaveGone_IsTestedAgain() {
    var p = L("p", _number);
    var keep = new IrIf(None(R(p)), Block(Return(I(0))), null);
    var (item, i) = (L("s", IrType.I32), L("i", IrType.I32));
    Assert.Multiple(() => {
      Assert.That(Tests(Of(p, IrType.I32, keep, new IrAssign(p, new IrNone(_number)), Return(new IrUnwrap(R(p))))), Is.EqualTo(1), "assigned");
      Assert.That(Tests(Of(p, IrType.I32, keep, new IrDeclare(item, I(0)), new IrDeclare(i, I(0)),
        new IrWhile(Bin(IrBinaryOp.Less, R(i), I(3)), Block(new IrAssign(item, Bin(IrBinaryOp.Add, R(item), new IrUnwrap(R(p)))), new IrAssign(p, new IrNone(_number)), new IrAssign(i, Bin(IrBinaryOp.Add, R(i), I(1))))),
        Return(R(item)))), Is.EqualTo(1), "in the next pass of a loop");
    });
  }

  /// <summary>A test for <c>undefined</c> alone says nothing of <c>null</c>; one for both is the test for any.</summary>
  [TestCase(IrMissing.None, 0)]
  [TestCase(IrMissing.Null | IrMissing.Undefined, 0)]
  [TestCase(IrMissing.Undefined, 1)]
  public void ATestForOneMissingValue_ProvesNothing(IrMissing tested, int tests) {
    var p = L("p", _either);
    var function = Function("f", IrType.I32, [p], new IrIf(None(R(p), tested), Block(Return(I(0))), null), Return(new IrUnwrap(R(p))));
    Assert.That(Tests(Emit(Module(function))), Is.EqualTo(tests));
  }

}
