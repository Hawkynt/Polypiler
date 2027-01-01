using System;
using System.Linq;
using NUnit.Framework;
using Polypiler.Core.DataFlow;
using Polypiler.Core.IR;

namespace Polypiler.Tests.DataFlow;

/// <summary>
/// <see cref="DirText"/>: the test design of #2206. Every text below is canonical, so the oracle is the
/// round trip itself: parsed and printed, it is the same text (rows 1, 2 and 5 to 8). Text that is not
/// valid is refused with <c>PLY4106</c> and the line (rows 3 and 4).
/// </summary>
[TestFixture]
public sealed class DirTextTests {

  /// <summary>The loop of the acceptance scenario.</summary>
  public const string Sum = """
    fn sum(n: i32) -> i32 {
    entry: jump loop(0, 0)
    loop(i: i32, s: i32):
      c = lt.i32 i, n
      branch c, body(), exit(s)
    body():
      s2 = add.i32 s, i
      i2 = add.i32 i, 1
      jump loop(i2, s2)
    exit(r: i32): return r
    }
    """;

  /// <summary>The text of a raw literal as the printer writes it: a checkout with CR LF gives the literal CR LF line ends.</summary>
  internal static string Lf(string text) => text.ReplaceLineEndings("\n");

  private static void AssertRoundTrip(string text) => Assert.That(DirText.Print(DirText.Parse(text)), Is.EqualTo(Lf(text)));

  /// <summary>Row 1: the loop with block parameters.</summary>
  [Test]
  public void ALoopWithBlockParameters_RoundTrips() {
    AssertRoundTrip(Sum);
    var function = DirText.Parse(Sum);
    Assert.Multiple(() => {
      Assert.That(function.Name, Is.EqualTo("sum"));
      Assert.That(function.ReturnType, Is.EqualTo(IrType.I32));
      Assert.That(function.Blocks, Has.Count.EqualTo(4));
      Assert.That(function.Parameters.Select(function.NameOf), Is.EqualTo(new[] { "n" }));
      Assert.That(function.ParametersOf(function.Blocks[1]).Select(function.TypeOf), Is.EqualTo(new[] { IrType.I32, IrType.I32 }));
      Assert.That(function.TypeOf(function.InstructionsOf(function.Blocks[1])[0]), Is.EqualTo(IrType.Bool));
    });
  }

  /// <summary>Row 2: an indirect transfer whose targets are not known, and one whose targets are.</summary>
  [TestCase("fn f(t: u64) {\nentry: indirect_jump t -> unresolved\n}")]
  [TestCase("fn f(t: u64) {\nentry: indirect_jump t -> [a(), b(t)]\na(): return\nb(x: u64): trap\n}")]
  [TestCase("fn f(t: u64) {\nentry: indirect_jump t -> []\n}")]
  public void AnIndirectTransfer_RoundTrips(string text) => AssertRoundTrip(text);

  /// <summary>Row 5: a function whose entry block only returns.</summary>
  [TestCase("fn f() {\nentry: return\n}")]
  [TestCase("fn f(x: i64) -> i64 {\nentry: return x\n}")]
  [TestCase("fn f() -> i32 {\nentry: return 7\n}")]
  public void AnEmptyBody_RoundTrips(string text) => AssertRoundTrip(text);

  /// <summary>Row 6: a block with no parameters, and one with 64.</summary>
  [Test]
  public void BlocksWithNoneAndWith64Parameters_RoundTrip() {
    var names = Enumerable.Range(0, 64).Select(i => "p" + i).ToArray();
    var text = $"fn f() {{\nentry: jump wide({string.Join(", ", Enumerable.Range(0, 64))})\nwide({string.Join(", ", names.Select(n => n + ": i32"))}): jump none()\nnone(): return\n}}";
    AssertRoundTrip(text);
    var function = DirText.Parse(text);
    Assert.That(function.ParametersOf(function.Blocks[1]), Has.Count.EqualTo(64));
  }

  /// <summary>Row 7: each kind of terminator.</summary>
  [TestCase("fn f() {\nentry: jump next()\nnext(): return\n}", TestName = "Jump")]
  [TestCase("fn f(c: bool) -> i32 {\nentry: branch c, yes(1), no()\nyes(x: i32): return x\nno(): return 0\n}", TestName = "Branch")]
  [TestCase("fn f(v: i32) -> i32 {\nentry: switch v, 1: one(), -2: two(v), default: other()\none(): return 1\ntwo(x: i32): return x\nother(): return 0\n}", TestName = "Switch")]
  [TestCase("fn f(v: i32) {\nentry: switch v, default: done()\ndone(): return\n}", TestName = "Switch with a default alone")]
  [TestCase("fn f(t: u64) {\nentry: indirect_jump t -> [a()]\na(): return\n}", TestName = "IndirectJump")]
  [TestCase("fn f() {\nentry: return\n}", TestName = "Return")]
  [TestCase("fn f() -> i32 {\nentry: trap\n}", TestName = "Trap")]
  [TestCase("fn f() {\nentry: branch true, a(), a()\na(): return\n}", TestName = "Branch on a constant")]
  public void EachTerminatorKind_RoundTrips(string text) => AssertRoundTrip(text);

  /// <summary>Row 8: each family of operations.</summary>
  [TestCase("x = add.i32 a, 1\n  y = shl.i32 x, 3\n  z = ge.i32 y, a\n  w = logical_and.bool z, true", TestName = "Binary")]
  [TestCase("x = neg.i32 a\n  y = not.i32 x\n  z = neg_checked.i32 y", TestName = "Unary")]
  [TestCase("x = popcount.i32 a\n  y = min.i32 x, 4:i32\n  z = rotateleft.i32 y, 1:i32", TestName = "Intrinsic")]
  [TestCase("x = convert_wrap.i64 a\n  y = convert_saturate.u8 x\n  z = convert_trap.f64 5:i32", TestName = "Conversion")]
  [TestCase("x = call.i32 @g(a, 2:i64, true)\n  call @h()", TestName = "Call")]
  [TestCase("x = load_element.i32 arr, a\n  store_element arr, 0, x", TestName = "Load and store")]
  [TestCase("x = array_length.i32 arr\n  y = new_array.i64[] x\n  z = new_array.u8[] 4", TestName = "Length and new array")]
  [TestCase("x = host_arguments.str[]\n  host_writeoutput s", TestName = "Host")]
  public void EachOperationFamily_RoundTrips(string instructions)
    => AssertRoundTrip($"fn f(a: i32, arr: i32[], s: str) {{\nentry:\n  {instructions}\n  return\n}}");

  /// <summary>Constants keep their exact value: the extremes of every integer type, and floating-point numbers with their bits.</summary>
  [TestCase("i8", "-128")]
  [TestCase("u8", "255")]
  [TestCase("i16", "-32768")]
  [TestCase("u16", "65535")]
  [TestCase("i32", "-2147483648")]
  [TestCase("u32", "4294967295")]
  [TestCase("i64", "-9223372036854775808")]
  [TestCase("u64", "18446744073709551615")]
  [TestCase("f64", "0.1")]
  [TestCase("f64", "-0")]
  [TestCase("f64", "1E+300")]
  [TestCase("f64", "inf")]
  [TestCase("f64", "-inf")]
  [TestCase("f64", "0xFFF8000000000000")]
  [TestCase("f64", "0x7FF8000000000001")]
  [TestCase("f32", "0.1")]
  [TestCase("f32", "-inf")]
  [TestCase("f32", "0x7FC00001")]
  [TestCase("bool", "false")]
  public void AConstant_RoundTrips(string type, string literal)
    => AssertRoundTrip($"fn f() -> {type} {{\nentry: return {literal}\n}}");

  /// <summary>Every type with a text form round-trips as the type of a parameter.</summary>
  [TestCase("bool")]
  [TestCase("f32")]
  [TestCase("bigint")]
  [TestCase("variant")]
  [TestCase("str")]
  [TestCase("u8*")]
  [TestCase("void*")]
  [TestCase("i32[]")]
  [TestCase("i32[][]")]
  [TestCase("span<u8>")]
  [TestCase("memory<i64>")]
  [TestCase("i32?")]
  [TestCase("u8*[]")]
  public void AType_RoundTrips(string type) => AssertRoundTrip($"fn f(x: {type}) {{\nentry: return\n}}");

  /// <summary>Values and blocks without names get the next free number, not one a named value already has.</summary>
  [Test]
  public void ValuesWithoutNames_GetFreeNumbers() {
    var function = new DirFunction("f", IrType.I32);
    var taken = function.AddParameter(function.Entry, IrType.I32, "v0");
    var next = function.AddBlock();
    var named = function.AddBlock("b0");
    var parameter = function.AddParameter(next, IrType.I32);
    var sum = function.Append(next, new DirBinary(IrBinaryOp.Add), IrType.I32, [parameter, taken]);
    function.SetTerminator(function.Entry, new DirJump(new DirEdge(next, [taken])));
    function.SetTerminator(next, new DirJump(new DirEdge(named, [])));
    function.SetTerminator(named, new DirReturn(sum));
    var text = DirText.Print(function);
    Assert.That(text, Is.EqualTo("fn f(v0: i32) -> i32 {\nb1: jump b2(v0)\nb2(v1: i32):\n  v2 = add.i32 v1, v0\n  jump b0()\nb0(): return v2\n}"));
    AssertRoundTrip(text);
  }

  /// <summary>Uses read the replacement once <see cref="DirFunction.ReplaceUses"/> recorded it.</summary>
  [Test]
  public void AReplacedValue_PrintsAsItsReplacement() {
    var function = DirText.Parse("fn f(a: i32) -> i32 {\nentry:\n  x = add.i32 a, 0\n  y = mul.i32 x, 2\n  return y\n}");
    var x = function.InstructionsOf(function.Entry)[0];
    function.ReplaceUses(x, function.Parameters[0]);
    Assert.That(DirText.Print(function), Is.EqualTo("fn f(a: i32) -> i32 {\nentry:\n  x = add.i32 a, 0\n  y = mul.i32 a, 2\n  return y\n}"));
  }

  /// <summary>Text with <c>\r\n</c>, blank lines and a block on one line with its instructions still reads.</summary>
  [Test]
  public void LooseText_Reads() {
    var function = DirText.Parse("\r\n  fn f() -> i32 {\r\n\r\nentry:   x = add.i32 1, 2\r\n  return x }\r\n");
    Assert.That(DirText.Print(function), Is.EqualTo("fn f() -> i32 {\nentry:\n  x = add.i32 1, 2\n  return x\n}"));
  }

  /// <summary>Rows 3 and 4, and every other way text is refused: <c>PLY4106</c> with the line and the reason.</summary>
  [TestCase("fn f() { entry: jump nowhere( }", 1, "expected a value but found '}'", TestName = "Unbalanced parenthesis")]
  [TestCase("fn f() -> i32 {\nentry:\n  x = frob.i32 1\n  return x\n}", 3, "'frob' is not a DIR operation", TestName = "Unknown opcode")]
  [TestCase("", 1, "expected 'fn' but found the end of the text", TestName = "Empty text")]
  [TestCase("fn f() {\n}", 2, "the function 'f' has no entry block", TestName = "No block")]
  [TestCase("fn f() {\nentry: return\n", 3, "expected a block or '}' but found the end of the text", TestName = "Unclosed function")]
  [TestCase("fn f() {\nentry: return\n} x", 3, "expected the end of the text after '}' but found 'x'", TestName = "Text after the function")]
  [TestCase("fn f() {\nentry(x: i32): return\n}", 2, "the entry block 'entry' takes the parameters of the function, not its own", TestName = "Entry with parameters")]
  [TestCase("fn f() {\nentry:\n}", 3, "the block 'entry' has no terminator", TestName = "No terminator before the end")]
  [TestCase("fn f() {\nentry:\nnext(): return\n}", 3, "the block 'entry' has no terminator before the block 'next'", TestName = "No terminator before a block")]
  [TestCase("fn f() {\nentry: return 1\n}", 2, "expected the end of the line but found '1'", TestName = "Value returned from void")]
  [TestCase("fn f(a: i32) -> i32 {\nentry:\n  x = add a, 1\n  return x\n}", 3, "'add' needs the type of its operands, as 'add.i32'", TestName = "Binary without type")]
  [TestCase("fn f(a: i32[]) {\nentry:\n  x = store_element a, 0, 1:i32\n  return\n}", 3, "'x' names no value: 'store_element' without a type other than void defines none", TestName = "Name of no value")]
  [TestCase("fn f(a: i32) {\nentry:\n  popcount.i32 a\n  return\n}", 3, "'popcount' defines a value of type i32 and needs a name, as 'x = popcount.i32'", TestName = "Value without a name")]
  [TestCase("fn f() {\nentry:\n  x = call.i32 g()\n  return\n}", 3, "expected '@' but found 'g()'", TestName = "Call without @")]
  [TestCase("fn f(a: i32) -> i32 {\nentry: return b\n}", 2, "'b' is not defined", TestName = "Undefined value")]
  [TestCase("fn f(a: i32) {\nentry: jump a()\n}", 2, "'a' is not a block", TestName = "Undefined block")]
  [TestCase("fn f(a: i32, a: i32) {\nentry: return\n}", 1, "the value 'a' is defined twice", TestName = "Value defined twice")]
  [TestCase("fn f() {\nentry: jump x()\nx(): jump x()\nx(): return\n}", 4, "the block 'x' is defined twice", TestName = "Block defined twice")]
  [TestCase("fn f() {\nentry: jump entry()\nentry(): return\n}", 3, "the block 'entry' is defined twice", TestName = "Block named as the entry")]
  [TestCase("fn f(true: bool) {\nentry: return\n}", 1, "'true' is a keyword, not a name", TestName = "Keyword as a name")]
  [TestCase("fn f(x: void) {\nentry: return\n}", 1, "the parameter 'x' has type void", TestName = "Parameter of type void")]
  [TestCase("fn f() {\nentry: jump b(x: void)\nb(x: void): return\n}", 2, "expected ')' but found ':'", TestName = "Typed name")]
  [TestCase("fn f() {\nentry: jump b()\nb(x: void): return\n}", 3, "the parameter 'x' has type void", TestName = "Block parameter of type void")]
  [TestCase("fn f(x: frob) {\nentry: return\n}", 1, "expected a type but found 'frob)'", TestName = "Unknown type")]
  [TestCase("fn f(x: void?) {\nentry: return\n}", 1, "expected a type but found 'void?)'", TestName = "Type the IR refuses")]
  [TestCase("fn f() {\nentry:\n  call @g(5)\n  return\n}", 3, "the type of '5' is not known here; write it as '5:i32' or with its type", TestName = "Constant of no known type")]
  [TestCase("fn f() -> u8 {\nentry: return 256\n}", 2, "'256' is not a value of u8", TestName = "Constant out of range")]
  [TestCase("fn f() -> i32 {\nentry: return true\n}", 2, "'true' is not a value of i32", TestName = "Truth value of a number type")]
  [TestCase("fn f() -> str {\nentry: return 1\n}", 2, "a constant is a truth value or a number, not str", TestName = "Constant of a type without constants")]
  [TestCase("fn f() -> i32 {\nentry: return -\n}", 2, "expected a number but found '-'", TestName = "Minus alone")]
  [TestCase("fn f(v: i32) {\nentry: switch v, x: a(), default: a()\na(): return\n}", 2, "'x' is not a case label: an integer", TestName = "Case label that is no number")]
  [TestCase("fn f(v: i32) {\nentry: switch v, 1.5: a(), default: a()\na(): return\n}", 2, "'1.5' is not a case label: an integer", TestName = "Case label with a fraction")]
  [TestCase("fn f(t: u64) {\nentry: indirect_jump t unresolved\n}", 2, "expected '->' and the targets but found 'unresolved'", TestName = "Indirect jump without an arrow")]
  [TestCase("fn f(t: u64) {\nentry: indirect_jump t -> [a() b()]\na(): return\n}", 2, "expected ']' but found 'b()]'", TestName = "Unclosed target list")]
  [TestCase("fn f() {\nentry: jump a()\na(): return\n}\n\n", 0, null, TestName = "Blank lines after the function")]
  [TestCase("fn f( {\nentry: return\n}", 1, "expected the name of a parameter but found '{'", TestName = "Unclosed parameters")]
  [TestCase("fn {\nentry: return\n}", 1, "expected the name of the function but found '{'", TestName = "No function name")]
  [TestCase("fn f() {\n1: return\n}", 2, "expected a block label but found '1:'", TestName = "Block label that is no name")]
  [TestCase("fn f() {\nentry: = add.i32 1, 2\n}", 2, "expected an instruction or a terminator but found '='", TestName = "Statement without a word")]
  public void InvalidText_IsRefused(string text, int line, string? reason) {
    if (reason is null) {
      Assert.That(() => DirText.Parse(text), Throws.Nothing);
      return;
    }

    var error = Assert.Throws<DirException>(() => DirText.Parse(text))!;
    Assert.Multiple(() => {
      Assert.That(error.Diagnostic.Code, Is.EqualTo("PLY4106"));
      Assert.That(error.Diagnostic.Line, Is.EqualTo(line));
      Assert.That(error.Diagnostic.Message, Is.EqualTo($"DIR text line {line}: {reason}"));
    });
  }

  /// <summary>A function that cannot be printed: a block without a terminator, and a type without a text form.</summary>
  [Test]
  public void AnIncompleteFunction_IsNotPrinted() {
    var function = new DirFunction("f", IrType.Void);
    Assert.That(() => DirText.Print(function), Throws.InvalidOperationException.With.Message.Contains("has no terminator"));

    var tagged = new DirFunction("g", IrType.I64.As(IrLogicalType.Currency));
    tagged.SetTerminator(tagged.Entry, DirTrap.Instance);
    Assert.That(() => DirText.Print(tagged), Throws.ArgumentException.With.Message.Contains("has no DIR text form"));
  }

  /// <summary>The arguments are checked.</summary>
  [Test]
  public void NullArguments_AreRefused() => Assert.Multiple(() => {
    Assert.That(() => DirText.Print(null!), Throws.ArgumentNullException);
    Assert.That(() => DirText.Parse(null!), Throws.ArgumentNullException);
  });

}
