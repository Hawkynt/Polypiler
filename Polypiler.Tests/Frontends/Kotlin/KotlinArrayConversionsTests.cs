using System;
using System.Linq;
using NUnit.Framework;
using Polypiler.Core.Frontends.Kotlin;
using Polypiler.Prototype.Testing;

namespace Polypiler.Tests.Frontends.Kotlin;

/// <summary>
/// The <c>toXArray()</c> of a list or a set and <c>+</c> of a primitive array (#3424): a new array of the
/// collection's elements in its order, and a new array of the left's elements and then the right's - an
/// array of its type, a list or a set of its elements, or one element. The outcomes are those of
/// <c>kotlinc</c> 2.4.21.
/// </summary>
[TestFixture]
public sealed class KotlinArrayConversionsTests {

  private static string Run(string source) {
    var result = KotlinFrontend.Import("Snippet.kt", source);
    var module = result.Module ?? throw new InvalidOperationException(string.Join(Environment.NewLine, result.Diagnostics));
    return PrototypeFixture.InterpretedOutcome(module, new PrototypeCall("f", [0]));
  }

  // floats keep their bits, -0.0 and NaN included.
  [TestCase("fun f(a: Int): String = listOf(1.5f, -0.0f, Float.NaN).toFloatArray().joinToString(\",\") { \"${it.toRawBits()}\" }", "1069547520,-2147483648,2143289344")]
  // each element type.
  [TestCase("fun f(a: Int): String = \"${listOf(1, 2).toIntArray().joinToString(\",\")} ${listOf(3L).toLongArray().joinToString(\",\")} ${listOf(0.5).toDoubleArray().joinToString(\",\") { \"${(it * 10).toInt()}\" }} ${listOf<Byte>(1, -1).toByteArray().joinToString(\",\")} ${listOf<Short>(7).toShortArray().joinToString(\",\")} ${listOf(true, false).toBooleanArray().joinToString(\",\")}\"", "1,2 3 5 1,-1 7 true,false")]
  // an empty list, a copy the list does not change, a set.
  [TestCase("fun f(a: Int): String { val m = mutableListOf(1f); val c = m.toFloatArray(); m[0] = 9f; return \"${emptyList<Float>().toFloatArray().size} ${c[0].toInt()} ${setOf(1, 2, 1).toIntArray().joinToString(\",\")}\" }", "0 1 1,2")]
  // arrays of floats, an element, two empty arrays.
  [TestCase("fun f(a: Int): String = \"${(floatArrayOf(1f, 2f) + floatArrayOf(3f)).joinToString(\",\") { \"${it.toInt()}\" }} ${(floatArrayOf(1f) + 4f).joinToString(\",\") { \"${it.toInt()}\" }} ${(intArrayOf() + intArrayOf()).size}\"", "1,2,3 1,4 0")]
  // self-concatenation copies, a list and a set on the right, truth values.
  [TestCase("fun f(a: Int): String { val src = intArrayOf(1); val w = src + src; src[0] = 7; return \"${w.joinToString(\",\")} ${(intArrayOf(1) + listOf(2, 3)).joinToString(\",\")} ${(longArrayOf(5) + setOf(6L)).joinToString(\",\")} ${(booleanArrayOf(true) + false).joinToString(\",\")}\" }", "1,1 1,2,3 5,6 true,false")]
  // a var array grown by += of an element and an array.
  [TestCase("fun f(a: Int): String { var a = intArrayOf(1); a += 2; a += intArrayOf(3, 4); return a.joinToString(\",\") }", "1,2,3,4")]
  // bytes: an array, an element, an empty array, two empty ones, the operands unchanged, a list (MediaDroyd's OggChapters, Teletext, MediaControls).
  [TestCase("fun f(a: Int): String { val a = byteArrayOf(1, 2); val b = byteArrayOf(3); val c = a + b; c[0] = 7; return \"${(a + b).toList()} ${(a + 9.toByte()).toList()} ${(a + byteArrayOf()).toList()} ${(byteArrayOf() + byteArrayOf()).size} ${a.toList()} ${(a + listOf<Byte>(4, 5)).toList()}\" }", "[1, 2, 3] [1, 2, 9] [1, 2] 0 [1, 2] [1, 2, 4, 5]")]
  // characters.
  [TestCase("fun f(a: Int): String = String(charArrayOf('a', 'b') + charArrayOf('c') + 'd')", "abcd")]
  // shorts and doubles.
  [TestCase("fun f(a: Int): String = \"${(shortArrayOf(1) + 2.toShort()).toList()} ${(doubleArrayOf(0.5) + doubleArrayOf(1.5)).toList().map { (it * 2).toInt() }}\"", "[1, 2] [1, 3]")]
  // two arrays of truth values, which are copied one by one.
  [TestCase("fun f(a: Int): String = (booleanArrayOf(true) + booleanArrayOf(false, true)).joinToString(\",\")", "true,false,true")]
  public void TheArrays_AreNew(string source, string expected)
    => Assert.That(Run(source), Is.EqualTo(expected));

  // Elements of another type on either side, which kotlinc rejects or makes another collection of.
  [TestCase("fun f(a: Int): Int = listOf(\"a\").toIntArray().size", "whose elements are no i32")]
  [TestCase("fun f(a: Int): Int = (intArrayOf(1) + longArrayOf(2)).size", "whose elements are of another type")]
  [TestCase("fun f(a: Int): Int = (intArrayOf(1) + listOf(2L)).size", "whose elements are of another type")]
  public void ElementsOfAnotherType_AreRefused(string source, string message) {
    var result = KotlinFrontend.Import("Snippet.kt", source);
    Assert.Multiple(() => {
      Assert.That(result.Module, Is.Null);
      Assert.That(result.Diagnostics.Select(diagnostic => diagnostic.Message), Has.Some.Contains(message), string.Join(Environment.NewLine, result.Diagnostics));
    });
  }

}
