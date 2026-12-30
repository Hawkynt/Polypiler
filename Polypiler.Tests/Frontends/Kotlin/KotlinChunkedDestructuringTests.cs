using System;
using System.Diagnostics;
using System.IO;
using System.Linq;
using System.Text.Json;
using NUnit.Framework;
using Polypiler.Backends.Testing;
using Polypiler.Core.Backends.CSharp;
using Polypiler.Core.Backends.JavaScript;
using Polypiler.Core.Frontends.Kotlin;
using Polypiler.Core.IR;
using Polypiler.Prototype.Testing;

namespace Polypiler.Tests.Frontends.Kotlin;

/// <summary>
/// <c>chunked(size)</c> of a list or a set and the destructuring of a list (#4136): what a snippet computes in the
/// interpreter and in C#, and what is refused by name. Every expected text is what kotlinc 2.4.21 on openjdk 27
/// printed for the same function.
/// </summary>
[TestFixture]
public sealed class KotlinChunkedDestructuringTests {

  private static IrModule Import(string source) {
    var result = KotlinFrontend.Import("Snippet.kt", source);
    return result.Module ?? throw new InvalidOperationException(string.Join(Environment.NewLine, result.Diagnostics));
  }

  private static string Run(string source, int a) => PrototypeFixture.InterpretedOutcome(Import(source), new PrototypeCall("f", [a]));

  private const string SixElements = "fun f(a: Int): String = listOf(1, 2, 3, 4, 5, 6).chunked(a).toString()";
  private const string SevenElements = "fun f(a: Int): String = listOf(1, 2, 3, 4, 5, 6, 7).chunked(a).toString()";
  private const string Refused = "fun f(a: Int): String = try { listOf(1).chunked(a).toString() } catch (e: IllegalArgumentException) { \"iae \" + e.message }";
  private const string Copied = "fun f(a: Int): String {\n  val m = mutableListOf(1, 2, 3)\n  val cs = m.chunked(a)\n  m[0] = 9\n  return cs.toString() + m\n}";
  private const string Cells = "class Cell(val r: Int, val c: Int, val m: Int, val n: Int)\n"
    + "private fun cells(vararg values: Int) = values.toList().chunked(4).map { (r, c, m, n) -> Cell(r, c, m, n) }\n"
    + "fun f(a: Int): Int {\n  val cs = cells(1, 2, 3, 4, 5, 6, 7, a)\n  return cs.size * 100 + cs[1].r * 10 + cs[1].n\n}";
  private const string Short = "fun f(a: Int): String = try {\n  val (x, y, z) = listOf(a, 2)\n  \"${x + y + z}\"\n} catch (e: IndexOutOfBoundsException) { \"oob\" }";

  // Chunks of one, of a divisor, of the size and over it; a remainder; an empty receiver; a set; a lambda over the chunks.
  [TestCase(SixElements, 1, "[[1], [2], [3], [4], [5], [6]]")]
  [TestCase(SixElements, 2, "[[1, 2], [3, 4], [5, 6]]")]
  [TestCase(SixElements, 3, "[[1, 2, 3], [4, 5, 6]]")]
  [TestCase(SixElements, 6, "[[1, 2, 3, 4, 5, 6]]")]
  [TestCase(SixElements, 7, "[[1, 2, 3, 4, 5, 6]]")]
  [TestCase(SixElements, 10, "[[1, 2, 3, 4, 5, 6]]")]
  [TestCase(SevenElements, 3, "[[1, 2, 3], [4, 5, 6], [7]]")]
  [TestCase(SevenElements, 7, "[[1, 2, 3, 4, 5, 6, 7]]")]
  [TestCase(SevenElements, 8, "[[1, 2, 3, 4, 5, 6, 7]]")]
  [TestCase("fun f(a: Int): Int = emptyList<Int>().chunked(a).size", 2, "0")]
  [TestCase("fun f(a: Int): String = setOf(\"x\", \"y\", \"z\").chunked(a).toString()", 2, "[[x, y], [z]]")]
  [TestCase("fun f(a: Int): Int = listOf(1, 2, 3, 4, 5).chunked(2).sumOf { it.size * a }", 3, "15")]
  // The size is checked before any element is read, with the library's message.
  [TestCase(Refused, 0, "iae size 0 must be greater than zero.")]
  [TestCase(Refused, -1, "iae size -1 must be greater than zero.")]
  [TestCase(Refused, 1, "[[1]]")]
  // The chunks are copies: a later change of the receiver does not reach them.
  [TestCase(Copied, 2, "[[1, 2], [3]][9, 2, 3]")]
  public void Chunked_HasKotlinsMeaning(string source, int a, string expected)
    => Assert.That(Run(source, a), Is.EqualTo(expected));

  // Two names of three elements, a skipped one, five names, a short list; in a lambda, in a for loop; once; Xbrz's cells.
  [TestCase("fun f(a: Int): Int {\n  val (x, y) = listOf(a, a * 10, 7)\n  return x + y\n}", 3, "33")]
  [TestCase("fun f(a: Int): String {\n  val (x, _, z) = listOf(\"p\", \"q\", \"r$a\")\n  return x + z\n}", 5, "pr5")]
  [TestCase("fun f(a: Int): Int {\n  val (p, q, r, s, t) = listOf(1, 2, 3, 4, a)\n  return p + q + r + s + t\n}", 5, "15")]
  [TestCase(Short, 1, "oob")]
  [TestCase("fun f(a: Int): String = listOf(listOf(1, 2), listOf(a, 4)).map { (x, y) -> x * y }.toString()", 3, "[2, 12]")]
  [TestCase("fun f(a: Int): Int {\n  var s = 0\n  for ((x, y) in listOf(listOf(a, 1), listOf(2, 3))) s += x - y\n  return s\n}", 4, "2")]
  [TestCase("fun f(a: Int): Int {\n  var calls = 0\n  fun l(): List<Int> {\n    calls++\n    return listOf(a, 2)\n  }\n  val (x, y) = l()\n  return calls * 100 + x + y\n}", 1, "103")]
  [TestCase(Cells, 9, "259")]
  public void TheDestructuringOfAList_HasKotlinsMeaning(string source, int a, string expected)
    => Assert.That(Run(source, a), Is.EqualTo(expected));

  [TestCase("fun f() {\n  val (a, b, c, d, e, g) = listOf(1, 2, 3, 4, 5, 6)\n}", "a List has no component6()")]
  [TestCase("fun f(): String = listOf(1, 2).chunked(1) { it.size }.toString()", "chunked with a transform is outside the imported subset")]
  [TestCase("fun f(): String = mapOf(1 to 2).chunked(1).toString()", "the member 'chunked' of a Map<i32, i32> is outside the imported subset")]
  public void OutsideTheSubset_IsRefusedByName(string source, string message)
    => Assert.That(string.Join("\n", KotlinFrontend.Import("Snippet.kt", source).Diagnostics), Does.Contain(message));

  [Test]
  public void InCSharp_ChunkedAndTheDestructuring_GiveKotlinsValues() {
    var source = Cells.Replace("fun f(a: Int)", "fun g(a: Int)") + "\n" + Refused.Replace("fun f(", "fun h(")
      + "\nfun f(): String = listOf(1, 2, 3, 4, 5, 6, 7).chunked(3).toString() + \" \" + g(9) + \" \" + h(0) + \" \" + h(1)";
    var text = LegalizedCSharp.Emit(Import(source), CSharpProfile.Default)[0].Content;
    Assert.That(GeneratedCSharp.Compile(text, false).Method("f").Invoke(null, []),
      Is.EqualTo("[[1, 2, 3], [4, 5, 6], [7]] 259 iae size 0 must be greater than zero. [[1]]"));
  }

  // The hidden parameter of a destructured lambda is a digit in the IR, which starts no identifier of JavaScript.
  [TestCase("es5", "cjs")]
  [TestCase("es2015", "esm")]
  [TestCase("es2022", "esm")]
  public void InJavaScript_ADestructuredLambda_Parses(string level, string module) {
    var profile = JavaScriptProfile.Parse(level, module, null, false);
    var text = LegalizedJavaScript.Emit(Import(Cells), profile).Single().Content;
    Assert.That(GeneratedJavaScript.Problems(text, profile), Is.Empty, text);
  }

  // The issue's cases 1, 5, 8 and 15 as kotlinc printed them, on node.
  [Test, Category("EndToEnd")]
  public void OnNode_ChunkedAndTheDestructuring_GiveKotlinsValues() {
    var source = Cells.Replace("fun f(a: Int)", "fun g(a: Int)") + "\n" + Refused.Replace("fun f(", "fun h(")
      + "\nfun d(a: Int): Int {\n  val (x, y) = listOf(a, a * 10, 7)\n  return x + y\n}"
      + "\nfun f(): String = listOf(1, 2, 3, 4, 5, 6).chunked(2).toString() + \" \" + h(0) + \" \" + h(-1) + \" \" + d(3) + \" \" + g(9)";
    var directory = Directory.CreateTempSubdirectory("polypiler-chunked-").FullName;
    try {
      var module = Path.Combine(directory, "snippet.mjs");
      File.WriteAllText(module, LegalizedJavaScript.Emit(Import(source), JavaScriptProfile.Default).Single().Content);
      var runner = Path.Combine(directory, "run.mjs");
      File.WriteAllText(runner, $"const m = await import({JsonSerializer.Serialize(new Uri(module).AbsoluteUri)});\nconsole.log(m.f());\n");
      using var node = Process.Start(new ProcessStartInfo("node", [runner]) { RedirectStandardOutput = true, RedirectStandardError = true })!;
      var error = node.StandardError.ReadToEndAsync();
      var output = node.StandardOutput.ReadToEnd();
      node.WaitForExit();
      Assert.That(output.TrimEnd(), Is.EqualTo("[[1, 2], [3, 4], [5, 6]] iae size 0 must be greater than zero. iae size -1 must be greater than zero. 33 259"), error.Result);
    } finally {
      Directory.Delete(directory, true);
    }
  }

}
