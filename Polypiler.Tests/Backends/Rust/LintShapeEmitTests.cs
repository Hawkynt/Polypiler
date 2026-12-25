using NUnit.Framework;
using Polypiler.Backends.Testing;
using Polypiler.Core.Backends.Rust.Printing;
using Polypiler.Core.Backends.Rust.Syntax;
using Polypiler.Core.Frontends.JavaScript;

namespace Polypiler.Tests.Backends.Rust;

/// <summary>
/// The shapes of the finished tree clippy warns about, written its way (#2897): each rule on the shape it rewrites, on
/// the nearest shape it leaves alone, and the accessor of a field whose name starts with <c>_</c>.
/// </summary>
[TestFixture]
public sealed class LintShapeEmitTests {

  private static string Shaped(RsBlock body) => RustPrinter.Print(((RsFunction)RustLintShapes.Run(new RsFile([], [], [new RsFunction("f", "", [], null, body)])).Items[0]));

  private static RsBlock Tail(RsExpression tail) => new([], tail);

  [TestCase("max", "2i32", "0", "2i32")]
  [TestCase("min", "2i32", "0", "0i32")]
  [TestCase("max", "0", "22i32", "22i32")]
  [TestCase("min", "7u8", "7u8", "7u8")]
  public void MinimumOrMaximumOfTwoLiterals_IsTheOne(string name, string left, string right, string expected)
    => Assert.That(Shaped(Tail(new RsMethodCall(new RsLiteral(left), name, [new RsLiteral(right)]))), Does.Contain("    " + expected + "\n"));

  [TestCase("2i32", "x")]
  [TestCase("2i32", "1u8")]
  [TestCase("0x10", "0")]
  [TestCase("2.0", "0.0")]
  public void MinimumOrMaximumOfAnythingElse_IsKept(string left, string right) {
    RsExpression argument = char.IsAsciiLetter(right[0]) ? new RsPath(right) : new RsLiteral(right);
    Assert.That(Shaped(Tail(new RsMethodCall(new RsLiteral(left), "max", [argument]))), Does.Contain(".max("));
  }

  [Test]
  public void ElseIfWithTheSameBlock_JoinsTheConditions() {
    var same = Tail(new RsCall(new RsPath("make"), []));
    var chain = new RsIf(new RsPath("a"), same, new RsIf(new RsBinary(new RsPath("b"), "..", new RsPath("c")), same, new RsBlockExpression(Tail(new RsLiteral("1")))));
    var text = Shaped(Tail(chain));
    Assert.That(text, Does.Contain("if a || (b .. c) {"), text);
    Assert.That(text, Does.Not.Contain("else if"), text);
  }

  [Test]
  public void ElseIfWithAnotherBlock_IsKept() {
    var chain = new RsIf(new RsPath("a"), Tail(new RsLiteral("1")), new RsIf(new RsPath("b"), Tail(new RsLiteral("2")), null));
    Assert.That(Shaped(new RsBlock([new RsExpressionStatement(chain)], null)), Does.Contain("} else if b {"));
  }

  [Test]
  public void EmptyIf_IsItsCallOrNothing() {
    var call = new RsExpressionStatement(new RsIf(new RsMethodCall(new RsPath("t"), "is_x", []), RsBlock.Empty, null));
    var pure = new RsExpressionStatement(new RsIf(new RsBinary(new RsPath("a"), "==", new RsLiteral("1")), RsBlock.Empty, null));
    var trapping = new RsExpressionStatement(new RsIf(new RsBinary(new RsBinary(new RsPath("a"), "+", new RsLiteral("1")), "==", new RsLiteral("1")), RsBlock.Empty, null));
    var text = Shaped(new RsBlock([call, pure, trapping], null));
    Assert.That(text, Does.Contain("    t.is_x();\n"), text);
    Assert.That(text, Does.Not.Contain("a == 1 {"), text);
    Assert.That(text, Does.Contain("if a + 1 == 1 {}"), text);
  }

  [Test]
  public void ReferenceAsAStatement_IsTheExpression() {
    var referenced = new RsExpressionStatement(new RsReference(true, new RsMethodCall(new RsPath("held"), "fill", [new RsLiteral("0")])));
    var receiver = new RsExpressionStatement(new RsMethodCall(new RsReference(true, new RsPath("kept")), "fill", [new RsLiteral("1")]));
    var text = Shaped(new RsBlock([referenced, receiver], null));
    Assert.That(text, Does.Contain("    held.fill(0);\n"), text);
    Assert.That(text, Does.Contain("    kept.fill(1);\n"), text);
  }

  [Test]
  public void BorrowedReceiverAndDoubleCopy_AreTheValueAndOneCopy() {
    var copied = new RsMethodCall(new RsMethodCall(new RsParenthesized(new RsReference(false, new RsMethodCall(new RsPath("p"), "borrow", []))), "to_vec", []), "to_vec", []);
    var length = new RsMethodCall(new RsReference(false, new RsPath("q")), "len", []);
    var text = Shaped(new RsBlock([new RsLet("a", false, null, copied), new RsLet("b", false, null, length)], null));
    Assert.That(text, Does.Contain("let a = p.borrow().to_vec();"), text);
    Assert.That(text, Does.Contain("let b = q.len();"), text);
  }

  [Test]
  public void MutableBorrowedReceiver_IsKept()
    => Assert.That(Shaped(Tail(new RsMethodCall(new RsParenthesized(new RsReference(true, new RsPath("p"))), "len", []))), Does.Contain("(&mut p).len()"));

  [Test]
  public void CopyOfASliceBorrowedForACall_IsTheSlice() {
    var slice = new RsIndex(new RsPath("hex"), new RsCall(new RsPath("ply_range"), [new RsLiteral("0"), new RsLiteral("2"), new RsLiteral("4")]));
    var whole = new RsIndex(new RsPath("hex"), new RsLiteral("0"));
    var call = new RsCall(new RsPath("parse"), [new RsReference(false, new RsMethodCall(slice, "to_vec", [])), new RsReference(false, new RsMethodCall(whole, "to_vec", []))]);
    var text = Shaped(Tail(call));
    Assert.That(text, Does.Contain("parse(&hex[ply_range(0, 2, 4)], &hex[0].to_vec())"), text);
  }

  [Test]
  public void AccessorOfAFieldWithAnUnderscore_IsSnakeCase() {
    var text = RustCrates.ModuleText(RustCrates.Emit(JavaScriptFrontend.Import("key.mjs", "class B { constructor() { this._key = 1; } }\nclass C extends B { constructor() { super(); this.n = 2; } }\n/** @param {B} o @returns {number} */\nfunction g(o) { return o._key; }\n/** @returns {number} */\nexport function f() { return g(new C()) + g(new B()); }").Module!));
    Assert.That(text, Does.Contain("fn field_key(&self)"), text);
    Assert.That(text, Does.Not.Contain("field__key"), text);
  }

  [Test]
  public void AccessorOfAFieldWhoseTrimmedNameIsTaken_KeepsItsName() {
    var text = RustCrates.ModuleText(RustCrates.Emit(JavaScriptFrontend.Import("key.mjs", "class B { constructor() { this._key = 1; this.key = 3; } }\nclass C extends B { constructor() { super(); this.n = 2; } }\n/** @param {B} o @returns {number} */\nfunction g(o) { return o._key + o.key; }\n/** @returns {number} */\nexport function f() { return g(new C()) + g(new B()); }").Module!));
    Assert.That(text, Does.Contain("fn field__key(&self)"), text);
    Assert.That(text, Does.Contain("fn field_key(&self)"), text);
  }


  private static string Translated(string source) => RustCrates.ModuleText(RustCrates.Emit(JavaScriptFrontend.Import("self.mjs", source).Module!));

  /// <summary>A parameter given itself, the default of a value that is never undefined (OpCodes.CreateArray), is no assignment: no rebinding, no store (#2897).</summary>
  [Test]
  public void ParameterGivenItself_IsNoAssignment() {
    var text = Translated("/** @param {uint32} n @param {uint8} value @returns {uint8[]} */\nexport function fill(n, value) {\n  value = value !== undefined ? value : 0;\n  const a = new Array(n);\n  for (let i = 0; i < n; ++i) a[i] = value;\n  return a;\n}");
    Assert.That(text, Does.Not.Contain("let mut value"), text);
    Assert.That(text, Does.Not.Contain("value = "), text);
  }

  /// <summary>A local given itself in a branch the condition always takes goes, through two such conditions and in a nested block too.</summary>
  [TestCase("x = true ? x : 0;")]
  [TestCase("x = true ? (false ? 0 : x) : 0;")]
  [TestCase("x = !false ? x : 0;")]
  [TestCase("x = !!true ? x : 0;")]
  [TestCase("if (n > 1) { x = true ? x : 0; }")]
  [TestCase("for (let i = 0; i < n; ++i) { x = true ? x : 0; }")]
  public void LocalGivenItself_IsNoAssignment(string statement) {
    var text = Translated("/** @param {int32} n @returns {int32} */\nexport function f(n) {\n  let x = n + 1;\n  " + statement + "\n  return x;\n}");
    Assert.That(text, Does.Not.Contain("x = if"), text);
    Assert.That(text, Does.Not.Contain("let mut x"), text);
  }

  /// <summary>The nearest shapes stay: the other branch, another variable, a value made of the variable, a condition that is no constant.</summary>
  [TestCase("x = false ? x : 0;")]
  [TestCase("x = !true ? x : 0;")]
  [TestCase("x = n;")]
  [TestCase("x = x + 1;")]
  [TestCase("x = n > 2 ? x : 0;")]
  public void LocalGivenAnythingElse_IsKept(string statement) {
    var text = Translated("/** @param {int32} n @returns {int32} */\nexport function f(n) {\n  let x = n + 1;\n  " + statement + "\n  return x;\n}");
    Assert.That(text, Does.Contain("let mut x"), text);
  }
}
