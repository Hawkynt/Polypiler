using System;
using System.Linq;
using NUnit.Framework;
using Polypiler.Backends.Testing;
using Polypiler.Core.Backends.CSharp;
using Polypiler.Core.Frontends.Kotlin;
using Polypiler.Core.IR;
using Polypiler.Prototype.Testing;

namespace Polypiler.Tests.Frontends.Kotlin;

/// <summary>
/// <c>StringBuilder</c> and <c>buildString { … }</c> (#3395): what a snippet computes in the interpreter, with what
/// <c>kotlinc</c> 2.4.21 on JDK 27 printed for the same code; the C#; and what is refused.
/// </summary>
[TestFixture]
public sealed class KotlinStringBuildersTests {

  private static IrModule Import(string source) {
    var result = KotlinFrontend.Import("Snippet.kt", source);
    return result.Module ?? throw new InvalidOperationException(string.Join(Environment.NewLine, result.Diagnostics));
  }

  private static string Run(string source, int a)
    => PrototypeFixture.InterpretedOutcome(Import(source), new PrototypeCall("f", [a]));

  /// <summary>A body that may throw, as <c>f(a)</c>: its text, or the message of the index or size failure it threw.</summary>
  private static string Caught(string body)
    => $"fun f(a: Int): String = try {{ \"\" + {body} }} catch (e: IndexOutOfBoundsException) {{ \"index: \" + e.message }} catch (e: NegativeArraySizeException) {{ \"size: \" + e.message }}";

  private const string Controls = "fun f(a: Int): String = buildString { for (c in \"a\\u0001b\".substring(0, a)) append(if (c.code < 32) ' ' else c) }";
  private const string Overloads = "fun f(a: Int): String { val n: String? = if (a > 0) null else \"n\"\n  return buildString { append(\"x\"); append(a); append(2L); append(1.5); append(true); append('c'); append(n) } }";
  private const string Lines = "fun f(a: Int): String = \"[\" + buildString { appendLine(\"a\"); repeat(a) { appendLine() } } + \"]\"";
  private const string Receiver = "fun f(a: Int): String = buildString { append(\"abc\".substring(0, a)); append(length); append(get(0)); append(this[a - 1]); this.append(this.length) }";
  private const string Capacity = "fun f(a: Int): String = buildString(a) { append(\"cap\") }";
  private const string Cut = "fun f(a: Int): String = buildString { append(\"abc\"); setLength(a); append(\"z\") }";
  private const string Padded = "fun f(a: Int): String { val s = StringBuilder(\"ab\")\n  s.setLength(a)\n  return s.toString().map { it.code }.toString() }";
  private const string Inserted = "fun f(a: Int): String = buildString { append(\"abc\"); insert(a, \"<\"); reverse() }";
  private const string Deleted = "fun f(a: Int): String = buildString { append(\"abc\"); deleteCharAt(a) }";
  private const string Local = "fun f(a: Int): String { val sb = StringBuilder()\n  sb.append(\"ab\").append(a)\n  return \"${sb.isNotEmpty()} ${sb.length} $sb\" }";
  private const string Cleared = "fun f(a: Int): String { val sb = StringBuilder(\"q\")\n  if (a > 0) sb.clear()\n  return \"[\" + sb + \"] \" + sb.isNotEmpty() + \" \" + sb.isEmpty() }";
  private const string Shared = "fun add(b: StringBuilder, a: Int) { repeat(a) { b.append(\"z\") } }\nfun f(a: Int): String { val sb = StringBuilder()\n  add(sb, a)\n  return sb.toString() }";
  private const string Chain = "fun f(a: Int): Int = StringBuilder(\"abc\").append(\"d\".repeat(a)).length";
  private const string Texts = "fun f(a: Int): String { val s = StringBuilder(\"x\".repeat(a))\n  return \"$s|\" + s + \"|\" + s.toString() + \"|\" + s.isEmpty() }";
  private const string Values = "fun f(a: Int): String { val n: Int? = if (a > 0) null else a\n  return StringBuilder().append(n).append(1.0f).append('c'.code).append(-0.0).append(10L).append(a > 0).toString() }";
  private const string AppendLines = "fun f(a: Int): Int = StringBuilder().appendLine(a).appendLine().toString().length";
  private const string Equality = "fun f(a: Int): String { val b = StringBuilder(\"ab\")\n  val c = if (a > 0) b else StringBuilder(\"ab\")\n  return \"${b == c} ${b == StringBuilder(\"ab\")}\" }";
  private const string Copied = "fun f(a: Int): String { val b = StringBuilder(\"ab\")\n  val c = StringBuilder(b)\n  c.append(a)\n  return \"$b $c\" }";
  private const string Typed = "fun f(a: Int): String { val s: String = buildString { append(a) }\n  return s.uppercase() + s.length }";
  private const string Property = "class Log { val sb: StringBuilder = StringBuilder()\n  fun add(a: Int): Log { sb.append(a).append(';'); return this } }\nfun f(a: Int): String = Log().add(a).add(a + 1).sb.toString()";
  private const string Nested = "fun f(a: Int): String = buildString { append(\"<\"); val xs = buildList { add(a); add(a + 1) }\n  append(xs); append(xs.size); append(\">\") }";
  private const string Inner = "fun f(a: Int): String = buildString { append(\"[\"); append(buildString { append(a); append(length) }); append(length); append(\"]\") }";
  private const string Indexed = "fun f(a: Int): String { val sb = StringBuilder(\"xyz\")\n  return \"${sb[a]}${sb.get(a)}\" }";
  private const string Ordered = "fun f(a: Int): String { val sb = StringBuilder(\"ab\")\n  return \"\" + sb.length + sb[a] + sb.append(\"cd\").deleteCharAt(0) + sb.length + sb.clear() + sb.isEmpty() }";
  private const string Chosen = "fun f(a: Int): String = \"${if (a > 0) 'x' else 'y'}\" + (if (a > 0) 'p' else 'q') + ((if (a > 0) 'b' else 'a') - 'a')";
  private const string Emptied = "fun f(a: Int): String = \"[\" + buildString { repeat(a) { append('.') } } + \"]\"";

  [TestCase(Controls, 0, "")]
  [TestCase(Controls, 3, "a b")]
  [TestCase(Overloads, 1, "x121.5truecnull")]
  [TestCase(Overloads, -1, "x-121.5truecn")]
  [TestCase(Lines, 0, "[a\n]")]
  [TestCase(Lines, 1, "[a\n\n]")]
  [TestCase(Receiver, 3, "abc3ac6")]
  [TestCase(Receiver, 1, "a1aa4")]
  [TestCase(Capacity, 0, "cap")]
  [TestCase(Capacity, 100, "cap")]
  [TestCase(Cut, 0, "z")]
  [TestCase(Cut, 1, "az")]
  [TestCase(Cut, 3, "abcz")]
  [TestCase(Padded, 4, "[97, 98, 0, 0]")]
  [TestCase(Padded, 2, "[97, 98]")]
  [TestCase(Padded, 0, "[]")]
  [TestCase(Inserted, 0, "cba<")]
  [TestCase(Inserted, 3, "<cba")]
  [TestCase(Deleted, 1, "ac")]
  [TestCase(Deleted, 0, "bc")]
  [TestCase(Deleted, 2, "ab")]
  [TestCase(Local, 3, "true 3 ab3")]
  [TestCase(Local, -10, "true 5 ab-10")]
  [TestCase(Cleared, 1, "[] false true")]
  [TestCase(Cleared, 0, "[q] true false")]
  [TestCase(Shared, 1, "z")]
  [TestCase(Shared, 0, "")]
  [TestCase(Chain, 1, "4")]
  [TestCase(Chain, 0, "3")]
  [TestCase(Texts, 1, "x|x|x|false")]
  [TestCase(Texts, 0, "|||true")]
  [TestCase(Values, 1, "null1.099-0.010true")]
  [TestCase(Values, 0, "01.099-0.010false")]
  [TestCase(AppendLines, 3, "3")]
  [TestCase(AppendLines, 10, "4")]
  [TestCase(Equality, 1, "true false")]
  [TestCase(Equality, 0, "false false")]
  [TestCase(Copied, 7, "ab ab7")]
  [TestCase(Typed, 1, "11")]
  [TestCase(Typed, -10, "-103")]
  [TestCase(Property, 1, "1;2;")]
  [TestCase(Nested, 4, "<[4, 5]2>")]
  [TestCase(Inner, 5, "[513]")]
  [TestCase(Indexed, 0, "xx")]
  [TestCase(Indexed, 2, "zz")]
  [TestCase(Ordered, 1, "2bbcd3true")]
  [TestCase(Ordered, 0, "2abcd3true")]
  [TestCase(Chosen, 1, "xp1")]
  [TestCase(Chosen, 0, "yq0")]
  [TestCase(Emptied, 0, "[]")]
  [TestCase(Emptied, 2, "[..]")]
  // What stands before buildString in its statement is evaluated before its lambda runs.
  [TestCase("fun f(a: Int): String { val sb = StringBuilder(\"s\")\n  return \"$sb\" + buildString { sb.append(a); append(sb) } }", 1, "ss1")]
  [TestCase("class L { var s = \"\" }\nfun add(l: L, x: String): String { l.s += x\n  return l.s }\nfun f(a: Int): String { val l = L()\n  return add(l, \"a\") + buildString { append(add(l, \"b\")); append(a) } + l.s }", 1, "aab1ab")]
  [TestCase("class L { var s = \"\" }\nfun add(l: L, x: String): String { l.s += x\n  return l.s }\nfun two(x: String, y: String): String = \"$x,$y\"\nfun f(a: Int): String { val l = L()\n  return two(add(l, \"a\"), buildString { append(add(l, \"b\")); if (a > 0) return@buildString; append(\"-\") }) }", 1, "a,ab")]
  [TestCase("class L { var s = \"\" }\nfun add(l: L, x: String): String { l.s += x\n  return l.s }\nfun two(x: String, y: String): String = \"$x,$y\"\nfun f(a: Int): String { val l = L()\n  return two(add(l, \"a\"), buildString { append(add(l, \"b\")); if (a > 0) return@buildString; append(\"-\") }) }", 0, "a,ab-")]
  [TestCase("fun f(a: Int): String { var n = a\n  return \"$n|${buildString { n += 5; append(n) }}|$n\" }", 1, "1|6|6")]
  [TestCase("fun f(a: Int): String { var s = \"x\"\n  s += buildString { s = \"y\"; append(a) }\n  return s }", 1, "x1")]
  public void ABuilder_IsKotlinsStringBuilder(string source, int a, string expected)
    => Assert.That(Run(source, a), Is.EqualTo(expected));

  [TestCase("StringBuilder(\"a\")[a]", 5, "index: Index 5 out of bounds for length 1")]
  [TestCase("StringBuilder(\"a\")[a]", 1, "index: Index 1 out of bounds for length 1")]
  [TestCase("StringBuilder(\"a\").get(a)", -1, "index: Index -1 out of bounds for length 1")]
  [TestCase("StringBuilder(\"a\").get(a)", 0, "a")]
  [TestCase("StringBuilder(\"ab\").also { it.setLength(a) }", -1, "index: String index out of range: -1")]
  [TestCase("StringBuilder(\"ab\").insert(a, \"x\")", 3, "index: Range [3, 2) out of bounds for length 2")]
  [TestCase("StringBuilder(\"ab\").insert(a, \"x\")", -1, "index: Range [-1, 2) out of bounds for length 2")]
  [TestCase("StringBuilder(\"ab\").insert(a, 'x')", 2, "abx")]
  [TestCase("StringBuilder(\"ab\").insert(1, a)", 7, "a7b")]
  [TestCase("StringBuilder(\"ab\").deleteCharAt(a)", 2, "index: Index 2 out of bounds for length 2")]
  [TestCase("StringBuilder(\"ab\").deleteCharAt(a)", -1, "index: Index -1 out of bounds for length 2")]
  [TestCase("StringBuilder(a)", -1, "size: -1")]
  [TestCase("StringBuilder(a)", 0, "")]
  [TestCase("buildString(a) { append('k') }", -1, "size: -1")]
  [TestCase("buildString(a) { append('k') }", 0, "k")]
  public void AnIndexOrACapacityOutOfRange_ThrowsTheJdksMessage(string body, int a, string expected)
    => Assert.That(Run(Caught(body), a), Is.EqualTo(expected));

  [Test]
  public void ABuildStringNothingStandsBefore_NeedsNoLambda() {
    var module = Import("fun f(a: Int): String { val k = \"k\"\n  val s = \"<$k\" + buildString { append(a) }\n  return s + buildString { append(k) } }");
    Assert.That(IrTree.Nodes(module.Functions.Single(function => function.Name == "f").Body).OfType<IrInvoke>(), Is.Empty);
  }

  // The code units as hexadecimal numbers: an attribute's string cannot hold a lone surrogate.
  [TestCase("0061 D83D DE00 0062", "[62, d83d, de00, 61]")]
  [TestCase("DE00 D83D", "[d83d, de00]")]
  [TestCase("", "[]")]
  [TestCase("D83D", "[d83d]")]
  public void Reverse_KeepsASurrogatePairInOrder(string units, string expected) {
    var source = "fun f(a: Int): String = StringBuilder(\"" + string.Concat(units.Split(' ', StringSplitOptions.RemoveEmptyEntries).Select(unit => "\\u" + unit)) + "\").reverse().toString().map { it.code.toString(16) }.toString()";
    Assert.That(Run(source, 0), Is.EqualTo(expected));
  }

  [TestCase(3, "abc3ac|1;2;|true [x]")]
  [TestCase(1, "a1aa|1;2;|true [x]")]
  public void Builders_RunInCSharp(int a, string expected) {
    var module = Import("fun f(a: Int): String { val built = buildString { append(\"abc\".substring(0, a)); append(length); append(get(0)); append(this[a - 1]) }\n"
      + "  val sb = StringBuilder()\n  sb.append(1).append(';').append(2L).append(\";\")\n"
      + "  val r = StringBuilder(\"x\").reverse()\n"
      + "  return built + \"|\" + sb + \"|\" + sb.isNotEmpty() + \" [\" + r + \"]\" }");
    var text = LegalizedCSharp.Emit(module, CSharpProfile.Default)[0].Content;
    Assert.That(GeneratedCSharp.Compile(text, false).Method("f").Invoke(null, [a]), Is.EqualTo(expected), text);
  }

  [TestCase(5, "index: Index 5 out of bounds for length 2")]
  [TestCase(-1, "index: String index out of range: -1")]
  [TestCase(1, "bab")]
  public void TheJdksMessages_RunInCSharp(int a, string expected) {
    var module = Import("fun f(a: Int): String = try { val s = StringBuilder(\"ab\")\n  if (a >= 0) \"\" + s[a] + s.deleteCharAt(0).insert(0, \"a\") else { s.setLength(a); \"\" } } catch (e: IndexOutOfBoundsException) { \"index: \" + e.message }");
    var text = LegalizedCSharp.Emit(module, CSharpProfile.Default)[0].Content;
    Assert.That(GeneratedCSharp.Compile(text, false).Method("f").Invoke(null, [a]), Is.EqualTo(expected), text);
  }

  [TestCase("fun f(a: Int): String = StringBuilder(\"ab\").replace(0, 1, \"x\").toString()", "PLY1630")]
  [TestCase("fun f(a: Int): Int = StringBuilder(\"ab\").capacity", "PLY1630")]
  [TestCase("fun f(a: Int): String = StringBuilder(1.5).toString()", "PLY1630")]
  [TestCase("fun f(a: Int): String = StringBuilder(\"a\", \"b\").toString()", "PLY1630")]
  [TestCase("fun f(a: Int): String = buildString(1, 2) { }", "PLY1630")]
  [TestCase("fun f(a: Int): String = buildString { s -> }", "PLY1630")]
  [TestCase("fun keep(b: StringBuilder) { }\nfun f(a: Int): String = buildString { keep(this) }", "PLY1630")]
  [TestCase("fun f(a: Int): String = buildString { appendRange(\"ab\", 0, 1) }", "PLY1630")]
  public void OutsideTheSubset_IsRefused(string source, string code) {
    var result = KotlinFrontend.Import("Snippet.kt", source);
    Assert.Multiple(() => {
      Assert.That(result.Module, Is.Null);
      Assert.That(result.Diagnostics.Select(diagnostic => diagnostic.Code), Does.Contain(code), string.Join(Environment.NewLine, result.Diagnostics));
    });
  }

}
