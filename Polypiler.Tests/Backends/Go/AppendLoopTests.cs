using System;
using System.Linq;
using NUnit.Framework;
using Polypiler.Core.IR;
using Polypiler.Prototype.Testing;
using static Polypiler.Tests.Backends.Go.GoIr;

namespace Polypiler.Tests.Backends.Go;

/// <summary>
/// Loops that append every element of an array, a list (#3103) or a view (#4486) are one append of all of them, behind a test
/// of the length where the list may be <c>nil</c>, which a loop without passes never touches; any other loop stays.
/// </summary>
[TestFixture]
public sealed class AppendLoopTests {

  private const string One = "*l = append(*l, d...)";

  private const string Tested = "if len(d) > 0 {\n\t*l = append(*l, d...)\n}";

  private static readonly IrType Bytes = IrType.Array(IrType.U8);

  private static readonly IrType Buffer = IrType.List(IrType.U8);

  private static readonly IrLocal D = L("d", Bytes);

  private static readonly IrLocal E = L("e", Bytes);

  private static readonly IrLocal S = L("s", Buffer);

  private static readonly IrLocal List = L("l", Buffer);

  private static readonly IrLocal I = L("i", IrType.I32);

  private static readonly IrLocal X = L("x", IrType.F64);

  private static readonly IrLocal Element = L("b", IrType.U8);

  private static readonly IrGlobal Global = new("Log", Buffer, new IrCollection(IrCollectionOp.ListNew, Buffer, []));

  private static readonly IrLocal View = L("v", IrType.ReadOnlySpan(IrType.U8));

  private static IrConst Num(long value) => GoIr.I(value);

  private static IrExpr Made(params IrExpr[] elements) => new IrCollection(elements.Length == 0 ? IrCollectionOp.ListNew : IrCollectionOp.ListOf, Buffer, elements);

  private static IrStmt Add(IrExpr list, IrExpr value) => new IrExprStmt(new IrCollection(IrCollectionOp.ListAdd, IrType.Void, [list, value]));

  private static IrExpr Get(IrExpr list, IrExpr index) => new IrCollection(IrCollectionOp.ListGet, IrType.U8, [list, index]);

  private static IrExpr Count(IrExpr list) => new IrCollection(IrCollectionOp.ListCount, IrType.I32, [list]);

  private static IrExpr At(IrLocal array) => new IrArrayLoad(R(array), R(I));

  private static IrStmt Next(IrLocal counter, IrExpr by) => new IrAssign(counter, Bin(IrBinaryOp.Add, R(counter), by));

  private static IrBlock Loop(IrExpr length, IrStmt[] body, int first = 0, IrStmt? step = null, IrBinaryOp op = IrBinaryOp.Less)
    => Block(new IrDeclare(I, Num(first)), new IrFor(Bin(op, R(I), length), Block(body), Block(step ?? Next(I, Num(1)))));

  private static IrBlock Loop(params IrStmt[] body) => Loop(new IrArrayLength(R(D)), body);

  /// <summary>The Go of a function of the arrays <c>d</c> and <c>e</c> and the lists <c>s</c> and <c>l</c>.</summary>
  private static string Text(params IrStmt[] body) {
    var function = Function("f", IrType.Void, [D, E, S, List], body);
    // The element of a loop over a list is a local no statement declares.
    var elements = body.OfType<IrForEachCollection>().Select(loop => loop.Element!);
    return BodyOf(new("M", [function with { Locals = [.. function.Locals.Union(elements)] }]) { Globals = [Global] });
  }

  private static IrExpr Length(IrExpr view) => new IrIntrinsic(IrIntrinsicOp.ViewLength, IrType.I32, [view]);

  /// <summary>The Go of a function of a view and the list <c>l</c>.</summary>
  private static string Viewed(IrLocal view, params IrStmt[] body) => BodyOf(new("M", [Function("f", IrType.Void, [view, List], body)]));

  private static string BodyOf(IrModule module) {
    var text = Emit(module);
    var start = text.IndexOf('\n', text.IndexOf("func F(", StringComparison.Ordinal)) + 1;
    return text[start..text.IndexOf("\n}\n", start, StringComparison.Ordinal)].Replace("\n\t", "\n", StringComparison.Ordinal)[1..];
  }

  private static string CSharp(string source) => Emit(PrototypeFixture.Import("S.cs", source));

  [Test]
  public void ALoopOverAnArrayOrAList_IsOneAppend() => Assert.Multiple(() => {
    Assert.That(Text(Loop(Add(R(List), At(D)))), Is.EqualTo(Tested));
    Assert.That(Text(Loop(Count(R(S)), [Add(R(List), Get(R(S), R(I)))])), Is.EqualTo("if len(*s) > 0 {\n\t*l = append(*l, *s...)\n}"));
    Assert.That(Text(new IrForEachCollection(R(S), EnumerationMode.Live, Element, null, Block(Add(R(List), R(Element))))), Is.EqualTo("if len(*s) > 0 {\n\t*l = append(*l, *s...)\n}"));
    Assert.That(Text(Loop(Add(new IrGlobalRef(Global), At(D)))), Does.Contain("append(*log, d...)"));
  });

  [Test]
  public void TheFormsOfTheCounter_AreTheSame() {
    IrExpr Real(IrExpr value) => new IrConvert(IrType.F64, value);
    var real = Block(new IrDeclare(X, F64(0)), new IrFor(Bin(IrBinaryOp.Less, R(X), Real(new IrArrayLength(R(D)))),
      Block(Add(R(List), new IrArrayLoad(R(D), new IrConvert(IrType.I32, R(X), IrConversion.Trap)))), Block(Next(X, F64(1)))));
    var twos = Block(new IrDeclare(X, F64(0)), new IrFor(Bin(IrBinaryOp.Less, R(X), Real(new IrArrayLength(R(D)))),
      Block(Add(R(List), new IrArrayLoad(R(D), new IrConvert(IrType.I32, R(X), IrConversion.Trap)))), Block(Next(X, F64(2)))));
    var narrow = Loop(Add(R(List), new IrArrayLoad(R(D), new IrConvert(IrType.I32, new IrConvert(IrType.U8, R(I))))));
    var step = new IrExprStmt(new IrStep(R(I), true, true, false));
    var back = new IrExprStmt(new IrStep(R(I), false, true, false));
    IrStmt While(IrStmt last) => Block(new IrDeclare(I, Num(0)), new IrWhile(Bin(IrBinaryOp.Less, R(I), new IrArrayLength(R(D))), Block(Add(R(List), At(D)), last)));
    Assert.Multiple(() => {
      Assert.That(Text(real), Is.EqualTo(Tested));
      Assert.That(Text(Loop(new IrArrayLength(R(D)), [Add(R(List), At(D))], step: step)), Is.EqualTo(Tested));
      Assert.That(Text(While(Next(I, Num(1)))), Is.EqualTo(Tested));
      Assert.That(Text(twos), Does.Contain("for ").And.Not.Contain("..."));
      Assert.That(Text(narrow), Does.Contain("for ").And.Not.Contain("..."), "a byte does not hold every index");
      Assert.That(Text(While(back)), Does.Contain("for ").And.Not.Contain("..."));
    });
  }

  [Test]
  public void TemporariesOfAPass_StandForWhatTheyWereMadeFrom() {
    var held = L("t", Buffer);
    Assert.Multiple(() => {
      Assert.That(Text(Loop(new IrDeclare(held, R(List)), Add(R(held), At(D)))), Is.EqualTo(Tested));
      Assert.That(Text(Loop(new IrDeclare(Element, At(D)), Add(R(List), R(Element)))), Is.EqualTo(Tested));
      Assert.That(Text(Loop(new IrDeclare(held, R(List)), new IrDeclare(Element, At(D)), Add(R(held), R(Element)))), Is.EqualTo(Tested));
      Assert.That(Text(Loop(new IrDeclare(held, Made()), Add(R(held), At(D)))), Does.Contain("for "), "a list of its own in every pass");
    });
  }

  [Test]
  public void ALoopOverAView_IsOneAppend() {
    const string Whole = "if len(v) > 0 {\n\t*l = append(*l, v...)\n}";
    var writable = L("v", IrType.Span(IrType.U8));
    var held = L("t", View.Type);
    var own = L("l2", Buffer);
    var part = new IrIntrinsic(IrIntrinsicOp.Slice, View.Type, [R(View), Num(1)]);
    var real = Block(new IrDeclare(X, F64(0)), new IrFor(Bin(IrBinaryOp.Less, R(X), new IrConvert(IrType.F64, Length(R(View)))),
      Block(Add(R(List), new IrArrayLoad(R(View), new IrConvert(IrType.I32, R(X), IrConversion.Trap)))), Block(Next(X, F64(1)))));
    Assert.Multiple(() => {
      Assert.That(Viewed(View, Loop(Length(R(View)), [Add(R(List), At(View))])), Is.EqualTo(Whole));
      Assert.That(Viewed(writable, Loop(Length(R(writable)), [Add(R(List), At(writable))])), Is.EqualTo(Whole));
      Assert.That(Viewed(View, Loop(Length(R(View)), [new IrDeclare(Element, At(View)), Add(R(List), R(Element))])), Is.EqualTo(Whole));
      Assert.That(Viewed(View, real), Is.EqualTo(Whole));
      Assert.That(Viewed(View, new IrDeclare(held, part), Loop(Length(R(held)), [Add(R(List), At(held))])), Does.Contain("*l = append(*l, t...)").And.Not.Contain("for "));
      Assert.That(Viewed(View, new IrDeclare(own, Made()), Loop(Length(R(View)), [Add(R(own), At(View))])), Does.Contain("\nl2 = append(l2, v...)").And.Not.Contain("if len(v) > 0"));
    });
  }

  [Test]
  public void AViewKnownToHaveAnElement_NeedsNoTest() {
    IrStmt Leaves(IrExpr length) => new IrIf(Bin(IrBinaryOp.Equal, length, Num(0)), Block(new IrReturn(null)), null);
    var loop = Loop(Length(R(View)), [Add(R(List), At(View))]);
    Assert.Multiple(() => {
      Assert.That(Viewed(View, Leaves(Length(R(View))), loop), Does.Contain("\n*l = append(*l, v...)").And.Not.Contain("len(v) > 0"));
      Assert.That(Viewed(View, Leaves(Count(R(List))), loop), Does.Contain("if len(v) > 0 {\n\t*l = append(*l, v...)"), "the length of another");
    });
  }

  [Test]
  public void AnArrayOfStringsThatHoldsNulls_IsNoAppendToAListOfStrings() {
    var (texts, names) = (L("a", IrType.Array(IrType.String)), L("k", IrType.List(IrType.String)));
    IrModule Storing(IrExpr stored) => new("M", [Function("f", IrType.Void, [names, texts], [new IrStore(R(texts), Num(0), stored), Loop(new IrArrayLength(R(texts)), [Add(R(names), At(texts))])])]);
    Assert.Multiple(() => {
      Assert.That(BodyOf(Storing(new IrStrConst("x"))), Does.Contain("*k = append(*k, a...)"));
      Assert.That(Problems(Storing(new IrNull(IrType.String))), Has.Some.Contains("a string that may be null where Go holds a string"), "a []*string is no []string");
    });
  }

  [Test]
  public void AnyOtherLoopOverAView_Stays() {
    var wide = L("v", IrType.ReadOnlySpan(IrType.I32));
    var other = L("w", View.Type);
    var less = Bin(IrBinaryOp.Subtract, Length(R(View)), Num(1));
    var part = new IrIntrinsic(IrIntrinsicOp.Slice, View.Type, [R(View), Num(1)]);
    void Stays(string text) => Assert.That(text, Does.Contain("for ").And.Not.Contain("..."));
    Assert.Multiple(() => {
      Stays(Viewed(View, Loop(Length(R(View)), [Add(R(List), At(View))], step: Next(I, Num(2)))));
      Stays(Viewed(View, Loop(less, [Add(R(List), At(View))])));
      Stays(Viewed(View, Loop(Length(R(View)), [Add(R(List), At(View)), Add(R(List), At(View))])));
      Stays(Viewed(View, Loop(Length(R(View)), [Add(R(List), new IrArrayLoad(R(View), Num(0)))])));
      Stays(Viewed(wide, Loop(Length(R(wide)), [Add(R(List), new IrConvert(IrType.U8, At(wide)))])));
      Stays(Viewed(View, new IrDeclare(other, part), Loop(Length(R(other)), [Add(R(List), At(View))])));
    });
  }

  [TestCase(0, 1, IrBinaryOp.Less, true)]
  [TestCase(0, 2, IrBinaryOp.Less, false)]
  [TestCase(0, 1, IrBinaryOp.LessOrEqual, false)]
  public void OnlyALoopOverAllOfIt_IsOneAppend(int first, int by, IrBinaryOp op, bool isOne)
    => Assert.That(Text(Loop(new IrArrayLength(R(D)), [Add(R(List), At(D))], first, Next(I, Num(by)), op)), isOne ? Is.EqualTo(Tested) : Does.Contain("for i := ").And.Not.Contain("..."));

  [Test]
  public void AnyOtherPass_KeepsTheLoop() {
    var wide = L("w", IrType.List(IrType.I32));
    void Stays(string text) => Assert.That(text, Does.Contain("for ").And.Not.Contain("..."));
    Assert.Multiple(() => {
      Stays(Text(Loop(Add(R(List), At(D)), Add(R(S), At(D)))));
      Stays(Text(Loop(new IrDeclare(Element, At(D)), Add(R(List), R(Element)), new IrIf(Bin(IrBinaryOp.Equal, new IrConvert(IrType.I32, R(Element)), Num(0)), Block(new IrBreak()), null))));
      Stays(Text(new IrDeclare(Element, C(IrType.U8, 1)), Loop(new IrAssign(Element, At(D)), Add(R(List), R(Element)))));
      Stays(Text(Loop(new IrDeclare(Element, At(D)), Add(R(List), C(IrType.U8, 1)))));
      Stays(Text(Loop(Add(R(List), At(E)))));
      Stays(Text(Loop(Add(R(List), C(IrType.U8, 1)))));
      Stays(Text(Loop(Add(R(List), new IrArrayLoad(R(D), Num(0))))));
      Stays(Text(Loop(new IrIf(Bin(IrBinaryOp.Equal, new IrConvert(IrType.I32, At(D)), Num(0)), Block(Add(R(List), At(D))), null))));
      Stays(Text(Loop(Num(4), [Add(R(List), At(D))])));
      Stays(Text(new IrDeclare(wide, new IrCollection(IrCollectionOp.ListNew, wide.Type, [])), Loop(Add(R(wide), new IrConvert(IrType.I32, At(D))))));
      Stays(Text(new IrDeclare(I, Num(0)), new IrFor(Bin(IrBinaryOp.Less, R(I), new IrArrayLength(R(D))), Block(Add(R(List), At(D))), Block(Next(I, Num(1)))), Add(R(List), new IrConvert(IrType.U8, R(I)))));
      Stays(Text(Loop(Count(R(List)), [Add(R(List), Get(R(List), R(I)))])));
      Stays(Text(new IrForEachCollection(R(List), EnumerationMode.Live, Element, null, Block(Add(R(List), R(Element))))));
    });
  }

  [Test]
  public void AListMadeInTheFunction_NeedsNoTest() {
    var own = L("l2", Buffer);
    var loop = Loop(Add(R(own), At(D)));
    var closure = L("c", IrType.Function(IrType.I32));
    var each = L("m", IrType.List(Buffer));
    var positive = Bin(IrBinaryOp.Greater, new IrArrayLength(R(E)), Num(0));
    var lambda = new IrLambda(closure.Type, [own], [], [], Block(new IrReturn(Count(R(own)))));
    void Bare(string text) => Assert.That(text, Does.Contain("\nl2 = append(l2, d...)").And.Not.Contain("if len(d) > 0"));
    void Checked(string text, string declared = "") => Assert.That(text, Does.Contain($"if len(d) > 0 {{\n{declared}\t*l2 = append(*l2, d...)\n}}"));
    Assert.Multiple(() => {
      Bare(Text(new IrDeclare(own, Made()), loop));
      Bare(Text(new IrDeclare(own, Made(C(IrType.U8, 1))), new IrIf(positive, Block(new IrAssign(own, Made())), null), loop));
      Bare(Text(new IrDeclare(own, new IrCollection(IrCollectionOp.ListFromArray, Buffer, [R(E)])), loop));
      Checked(Text(new IrDeclare(own, R(S)), loop));
      Checked(Text(new IrDeclare(own, null), loop), "\tvar l2 *[]uint8\n");
      Checked(Text(new IrDeclare(own, Made()), new IrAssign(own, R(S)), loop));
      Checked(Text(new IrDeclare(own, Made()), new IrExprStmt(new IrBind(own, R(S))), loop));
      Bare(Text(new IrDeclare(own, Made()), new IrDeclare(closure, lambda), loop, new IrExprStmt(new IrInvoke(IrType.I32, R(closure), []))));
      Checked(Text(new IrDeclare(each, new IrCollection(IrCollectionOp.ListNew, each.Type, [])), new IrForEachCollection(R(each), EnumerationMode.Live, own, null, Block(new IrAssign(own, Made()), loop))
        ).Replace("\n\t", "\n", StringComparison.Ordinal));
    });
  }

  private const string Feed = "public void Feed(byte[] d) { for (var i = 0; i < d.Length; i++) this.L.Add(d[i]); }";

  [TestCase("public class C { public System.Collections.Generic.List<byte> L = new(); " + Feed + " }", true, TestName = "Go append: every constructor makes the list")]
  [TestCase("public class C { public System.Collections.Generic.List<byte> L; public C() { this.L = new(); } " + Feed + " public void Reset() { this.L = new(); } }", true, TestName = "Go append: a method makes another list")]
  [TestCase("public class C { public System.Collections.Generic.List<byte> L; " + Feed + " }", false, TestName = "Go append: no constructor makes the list")]
  [TestCase("public class C { public System.Collections.Generic.List<byte> L; public C() { this.L = new(); } public C(int n) { } " + Feed + " }", false, TestName = "Go append: one constructor makes none")]
  [TestCase("public class C { public System.Collections.Generic.List<byte> L = new(); " + Feed + " public void Take(System.Collections.Generic.List<byte> l) { this.L = l; } }", false, TestName = "Go append: a caller gives the list")]
  public void AListInAField_NeedsNoTestWhereItIsAlwaysMade(string source, bool isMade) {
    var text = CSharp(source + " public static class S { public static int F(byte[] d) { var c = new C(); c.Feed(d); return c.L.Count; } }");
    Assert.That(text, Does.Contain("*c.L = append(*c.L, d...)"));
    Assert.That(text.Contains("if len(d) > 0 {", StringComparison.Ordinal), Is.EqualTo(!isMade), text);
  }

  [Test]
  public void AListOfAnotherObject_IsTested()
    => Assert.That(CSharp("public class C { public System.Collections.Generic.List<byte> L = new(); } public static class S { public static void F(C c, byte[] d) { for (var i = 0; i < d.Length; i++) c.L.Add(d[i]); } }"),
      Does.Contain("if len(d) > 0 {\n\t\t*c.L = append(*c.L, d...)\n\t}"));

  [Test]
  public void AnArrayThatMayBeNull_IsStillChecked() {
    const string Made = "public static class S { static byte[] Make(int n) { if (n == 0) return null; return new byte[n]; } public static int F(int n) { var d = Make(n); var l = new System.Collections.Generic.List<byte>(); for (var i = 0; i < d.Length; i++) l.Add(d[i]); return l.Count; } }";
    const string Given = "public static class S { static byte[] Make(int n) { if (n == 0) return null; return new byte[n]; } public static void F(int n, System.Collections.Generic.List<byte> l) { var d = Make(n); for (var i = 0; i < d.Length; i++) l.Add(d[i]); } }";
    Assert.Multiple(() => {
      Assert.That(CSharp(Made), Does.Contain("l = append(l, plyNotNilUint8s(d)...)"));
      Assert.That(CSharp(Given), Does.Contain("if len(plyNotNilUint8s(d)) > 0 {\n\t\t" + One));
    });
  }

}
