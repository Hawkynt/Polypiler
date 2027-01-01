using System;
using System.Linq;
using NUnit.Framework;
using Polypiler.Core.Frontends.Kotlin;
using Polypiler.Core.IR;
using Polypiler.Prototype.Testing;

namespace Polypiler.Tests.Frontends.Kotlin;

/// <summary>
/// Patterns built when the program runs (#3761): <c>Regex.escape</c>, which is <c>Pattern.quote</c>, in a template of
/// constant text or alone, a <c>val</c> of such a template, and <c>replace</c> with a lambda. What a snippet computes in
/// the interpreter, with what <c>kotlinc</c> 2.4.21 on JDK 27 printed for the same code, and what is refused, with
/// kotlinc's value of each refused snippet beside it.
/// </summary>
[TestFixture]
public sealed class KotlinRegexTemplatesTests {

  private static IrModule Import(string source) {
    var result = KotlinFrontend.Import("Snippet.kt", source);
    return result.Module ?? throw new InvalidOperationException(string.Join(Environment.NewLine, result.Diagnostics));
  }

  private static string Run(string source, string text)
    => PrototypeFixture.InterpretedOutcome(Import(source), new PrototypeCall("f", [text]));

  private static string Diagnostics(string source) => string.Join("\n", KotlinFrontend.Import("Snippet.kt", source).Diagnostics.Select(diagnostic => diagnostic.ToString()));

  private const string Shader = "fun f(s: String): String {\n  val name = \"tex\"\n  val read = \"read_\"\n  var body = s\n  val calls = \"\\\\b(texture|textureLod|texelFetch|textureSize)\\\\s*\\\\(\\\\s*${Regex.escape(name)}\\\\s*,\\\\s*\"\n  body = body.replace(Regex(calls)) { \"$read${it.groupValues[1]}(\" }\n  return body\n}";
  private const string ShaderNone = "fun f(s: String): String {\n  val name = \"tex\"\n  val read = \"read_\"\n  var body = s\n  val calls = \"\\\\b(texture|textureLod|texelFetch|textureSize)\\\\s*\\\\(\\\\s*${Regex.escape(name)}\\\\s*,\\\\s*\"\n  body = body.replace(Regex(calls)) { \"$read${it.groupValues[1]}(\" }\n  return body\n}";
  private const string EscapePlain = "fun f(s: String): String = Regex.escape(s)";
  private const string EscapeMeta = "fun f(s: String): String = Regex.escape(s)";
  private const string EscapeQuoteEnd = "fun f(s: String): String = Regex.escape(s)";
  private const string EscapeEmpty = "fun f(s: String): String = Regex.escape(s) + Regex.escape(s).length";
  private const string Literal = "fun f(s: String): String = \"\" + Regex(\"<${Regex.escape(s)}>\").find(\"x<$s>y<a>\")?.range?.first";
  private const string LiteralClass = "fun f(s: String): String = \"\" + Regex(\"<${Regex.escape(s)}>\").containsMatchIn(\"<x>\")";
  private const string LiteralQuoteEnd = "fun f(s: String): String = \"\" + Regex(\"^${Regex.escape(s)}$\").matches(s)";
  private const string LiteralMeta = "fun f(s: String): String = \"\" + Regex(\"(${Regex.escape(s)})+\").find(\"q$s$s\")?.groupValues";
  private const string LiteralEmpty = "fun f(s: String): String = \"\" + Regex(\"a${Regex.escape(s)}b\").findAll(\"ab aab\").count()";
  private const string Alone = "fun f(s: String): String = \"\" + Regex(Regex.escape(s)).findAll(\"ab.c.\").count()";
  private const string AloneNone = "fun f(s: String): String = \"\" + Regex(Regex.escape(s)).containsMatchIn(\"abc\")";
  private const string Two = "fun f(s: String): String {\n  val a = s.substring(0, 1)\n  val b = s.substring(1)\n  return \"\" + Regex(\"${Regex.escape(a)}=${Regex.escape(b)}|${Regex.escape(b)}\").findAll(\"*=+ + *\").map { it.value }.toList()\n}";
  private const string Whole = "fun f(s: String): String = \"\" + Regex(\"${Regex.escape(s)}\\\\d\").matchEntire(\"${s}7\")?.value";
  private const string StartEnd = "fun f(s: String): String = s.replace(Regex(Regex.escape(\"ab\"))) { \"[\" + it.value + \"]\" }";
  private const string OptionalGroup = "fun f(s: String): String = s.replace(Regex(\"(x)?${Regex.escape(\"a\")}\")) { \"<\" + it.groupValues[1] + \">\" }";
  private const string LiteralResult = "fun f(s: String): String = s.replace(Regex(Regex.escape(\".\"))) { \"\\$1\\\\\" }";
  private const string LambdaEmptyEnd = "fun f(s: String): String = s.replace(Regex(\"b*\")) { \"-\" }";
  private const string LambdaEmptyAll = "fun f(s: String): String = s.replace(Regex(\"x*\")) { \"-\" }";
  private const string LambdaEmptyText = "fun f(s: String): String = s.replace(Regex(\"x*\")) { \"-\" }";
  private const string LambdaNoMatch = "fun f(s: String): String = s.replace(Regex(\"z\")) { \"-\" }";
  private const string LambdaRange = "fun f(s: String): String = Regex(\"[0-9]+\").replace(s) { \"\" + (it.value.toInt() * 2) + \"@\" + it.range.first }";
  private const string LambdaIt = "fun f(s: String): String = s.replace(Regex(\"(a)(b)?\")) { m -> m.groupValues.joinToString(\"|\") }";
  private const string HighAlone = "fun f(s: String): String = \"\" + Regex(Regex.escape(s.substring(0, 1))).findAll(\"\\uD83D\\uDE00\\uD83D\").map { it.range.first }.toList()";
  private const string LowAlone = "fun f(s: String): String = \"\" + Regex(Regex.escape(s.substring(1))).findAll(\"\\uD83D\\uDE00\\uDE00\").map { it.range.first }.toList()";
  private const string Pair = "fun f(s: String): String = \"\" + Regex(Regex.escape(s)).findAll(\"\\uD83D\\uDE00x\\uD83D\\uDE00\").map { it.range.first }.toList()";
  private const string HighThenLow = "fun f(s: String): String = \"\" + Regex(\"${Regex.escape(s.substring(0, 1))}${Regex.escape(s.substring(1))}\").findAll(\"\\uD83D\\uDE00\").count()";

  [TestCase(Shader, "vec4 a = texture(tex, uv); b = textureLod( tex ,uv,0.); c = texture(tex2, uv); d = mytexture(tex, uv); e = texelFetch(tex,p,0);", "vec4 a = read_texture(uv); b = read_textureLod(uv,0.); c = texture(tex2, uv); d = mytexture(tex, uv); e = read_texelFetch(p,0);", TestName = "Shader")]
  [TestCase(ShaderNone, "vec4 a = texture(other, uv);", "vec4 a = texture(other, uv);", TestName = "ShaderNone")]
  [TestCase(EscapePlain, "plain", "\\Qplain\\E", TestName = "EscapePlain")]
  [TestCase(EscapeMeta, "a.b*c[d]$^|(?)\\\\", "\\Qa.b*c[d]$^|(?)\\\\\\E", TestName = "EscapeMeta")]
  [TestCase(EscapeQuoteEnd, "x\\Ey\\E", "\\Qx\\E\\\\E\\Qy\\E\\\\E\\Q\\E", TestName = "EscapeQuoteEnd")]
  [TestCase(EscapeEmpty, "", "\\Q\\E4", TestName = "EscapeEmpty")]
  [TestCase(Literal, "a.b", "1", TestName = "Literal")]
  [TestCase(LiteralClass, "[x]", "false", TestName = "LiteralClass")]
  [TestCase(LiteralQuoteEnd, "x\\Ey\\E\\", "true", TestName = "LiteralQuoteEnd")]
  [TestCase(LiteralMeta, "a+?$^|", "[a+?$^|a+?$^|, a+?$^|]", TestName = "LiteralMeta")]
  [TestCase(LiteralEmpty, "", "2", TestName = "LiteralEmpty")]
  [TestCase(Alone, ".", "2", TestName = "Alone")]
  [TestCase(AloneNone, "b.", "false", TestName = "AloneNone")]
  [TestCase(Two, "*+", "[*=+, +]", TestName = "Two")]
  [TestCase(Whole, "1.5", "1.57", TestName = "Whole")]
  [TestCase(StartEnd, "abxab", "[ab]x[ab]", TestName = "StartEnd")]
  [TestCase(OptionalGroup, "xaa", "<x><>", TestName = "OptionalGroup")]
  [TestCase(LiteralResult, "a.b", "a$1\\b", TestName = "LiteralResult")]
  [TestCase(LambdaEmptyEnd, "ab", "-a-", TestName = "LambdaEmptyEnd")]
  [TestCase(LambdaEmptyAll, "abc", "-a-b-c-", TestName = "LambdaEmptyAll")]
  [TestCase(LambdaEmptyText, "", "-", TestName = "LambdaEmptyText")]
  [TestCase(LambdaNoMatch, "abc", "abc", TestName = "LambdaNoMatch")]
  [TestCase(LambdaRange, "a1b22c", "a2@1b44@3c", TestName = "LambdaRange")]
  [TestCase(LambdaIt, "abac", "ab|a|ba|a|c", TestName = "LambdaIt")]
  [TestCase(HighAlone, "\uD83D\uDE00", "[2]", TestName = "HighAlone")]
  [TestCase(LowAlone, "\uD83D\uDE00", "[2]", TestName = "LowAlone")]
  [TestCase(Pair, "\uD83D\uDE00", "[0, 3]", TestName = "Pair")]
  [TestCase(HighThenLow, "\uD83D\uDE00", "0", TestName = "HighThenLow")]
  public void APatternOfTheProgramsText_MatchesAsUnderKotlinc(string source, string text, string expected)
    => Assert.That(Run(source, text), Is.EqualTo(expected));

  private const string Logged = "var log = \"\"\nfun e(n: Int): Int { log += \"e$n;\"; return n }\nfun t(s: String): String { log += \"$s;\"; return s }\nfun rx(): Regex { log += \"rx;\"; return Regex(\"a\") }\n";
  private const string OrderEscape = Logged + "fun f(s: String): String = \"${t(\"a\")} ${Regex.escape(t(s))} ${t(\"c\")} $log\"";
  private const string OrderTwoEscapes = Logged + "fun f(s: String): String = \"\" + Regex(\"${Regex.escape(t(s))}-${Regex.escape(t(\"y\"))}\").matches(\"x-y\") + log";
  private const string OrderReplace = Logged + "fun f(s: String): String = \"${e(1)} ${s.replace(Regex(\"a\")) { \"\" + e(2) }} ${e(3)} $log\"";
  private const string OrderVariable = Logged + "fun f(s: String): String { var c = 7; return \"\" + c + s.replace(Regex(\"a\")) { c++; \"\" + c } + c }";
  private const string OrderRegexReceiver = Logged + "fun f(s: String): String = rx().replace(t(s)) { \"<\" + e(it.range.first) + \">\" } + log";
  private const string OrderStringReceiver = Logged + "fun f(s: String): String = t(s).replace(rx()) { \"<\" + e(it.range.first) + \">\" } + log";
  private const string OrderSafeCall = Logged + "fun f(s: String): String { val k: String? = s; return \"\" + e(1) + k?.replace(Regex(\"a\")) { t(\"b\") } + log }";
  private const string OrderSafeCallOfNull = Logged + "fun f(s: String): String { val k: String? = if (s == \"\") null else s; return \"\" + e(1) + k?.replace(Regex(\"a\")) { t(\"b\") } + e(2) + log }";
  private const string OrderSmartCast = Logged + "fun f(s: String): String { val k: String? = s; if (k == null) return \"\"; return \"\" + e(1) + k.replace(Regex(\"a\")) { t(\"b\") } + log }";
  private const string ElvisReplaceNotRun = Logged + "fun f(s: String): String { val k: String? = s; return (k ?: \"a\".replace(Regex(\"a\")) { t(\"no\") }) + log }";
  private const string ElvisReplaceRun = Logged + "fun f(s: String): String { val k: String? = if (s == \"\") null else s; return (k ?: \"x\".replace(Regex(\"x\")) { t(\"n\") }) + log }";
  private const string ElvisEscapeNotRun = Logged + "fun f(s: String): String { val k: String? = s; val r = k ?: Regex.escape(t(\"no\")); return \"$r$log\" }";
  private const string ShortCircuit = Logged + "fun f(s: String): String { val r = s == \"\" && Regex(Regex.escape(t(\"q\"))).matches(\"q\"); return \"$r$log\" }";
  private const string ChangedAfterVal = Logged + "fun f(s: String): String { var x = s; val p = \"^${Regex.escape(x)}$\"; x = \"zz\"; return \"\" + Regex(p).matches(\"a.\") + x }";
  private const string NullableEscape = Logged + "fun f(s: String): String { val k: String? = if (s == \"\") null else s; return \"\" + (k != null && Regex(\"a|${Regex.escape(k)}\").matches(\"q\")) }";
  private const string NullableEscapeOfNull = Logged + "fun f(s: String): String { val k: String? = if (s == \"\") null else s; return \"\" + (k != null && Regex(Regex.escape(k)).matches(\"q\")) }";
  private const string LambdaThrows = Logged + "fun f(s: String): String = try { \"\" + e(1) + s.replace(Regex(\"b\")) { throw IllegalStateException(\"no \" + it.value) } } catch (x: IllegalStateException) { \"caught \" + x.message + log }";
  private const string LambdaThrowsNoMatch = Logged + "fun f(s: String): String = s.replace(Regex(\"z\")) { throw IllegalStateException(\"no\") }";
  private const string LambdaReturns = Logged + "fun f(s: String): String = s.replace(Regex(\"b\")) { return@replace \"q\" }";
  private const string ValueInOrder = "fun e(s: String): String = s\nfun f(s: String): String {\n  val p = \"${Regex.escape(s)}b\"\n  return e(s) + \"ab\".replace(Regex(p)) { \"#\" }\n}";
  private const string OrderPatternArgument = Logged + "fun h(a: Int, r: Regex, b: Int): String = \"$a${r.containsMatchIn(\"<a.>\")}$b\"\nfun f(s: String): String = h(e(1), Regex(\"<${Regex.escape(t(s))}>\"), e(2)) + log";
  private const string OrderChangedBetween = "fun f(s: String): String { var x = s; return \"$x${Regex.escape(x)}${\"zz\".replace(Regex(Regex.escape(\"z\"))) { x += \"b\"; x }}$x${Regex.escape(x)}\" }";

  // What stands before Regex.escape, or a replace with a lambda, in its expression is evaluated before it; the right side of
  // ?: and of && only where Kotlin evaluates it; a lambda that only throws has no result.
  [TestCase(OrderEscape, "b", "a \\Qb\\E c a;b;c;", TestName = "OrderEscape")]
  [TestCase(OrderTwoEscapes, "x", "truex;y;", TestName = "OrderTwoEscapes")]
  [TestCase(OrderReplace, "aba", "1 2b2 3 e1;e2;e2;e3;", TestName = "OrderReplace")]
  [TestCase(OrderVariable, "aaa", "7891010", TestName = "OrderVariable")]
  [TestCase(OrderRegexReceiver, "banana", "b<1>n<3>n<5>rx;banana;e1;e3;e5;", TestName = "OrderRegexReceiver")]
  [TestCase(OrderStringReceiver, "banana", "b<1>n<3>n<5>banana;rx;e1;e3;e5;", TestName = "OrderStringReceiver")]
  [TestCase(OrderSafeCall, "ca", "1cbe1;b;", TestName = "OrderSafeCall")]
  [TestCase(OrderSafeCallOfNull, "", "1null2e1;e2;", TestName = "OrderSafeCallOfNull")]
  [TestCase(OrderSmartCast, "ca", "1cbe1;b;", TestName = "OrderSmartCast")]
  [TestCase(ElvisReplaceNotRun, "v", "v", TestName = "ElvisReplaceNotRun")]
  [TestCase(ElvisReplaceRun, "", "nn;", TestName = "ElvisReplaceRun")]
  [TestCase(ElvisEscapeNotRun, "v", "v", TestName = "ElvisEscapeNotRun")]
  [TestCase(ShortCircuit, "v", "false", TestName = "ShortCircuit")]
  [TestCase(ChangedAfterVal, "a.", "truezz", TestName = "ChangedAfterVal")]
  [TestCase(NullableEscape, "q", "true", TestName = "NullableEscape")]
  [TestCase(NullableEscapeOfNull, "", "false", TestName = "NullableEscapeOfNull")]
  [TestCase(LambdaThrows, "ab", "caught no be1;", TestName = "LambdaThrows")]
  [TestCase(LambdaThrowsNoMatch, "ab", "ab", TestName = "LambdaThrowsNoMatch")]
  [TestCase(LambdaReturns, "ab", "aq", TestName = "LambdaReturns")]
  [TestCase(ValueInOrder, "a", "a#", TestName = "ValueInOrder")]
  [TestCase(OrderPatternArgument, "a.", "1true2e1;a.;e2;", TestName = "OrderPatternArgument")]
  [TestCase(OrderChangedBetween, "a", "a\\Qa\\Eababbabb\\Qabb\\E", TestName = "OrderChangedBetween")]
  public void APatternAndALambda_RunWhereKotlinRunsThem(string source, string text, string expected)
    => Assert.That(Run(source, text), Is.EqualTo(expected));

  // Where nothing before it could tell, the loop of a replace stands before its statement and no lambda is called.
  [Test]
  public void AReplaceNothingStandsBefore_IsALoopOfItsFunction()
    => Assert.That(IrPrinter.Print(Import(StartEnd)), Does.Not.Contain("invoke"));

  private const string Split = "fun f(s: String): String = \"\" + \"a.b..c\".split(Regex(\"${Regex.escape(s)}+\"))";
  private const string LocalFunction = "fun f(s: String): String {\n  val p = \"<${Regex.escape(s)}>\"\n  fun g(t: String) = Regex(p).containsMatchIn(t)\n  return \"\" + g(\"<a>\") + g(\"<b>\")\n}";
  private const string Lambda = "fun f(s: String): String {\n  val p = \"<${Regex.escape(s)}>\"\n  val g = { t: String -> Regex(p).containsMatchIn(t) }\n  return \"\" + g(\"<a>\") + g(\"<b>\")\n}";
  private const string Possessive = "fun f(s: String): String = \"\" + Regex(\"a++${Regex.escape(s)}\").containsMatchIn(\"aa.\")";
  private const string JavaProperty = "fun f(s: String): String = \"\" + Regex(\"\\\\p{javaLowerCase}${Regex.escape(s)}\").containsMatchIn(\"a.\")";
  private const string IgnoreCase = "fun f(s: String): String = \"\" + Regex(\"${Regex.escape(s)}\", RegexOption.IGNORE_CASE).containsMatchIn(\"A\")";
  private const string InlineCase = "fun f(s: String): String = \"\" + Regex(\"(?i)${Regex.escape(s)}\").containsMatchIn(\"A\")";
  private const string Quantified = "fun f(s: String): String = \"\" + Regex(\"${Regex.escape(s)}+\").find(\"abb\")?.value";
  private const string InClass = "fun f(s: String): String = \"\" + Regex(\"[${Regex.escape(s)}]\").findAll(\"a-c\").count()";
  private const string AfterBackslash = "fun f(s: String): String = \"\" + Regex(\"\\\\${Regex.escape(s)}\").containsMatchIn(\"\\\\Qx\")";
  private const string NotText = "fun f(s: String): String = Regex.escape(s.length)";
  private const string Mixed = "fun f(s: String): String = \"\" + Regex(\"<${Regex.escape(s)}$s>\").containsMatchIn(\"<aa>\")";
  private const string Raw = "fun f(s: String): String = \"\" + Regex(\"<$s>\").containsMatchIn(\"<a>\")";
  private const string Mutable = "fun f(s: String): String {\n  var p = \"<${Regex.escape(s)}>\"\n  return \"\" + Regex(p).containsMatchIn(\"<a>\")\n}";

  // kotlinc: "[a, b, c]" of "."
  [TestCase(Split, "a regular expression with a quantifier after Regex.escape is outside the imported subset", TestName = "Split")]
  // kotlinc: "truefalse" of "a"
  [TestCase(LocalFunction, "a Regex of a pattern known only when the program runs is outside the imported subset: one of constant text and Regex.escape, as a template or a val of one in the same function, is in it", TestName = "LocalFunction")]
  // kotlinc: "truefalse" of "a"
  [TestCase(Lambda, "a Regex of a pattern known only when the program runs is outside the imported subset: one of constant text and Regex.escape, as a template or a val of one in the same function, is in it", TestName = "Lambda")]
  // kotlinc: "true" of "."
  [TestCase(Possessive, "a regular expression with a possessive quantifier is outside the imported subset", TestName = "Possessive")]
  // kotlinc: "true" of "."
  [TestCase(JavaProperty, "a regular expression with a property escape is outside the imported subset", TestName = "JavaProperty")]
  // kotlinc: "true" of "a"
  [TestCase(IgnoreCase, "a regular expression with Regex.escape where case is ignored is outside the imported subset", TestName = "IgnoreCase")]
  // kotlinc: "true" of "a"
  [TestCase(InlineCase, "a regular expression with Regex.escape where case is ignored is outside the imported subset", TestName = "InlineCase")]
  // kotlinc: "abb" of "ab"
  [TestCase(Quantified, "a regular expression with a quantifier after Regex.escape is outside the imported subset", TestName = "Quantified")]
  // kotlinc: "3" of "a-c"
  [TestCase(InClass, "a regular expression with Regex.escape inside a class, after a backslash or in the syntax of a group is outside the imported subset", TestName = "InClass")]
  // kotlinc: "THROWS PatternSyntaxException: Illegal/unsupported escape sequence near index 5\n\\\\Qx\\E\n     ^" of "x"
  [TestCase(AfterBackslash, "a regular expression with Regex.escape inside a class, after a backslash or in the syntax of a group is outside the imported subset", TestName = "AfterBackslash")]
  // kotlinc: does not compile: Regex.escape takes a String
  [TestCase(NotText, "Regex.escape takes a String", TestName = "NotText")]
  // kotlinc: "true" of "a"
  [TestCase(Mixed, "a Regex of a pattern known only when the program runs is outside the imported subset", TestName = "Mixed")]
  // kotlinc: "true" of "a"
  [TestCase(Raw, "a Regex of a pattern known only when the program runs is outside the imported subset", TestName = "Raw")]
  // kotlinc: "true" of "a"
  [TestCase(Mutable, "a Regex of a pattern known only when the program runs is outside the imported subset", TestName = "Mutable")]
  public void APatternTheSubsetCannotTranslate_IsRefusedByName(string source, string named)
    => Assert.That(Diagnostics(source), Does.Contain(named));
}
