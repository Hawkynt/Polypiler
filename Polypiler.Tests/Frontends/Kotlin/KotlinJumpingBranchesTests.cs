using System;
using System.Collections.Generic;
using System.Linq;
using NUnit.Framework;
using Polypiler.Backends.Testing;
using Polypiler.Core.Backends.CSharp;
using Polypiler.Core.Frontends.Kotlin;
using Polypiler.Core.IR;
using Polypiler.Prototype.Testing;

namespace Polypiler.Tests.Frontends.Kotlin;

/// <summary>
/// An <c>if</c> or a <c>when</c> some of whose branches jump, used as an argument or an operand (#3567), as MediaDroyd's MpvShader evaluates its sizes.
/// </summary>
[TestFixture]
public sealed class KotlinJumpingBranchesTests {

  private static IrModule Import(string source) {
    var result = KotlinFrontend.Import("Snippet.kt", source);
    return result.Module ?? throw new InvalidOperationException(string.Join(Environment.NewLine, result.Diagnostics));
  }

  private static object? Run(string source) => IrInterpreter.InstantiateHosted(Import(source), new FixedHost([], new Dictionary<string, string>())).Call("f", []);

  private static object? RunCSharp(string source) {
    var code = LegalizedCSharp.Emit(Import(source), CSharpProfile.Default)[0].Content;
    return GeneratedCSharp.Compile(code, false).Method("f").Invoke(null, []);
  }

  private static string Refusal(string source) {
    var result = KotlinFrontend.Import("Snippet.kt", source);
    Assert.That(result.Module, Is.Null);
    return string.Join(Environment.NewLine, result.Diagnostics);
  }

  // Each case's expected text is what kotlinc 2.4.21 on JDK 27 printed for the same function with a `main` that prints it.
  [TestCase("when argument", "fun w(s: String): Int? {\n  val l = mutableListOf<Int>()\n  l.add(when (s) { \"a\" -> 1; \"b\" -> 2; else -> return null })\n  return l[0] * 10\n}\n\nfun f(): String = \"${w(\"a\")} ${w(\"b\")} ${w(\"c\")}\"\n", "10 20 null")]
  [TestCase("if operand throws", "fun t(x: Boolean): Int = 1 + (if (x) 2 else throw IllegalStateException(\"t\"))\n\nfun f(): String = \"${t(true)} \" + (try { \"\" + t(false) } catch (e: IllegalStateException) { \"ise \" + e.message })\n", "3 ise t")]
  [TestCase("break and continue", "fun f(): String {\n  val out = mutableListOf<Int>()\n  for (i in 0 until 6) out.add(if (i > 3) break else if (i == 1) continue else i * 3)\n  return out.toString()\n}\n", "[0, 6, 9]")]
  [TestCase("operand before keeps its order", "var log = \"\"\n\nfun note(s: String): Int {\n  log += s\n  return s.length\n}\n\nfun g(x: Int): Int? {\n  val v = note(\"ab\") + (if (x > 0) x else return null)\n  return v\n}\n\nfun f(): String = \"${g(3)} ${g(0)} $log\"\n", "5 null abab")]
  [TestCase("argument before keeps its order", "var log = \"\"\n\nfun note(s: String): Int {\n  log += s\n  return s.length\n}\n\nfun sum(a: Int, b: Int): Int = a + b\n\nfun g(x: Int): Int? = sum(note(\"q\"), when { x > 0 -> x; else -> return null })\n\nfun f(): String = \"${g(4)} ${g(-1)} $log\"\n", "5 null qq")]
  [TestCase("when in the last branch jumps first", "fun g(x: Int): Int? = 2 * (when { x < 0 -> return null; x == 0 -> 7; else -> x })\n\nfun f(): String = \"${g(-1)} ${g(0)} ${g(5)}\"\n", "null 14 10")]
  public void ASnippet_IsKotlins(string name, string source, string expected)
    => Assert.That(Run(source), Is.EqualTo(expected), name);

  [TestCase("when argument", "fun w(s: String): Int? {\n  val l = mutableListOf<Int>()\n  l.add(when (s) { \"a\" -> 1; \"b\" -> 2; else -> return null })\n  return l[0] * 10\n}\n\nfun f(): String = \"${w(\"a\")} ${w(\"b\")} ${w(\"c\")}\"\n", "10 20 null")]
  [TestCase("if operand throws", "fun t(x: Boolean): Int = 1 + (if (x) 2 else throw IllegalStateException(\"t\"))\n\nfun f(): String = \"${t(true)} \" + (try { \"\" + t(false) } catch (e: IllegalStateException) { \"ise \" + e.message })\n", "3 ise t")]
  [TestCase("break and continue", "fun f(): String {\n  val out = mutableListOf<Int>()\n  for (i in 0 until 6) out.add(if (i > 3) break else if (i == 1) continue else i * 3)\n  return out.toString()\n}\n", "[0, 6, 9]")]
  [TestCase("operand before keeps its order", "var log = \"\"\n\nfun note(s: String): Int {\n  log += s\n  return s.length\n}\n\nfun g(x: Int): Int? {\n  val v = note(\"ab\") + (if (x > 0) x else return null)\n  return v\n}\n\nfun f(): String = \"${g(3)} ${g(0)} $log\"\n", "5 null abab")]
  [TestCase("argument before keeps its order", "var log = \"\"\n\nfun note(s: String): Int {\n  log += s\n  return s.length\n}\n\nfun sum(a: Int, b: Int): Int = a + b\n\nfun g(x: Int): Int? = sum(note(\"q\"), when { x > 0 -> x; else -> return null })\n\nfun f(): String = \"${g(4)} ${g(-1)} $log\"\n", "5 null qq")]
  [TestCase("when in the last branch jumps first", "fun g(x: Int): Int? = 2 * (when { x < 0 -> return null; x == 0 -> 7; else -> x })\n\nfun f(): String = \"${g(-1)} ${g(0)} ${g(5)}\"\n", "null 14 10")]
  public void ASnippet_RunsInCSharp(string name, string source, string expected)
    => Assert.That(RunCSharp(source), Is.EqualTo(expected), name);

  /// <summary>
  /// What Kotlin evaluates before a jump, by what holds both: each function logs its calls, so the text shows the order.
  /// The expected texts are what kotlinc 2.4.21 printed for the same functions.
  /// </summary>
  private static IEnumerable<TestCaseData> Orders() {
    yield return new TestCaseData("var log = \"\"\nfun note(s: String): Int { log += s; return s.length }\nfun g(x:Int): String { val l = listOf(note(\"a\"), if (x>0) x else return \"none\", note(\"c\")); return l.toString() }\nfun f() = \"${g(1)} ${g(0)} $log\"\n", "[1, 1, 1] none aca").SetArgDisplayNames("the elements of listOf");
    yield return new TestCaseData("var log = \"\"\nfun note(s: String): Int { log += s; return s.length }\nfun g(x:Int): Int { val l = intArrayOf(note(\"a\"), if (x>0) x else return -1, note(\"c\")); return l.sum() }\nfun f() = \"${g(1)} ${g(0)} $log\"\n", "3 -1 aca").SetArgDisplayNames("the elements of an array");
    yield return new TestCaseData("var log = \"\"\nfun note(s: String): Int { log += s; return s.length }\nfun g(x:Int): String { return \"${note(\"a\")}-${if (x>0) x else return \"none\"}-${note(\"c\")}\" }\nfun f() = \"${g(1)} ${g(0)} $log\"\n", "1-1-1 none aca").SetArgDisplayNames("the parts of a template");
    yield return new TestCaseData("var log = \"\"\nfun note(s: String): Int { log += s; return s.length }\nfun g(x:Int): String { return \"s\" + note(\"a\") + (if (x>0) x else return \"none\") + note(\"c\") }\nfun f() = \"${g(1)} ${g(0)} $log\"\n", "s111 none aca").SetArgDisplayNames("the parts of a concatenation");
    yield return new TestCaseData("var log = \"\"\nfun note(s: String): Int { log += s; return s.length }\nfun g(x:Int): Int = note(\"a\") * 100 + (if (x>0) x else return -1) * 10 + (if (x>1) note(\"b\") else return -2)\nfun f() = \"${g(0)} ${g(1)} ${g(2)} $log\"\n", "-1 -2 121 aaab").SetArgDisplayNames("two jumps in one expression");
    yield return new TestCaseData("var log = \"\"\nfun note(s: String): Int { log += s; return s.length }\nclass P(val a:Int, val b:Int)\nfun g(x:Int): Int { val p = P(note(\"a\"), if (x>0) x else return -1); return p.a*10+p.b }\nfun f() = \"${g(1)} ${g(0)} $log\"\n", "11 -1 aa").SetArgDisplayNames("the arguments of a constructor");
    yield return new TestCaseData("var log = \"\"\nfun note(s: String): Int { log += s; return s.length }\nclass P(val a:Int, val b:Int)\nfun g(x:Int): Int { val p = P(b = note(\"aa\"), a = if (x>0) x else return -1); return p.a*10+p.b }\nfun f() = \"${g(1)} ${g(0)} $log\"\n", "12 -1 aaaa").SetArgDisplayNames("named arguments in the order written");
    yield return new TestCaseData("var log = \"\"\nfun note(s: String): Int { log += s; return s.length }\nfun s(a:Int, b:Int) = a*10+b\nfun g(x:Int): Int = s(b = note(\"bb\"), a = if (x>0) x else return -1)\nfun f() = \"${g(0)} ${g(1)} $log\"\n", "-1 12 bbbb").SetArgDisplayNames("named arguments of a function");
    yield return new TestCaseData("var log = \"\"\nfun note(s: String): Int { log += s; return s.length }\nfun s(vararg a:Int) = a.sum()\nfun g(x:Int): Int = s(note(\"bb\"), if (x>0) x else return -1, note(\"c\"))\nfun f() = \"${g(0)} ${g(1)} $log\"\n", "-1 4 bbbbc").SetArgDisplayNames("the elements of a vararg");
    yield return new TestCaseData("var log = \"\"\nfun note(s: String): Int { log += s; return s.length }\nfun g(x:Int): Int = maxOf(note(\"bb\"), if (x>0) x else return -1)\nfun f() = \"${g(0)} ${g(1)} $log\"\n", "-1 2 bbbb").SetArgDisplayNames("a function of the library");
    yield return new TestCaseData("var log = \"\"\nfun note(s: String): Int { log += s; return s.length }\nfun g(x:Int): Int = Math.max(note(\"abc\"), if (x>0) x else return -1) + minOf(1, if (x>5) x else return -2)\nfun f() = \"${g(0)} ${g(1)} ${g(6)} $log\"\n", "-1 -2 7 abcabcabc").SetArgDisplayNames("two calls of the library that may jump");
    yield return new TestCaseData("var log = \"\"\nfun note(s: String): Int { log += s; return s.length }\nclass K { fun m(a:Int,b:Int): Int { log += \"m\"; return a+b } }\nfun k(): K { log += \"k\"; return K() }\nfun g(x:Int): Int = k().m(note(\"a\"), if (x>0) x else return -1)\nfun f() = \"${g(0)} ${g(3)} $log\"\n", "-1 4 kakam").SetArgDisplayNames("the receiver and an argument");
    yield return new TestCaseData("var log = \"\"\nfun note(s: String): Int { log += s; return s.length }\nfun t(): String { log += \"t\"; return \"abcdef\" }\nfun g(x:Int): String = t().substring(note(\"a\"), if (x>0) x else return \"none\")\nfun f() = \"${g(0)} ${g(3)} $log\"\n", "none bc tata").SetArgDisplayNames("the receiver and an argument of a member of String");
    yield return new TestCaseData("var log = \"\"\nfun note(s: String): Int { log += s; return s.length }\nfun g(x:Int): Int = (if (x>0) \"abc\" else return -1).length\nfun f() = \"${g(0)} ${g(1)}\"\n", "-1 3").SetArgDisplayNames("the jump as receiver");
    yield return new TestCaseData("var log = \"\"\nfun note(s: String): Int { log += s; return s.length }\nfun g(x:Int): String { val m = note(\"a\") to (if (x>0) x else return \"none\"); return \"$m\" }\nfun f() = \"${g(0)} ${g(3)} $log\"\n", "none (1, 3) aa").SetArgDisplayNames("the first of a pair");
    yield return new TestCaseData("var log = \"\"\nfun note(s: String): Int { log += s; return s.length }\nfun g(x:Int): Boolean = note(\"a\") <= (if (x>0) x else return false)\nfun f() = \"${g(0)} ${g(3)} $log\"\n", "false true aa").SetArgDisplayNames("a comparison");
    yield return new TestCaseData("var log = \"\"\nfun note(s: String): Int { log += s; return s.length }\nfun g(x:Int): Int = note(\"bb\") shl (if (x>0) x else return -1)\nfun f() = \"${g(0)} ${g(1)} $log\"\n", "-1 4 bbbb").SetArgDisplayNames("a shift");
    yield return new TestCaseData("var log = \"\"\nfun note(s: String): Int { log += s; return s.length }\nfun g(x:Int): Int { val a = intArrayOf(5,6,7); a[note(\"a\")] = 1 + (if (x>0) x else return -1); return a.sum() }\nfun f() = \"${g(0)} ${g(3)} $log\"\n", "-1 16 aa").SetArgDisplayNames("the index a store writes to");
    yield return new TestCaseData("var log = \"\"\nfun note(s: String): Int { log += s; return s.length }\nfun ar(): IntArray { log += \"r\"; return intArrayOf(5,6,7) }\nfun g(x:Int): Int = ar()[if (x>0) x else return -1]\nfun f() = \"${g(0)} ${g(2)} $log\"\n", "-1 7 rr").SetArgDisplayNames("the array read at a jumping index");
    yield return new TestCaseData("var log = \"\"\nfun note(s: String): Int { log += s; return s.length }\nfun g(x:Int): String { val m = mutableMapOf<Int,Int>(); m[note(\"a\")] = 1 + (if (x>0) x else return \"none\"); m.put(note(\"bb\"), if (x>1) x else return \"one\"); return \"$m\" }\nfun f() = \"${g(0)} ${g(1)} ${g(3)} $log\"\n", "none one {1=4, 2=3} aabbabb").SetArgDisplayNames("the key a map is given");
    yield return new TestCaseData("var log = \"\"\nfun note(s: String): Int { log += s; return s.length }\nfun g(x:Int): String { val a = mutableListOf(5,6,7); a[note(\"a\")] += (if (x > 0) x else return \"none\"); a[note(\"bb\")] = if (x > 1) x else return \"one\"; return \"$a\" }\nfun f() = \"${g(0)} ${g(1)} ${g(100)} $log\"\n", "none one [5, 106, 100] aabbabb").SetArgDisplayNames("the element a compound assignment adds to");
    yield return new TestCaseData("var log = \"\"\nfun note(s: String): Int { log += s; return s.length }\nfun g(x:Int): String { val a = intArrayOf(5,6,7); a[note(\"a\")] += (if (a[1]++ > x) a[1] else return \"none\"); return a.joinToString() }\nfun f() = \"${g(0)} ${g(100)} $log\"\n", "5, 13, 7 none aa").SetArgDisplayNames("the element read before the jump changes it");
    yield return new TestCaseData("fun g(x:Int): Int { var a = x; val r = a + (if (a++ > 0) a else return -1); return r }\nfun f() = \"${g(0)} ${g(3)}\"\n", "-1 7").SetArgDisplayNames("a variable the condition changes");
    yield return new TestCaseData("fun s(a:Int,b:Int,c:Int) = a*100+b*10+c\nfun g(x:Int): Int { var a = x; return s(a, if (a++ > 0) a else return -1, a++) }\nfun f() = \"${g(0)} ${g(3)}\"\n", "-1 344").SetArgDisplayNames("arguments that change one variable");
    yield return new TestCaseData("fun g(x:Int): Int { var a = x; a += (if (a++ > 0) a else return -1); return a }\nfun f() = \"${g(0)} ${g(3)}\"\n", "-1 7").SetArgDisplayNames("a compound assignment of a variable the condition changes");
    yield return new TestCaseData("var c = 1\nfun up(): Int { c += 5; return c }\nfun s(a:Int,b:Int)=a*100+b\nfun g(x:Int): Int = s(c, if (up() > x) c else return -1)\nfun f() = \"${g(0)} ${g(100)} $c\"\n", "106 -1 11").SetArgDisplayNames("a property of the file the condition changes");
    yield return new TestCaseData("var c = 1\nfun up(): Int { c += 5; return c }\nfun g(x:Int): Int { c += (if (up() > x) c else return -1); return c }\nfun f() = \"${g(0)} ${g(100)} $c\"\n", "7 -1 12").SetArgDisplayNames("a compound assignment of a property of the file");
    yield return new TestCaseData("class A { var n = 1; fun up(): Int { n += 5; return n }\n fun g(x:Int): Int { return n * 100 + (if (up() > x) n else return -1) } }\nfun f(): String { val a = A(); return \"${a.g(0)} ${a.g(100)} ${a.n}\" }\n", "106 -1 11").SetArgDisplayNames("a property of the class the condition changes");
    yield return new TestCaseData("class A { var n = 1; fun up(): Int { n += 5; return n }\n fun g(x:Int): Int { n += (if (up() > x) n else return -1); return n } }\nfun f(): String { val a = A(); return \"${a.g(0)} ${a.g(100)} ${a.n}\" }\n", "7 -1 12").SetArgDisplayNames("a compound assignment of a property of the class");
    yield return new TestCaseData("class A { var n = 1; fun up(): Int { n += 5; return n } }\nfun g(a:A, x:Int): Int { a.n += (if (a.up() > x) a.n else return -1); return a.n }\nfun f(): String { val a = A(); return \"${g(a,0)} ${g(a,100)} ${a.n}\" }\n", "7 -1 12").SetArgDisplayNames("a compound assignment of a property of a value");
    yield return new TestCaseData("object O { var n = 1; fun a(x:Int,y:Int) = x*10+y+n; fun up(): Int { n++; return n } }\nfun g(x:Int): Int = O.a(O.up(), if (x>0) O.n else return -1)\nfun f() = \"${g(1)} ${g(0)} ${O.n}\"\n", "24 -1 3").SetArgDisplayNames("an object as receiver");
    yield return new TestCaseData("fun s(a:Int,b:Int)=a*100+b\nfun g(z:Int?, x:Int): Int { var y = z; if (y != null) { return s(y, if (x>0) x else return -1) }; y = 3; return y + (if (x>1) x else return -2) }\nfun f() = \"${g(1,0)} ${g(1,2)} ${g(null,1)} ${g(null,2)}\"\n", "-1 102 -2 5").SetArgDisplayNames("a variable known not to be null");
    yield return new TestCaseData("var log = \"\"\nfun note(s: String): Int { log += s; return s.length }\nfun g(x:Int, y:Int): Int { val v = if (x>0) 1 + (if (y>0) y else return -1) else note(\"e\"); return v }\nfun f() = \"${g(0,0)} ${g(1,0)} ${g(1,3)} $log\"\n", "1 -1 4 e").SetArgDisplayNames("a jump inside a branch");
    yield return new TestCaseData("var log = \"\"\nfun note(s: String): Int { log += s; return s.length }\nfun s(a:Int,b:Int)=a*100+b\nfun g(x:Int, y:Int): Int = s(note(\"a\"), when { x > 0 -> note(\"b\") + (if (y > 0) y else return -1); else -> { s(1, if (y > 0) y else return -2) } })\nfun f() = \"${g(0,0)} ${g(0,1)} ${g(1,0)} ${g(1,1)} $log\"\n", "-2 201 -1 102 aaabab").SetArgDisplayNames("a jump inside a branch of a jumping argument");
    yield return new TestCaseData("var log = \"\"\nfun note(s: String): Int { log += s; return s.length }\nfun s(a:Int,b:Boolean)= if (b) a else -a\nfun g(x:Int): Int = s(note(\"a\"), x > 3 && (if (x > 5) 1 else return 77) == 1)\nfun f() = \"${g(0)} ${g(4)} ${g(6)} $log\"\n", "-1 77 1 aaa").SetArgDisplayNames("a jump behind && in an argument");
    yield return new TestCaseData("var log = \"\"\nfun note(s: String): Int { log += s; return s.length }\nfun g(x:Int): Int { if (x > 5 || (if (x>3) 1 else return -1) == 1) return 1; return 0 }\nfun f() = \"${g(1)} ${g(4)} ${g(8)}\"\n", "-1 1 1").SetArgDisplayNames("a jump behind ||");
    yield return new TestCaseData("var log = \"\"\nfun note(s: String): Int { log += s; return s.length }\nclass K { fun m(a:Int,b:Int): Int { log += \"m\"; return a+b } }\nfun k(x:Int): K? { log += \"k\"; return if (x>5) null else K() }\nfun g(x:Int): String { val r = k(x)?.m(note(\"a\"), if (x>0) x else return \"none\"); return \"$r\" }\nfun f() = \"${g(0)} ${g(3)} ${g(9)} $log\"\n", "none 4 null kakamk").SetArgDisplayNames("the arguments of a safe call");
    yield return new TestCaseData("var log = \"\"\nfun note(s: String): Int { log += s; return s.length }\nfun h(x:Int): Int? = if (x>5) x else null\nfun g(x:Int): Int = note(\"a\") + (h(x) ?: return -1)\nfun f() = \"${g(0)} ${g(7)} $log\"\n", "-1 8 aa").SetArgDisplayNames("an operand before ?: return");
    yield return new TestCaseData("var log = \"\"\nfun note(s: String): Int { log += s; return s.length }\nfun h(x:Int): Int? = if (x>5) x else null\nfun s(a:Int,b:Int)=a+b\nfun g(x:Int): Int = s(note(\"a\"), h(x) ?: return -1)\nfun f() = \"${g(0)} ${g(7)} $log\"\n", "-1 8 aa").SetArgDisplayNames("an argument before ?: return");
    yield return new TestCaseData("var log = \"\"\nfun note(s: String): Int { log += s; return s.length }\nfun h(x:Int): Int? = if (x>5) x else null\nfun s(a:Int,b:Int,c:Int)=a*100+b*10+c\nfun g(x:Int): Int = s(note(\"a\"), h(x) ?: return -1, note(\"b\"))\nfun l(x:Int): String = listOf(note(\"p\"), h(x) ?: return \"none\").toString()\nfun f() = \"${g(0)} ${g(7)} ${l(0)} ${l(7)} $log\"\n", "-1 171 none [1, 7] aabpp").SetArgDisplayNames("arguments around ?: return");
    yield return new TestCaseData("var log = \"\"\nfun note(s: String): Int { log += s; return s.length }\nfun h(x:Int): Int? = if (x%2==0) x else null\nfun f(): String { val o = mutableListOf<Int>(); for (i in 0..5) o.add(note(\"a\") + (h(i) ?: continue)); return \"$o $log\" }\n", "[1, 3, 5] aaaaaa").SetArgDisplayNames("an operand before ?: continue");
    yield return new TestCaseData("fun g(x:Int): Int { var i = 0; while (i + (if (i>x) return -i else 1) < 5) i++; return i }\nfun f() = \"${g(2)} ${g(9)}\"\n", "-3 4").SetArgDisplayNames("the condition of a loop");
    yield return new TestCaseData("var log = \"\"\nfun note(s: String): Int { log += s; return s.length }\nfun g(x:Int): Int { var i = 0; do { i += note(\"a\") + (if (i > x) break else 1) } while (i < 9); return i }\nfun f() = \"${g(3)} ${g(30)} $log\"\n", "4 10 aaaaaaaa").SetArgDisplayNames("a break in the body of do-while");
    yield return new TestCaseData("fun s(a:Int,b:Int)=a+b\nfun f(): String { var t = 0; outer@ for (i in 0..5) for (j in 0..5) { t += s(i, if (j == 3) continue@outer else if (i == 4) break@outer else j) }; return \"$t\" }\n", "30").SetArgDisplayNames("labels of an outer loop");
    yield return new TestCaseData("var log = \"\"\nfun note(s: String): Int { log += s; return s.length }\nfun g(x:Int): Int { var t = 0; for (i in note(\"a\")..(if (x>0) x else return -1)) t += i; return t }\nfun f() = \"${g(0)} ${g(3)} $log\"\n", "-1 6 aa").SetArgDisplayNames("the start of a range");
    yield return new TestCaseData("var log = \"\"\nfun note(s: String): Int { log += s; return s.length }\nfun g(x:Int): Boolean = note(\"bb\") in 0..(if (x>0) x else return false)\nfun f() = \"${g(0)} ${g(1)} ${g(5)} $log\"\n", "false false true bbbb").SetArgDisplayNames("the value of in after its range");
    yield return new TestCaseData("var log = \"\"\nfun note(s: String): Int { log += s; return s.length }\nfun l(): List<Int> { log += \"L\"; return listOf(1,2) }\nfun g(x:Int): Boolean = (if (x>0) x else return false) in l()\nfun h(x:Int): Boolean = (if (x>0) x else return false) in note(\"a\")..note(\"bbb\")\nfun f(): String = \"${g(0)} ${g(1)} ${h(0)} ${h(2)} $log\"\n", "false true false true LLabbbabbb").SetArgDisplayNames("the value of in that may jump");
    yield return new TestCaseData("var log = \"\"\nfun note(s: String): Int { log += s; return s.length }\nfun g(x:Int): String { val l = listOf(1,2,3).map { note(\"a\") * 10 + (if (it > x) return \"big\" else it) }; return \"$l\" }\nfun f() = \"${g(1)} ${g(3)} $log\"\n", "big [11, 12, 13] aaaaa").SetArgDisplayNames("a return out of an inlined lambda");
    yield return new TestCaseData("fun g(x:Int): String { val l = listOf(1,2,3).map { it * 2 + (if (it > x) return@map 0 else 1) }; return \"$l\" }\nfun f() = \"${g(1)} ${g(3)}\"\n", "[3, 0, 0] [3, 5, 7]").SetArgDisplayNames("a return of the lambda");
    yield return new TestCaseData("var log = \"\"\nfun note(s: String): Int { log += s; return s.length }\nfun g(x:Int): String { var s = \"\"; for (k in 0..1) { try { s += \"\" + (note(\"a\") + (if (x > k) x else return \"r\" + s)) } finally { s += note(\"f\") + (if (x > 5) x else 0) } }; return s }\nfun f() = \"${g(1)} ${g(7)} $log\"\n", "r21 8888 afafafaf").SetArgDisplayNames("a finally block lowered twice");
    yield return new TestCaseData("var log = \"\"\nfun note(s: String): Int { log += s; return s.length }\nfun g(x:Int): Int = note(\"a\") + when (val y = x + note(\"s\")) { 1 -> return -1; 2 -> y; else -> y * 2 }\nfun f() = \"${g(0)} ${g(1)} ${g(4)} $log\"\n", "-1 3 11 asasas").SetArgDisplayNames("a when that declares its subject");
    yield return new TestCaseData("fun g(x:Int): String { val s = \"a\" + (if (x>0) 'z' else return \"none\"); return s }\nfun f() = \"${g(1)} ${g(0)}\"\n", "az none").SetArgDisplayNames("a character");
    yield return new TestCaseData("fun h(c: Char) = \"$c\"\nfun g(x:Int): String { return h(when (x) { 0 -> return \"none\"; 1 -> 'z'; else -> 'y' }) }\nfun f() = \"${g(1)} ${g(0)} ${g(2)}\"\n", "z none y").SetArgDisplayNames("a character as argument");
    yield return new TestCaseData("var log = \"\"\nfun note(s: String): Int { log += s; return s.length }\nfun s(a:Int,b:Int)=a+b\nfun g(x:Int): Int = s(note(\"a\"), when { x > 5 -> x; x > 3 -> return 7; else -> throw IllegalStateException(\"t\") })\nfun f() = \"${g(6)} ${g(4)} \" + (try { \"\" + g(0) } catch (e: IllegalStateException) { \"ise\" }) + log\n", "7 7 iseaaa").SetArgDisplayNames("a branch that throws beside one that returns");
    yield return new TestCaseData("fun s(a:Int?)= if (a == null) \"n\" else \"v$a\"\nfun g(x:Int): String = s(when (x) { 0 -> null; 1 -> return \"r\"; else -> x })\nfun f() = \"${g(0)} ${g(1)} ${g(2)}\"\n", "n r v2").SetArgDisplayNames("a branch of null");
    yield return new TestCaseData("fun s(a:Long)= \"$a\"\nfun g(x:Int): String = s(when (x) { 0 -> 5; 1 -> return \"r\"; else -> 7L })\nfun f() = \"${g(0)} ${g(1)} ${g(2)}\"\n", "5 r 7").SetArgDisplayNames("a literal of Long");
    yield return new TestCaseData("var log = \"\"\nfun note(s: String): Int { log += s; return s.length }\nfun s(a:Long,b:Int,c:Long)=a*100+b+c\nfun g(x:Int): Long = s(-1, if (x>0) x else return -7, note(\"a\").toLong())\nfun f() = \"${g(0)} ${g(1)} $log\"\n", "-7 -98 a").SetArgDisplayNames("literals before the jump take the type of their parameter");
  }

  [TestCaseSource(nameof(Orders))]
  public void WhatStandsBeforeAJump_IsEvaluatedBeforeIt(string source, string expected)
    => Assert.That(Run(source), Is.EqualTo(expected));

  [TestCaseSource(nameof(Orders))]
  public void WhatStandsBeforeAJump_IsEvaluatedBeforeItInCSharp(string source, string expected)
    => Assert.That(RunCSharp(source), Is.EqualTo(expected));

  [TestCase("fun u() { }\n\nfun f(): String {\n  val s = \"${u()} ${if (1 > 0) 1 else return \"n\"}\"\n  return s\n}\n", "a value of Unit")]
  [TestCase("fun g(x: Int): Int = 1 + (if (x > 0) { println(x); x } else return 0)\n\nfun f(): String = \"\" + g(1)\n", "an if whose branches hold statements")]
  [TestCase("fun g(x: Int): Int? = 1 + (when { x > 0 -> return 1; else -> return null })\n\nfun f(): String = \"\" + g(1)\n", "a when whose branches hold statements")]
  public void OutsideTheSubset_IsRefused(string source, string message)
    => Assert.That(Refusal(source), Does.Contain(message));

}
