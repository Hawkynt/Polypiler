using System.Linq;
using NUnit.Framework;
using Polypiler.Backends.Testing;
using Polypiler.Core.Backends.Go;
using Polypiler.Core.Frontends.JavaScript;
using Polypiler.Core.IR;
using Polypiler.Prototype.Testing;

namespace Polypiler.Tests.Backends.Go;

/// <summary>
/// Arrays of strings with <c>null</c> in them (#3123): <c>[]*string</c> where the module stores or tests
/// <c>null</c> in an array that may be the same one, <c>[]string</c> everywhere else.
/// <c>be-go-null.feature</c> compares what the packages compute with node.
/// </summary>
[TestFixture]
public sealed class NullElementTests {

  private static readonly IrType _strings = IrType.Array(IrType.String);
  private static readonly IrLocal _array = new("a", _strings);
  private static readonly IrLocal _other = new("b", _strings);
  private static readonly IrLocal _index = new("i", IrType.I32);
  private static readonly IrLocal _next = new("j", IrType.I32);
  private static readonly IrLocal _text = new("s", IrType.String);

  private static IrExpr R(IrLocal local) => new IrLocalRef(local);

  private static IrExpr N(int value) => new IrConst(IrType.I32, value);

  private static IrExpr Text(string value) => new IrStrConst(value);

  private static readonly IrExpr _null = new IrNull(IrType.String);

  private static IrExpr At(IrExpr array, IrExpr index) => new IrArrayLoad(array, index);

  private static IrExpr Element => At(R(_array), R(_index));

  private static IrExpr IsNull(IrExpr value) => new IrIsNull(value);

  private static IrStmt Return(IrExpr value) => new IrReturn(value);

  private static IrStmt Clear(IrExpr array) => new IrStore(array, N(0), _null);

  private static IrExpr Op(IrIntrinsicOp op, IrType type, params IrExpr[] arguments) => new IrIntrinsic(op, type, arguments);

  private static IrExpr Made(params IrExpr[] elements) => Op(IrIntrinsicOp.ArrayOf, _strings, elements);

  private static IrFunction F(string name, IrType result, IrLocal[] parameters, params IrStmt[] body) => GoIr.Function(name, result, parameters, body);

  private static IrModule Module(params IrFunction[] functions) => new("M", functions);

  private static string Emit(params IrFunction[] functions) => GoIr.Emit(Module(functions));

  private static string JavaScript(string source) {
    var imported = JavaScriptFrontend.Import("m.js", source);
    Assert.That(imported.Module, Is.Not.Null, string.Join("; ", imported.Diagnostics));
    var translated = GoFixtures.Translate(imported.Module!);
    Assert.That(translated.Problems, Is.Empty);
    return string.Join("\n", translated.Files!.Select(file => file.Content));
  }

  [TestCase("go1.18"), TestCase("go1.27")]
  public void TheTable_IsWrittenForEveryProfile(string profile) {
    var translated = GoFixtures.Translate(JavaScriptFrontend.Import("elements.js", GoNullCases.Elements).Module!, GoProfile.Parse(profile));
    Assert.That(translated.Problems, Is.Empty);
    var text = string.Join("\n", translated.Files!.Select(file => file.Content));
    Assert.That(text, Does.Contain("[]*string").And.Contain("[]string").And.Contain("plyEmptyTexts("));
    // Behind the test of the free place the key is compared as it is, and a slot is looked for with a string.
    Assert.That(text, Does.Not.Contain("plyEqualText(t.").And.Contain("Slot(key string, seed "));
  }

  [Test]
  public void AnElementTestedOrGivenNull_IsAPointer() {
    Assert.That(Emit(F("f", IrType.Bool, [_array], Return(IsNull(At(R(_array), N(0)))))), Does.Contain("func F(a []*string) bool {\n\treturn a[0] == nil\n}"));
    Assert.That(Emit(F("f", IrType.Void, [_array], Clear(R(_array)))), Does.Contain("func F(a []*string) {\n\ta[0] = nil\n}"));
    Assert.That(Emit(F("f", _strings, [], Return(Made(Text("x"), _null)))), Does.Contain("func F() []*string {\n\treturn []*string{&[]string{\"x\"}[0], nil}\n}"));
    Assert.That(Emit(F("f", IrType.Bool, [_array], Return(new IrReferenceEquals(_null, At(R(_array), N(0)))))), Does.Contain("return a[0] == nil"));
  }

  [Test]
  public void AnArrayWithoutNull_StaysOne() {
    var text = Emit(F("clear", IrType.Void, [_array], Clear(R(_array))), F("first", IrType.String, [_array], Return(At(R(_array), N(0)))), F("made", _strings, [], Return(Made(Text("x")))));
    Assert.That(text, Does.Contain("func Clear(a []*string) {").And.Contain("func First(a []string) string {\n\treturn a[0]").And.Contain("func Made() []string {\n\treturn []string{\"x\"}"));
  }

  [Test]
  public void ArraysThatMayBeOne_ShareTheirElements() {
    var kept = new IrGlobal("kept", _strings, Made(Text("k")));
    var text = GoIr.Emit(new IrModule("M", [
      F("clear", IrType.Void, [_array], Clear(R(_array))),
      F("make", _strings, [], new IrDeclare(_other, Made(Text("x"))), new IrDeclare(_array, Made(Text("y"))), new IrAssign(_other, new IrBind(_array, Made(Text("z")))), new IrIf(new IrBinary(IrBinaryOp.Equal, new IrArrayLength(R(_other)), N(1)), GoIr.Block(Return(new IrBlockValue(GoIr.Block(), new IrGlobalRef(kept)))), null), Return(R(_other))),
      F("f", IrType.String, [], new IrDeclare(_array, new IrCall("make", _strings, [])), new IrExprStmt(new IrCall("clear", IrType.Void, [R(_array)])), Return(At(R(_array), N(0))))
    ]) { Globals = [kept] });
    Assert.That(text, Does.Not.Contain("= []string{").And.Not.Contain("= &[]string{\"x\"}\n").And.Not.Contain(" []string {"));
    Assert.That(text, Does.Contain("var kept []*string = []*string{").And.Contain("func Make() []*string {").And.Contain("func F() *string {").And.Contain("return a[0]"));
  }

  [Test]
  public void AFieldAndAMethod_CarryTheElements() {
    var text = JavaScript("""
      class Names {
        constructor(n) { /** @type {string[]} */ this.list = ['a', 'b']; if (n > 1) this.list[0] = null; }
        /** @returns {string[]} */ all() { return this.list; }
      }
      export function f(n) { const l = new Names(n | 0).all(); return l[0] === null ? 'none' : l[0]; }
      """);
    Assert.That(text, Does.Match(@"List +\[\]\*string").And.Match(@"\) All\w*\(\) \[\]\*string"));
  }

  [Test]
  public void ANewArrayOfStrings_IsMadeWithoutAList() {
    var plain = JavaScript("export function f(n) { const a = new Array(3); a[n | 0] = 'x'; return a[0] + a[1].length; }");
    Assert.That(plain, Does.Contain("make([]string, 3)").And.Not.Contain("mptyStrings").And.Not.Contain("*string"));
    var holed = Emit(Empties("$e"), F("f", _strings, [], new IrDeclare(_array, new IrCall("$e", _strings, [N(3)])), Clear(R(_array)), Return(R(_array))));
    Assert.That(holed, Does.Contain("a := plyEmptyTexts(3)").And.Not.Contain("func e("));
  }

  /// <summary>The list of empty strings has no element for a length below zero, where <c>make</c> panics.</summary>
  [Test]
  public void ALengthThatMayBeNegative_IsHeldAtZero() {
    var length = new IrLocal("n", IrType.I32);
    string Of(IrExpr count) => GoIr.Emit(Module(Empties("$e"), F("f", _strings, [length], Return(new IrCall("$e", _strings, [count])))));
    Assert.Multiple(() => {
      Assert.That(Of(R(length)), Does.Contain("make([]string, max(n, 0))"));
      Assert.That(Of(N(0)), Does.Contain("make([]string, 0)"));
      Assert.That(Of(N(-1)), Does.Contain("make([]string, max(-1, 0))").Or.Contain("make([]string, max(int32(-1), 0))"));
      Assert.That(Of(new IrArrayLength(Made(Text("x")))), Does.Not.Contain("max("));
      Assert.That(Of(new IrConvert(IrType.I32, new IrConvert(IrType.U32, R(length), IrConversion.Wrap), IrConversion.Trap)), Does.Not.Contain("max("));
      Assert.That(Of(new IrConvert(IrType.I32, new IrConvert(IrType.U32, R(length), IrConversion.Wrap), IrConversion.Wrap)), Does.Contain("max("));
    });
  }

  private static IrFunction Empties(string name, string element = "", int start = 0, int step = 1, bool isExported = false) {
    var (length, list, at) = (new IrLocal("n", IrType.I32), new IrLocal("l", IrType.List(IrType.String)), new IrLocal("k", IrType.I32));
    IrExpr List(IrCollectionOp op, IrType type, params IrExpr[] arguments) => new IrCollection(op, type, arguments);
    return new(name, isExported, _strings, [length], [list, at], GoIr.Block(
      new IrDeclare(list, List(IrCollectionOp.ListNew, list.Type)),
      new IrDeclare(at, N(start)),
      new IrWhile(new IrBinary(IrBinaryOp.Less, R(at), R(length)), GoIr.Block(
        new IrExprStmt(List(IrCollectionOp.ListAdd, IrType.Void, R(list), Text(element))),
        new IrAssign(at, new IrBinary(IrBinaryOp.Add, R(at), N(step))))),
      Return(List(IrCollectionOp.ListCopyToArray, _strings, R(list)))));
  }

  /// <summary>Where every call gives one length, the optimizer has unrolled the loop: the function gives that many whatever it is called with.</summary>
  [Test]
  public void TheFunctionWithItsLoopUnrolled_IsMadeAsWell() {
    IrFunction Unrolled(string last) {
      var function = Empties("$e");
      var add = ((IrWhile)function.Body.Statements[2]).Body.Statements[0];
      var added = (IrCollection)((IrExprStmt)add).Expression;
      return function with { Body = GoIr.Block(function.Body.Statements[0], add, new IrExprStmt(added with { Arguments = [added.Arguments[0], Text(last)] }), function.Body.Statements[^1]) };
    }

    var argument = new IrLocal("m", IrType.I32);
    string Of(string last, IrExpr length) => GoIr.Emit(Module(Unrolled(last), F("f", _strings, [argument], Return(new IrCall("$e", _strings, [length])))));
    Assert.That(Of("", N(2)), Does.Contain("return make([]string, 2)").And.Not.Contain("func e("));
    Assert.That(Of("x", N(2)), Does.Contain("return e(2)"));
    Assert.That(Of("", new IrStep(R(argument), true, true, true)), Does.Contain("e(").And.Not.Contain("make("), "the argument is evaluated");
  }

  /// <summary>The function is known by what it does, not by its name.</summary>
  [TestCase("x", 0, 1), TestCase("", 1, 1), TestCase("", 0, 2)]
  public void AnotherFunctionOfStrings_IsCalled(string element, int start, int step) {
    var text = GoIr.Emit(Module(Empties("$emptyStrings", element, start, step), F("f", _strings, [], Return(new IrCall("$emptyStrings", _strings, [N(2)])))));
    Assert.That(text, Does.Contain("return emptyStrings(2)").And.Not.Contain("make([]string, 2)"));
  }

  [Test]
  public void TheFunctionOfEmptyStrings_StaysWhereItIsAValueOrExported() {
    var signature = IrType.Function(_strings, IrType.I32);
    var value = F("f", signature, [], Return(new IrFunctionRef(signature, "$e")));
    Assert.That(GoIr.Emit(Module(Empties("$e"), value)), Does.Contain("func e(n int32) []string {"));
    Assert.That(GoIr.Emit(Module(Empties("e", isExported: true), F("f", _strings, [], Return(new IrCall("e", _strings, [N(2)]))))), Does.Contain("func E(n int32) []string {").And.Contain("return make([]string, 2)"));
  }

  [Test]
  public void ANullArrayOfPointers_IsMeasuredByACheckOfItsOwn()
    => Assert.That(Emit(F("make", _strings, [], Return(new IrNull(_strings))), F("f", IrType.I32, [], new IrDeclare(_array, new IrCall("make", _strings, [])), new IrIf(IsNull(At(R(_array), N(0))), GoIr.Block(Return(N(1))), null), new IrAssign(_array, new IrCall("make", _strings, [])), Return(new IrArrayLength(R(_array))))),
      Does.Contain("func plyNotNilOptionalStrings(a []*string) []*string {").And.Contain("func Make() []*string {"));

  /// <summary>What a test of an element proves, by whether the element is compared as it is behind it.</summary>
  [TestCase("same", true)]
  [TestCase("constant", true)]
  [TestCase("computed", true)]
  [TestCase("stored", true)]
  [TestCase("read", true)]
  [TestCase("another index", false)]
  [TestCase("another array", false)]
  [TestCase("index written", false)]
  [TestCase("index stepped", false)]
  [TestCase("index bound", false)]
  [TestCase("array written", false)]
  [TestCase("element stored", false)]
  [TestCase("element of another array stored", false)]
  [TestCase("call", false)]
  [TestCase("index with a call", false)]
  [TestCase("stored in a loop", false)]
  [TestCase("stepped in a loop", false)]
  public void AnElement_IsKnownUntilItMayBeWritten(string between, bool isKnown) {
    var touch = F("touch", IrType.I32, [_array], Clear(R(_array)), Return(N(0)));
    var call = new IrCall("touch", IrType.I32, [R(_array)]);
    // Every read is a node of its own: what is proven is proven of a node.
    IrExpr Read() => between switch {
      "constant" => At(R(_array), N(2)),
      "computed" => At(R(_array), new IrBinary(IrBinaryOp.And, R(_index), N(3))),
      "index with a call" => At(R(_array), new IrBinary(IrBinaryOp.Add, R(_index), call)),
      _ => Element
    };
    IrStmt Loop(IrStmt body) => new IrFor(new IrBinary(IrBinaryOp.Less, R(_next), N(3)), GoIr.Block(new IrWriteLine(Read()), body), GoIr.Block(new IrAssign(_next, new IrBinary(IrBinaryOp.Add, R(_next), N(1)))));
    IrStmt[] statements = between switch {
      "index written" => [new IrAssign(_index, N(1))],
      "index stepped" => [new IrExprStmt(new IrStep(R(_index), true, true, false))],
      "index bound" => [new IrExprStmt(new IrBind(_index, R(_next)))],
      "array written" => [new IrAssign(_array, R(_other))],
      "element stored" => [new IrStore(R(_array), R(_next), _null)],
      "element of another array stored" => [new IrStore(R(_other), R(_index), _null)],
      "stored" => [new IrStore(R(_array), R(_index), Text("x"))],
      "read" => [new IrStore(R(_array), R(_index), _null), new IrWriteLine(Op(IrIntrinsicOp.StrConcat, IrType.String, Element, Text("!")))],
      "call" => [new IrExprStmt(call)],
      "stored in a loop" => [Loop(new IrStore(R(_array), R(_index), _null))],
      "stepped in a loop" => [Loop(new IrExprStmt(new IrStep(R(_index), true, true, false)))],
      _ => []
    };
    var read = between switch { "another index" => At(R(_array), R(_next)), "another array" => At(R(_other), R(_index)), _ => Read() };
    IrStmt[] body = [Clear(R(_other)), new IrIf(IsNull(Read()), GoIr.Block(Return(new IrConst(IrType.Bool, 0))), null), .. statements, Return(Op(IrIntrinsicOp.StrEquals, IrType.Bool, read, R(_text)))];
    var text = Emit(touch, F("f", IrType.Bool, [_array, _other, _index, _next, _text], body));
    var last = text.Split("func F(")[1].Split("\n}")[0].Split('\n')[^1];
    Assert.That(last.Contains("!= nil &&", System.StringComparison.Ordinal), Is.EqualTo(!isKnown), text);
  }

  /// <summary>Where the type of an array cannot follow, it stays <c>[]string</c> and <c>null</c> in it is refused.</summary>
  [TestCase("join")]
  [TestCase("list of arrays")]
  [TestCase("array of arrays")]
  [TestCase("element of a list")]
  [TestCase("walked list")]
  [TestCase("conditional")]
  [TestCase("identity")]
  [TestCase("closure result")]
  [TestCase("closure parameter")]
  [TestCase("function value")]
  [TestCase("copy of a list")]
  [TestCase("written")]
  public void AnArrayThatGoesWhereItsTypeCannot_IsRefused(string use) {
    var lists = IrType.List(_strings);
    var list = new IrLocal("l", lists);
    var walked = new IrLocal("w", _strings);
    var signature = IrType.Function(_strings, _strings);
    var condition = new IrLocal("c", IrType.Bool);
    IrStmt Do(IrExpr value) => new IrExprStmt(value);
    var used = F("used", _strings, [_array], Return(R(_array)));
    IrStmt[] body = use switch {
      "join" => [Do(Op(IrIntrinsicOp.StrJoin, IrType.String, Text(","), R(_array)))],
      "list of arrays" => [Do(new IrCollection(IrCollectionOp.ListAdd, IrType.Void, [R(list), R(_array)]))],
      "array of arrays" => [Do(Op(IrIntrinsicOp.ArrayOf, IrType.Array(_strings), R(_array)))],
      "element of a list" => [new IrAssign(_array, new IrCollection(IrCollectionOp.ListGet, _strings, [R(list), N(0)]))],
      "walked list" => [new IrForEachCollection(R(list), EnumerationMode.Live, walked, null, GoIr.Block(Clear(R(walked))))],
      "conditional" => [new IrAssign(_array, new IrConditional(R(condition), R(_array), R(_other)))],
      "identity" => [Do(new IrReferenceEquals(R(_array), R(_other)))],
      "closure result" => [Do(new IrLambda(signature, [_array], [_other], [], GoIr.Block(Return(R(_array)))))],
      "closure parameter" => [Do(new IrLambda(signature, [], [_other], [], GoIr.Block(Clear(R(_other)), Return(R(_other)))))],
      "function value" => [Do(new IrFunctionRef(signature, "used")), Do(new IrCall("used", _strings, [R(_array)]))],
      "copy of a list" => [new IrAssign(_array, new IrCollection(IrCollectionOp.ListCopyToArray, _strings, [new IrCollection(IrCollectionOp.ListNew, IrType.List(IrType.String), [])]))],
      _ => [new IrReturn(null)]
    };
    var module = Module(used, F("f", IrType.Void, [_array, _other, list, condition], [Clear(R(_array)), .. body]) with { Locals = use == "walked list" ? [walked] : [] });
    if (use == "written")
      Assert.That(GoIr.Problems(module), Is.Empty, "without a use the same function is written");
    else
      Assert.That(GoIr.Problems(module), Has.Some.Contains("PLY2151").And.Some.Contains("null"));
  }

  /// <summary>A call of an abstract method reaches no function of the module: its arrays keep their type.</summary>
  [Test]
  public void AnAbstractMethod_TakesAndGivesStrings() {
    var text = GoIr.Emit(PrototypeFixture.Import("S.cs", """
      public abstract class Source { public abstract string First(string[] a); public abstract string[] All(); }
      public class Two : Source { public override string First(string[] a) => a[0]; public override string[] All() => new string[] { "a", "b" }; }
      public static class S { static Source Make() => new Two(); public static string F() { var s = Make(); return s.First(s.All()); } }
      """));
    Assert.That(text, Does.Contain("[]string").And.Not.Contain("*string"));
  }

  /// <summary>A test proves an element of an array in a global, a field and a variable alike.</summary>
  [TestCase("global")]
  [TestCase("field")]
  [TestCase("variable")]
  public void AnArrayInAnyPlace_HasKnownElements(string place) {
    var kept = new IrGlobal("kept", _strings, Made(Text("k"), _null));
    IrExpr Read() => place == "global" ? At(new IrGlobalRef(kept), N(0)) : At(R(_array), N(0));
    if (place == "field") {
      var text = JavaScript("""
        class Names { constructor() { /** @type {string[]} */ this.list = ['a', null]; } first() { return this.list[1] === null ? 'none' : this.list[1]; } }
        export function f() { return new Names().first(); }
        """);
      Assert.That(text, Does.Contain(".List[1] == nil").And.Not.Contain("plyEqualText"));
      return;
    }

    var module = new IrModule("M", [F("f", IrType.String, [_array, _text], new IrIf(IsNull(Read()), GoIr.Block(Return(Text("none"))), null), Return(Op(IrIntrinsicOp.StrConcat, IrType.String, Read(), Text("!"))))]) { Globals = place == "global" ? [kept] : [] };
    Assert.That(GoIr.Emit(module), Does.Match(@"return \*(kept|a)\[0\] \+ ""!"""));
  }

  [Test]
  public void AnArrayWithoutElements_KeepsTheTypeOfItsClass()
    => Assert.That(Emit(F("f", _strings, [], new IrDeclare(_array, Made()), new IrIf(new IrBinary(IrBinaryOp.Greater, new IrArrayLength(R(_array)), N(0)), GoIr.Block(Clear(R(_array))), null), Return(R(_array)))), Does.Contain("a := []*string{}"));

}
