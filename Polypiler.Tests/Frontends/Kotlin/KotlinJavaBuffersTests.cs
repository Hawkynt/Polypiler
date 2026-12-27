using System;
using System.Collections.Generic;
using System.Linq;
using NUnit.Framework;
using Polypiler.Core.Frontends.Kotlin;
using Polypiler.Core.IR;

namespace Polypiler.Tests.Frontends.Kotlin;

/// <summary>
/// <c>java.nio.ByteBuffer</c> and <c>ByteOrder</c> in the Kotlin frontend (#2726): what a snippet computes
/// in the interpreter, with what <c>kotlinc</c> 2.4.21 and its JDK printed for the same snippet, and what is
/// refused.
/// </summary>
[TestFixture]
public sealed class KotlinJavaBuffersTests {

  private const string Imports = "import java.nio.ByteBuffer\nimport java.nio.ByteOrder\n";

  private static IrModule Import(string source) {
    var result = KotlinFrontend.Import("Snippet.kt", Imports + source);
    return result.Module ?? throw new InvalidOperationException(string.Join(Environment.NewLine, result.Diagnostics));
  }

  private static string Diagnostics(string source) => string.Join("\n", KotlinFrontend.Import("Snippet.kt", Imports + source).Diagnostics.Select(diagnostic => diagnostic.ToString()));

  private static object? Run(string source) => IrInterpreter.InstantiateHosted(Import(source), new FixedHost([], new Dictionary<string, string>())).Call("f", []);

  // Each case's expected text is what kotlinc's build of the same function printed.
  [TestCase("Getters as properties", "fun f(): String {\n  val b = ByteBuffer.allocate(26)\n  b.putShort(-2).putInt(7).putLong(-9L).putFloat(0.5f).putDouble(2.0)\n  b.flip()\n  return \"${b.short} ${b.int} ${b.long} ${b.float == 0.5f} ${b.double == 2.0} ${b.remaining()}\"\n}", "-2 7 -9 true true 0")]
  [TestCase("Int big", "fun f(): String {\n  val b = ByteBuffer.allocate(4)\n  b.putInt(0x01020304)\n  return b.array().joinToString(\",\")\n}", "1,2,3,4")]
  [TestCase("Int little", "fun f(): String {\n  return ByteBuffer.allocate(4).order(ByteOrder.LITTLE_ENDIAN).putInt(0x01020304).array().joinToString(\",\")\n}", "4,3,2,1")]
  [TestCase("Short both", "fun f(): String {\n  val b = ByteBuffer.allocate(4)\n  b.putShort(0x0102.toShort())\n  b.order(ByteOrder.LITTLE_ENDIAN)\n  b.putShort(-2)\n  return b.array().joinToString(\",\")\n}", "1,2,-2,-1")]
  [TestCase("Long", "fun f(): String {\n  return ByteBuffer.allocate(8).putLong(0x0102030405060708L).array().joinToString(\",\")\n}", "1,2,3,4,5,6,7,8")]
  [TestCase("Long little negative", "fun f(): String {\n  return ByteBuffer.allocate(8).order(ByteOrder.LITTLE_ENDIAN).putLong(-2L).array().joinToString(\",\")\n}", "-2,-1,-1,-1,-1,-1,-1,-1")]
  [TestCase("Float and Double", "fun f(): String {\n  val b = ByteBuffer.allocate(12).order(ByteOrder.LITTLE_ENDIAN)\n  b.putFloat(1.5f).putDouble(-2.25)\n  return b.array().joinToString(\",\")\n}", "0,0,-64,63,0,0,0,0,0,0,2,-64")]
  [TestCase("Round trip", "fun f(): String {\n  val b = ByteBuffer.allocate(27)\n  b.put(-1).putShort(-300).putInt(-70000).putLong(Long.MIN_VALUE).putFloat(-0.5f).putDouble(1e300)\n  b.flip()\n  return \"${b.get()} ${b.getShort()} ${b.getInt()} ${b.getLong()} ${b.getFloat().toRawBits()} ${b.getDouble() == 1e300} ${b.remaining()}\"\n}", "-1 -300 -70000 -9223372036854775808 -1090519040 true 0")]
  [TestCase("Round trip little", "fun f(): String {\n  val b = ByteBuffer.allocate(27).order(ByteOrder.LITTLE_ENDIAN)\n  b.put(127).putShort(Short.MAX_VALUE).putInt(Int.MIN_VALUE).putLong(-1L).putFloat(Float.MAX_VALUE).putDouble(-0.0)\n  b.rewind()\n  return \"${b.get()} ${b.getShort()} ${b.getInt()} ${b.getLong()} ${b.getFloat() == Float.MAX_VALUE} ${b.getDouble().toRawBits()} ${b.position()}\"\n}", "127 32767 -2147483648 -1 true -9223372036854775808 27")]
  [TestCase("Absolute", "fun f(): String {\n  val b = ByteBuffer.allocate(8)\n  b.putInt(4, 7).put(1, 9)\n  return \"${b.position()} ${b.getInt(4)} ${b.get(1)} ${b.getShort(0)} \" + b.array().joinToString(\",\")\n}", "0 7 9 9 0,9,0,0,0,0,0,7")]
  [TestCase("Absolute little", "fun f(): String {\n  val b = ByteBuffer.allocate(8).order(ByteOrder.LITTLE_ENDIAN)\n  b.putShort(6, 0x0102.toShort()).putFloat(0, 2f).putLong(0, 5L)\n  return \"${b.getLong(0)} ${b.getShort(6)}\"\n}", "5 0")]
  [TestCase("Absolute double", "fun f(): String {\n  val b = ByteBuffer.allocate(8)\n  b.putDouble(0, 0.1)\n  return \"${b.getDouble(0).toRawBits()} ${b.getFloat(0).toRawBits()} ${b.getFloat(4).toRawBits()} ${b.getDouble(0) == 0.1}\"\n}", "4591870180066957722 1069128089 -1717986918 true")]
  [TestCase("Wrap shares", "fun f(): String {\n  val a = byteArrayOf(1, 2, 3, 4)\n  val b = ByteBuffer.wrap(a)\n  b.put(2, 9)\n  a[0] = 7\n  return \"${b.get()} ${a[2]} ${b.array()[2] == a[2]} ${b.capacity()} ${b.limit()}\"\n}", "7 9 true 4 4")]
  [TestCase("Wrap range", "fun f(): String {\n  val b = ByteBuffer.wrap(ByteArray(6), 2, 3)\n  return \"${b.position()} ${b.limit()} ${b.capacity()} ${b.remaining()}\"\n}", "2 5 6 3")]
  [TestCase("Wrap empty range", "fun f(): String {\n  val b = ByteBuffer.wrap(ByteArray(4), 4, 0)\n  return \"${b.position()} ${b.limit()} ${b.hasRemaining()}\"\n}", "4 4 false")]
  [TestCase("Flip", "fun f(): String {\n  val b = ByteBuffer.allocate(8)\n  b.putShort(1)\n  b.flip()\n  return \"${b.position()} ${b.limit()} ${b.remaining()} ${b.hasRemaining()}\"\n}", "0 2 2 true")]
  [TestCase("Clear", "fun f(): String {\n  val b = ByteBuffer.allocate(8)\n  b.position(3).limit(5)\n  b.clear()\n  return \"${b.position()} ${b.limit()}\"\n}", "0 8")]
  [TestCase("Limit below position", "fun f(): String {\n  val b = ByteBuffer.allocate(8)\n  b.position(5)\n  b.limit(2)\n  return \"${b.position()} ${b.limit()}\"\n}", "2 2")]
  [TestCase("Limit above position", "fun f(): String {\n  val b = ByteBuffer.allocate(8)\n  b.position(2)\n  b.limit(6)\n  return \"${b.position()} ${b.limit()}\"\n}", "2 6")]
  [TestCase("Position at limit", "fun f(): String {\n  val b = ByteBuffer.allocate(4)\n  b.position(4)\n  return \"${b.position()} ${b.hasRemaining()}\"\n}", "4 false")]
  [TestCase("Order", "fun f(): String {\n  val b = ByteBuffer.allocate(1)\n  val before = b.order()\n  b.order(ByteOrder.nativeOrder())\n  return \"$before ${b.order()} ${b.order() == ByteOrder.LITTLE_ENDIAN} ${before != ByteOrder.BIG_ENDIAN}\"\n}", "BIG_ENDIAN LITTLE_ENDIAN true false")]
  [TestCase("Order text", "fun f(): String {\n  return ByteOrder.LITTLE_ENDIAN.toString() + \" \" + ByteOrder.BIG_ENDIAN\n}", "LITTLE_ENDIAN BIG_ENDIAN")]
  [TestCase("Text", "fun f(): String {\n  val b = ByteBuffer.allocate(8)\n  b.putInt(1)\n  return b.toString() + \" \" + ByteBuffer.allocateDirect(2) + \" $b\"\n}", "java.nio.HeapByteBuffer[pos=4 lim=8 cap=8] java.nio.DirectByteBuffer[pos=0 lim=2 cap=2] java.nio.HeapByteBuffer[pos=4 lim=8 cap=8]")]
  [TestCase("Direct", "fun f(): String {\n  return \"${ByteBuffer.allocate(1).isDirect} ${ByteBuffer.allocateDirect(1).isDirect} ${ByteBuffer.wrap(ByteArray(1)).hasArray()} ${ByteBuffer.allocate(3).arrayOffset()}\"\n}", "false true true 0")]
  [TestCase("Capacity zero", "fun f(): String {\n  val b = ByteBuffer.allocate(0)\n  return \"${b.capacity()} ${b.remaining()} ${b.array().size}\"\n}", "0 0 0")]
  [TestCase("Bulk get", "fun f(): String {\n  val b = ByteBuffer.wrap(byteArrayOf(1, 2, 3, 4))\n  val d = ByteArray(3)\n  b.get(d, 1, 2)\n  val e = ByteArray(2)\n  b.get(e)\n  return d.joinToString(\",\") + \" \" + e.joinToString(\",\") + \" \" + b.position()\n}", "0,1,2 3,4 4")]
  [TestCase("Bulk put", "fun f(): String {\n  val b = ByteBuffer.allocate(5)\n  b.put(byteArrayOf(1, 2, 3), 1, 2).put(byteArrayOf(9))\n  return b.array().joinToString(\",\") + \" \" + b.position()\n}", "2,3,9,0,0 3")]
  [TestCase("Bulk exact", "fun f(): String {\n  val b = ByteBuffer.allocate(2)\n  b.put(byteArrayOf(5, 6))\n  return \"${b.remaining()} \" + b.array().joinToString(\",\")\n}", "0 5,6")]
  [TestCase("Bulk empty", "fun f(): String {\n  val b = ByteBuffer.allocate(0)\n  b.put(ByteArray(0))\n  b.get(ByteArray(0))\n  return \"${b.position()}\"\n}", "0")]
  [TestCase("Exact remaining", "fun f(): String {\n  val b = ByteBuffer.allocate(6)\n  b.position(2)\n  b.putInt(1)\n  return \"${b.position()} ${b.remaining()}\"\n}", "6 0")]
  [TestCase("Capacity below zero", "fun f(): String {\n  return try { ByteBuffer.allocate(-1).toString() } catch (e: IllegalArgumentException) { \"iae \" + e.message }\n}", "iae capacity < 0: (-1 < 0)")]
  [TestCase("Direct below zero", "fun f(): String {\n  return try { ByteBuffer.allocateDirect(-3).toString() } catch (e: IllegalArgumentException) { \"iae \" + e.message }\n}", "iae capacity < 0: (-3 < 0)")]
  [TestCase("Position past limit", "fun f(): String {\n  val b = ByteBuffer.allocate(8)\n  b.limit(4)\n  return try { b.position(5).toString() } catch (e: IllegalArgumentException) { \"iae \" + e.message }\n}", "iae newPosition > limit: (5 > 4)")]
  [TestCase("Position below zero", "fun f(): String {\n  return try { ByteBuffer.allocate(8).position(-1).toString() } catch (e: IllegalArgumentException) { \"iae \" + e.message }\n}", "iae newPosition < 0: (-1 < 0)")]
  [TestCase("Limit past capacity", "fun f(): String {\n  return try { ByteBuffer.allocate(8).limit(9).toString() } catch (e: IllegalArgumentException) { \"iae \" + e.message }\n}", "iae newLimit > capacity: (9 > 8)")]
  [TestCase("Limit below zero", "fun f(): String {\n  return try { ByteBuffer.allocate(8).limit(-1).toString() } catch (e: IllegalArgumentException) { \"iae \" + e.message }\n}", "iae newLimit < 0: (-1 < 0)")]
  [TestCase("Underflow", "fun f(): String {\n  val b = ByteBuffer.allocate(4)\n  b.position(1)\n  return try { \"\" + b.getInt() } catch (e: IndexOutOfBoundsException) { \"ioobe\" } catch (e: RuntimeException) { \"rt ${b.position()}\" }\n}", "rt 1")]
  [TestCase("Underflow byte", "fun f(): String {\n  return try { \"\" + ByteBuffer.allocate(0).get() } catch (e: IllegalArgumentException) { \"iae\" } catch (e: RuntimeException) { \"rt\" }\n}", "rt")]
  [TestCase("Overflow", "fun f(): String {\n  val b = ByteBuffer.allocate(3)\n  return try { b.putShort(1).putShort(2).toString() } catch (e: IndexOutOfBoundsException) { \"ioobe\" } catch (e: RuntimeException) { \"rt ${b.position()}\" }\n}", "rt 2")]
  [TestCase("Overflow bulk", "fun f(): String {\n  val b = ByteBuffer.allocate(2)\n  return try { b.put(byteArrayOf(1, 2, 3)).toString() } catch (e: IndexOutOfBoundsException) { \"ioobe\" } catch (e: RuntimeException) { \"rt ${b.position()}\" }\n}", "rt 0")]
  [TestCase("Underflow bulk", "fun f(): String {\n  val b = ByteBuffer.wrap(byteArrayOf(1, 2))\n  return try { b.get(ByteArray(3)).toString() } catch (e: IndexOutOfBoundsException) { \"ioobe\" } catch (e: RuntimeException) { \"rt ${b.position()}\" }\n}", "rt 0")]
  [TestCase("Index past limit", "fun f(): String {\n  val b = ByteBuffer.allocate(8)\n  b.limit(4)\n  return try { \"\" + b.getInt(1) } catch (e: IndexOutOfBoundsException) { \"ioobe ${b.position()}\" }\n}", "ioobe 0")]
  [TestCase("Index below zero", "fun f(): String {\n  return try { \"\" + ByteBuffer.allocate(8).get(-1) } catch (e: IndexOutOfBoundsException) { \"ioobe\" }\n}", "ioobe")]
  [TestCase("Index at end", "fun f(): String {\n  return try { ByteBuffer.allocate(8).put(8, 1).toString() } catch (e: IndexOutOfBoundsException) { \"ioobe\" }\n}", "ioobe")]
  [TestCase("Index last fits", "fun f(): String {\n  return \"\" + ByteBuffer.allocate(8).putLong(0, -1L).getLong(0) + \" \" + ByteBuffer.allocate(8).putShort(6, 3).getShort(6)\n}", "-1 3")]
  [TestCase("Index put past", "fun f(): String {\n  return try { ByteBuffer.allocate(8).putDouble(1, 1.0).toString() } catch (e: IndexOutOfBoundsException) { \"ioobe\" }\n}", "ioobe")]
  [TestCase("Wrap bad range", "fun f(): String {\n  return try { ByteBuffer.wrap(ByteArray(4), 3, 2).toString() } catch (e: IndexOutOfBoundsException) { \"ioobe\" }\n}", "ioobe")]
  [TestCase("Wrap negative", "fun f(): String {\n  return try { ByteBuffer.wrap(ByteArray(4), -1, 2).toString() } catch (e: IndexOutOfBoundsException) { \"ioobe\" }\n}", "ioobe")]
  [TestCase("Wrap negative length", "fun f(): String {\n  return try { ByteBuffer.wrap(ByteArray(4), 1, -1).toString() } catch (e: IndexOutOfBoundsException) { \"ioobe\" }\n}", "ioobe")]
  [TestCase("Bulk bad range", "fun f(): String {\n  return try { ByteBuffer.allocate(8).get(ByteArray(2), 1, 2).toString() } catch (e: IndexOutOfBoundsException) { \"ioobe\" }\n}", "ioobe")]
  public void ABuffer_DoesWhatTheJdkDoes(string name, string source, string expected)
    => Assert.That(Run(source), Is.EqualTo(expected), name);

  // A view, a mark, a comparison of buffers, an absolute bulk get, a member of an order and a charset are not in the subset.
  [TestCase("fun f(): String = \"\" + ByteBuffer.allocate(4).asFloatBuffer()", "the member 'asFloatBuffer' of java.nio.ByteBuffer is outside the imported subset")]
  [TestCase("fun f(): String {\n  val b = ByteBuffer.allocate(4)\n  b.mark()\n  return \"\"\n}", "the member 'mark' of java.nio.ByteBuffer is outside the imported subset")]
  [TestCase("fun f(): Boolean = ByteBuffer.allocate(1) == ByteBuffer.allocate(1)", "== of two ByteBuffers compares what remains of them, which the imported subset does not")]
  [TestCase("fun f(): String = \"\" + ByteBuffer.allocate(4).get(ByteArray(2), 0)", "the member 'get' of java.nio.ByteBuffer is outside the imported subset")]
  [TestCase("fun f(): String = \"\" + ByteBuffer.allocate(4).getInt(0, 1)", "the member 'getInt' of java.nio.ByteBuffer is outside the imported subset")]
  [TestCase("fun f(): String = \"\" + ByteBuffer.allocate(4).isReadOnly", "the member 'isReadOnly' of java.nio.ByteBuffer is outside the imported subset")]
  [TestCase("fun f(): String = \"\" + ByteOrder.LITTLE_ENDIAN.hashCode()", "the member 'hashCode' of java.nio.ByteOrder is outside the imported subset")]
  [TestCase("fun f(): String = \"\" + ByteOrder.LITTLE_ENDIAN.name", "the member 'name' of java.nio.ByteOrder is outside the imported subset")]
  [TestCase("fun f(): String = \"\" + ByteBuffer.allocate()", "ByteBuffer.allocate of 0 arguments is outside the imported subset")]
  [TestCase("fun f(): String = \"\" + ByteOrder.nativeOrder(1)", "ByteOrder.nativeOrder of 1 arguments is outside the imported subset")]
  [TestCase("fun f(): String = \"\" + ByteBuffer.MAX", "the member 'MAX' of java.nio.ByteBuffer is outside the imported subset")]
  [TestCase("fun f(): String = \"\" + ByteBuffer.wrap(IntArray(2))", "wrap of a i32[], which is no ByteArray, is outside the imported subset")]
  [TestCase("fun f(): String = \"\" + ByteBuffer.allocate(2).order(1)", "order of a")]
  [TestCase("fun f(): String = \"\" + setOf(ByteBuffer.allocate(1))", "a Set<ByteBuffer> of keys of the type ByteBuffer, which Kotlin compares by equals and hashCode")]
  public void WhatTheSubsetDoesNotHave_IsRefused(string source, string message)
    => Assert.That(Diagnostics(source), Does.Contain(message));

  [Test]
  public void WithoutTheImport_ByteBufferIsNoType()
    => Assert.That(KotlinFrontend.Import("Snippet.kt", "fun f(b: ByteBuffer): Int = b.capacity()").Diagnostics.Single().Message, Is.EqualTo("the type 'ByteBuffer' is outside the imported subset"));

  [Test]
  public void TheQualifiedNames_NeedNoImport() {
    var module = KotlinFrontend.Import("Snippet.kt", "fun f(): String = java.nio.ByteBuffer.allocate(2).order(java.nio.ByteOrder.LITTLE_ENDIAN).putShort(258).array().joinToString(\",\")").Module!;
    Assert.That(IrInterpreter.InstantiateHosted(module, new FixedHost([], new Dictionary<string, string>())).Call("f", []), Is.EqualTo("2,1"));
  }

  [Test]
  public void ATypeOfAParameter_IsTheClassOfTheModule() {
    var module = Import("interface Gles {\n  fun texImage2D(width: Int, pixels: ByteBuffer?)\n}\nfun f(b: ByteBuffer, o: ByteOrder): Int = b.order(o).capacity()");
    Assert.That(module.Types.OfType<IrClassType>().Select(type => type.Name), Does.Contain("ByteBuffer").And.Contain("ByteOrder"));
  }

  [Test]
  public void AClassOfTheProgramNamedByteBuffer_KeepsItsMeaning()
    => Assert.That(Run("class ByteBuffer(val n: Int) {\n  fun capacity(): Int = n * 2\n}\nfun f(): String = \"\" + ByteBuffer(3).capacity()"), Is.EqualTo("6"));

}
