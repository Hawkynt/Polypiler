using System;
using System.Linq;
using NUnit.Framework;
using Polypiler.Core.Backends.Rust.Printing;
using Polypiler.Core.Backends.Rust.Syntax;

namespace Polypiler.Tests.Backends.Rust;

/// <summary>
/// The printer's rules one kind of node at a time, beyond what the emitted fixtures reach: documentation
/// lines, signatures too long for a line, every expression that cannot be flat inside one that could,
/// the forms rustfmt gives a broken assignment, break and argument list, the precedence table, and a
/// node the printer does not know. The texts of whole forms are what rustfmt 1.99 writes for them.
/// </summary>
[TestFixture]
public sealed class RustPrinterLayoutTests {

  private static RsPath P(string name) => new(name);

  private static RsLiteral L(string text) => new(text);

  /// <summary>A block expression with a statement, which never stands on one line.</summary>
  private static RsBlockExpression Block() => new(new RsBlock([new RsLet("z", false, null, L("1"))], P("z")));

  private static string Body(params RsStatement[] statements) => RustPrinter.Print(new RsFunction("f", "", [], null, new RsBlock(statements, null)));

  private sealed record UnknownItem : RsItem;

  private sealed record UnknownStatement : RsStatement;

  private sealed record UnknownExpression : RsExpression;

  [Test]
  public void EmptyDocumentationLines_HaveNoTrailingSpace() {
    var file = new RsFile(["Title.", ""], [], [new RsConst("C", "", "u32", L("1")) { Docs = ["", "One."] }]);
    Assert.That(RustPrinter.Print(file), Is.EqualTo("//! Title.\n//!\n\n///\n/// One.\nconst C: u32 = 1;\n"));
  }

  [Test]
  public void EmptyBody_IsBraces_AlsoAfterABrokenSignature() {
    Assert.That(RustPrinter.Print(new RsFunction("f", "", [], null, RsBlock.Empty)), Is.EqualTo("fn f() {}\n"));
    var parameters = Enumerable.Range(0, 6).Select(index => new RsParameter("parameter_" + index, "u64")).ToList();
    Assert.That(RustPrinter.Print(new RsFunction("f", "pub", parameters, "u64", RsBlock.Empty)),
      Is.EqualTo("pub fn f(\n" + string.Concat(parameters.Select(parameter => $"    {parameter.Name}: u64,\n")) + ") -> u64 {}\n"));
  }

  [Test]
  public void Closure_KeepsABodyOnItsLine_ElseBreaksItAsRustfmtDoes() {
    var wide = Enumerable.Range(0, 12).Select(index => (RsExpression)P("value_" + index)).Aggregate((left, right) => new RsBinary(left, "+", right));
    var text = Body(
      new RsLet("a", false, null, new RsClosure(false, [new RsParameter("v", "i32")], P("v"))),
      new RsLet("b", false, null, new RsClosure(true, [], wide)),
      new RsLet("c", false, null, new RsClosure(true, [], new RsMatch(P("v"), [new RsMatchArm(["_"], wide)]))),
      new RsLet("d", false, null, new RsClosure(true, [], Block())),
      new RsItemStatement(new RsFunction("g", "", [], null, RsBlock.Empty)));
    Assert.That(text, Does.Contain("    let a = |v: i32| v;\n"));
    Assert.That(text, Does.Contain("    let b = move || {\n        value_0\n            + value_1"));
    Assert.That(text, Does.Contain("    let c = move || match v {\n"));
    Assert.That(text, Does.Contain("    let d = move || {\n        let z = 1;\n        z\n    };\n"));
    Assert.That(text, Does.Contain("    fn g() {}\n}"));
  }

  [Test]
  public void CallOfACallOverSeveralLines_TakesItsArgumentsOnTheLastLine() {
    var callee = new RsCall(P("compose"), [new RsCall(P("Rc::new"), [new RsClosure(false, [new RsParameter("v", "i32")], new RsMethodCall(P("v"), "wrapping_add", [L("1")]))]),
      new RsCall(P("Rc::new"), [new RsClosure(false, [new RsParameter("v", "i32")], new RsMethodCall(P("v"), "wrapping_mul", [L("3")]))])]);
    Assert.That(Body(new RsExpressionStatement(new RsCall(callee, [P("x")]))), Is.EqualTo(
      "fn f() {\n    compose(\n        Rc::new(|v: i32| v.wrapping_add(1)),\n        Rc::new(|v: i32| v.wrapping_mul(3)),\n    )(x);\n}\n"));
  }

  [Test]
  public void ExpressionThatCannotBeFlat_IsBrokenAlsoAlone()
    => Assert.That(RustPrinter.Print(Block()), Is.EqualTo("{\n    let z = 1;\n    z\n}"));

  [Test]
  public void NodeInsideAFlatForm_ThatIsNoFlat_BreaksTheForm() {
    var text = Body(
      new RsLet("a", false, null, new RsUnary("-", Block())),
      new RsLet("b", false, null, new RsBinary(Block(), "+", L("1"))),
      new RsLet("c", false, null, new RsIndex(P("T"), Block())),
      new RsLet("d", false, null, new RsArray([L("1"), Block()])),
      new RsLet("e", false, null, new RsIf(Block(), new RsBlock([], L("1")), new RsBlockExpression(new RsBlock([], L("2"))))),
      new RsExpressionStatement(new RsAssign(P("a"), "=", Block())),
      new RsExpressionStatement(new RsReturn(Block())),
      new RsExpressionStatement(new RsLoop("l", new RsBlock([new RsExpressionStatement(new RsBreak("l", Block()))], null))),
      new RsExpressionStatement(new RsFor(null, "i", new RsRange(L("0"), Block(), false), RsBlock.Empty)));
    Assert.That(text, Does.Contain("let a = -{\n        let z = 1;\n        z\n    };"));
    Assert.That(text, Does.Contain("let b = {\n        let z = 1;\n        z\n    }"));
    Assert.That(text, Does.Contain("let c = T[{\n        let z = 1;\n        z\n    }];"));
    Assert.That(text, Does.Contain("let d = [\n        1,\n        {\n            let z = 1;\n            z\n        },\n    ];"));
    Assert.That(text, Does.Contain("let e = if {\n        let z = 1;\n        z\n    } {\n        1\n    } else {\n        2\n    };"));
    Assert.That(text, Does.Contain("a = {\n        let z = 1;\n        z\n    };"));
    Assert.That(text, Does.Contain("return {\n        let z = 1;\n        z\n    };"));
    Assert.That(text, Does.Contain("break 'l {\n            let z = 1;\n            z\n        };"));
    Assert.That(text, Does.Contain("for i in 0..{\n        let z = 1;\n        z\n    } {}"));
  }

  [Test]
  public void AssignmentAsAnExpression_IsFlatOrBroken() {
    Assert.That(RustPrinter.Print(new RsAssign(P("a"), "+=", L("1"))), Is.EqualTo("a += 1"));
    Assert.That(RustPrinter.Print(new RsAssign(P("a"), "=", Block())), Is.EqualTo("a = {\n    let z = 1;\n    z\n}"));
  }

  [Test]
  public void BreakWithoutALabel_TakesItsValue() {
    Assert.That(RustPrinter.Print(new RsBreak(null, L("1"))), Is.EqualTo("break 1"));
    // A value that is no flat expression breaks the break; it is never dropped.
    Assert.That(RustPrinter.Print(new RsBreak(null, Block())), Is.EqualTo("break {\n    let z = 1;\n    z\n}"));
    Assert.That(RustPrinter.Print(new RsReturn(null)), Is.EqualTo("return"));
  }

  [Test]
  public void EmptyBlockAndEmptyLoop_AreFlat() {
    Assert.That(RustPrinter.Print(new RsBlockExpression(RsBlock.Empty)), Is.EqualTo("{}"));
    Assert.That(RustPrinter.Print(new RsLoop(null, RsBlock.Empty)), Is.EqualTo("loop {}"));
    Assert.That(RustPrinter.Print(new RsLoop("l", RsBlock.Empty)), Is.EqualTo("'l: loop {}"));
  }

  [Test]
  public void CallsThatCannotOverflow_PutOneArgumentOnEachLine() {
    var x = P("x_" + new string('a', 50));
    // No arguments at all, but a callee too long for the line: the parentheses stay empty.
    Assert.That(RustPrinter.Print(new RsCall(new RsCall(P("g"), [Block()]), [])), Is.EqualTo("g({\n    let z = 1;\n    z\n})()"));
    // The last argument ends in a block, but one before it is no flat expression.
    Assert.That(RustPrinter.Print(new RsCall(P("g"), [Block(), new RsIf(x, new RsBlock([], L("1")), null)])),
      Is.EqualTo($"g(\n    {{\n        let z = 1;\n        z\n    }},\n    if {x.Name} {{\n        1\n    }},\n)"));
    // A chain on a short root whose first call has no flat arguments: the block overflows the call, and
    // the calls after it stand at the root's indentation.
    Assert.That(RustPrinter.Print(new RsMethodCall(new RsMethodCall(P("a"), "min", [Block()]), "max", [L("1")])),
      Is.EqualTo("a.min({\n    let z = 1;\n    z\n})\n.max(1)"));
    var arguments = Enumerable.Range(0, 3).Select(index => (RsExpression)P("argument_number_" + index + "_long_name")).ToList();
    Assert.That(RustPrinter.Print(new RsMethodCall(new RsMethodCall(P("a"), "min", arguments), "max", [L("1")])),
      Is.EqualTo("a.min(\n" + string.Concat(arguments.Select(argument => $"    {((RsPath)argument).Name},\n")) + ")\n.max(1)"));
  }

  [TestCase("*", 11)]
  [TestCase("/", 11)]
  [TestCase("%", 11)]
  [TestCase("+", 10)]
  [TestCase("-", 10)]
  [TestCase("<<", 9)]
  [TestCase(">>", 9)]
  [TestCase("&", 8)]
  [TestCase("^", 7)]
  [TestCase("|", 6)]
  [TestCase("==", 5)]
  [TestCase("!=", 5)]
  [TestCase("<", 5)]
  [TestCase(">", 5)]
  [TestCase("<=", 5)]
  [TestCase(">=", 5)]
  [TestCase("&&", 4)]
  [TestCase("||", 3)]
  [TestCase("..", 2)]
  [TestCase("..=", 2)]
  [TestCase("=", 1)]
  [TestCase("+=", 1)]
  public void Precedence_FollowsTheReference(string op, int expected) => Assert.That(RustPrinter.Precedence(op), Is.EqualTo(expected));

  [Test]
  public void UnknownNodes_AreRefused() {
    Assert.That(() => RustPrinter.Print(new UnknownItem()), Throws.ArgumentException.With.Message.Contains("There is no Rust item 'UnknownItem'"));
    Assert.That(() => RustPrinter.Print(new RsFunction("f", "", [], null, new RsBlock([new UnknownStatement()], null))),
      Throws.ArgumentException.With.Message.Contains("There is no Rust statement 'UnknownStatement'"));
    Assert.That(() => RustPrinter.Print(new UnknownExpression()), Throws.ArgumentException.With.Message.Contains("There is no Rust expression 'UnknownExpression'"));
  }

  [Test]
  public void Arguments_AreRequired() {
    Assert.That(() => RustPrinter.Print((RsFile)null!), Throws.ArgumentNullException);
    Assert.That(() => RustPrinter.Print((RsItem)null!), Throws.ArgumentNullException);
    Assert.That(() => RustPrinter.Print((RsExpression)null!), Throws.ArgumentNullException);
  }


  private static RsStatement Go() => new RsExpressionStatement(new RsCall(P("go"), []));

  /// <summary>
  /// The condition of an if has the whole line; where it fills it, the brace goes on the next line (#2897). Expected
  /// text from rustfmt 1.99.0: a condition of 91 columns ends with the brace at 100, of 92 and of 93 the brace on its own
  /// line, of 94 the condition breaks.
  /// </summary>
  [TestCase(91, "    if {0} == 1 {{\n        go();\n    }}\n")]
  [TestCase(92, "    if {0} == 1\n    {{\n        go();\n    }}\n")]
  [TestCase(93, "    if {0} == 1\n    {{\n        go();\n    }}\n")]
  [TestCase(94, "    if {0}\n        == 1\n    {{\n        go();\n    }}\n")]
  public void ConditionOfAnIf_HasTheWholeLine_TheBraceAfterIt(int width, string expected) {
    var name = new string('x', width - 5);
    var text = Body(new RsExpressionStatement(new RsIf(new RsBinary(P(name), "==", L("1")), new RsBlock([Go()], null), null)));
    Assert.That(text, Does.Contain(string.Format(System.Globalization.CultureInfo.InvariantCulture, expected, name)), text);
  }

  /// <summary>The condition of a while, the same rule (rustfmt 1.99.0: 88 columns end with the brace at 100, 89 put it on its own line).</summary>
  [TestCase(88, " {\n")]
  [TestCase(89, "\n    {\n")]
  public void ConditionOfAWhile_HasTheWholeLine(int width, string brace) {
    var name = new string('x', width - 5);
    var text = Body(new RsExpressionStatement(new RsWhile(null, new RsBinary(P(name), "==", L("1")), new RsBlock([Go()], null))));
    Assert.That(text, Does.Contain($"    while {name} == 1{brace}        go();\n"), text);
  }

  /// <summary>
  /// An if as the value of a let goes on the next line where that saves more than one line, as any value does (#2897);
  /// a condition that fills the head's line keeps it. Expected text from rustfmt 1.99.0.
  /// </summary>
  [TestCase(60, "    let description: Vec<u16> = if {0} != 0\n    {{\n        first()\n    }} else {{\n        second()\n    }};\n")]
  [TestCase(61, "    let description: Vec<u16> =\n        if {0} != 0 {{\n            first()\n        }} else {{\n            second()\n        }};\n")]
  public void IfAsTheValueOfALet_GoesOnTheNextLineWhereThatSavesLines(int width, string expected) {
    var name = new string('y', width);
    var choice = new RsIf(new RsBinary(P(name), "!=", L("0")), new RsBlock([], new RsCall(P("first"), [])), new RsBlockExpression(new RsBlock([], new RsCall(P("second"), []))));
    var text = Body(new RsLet("description", false, "Vec<u16>", choice));
    Assert.That(text, Does.Contain(string.Format(System.Globalization.CultureInfo.InvariantCulture, expected, name)), text);
  }

  /// <summary>The chain <c>KEY_SIZES_OF_THE_ALGORITHM.with(|key_sizes| key_sizes.borrow().clone()).borrow().len() as i32</c>, wider than a chain may be on one line.</summary>
  private static RsExpression KeySizes() {
    var held = new RsClosure(false, [new RsParameter("key_sizes", "")], new RsMethodCall(new RsMethodCall(P("key_sizes"), "borrow", []), "clone", []));
    return new RsCast(new RsMethodCall(new RsMethodCall(new RsMethodCall(P("KEY_SIZES_OF_THE_ALGORITHM"), "with", [held]), "borrow", []), "len", []), "i32");
  }

  /// <summary>
  /// rustfmt's rewrite_pairs_one_line (#2897): an operand of one column and an operator of one keep the last operand on
  /// their line, over several lines; two columns, or two operands before it, break before the operator. Expected text
  /// from rustfmt 1.99.0.
  /// </summary>
  [TestCase("i", "<", "    while i < KEY_SIZES_OF_THE_ALGORITHM\n        .with(|key_sizes| key_sizes.borrow().clone())\n        .borrow()\n        .len() as i32\n    {\n")]
  [TestCase("ab", "<", "    while ab\n        < KEY_SIZES_OF_THE_ALGORITHM\n            .with(|key_sizes| key_sizes.borrow().clone())\n            .borrow()\n            .len() as i32\n    {\n")]
  [TestCase("i", "==", "    while i\n        == KEY_SIZES_OF_THE_ALGORITHM\n            .with(|key_sizes| key_sizes.borrow().clone())\n            .borrow()\n            .len() as i32\n    {\n")]
  public void ShortFirstOperand_KeepsTheLastOnItsLine(string first, string op, string expected) {
    var text = Body(new RsExpressionStatement(new RsWhile(null, new RsBinary(P(first), op, KeySizes()), new RsBlock([Go()], null))));
    Assert.That(text, Does.Contain(expected), text);
  }

  [Test]
  public void TwoOperandsBeforeTheLast_BreakBeforeTheOperator() {
    var text = Body(new RsLet("x", false, null, new RsBinary(new RsBinary(P("i"), "+", P("j")), "<", KeySizes())));
    Assert.That(text, Does.Contain("    let x = i + j\n        < KEY_SIZES_OF_THE_ALGORITHM\n"), text);
  }

  private static RsExpression ThreeLinks(string last) => new RsMethodCall(new RsMethodCall(new RsCall(P("first_part_of_it_long"), [P("this_value")]), "second_part_of_the_chain", []), last, []);

  private static RsExpression ChainOfAnIf() {
    var choice = new RsIf(P("a"), new RsBlock([], P("first_value_of_it_long")), new RsBlockExpression(new RsBlock([], P("second_value_of_it_long"))));
    return new RsMethodCall(new RsCall(P("first_part"), [P("this_value")]), "second_part_of_the_chain", [choice]);
  }

  /// <summary>
  /// A chain as the one argument (#2897): a callee narrower than an indentation takes it with the chain broken inside
  /// (rustfmt's combine_arg_with_callee); a wider one only with the chain on one line, its last link's arguments broken
  /// from there (force_one_line_chain), else the argument stands on a line of its own. Expected text from rustfmt 1.99.0.
  /// </summary>
  [TestCase("Some", "third_part_of_chain", "    let x = Some(\n        first_part_of_it_long(this_value)\n            .second_part_of_the_chain()\n            .third_part_of_chain(),\n    );\n")]
  [TestCase("Ok", "third_part_of_the_chain", "    let x = Ok(first_part_of_it_long(this_value)\n        .second_part_of_the_chain()\n        .third_part_of_the_chain());\n")]
  [TestCase("abc", "third_part_of_chain", "    let x = abc(first_part_of_it_long(this_value)\n        .second_part_of_the_chain()\n        .third_part_of_chain());\n")]
  [TestCase("abcd", "third_part_of_chain", "    let x = abcd(\n        first_part_of_it_long(this_value)\n            .second_part_of_the_chain()\n            .third_part_of_chain(),\n    );\n")]
  public void ChainAsTheOneArgument_FollowsTheWidthOfTheCallee(string callee, string last, string expected) {
    var text = Body(new RsLet("x", false, null, new RsCall(P(callee), [ThreeLinks(last)])));
    Assert.That(text, Does.Contain(expected), text);
  }

  private const string OverflowedIf = "(first_part(this_value).second_part_of_the_chain(if a {\n        first_value_of_it_long\n    } else {\n        second_value_of_it_long\n    }));\n";

  [Test]
  public void ChainOnOneLineWithAnOverflowingLastLink_OverflowsAFunctionAndAMethod() {
    var function = Body(new RsLet("x", false, null, new RsCall(P("abcd"), [ChainOfAnIf()])));
    var method = Body(new RsLet("x", false, null, new RsMethodCall(P("y"), "min", [ChainOfAnIf()])));
    Assert.That(function, Does.Contain("    let x = abcd" + OverflowedIf), function);
    Assert.That(method, Does.Contain("    let x = y.min" + OverflowedIf), method);
  }

  /// <summary>A borrowed chain whose last link has no arguments to overflow stands on lines of its own.</summary>
  [Test]
  public void BorrowedChainThatCannotStayOnOneLine_StandsOnItsOwnLines() {
    var chain = new RsMethodCall(new RsMethodCall(new RsCall(P("IAlgorithmInstance::field_input_buffer"), [P("this")]), "borrow", []), "clone", []);
    var call = new RsMethodCall(new RsMethodCall(new RsCall(P("ply_non_null"), [new RsReference(false, chain)]), "borrow_mut", []), "clear", []);
    var text = Body(new RsExpressionStatement(call));
    Assert.That(text, Does.Contain("    ply_non_null(\n        &IAlgorithmInstance::field_input_buffer(this)\n            .borrow()\n            .clone(),\n    )\n    .borrow_mut()\n    .clear();\n"), text);
  }

  /// <summary>A chain negated, tried or cast overflows as the chain does, the operator around it (rustfmt 1.99.0).</summary>
  [TestCase("-", "")]
  [TestCase("", "?")]
  [TestCase("", " as u32")]
  public void ChainUnderAnOperator_OverflowsAsTheChain(string prefix, string suffix) {
    RsExpression argument = prefix == "-" ? new RsUnary("-", ChainOfAnIf()) : suffix == "?" ? new RsTry(ChainOfAnIf()) : new RsCast(ChainOfAnIf(), "u32");
    var text = Body(new RsLet("x", false, null, new RsCall(P("abcd"), [argument])));
    Assert.That(text, Does.Contain("    let x = abcd(" + prefix + OverflowedIf[1..].Replace("}));", "})" + suffix + ");")), text);
  }

  /// <summary>A chain from a root that cannot stand on one line, a call of a closure with a block, stands on lines of its own (rustfmt 1.99.0).</summary>
  [Test]
  public void ChainFromARootOfSeveralLines_StandsOnItsOwnLines() {
    var made = new RsCall(P("first_part"), [new RsClosure(false, [new RsParameter("v", "")], new RsBlockExpression(new RsBlock([Go()], P("v"))))]);
    var choice = new RsIf(P("a"), new RsBlock([], P("first_value_of_it_long")), new RsBlockExpression(new RsBlock([], P("second_value_of_it_long"))));
    var text = Body(new RsLet("x", false, null, new RsCall(P("abcd"), [new RsMethodCall(made, "second_part_of_the_chain", [choice])])));
    Assert.That(text, Does.Contain("    let x = abcd(\n        first_part(|v| {\n            go();\n            v\n        })\n        .second_part_of_the_chain(if a {\n"), text);
  }

  /// <summary>
  /// A chain in a nested call keeps the nested call within a call's arguments (rustfmt 1.99.0): <c>RefCell::new(…)</c> of 60
  /// columns stays on the line of <c>Rc::new(</c>, of 62 the chain stands on its own line, the calls closing together.
  /// </summary>
  [TestCase(46, "        Rc::new(RefCell::new({0}.to_vec())),\n")]
  [TestCase(48, "        Rc::new(RefCell::new(\n            {0}.to_vec(),\n        )),\n")]
  public void ChainInANestedCall_KeepsTheNestedCallWithinTheWidthOfArguments(int width, string expected) {
    var name = new string('a', width - 9);
    var made = new RsCall(P("Rc::new"), [new RsCall(P("RefCell::new"), [new RsMethodCall(P(name), "to_vec", [])])]);
    var text = Body(new RsLet("x", false, null, new RsMacro("vec", [new RsArray([made, made])]) { Bracketed = true }));
    Assert.That(text, Does.Contain(string.Format(System.Globalization.CultureInfo.InvariantCulture, expected, name)), text);
  }

  /// <summary>
  /// The one argument of a callee narrower than an indentation overflows whatever it is (#2897), an operator chain or a
  /// method chain from a variable as rustfmt 1.99.0 combines them; of a callee as wide as an indentation it stands on a line
  /// of its own.
  /// </summary>
  [TestCase("Ok", "    let t = Ok(first_value_of_the_long_list_a\n        + second_value_of_the_long_list_b\n        + third_value_of_the_list_c);\n")]
  [TestCase("abcd", "    let t = abcd(\n        first_value_of_the_long_list_a\n            + second_value_of_the_long_list_b\n")]
  public void OneArgumentOfANarrowCallee_Overflows(string callee, string expected) {
    var sum = new RsBinary(new RsBinary(P("first_value_of_the_long_list_a"), "+", P("second_value_of_the_long_list_b")), "+", P("third_value_of_the_list_c"));
    var text = Body(new RsLet("t", false, null, new RsCall(P(callee), [sum])));
    Assert.That(text, Does.Contain(expected), text);
  }

  /// <summary>A method chain from a variable as the one argument of a narrow callee breaks inside the call (#2897, rustfmt 1.99.0).</summary>
  [Test]
  public void ChainFromAVariableOfANarrowCallee_BreaksInsideTheCall() {
    var chain = new RsMethodCall(new RsMethodCall(P("first_value_of_the_long_list_a"), "second_value_of_the_long_list_b", []), "third_value_of_the_list_c", []);
    var text = Body(new RsLet("t", false, null, new RsCall(P("abc"), [chain])));
    Assert.That(text, Does.Contain("    let t = abc(first_value_of_the_long_list_a\n        .second_value_of_the_long_list_b()\n        .third_value_of_the_list_c());\n"), text);
  }

  /// <summary>
  /// The links of a chain whose root of several lines is an array stand at the root's indentation, of one in parentheses
  /// one step in (#2897, rustfmt 1.99.0's is_block_expr).
  /// </summary>
  [TestCase(false, "    let t = foox(\n        [first_value_of_the_long_list_a\n            + second_value_of_the_long_list_b\n            + third_value_of_the_list_c]\n        .to_vec(),\n    );\n")]
  [TestCase(true, "    let t = foox(\n        (first_value_of_the_long_list_a\n            + second_value_of_the_long_list_b\n            + third_value_of_the_list_c)\n            .to_vec(),\n    );\n")]
  public void ChainAfterARootOfSeveralLines_FollowsItsKind(bool parenthesized, string expected) {
    var sum = new RsBinary(new RsBinary(P("first_value_of_the_long_list_a"), "+", P("second_value_of_the_long_list_b")), "+", P("third_value_of_the_list_c"));
    RsExpression root = parenthesized ? new RsParenthesized(sum) : new RsArray([sum]);
    var text = Body(new RsLet("t", false, null, new RsCall(P("foox"), [new RsMethodCall(root, "to_vec", [])])));
    Assert.That(text, Does.Contain(expected), text);
  }

  /// <summary>
  /// The one element of an array taking several lines starts at the bracket (#2897), as rustfmt 1.99.0 combines it; of two
  /// elements each stands on a line of its own.
  /// </summary>
  [Test]
  public void OneElementOfSeveralLines_StartsAtTheBracket() {
    var sum = new RsBinary(new RsBinary(P("first_value_of_the_long_list_a"), "+", P("second_value_of_the_long_list_b")), "+", P("third_value_of_the_list_c"));
    var one = Body(new RsLet("t", false, null, new RsCall(P("foo"), [new RsMethodCall(new RsArray([sum]), "to_vec", [])])));
    var two = Body(new RsLet("t", false, null, new RsArray([sum, L("1")])));
    Assert.That(one, Does.Contain("    let t = foo([first_value_of_the_long_list_a\n        + second_value_of_the_long_list_b\n        + third_value_of_the_list_c]\n    .to_vec());\n"), one);
    Assert.That(two, Does.Contain("    let t = [\n        first_value_of_the_long_list_a\n"), two);
  }

  /// <summary>
  /// An index with no room on its target's line goes on the next one (#2897): rustfmt 1.99.0 keeps <c>[ply_list_index(</c>
  /// after a target of 66 columns, the line at 99 with the let's semicolon still to come, and moves it after one of 67.
  /// </summary>
  [TestCase(66, "    let w: f64 = {0}.borrow()[ply_list_index(\n        i,\n")]
  [TestCase(67, "    let w: f64 = {0}.borrow()\n        [ply_list_index(\n            i,\n")]
  public void IndexWithNoRoomOnItsTargetsLine_GoesOnTheNext(int width, string expected) {
    var target = new string('a', width - 9);
    var index = new RsCall(P("ply_list_index"), [P("i"), new RsMethodCall(P(new string('b', 80)), "len", [])]);
    var text = Body(new RsLet("w", false, "f64", new RsIndex(new RsMethodCall(P(target), "borrow", []), index)));
    Assert.That(text, Does.Contain(string.Format(System.Globalization.CultureInfo.InvariantCulture, expected, target)), text);
  }
}
