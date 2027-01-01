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
  /// One element stays on the line wherever the line holds it, beyond an array's width; of several the array's width
  /// decides (#2897, rustfmt 1.99.0).
  /// </summary>
  [TestCase(true, "    let x = vec![{0}];\n")]
  [TestCase(false, "    let x = [{0}];\n")]
  public void OneElementThatFitsTheLine_StaysOnIt(bool vector, string expected) {
    var element = new RsIndex(new RsMethodCall(P("alphabet_of_the_base64_code_points"), "collect_into_a_vector_of_units", []), P("t6"));
    RsExpression array = new RsArray([element]);
    var text = Body(new RsLet("x", false, null, vector ? new RsMacro("vec", [array]) { Bracketed = true } : array));
    Assert.That(text, Does.Contain(string.Format(System.Globalization.CultureInfo.InvariantCulture, expected, "alphabet_of_the_base64_code_points.collect_into_a_vector_of_units()[t6]")), text);
  }

  /// <summary>
  /// The one element of vec![…] too wide for the line stands on a line of its own unless it may overflow, a call; an array
  /// takes either at the bracket (#2897, rustfmt 1.99.0: vec! is no narrower than an indentation).
  /// </summary>
  [Test]
  public void OneElementOfAVectorTooWide_StandsOnItsOwnLineUnlessItOverflows() {
    var sum = new RsBinary(new RsBinary(P("first_value_of_the_long_list_a"), "+", P("second_value_of_the_long_list_b")), "+", P("third_value_of_the_list_c"));
    var summed = Body(new RsLet("x", false, null, new RsMacro("vec", [new RsArray([sum])]) { Bracketed = true }));
    Assert.That(summed, Does.Contain("    let x = vec![\n        first_value_of_the_long_list_a\n            + second_value_of_the_long_list_b\n            + third_value_of_the_list_c,\n    ];\n"), summed);
    var call = new RsCall(P("foo"), [P("first_value_of_the_long_list_a"), P("second_value_of_the_long_list_b"), P("third_value_of_the_list_c")]);
    var called = Body(new RsLet("x", false, null, new RsMacro("vec", [new RsArray([call])]) { Bracketed = true }));
    Assert.That(called, Does.Contain("    let x = vec![foo(\n        first_value_of_the_long_list_a,\n"), called);
  }

  /// <summary>
  /// A repeat broken over lines holds its value and its count within the width the array had where it opened, less its
  /// brackets and an indentation (#2897, rustfmt 1.99.0): a count of 64 columns after <c>let mut r: Vec&lt;u8&gt; = vec![</c>
  /// stays, one of 65 takes the whole repeat to the next line; a chain the line would hold is broken within that width.
  /// </summary>
  [TestCase(64, "    let mut r: Vec<u8> = vec![\n        0;\n        {0}\n            + {0}\n    ];\n")]
  [TestCase(65, "    let mut r: Vec<u8> =\n        vec![\n            0;\n            {0}\n                + {0}\n        ];\n")]
  public void RepeatOverLines_KeepsTheWidthWhereItOpened(int width, string expected) {
    var name = "c" + new string('x', width - 1);
    var repeat = new RsMacro("vec", [new RsArray([L("0")]) { Count = new RsBinary(P(name), "+", P(name)) }]) { Bracketed = true };
    var text = Body(new RsLet("r", true, "Vec<u8>", repeat));
    Assert.That(text, Does.Contain(string.Format(System.Globalization.CultureInfo.InvariantCulture, expected, name)), text);
  }

  [Test]
  public void RepeatOverLines_BreaksAChainWithinItsWidth() {
    var name = new string('n', 40);
    var count = new RsMethodCall(new RsCall(P("usize::try_from"), [P(name)]), "expect", [L("\"IntegerOverflow\"")]);
    var text = Body(new RsLet("r", true, "Vec<u8>", new RsMacro("vec", [new RsArray([L("0")]) { Count = count }]) { Bracketed = true }));
    Assert.That(text, Does.Contain("    let mut r: Vec<u8> = vec![\n        0;\n        usize::try_from(" + name + ")\n            .expect(\"IntegerOverflow\")\n    ];\n"), text);
  }

  /// <summary>
  /// An index at the root of a chain in an argument keeps the comma that follows the argument in its width (#2897,
  /// hash/sha3.js; rustfmt 1.99.0's format_root and rewrite_index): an index of 73 columns goes on the next line, ending it
  /// at 99, one of 74 breaks on its target's line.
  /// </summary>
  [TestCase("len", "                    c.borrow()[ply_list_index(\n                        ply_f2i_trap_i32((x as f64 + 1.0) % 5.0),\n                        c.borrow().len(),\n                    )]\n                    .as_deref(),\n")]
  [TestCase("ln", "                    c.borrow()\n                        [ply_list_index(ply_f2i_trap_i32((x as f64 + 1.0) % 5.0), c.borrow().ln())]\n                    .as_deref(),\n")]
  public void IndexAtTheRootOfAChainInAnArgument_KeepsTheCommaInItsWidth(string length, string expected) {
    var modulo = new RsBinary(new RsParenthesized(new RsBinary(new RsCast(P("x"), "f64"), "+", L("1.0"))), "%", L("5.0"));
    var at = new RsCall(P("ply_list_index"), [new RsCall(P("ply_f2i_trap_i32"), [modulo]), new RsMethodCall(new RsMethodCall(P("c"), "borrow", []), length, [])]);
    var argument = new RsMethodCall(new RsIndex(new RsMethodCall(P("c"), "borrow", []), at), "as_deref", []);
    RsStatement Nested(RsStatement statement, int depth) =>
      depth == 0 ? statement : Nested(new RsExpressionStatement(new RsIf(P("a"), new RsBlock([statement], null), null)), depth - 1);
    var text = Body(Nested(new RsLet("t", false, null, new RsCall(P("check_values"), [argument, L("1")])), 3));
    Assert.That(text, Does.Contain("                let t = check_values(\n" + expected + "                    1,\n                );\n"), text);
  }

  /// <summary>
  /// The links after an indexing of several lines stand where its index says (#2897; rustfmt 1.99.0's is_block_expr looks at
  /// the index, not at what is indexed): after a path one step in, after a call at the root's indentation.
  /// </summary>
  [Test]
  public void LinksAfterAnIndexOfAPath_GoOneStepIn() {
    var argument = new RsMethodCall(new RsIndex(new RsMethodCall(P("c"), "borrow", []), P(new string('a', 85))), "as_deref", []);
    var text = Body(new RsLet("t", false, null, new RsCall(P("check_values"), [argument, L("1")])));
    Assert.That(text, Does.Contain("    let t = check_values(\n        c.borrow()\n            [" + new string('a', 85) + "]\n            .as_deref(),\n        1,\n    );\n"), text);
  }

  /// <summary>
  /// The one call of a vec! too wide for a call's arguments opens as a nested call does (#2897, hash/siphash.js; rustfmt
  /// 1.99.0): down a chain of calls each of one argument, and as the one argument of a call; one that fits stays.
  /// </summary>
  [TestCase("Rc::new|RefCell::new", "OUTPUT_SIZE", "1", "    let value_4 = Rc::new(RefCell::new(vec![KeySize::new(\n        OUTPUT_SIZE,\n        OUTPUT_SIZE,\n        1,\n    )]));\n")]
  [TestCase("Rc::new|RefCell::new", "OUTPUT", "1", "    let value_4 = Rc::new(RefCell::new(vec![KeySize::new(OUTPUT_SIZE, OUTPUT, 1)]));\n")]
  [TestCase("foo", "OUTPUT_SIZE_LONGER_NAME", "12345", "    let value_4 = foo(vec![KeySize::new(\n        OUTPUT_SIZE_LONGER_NAME,\n        OUTPUT_SIZE_LONGER_NAME,\n        12345,\n    )]);\n")]
  public void OneCallOfAVectorTooWideForArguments_Opens(string callees, string second, string third, string expected) {
    var first = second == "OUTPUT" ? "OUTPUT_SIZE" : second;
    RsExpression value = new RsMacro("vec", [new RsArray([new RsCall(P("KeySize::new"), [P(first), P(second), L(third)])])]) { Bracketed = true };
    foreach (var callee in callees.Split('|').Reverse())
      value = new RsCall(P(callee), [value]);
    var text = Body(new RsLet("value_4", false, null, value));
    Assert.That(text, Does.Contain(expected), text);
  }

  /// <summary>
  /// Short elements fill a line by the columns their characters take (#2897, kdf/pbkdf1.js; rustfmt 1.99.0's
  /// unicode_str_width): fifteen fullwidth letters to a line, eighteen letters with two combining marks, as of plain ones.
  /// </summary>
  [TestCase("\uFF21", 15)]
  [TestCase("\u0399\u0308\u0301", 18)]
  [TestCase("A", 18)]
  public void ShortElementsOfWideOrCombiningCharacters_FillTheLineByColumns(string letter, int perLine) {
    var text = Body(new RsLet("a", false, null, new RsArray([.. Enumerable.Repeat<RsExpression>(L("\"" + letter + "\""), 30)])));
    var lines = text.Split('\n');
    var first = Array.FindIndex(lines, line => line == "    let a = [") + 1;
    Assert.That(lines[first].Split(", ").Length, Is.EqualTo(perLine), text);
  }

  [Test]
  public void DisplayWidth_CountsWideTwiceAndMarksNever() {
    Assert.That(RustDisplayWidth.Of("a\uFF21\u0308\U00010400\u4E00\u200D"), Is.EqualTo(1 + 2 + 0 + 1 + 2 + 0));
    Assert.That(RustDisplayWidth.Of("\u1100\u115F\U0001F600"), Is.EqualTo(2 + 2 + 2));
    Assert.That(() => RustDisplayWidth.Of(null!), Throws.ArgumentNullException);
  }

  /// <summary>
  /// A repeat as the argument of a call too wide for a call's arguments goes over several lines, one too narrow stays
  /// (#2897, block/xtea.js; rustfmt 1.99.0): the value and the count each on a line of their own, a chain in the count broken.
  /// </summary>
  [TestCase("cycles", "    let v = Some(vec![\n        0;\n        usize::try_from(this.cycles.get())\n            .expect(\"IntegerOverflow\")\n    ]);\n")]
  [TestCase("cyc", "    let v = Some(vec![\n        0;\n        usize::try_from(this.cyc.get())\n            .expect(\"IntegerOverflow\")\n    ]);\n")]
  [TestCase("c", "    let v = Some(vec![0; usize::try_from(c.get()).expect(\"Overflow\")]);\n")]
  public void RepeatAsTheArgumentOfACallTooWide_GoesOverLines(string field, string expected) {
    RsExpression owner = field == "c" ? P("c") : new RsField(P("this"), field);
    var count = new RsMethodCall(new RsCall(P("usize::try_from"), [new RsMethodCall(owner, "get", [])]), "expect", [L(field == "c" ? "\"Overflow\"" : "\"IntegerOverflow\"")]);
    var repeat = new RsMacro("vec", [new RsArray([L("0")]) { Count = count }]) { Bracketed = true };
    var text = Body(new RsLet("v", false, null, new RsCall(P("Some"), [repeat])));
    Assert.That(text, Does.Contain(expected), text);
  }

  /// <summary>
  /// The count of a repeat a call too wide makes take several lines has a call's width less an indentation, wherever the
  /// repeat starts (#2897; rustfmt 1.99.0): a count of 56 columns stays on its line, one of 57 breaks its chain.
  /// </summary>
  [TestCase("v", 27, true)]
  [TestCase("v", 28, false)]
  [TestCase("vvvvvvvvvvvv", 27, true)]
  [TestCase("vvvvvvvvvvvv", 28, false)]
  public void CountOfAForcedRepeat_HasACallsWidth(string name, int letters, bool stays) {
    var count = new RsMethodCall(new RsCall(P("usize::try_from"), [P("z")]), "expect", [L("\"" + new string('c', letters) + "\"")]);
    var repeat = new RsMacro("vec", [new RsArray([L("0")]) { Count = count }]) { Bracketed = true };
    var text = Body(new RsLet(name, false, null, new RsCall(P("Some"), [repeat])));
    Assert.That(text, Does.Contain(stays ? "        usize::try_from(z).expect(\"" : "        usize::try_from(z)\n            .expect(\""), text);
  }

  /// <summary>
  /// A value whose first line would pass the width on the let's line goes on the next one (#2897,
  /// ecc/luby-transform-enhanced.js; rustfmt 1.99.0's choose_rhs), broken there where it does not fit whole; a callee that
  /// leaves its parenthesis within the width stays.
  /// </summary>
  [TestCase("luby_transform_enhanced_instance_gaussian_elimination_gf2", "    let decoded: Option<Rc<RefCell<Vec<Option<u32>>>>> =\n        luby_transform_enhanced_instance_gaussian_elimination_gf2(\n            this,\n            &matrix,\n            received_vector.clone(),\n        );\n")]
  [TestCase("luby_transform_enhanced_gaussian_gf2", "    let decoded: Option<Rc<RefCell<Vec<Option<u32>>>>> =\n        luby_transform_enhanced_gaussian_gf2(this, &matrix, received_vector.clone());\n")]
  public void ValueWhoseFirstLinePassesTheWidth_GoesOnTheNextLine(string callee, string expected) {
    var call = new RsCall(P(callee), [P("this"), new RsReference(false, P("matrix")), new RsMethodCall(P("received_vector"), "clone", [])]);
    var text = Body(new RsLet("decoded", false, "Option<Rc<RefCell<Vec<Option<u32>>>>>", call));
    Assert.That(text, Does.Contain(expected), text);
  }

  /// <summary>
  /// A method chain that ends in <c>?</c> has two columns less than its length says (#2897; rustfmt 1.99.0): its line may
  /// end at 98, not 99, and a call that ends in one keeps the whole width; in a forced repeat the count so holds 54, not 55.
  /// </summary>
  [TestCase(true, 78, false)]
  [TestCase(true, 77, true)]
  [TestCase(false, 78, true)]
  public void ChainThatEndsInATry_HasTwoColumnsLess(bool chain, int letters, bool stays) {
    var argument = new RsString(new string('c', letters));
    RsExpression call = chain ? new RsMethodCall(P("a"), "b", [argument]) : new RsCall(P("tryy"), [argument]);
    var text = Body(new RsLet("x", false, null, new RsTry(call)));
    Assert.That(text, Does.Contain(stays ? "    let x = " + (chain ? "a.b(" : "tryy(") : "    let x =\n        "), text);
  }

  /// <summary>
  /// A repeat whose count would break its call's arguments where it opens goes on the next line, which saves more than one
  /// line (#2897, kdf/bcrypt-pbkdf.js; rustfmt 1.99.0's choose_rhs).
  /// </summary>
  [Test]
  public void RepeatThatSavesLinesOnTheNextLine_GoesThere() {
    var length = new RsCast(new RsMethodCall(new RsCall(P("ply_non_null"), [new RsReference(false, P("a"))]), "len", []), "i32");
    var sum = new RsMethodCall(new RsParenthesized(length), "wrapping_add", [new RsCast(new RsMethodCall(P("b"), "len", []), "i32")]);
    var count = new RsMethodCall(new RsCall(P("usize::try_from"), [sum]), "expect", [L("\"IntegerOverflow\"")]);
    var text = Body(new RsLet("r", true, "Vec<u8>", new RsMacro("vec", [new RsArray([L("0")]) { Count = count }]) { Bracketed = true }));
    Assert.That(text, Does.Contain("    let mut r: Vec<u8> =\n        vec![\n            0;\n            usize::try_from((ply_non_null(&a).len() as i32).wrapping_add(b.len() as i32))\n                .expect(\"IntegerOverflow\")\n        ];\n"), text);
  }

  /// <summary>
  /// A cast of an operand of several lines whose last line, measured from the cast's own column, leaves no room for
  /// <c>as f64</c> puts it on a line of its own (#2897, modes/gcm.js; rustfmt 1.99.0's rewrite_pair).
  /// </summary>
  [Test]
  public void CastOfABrokenIndex_GoesOnItsOwnLine() {
    RsExpression Counter() => new RsMethodCall(new RsCall(P("ply_non_null"), [new RsReference(false, P("counter"))]), "borrow", []);
    var index = new RsIndex(Counter(), new RsCall(P("ply_list_index"), [P("i"), new RsMethodCall(Counter(), "len", [])]));
    string Printed(RsExpression value) => RustPrinter.Print(new RsFunction("f", "", [], null, new RsBlock([new RsExpressionStatement(new RsWhile(null, new RsBinary(P("i"), ">=", L("12")),
      new RsBlock([new RsLet("sum", false, "f64", value)], null)))], null)));
    var alone = Printed(new RsCast(index, "f64"));
    Assert.That(alone, Does.Contain("        let sum: f64 = ply_non_null(&counter).borrow()\n            [ply_list_index(i, ply_non_null(&counter).borrow().len())]\n            as f64;\n"), alone);
    var summed = Printed(new RsBinary(new RsCast(index, "f64"), "+", new RsCast(P("carry"), "f64")));
    Assert.That(summed, Does.Contain("            [ply_list_index(i, ply_non_null(&counter).borrow().len())]\n            as f64\n            + carry as f64;\n"), summed);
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

  private static readonly string[] _shortArguments = ["name", "logn", "pk_size", "sig_size", "salt_len", "max_norm", "l2low", "d0high", "bits", "lows", "c", "d"];

  private static RsExpression Argument(string text) => text switch {
    "&name" => new RsReference(false, P("name")),
    "&mut q" => new RsReference(true, P("q")),
    "-logn" => new RsUnary("-", P("logn")),
    "*r" => new RsUnary("*", P("r")),
    "x as u8" => new RsCast(P("x"), "u8"),
    "s.sig" => new RsField(P("s"), "sig"),
    "a[i]" => new RsIndex(P("a"), P("i")),
    "t?" => new RsTry(P("t")),
    "f(x)" => new RsCall(P("f"), [P("x")]),
    "(x)" => new RsParenthesized(P("x")),
    _ when char.IsAsciiDigit(text[0]) || text[0] == '"' => L(text),
    _ => P(text)
  };

  /// <summary>
  /// The arguments of a call too wide for its line that are all simple and short fill the lines, as many on each as hold
  /// them with their commas (#4092, asymmetric/hawk.js; rustfmt 1.99.0's mixed tactic): a line of exactly the width holds
  /// them, one more column wraps the last.
  /// </summary>
  [TestCase("", "    init(\n        name, logn, pk_size, sig_size, salt_len, max_norm, l2low, d0high, bits, lows, c, d,\n    );\n", TestName = "ShortArguments_FillOneLine")]
  [TestCase("eeeeeee", "    init(\n        name, logn, pk_size, sig_size, salt_len, max_norm, l2low, d0high, bits, lows, c, d, eeeeeee,\n    );\n", TestName = "ShortArguments_FillALineToTheWidth")]
  [TestCase("eeeeeeee", "    init(\n        name, logn, pk_size, sig_size, salt_len, max_norm, l2low, d0high, bits, lows, c, d,\n        eeeeeeee,\n    );\n", TestName = "ShortArguments_WrapAColumnPastTheWidth")]
  [TestCase("&name|-logn|x as u8|s.sig|a[i]|1u8|\"x\"|&mut q|*r|t?|1.5", "    init(\n        name, logn, pk_size, sig_size, salt_len, max_norm, l2low, d0high, bits, lows, c, d, &name,\n        -logn, x as u8, s.sig, a[i], 1u8, \"x\", &mut q, *r, t?, 1.5,\n    );\n", TestName = "SimpleArgumentsOfEveryKind_FillTheLines")]
  public void ShortSimpleArgumentsOfACall_FillTheLines(string extra, string expected) {
    var arguments = _shortArguments.Concat(extra.Length == 0 ? [] : extra.Split('|')).Select(Argument).ToList();
    Assert.That(Body(new RsExpressionStatement(new RsCall(P("init"), arguments))), Does.Contain(expected));
  }

  [Test]
  public void ShortArgumentsOfAMethod_FillTheLine() {
    var call = new RsMethodCall(P("this"), "init", [.. _shortArguments.Take(10).Select(Argument)]);
    Assert.That(Body(new RsExpressionStatement(call)), Does.Contain("    this.init(\n        name, logn, pk_size, sig_size, salt_len, max_norm, l2low, d0high, bits, lows,\n    );\n"));
  }

  /// <summary>An argument wider than a short element, or one that is not simple - a call, a path of two segments, parentheses - puts every argument on a line of its own (rustfmt 1.99.0).</summary>
  [TestCase("lows_eleven")]
  [TestCase("f(x)")]
  [TestCase("a::b")]
  [TestCase("(x)")]
  public void AnArgumentThatIsNotShortAndSimple_PutsEachOnALine(string last) {
    var arguments = _shortArguments.Take(9).Append(last).Select(Argument).ToList();
    var text = Body(new RsExpressionStatement(new RsCall(P("init"), arguments)));
    Assert.That(text, Does.Contain("    init(\n        name,\n        logn,\n"), text);
    Assert.That(text, Does.Contain("        " + last + ",\n    );\n"), text);
  }

  private static RsExpression Nested(params RsExpression[] elements)
    => new RsCall(P("Some"), [new RsCall(P("Rc::new"), [new RsCall(P("RefCell::new"), [new RsMacro("vec", [new RsArray(elements)]) { Bracketed = true }])])]);

  private static RsExpression Cloned(string name) => new RsCall(P("Rc::clone"), [new RsReference(false, P(name))]);

  /// <summary>
  /// A vector of several elements in calls nested too wide for a call's arguments opens its brackets on the line of the
  /// calls and puts its elements below, short ones filling a line (#4092, asymmetric/hawk.js; rustfmt 1.99.0); narrow
  /// enough, the whole stays on its line.
  /// </summary>
  [TestCase("f_2|g_2", "    Some(Rc::new(RefCell::new(vec![\n        Rc::clone(&f_2),\n        Rc::clone(&g_2),\n    ])));\n", TestName = "AVectorInCallsTooWide_OpensOnTheirLine")]
  [TestCase("f|g", "    Some(Rc::new(RefCell::new(vec![Rc::clone(&f), Rc::clone(&g)])));\n", TestName = "AVectorInCallsNarrowEnough_StaysOnTheLine")]
  [TestCase("aaaaaaaaaa|bbbbbbbbbb|cccccccccc|dddd", "    Some(Rc::new(RefCell::new(vec![\n        aaaaaaaaaa, bbbbbbbbbb, cccccccccc, dddd,\n    ])));\n", TestName = "AVectorOfShortElementsInCallsTooWide_FillsALine")]
  public void AVectorOfSeveralElementsInNestedCalls_IsLaidOutAsRustfmtDoes(string names, string expected) {
    var elements = names.Split('|').Select(name => name.Length == 10 || name == "dddd" ? P(name) : Cloned(name)).ToArray();
    Assert.That(Body(new RsExpressionStatement(Nested(elements))), Does.Contain(expected));
  }

  private static RsExpression Choice() {
    var negated = new RsBlockExpression(new RsBlock([], P("yre")));
    return new RsIf(new RsBinary(P("xre"), "<", new RsCall(P("ply_big"), [L("0")])), new RsBlock([], new RsUnary("-", P("yre"))), negated);
  }

  /// <summary>
  /// An if or a match, the one argument of a call that is the one argument of a call too wide for a call's arguments, opens on
  /// the line of the calls, its blocks below (#4092, asymmetric/hawk.js; rustfmt 1.99.0); in calls narrow enough it stays on the line.
  /// </summary>
  [TestCase("ply_rs_f2i_wrap_u32", true, "    let t50: f64 = to_int(ply_rs_f2i_wrap_u32(if xre < ply_big(0) {\n        -yre\n    } else {\n        yre\n    })) as f64;\n", TestName = "AnIfInCallsTooWide_OpensOnTheirLine")]
  [TestCase("ply_rs_f2", true, "    let t50: f64 = to_int(ply_rs_f2(if xre < ply_big(0) { -yre } else { yre })) as f64;\n", TestName = "AnIfInCallsNarrowEnough_StaysOnTheLine")]
  [TestCase("ply_rs_f2i_wrap_u32_long_name", false, "    to_int(ply_rs_f2i_wrap_u32_long_name(match xre {\n        0 => -yre,\n        _ => yre,\n    }));\n", TestName = "AMatchInCallsTooWide_OpensOnTheirLine")]
  public void AChoiceInNestedCalls_IsLaidOutAsRustfmtDoes(string inner, bool choice, string expected) {
    RsExpression argument = choice ? Choice() : new RsMatch(P("xre"), [new RsMatchArm(["0"], new RsUnary("-", P("yre"))), new RsMatchArm(["_"], P("yre"))]);
    RsExpression call = new RsCall(P("to_int"), [new RsCall(P(inner), [argument])]);
    var text = choice ? Body(new RsLet("t50", false, "f64", new RsCast(call, "f64"))) : Body(new RsExpressionStatement(call));
    Assert.That(text, Does.Contain(expected), text);
  }

  private static RsExpression Whole(RsExpression target) => new RsReference(false, new RsIndex(target, new RsRange(null, null, false)));

  private static RsExpression Text(int length) => Whole(new RsCall(P("ply_utf16"), [L("\"" + new string('x', length) + "\"")]));

  private static RsExpression Pieces(int length, bool joined) {
    var array = new RsArray([Whole(P("where0")), Text(length)]);
    return joined ? new RsReference(false, new RsMethodCall(array, "concat", [])) : new RsReference(false, array);
  }

  private static RsExpression Made(RsExpression argument) => new RsCall(P("TestCaseObject::new"), [P("aaaa"), P("bbbb"), argument, new RsReference(false, P("uri"))]);

  private static string Broken(int length, string pad, bool below) => (below ? "\n" + pad : "") + $"TestCaseObject::new(\n{pad}    aaaa,\n{pad}    bbbb,\n{pad}    &[\n{pad}        &where0[..],\n"
    + (below ? $"{pad}        &ply_utf16(\n{pad}            \"{new string('x', length)}\",\n{pad}        )[..],\n" : length <= 69 ? $"{pad}        &ply_utf16(\"{new string('x', length)}\")[..],\n" : $"{pad}        &ply_utf16(\"{new string('x', length)}\")\n{pad}            [..],\n")
    + $"{pad}    ]\n{pad}    .concat(),\n{pad}    &uri,\n{pad});\n";

  /// <summary>
  /// A let whose value holds, in the root of a chain, an element <c>&amp;x(..)[..]</c> one or two columns too wide (#4191,
  /// asymmetric/hawk.js; rustfmt 1.99.0): rustfmt writes <c>[..]</c> without measuring it, the chain's line passes the width,
  /// the chain fails, and choose_rhs puts the value below <c>=</c>, where the call of the element breaks. One column narrower
  /// the element fits its line; wider, its index goes on the next line, and the value stays on the let's line.
  /// </summary>
  [TestCase(69, "signing", "Rc<dyn TestCase>", false, TestName = "AnElementThatFitsItsLine_StaysOnTheLetsLine")]
  [TestCase(70, "signing", "Rc<dyn TestCase>", true, TestName = "AnElementOneColumnTooWide_PutsTheValueBelow")]
  [TestCase(71, "signing", "Rc<dyn TestCase>", true, TestName = "AnElementTwoColumnsTooWide_PutsTheValueBelow")]
  [TestCase(72, "signing", "Rc<dyn TestCase>", false, TestName = "AnElementThreeColumnsTooWide_TakesItsIndexOnTheNextLine")]
  [TestCase(70, "signing", null, true, TestName = "AnElementOneColumnTooWide_OfALetWithoutAType_PutsTheValueBelow")]
  public void ALetOfAChainWhoseRootIsTooWide_IsLaidOutAsRustfmtDoes(int length, string name, string? type, bool below) {
    var text = Body(new RsLet(name, false, type, Made(Pieces(length, true))));
    var expected = $"    let {name}{(type is null ? "" : ": " + type)} =" + (below ? "" : " ") + Broken(length, below ? "        " : "    ", below);
    Assert.That(text, Does.Contain(expected), text);
  }

  /// <summary>
  /// The same element where no chain measures it (#4191; rustfmt 1.99.0): an argument of a call, directly or in an array, keeps
  /// <c>[..]</c> on its line one or two columns too wide, and the let keeps its value on its line.
  /// </summary>
  [TestCase(74, false, TestName = "AnElementTooWideAsAnArgument_StaysOnItsLine")]
  [TestCase(70, true, TestName = "AnElementTooWideInAnArrayThatIsNoChain_StaysOnItsLine")]
  public void AnElementTooWideWhereNoChainMeasuresIt_StaysOnItsLine(int length, bool array) {
    var element = array ? $"        &[\n            &where0[..],\n            &ply_utf16(\"{new string('x', length)}\")[..],\n        ],\n"
      : $"        &ply_utf16(\"{new string('x', length)}\")[..],\n";
    var text = Body(new RsLet("direct", false, "Rc<dyn TestCase>", Made(array ? Pieces(length, false) : Text(length))));
    Assert.That(text, Does.Contain($"    let direct: Rc<dyn TestCase> = TestCaseObject::new(\n        aaaa,\n        bbbb,\n{element}        &uri,\n    );\n"), text);
  }
}
