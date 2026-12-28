using System;
using System.Linq;
using NUnit.Framework;
using Polypiler.Core.Backends.Go.Printing;
using Polypiler.Core.Backends.Go.Syntax;
using Polypiler.Core.IR;
using Polypiler.Prototype.Testing;
using static Polypiler.Tests.Backends.Go.GoIr;

namespace Polypiler.Tests.Backends.Go;

/// <summary>
/// A loop over the indexes of an array or a list is Go's range (#3430), with the element and the index where the
/// body reads them; it stays a counted loop where the body may change the array, or where an <c>int</c> is not the
/// <c>int32</c> the counter was.
/// </summary>
[TestFixture]
public sealed class RangeLoopTests {

  private static readonly IrType Bytes = IrType.Array(IrType.U8);

  private static readonly IrType Numbers = IrType.Array(IrType.I32);

  private static readonly IrType Buffer = IrType.List(IrType.I32);

  private static readonly IrLocal A = L("a", Numbers);

  private static readonly IrLocal D = L("d", Bytes);

  private static readonly IrLocal Items = L("l", Buffer);

  private static readonly IrLocal Other = L("o", IrType.List(IrType.F64));

  private static readonly IrLocal N = L("n", IrType.I32);

  private static readonly IrLocal S = L("s", IrType.I32);

  private static readonly IrLocal I = L("i", IrType.I32);

  private static readonly IrLocal B = L("b", IrType.I32);

  private static IrExpr At(IrLocal array, IrExpr? index = null) => new IrArrayLoad(R(array), index ?? R(I));

  private static IrExpr Get(IrLocal list) => new IrCollection(IrCollectionOp.ListGet, IrType.I32, [R(list), R(I)]);

  private static IrStmt Add(IrExpr value) => new IrAssign(S, Plus(R(S), value));

  private static IrExpr Plus(IrExpr left, IrExpr right) => Bin(IrBinaryOp.Add, left, right);

  private static IrStmt Set(IrLocal array, IrExpr index, IrExpr value) => new IrStore(R(array), index, value);

  private static IrStmt Next(long by = 1) => new IrAssign(I, Plus(R(I), GoIr.I(by)));

  private static IrStmt[] Loop(IrExpr length, params IrStmt[] body) => Loop(GoIr.I(0), IrBinaryOp.Less, length, Next(), body);

  private static IrStmt[] Loop(IrExpr first, IrBinaryOp op, IrExpr length, IrStmt step, params IrStmt[] body)
    => [new IrDeclare(I, first), new IrFor(Bin(op, R(I), length), Block(body), Block(step))];

  private static IrStmt[] Over(IrLocal array, params IrStmt[] body) => Loop(new IrArrayLength(R(array)), body);

  private static IrStmt[] OverList(params IrStmt[] body) => Loop(new IrCollection(IrCollectionOp.ListCount, IrType.I32, [R(Items)]), body);

  /// <summary>The Go of a function <c>f</c> of the arrays, the list and the number above, without the declaration of the sum and its return.</summary>
  private static string Text(IrStmt[] body, string? profile = null, IrFunction[]? others = null, IrGlobal[]? globals = null) {
    var text = Emit(new IrModule("M", [Function("f", IrType.I32, [A, D, Items, Other, N], [new IrDeclare(S, GoIr.I(0)), .. body, new IrReturn(R(S))]), .. others ?? []]) with { Globals = globals ?? [] }, profile);
    var start = text.IndexOf('\n', text.IndexOf("func F(", StringComparison.Ordinal)) + 1;
    return text[start..text.IndexOf("\treturn s\n}\n", start, StringComparison.Ordinal)].Replace("\tvar s int32\n", "", StringComparison.Ordinal).Replace("\n\t", "\n", StringComparison.Ordinal)[1..].TrimEnd('\n');
  }

  private static void Stays(string text, string? why = null) => Assert.That(text, Does.Contain("for i := int32(").And.Not.Contain("range"), why);

  [Test]
  public void OnlyWhatTheBodyReads_IsNamed() => Assert.Multiple(() => {
    Assert.That(Text(Over(A, Add(At(A)))), Is.EqualTo("for _, x := range a {\n\ts += x\n}"));
    Assert.That(Text(Over(A, Set(D, R(I), new IrConvert(IrType.U8, At(A))))), Is.EqualTo("for i, x := range a {\n\td[i] = uint8(x)\n}"));
    Assert.That(Text(Over(A, Set(D, R(I), C(IrType.U8, 7)))), Is.EqualTo("for i := range a {\n\td[i] = 7\n}"));
    Assert.That(Text(Over(A, Add(GoIr.I(2)))), Is.EqualTo("for range a {\n\ts += 2\n}"));
    Assert.That(Text(Over(A, new IrExprStmt(At(A)), Add(GoIr.I(2)))), Is.EqualTo("for range a {\n\ts += 2\n}"), "an element read for nothing");
  });

  [Test]
  public void AnElementTheBodyStartsWith_GivesItsName() => Assert.Multiple(() => {
    Assert.That(Text(Over(A, new IrDeclare(B, At(A)), Add(Bin(IrBinaryOp.Multiply, R(B), R(B))))), Is.EqualTo("for _, b := range a {\n\ts += b * b\n}"));
    Assert.That(Text(Over(A, new IrDeclare(B, At(A)), Add(R(B)), Add(At(A)))), Is.EqualTo("for _, b := range a {\n\ts += b\n\ts += b\n}"));
    Assert.That(Text(Over(A, new IrDeclare(B, At(A)), new IrAssign(B, Plus(R(B), GoIr.I(1))), Add(R(B)), Add(At(A)))),
      Is.EqualTo("for i, b := range a {\n\tb++\n\ts += b\n\ts += a[i]\n}"), "a variable that changes is no longer the element");
    Assert.That(Text(Over(A, new IrDeclare(B, At(A)), new IrAssign(B, R(N)), Add(R(B)), Add(At(A)))), Does.Contain("s += a[i]"));
    Assert.That(Text(Over(A, new IrDeclare(B, At(A)), Set(A, R(I), GoIr.I(1)), Add(R(B)))), Is.EqualTo("for i, b := range a {\n\ta[i] = 1\n\ts += b\n}"), "it is read at the start of the pass");
  });

  [Test]
  public void ListsTablesGlobalsAndFields_AreRangesToo() {
    var global = new IrGlobal("table", Numbers, new IrNewArray(Numbers, GoIr.I(3)));
    var constant = new IrModuleConst("k", Numbers, [4, 5, 6]);
    Assert.Multiple(() => {
      Assert.That(Text(OverList(Add(Get(Items)))), Is.EqualTo("for _, x := range *l {\n\ts += x\n}"));
      Assert.That(Text(Loop(new IrArrayLength(new IrGlobalRef(global)), Add(new IrArrayLoad(new IrGlobalRef(global), R(I)))), globals: [global]), Is.EqualTo("for _, x := range table {\n\ts += x\n}"));
      var module = new IrModule("M", [Function("f", IrType.I32, [N], [new IrDeclare(S, GoIr.I(0)), .. Loop(new IrArrayLength(new IrConstRef(constant)), Set(A, R(N), GoIr.I(1)), Add(new IrArrayLoad(new IrConstRef(constant), R(I)))), new IrReturn(R(S))])]) with { Constants = [constant] };
      Assert.That(Emit(module with { Functions = [module.Functions[0] with { Parameters = [N, A] }] }), Does.Contain("for _, x := range k {"), "nothing writes a table");
    });
  }

  [Test]
  public void AnElementThatMayBeWritten_IsReadWhereItWas() {
    var wipe = Function("wipe", IrType.Void, [A], Set(A, GoIr.I(0), GoIr.I(0)));
    var call = new IrExprStmt(new IrCall("wipe", IrType.Void, [R(A)]));
    Assert.Multiple(() => {
      Assert.That(Text(Over(A, Set(A, R(I), Plus(At(A), R(N))))), Is.EqualTo("for i := range a {\n\ta[i] += n\n}"));
      Assert.That(Text(Over(A, call, Add(At(A))), others: [wipe]), Is.EqualTo("for i := range a {\n\tWipe(a)\n\ts += a[i]\n}"));
      Assert.That(Text(OverList(new IrExprStmt(new IrCollection(IrCollectionOp.ListSet, IrType.Void, [R(Items), R(I), R(N)])), Add(Get(Items)))), Does.StartWith("for i := range *l {").And.EndWith("s += (*l)[i]\n}"));
    });
  }

  [Test]
  public void ABodyThatChangesWhatIsCounted_KeepsTheLoop() {
    var global = new IrGlobal("table", Other.Type, new IrCollection(IrCollectionOp.ListNew, Other.Type, []));
    Assert.Multiple(() => {
      Stays(Text(Over(A, Add(At(A)), new IrAssign(A, new IrNewArray(Numbers, R(N))))), "another array");
      Stays(Text(OverList(new IrExprStmt(new IrCollection(IrCollectionOp.ListAdd, IrType.Void, [R(Items), Get(Items)])))), "a longer list");
      Stays(Text(Over(A, new IrAssign(I, Plus(R(I), GoIr.I(1))), Add(At(A)))), "the counter");
      Assert.That(Text(Loop(new IrCollection(IrCollectionOp.ListCount, IrType.I32, [new IrGlobalRef(global)]), new IrGlobalAssign(global, R(Other)), Add(GoIr.I(1))), globals: [global]), Does.Not.Contain("range"), "the global");
    });
  }

  [Test]
  public void OtherStartsStepsAndEnds_KeepTheLoop() => Assert.Multiple(() => {
    var length = new IrArrayLength(R(A));
    Stays(Text(Loop(GoIr.I(1), IrBinaryOp.Less, length, Next(), Add(At(A)))), "from the second element");
    Stays(Text(Loop(GoIr.I(0), IrBinaryOp.Less, length, Next(2), Add(At(A)))), "every other element");
    Stays(Text(Loop(GoIr.I(0), IrBinaryOp.LessOrEqual, length, Next(), Add(At(A)))), "one more");
    Stays(Text(Loop(R(N), Add(At(A)))), "up to a number");
    Assert.That(Text([.. Over(A, Add(At(A))), Add(R(I))]), Does.Not.Contain("range"), "the counter is read after the loop");
    var wide = L("i", IrType.I64);
    Assert.That(Text([new IrDeclare(wide, C(IrType.I64, 0)), new IrFor(Bin(IrBinaryOp.Less, R(wide), new IrConvert(IrType.I64, length)), Block(Add(GoIr.I(1))), Block(new IrAssign(wide, Plus(R(wide), C(IrType.I64, 1)))))]), Does.Not.Contain("range"));
  });

  private static IrExpr Op(IrBinaryOp op, long right) => Bin(op, R(I), GoIr.I(right));

  [Test]
  public void AnIndexThatIsTheSameNumberAsAnInt_IsUsedAsItIs() => Assert.Multiple(() => {
    static string Body(IrStmt statement) => Text(Over(D, statement), others: [Function("g", IrType.Void, [N], new IrReturn(null))]);
    Assert.That(Body(Add(At(A, Op(IrBinaryOp.Add, 1)))), Is.EqualTo("for i := range d {\n\ts += a[i+1]\n}"));
    Assert.That(Body(Add(At(A, Plus(GoIr.I(1), R(I))))), Does.Contain("a[1+i]"));
    Assert.That(Body(Add(At(A, Op(IrBinaryOp.Subtract, 1)))), Does.Contain("range d").And.Contain("a[i-1]"));
    Assert.That(Body(Add(At(A, Op(IrBinaryOp.And, 7)))), Does.Contain("range d").And.Contain("a[i&7]"));
    Assert.That(Body(Add(At(A, Op(IrBinaryOp.ShiftRight, 2)))), Does.Contain("range d").And.Contain("a[i>>2]"));
    Assert.That(Body(Add(At(A, Op(IrBinaryOp.Remainder, 4)))), Does.Contain("range d").And.Contain("a[i%4]"));
    Assert.That(Body(Add(At(A, Op(IrBinaryOp.Divide, 4)))), Does.Contain("range d").And.Contain("a[i/4]"));
    Assert.That(Body(Set(D, GoIr.I(0), new IrConvert(IrType.U8, R(I)))), Does.Contain("range d").And.Contain("uint8(i)"));
    Assert.That(Body(new IrExprStmt(new IrCall("g", IrType.Void, [new IrIntrinsic(IrIntrinsicOp.LoadLittle, IrType.I32, [R(D), R(I)])]))), Does.Contain("range d").And.Contain("Uint32(d[i:])"));
    Assert.That(Body(new IrIf(Bin(IrBinaryOp.Equal, Op(IrBinaryOp.Remainder, 4), GoIr.I(0)), Block(Add(GoIr.I(1))), null)), Does.Contain("range d").And.Contain("if i%4 == 0 {"));
    Assert.That(Body(new IrIf(Bin(IrBinaryOp.Less, GoIr.I(3), R(I)), Block(Add(GoIr.I(1))), null)), Does.Contain("range d").And.Contain("if 3 < i {"));
  });

  [Test]
  public void AnIndexThatNeedsInt32_KeepsTheLoop() => Assert.Multiple(() => {
    static string Body(IrStmt statement) => Text(Over(D, statement));
    Stays(Body(Add(R(I))), "arithmetic");
    Stays(Body(Add(At(A, Op(IrBinaryOp.Multiply, 3)))), "a product may wrap into the array");
    Stays(Body(Add(At(A, Plus(Op(IrBinaryOp.Add, int.MaxValue), GoIr.I(int.MaxValue))))), "so may a second sum");
    Stays(Body(Add(At(A, Plus(R(I), R(N))))), "a variable beside it");
    Stays(Body(new IrIf(Bin(IrBinaryOp.Less, R(I), R(N)), Block(Add(GoIr.I(1))), null)), "a comparison with a variable");
    Stays(Body(Set(D, GoIr.I(0), new IrConvert(IrType.U8, Op(IrBinaryOp.Add, 1)))), "a sum that is no index");
  });

  [Test]
  public void AnIndexComparedWithALength_NeedsNoConversion() => Assert.Multiple(() => {
    var length = new IrArrayLength(R(A));
    static string Body(IrExpr test) => Text(Over(D, new IrIf(test, Block(Add(GoIr.I(1))), null)));
    Assert.That(Body(Bin(IrBinaryOp.Equal, R(I), length)), Is.EqualTo("for i := range d {\n\tif i == len(a) {\n\t\ts++\n\t}\n}"));
    Assert.That(Body(Bin(IrBinaryOp.Less, length, Op(IrBinaryOp.Subtract, 1))), Does.Contain("range d").And.Contain("if len(a) < i-1 {"));
    Assert.That(Body(Bin(IrBinaryOp.Less, R(N), length)), Is.EqualTo("for range d {\n\tif n < int32(len(a)) {\n\t\ts++\n\t}\n}"), "no index in it");
    Stays(Body(Bin(IrBinaryOp.Less, Op(IrBinaryOp.Add, 1), length)), "the sum may wrap");
  });

  [Test]
  public void AView_IsARangeToo() {
    var view = L("v", IrType.ReadOnlySpan(IrType.I32));
    var element = new IrArrayLoad(R(view), R(I));
    var body = Loop(new IrIntrinsic(IrIntrinsicOp.ViewLength, IrType.I32, [R(view)]), new IrDeclare(B, element), Add(R(B)));
    Assert.That(Emit(new("M", [Function("f", IrType.I32, [view], [new IrDeclare(S, GoIr.I(0)), .. body, new IrReturn(R(S))])])), Does.Contain("for _, b := range v {\n\t\ts += b\n\t}"));
  }

  private const string Holder = "public sealed class H { private int[] _a = new int[4]; public int K; private void Swap() { _a = new int[2]; } private void Deep(int n) { if (n > 0) Deep(n - 1); else Swap(); } "
    + "private int Get(int n) => n + K; public int Sum() { var s = 0; for (var i = 0; i < _a.Length; i++) { s += _a[i]; BODY } return s; } } "
    + "public static class S { public static int F() => new H().Sum(); }";

  [TestCase("s += Get(2);", true)]
  [TestCase("K++;", true)]
  [TestCase("K = s;", true)]
  [TestCase("Swap();", false)]
  [TestCase("Deep(3);", false)]
  [TestCase("_a = new int[3];", false)]
  [TestCase("System.Func<int> f = () => 1; s += f();", false)]
  public void AField_IsARangeWhereNothingGivesItAnotherArray(string body, bool isRange)
    => Assert.That(Emit(PrototypeFixture.Import("S.cs", Holder.Replace("BODY", body, StringComparison.Ordinal))), isRange ? Does.Contain("range h.") : Does.Not.Contain("range h."));

  [Test]
  public void AKeyOfAMap_KeepsTheLoop() {
    var map = L("m", IrType.Map(IrType.I32, IrType.I32, MapOrder.Insertion));
    Assert.That(Text([new IrDeclare(map, new IrCollection(IrCollectionOp.MapNew, map.Type, [])), .. Over(A, new IrExprStmt(new IrCollection(IrCollectionOp.MapPut, IrType.Void, [R(map), R(I), At(A)])))]), Does.Not.Contain("range"));
  }

  [Test]
  public void AnArrayThatMayBeNull_KeepsTheLoop() {
    var maybe = L("a", Numbers);
    var text = Emit(new("M", [
      Function("f", IrType.I32, [N], new IrDeclare(maybe, new IrNull(Numbers)), new IrIf(Bin(IrBinaryOp.Greater, R(N), GoIr.I(0)), Block(new IrAssign(maybe, new IrNewArray(Numbers, R(N)))), null),
        new IrDeclare(S, GoIr.I(0)), new IrDeclare(I, GoIr.I(0)), new IrFor(Bin(IrBinaryOp.Less, R(I), new IrArrayLength(R(maybe))), Block(Add(new IrArrayLoad(R(maybe), R(I)))), Block(Next())), new IrReturn(R(S)))]));
    Assert.That(text, Does.Not.Contain("range"), "the length of null is a panic");
  }

  [Test]
  public void AClosure_NeedsAVariableForEveryPass() {
    var type = IrType.Function(IrType.I32);
    var kept = L("g", type);
    var closure = new IrLambda(type, [B], [], [], Block(new IrReturn(R(B))));
    var body = Over(A, new IrDeclare(B, At(A)), new IrDeclare(kept, closure), Add(new IrInvoke(IrType.I32, R(kept), [])));
    Assert.Multiple(() => {
      Assert.That(Text(body, "go1.21"), Does.Contain("for i := range a {\n\tb := a[i]"), "one variable for all passes before Go 1.22");
      Assert.That(Text(body, "go1.22"), Does.StartWith("for _, b := range a {"));
    });
  }

  [Test]
  public void AnElementACallMayWriteThroughItsName_IsNoLongerTheElement() {
    var place = new IrLocal("r", IrType.I32) { Mode = IrLocalMode.Ref };
    var step = Function("step", IrType.Void, [place], new IrRefStore(place, GoIr.I(9)));
    Assert.That(Text(Over(A, new IrDeclare(B, At(A)), new IrExprStmt(new IrCall("step", IrType.Void, [new IrRef(R(B))])), Add(R(B)), Add(At(A))), others: [step]),
      Is.EqualTo("for i, b := range a {\n\tStep(&b)\n\ts += b\n\ts += a[i]\n}"));
  }

  [Test]
  public void AStruct_IsNotCopied() {
    var pair = new IrStructType("P", [new IrField("X", IrType.I32, false), new IrField("Y", IrType.I32, false)]);
    var pairs = L("p", IrType.Array(IrType.Struct(pair)));
    var module = new IrModule("M", [Function("f", IrType.I32, [pairs], [new IrDeclare(S, GoIr.I(0)), .. Over(pairs, Add(new IrFieldLoad(At(pairs), pair.Fields[1]))), new IrReturn(R(S))])]) with { Types = [pair] };
    Assert.That(Emit(module), Does.Contain("for i := range p {\n\t\ts += p[i].Y"));
    var store = module with { Functions = [Function("f", IrType.Void, [pairs], Over(pairs, new IrFieldStore(At(pairs), pair.Fields[0], GoIr.I(1))))] };
    Assert.That(Emit(store), Does.Contain("for i := range p {\n\t\tp[i].X = 1"));
  }

  [TestCaseSource(typeof(GoCanonicalTexts), nameof(GoCanonicalTexts.Files))]
  public void Replace_LeavesATreeAsItIsAndReachesEveryName(string text) {
    var tree = GoSyntaxReader.ReadFile(text);
    foreach (var function in tree.Declarations.OfType<GoFuncDecl>()) {
      Assert.That(GoSyntaxRewriter.Shape(GoSyntaxRewriter.Replace(function.Body, _ => null)), Is.EqualTo(GoSyntaxRewriter.Shape(function.Body)));
      foreach (var name in GoSyntaxRewriter.DescendantsAndSelf(function.Body).OfType<GoIndex>().Select(index => index.Index).OfType<GoIdent>().Distinct().ToList())
        Assert.That(GoSyntaxRewriter.Shape(GoSyntaxRewriter.Replace(function.Body, node => node == name ? new GoIdent("other") : null)),
          Does.Not.Contain($"[{name.Name}]").And.Contain("Ident<other>"));
    }
  }

  [Test]
  public void Replace_PutsAnExpressionWhereAnotherStood() {
    var tree = GoSyntaxReader.ReadExpression("func() { x[i], y = f(T{a: x[i]}, x[i:]), g[int](x[i]) }");
    var instance = new GoInstance(new GoIdent("g"), [new GoIdent("t")]);
    Assert.That(GoSyntaxRewriter.Shape(GoSyntaxRewriter.Replace(instance, node => node is GoIdent { Name: "t" } ? new GoIdent("int32") : null)), Is.EqualTo(GoSyntaxRewriter.Shape(new GoInstance(new GoIdent("g"), [new GoIdent("int32")]))));
    Assert.That(GoPrinter.Print((GoExpr)GoSyntaxRewriter.Replace(tree, node => node is GoIndex ? new GoIdent("v") : null)), Does.Contain("v, y = f(T{a: v}, x[i:]), "));
  }

}
