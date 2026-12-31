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
/// Nullable types of the Kotlin frontend (#2363): what a snippet computes in the interpreter and the
/// uses outside the subset, refused with the code of their family. The fixture <c>Nullable.kt</c>
/// holds the behavior against <c>kotlinc</c>.
/// </summary>
[TestFixture]
public sealed class KotlinNullableTests {

  private static IrModule Import(string source) {
    var result = KotlinFrontend.Import("Snippet.kt", source);
    return result.Module ?? throw new InvalidOperationException(string.Join(Environment.NewLine, result.Diagnostics));
  }

  private static string Run(string source, params object[] arguments)
    => PrototypeFixture.InterpretedOutcome(Import(source), new PrototypeCall("f", arguments));

  private const string Parse = "fun p(a: Int): Int? = if (a < 0) null else a\n";

  [TestCase(Parse + "fun f(a: Int): Int = p(a) ?: 7", -1, "7")]
  [TestCase(Parse + "fun f(a: Int): Int = p(a) ?: 7", 3, "3")]
  [TestCase(Parse + "fun f(a: Int): Int = p(a)!!", -1, "trap: null reference")]
  [TestCase(Parse + "fun f(a: Int): Int = p(a) ?: throw IllegalArgumentException(\"x\")", -1, "trap: argument out of range")]
  [TestCase(Parse + "fun f(a: Int): Int { val x = p(a) ?: return 9; return x + 1 }", -1, "9")]
  [TestCase(Parse + "fun f(a: Int): Int { val x = p(a) ?: return 9; return x + 1 }", 1, "2")]
  [TestCase(Parse + "fun f(a: Int): Int { val x = p(a); if (x == null) return 0; return x * 2 }", 4, "8")]
  [TestCase(Parse + "fun f(a: Int): Boolean = p(a) == null", -3, "true")]
  [TestCase(Parse + "fun f(a: Int): Boolean = null != p(a)", -3, "false")]
  [TestCase(Parse + "fun f(a: Int): Boolean = p(a) == p(a - 5)", -1, "true")]
  [TestCase(Parse + "fun f(a: Int): Boolean = p(a) == p(a - 5)", 2, "false")]
  [TestCase(Parse + "fun f(a: Int): Boolean = p(a) == p(a - 5)", 7, "false")]
  [TestCase(Parse + "fun f(a: Int): Boolean = p(a) == p(a - 5)", 6, "false")]
  [TestCase(Parse + "fun f(a: Int): Boolean = p(a) == 3", 3, "true")]
  [TestCase(Parse + "fun f(a: Int): Boolean = 3 == p(a)", -3, "false")]
  [TestCase(Parse + "fun f(a: Int): Boolean = 3 != p(a)", 3, "false")]
  [TestCase(Parse + "fun f(a: Int): String = \"${p(a)}\"", -1, "null")]
  [TestCase(Parse + "fun f(a: Int): String = \"v\" + p(a)", 5, "v5")]
  [TestCase(Parse + "fun f(a: Int): Int { var x: Int? = null; if (a > 0) x = a; return (x?.toLong() ?: 0L).toInt() + 1 }", 2, "3")]
  [TestCase("fun f(a: Int): Int { val s: String? = if (a > 0) \"abc\" else null; return s?.length ?: -1 }", 0, "-1")]
  [TestCase("fun f(a: Int): Int { val s = if (a > 0) null else \"ab\"; return s?.length ?: -1 }", 0, "2")]
  [TestCase("fun f(a: Int): Int { val c: Char? = if (a > 0) 'b' else null; return (c ?: 'a').code }", 1, "98")]
  [TestCase("fun f(a: Int): Double { val d: Double? = if (a > 0) 1.5 else null; return d!! * 2.0 }", 1, "3")]
  [TestCase("fun f(a: Int): Boolean { val d: Double? = if (a > 0) Double.NaN else null; return d == d }", 1, "false")]
  [TestCase("class N(val v: Int, val n: N?)\nfun f(a: Int): Int = N(1, if (a > 0) N(2, null) else null).n?.n?.v ?: -5", 1, "-5")]
  [TestCase("class N(var v: Int) { fun bump() { v++ } }\nfun f(a: Int): Int { val n: N? = if (a > 0) N(a) else null; n?.bump(); return n?.v ?: 0 }", 3, "4")]
  [TestCase("enum class E { A, B }\nfun f(a: Int): Boolean { val e: E? = if (a > 0) E.B else null; return e == E.B }", 0, "false")]
  [TestCase("fun g(x: Int, y: Int? = null): Int = y ?: x\nfun f(a: Int): Int = g(a) + g(a, 10)", 1, "11")]
  [TestCase("data class P(val s: String?)\nfun f(a: Int): Boolean = P(if (a > 0) \"x\" else null) == P(null)", 0, "true")]
  [TestCase("fun f(a: Int): Int { val x: Int? = a; val y: Long = x!!.toLong(); return y.toInt() }", 4, "4")]
  public void Nullables_HaveKotlinsMeaning(string source, int a, string expected)
    => Assert.That(Run(source, a), Is.EqualTo(expected));

  [TestCase("fun f(): Int { val x = null; return 1 }", "PLY1640")]
  [TestCase("fun f(): Int = null", "PLY1640")]
  [TestCase("fun f(a: Int?, b: Long?): Boolean = (a ?: b) == null", "PLY1640")]
  [TestCase("fun f(a: UIntArray?): Int = 0", "PLY1620")]
  [TestCase("fun f(a: Int): Int? = a?.inc()", "PLY1601")]
  public void UseOutsideTheSubset_IsRefused(string source, string code) {
    var result = KotlinFrontend.Import("Snippet.kt", source);
    Assert.Multiple(() => {
      Assert.That(result.Module, Is.Null);
      Assert.That(result.Diagnostics.Select(diagnostic => diagnostic.Code), Has.Member(code), string.Join("\n", result.Diagnostics));
    });
  }

  // The statements the right side of ?: needs run only where the left holds none (#3991); each expected
  // text is what kotlinc 2.4.21 printed for the same calls.
  private const string Elvised = "var log = \"\"\nval m = mutableMapOf<String, Int>()\nfun look(k: String): Int = m[k] ?: 0.also { m[k] = it + 4 }\nfun p(a: Int): Int? = if (a < 0) null else a\nfun lets(a: Int): Int = p(a)?.let { y -> 1.also { log += if (it == 1) \"l\" else \"?\" } + y } ?: -1\n";

  [TestCase("", "\"${look(\"x\")} ${look(\"x\")}\"", "0 4", TestName = "{m}(the cache of MediaDroyd)")]
  [TestCase("fun g(a: Int): Int = p(a) ?: \"x\".let { log += \"r\"; it.length }\n", "\"${g(2)} $log\"", "2 ", TestName = "{m}(let, left holds)")]
  [TestCase("fun g(a: Int): Int = p(a) ?: \"x\".let { log += \"r\"; it.length }\n", "\"${g(-1)} $log\"", "1 r", TestName = "{m}(let, left holds none)")]
  [TestCase("fun g(a: Int, b: Int): Int = p(a) ?: p(b) ?: 3.also { log += \"c\" }\n", "\"${g(-1, 2)} $log\"", "2 ", TestName = "{m}(chain, second holds)")]
  [TestCase("fun g(a: Int, b: Int): Int = p(a) ?: p(b) ?: 3.also { log += \"c\" }\n", "\"${g(-1, -1)} $log\"", "3 c", TestName = "{m}(chain, none holds)")]
  [TestCase("fun g(a: Int, b: Int): Int = p(a) ?: p(b) ?: 3.also { log += \"c\" }\n", "\"${g(1, -1)} $log\"", "1 ", TestName = "{m}(chain, first holds)")]
  [TestCase("fun g(s: String?): Int = s?.length ?: 0.also { log += \"s\" }\n", "\"${g(\"ab\")} $log\"", "2 ", TestName = "{m}(safe call, holds)")]
  [TestCase("fun g(s: String?): Int = s?.length ?: 0.also { log += \"s\" }\n", "\"${g(null)} $log\"", "0 s", TestName = "{m}(safe call, null)")]
  [TestCase("fun g(a: Int): Int = p(a) ?: throw IllegalStateException(\"e\" + 1.also { log += \"t\" })\n", "\"${g(3)} $log\"", "3 ", TestName = "{m}(throw, holds)")]
  [TestCase("fun g(a: Int): Int = p(a) ?: throw IllegalStateException(\"e\" + 1.also { log += \"t\" })\n", "try {\n    \"${g(-1)}\"\n  } catch (e: IllegalStateException) {\n    \"${e.message} $log\"\n  }", "e1 t", TestName = "{m}(throw, none)")]
  [TestCase("", "\"${lets(2)} $log\"", "3 l", TestName = "{m}(safe let, holds)")]
  [TestCase("", "\"${lets(-2)} $log\"", "-1 ", TestName = "{m}(safe let, none)")]
  [TestCase("fun g(a: Int): String = when (val v = p(a) ?: 9.also { log += \"w\" }) {\n  9 -> \"nine\"\n  else -> \"v$v\"\n}\n", "\"${g(4)} $log\"", "v4 ", TestName = "{m}(when subject, holds)")]
  [TestCase("fun g(a: Int): String = when (val v = p(a) ?: 9.also { log += \"w\" }) {\n  9 -> \"nine\"\n  else -> \"v$v\"\n}\n", "\"${g(-4)} $log\"", "nine w", TestName = "{m}(when subject, none)")]
  [TestCase("fun g(a: Int, b: Int): Int = (p(a) ?: 5.also { log += \"n\" }) + (p(b) ?: 6.also { log += \"m\" })\n", "\"${g(1, -1)} $log\"", "7 m", TestName = "{m}(two in one expression, second)")]
  [TestCase("fun g(a: Int, b: Int): Int = (p(a) ?: 5.also { log += \"n\" }) + (p(b) ?: 6.also { log += \"m\" })\n", "\"${g(-1, 1)} $log\"", "6 n", TestName = "{m}(two in one expression, first)")]
  [TestCase("fun g(c: Boolean, a: Int): Int = if (c) p(a) ?: 7.also { log += \"i\" } else 0\n", "\"${g(false, -1)} $log\"", "0 ", TestName = "{m}(in a branch not taken)")]
  [TestCase("fun g(c: Boolean, a: Int): Int = if (c) p(a) ?: 7.also { log += \"i\" } else 0\n", "\"${g(true, 2)} $log\"", "2 ", TestName = "{m}(in a branch, holds)")]
  [TestCase("fun g(c: Boolean, a: Int): Int = if (c) p(a) ?: 7.also { log += \"i\" } else 0\n", "\"${g(true, -2)} $log\"", "7 i", TestName = "{m}(in a branch, none)")]
  public void TheRightSideOfElvis_RunsOnlyWhereTheLeftHoldsNone(string function, string text, string expected)
    => Assert.That(Run(Elvised + function + "fun f(): String {\n  log = \"\"\n  return " + text + "\n}"), Is.EqualTo(expected));

  // The C# keeps the right side lazy as well: legalized, a value with statements becomes a branch of its own.
  [Test]
  public void InCSharp_TheRightSideOfElvisRunsOnlyWhereTheLeftHoldsNone() {
    const string source = Elvised + "fun g(a: Int, b: Int): Int = (p(a) ?: 5.also { log += if (it == 5) \"n\" else \"?\" }) + (p(b) ?: 6.also { log += if (it == 6) \"m\" else \"?\" })\n"
      + "fun h(s: String?): Int = s?.length ?: 0.also { log += if (it == 0) \"s\" else \"?\" }\n"
      + "fun f(): String {\n  val first = \"${look(\"x\")} ${look(\"x\")}\"\n  log = \"\"\n  val second = \"${g(1, -1)} ${h(\"ab\")} ${h(null)} ${lets(2)} $log\"\n  return first + \"|\" + second\n}";
    var text = LegalizedCSharp.Emit(Import(source), CSharpProfile.Default)[0].Content;
    Assert.That(GeneratedCSharp.Compile(text, false).Method("f").Invoke(null, []), Is.EqualTo("0 4|7 2 0 3 msl"));
  }

  // null as T? and null as? T give a null of T? wherever the cast stands (#3820) - the body of a local
  // function, an initializer and an argument here; null as a non-nullable T throws a NullPointerException
  // on the JVM and stays refused by name. The first three expected texts are kotlinc's (#3820).
  private const string NullCasts = "fun f(a: Int): String {\n  fun refuse(why: String) = (null as String?)\n  val m = null as Int?\n  return if (a < 0) \"${refuse(\"negative\")}\" else \"ok$a ${m ?: 7}\"\n}";

  [TestCase(NullCasts, -1, "null", TestName = "{m}(the result of a local function)")]
  [TestCase(NullCasts, 1, "ok1 7", TestName = "{m}(an initializer)")]
  [TestCase(NullCasts, 0, "ok0 7", TestName = "{m}(the first value that is not refused)")]
  [TestCase("fun f(a: Int): String { val m = null as? Int; return \"ok$a ${m ?: 7}\" }", 1, "ok1 7", TestName = "{m}(a safe cast of null)")]
  [TestCase("fun g(s: String?): String = s ?: \"none\"\nfun f(a: Int): String = g(null as String?) + g(null as? String) + a", 1, "nonenone1", TestName = "{m}(an argument)")]
  public void NullAsANullableType_IsANullOfIt(string source, int a, string expected)
    => Assert.That(Run(source, a), Is.EqualTo(expected));

  [Test]
  public void NullAsANonNullableType_IsRefusedByName() {
    var result = KotlinFrontend.Import("Snippet.kt", "fun f(a: Int): String { val s = null as String; return s }");
    Assert.Multiple(() => {
      Assert.That(result.Module, Is.Null);
      Assert.That(result.Diagnostics.Select(diagnostic => diagnostic.Code), Has.Member("PLY1640"), string.Join("\n", result.Diagnostics));
      Assert.That(string.Join("\n", result.Diagnostics.Select(diagnostic => diagnostic.Message)), Does.Contain("null as String"), string.Join("\n", result.Diagnostics));
    });
  }
}
