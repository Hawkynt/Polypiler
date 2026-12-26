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
/// <c>Character.digit(c, radix)</c>, <c>distinct()</c> of a list or a set and <c>mapNotNull</c> of a map (#3566), as MediaDroyd's MpvShader uses them.
/// </summary>
[TestFixture]
public sealed class KotlinDigitsDistinctTests {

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
  [TestCase("digit", "fun f(): String = \"${Character.digit('7', 10)} ${Character.digit('f', 16)} ${Character.digit('F', 16)} ${Character.digit('g', 16)} ${Character.digit('z', 36)} ${Character.digit('9', 8)} ${Character.digit('\\u0663', 10)} ${Character.digit('7', 1)} ${Character.digit('7', 37)}\"\n", "7 15 15 -1 35 -1 3 -1 -1")]
  [TestCase("digit radix bounds", "fun f(): String = \"${Character.digit('1', 2)} ${Character.digit('2', 2)} ${Character.digit('Z', 36)} ${Character.digit('\\uFF21', 11)} ${Character.digit('\\uFF5A', 36)} ${Character.digit(' ', 36)}\"\n", "1 -1 35 10 35 -1")]
  [TestCase("digit of a variable", "fun f(): String {\n  val hex = \"0aF9x\"\n  return hex.map { Character.digit(it, 16) }.joinToString(\",\") + \" \" + hex.any { Character.digit(it, 16) < 0 }\n}\n", "0,10,15,9,-1 true")]
  [TestCase("distinct", "fun f(): String = \"${listOf(3, 1, 3, 2, 1).distinct()} ${listOf(\"b\", \"a\", \"b\").distinct()} ${listOf<Int>().distinct()}\"\n", "[3, 1, 2] [b, a] []")]
  [TestCase("distinct of data classes and doubles", "data class P(val x: Int)\n\nfun f(): String = \"${listOf(P(1), P(2), P(1)).distinct()} ${listOf(0.0, -0.0, 0.0, Double.NaN, Double.NaN).distinct().size} ${setOf(2, 1).distinct()}\"\n", "[P(x=1), P(x=2)] 3 [2, 1]")]
  [TestCase("distinct is a copy", "fun f(): String {\n  val a = mutableListOf(1, 2)\n  val b = a.distinct()\n  a.add(3)\n  return \"$a $b\"\n}\n", "[1, 2, 3] [1, 2]")]
  [TestCase("mapNotNull of a map", "fun f(): String = \"${mapOf(\"a\" to \"1\", \"b\" to \"x\", \"c\" to \"3\").mapNotNull { (k, v) -> v.toIntOrNull()?.let { k to it } }}\"\n", "[(a, 1), (c, 3)]")]
  [TestCase("mapNotNull of an entry", "fun f(): String = \"${mapOf(1 to \"x\", 2 to \"yy\").mapNotNull { e -> if (e.key > 1) e.value.length else null }} ${mapOf<String, String>().mapNotNull { it.value }}\"\n", "[2] []")]
  [TestCase("mapNotNull never null", "fun f(): String = \"\" + mapOf(1 to 2, 3 to 4).mapNotNull { it.value + it.key }\n", "[3, 7]")]
  public void ASnippet_IsKotlins(string name, string source, string expected)
    => Assert.That(Run(source), Is.EqualTo(expected), name);

  [TestCase("digit", "fun f(): String = \"${Character.digit('7', 10)} ${Character.digit('f', 16)} ${Character.digit('F', 16)} ${Character.digit('g', 16)} ${Character.digit('z', 36)} ${Character.digit('9', 8)} ${Character.digit('\\u0663', 10)} ${Character.digit('7', 1)} ${Character.digit('7', 37)}\"\n", "7 15 15 -1 35 -1 3 -1 -1")]
  [TestCase("digit radix bounds", "fun f(): String = \"${Character.digit('1', 2)} ${Character.digit('2', 2)} ${Character.digit('Z', 36)} ${Character.digit('\\uFF21', 11)} ${Character.digit('\\uFF5A', 36)} ${Character.digit(' ', 36)}\"\n", "1 -1 35 10 35 -1")]
  [TestCase("digit of a variable", "fun f(): String {\n  val hex = \"0aF9x\"\n  return hex.map { Character.digit(it, 16) }.joinToString(\",\") + \" \" + hex.any { Character.digit(it, 16) < 0 }\n}\n", "0,10,15,9,-1 true")]
  [TestCase("distinct", "fun f(): String = \"${listOf(3, 1, 3, 2, 1).distinct()} ${listOf(\"b\", \"a\", \"b\").distinct()} ${listOf<Int>().distinct()}\"\n", "[3, 1, 2] [b, a] []")]
  [TestCase("distinct of data classes and doubles", "data class P(val x: Int)\n\nfun f(): String = \"${listOf(P(1), P(2), P(1)).distinct()} ${listOf(0.0, -0.0, 0.0, Double.NaN, Double.NaN).distinct().size} ${setOf(2, 1).distinct()}\"\n", "[P(x=1), P(x=2)] 3 [2, 1]")]
  [TestCase("distinct is a copy", "fun f(): String {\n  val a = mutableListOf(1, 2)\n  val b = a.distinct()\n  a.add(3)\n  return \"$a $b\"\n}\n", "[1, 2, 3] [1, 2]")]
  [TestCase("mapNotNull of a map", "fun f(): String = \"${mapOf(\"a\" to \"1\", \"b\" to \"x\", \"c\" to \"3\").mapNotNull { (k, v) -> v.toIntOrNull()?.let { k to it } }}\"\n", "[(a, 1), (c, 3)]")]
  [TestCase("mapNotNull of an entry", "fun f(): String = \"${mapOf(1 to \"x\", 2 to \"yy\").mapNotNull { e -> if (e.key > 1) e.value.length else null }} ${mapOf<String, String>().mapNotNull { it.value }}\"\n", "[2] []")]
  [TestCase("mapNotNull never null", "fun f(): String = \"\" + mapOf(1 to 2, 3 to 4).mapNotNull { it.value + it.key }\n", "[3, 7]")]
  public void ASnippet_RunsInCSharp(string name, string source, string expected)
    => Assert.That(RunCSharp(source), Is.EqualTo(expected), name);

  [TestCase("fun f(): String = \"\" + Character.digit(55, 10)\n", "Character.digit of a code point")]
  public void OutsideTheSubset_IsRefused(string source, string message)
    => Assert.That(Refusal(source), Does.Contain(message));


  // The runs of code units Character.digit(c, 36) counts up in, as JDK 27 has them: the first code unit in hex, the
  // length and the first value, which the same loop compiled by kotlinc printed. Compiled, the loop over every code unit is quick.
  private const string JdkDigitRuns = "30 10 0;41 26 10;61 26 10;660 10 0;6f0 10 0;7c0 10 0;966 10 0;9e6 10 0;a66 10 0;ae6 10 0;b66 10 0;be6 10 0;c66 10 0;ce6 10 0;d66 10 0;de6 10 0;e50 10 0;ed0 10 0;f20 10 0;1040 10 0;1090 10 0;17e0 10 0;1810 10 0;1946 10 0;19d0 10 0;1a80 10 0;1a90 10 0;1b50 10 0;1bb0 10 0;1c40 10 0;1c50 10 0;a620 10 0;a8d0 10 0;a900 10 0;a9d0 10 0;a9f0 10 0;aa50 10 0;abf0 10 0;ff10 10 0;ff21 26 10;ff41 26 10";

  [Test]
  public void EveryCodeUnit_HasTheJdksDigit() {
    const string source = "fun f(): String {\n  val runs = mutableListOf<String>()\n  var c = 0\n  while (c < 65536) {\n    val v = Character.digit(c.toChar(), 36)\n"
      + "    if (v < 0) {\n      c++\n      continue\n    }\n    var e = c\n    while (e + 1 < 65536 && Character.digit((e + 1).toChar(), 36) == Character.digit(e.toChar(), 36) + 1) e++\n"
      + "    runs.add(\"\" + c + \" \" + (e - c + 1) + \" \" + v)\n    c = e + 1\n  }\n  return runs.joinToString(\";\")\n}\n";
    var expected = string.Join(";", JdkDigitRuns.Split(';').Select(run => run.Split(' ') is [var start, var length, var value] ? $"{Convert.ToInt32(start, 16)} {length} {value}" : run));
    Assert.That(RunCSharp(source), Is.EqualTo(expected));
  }

}
