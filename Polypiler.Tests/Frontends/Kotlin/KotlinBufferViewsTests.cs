using System;
using System.Collections.Generic;
using System.Linq;
using NUnit.Framework;
using Polypiler.Core.Frontends.Kotlin;
using Polypiler.Core.IR;

namespace Polypiler.Tests.Frontends.Kotlin;

/// <summary>
/// The typed views of a <c>java.nio.ByteBuffer</c> and <c>duplicate()</c> in the Kotlin frontend (#4382): what a
/// snippet computes in the interpreter, with what <c>kotlinc</c> 2.4.21 and its JDK printed for the same snippet,
/// and what is refused.
/// </summary>
[TestFixture]
public sealed class KotlinBufferViewsTests {

  private const string Imports = "import java.nio.ByteBuffer\nimport java.nio.ByteOrder\nimport java.nio.ShortBuffer\nimport java.nio.IntBuffer\nimport java.nio.LongBuffer\nimport java.nio.FloatBuffer\nimport java.nio.DoubleBuffer\n";

  private static IrModule Import(string source) {
    var result = KotlinFrontend.Import("Snippet.kt", Imports + source);
    return result.Module ?? throw new InvalidOperationException(string.Join(Environment.NewLine, result.Diagnostics));
  }

  private static string Diagnostics(string source) => string.Join("\n", KotlinFrontend.Import("Snippet.kt", Imports + source).Diagnostics.Select(diagnostic => diagnostic.ToString()));

  private static object? Run(string source) => IrInterpreter.InstantiateHosted(Import(source), new FixedHost([], new Dictionary<string, string>())).Call("f", []);

  // Each case's expected text is what kotlinc's build of the same function printed.
  [TestCase("Shorts little", "fun f(): String {\n  val samples = shortArrayOf(1, -2, 0x1234, 9)\n  val bytes = ByteBuffer.allocate(samples.size * 2).order(ByteOrder.LITTLE_ENDIAN)\n  bytes.asShortBuffer().put(samples)\n  val back = ShortArray(4)\n  bytes.asShortBuffer().get(back)\n  return bytes.array().joinToString(\",\") + \" \" + back.joinToString(\",\") + \" \" + bytes.position()\n}", "1,0,-2,-1,52,18,9,0 1,-2,4660,9 0")]
  [TestCase("Shorts big chained", "fun f(): String {\n  val big = ByteBuffer.allocate(8)\n  big.asShortBuffer().put(0x0102).put(0x0304.toShort())\n  return big.array().joinToString(\",\")\n}", "1,2,3,4,0,0,0,0")]
  [TestCase("From the position", "fun f(): String {\n  val b = ByteBuffer.allocate(8)\n  b.position(2)\n  val t = b.asShortBuffer()\n  b.position(0)\n  t.put(0, 5)\n  return \"${t.capacity()} ${t.limit()} ${t.position()} ${t.remaining()} ${t.get(0)} ${t.get()} ${t.position()} \" + b.array().joinToString(\",\")\n}", "3 3 0 3 5 5 1 0,0,0,5,0,0,0,0")]
  [TestCase("Odd remainder", "fun f(): String {\n  val b = ByteBuffer.allocate(11)\n  b.position(1)\n  return \"${b.asIntBuffer().capacity()} ${b.asLongBuffer().capacity()} ${b.asShortBuffer().capacity()} ${b.asDoubleBuffer().capacity()}\"\n}", "2 1 5 1")]
  [TestCase("Limit of the buffer", "fun f(): String {\n  val b = ByteBuffer.allocate(16)\n  b.limit(10)\n  return \"${b.asIntBuffer().capacity()} ${b.asFloatBuffer().limit()}\"\n}", "2 2")]
  [TestCase("Order kept", "fun f(): String {\n  val b = ByteBuffer.allocate(4).order(ByteOrder.LITTLE_ENDIAN)\n  val v = b.asIntBuffer()\n  b.order(ByteOrder.BIG_ENDIAN)\n  v.put(0x01020304)\n  return \"${v.order()} ${b.asIntBuffer().order()} \" + b.array().joinToString(\",\")\n}", "LITTLE_ENDIAN BIG_ENDIAN 4,3,2,1")]
  [TestCase("Shared", "fun f(): String {\n  val b = ByteBuffer.allocate(4)\n  b.asIntBuffer().put(0, -1)\n  val v = b.asShortBuffer()\n  b.put(1, 7)\n  return \"${b.get(3)} ${v.get(0)}\"\n}", "-1 -249")]
  [TestCase("Longs", "fun f(): String {\n  val b = ByteBuffer.allocate(16).order(ByteOrder.LITTLE_ENDIAN)\n  val v = b.asLongBuffer()\n  v.put(-2L).put(Long.MAX_VALUE)\n  v.flip()\n  return \"${v.get()} ${v.get()} ${v.hasRemaining()} \" + b.array().joinToString(\",\")\n}", "-2 9223372036854775807 false -2,-1,-1,-1,-1,-1,-1,-1,-1,-1,-1,-1,-1,-1,-1,127")]
  [TestCase("Floats", "fun f(): String {\n  val floats: FloatBuffer = ByteBuffer.allocateDirect(3 * 4).order(ByteOrder.nativeOrder()).asFloatBuffer()\n  floats.put(1.5f).put(floatArrayOf(-2f, 9f))\n  floats.flip()\n  val fs = FloatArray(3)\n  floats.get(fs)\n  floats.clear()\n  return fs.joinToString(\",\") + \" ${floats.remaining()} ${floats.position()} ${floats.limit()}\"\n}", "1.5,-2.0,9.0 3 0 3")]
  [TestCase("Doubles", "fun f(): String {\n  val b = ByteBuffer.allocate(16)\n  val d: DoubleBuffer = b.asDoubleBuffer()\n  d.put(1, 0.1)\n  d.put(0, -2.5)\n  return \"${d.get(1) == 0.1} ${d.get(0)} ${b.getDouble(8) == 0.1} ${b.get(0)}\"\n}", "true -2.5 true -64")]
  [TestCase("Bulk range", "fun f(): String {\n  val view: ShortBuffer = ByteBuffer.wrap(ByteArray(6)).order(ByteOrder.LITTLE_ENDIAN).asShortBuffer()\n  view.put(1, 7)\n  val part = ShortArray(5)\n  view.get(part, 1, 3)\n  view.rewind()\n  view.put(shortArrayOf(4, 5, 6), 1, 2)\n  return part.joinToString(\",\") + \" ${view.position()} ${view.get(0)} ${view.get(1)}\"\n}", "0,0,7,0,0 2 5 6")]
  [TestCase("Position and limit", "fun f(): String {\n  val v = ByteBuffer.allocate(16).asIntBuffer()\n  v.position(3)\n  v.limit(2)\n  val a = \"${v.position()} ${v.limit()}\"\n  v.limit(4).position(1)\n  return a + \" ${v.position()} ${v.limit()} ${v.remaining()}\"\n}", "2 2 1 4 3")]
  [TestCase("Underflow", "fun f(): String {\n  val v = ByteBuffer.allocate(8).asIntBuffer()\n  v.get()\n  v.get()\n  return try { \"\" + v.get() } catch (e: IndexOutOfBoundsException) { \"ioobe\" } catch (e: RuntimeException) { \"rt ${v.position()}\" }\n}", "rt 2")]
  [TestCase("Underflow bulk", "fun f(): String {\n  val v = ByteBuffer.allocate(12).asFloatBuffer()\n  return try { v.get(FloatArray(4)).position().toString() } catch (e: IndexOutOfBoundsException) { \"ioobe\" } catch (e: RuntimeException) { \"rt ${v.position()}\" }\n}", "rt 0")]
  [TestCase("Overflow", "fun f(): String {\n  val v = ByteBuffer.allocate(4).asShortBuffer()\n  return try { v.put(1).put(2).put(3).position().toString() } catch (e: IndexOutOfBoundsException) { \"ioobe\" } catch (e: RuntimeException) { \"rt ${v.position()}\" }\n}", "rt 2")]
  [TestCase("Overflow bulk", "fun f(): String {\n  val v = ByteBuffer.allocate(8).asLongBuffer()\n  return try { v.put(longArrayOf(1L, 2L)).position().toString() } catch (e: IndexOutOfBoundsException) { \"ioobe\" } catch (e: RuntimeException) { \"rt ${v.position()}\" }\n}", "rt 0")]
  [TestCase("Index past limit", "fun f(): String {\n  val v = ByteBuffer.allocate(8).asShortBuffer()\n  v.limit(2)\n  return try { \"\" + v.get(2) } catch (e: IndexOutOfBoundsException) { \"ioobe\" }\n}", "ioobe")]
  [TestCase("Index below zero", "fun f(): String {\n  val v = ByteBuffer.allocate(8).asShortBuffer()\n  return try { v.put(-1, 3).position().toString() } catch (e: IndexOutOfBoundsException) { \"ioobe\" }\n}", "ioobe")]
  [TestCase("Index last", "fun f(): String {\n  val v = ByteBuffer.allocate(8).asShortBuffer()\n  v.put(3, 3)\n  return \"${v.get(3)}\"\n}", "3")]
  [TestCase("Bulk bad range", "fun f(): String {\n  val v = ByteBuffer.allocate(8).asIntBuffer()\n  return try { v.get(IntArray(2), 1, 2).position().toString() } catch (e: IndexOutOfBoundsException) { \"ioobe ${v.position()}\" }\n}", "ioobe 0")]
  [TestCase("Position past limit", "fun f(): String {\n  val v = ByteBuffer.allocate(8).asIntBuffer()\n  v.limit(1)\n  return try { v.position(2).position().toString() } catch (e: IllegalArgumentException) { \"iae \" + e.message }\n}", "iae newPosition > limit: (2 > 1)")]
  [TestCase("Position below zero", "fun f(): String {\n  return try { ByteBuffer.allocate(8).asIntBuffer().position(-1).position().toString() } catch (e: IllegalArgumentException) { \"iae \" + e.message }\n}", "iae newPosition < 0: (-1 < 0)")]
  [TestCase("Limit past capacity", "fun f(): String {\n  return try { ByteBuffer.allocate(8).asIntBuffer().limit(3).position().toString() } catch (e: IllegalArgumentException) { \"iae \" + e.message }\n}", "iae newLimit > capacity: (3 > 2)")]
  [TestCase("Limit below zero", "fun f(): String {\n  return try { ByteBuffer.allocate(8).asIntBuffer().limit(-1).position().toString() } catch (e: IllegalArgumentException) { \"iae \" + e.message }\n}", "iae newLimit < 0: (-1 < 0)")]
  [TestCase("Empty view", "fun f(): String {\n  val b = ByteBuffer.allocate(3)\n  val v = b.asIntBuffer()\n  return \"${v.capacity()} ${v.hasRemaining()}\"\n}", "0 false")]
  [TestCase("Duplicate", "fun f(): String {\n  val b = ByteBuffer.allocate(8).order(ByteOrder.LITTLE_ENDIAN)\n  b.position(2).limit(6)\n  val d = b.duplicate()\n  d.put(9)\n  d.putShort(0x0102)\n  return \"${d.order()} ${d.position()} ${d.limit()} ${d.capacity()} ${b.position()} \" + b.array().joinToString(\",\")\n}", "BIG_ENDIAN 5 6 8 2 0,0,9,1,2,0,0,0")]
  [TestCase("Duplicate direct", "fun f(): String {\n  val b = ByteBuffer.allocateDirect(4)\n  return \"${b.duplicate().isDirect} ${ByteBuffer.allocate(4).duplicate().isDirect}\"\n}", "true false")]
  public void AView_DoesWhatTheJdkDoes(string name, string source, string expected)
    => Assert.That(Run(source), Is.EqualTo(expected), name);

  // Buffer.equals: as many values remain, and they are equal from the position of each on; 0.0 equals -0.0 and NaN equals NaN.
  [TestCase("Same values, other order", "fun s(b: ByteBuffer, vararg n: Int): IntBuffer {\n  val v = b.asIntBuffer()\n  for (x in n) v.put(x)\n  v.flip()\n  return v\n}\nfun f(): String {\n  val a = s(ByteBuffer.allocate(16), 1, 2)\n  val b = s(ByteBuffer.allocate(8).order(ByteOrder.LITTLE_ENDIAN), 1, 2)\n  return \"${a == b} ${a != b}\"\n}", "true false")]
  [TestCase("Other remaining", "fun s(b: ByteBuffer, vararg n: Int): IntBuffer {\n  val v = b.asIntBuffer()\n  for (x in n) v.put(x)\n  v.flip()\n  return v\n}\nfun f(): String {\n  val a = s(ByteBuffer.allocate(16), 1, 2)\n  val b = s(ByteBuffer.allocate(16), 1, 2, 3)\n  return \"${a == b} ${b == a}\"\n}", "false false")]
  [TestCase("From the position", "fun s(b: ByteBuffer, vararg n: Int): IntBuffer {\n  val v = b.asIntBuffer()\n  for (x in n) v.put(x)\n  v.flip()\n  return v\n}\nfun f(): String {\n  val a = s(ByteBuffer.allocate(16), 1, 2)\n  val b = s(ByteBuffer.allocate(16), 3, 1, 2)\n  val before = a == b\n  b.get()\n  return \"$before ${a == b}\"\n}", "false true")]
  [TestCase("Last value differs", "fun s(b: ByteBuffer, vararg n: Int): IntBuffer {\n  val v = b.asIntBuffer()\n  for (x in n) v.put(x)\n  v.flip()\n  return v\n}\nfun f(): String = \"${s(ByteBuffer.allocate(8), 1, 2) == s(ByteBuffer.allocate(8), 1, 3)}\"", "false")]
  [TestCase("Nothing remains", "fun s(b: ByteBuffer, vararg n: Int): IntBuffer {\n  val v = b.asIntBuffer()\n  for (x in n) v.put(x)\n  v.flip()\n  return v\n}\nfun f(): String {\n  val a = s(ByteBuffer.allocate(4), 1)\n  a.get()\n  return \"${a == ByteBuffer.allocate(0).asIntBuffer()}\"\n}", "true")]
  [TestCase("Floats", "fun f(): String {\n  val v = ByteBuffer.allocate(4).asFloatBuffer()\n  val w = ByteBuffer.allocate(4).asFloatBuffer()\n  var s = \"\"\n  for (x in listOf(0f, -0f, 1f, Float.NaN)) for (y in listOf(0f, -0f, 1f, Float.NaN)) {\n    v.put(0, x)\n    w.put(0, y)\n    s += if (v == w) \"1\" else \"0\"\n  }\n  return s\n}", "1100110000100001")]
  [TestCase("Doubles", "fun f(): String {\n  val v = ByteBuffer.allocate(8).asDoubleBuffer()\n  val w = ByteBuffer.allocate(8).asDoubleBuffer()\n  var s = \"\"\n  for (x in listOf(0.0, -0.0, 1.0, Double.NaN)) for (y in listOf(0.0, -0.0, 1.0, Double.NaN)) {\n    v.put(0, x)\n    w.put(0, y)\n    s += if (v == w) \"1\" else \"0\"\n  }\n  return s\n}", "1100110000100001")]
  [TestCase("Shorts and longs", "fun f(): String {\n  val v = ByteBuffer.allocate(8)\n  val w = ByteBuffer.allocate(8)\n  v.asShortBuffer().put(-1)\n  val before = \"${v.asShortBuffer() == w.asShortBuffer()} ${v.asLongBuffer() == w.asLongBuffer()}\"\n  w.asShortBuffer().put(-1)\n  return before + \" ${v.asShortBuffer() == w.asShortBuffer()} ${v.asLongBuffer() == w.asLongBuffer()}\"\n}", "false false true true")]
  [TestCase("Bytes", "fun f(): String {\n  val v = ByteBuffer.wrap(byteArrayOf(1, 2, 3))\n  val w = ByteBuffer.wrap(byteArrayOf(9, 1, 2, 3), 1, 3)\n  val before = \"${v == w} ${v == v.duplicate()} ${v === v.duplicate()}\"\n  v.get()\n  return before + \" ${v == w} ${v != w}\"\n}", "true true false false true")]
  [TestCase("Nullable", "fun n(b: Boolean): IntBuffer? = if (b) null else ByteBuffer.allocate(8).asIntBuffer()\nfun f(): String = \"${n(false) == n(false)} ${n(false) == n(true)} ${n(true) == n(true)}\"", "true false true")]
  [TestCase("In a data class", "data class P(val v: IntBuffer)\ndata class Q(val b: ByteBuffer)\nfun f(): String {\n  val v = ByteBuffer.allocate(8).asIntBuffer()\n  val before = P(v) == P(ByteBuffer.allocate(8).asIntBuffer())\n  v.put(0, 1)\n  return \"$before ${P(v) == P(ByteBuffer.allocate(8).asIntBuffer())} ${Q(ByteBuffer.allocate(8)) == Q(ByteBuffer.allocate(8))}\"\n}", "true false true")]
  [TestCase("In a pair and a list", "fun f(): String {\n  val v = ByteBuffer.allocate(8).asIntBuffer()\n  val w = ByteBuffer.allocate(8).asIntBuffer()\n  return \"${(1 to v) == (1 to w)} ${listOf(v) == listOf(w)} ${listOf(v).indexOf(w)} ${listOf(v).contains(w)}\"\n}", "true true 0 true")]
  public void TheEqualityOfTwoBuffers_IsThatOfWhatRemains(string name, string source, string expected)
    => Assert.That(Run(source), Is.EqualTo(expected), name);

  // A value whose type only the parameter tells: the literals of a conditional.
  [TestCase("Shorts", "fun f(): String {\n  val b = ByteBuffer.allocate(8)\n  val c = b.capacity() > 3\n  b.asShortBuffer().put(if (c) 1 else 2).put(if (c) 2 else 1, if (c) 5 else 6)\n  return b.array().joinToString(\",\")\n}", "0,1,0,0,0,5,0,0")]
  [TestCase("Longs", "fun f(): String {\n  val v = ByteBuffer.allocate(16).asLongBuffer()\n  val c = v.capacity() > 1\n  v.put(if (c) 1 else 2).put(5)\n  return \"${v.get(0)} ${v.get(if (c) 1 else 0)}\"\n}", "1 5")]
  [TestCase("Bytes", "fun f(): String {\n  val b = ByteBuffer.allocate(4)\n  val c = b.capacity() > 3\n  b.put(if (c) 1 else 2).put(if (c) 3 else 2, if (c) 4 else 2)\n  return b.array().joinToString(\",\")\n}", "1,0,0,4")]
  [TestCase("Arrays", "fun f(): String {\n  val v = ByteBuffer.allocate(16).asIntBuffer()\n  val c = v.capacity() > 3\n  v.put(if (c) intArrayOf(1, 2) else intArrayOf(3))\n  return \"${v.position()} ${v.get(1)}\"\n}", "2 2")]
  public void AnIntegerOfAConditional_TakesTheTypeOfThePut(string name, string source, string expected)
    => Assert.That(Run(source), Is.EqualTo(expected), name);

  // The JDK names the class of a view after its order; a view is no key; a member the views have no translation of.
  [TestCase("fun f(): String = \"\" + ByteBuffer.allocate(4).asFloatBuffer()", "the text of a view of a ByteBuffer is outside the imported subset")]
  [TestCase("fun f(): Int = ByteBuffer.allocate(4).asIntBuffer().hashCode()", "the member 'hashCode' of java.nio.IntBuffer is outside the imported subset")]
  [TestCase("fun f(): String = \"\" + ByteBuffer.allocate(4).asIntBuffer().mark()", "the member 'mark' of java.nio.IntBuffer is outside the imported subset")]
  [TestCase("fun f(): String = \"\" + ByteBuffer.allocate(4).asIntBuffer().isDirect", "the member 'isDirect' of java.nio.IntBuffer is outside the imported subset")]
  [TestCase("fun f(): String = \"\" + ByteBuffer.allocate(4).asIntBuffer().get(IntArray(2), 0)", "the member 'get' of java.nio.IntBuffer is outside the imported subset")]
  [TestCase("fun f(): String = \"\" + ByteBuffer.allocate(4).asIntBuffer().put()", "the member 'put' of java.nio.IntBuffer is outside the imported subset")]
  [TestCase("fun f(): String = \"\" + ByteBuffer.allocate(4).asIntBuffer().get(0, 1, 2)", "the member 'get' of java.nio.IntBuffer is outside the imported subset")]
  [TestCase("fun f(): String = \"\" + setOf(ByteBuffer.allocate(4).asShortBuffer())", "a Set<ShortBuffer> of keys of the type ShortBuffer, which Kotlin compares by equals and hashCode")]
  public void WhatTheSubsetDoesNotHave_IsRefused(string source, string message)
    => Assert.That(Diagnostics(source), Does.Contain(message));

  [Test]
  public void TheQualifiedNames_NeedNoImport() {
    var module = KotlinFrontend.Import("Snippet.kt", "fun f(): String {\n  val v: java.nio.ShortBuffer = java.nio.ByteBuffer.allocate(4).asShortBuffer()\n  v.put(258)\n  return \"${v.position()} ${v.get(0)}\"\n}").Module!;
    Assert.That(IrInterpreter.InstantiateHosted(module, new FixedHost([], new Dictionary<string, string>())).Call("f", []), Is.EqualTo("1 258"));
  }

  [Test]
  public void WithoutTheImport_ShortBufferIsNoType()
    => Assert.That(KotlinFrontend.Import("Snippet.kt", "import java.nio.ByteBuffer\nfun f(b: ShortBuffer): Int = b.capacity()").Diagnostics.Single().Message, Is.EqualTo("the type 'ShortBuffer' is outside the imported subset"));

}
