using System.Collections.Generic;
using System.Linq;
using NUnit.Framework;
using Polypiler.Backends.Testing;
using Polypiler.Core.Backends.Go;
using Polypiler.Core.IR;
using static Polypiler.Tests.Backends.Go.GoIr;

namespace Polypiler.Tests.Backends.Go;

/// <summary>
/// Parameters passed by reference (#3186, ADR 0013): pointers, called with the address of the place. The scenarios
/// of <c>be-go-references.feature</c> compare what <see cref="GoReferenceCases"/> computes with .NET and the interpreter.
/// </summary>
[TestFixture]
public sealed class ReferenceTests {

  private static readonly IrType _ints = IrType.Array(IrType.I32);
  private static readonly IrType _strings = IrType.Array(IrType.String);
  private static readonly IrType _list = IrType.List(IrType.I32);
  private static readonly IrLocal _x = By(IrLocalMode.Ref, "x", IrType.I32);
  private static readonly IrLocal _text = By(IrLocalMode.Ref, "text", IrType.String);
  private static readonly IrLocal _i = L("i", IrType.I32);
  private static readonly IrLocal _k = L("k", IrType.I32);
  private static readonly IrLocal _s = L("s", IrType.String);

  private static IrLocal By(IrLocalMode mode, string name, IrType type) => new(name, type) { Mode = mode };

  private static IrRefLoad Read(IrLocal reference) => new(reference);

  private static IrRef To(IrLocal local) => new(R(local));

  private static IrStmt Do(string function, params IrExpr[] arguments) => new IrExprStmt(new IrCall(function, IrType.Void, arguments));

  private static IrExpr Next(params IrExpr[] arguments) => new IrCall("next", IrType.I32, arguments);

  private static IrCollection On(IrCollectionOp op, IrType result, params IrExpr[] arguments) => new(op, result, arguments);

  private static IrFunction F(string name, IrType result, IrLocal[] parameters, params IrStmt[] body) => Function(name, result, parameters, body);

  /// <summary><c>int next(ref int x) { x += 1; return x; }</c></summary>
  private static IrFunction NextFunction { get; } = F("next", IrType.I32, [_x], new IrRefStore(_x, Bin(IrBinaryOp.Add, Read(_x), I(1))), new IrReturn(Read(_x)));

  private static string Store(IrExpr value, params IrFunction[] more) => Emit(new IrModule("M", [F("f", IrType.Void, [_x, _k], new IrRefStore(_x, value)), .. more]));

  private static string Using(params IrStmt[] body) => Emit(new IrModule("M", [NextFunction, F("f", IrType.I32, [_k], body)]));

  private static readonly IrModule _module = GoReferenceCases.Module;

  /// <summary>One function of the cases as it is written, by its name in Go.</summary>
  private static string Written(string function) {
    var text = Emit(_module);
    var start = text.IndexOf($"func {function}(", System.StringComparison.Ordinal);
    return text[start..text.IndexOf("\n}\n", start, System.StringComparison.Ordinal)];
  }

  [Test]
  public void AParameter_IsAPointer() {
    Assert.Multiple(() => {
      Assert.That(Written("bump"), Is.EqualTo("func bump(whole *int32) {\n\t*whole++"));
      Assert.That(Written("skip"), Does.StartWith("func skip(number *float64, k int32) {"));
      Assert.That(Written("look"), Is.EqualTo("func look(seen, whole *int32) int32 {\n\tbump(whole)\n\treturn *seen"));
    });
  }

  [Test]
  public void AWrite_IsAnAssignmentThroughThePointer() {
    Assert.Multiple(() => {
      Assert.That(Store(R(_k)), Does.Contain("\t*x = k\n"));
      Assert.That(Store(Bin(IrBinaryOp.Add, Read(_x), I(1))), Does.Contain("\t*x++\n"));
      Assert.That(Store(Bin(IrBinaryOp.Subtract, Read(_x), I(1))), Does.Contain("\t*x--\n"));
      Assert.That(Store(Bin(IrBinaryOp.Add, Read(_x), R(_k))), Does.Contain("\t*x += k\n"));
      Assert.That(Store(Bin(IrBinaryOp.Subtract, R(_k), Read(_x))), Does.Contain("\t*x = k - *x\n"));
      Assert.That(Store(Bin(IrBinaryOp.ShiftRight, Read(_x), I(3))), Does.Contain("*x >>= 3"));
      Assert.That(Store(new IrConditional(Bin(IrBinaryOp.Greater, R(_k), I(0)), I(1), I(2))), Does.Contain("\tif k > 0 {\n\t\t*x = 1\n\t} else {\n\t\t*x = 2\n\t}\n"));
    });
  }

  /// <summary><c>x = x</c> is nothing, which go vet would report; the call beside it that writes is no compound assignment.</summary>
  [Test]
  public void AWriteOfItself_IsNotWritten() {
    Assert.That(Store(Read(_x)), Does.Not.Contain("*x =").And.Not.Contain("*x++"));
    var called = Store(Bin(IrBinaryOp.Add, Read(_x), Next(new IrRef(Read(_x)))), NextFunction);
    Assert.That(called, Does.Contain("t := *x\n\t*x = t + Next(x)"));
  }

  [Test]
  public void AReadForNothing_IsNotWritten()
    => Assert.That(Emit(new IrModule("M", [F("f", IrType.Void, [_x], new IrExprStmt(Read(_x)))])), Does.Contain("func F(x *int32) {\n}"));

  [Test]
  public void AnArgument_IsTheAddressOfItsPlace() {
    var a = L("a", _ints);
    var made = new IrDeclare(a, new IrNewArray(_ints, I(3)));
    var global = new IrGlobal("count", IrType.I32, null);
    var stored = Emit(new IrModule("M", [NextFunction, F("f", IrType.I32, [], new IrReturn(Next(new IrRef(new IrGlobalRef(global)))))]) { Globals = [global] });
    Assert.Multiple(() => {
      Assert.That(Using(new IrDeclare(_i, R(_k)), new IrReturn(Next(To(_i)))), Does.Contain("return Next(&i)"));
      Assert.That(Using(made, new IrReturn(Next(new IrRef(new IrArrayLoad(R(a), R(_k)))))), Does.Contain("return Next(&a[k])"));
      Assert.That(stored, Does.Contain("return Next(&count)"));
      Assert.That(Written("move"), Does.Contain("moved.X = moved.X + k").And.Contain("bump(&moved.Y)"));
      Assert.That(Written("Struct"), Does.Contain("move(&p, k)").And.Contain("bump(&p.X)").And.Contain("other := p"));
      Assert.That(Written("Structs"), Does.Contain("move(&ps[k], 7)").And.Contain("bump(&ps[1].X)"));
    });
  }

  /// <summary>A value passed <c>in</c> is a variable of the call's own, also where the place it was read from is passed beside it.</summary>
  [Test]
  public void AValuePassedIn_HasAVariableOfItsOwn() {
    Assert.That(Written("Copied"), Does.Contain("var t int32 = i\n").And.Contain("look(&t, &i)").And.Contain("look(&i, &i)"));
    var seen = By(IrLocalMode.In, "seen", IrType.I32);
    var text = Emit(new IrModule("M", [F("peek", IrType.I32, [seen], new IrReturn(Read(seen))), F("f", IrType.I32, [_k], new IrReturn(new IrCall("peek", IrType.I32, [I(5)])))]));
    Assert.That(text, Does.Contain("var t int32 = 5\n\treturn Peek(&t)"));
  }

  /// <summary>Go leaves open whether a variable is read before or after a call of the same expression.</summary>
  [Test]
  public void AVariableReadBesideACallThatWritesIt_IsReadFirst() {
    var declared = new IrDeclare(_i, R(_k));
    Assert.Multiple(() => {
      Assert.That(Using(declared, new IrReturn(Bin(IrBinaryOp.Add, R(_i), Next(To(_i))))), Does.Contain("t := i\n\treturn t + Next(&i)"));
      Assert.That(Using(declared, new IrReturn(Bin(IrBinaryOp.Add, Next(To(_i)), R(_i)))), Does.Contain("t := Next(&i)\n\treturn t + i"));
      Assert.That(Using(declared, new IrReturn(Bin(IrBinaryOp.Add, R(_k), Next(To(_i))))), Does.Contain("return k + Next(&i)"));
      Assert.That(Using(declared, new IrReturn(Bin(IrBinaryOp.Add, Next(To(_i)), Next(To(_i))))), Does.Contain("return Next(&i) + Next(&i)"));
    });
  }

  /// <summary>A string that may be <c>null</c> is a pointer itself, on both sides of the call; a string that never is stays one.</summary>
  [Test]
  public void AStringThatMayBeNull_IsAPointerToAPointer() {
    Assert.Multiple(() => {
      Assert.That(Written("clear_"), Does.StartWith("func clear_(text **string, k int32) {").And.Contain("*text = nil").And.Contain("*text = &[]string{\"text\"}[0]"));
      Assert.That(Written("Null"), Does.Contain("s := &[]string{\"ab\"}[0]").And.Contain("clear_(&s, k)"));
      Assert.That(Written("hollow"), Does.StartWith("func hollow(texts *[]*string, k int32) {").And.Contain("clear_(&(*texts)[k], 1)"));
      Assert.That(Written("Element"), Does.Contain("a := []*string{").And.Contain("clear_(&a[1], k)"));
      Assert.That(Written("Replaced"), Does.Contain("a := []*string{").And.Contain("hollow(&a, k)"));
    });
    var plain = Emit(new IrModule("M", [F("set", IrType.Void, [_text], new IrRefStore(_text, new IrStrConst("b"))), F("f", IrType.String, [], new IrDeclare(_s, new IrStrConst("a")), Do("set", To(_s)), new IrReturn(R(_s)))]));
    Assert.That(plain, Does.Contain("func Set(text *string) {\n\t*text = \"b\"").And.Contain("Set(&s)"));
  }

  /// <summary>What a pass proved of a variable a call no longer knows: null, an index in range, a whole number, a list of its own.</summary>
  [Test]
  public void APassedVariable_IsUnknownToThePasses() {
    Assert.Multiple(() => {
      Assert.That(Written("Exact"), Does.Contain("return ints[plyFloatToInt32Sat(x)]"));
      Assert.That(Written("Float"), Does.Contain("var x float64").And.Contain("skip(&x, k)"));
      Assert.That(Written("Lists"), Does.Contain("if i == int32(len(*l))").And.Contain("empty(&l, k)"));
    });
    var maybe = L("m", IrType.String);
    var proven = F("f", IrType.I32, [maybe], new IrIf(new IrIsNull(R(maybe)), Block(new IrReturn(I(-1))), null), Do("clear", To(maybe)), new IrReturn(new IrIntrinsic(IrIntrinsicOp.StrLength, IrType.I32, [R(maybe)])));
    var text = Emit(new IrModule("M", [F("clear", IrType.Void, [_text], new IrRefStore(_text, new IrNull(IrType.String))), proven]));
    Assert.That(text, Does.Contain("Clear(&m2)\n\treturn plyUTF16Len(*m2)"));
  }

  /// <summary>What a write through a reference may change, here a global tested in front of the loop, is not known behind it.</summary>
  [Test]
  public void AWriteThroughAReference_ForgetsWhatOthersMayRead() {
    var global = new IrGlobal("name", IrType.String, new IrNull(IrType.String));
    var name = new IrGlobalRef(global);
    var size = new IrIntrinsic(IrIntrinsicOp.StrLength, IrType.I32, [name]);
    string Of(params IrStmt[] body) => Emit(new IrModule("M", [F("f", IrType.I32, [_text, _k], [new IrIf(new IrIsNull(name), Block(new IrReturn(I(-1))), null), .. body]), F("g", IrType.Void, [], new IrExprStmt(new IrCall("f", IrType.I32, [new IrRef(name), I(1)])))]) { Globals = [global] });
    Assert.That(Of(new IrReturn(size)), Does.Contain("plyUTF16Len(*name)"));
    var written = Of(new IrRefStore(_text, new IrNull(IrType.String)), new IrReturn(size));
    var looped = Of(new IrWhile(Bin(IrBinaryOp.Greater, R(_k), I(0)), Block(new IrAssign(_k, size), new IrRefStore(_text, new IrNull(IrType.String)))), new IrReturn(I(0)));
    Assert.Multiple(() => {
      Assert.That(written, Does.Contain("*text = nil\n\treturn plyUTF16Len(*name)"));
      Assert.That(looped, Does.Contain("k = plyUTF16Len(*name)\n\t\t*text = nil"));
    });
  }

  /// <summary>The statements inside an expression pass a variable an operand in front of them reads.</summary>
  [Test]
  public void AVariablePassedInsideAnExpression_IsReadFirst() {
    var inner = L("n", IrType.I32);
    var block = new IrBlockValue(Block(new IrDeclare(inner, Next(To(_i)))), R(inner));
    var function = new IrFunction("f", true, IrType.I32, [_k], [_i, inner], Block(new IrDeclare(_i, R(_k)), new IrReturn(Bin(IrBinaryOp.Add, R(_i), block))));
    Assert.That(Emit(new IrModule("M", [NextFunction, function])), Does.Contain("t := i\n\tn := Next(&i)\n\treturn t + n"));
  }

  /// <summary><c>i = i + next(ref i)</c> adds to what <c>i</c> was before the call, which <c>i += next(&amp;i)</c> leaves open.</summary>
  [Test]
  public void AnAssignmentWithACallThatWritesTheVariable_IsNotCompound() {
    var inner = L("n", IrType.I32);
    string Of(IrExpr added) => Emit(new IrModule("M", [NextFunction, new IrFunction("f", true, IrType.I32, [_k], [_i, inner], Block(new IrDeclare(_i, R(_k)), new IrAssign(_i, Bin(IrBinaryOp.Add, R(_i), added)), new IrReturn(R(_i))))]));
    Assert.Multiple(() => {
      Assert.That(Of(Next(To(_i))), Does.Contain("t := i\n\ti = t + Next(&i)"));
      Assert.That(Of(new IrBlockValue(Block(new IrDeclare(inner, Next(To(_i)))), R(inner))), Does.Contain("t := i\n\tn := Next(&i)\n\ti = t + n"));
      Assert.That(Of(R(_k)), Does.Contain("i += k"));
    });
  }

  /// <summary>The parts of a split are strings Go makes: a function that writes <c>null</c> cannot take one of them.</summary>
  [Test]
  public void AnElementThatCannotBeNull_IsRefusedWhereTheFunctionWritesNull() {
    var a = L("a", _strings);
    var split = new IrIntrinsic(IrIntrinsicOp.StrSplit, _strings, [R(_s), new IrStrConst(","), I(-1)]);
    var module = new IrModule("M", [F("clear", IrType.Void, [_text], new IrRefStore(_text, new IrNull(IrType.String))), F("f", _strings, [_s], new IrDeclare(a, split), Do("clear", new IrRef(new IrArrayLoad(R(a), I(0)))), new IrReturn(R(a)))]);
    Assert.That(Problems(module), Has.Some.Contains("a reference to a string that may be null where Go holds a string"));
  }

  /// <summary>A reference local is its place, the parts of it read where it is bound.</summary>
  [Test]
  public void AReferenceLocal_IsItsPlace()
    => Assert.That(Written("Local"), Does.Contain("_ = array[index]").And.Contain("bump(&array[index])").And.Contain("array[index] += 10").And.Not.Contain("*at"));

  private static IEnumerable<TestCaseData> ListPlaces() {
    var point = new IrStructType("Point");
    point.Define([new IrField("X", IrType.I32, false)]);
    var (ints, points) = (L("l", _list), L("p", IrType.List(IrType.Struct(point))));
    yield return new TestCaseData(ints, On(IrCollectionOp.ListGet, IrType.I32, R(ints), I(0)), point).SetName("AnElement");
    yield return new TestCaseData(points, new IrFieldLoad(On(IrCollectionOp.ListGet, IrType.Struct(point), R(points), I(0)), point.Fields[0]), point).SetName("AFieldOfAnElement");
  }

  /// <summary>A longer list leaves the slice a pointer names behind.</summary>
  [TestCaseSource(nameof(ListPlaces))]
  public void AReferenceIntoAList_IsRefused(IrLocal list, IrExpr place, IrStructType point) {
    var module = new IrModule("M", [NextFunction, F("f", IrType.I32, [list], new IrReturn(Next(new IrRef(place))))]) { Types = [point] };
    var problem = GoEmitter.Check(module, GoProfile.Default).Single();
    Assert.That($"{problem.Code}: {problem.Message} ({problem.Cause})", Is.EqualTo($"{GoEmitter.Inexpressible}: 'reference to an element of a list' cannot be expressed in Go profile '{GoProfile.Default.Name}' (function f)"));
  }

  /// <summary>The boundary of the refusal: a field of an object in a list is a place of the object, which the list only holds.</summary>
  [Test]
  public void AFieldOfAnObjectInAList_IsNoElement() {
    var shape = new IrClassType("Box");
    var field = new IrField("V", IrType.I32, false);
    shape.Define([field]);
    shape.DefineMembers([], [], [], []);
    var list = L("l", IrType.List(IrType.Object(shape)));
    var module = new IrModule("M", [NextFunction, F("f", IrType.I32, [list], new IrReturn(Next(new IrRef(new IrFieldLoad(On(IrCollectionOp.ListGet, IrType.Object(shape), R(list), I(0)), field)))))]) { Types = [shape] };
    Assert.That(Problems(module), Is.Empty);
    Assert.That(Emit(module), Does.Contain("Next(&(*l)[0].V)"));
  }

  [Test]
  public void TheCases_AreValid() {
    Assert.That(IrVerifier.Verify(_module), Is.Empty);
    Assert.That(Problems(_module), Is.Empty);
    Assert.That(GoReferenceCases.HoledCalls.Select(entry => entry.Call.Method).Intersect(GoReferenceCases.ModuleCalls.Select(call => call.Method)), Is.Empty);
  }

}
