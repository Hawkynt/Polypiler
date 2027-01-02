using System;
using System.Collections.Generic;
using System.Globalization;
using System.IO;
using System.Linq;
using NUnit.Framework;
using Polypiler.Backends.Testing;
using Polypiler.Cli;
using Polypiler.Core.Backends.CSharp;
using Polypiler.Core.Frontends.Kotlin;
using Polypiler.Core.IR;
using Polypiler.Prototype.Testing;

namespace Polypiler.Tests.Frontends.Kotlin;

/// <summary>
/// Maps with nullable keys and sets of nullable elements (#4345): <c>null</c> is one key among the others, in the order of insertion
/// and, hashed as 0, in the JVM's order. The interpreter and the C# backend keep them, every other backend refuses them by name. The
/// expected texts are those of <c>kotlinc</c> 2.4.21 on JDK 27.
/// </summary>
[TestFixture, NonParallelizable]
public sealed class KotlinNullableKeysTests {

  private static IrModule Import(string source) {
    var result = KotlinFrontend.Import("Snippet.kt", source);
    return result.Module ?? throw new InvalidOperationException(string.Join(Environment.NewLine, result.Diagnostics));
  }

  private static string Interpreted(string source) {
    var lines = new List<string>();
    IrInterpreter.Instantiate(Import(source), lines.Add).Call("f");
    return string.Concat(lines.Select(line => line + "~"));
  }

  /// <summary>The lines <c>f</c> of the program prints in C# of a profile, each ended by '~'.</summary>
  private static string Printed(string source, string profile) {
    var parsed = CSharpProfile.Parse(profile);
    var text = LegalizedCSharp.Emit(Import(source), parsed)[0].Content;
    Assert.That(GeneratedCSharp.ComplaintsFor(text, parsed.Name, parsed.LanguageVersionName), Is.Empty, text);
    var compiled = GeneratedCSharp.Compile(text, false);
    using var output = new StringWriter(CultureInfo.InvariantCulture) { NewLine = "~" };
    var previous = Console.Out;
    try {
      Console.SetOut(output);
      compiled.Method("f").Invoke(null, []);
    } finally {
      Console.SetOut(previous);
    }

    return output.ToString();
  }

  private const string Inserts = "fun f() {\n  val nm = HashMap<String?, Int>()\n  nm[\"b\"] = 1\n  nm[null] = 2\n  nm[\"a\"] = 3\n  nm[null] = 4\n  println(nm)\n  println(nm[null])\n  println(nm.containsKey(null))\n}";
  private const string Elements = "fun f() {\n  val s = HashSet<Int?>()\n  for (x in listOf<Int?>(3, null, -1, 17, null, 16)) s.add(x)\n  println(s.size)\n  println(s.joinToString(\",\"))\n}";
  private const string OnlyNull = "fun f() {\n  val s = mutableSetOf<Int?>(null)\n  println(s.size)\n  println(s.remove(null))\n  println(s.size)\n  println(s.remove(null))\n}";

  // The members, the constructions, keys of every kind, a map and a set in fields, a table that grows around the null.
  private const string Members = "data class D(val a: Int, val b: String?)\n"
    + "class H { val seen = HashMap<D?, Int>(); var names: MutableSet<String?> = mutableSetOf() }\n"
    + "enum class E { X, Y }\n"
    + "fun count(m: Map<String?, Int>): Int { var t = 0; for ((k, v) in m) t += v * (if (k == null) 100 else k.length); return t }\n"
    + "fun f() {\n"
    + "  val nm = HashMap<String?, Int>(); nm[\"b\"] = 1; nm[null] = 2; nm[\"a\"] = 3; nm[null] = 4\n"
    + "  println(nm); println(nm[null]); println(nm.containsKey(null)); println(null in nm)\n"
    + "  val s = HashSet<Int?>(); for (x in listOf<Int?>(3, null, -1, 17, null, 16)) s.add(x)\n"
    + "  println(s.size); println(s.joinToString(\",\"))\n"
    + "  val l = LinkedHashMap<String?, Int>(); l[\"b\"] = 1; l[null] = 2; l[\"a\"] = 3; l[null] = 4\n"
    + "  println(l); println(count(l)); println(l.remove(null)); println(l); println(l.remove(null)); println(l[null])\n"
    + "  l[null] = 9; println(l); println(l.getOrDefault(null, 5)); println(l.size)\n"
    + "  val o = mutableSetOf<Int?>(null); println(o.size); println(o.remove(null)); println(o.size); println(o.remove(null)); println(null in o)\n"
    + "  val h = H(); h.seen[D(1, null)] = 1; h.seen[null] = 2; h.seen[D(1, null)] = 3; println(h.seen); println(h.seen[null])\n"
    + "  h.names.add(null); h.names.add(\"x\"); println(h.names.add(null)); println(h.names)\n"
    + "  println(hashMapOf<String?, Int>(\"b\" to 1, null to 2, \"a\" to 3)); println(setOf<Int?>(1, null, 1)); println(hashSetOf<Int?>(5, null, 4))\n"
    + "  println(mapOf<Long?, String>(1L to \"a\", null to \"n\"))\n"
    + "  val b = HashMap<Boolean?, Int>(); b[true] = 1; b[null] = 0; b[false] = 2; println(b)\n"
    + "  val g = HashMap<Long?, Int>(); g[5000000000L] = 1; g[null] = 0; g[-1L] = 2; println(g)\n"
    + "  for (k in nm.keys) println(k); for (v in nm.values) println(v)\n"
    + "  var key: String? = null; println(nm.getOrPut(key) { 7 }); key = \"q\"; println(nm.getOrPut(key) { 7 }); nm.clear(); println(nm.isEmpty()); println(nm)\n"
    + "  val es = mutableSetOf<E?>(E.Y, null, E.X); println(es); println(E.X in es)\n"
    + "  val sp = mutableSetOf<String?>(\"a\"); sp += null; println(sp); sp -= null; println(sp); println(setOf<Int?>(3, null).map { it ?: 0 }); println(setOf<Int?>(3, null).any { it == null }); for ((k, v) in l) println(\"$k $v\"); println(l.mapValues { it.value + 1 }); println(l.filterKeys { it != null }); println(setOf<Int?>(null, 1) == setOf<Int?>(1, null)); println(hashSetOf<String?>(null, \"z\").contains(null)); println(setOf<Int?>(null,1).toMutableSet())\n"
    + "  val big = HashMap<Int?, Int>(); big[null] = -1; for (i in 0..40) big[i * 3] = i; big.remove(null); big[null] = -2; println(big)\n"
    + "  val m2 = mutableMapOf<Int?, Int>(); m2.putAll(mapOf<Int?, Int>(null to 1, 2 to 3)); println(m2); m2.remove(2); println(m2); println(m2 == mapOf<Int?, Int>(null to 1))\n"
    + "}\n";

  private const string MembersPrint = "{null=4, a=3, b=1}~"
    + "4~"
    + "true~"
    + "true~"
    + "5~"
    + "null,-1,16,17,3~"
    + "{b=1, null=4, a=3}~"
    + "404~"
    + "4~"
    + "{b=1, a=3}~"
    + "null~"
    + "null~"
    + "{b=1, a=3, null=9}~"
    + "9~"
    + "3~"
    + "1~"
    + "true~"
    + "0~"
    + "false~"
    + "false~"
    + "{null=2, D(a=1, b=null)=3}~"
    + "2~"
    + "false~"
    + "[null, x]~"
    + "{null=2, a=3, b=1}~"
    + "[1, null]~"
    + "[null, 4, 5]~"
    + "{1=a, null=n}~"
    + "{null=0, false=2, true=1}~"
    + "{null=0, -1=2, 5000000000=1}~"
    + "null~"
    + "a~"
    + "b~"
    + "4~"
    + "3~"
    + "1~"
    + "4~"
    + "7~"
    + "true~"
    + "{}~"
    + "[Y, null, X]~"
    + "true~"
    + "[a, null]~"
    + "[a]~"
    + "[3, 0]~"
    + "true~"
    + "b 1~"
    + "a 3~"
    + "null 9~"
    + "{b=2, a=4, null=10}~"
    + "{b=1, a=3}~"
    + "true~"
    + "true~"
    + "[null, 1]~"
    + "{0=0, null=-2, 66=22, 3=1, 69=23, 6=2, 72=24, 9=3, 75=25, 12=4, 78=26, 15=5, 81=27, 18=6, 84=28, 21=7, 87=29, 24=8, 90=30, 27=9, 93=31, 30=10, 96=32, 33=11, 99=33, 36=12, 102=34, 39=13, 105=35, 42=14, 108=36, 45=15, 111=37, 48=16, 114=38, 51=17, 117=39, 54=18, 120=40, 57=19, 60=20, 63=21}~"
    + "{null=1, 2=3}~"
    + "{null=1}~"
    + "true~";

  // A Char is a key like any other since collections hold it as a character (#4828).
  private const string Chars = "fun f0(a: Int) { val s = mutableSetOf<Char?>(null, 'a'); s.add('a' + a); s.add(null); println(\"$s ${s.size} ${null in s} ${'b' in s}\") }\n"
    + "fun f1(a: Int) { val s: Set<Char?> = setOf('x', if (a > 0) 'y' else null); println(\"\" + s + s.contains(null) + s.map { it ?: '-' }) }\n"
    + "fun f2(a: Int) { val m = mutableMapOf<Char?, Int>(); m[null] = a; m['k'] = 2; m['k' + a] = 3; println(\"$m ${m[null]} ${m['k']} ${m['z']}\") }\n"
    + "fun f3(a: Int) { val m = HashMap<Char?, Int>(); m['k'] = a; m[null] = 4; println(\"${m['k']} ${m[null]} ${m.size} ${m.containsKey('q')}\") }\n"
    + "fun f6(a: Int) { val s = mutableSetOf<Char?>('a'); for (c in \"ab$a\") s += c; var t = \"\"; for (c in s) t += c; println(t + s.remove('b') + s) }\n"
    + "fun f() { for (a in 0..1) { f0(a); f1(a); f2(a); f3(a); f6(a) } }";

  private const string CharsPrint = "[null, a] 2 true false~"
    + "[x, null]true[x, -]~"
    + "{null=0, k=3} 0 3 null~"
    + "0 4 2 false~"
    + "ab0true[a, 0]~"
    + "[null, a, b] 3 true true~"
    + "[x, y]false[x, y]~"
    + "{null=1, k=2, l=3} 1 2 null~"
    + "1 4 2 false~"
    + "ab1true[a, 1]~";

  [TestCase(Inserts, "{null=4, a=3, b=1}~4~true~")]
  [TestCase(Elements, "5~null,-1,16,17,3~")]
  [TestCase("fun f() {\n  val m = LinkedHashMap<String?, Int>()\n  m[\"b\"] = 1\n  m[null] = 2\n  m[\"a\"] = 3\n  m[null] = 4\n  println(m)\n}", "{b=1, null=4, a=3}~")]
  [TestCase(OnlyNull, "1~true~0~false~")]
  [TestCase(Members, MembersPrint)]
  [TestCase(Chars, CharsPrint)]
  public void ANullKey_IsOneKeyAmongTheOthers(string source, string expected) => Assert.Multiple(() => {
    Assert.That(Interpreted(source), Is.EqualTo(expected), "the interpreter");
    foreach (var profile in (string[])["net2.0", "net4.8", "net10.0"])
      Assert.That(Printed(source, profile), Is.EqualTo(expected), profile);
  });

  /// <summary>The classes of a module with an optional key are the same whatever line ends the checkout gave their text.</summary>
  [TestCase(CSharpCollectionClasses.KeyedSlots, TestName = "TheSlots_OfACheckoutWithCrLf_TakeANullKey")]
  [TestCase(CSharpCollectionClasses.JavaSlots, TestName = "TheSlotsInTheJvmsOrder_OfACheckoutWithCrLf_TakeANullKey")]
  public void TheSlots_TakeANullKeyWhateverTheLineEnds(string text)
    => Assert.That(CSharpCollectionClasses.Slots(text.ReplaceLineEndings("\r\n"), true), Is.EqualTo(CSharpCollectionClasses.Slots(text.ReplaceLineEndings("\n"), true)));

  [TestCase("javascript")]
  [TestCase("python")]
  [TestCase("rust")]
  [TestCase("go")]
  [TestCase("perl")]
  [TestCase("cpp")]
  [TestCase("jvm")]
  [TestCase("msil")]
  [TestCase("kotlin")]
  [TestCase("vbscript")]
  [TestCase("visualbasic")]
  [TestCase("powerbasic")]
  [TestCase("batch")]
  public void AnotherBackend_RefusesANullableKeyByName(string target) {
    var folder = Directory.CreateTempSubdirectory("polypiler-nullable-keys-");
    try {
      foreach (var source in (string[])[Inserts, OnlyNull]) {
        var input = Path.Combine(folder.FullName, "Keys.kt");
        File.WriteAllText(input, source);
        using var output = new StringWriter(CultureInfo.InvariantCulture);
        using var errors = new StringWriter(CultureInfo.InvariantCulture);
        Program.Run(["translate", input, "--from", "kotlin", "--to", target, "--output", Path.Combine(folder.FullName, "out")], output, errors);
        Assert.That(errors.ToString(), Does.Contain("a map or a set with an optional key").And.Not.Contain("PLY0100"));
      }
    } finally {
      folder.Delete(true);
    }
  }

  [TestCase("typealias W = UShort\nfun f(s: Set<Char?>): Int = s.size", "a collection of Char beside a UShort")]
  [TestCase("fun f(a: Int): String { val s = HashSet<Char?>(); s.add('b'); s.add(null); s.add('a' + a); return \"\" + s }", "a HashSet of keys of the type Char? enumerates in the order of their hashCode")]
  [TestCase("fun f(s: Set<Double?>): Int = s.size", "a Set<Double?>")]
  [TestCase("enum class E { X }\nfun f(): String { val s = HashSet<E?>(); s.add(null); return \"$s\" }", "enumerates in the order of their hashCode")]
  public void AKeyOfAnotherKind_IsRefused(string source, string message)
    => Assert.That(string.Join("\n", KotlinFrontend.Import("Snippet.kt", source).Diagnostics), Does.Contain(message));

  /// <summary>A module without such a key keeps the dictionary of the framework.</summary>
  [Test]
  public void AModuleWithoutANullableKey_HasNoClassForThem()
    => Assert.That(LegalizedCSharp.Emit(Import("fun f(): String { val s = HashSet<Int>(); s.add(1); return \"$s\" }"), CSharpProfile.Default)[0].Content, Does.Not.Contain("NullableKeys"));

  [Test]
  public void TheKeysOfTheIr_MayBeOptional() => Assert.Multiple(() => {
    Assert.That(IrType.Set(IrType.Optional(IrType.String), MapOrder.JavaHash).IsStorable, Is.True);
    Assert.That(IrType.Map(IrType.Optional(IrType.I32), IrType.I32, MapOrder.Insertion).IsStorable, Is.True);
    Assert.That(IrType.Set(IrType.Optional(IrType.F64), MapOrder.Insertion).IsStorable, Is.False, "a floating-point number");
    Assert.That(IrType.Set(IrType.Optional(IrType.String, IrMissing.Undefined), MapOrder.Insertion).IsStorable, Is.False, "JavaScript's undefined");
  });

}
