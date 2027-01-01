using System;
using System.Collections.Generic;
using NUnit.Framework;
using Polypiler.Backends.Testing;
using Polypiler.Core.Backends.CSharp;
using Polypiler.Core.Frontends.Kotlin;
using Polypiler.Core.IR;
using Polypiler.Prototype.Testing;

namespace Polypiler.Tests.Frontends.Kotlin;

/// <summary>
/// toMap, associate, singleOrNull, filterKeys, filterValues and toSortedMap (#3758), in the order of the JVM's <c>LinkedHashMap</c> and <c>TreeMap</c>: what a snippet computes in the interpreter and in C#, with what <c>kotlinc</c> 2.4.21 on JDK 27
/// printed for the same function with a <c>main</c> that prints it, and what is refused by name.
/// </summary>
[TestFixture]
public sealed class KotlinMapMembersTests {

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

  [TestCase("probe lines", "fun f(): String {\n  val parameters = listOf(\"a\" to \"15\", \"b\" to \"x\", \"c\" to \"2\")\n  val values: Map<String, Int> = parameters.mapNotNull { (k, v) -> v.toIntOrNull()?.let { k to it } }.toMap()\n  val stack = mutableListOf(4)\n  val files = mapOf(\"b.glsl\" to \"1\", \"notes.txt\" to \"2\", \"A.glsl\" to \"3\")\n  val library = files.filterKeys { it.endsWith(\".glsl\") }.toSortedMap(String.CASE_INSENSITIVE_ORDER).mapValues { (name, text) -> name.length + text.length }\n  val choices = library.filterValues { it > 6 }.keys.toList()\n  val read = listOf(\"p\", \"qq\").associate { it to it.length }\n  return \"$values ${stack.singleOrNull()} $library $choices $read\"\n}\n", "{a=15, c=2} 4 {A.glsl=7, b.glsl=7} [A.glsl, b.glsl] {p=1, qq=2}")]
  [TestCase("toMap", "fun f(): String = \"${listOf(\"b\" to 1, \"a\" to 2).toMap()} ${listOf(\"b\" to 1, \"a\" to 2, \"b\" to 3).toMap()} ${listOf<Pair<Int, Int>>().toMap()}\"\n", "{b=1, a=2} {b=3, a=2} {}")]
  [TestCase("associate", "fun f(): String = \"${listOf(\"x\", \"yy\").associate { it to it.length }} ${listOf(\"x\", \"yy\", \"z\").associate { it.length to it }} ${setOf(3, 1).associate { it to it * 2 }}\"\n", "{x=1, yy=2} {1=z, 2=yy} {3=6, 1=2}")]
  [TestCase("case-insensitive order", "fun f(): String {\n  val keys = listOf(\"b\", \"A\", \"a\", \"B\", \"_\", \"Z\", \"\\u00DF\", \"\\u0130\", \"\\u0131\", \"i\", \"I\", \"\\uD801\\uDC00\", \"\\uD801\\uDC28\", \"ab\", \"Ab\", \"\")\n  val m = mutableMapOf<String, Int>()\n  for ((i, k) in keys.withIndex()) m[k] = i\n  val s = m.toSortedMap(String.CASE_INSENSITIVE_ORDER)\n  var out = \"\"\n  for ((k, v) in s) out += (if (out == \"\") \"\" else \",\") + k.map { c -> c.code }.joinToString(\"+\") + \"=\" + v\n  return out\n}\n", "=15,95=4,65=2,97+98=14,98=3,304=10,90=5,223=6,55297+56320=12")]
  [TestCase("natural order", "fun f(): String = \"${mapOf(\"b\" to 1, \"B\" to 2, \"a\" to 3, \"\\u00E9\" to 4).toSortedMap()} ${mapOf(3 to \"c\", -1 to \"a\", 2 to \"b\").toSortedMap()}\"\n", "{B=2, a=3, b=1, \u00e9=4} {-1=a, 2=b, 3=c}")]
  [TestCase("sorted then mapValues", "fun f(): String {\n  val s = mapOf(\"b\" to 1, \"A\" to 2, \"a\" to 3).toSortedMap(String.CASE_INSENSITIVE_ORDER)\n  return \"$s ${s.mapValues { (k, v) -> k + v }} ${s.keys.toList()} ${s.filterValues { it > 1 }}\"\n}\n", "{A=3, b=1} {A=A3, b=b1} [A, b] {A=3}")]
  [TestCase("singleOrNull", "fun f(): String = \"${listOf<Int>().singleOrNull()} ${listOf(5).singleOrNull()} ${listOf(1, 2).singleOrNull()} ${setOf(\"s\").singleOrNull()} ${listOf(1.5).singleOrNull() == 1.5}\"\n", "null 5 null s true")]
  [TestCase("filterKeys and filterValues", "fun f(): String {\n  val m = mapOf(\"a\" to 1, \"bb\" to 2, \"c\" to 3)\n  return \"${m.filterKeys { it.length == 1 }} ${m.filterKeys { true }} ${m.filterKeys { false }} ${m.filterValues { it != 2 }} ${m.filterValues { true }} ${m.filterValues { false }}\"\n}\n", "{a=1, c=3} {a=1, bb=2, c=3} {} {a=1, c=3} {a=1, bb=2, c=3} {}")]
  [TestCase("an empty map", "fun f(): String {\n  val m = mapOf<String, Int>()\n  return \"${m.filterKeys { true }} ${m.filterValues { true }} ${m.mapValues { (k, v) -> k + v }} ${m.toSortedMap(String.CASE_INSENSITIVE_ORDER)} ${m.keys.toList()} ${m.toSortedMap().size}\"\n}\n", "{} {} {} {} [] 0")]
  [TestCase("results are copies", "fun f(): String {\n  val m = mutableMapOf(\"a\" to 1)\n  val k = m.filterKeys { true }\n  val s = m.toSortedMap()\n  m[\"b\"] = 2\n  return \"$m $k $s\"\n}\n", "{a=1, b=2} {a=1} {a=1}")]
  [TestCase("toMap of a map", "fun f(): String {\n  val m = mutableMapOf(\"b\" to 1, \"a\" to 2)\n  val c = m.toMap()\n  m[\"z\"] = 3\n  val h = HashMap<String, Int>()\n  h[\"b\"] = 1\n  h[\"a\"] = 2\n  val e = mutableMapOf<String, Int>().toMap()\n  return \"$c ${c.size} $m ${h.toMap()} $e\"\n}\n", "{b=1, a=2} 2 {b=1, a=2, z=3} {a=2, b=1} {}")]
  [TestCase("a sorted map read through a val", "fun f(): String {\n  val s = mapOf(\"b\" to 1, \"a\" to 2).toSortedMap()\n  var keys = \"\"\n  for ((k, v) in s) keys += k + v\n  return \"${s[\"a\"]} ${s.size} $keys ${s.keys.first()} \" + s\n}\n", "2 2 a2b1 a {a=2, b=1}")]
  [TestCase("keys of a Byte, a Short and a UInt", "fun f(): String = \"${mapOf(1.toByte() to 1, (-1).toByte() to 2).toSortedMap()} ${mapOf(300.toShort() to 1, (-300).toShort() to 2).toSortedMap()} ${mapOf(3u to 1, 4000000000u to 2, 1u to 3).toSortedMap()}\"\n", "{-1=2, 1=1} {-300=2, 300=1} {1=3, 3=1, 4000000000=2}")]
  [TestCase("singleOrNull of a list of nullable elements", "fun f(): String = \"${listOf<Int?>(null).singleOrNull()} ${listOf<Int?>(4).singleOrNull()} ${listOf<Int?>(4, null).singleOrNull()}\"\n", "null 4 null")]
  [TestCase("lookups in a map of the natural order", "fun f(): String {\n  val s = mapOf(\"b\" to 1, \"A\" to 2, \"a\" to 3).toSortedMap()\n  s.remove(\"A\")\n  return \"${s[\"b\"]} ${\"A\" in s} ${s.containsKey(\"a\")} ${s.getOrDefault(\"q\", 4)} ${s == mapOf(\"b\" to 1, \"a\" to 3)} ${s.keys.contains(\"a\")} $s\"\n}\n", "1 false true 4 true true {a=3, b=1}")]
  [TestCase("a sorted map plus a pair", "fun f(): String {\n  val s = mapOf(\"b\" to 1, \"A\" to 2).toSortedMap(String.CASE_INSENSITIVE_ORDER)\n  return \"${s + (\"B\" to 5)} \" + s\n}\n", "{A=2, b=1, B=5} {A=2, b=1}")]
  [TestCase("a sorted map in a method", "class C(val m: Map<String, Int>) {\n  fun text(): String {\n    val s = m.toSortedMap()\n    return \"$s\"\n  }\n}\n\nfun f(): String = C(mapOf(\"b\" to 1, \"a\" to 2)).text()\n", "{a=2, b=1}")]
  [TestCase("mapNotNull of a map a call before it made", "fun f(): String {\n  val m = mapOf(\"b\" to 1, \"a\" to 2, \"c\" to 3)\n  return \"${m.mapValues { it.value * 2 }.mapNotNull { (k, v) -> if (v > 2) k + v else null }} ${m.filterValues { it != 2 }.mapNotNull { it.key }}\"\n}\n", "[a4, c6] [b, c]")]
  [TestCase("mapNotNull of a sorted map", "fun f(): String = \"${mapOf(\"b\" to 1, \"a\" to 2).toSortedMap().mapNotNull { (k, v) -> k + v }}\"\n", "[a2, b1]")]
  [TestCase("filterKeys and filterValues of a nullable map", "fun g(m: Map<String, Int>?): String = \"${m?.filterKeys { it > \"a\" }} ${m?.filterValues { it > 1 }}\"\n\nfun f(): String = g(mapOf(\"b\" to 1, \"a\" to 2)) + \" \" + g(null)\n", "{b=1} {a=2} null null")]
  [TestCase("a sorted map of a nullable map", "fun g(m: Map<String, Int>?): String = \"${m?.toSortedMap()}\"\n\nfun f(): String = g(mapOf(\"b\" to 1, \"a\" to 2)) + g(null)\n", "{a=2, b=1}null")]
  public void ASnippet_IsKotlins(string name, string source, string expected)
    => Assert.That(Run(source), Is.EqualTo(expected), name);

  [TestCase("probe lines", "fun f(): String {\n  val parameters = listOf(\"a\" to \"15\", \"b\" to \"x\", \"c\" to \"2\")\n  val values: Map<String, Int> = parameters.mapNotNull { (k, v) -> v.toIntOrNull()?.let { k to it } }.toMap()\n  val stack = mutableListOf(4)\n  val files = mapOf(\"b.glsl\" to \"1\", \"notes.txt\" to \"2\", \"A.glsl\" to \"3\")\n  val library = files.filterKeys { it.endsWith(\".glsl\") }.toSortedMap(String.CASE_INSENSITIVE_ORDER).mapValues { (name, text) -> name.length + text.length }\n  val choices = library.filterValues { it > 6 }.keys.toList()\n  val read = listOf(\"p\", \"qq\").associate { it to it.length }\n  return \"$values ${stack.singleOrNull()} $library $choices $read\"\n}\n", "{a=15, c=2} 4 {A.glsl=7, b.glsl=7} [A.glsl, b.glsl] {p=1, qq=2}")]
  [TestCase("toMap", "fun f(): String = \"${listOf(\"b\" to 1, \"a\" to 2).toMap()} ${listOf(\"b\" to 1, \"a\" to 2, \"b\" to 3).toMap()} ${listOf<Pair<Int, Int>>().toMap()}\"\n", "{b=1, a=2} {b=3, a=2} {}")]
  [TestCase("associate", "fun f(): String = \"${listOf(\"x\", \"yy\").associate { it to it.length }} ${listOf(\"x\", \"yy\", \"z\").associate { it.length to it }} ${setOf(3, 1).associate { it to it * 2 }}\"\n", "{x=1, yy=2} {1=z, 2=yy} {3=6, 1=2}")]
  [TestCase("case-insensitive order", "fun f(): String {\n  val keys = listOf(\"b\", \"A\", \"a\", \"B\", \"_\", \"Z\", \"\\u00DF\", \"\\u0130\", \"\\u0131\", \"i\", \"I\", \"\\uD801\\uDC00\", \"\\uD801\\uDC28\", \"ab\", \"Ab\", \"\")\n  val m = mutableMapOf<String, Int>()\n  for ((i, k) in keys.withIndex()) m[k] = i\n  val s = m.toSortedMap(String.CASE_INSENSITIVE_ORDER)\n  var out = \"\"\n  for ((k, v) in s) out += (if (out == \"\") \"\" else \",\") + k.map { c -> c.code }.joinToString(\"+\") + \"=\" + v\n  return out\n}\n", "=15,95=4,65=2,97+98=14,98=3,304=10,90=5,223=6,55297+56320=12")]
  [TestCase("natural order", "fun f(): String = \"${mapOf(\"b\" to 1, \"B\" to 2, \"a\" to 3, \"\\u00E9\" to 4).toSortedMap()} ${mapOf(3 to \"c\", -1 to \"a\", 2 to \"b\").toSortedMap()}\"\n", "{B=2, a=3, b=1, \u00e9=4} {-1=a, 2=b, 3=c}")]
  [TestCase("sorted then mapValues", "fun f(): String {\n  val s = mapOf(\"b\" to 1, \"A\" to 2, \"a\" to 3).toSortedMap(String.CASE_INSENSITIVE_ORDER)\n  return \"$s ${s.mapValues { (k, v) -> k + v }} ${s.keys.toList()} ${s.filterValues { it > 1 }}\"\n}\n", "{A=3, b=1} {A=A3, b=b1} [A, b] {A=3}")]
  [TestCase("singleOrNull", "fun f(): String = \"${listOf<Int>().singleOrNull()} ${listOf(5).singleOrNull()} ${listOf(1, 2).singleOrNull()} ${setOf(\"s\").singleOrNull()} ${listOf(1.5).singleOrNull() == 1.5}\"\n", "null 5 null s true")]
  [TestCase("filterKeys and filterValues", "fun f(): String {\n  val m = mapOf(\"a\" to 1, \"bb\" to 2, \"c\" to 3)\n  return \"${m.filterKeys { it.length == 1 }} ${m.filterKeys { true }} ${m.filterKeys { false }} ${m.filterValues { it != 2 }} ${m.filterValues { true }} ${m.filterValues { false }}\"\n}\n", "{a=1, c=3} {a=1, bb=2, c=3} {} {a=1, c=3} {a=1, bb=2, c=3} {}")]
  [TestCase("an empty map", "fun f(): String {\n  val m = mapOf<String, Int>()\n  return \"${m.filterKeys { true }} ${m.filterValues { true }} ${m.mapValues { (k, v) -> k + v }} ${m.toSortedMap(String.CASE_INSENSITIVE_ORDER)} ${m.keys.toList()} ${m.toSortedMap().size}\"\n}\n", "{} {} {} {} [] 0")]
  [TestCase("results are copies", "fun f(): String {\n  val m = mutableMapOf(\"a\" to 1)\n  val k = m.filterKeys { true }\n  val s = m.toSortedMap()\n  m[\"b\"] = 2\n  return \"$m $k $s\"\n}\n", "{a=1, b=2} {a=1} {a=1}")]
  [TestCase("toMap of a map", "fun f(): String {\n  val m = mutableMapOf(\"b\" to 1, \"a\" to 2)\n  val c = m.toMap()\n  m[\"z\"] = 3\n  val h = HashMap<String, Int>()\n  h[\"b\"] = 1\n  h[\"a\"] = 2\n  val e = mutableMapOf<String, Int>().toMap()\n  return \"$c ${c.size} $m ${h.toMap()} $e\"\n}\n", "{b=1, a=2} 2 {b=1, a=2, z=3} {a=2, b=1} {}")]
  [TestCase("a sorted map read through a val", "fun f(): String {\n  val s = mapOf(\"b\" to 1, \"a\" to 2).toSortedMap()\n  var keys = \"\"\n  for ((k, v) in s) keys += k + v\n  return \"${s[\"a\"]} ${s.size} $keys ${s.keys.first()} \" + s\n}\n", "2 2 a2b1 a {a=2, b=1}")]
  [TestCase("keys of a Byte, a Short and a UInt", "fun f(): String = \"${mapOf(1.toByte() to 1, (-1).toByte() to 2).toSortedMap()} ${mapOf(300.toShort() to 1, (-300).toShort() to 2).toSortedMap()} ${mapOf(3u to 1, 4000000000u to 2, 1u to 3).toSortedMap()}\"\n", "{-1=2, 1=1} {-300=2, 300=1} {1=3, 3=1, 4000000000=2}")]
  [TestCase("singleOrNull of a list of nullable elements", "fun f(): String = \"${listOf<Int?>(null).singleOrNull()} ${listOf<Int?>(4).singleOrNull()} ${listOf<Int?>(4, null).singleOrNull()}\"\n", "null 4 null")]
  [TestCase("lookups in a map of the natural order", "fun f(): String {\n  val s = mapOf(\"b\" to 1, \"A\" to 2, \"a\" to 3).toSortedMap()\n  s.remove(\"A\")\n  return \"${s[\"b\"]} ${\"A\" in s} ${s.containsKey(\"a\")} ${s.getOrDefault(\"q\", 4)} ${s == mapOf(\"b\" to 1, \"a\" to 3)} ${s.keys.contains(\"a\")} $s\"\n}\n", "1 false true 4 true true {a=3, b=1}")]
  [TestCase("a sorted map plus a pair", "fun f(): String {\n  val s = mapOf(\"b\" to 1, \"A\" to 2).toSortedMap(String.CASE_INSENSITIVE_ORDER)\n  return \"${s + (\"B\" to 5)} \" + s\n}\n", "{A=2, b=1, B=5} {A=2, b=1}")]
  [TestCase("a sorted map in a method", "class C(val m: Map<String, Int>) {\n  fun text(): String {\n    val s = m.toSortedMap()\n    return \"$s\"\n  }\n}\n\nfun f(): String = C(mapOf(\"b\" to 1, \"a\" to 2)).text()\n", "{a=2, b=1}")]
  [TestCase("mapNotNull of a map a call before it made", "fun f(): String {\n  val m = mapOf(\"b\" to 1, \"a\" to 2, \"c\" to 3)\n  return \"${m.mapValues { it.value * 2 }.mapNotNull { (k, v) -> if (v > 2) k + v else null }} ${m.filterValues { it != 2 }.mapNotNull { it.key }}\"\n}\n", "[a4, c6] [b, c]")]
  [TestCase("mapNotNull of a sorted map", "fun f(): String = \"${mapOf(\"b\" to 1, \"a\" to 2).toSortedMap().mapNotNull { (k, v) -> k + v }}\"\n", "[a2, b1]")]
  [TestCase("filterKeys and filterValues of a nullable map", "fun g(m: Map<String, Int>?): String = \"${m?.filterKeys { it > \"a\" }} ${m?.filterValues { it > 1 }}\"\n\nfun f(): String = g(mapOf(\"b\" to 1, \"a\" to 2)) + \" \" + g(null)\n", "{b=1} {a=2} null null")]
  [TestCase("a sorted map of a nullable map", "fun g(m: Map<String, Int>?): String = \"${m?.toSortedMap()}\"\n\nfun f(): String = g(mapOf(\"b\" to 1, \"a\" to 2)) + g(null)\n", "{a=2, b=1}null")]
  public void ASnippet_RunsInCSharp(string name, string source, string expected)
    => Assert.That(RunCSharp(source), Is.EqualTo(expected), name);

  [TestCase("fun f(): String = \"\" + mapOf(\"bb\" to 1, \"a\" to 2).toSortedMap(compareBy { it.length })\n", "toSortedMap with a comparator the program defines")]
  [TestCase("fun f(): String = \"\" + mapOf(true to 1).toSortedMap()\n", "keys is outside the imported subset: it sorts strings and integers")]
  [TestCase("fun f(): String = \"\" + mapOf(1 to 2).toSortedMap(String.CASE_INSENSITIVE_ORDER)\n", "toSortedMap of a map of Int keys is outside the imported subset: it sorts strings")]
  [TestCase("fun f(): String {\n  val s = mapOf(\"b\" to 1).toSortedMap()\n  s[\"a\"] = 2\n  return \"\" + s\n}\n", "the SortedMap 's' of toSortedMap where a write could reach it")]
  [TestCase("fun f(): String {\n  val s = mapOf(\"b\" to 1).toSortedMap()\n  s.put(\"a\", 2)\n  return \"\" + s\n}\n", "the SortedMap 's' of toSortedMap where a write could reach it")]
  [TestCase("fun f(): String = \"\" + listOf(1, 2).toMap()\n", "toMap of a List<Int>, not of pairs")]
  [TestCase("fun f(): String = \"\" + listOf(1, 2).associate { it }\n", "associate of a lambda that gives an Int, not a Pair")]
  [TestCase("fun g(m: Map<String, Int>) = m.size\n\nfun f(): String = \"\" + g(mapOf(\"b\" to 1).toSortedMap())\n", "the SortedMap of toSortedMap where a write could reach it")]
  [TestCase("fun f(): String {\n  var s = mapOf(\"b\" to 1).toSortedMap()\n  return \"\" + s\n}\n", "the SortedMap of toSortedMap where a write could reach it")]
  [TestCase("fun f(): Map<String, Int> = mapOf(\"b\" to 1).toSortedMap()\n", "the SortedMap of toSortedMap where a write could reach it")]
  [TestCase("fun f(): String {\n  val s: java.util.SortedMap<String, Int> = mapOf(\"b\" to 1).toSortedMap()\n  return \"\" + s\n}\n", "the SortedMap of toSortedMap where a write could reach it")]
  [TestCase("fun f(): String {\n  val s = mapOf(\"b\" to 1).toSortedMap()\n  val t = s\n  return \"\" + t\n}\n", "the SortedMap 's' of toSortedMap where a write could reach it")]
  [TestCase("fun f(): String {\n  val s = mapOf(\"b\" to 1).toSortedMap()\n  s.also { it[\"a\"] = 2 }\n  return \"\" + s\n}\n", "where a write could reach it")]
  [TestCase("fun f(): String {\n  val s = mapOf(\"b\" to 1).toSortedMap()\n  s.let { it.put(\"a\", 2) }\n  return \"\" + s\n}\n", "where a write could reach it")]
  [TestCase("fun f(): String {\n  val s = mapOf(\"b\" to 1).toSortedMap()\n  val t = s.takeIf { it.size == 1 }\n  return \"\" + s\n}\n", "where a write could reach it")]
  [TestCase("fun f(): String {\n  val s = mapOf(\"b\" to 1).toSortedMap()\n  val t = s ?: mapOf(\"z\" to 1)\n  return \"\" + s\n}\n", "where a write could reach it")]
  [TestCase("fun f(): String {\n  val s = mapOf(\"b\" to 1).toSortedMap()\n  val p = s to 1\n  return \"\" + s\n}\n", "where a write could reach it")]
  [TestCase("fun f(): String {\n  val s = mapOf(\"b\" to 1).toSortedMap()\n  val l = listOf(mapOf(\"z\" to 1)) + s\n  return \"\" + s\n}\n", "where a write could reach it")]
  [TestCase("fun f(): String {\n  val s = mapOf(\"b\" to 1).toSortedMap(String.CASE_INSENSITIVE_ORDER)\n  return \"${s[\"B\"]}\"\n}\n", "a key looked up in the SortedMap 's' of toSortedMap")]
  [TestCase("fun f(): String {\n  val s = mapOf(\"b\" to 1).toSortedMap(String.CASE_INSENSITIVE_ORDER)\n  return \"${s.get(\"B\")}\"\n}\n", "a key looked up in the SortedMap 's' of toSortedMap")]
  [TestCase("fun f(): String {\n  val s = mapOf(\"b\" to 1).toSortedMap(String.CASE_INSENSITIVE_ORDER)\n  return \"${s.containsKey(\"B\")}\"\n}\n", "a key looked up in the SortedMap 's' of toSortedMap")]
  [TestCase("fun f(): String {\n  val s = mapOf(\"b\" to 1).toSortedMap(String.CASE_INSENSITIVE_ORDER)\n  return \"${s.getOrDefault(\"B\", 9)}\"\n}\n", "a key looked up in the SortedMap 's' of toSortedMap")]
  [TestCase("fun f(): String {\n  val s = mapOf(\"b\" to 1).toSortedMap(String.CASE_INSENSITIVE_ORDER)\n  return \"${s.remove(\"B\")}\"\n}\n", "a key looked up in the SortedMap 's' of toSortedMap")]
  [TestCase("fun f(): String {\n  val s = mapOf(\"b\" to 1).toSortedMap(String.CASE_INSENSITIVE_ORDER)\n  return \"${\"B\" in s}\"\n}\n", "a key looked up in the SortedMap 's' of toSortedMap")]
  [TestCase("fun f(): String {\n  val s = mapOf(\"b\" to 1).toSortedMap(String.CASE_INSENSITIVE_ORDER)\n  return \"${s == mapOf(\"B\" to 1)}\"\n}\n", "a key looked up in the SortedMap 's' of toSortedMap")]
  [TestCase("fun f(): String {\n  val s = mapOf(\"b\" to 1).toSortedMap(String.CASE_INSENSITIVE_ORDER)\n  return \"${s.keys.contains(\"B\")}\"\n}\n", "a key looked up in the SortedMap 's' of toSortedMap")]
  [TestCase("fun f(): String = \"${mapOf(\"b\" to 1).toSortedMap(String.CASE_INSENSITIVE_ORDER)[\"B\"]}\"\n", "a key looked up in the SortedMap of toSortedMap")]
  [TestCase("fun Map<String, Int>.own(): Map<String, Int> = toSortedMap()\n\nfun f(): String = \"${mapOf(\"b\" to 1).own()}\"\n", "where a write could reach it")]
  [TestCase("class C {\n  val m = mapOf(\"b\" to 1).toSortedMap()\n}\n\nfun f(): String = \"${C().m}\"\n", "where a write could reach it")]
  [TestCase("object O {\n  fun m(): String {\n    val s = mapOf(\"b\" to 1).toSortedMap()\n    s[\"a\"] = 1\n    return \"$s\"\n  }\n}\n\nfun f(): String = O.m()\n", "where a write could reach it")]
  public void OutsideTheSubset_IsRefused(string source, string message)
    => Assert.That(Refusal(source), Does.Contain(message));

}
