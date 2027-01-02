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

  /// <summary>A copy of a view borrowed for a call is the view, which is a slice already (pbkdf1, #2897).</summary>
  [TestCase("ply_view", "parse(ply_view(&input, 0, 4), &ply_other(&input).to_vec())")]
  [TestCase("ply_view_from", "parse(ply_view_from(&input, 0, 4), &ply_other(&input).to_vec())")]
  public void CopyOfAViewBorrowedForACall_IsTheView(string helper, string expected) {
    RsExpression View(string name) => new RsCall(new RsPath(name), [new RsReference(false, new RsPath("input")), new RsLiteral("0"), new RsLiteral("4")]);
    var other = new RsCall(new RsPath("ply_other"), [new RsReference(false, new RsPath("input"))]);
    var call = new RsCall(new RsPath("parse"), [new RsReference(false, new RsMethodCall(View(helper), "to_vec", [])), new RsReference(false, new RsMethodCall(other, "to_vec", []))]);
    Assert.That(Shaped(Tail(call)), Does.Contain(expected));
  }

  /// <summary>
  /// The minimum of the largest value of a type and anything is that thing, the maximum of the smallest one too, which the
  /// default end of a slice gives (<c>unnecessary_min_or_max</c>, pbkdf1, #2897); a bound of no such value is kept.
  /// </summary>
  [TestCase("2147483647i32", "min", "n")]
  [TestCase("255u8", "min", "n")]
  [TestCase("0u32", "max", "n")]
  [TestCase("2147483646i32", "min", "2147483646i32.min(n)")]
  [TestCase("0i32", "max", "0i32.max(n)")]
  [TestCase("0i32", "min", "0i32.min(n)")]
  [TestCase("2147483647", "min", "2147483647.min(n)")]
  public void BoundOfTheTypeAgainstAnything_IsThatThing(string bound, string name, string expected)
    => Assert.That(Shaped(Tail(new RsMethodCall(new RsLiteral(bound), name, [new RsPath("n")]))), Does.Contain("    " + expected + "\n"));

  /// <summary>
  /// What a bound of its type leaves is in parentheses where it binds looser than what takes it, and bare where any
  /// expression may stand: <c>0u32.max(a | b) &amp; 6</c> is <c>(a | b) &amp; 6</c> (#2897).
  /// </summary>
  [Test]
  public void OperandABoundLeaves_KeepsItsPlaceInTheExpressionAround() {
    RsExpression Bounded() => new RsMethodCall(new RsLiteral("0u32"), "max", [new RsBinary(new RsPath("a"), "|", new RsPath("b"))]);
    var text = Shaped(new RsBlock([
      new RsLet("masked", false, null, new RsBinary(Bounded(), "&", new RsLiteral("6"))),
      new RsLet("called", false, null, new RsMethodCall(Bounded(), "count_ones", [])),
      new RsLet("cast", false, null, new RsCast(Bounded(), "u64")),
      new RsLet("alone", false, null, Bounded()),
      new RsLet("handed", false, null, new RsCall(new RsPath("g"), [Bounded()]))], Bounded()));
    Assert.That(text, Does.Contain("    let masked = (a | b) & 6;\n    let called = (a | b).count_ones();\n    let cast = (a | b) as u64;\n    let alone = a | b;\n    let handed = g(a | b);\n    a | b\n"), text);
  }

  /// <summary>A literal and a choice take their type from the bound, so the call stays: <c>(-1).max(x)</c> has none.</summary>
  [Test]
  public void OperandWithoutATypeOfItsOwn_KeepsTheBound() {
    var choice = new RsIf(new RsPath("c"), Tail(new RsLiteral("1")), new RsBlockExpression(Tail(new RsLiteral("2"))));
    Assert.That(Shaped(Tail(new RsMethodCall(new RsLiteral("2147483647i32"), "min", [new RsLiteral("-1")]))), Does.Contain("2147483647i32.min(-1)"));
    Assert.That(Shaped(Tail(new RsMethodCall(new RsLiteral("2147483647i32"), "min", [choice]))), Does.Contain("2147483647i32.min(if c { 1 } else { 2 })"));
  }

  /// <summary>
  /// The copy stays where the call may write what it was made of (#2897): another argument that lends or hands on the
  /// same variable to be written. An argument that only reads the variable, its length or another one leaves the slice.
  /// </summary>
  [TestCase("&mut a", true)]
  [TestCase("a", true)]
  [TestCase("ply_view_mut(&mut a, 0, 2)", true)]
  [TestCase("&g(&mut a)", true)]
  [TestCase("&a", false)]
  [TestCase("&mut b", false)]
  [TestCase("a.len()", false)]
  [TestCase("n", false)]
  public void CopyOfWhatTheCallMayWrite_IsKept(string other, bool kept) {
    RsExpression[] sources = [
      new RsIndex(new RsPath("a"), new RsCall(new RsPath("ply_range"), [new RsLiteral("0"), new RsPath("n"), new RsLiteral("4")])),
      new RsCall(new RsPath("ply_view"), [new RsReference(false, new RsPath("a")), new RsLiteral("0"), new RsPath("n")])
    ];
    foreach (var source in sources) {
      var text = Shaped(Tail(new RsCall(new RsPath("put"), [new RsReference(false, new RsMethodCall(source, "to_vec", [])), Other(other)])));
      Assert.That(text.Contains(".to_vec()", System.StringComparison.Ordinal), Is.EqualTo(kept), text);
    }

    static RsExpression Other(string text) {
      RsExpression Lent() => new RsReference(true, new RsPath("a"));
      return text switch {
        "&mut a" => Lent(),
        "&mut b" => new RsReference(true, new RsPath("b")),
        "&a" => new RsReference(false, new RsPath("a")),
        "&g(&mut a)" => new RsReference(false, new RsCall(new RsPath("g"), [Lent()])),
        "ply_view_mut(&mut a, 0, 2)" => new RsCall(new RsPath("ply_view_mut"), [Lent(), new RsLiteral("0"), new RsLiteral("2")]),
        "a.len()" => new RsMethodCall(new RsPath("a"), "len", []),
        _ => new RsPath(text)
      };
    }
  }

  /// <summary>A slice handed on in an option is weighed against the other arguments of the call that takes the option.</summary>
  [TestCase("a", "put(Some(&a[0..2].to_vec()), &mut a)")]
  [TestCase("b", "put(Some(&a[0..2]), &mut b)")]
  public void CopyInAnOption_IsWeighedWithTheCallAround(string written, string expected) {
    var copy = new RsReference(false, new RsMethodCall(new RsIndex(new RsPath("a"), new RsRange(new RsLiteral("0"), new RsLiteral("2"), false)), "to_vec", []));
    Assert.That(Shaped(Tail(new RsCall(new RsPath("put"), [new RsCall(new RsPath("Some"), [copy]), new RsReference(true, new RsPath(written))]))), Does.Contain(expected));
  }

  /// <summary>
  /// A slice handed on dereferenced, <c>*ply_non_null(&amp;key)</c> of an <c>Option&lt;&amp;[u8]&gt;</c>, is handed on as the
  /// reference to it, which Rust dereferences (<c>explicit_auto_deref</c>, siphash, #2897); any other dereference is kept.
  /// </summary>
  [Test]
  public void DereferencedSliceHandedToAView_IsTheReference() {
    RsExpression Key() => new RsUnary("*", new RsCall(new RsPath("ply_non_null"), [new RsReference(false, new RsPath("key"))]));
    var text = Shaped(new RsBlock([
      new RsExpressionStatement(new RsCall(new RsPath("ply_view"), [Key(), new RsLiteral("0"), new RsLiteral("4")])),
      new RsExpressionStatement(new RsCall(new RsPath("ply_view_from"), [Key(), new RsLiteral("0")])),
      new RsExpressionStatement(new RsCall(new RsPath("other"), [Key()])),
      new RsExpressionStatement(new RsCall(new RsPath("ply_view"), [new RsUnary("*", new RsPath("key")), new RsLiteral("0"), new RsLiteral("4")]))], null));
    Assert.That(text, Does.Contain("    ply_view(ply_non_null(&key), 0, 4);\n    ply_view_from(ply_non_null(&key), 0);\n    other(*ply_non_null(&key));\n    ply_view(*key, 0, 4);\n"), text);
  }

  /// <summary>
  /// A test for None that returns None is the <c>?</c> of what it tests (<c>question_mark</c>, luby-transform-enhanced,
  /// #2897): of a value a call makes itself, of a place, a cell's guard among them, by reference; a test that does anything else is kept.
  /// </summary>
  [Test]
  public void ReturnOfNoneWhereSomethingIsNone_IsTheTry() {
    RsStatement Test(RsExpression tested, RsBlock then, RsExpression? otherwise = null)
      => new RsExpressionStatement(new RsIf(new RsMethodCall(tested, "is_none", []), then, otherwise));
    var none = new RsBlock([new RsExpressionStatement(new RsReturn(new RsPath("None")))], null);
    var tail = new RsBlock([], new RsReturn(new RsPath("None")));
    var call = new RsMethodCall(new RsMethodCall(new RsField(new RsPath("this"), "graph"), "borrow", []), "clone", []);
    var text = Shaped(new RsBlock([
      Test(call, none),
      Test(new RsPath("key"), tail),
      Test(new RsMethodCall(new RsField(new RsPath("this"), "rows"), "borrow", []), none),
      Test(new RsCall(new RsPath("ply_slot"), [new RsPath("rows")]), none),
      Test(new RsCall(new RsPath("find"), [new RsPath("rows")]), none),
      Test(new RsPath("a"), new RsBlock([new RsExpressionStatement(new RsReturn(new RsPath("Some(1)")))], null)),
      Test(new RsPath("b"), none, new RsBlockExpression(Tail(new RsLiteral("1")))),
      Test(new RsPath("c"), new RsBlock([new RsExpressionStatement(new RsCall(new RsPath("g"), [])), new RsExpressionStatement(new RsReturn(new RsPath("None")))], null))], null));
    Assert.That(text, Does.Contain("    this.graph.borrow().clone()?;\n    key.as_ref()?;\n    this.rows.borrow().as_ref()?;\n    ply_slot(rows).as_ref()?;\n    find(rows)?;\n    if a.is_none() {\n"), text);
    Assert.That(text, Does.Contain("if b.is_none() {"), text);
    Assert.That(text, Does.Contain("if c.is_none() {"), text);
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

  private static RsExpression CopyOf(RsExpression source) => new RsReference(false, new RsMethodCall(source, "to_vec", []));

  private static RsExpression Part(string name) => new RsIndex(new RsPath(name), new RsCall(new RsPath("ply_range"), [new RsPath("i"), new RsLiteral("1"), new RsMethodCall(new RsPath(name), "len", [])]));

  /// <summary>A part of a string appended to another one is the slice (base64, #4814); appended to itself, or the whole, it is as it was.</summary>
  [Test]
  public void CopyAppended_IsTheSliceUnlessItIsAppendedToItself() {
    RsStatement Append(RsExpression target, RsExpression source) => new RsExpressionStatement(new RsMethodCall(target, "extend_from_slice", [CopyOf(source)]));
    var view = new RsCall(new RsPath("ply_view"), [new RsReference(false, new RsPath("s")), new RsLiteral("0"), new RsLiteral("4")]);
    var text = Shaped(new RsBlock([
      Append(new RsPath("o"), Part("s")),
      Append(new RsPath("o"), view),
      Append(new RsPath("s"), Part("s")),
      Append(new RsField(new RsPath("s"), "text"), Part("s")),
      Append(new RsPath("o"), new RsPath("s"))], null));
    Assert.That(text, Does.Contain("    o.extend_from_slice(&s[ply_range(i, 1, s.len())]);\n    o.extend_from_slice(ply_view(&s, 0, 4));\n"), text);
    Assert.That(text, Does.Contain("    s.extend_from_slice(&s[ply_range(i, 1, s.len())].to_vec());\n"), text);
    Assert.That(text, Does.Contain("    s.text\n        .extend_from_slice(&s[ply_range(i, 1, s.len())].to_vec());\n"), text);
    Assert.That(text, Does.Contain("    o.extend_from_slice(&s.to_vec());\n"), text);
  }

  /// <summary>An array is joined where it is (base64, #4814), unless the separator may write it.</summary>
  [TestCase("sep", false, "    parts.join(sep)\n")]
  [TestCase("parts", false, "    parts.join(&parts)\n")]
  [TestCase("parts", true, "    (&parts.to_vec()).join(&mut parts)\n")]
  public void CopyJoined_IsTheArrayUnlessTheSeparatorMayWriteIt(string separator, bool mutable, string expected) {
    RsExpression given = separator == "parts" ? new RsReference(mutable, new RsPath(separator)) : new RsPath(separator);
    Assert.That(Shaped(Tail(new RsMethodCall(new RsParenthesized(CopyOf(new RsPath("parts"))), "join", [given]))), Does.Contain(expected));
  }

  [Test]
  public void CopyJoinedWithoutABorrow_IsTheArray()
    => Assert.That(Shaped(Tail(new RsMethodCall(new RsMethodCall(new RsPath("parts"), "to_vec", []), "join", [new RsPath("sep")]))), Does.Contain("    parts.join(sep)\n"));

  /// <summary>A list of elements borrowed for a call needs no vector (kalynawrap, #4814), whatever else the call takes.</summary>
  [Test]
  public void ElementsCopiedForACall_AreTheBorrowedList() {
    var elements = new RsArray([new RsIndex(new RsPath("rw"), new RsLiteral("0")), new RsIndex(new RsPath("rw"), new RsLiteral("1"))]);
    var text = Shaped(Tail(new RsCall(new RsPath("add_key"), [CopyOf(elements), new RsReference(true, new RsPath("rw"))])));
    Assert.That(text, Does.Contain("    add_key(&[rw[0], rw[1]], &mut rw)\n"), text);
    var repeated = new RsArray([new RsPath("x")]) { Count = new RsPath("N") };
    Assert.That(Shaped(Tail(new RsCall(new RsPath("add_key"), [CopyOf(repeated)]))), Does.Contain("    add_key(&[x; N].to_vec())\n"));
  }

  /// <summary>A choice by two integer literals, the default start of a slice, is the branch it takes (<c>eq_op</c>, pem, #4814).</summary>
  [TestCase("0i32", "<", "0", "b")]
  [TestCase("-2i32", "<", "0", "a")]
  [TestCase("1i32", "<", "0", "b")]
  [TestCase("0", "<=", "0i32", "a")]
  [TestCase("1", ">", "0", "a")]
  [TestCase("0", ">=", "1", "b")]
  [TestCase("7u8", "==", "7u8", "a")]
  [TestCase("7u8", "!=", "7u8", "b")]
  public void ChoiceByTwoLiterals_IsItsBranch(string left, string comparison, string right, string expected)
    => Assert.That(Shaped(Tail(Choice(left, comparison, right, new RsPath("a"), new RsPath("b")))), Does.Contain("    " + expected + "\n").And.Not.Contain("if "));

  /// <summary>Literals of two types or of no integer type, another operator, a branch that calls a function or has no type of its own: the choice stays.</summary>
  [TestCase("0i32", "<", "0u8", "a", "b")]
  [TestCase("0.0", "<", "0.0", "a", "b")]
  [TestCase("-x", "<", "0", "a", "b")]
  [TestCase("0", "&", "0", "a", "b")]
  [TestCase("0", "<", "0", "a", "1")]
  [TestCase("0", "<", "0", "g()", "b")]
  public void ChoiceByAnythingElse_IsKept(string left, string comparison, string right, string first, string second) {
    static RsExpression Branch(string text) => text == "g()" ? new RsCall(new RsPath("g"), []) : char.IsAsciiDigit(text[0]) ? new RsLiteral(text) : new RsPath(text);
    Assert.That(Shaped(Tail(Choice(left, comparison, right, Branch(first), Branch(second)))), Does.Contain("if "));
  }

  [Test]
  public void ChoiceWithStatementsOrWithoutAnElse_IsKept() {
    var condition = new RsBinary(new RsLiteral("0i32"), "<", new RsLiteral("0"));
    var block = new RsBlock([new RsLet("t", false, null, new RsPath("a"))], new RsPath("t"));
    Assert.That(Shaped(Tail(new RsIf(condition, block, new RsBlockExpression(Tail(new RsPath("b")))))), Does.Contain("if 0i32 < 0 {"));
    Assert.That(Shaped(Tail(new RsIf(condition, Tail(new RsPath("a")), new RsBlockExpression(block)))), Does.Contain("if 0i32 < 0 {"));
    Assert.That(Shaped(new RsBlock([new RsExpressionStatement(new RsIf(condition, Tail(new RsPath("a")), null))], null)), Does.Contain("if 0i32 < 0 {"));
  }

  /// <summary>The branch keeps its place in the expression around it: in parentheses where it binds looser.</summary>
  [Test]
  public void BranchTaken_KeepsItsPlaceInTheExpressionAround() {
    var choice = Choice("0i32", "<", "0", new RsPath("a"), new RsBinary(new RsPath("b"), "|", new RsPath("c")));
    var text = Shaped(new RsBlock([new RsLet("masked", false, null, new RsBinary(choice, "&", new RsLiteral("6"))), new RsLet("alone", false, null, choice)], null));
    Assert.That(text, Does.Contain("    let masked = (b | c) & 6;\n    let alone = b | c;\n"), text);
  }

  private static RsIf Choice(string left, string comparison, string right, RsExpression then, RsExpression otherwise)
    => new(new RsBinary(new RsLiteral(left), comparison, new RsLiteral(right)), Tail(then), new RsBlockExpression(Tail(otherwise)));

}
