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
/// <c>run</c>, <c>apply</c> and <c>with</c> over a <c>java.nio.ByteBuffer</c> (#4409): its members and the properties of its
/// getters unqualified in the lambda, before those of the file and of the class around, behind a variable of the lambda.
/// Every expected text is what kotlinc 2.4.21 on JDK 27 printed for the same code.
/// </summary>
[TestFixture]
public sealed class KotlinBufferReceiverTests {

  private const string Source = """"
    import java.io.File
    import java.nio.ByteBuffer
    import java.nio.ByteOrder
    class Holder(val capacity: Int) {
      fun limit(): Int = -7
      private fun bytes(samples: ShortArray): ByteBuffer = ByteBuffer.allocate(samples.size * 2).order(ByteOrder.LITTLE_ENDIAN).apply { asShortBuffer().put(samples) }
      fun f(a: Int): String {
        val one = bytes(shortArrayOf(1, -2, a.toShort())).array().joinToString(",")
        val two = ByteBuffer.allocate(8).run { putInt(a); position() + limit() }
        val three = with(ByteBuffer.wrap(byteArrayOf(1, 2, 3, 4))) { order(ByteOrder.LITTLE_ENDIAN); "${getShort()} ${remaining()} ${capacity()} ${this.limit()}" }
        val four = ByteBuffer.allocate(2).run { this@Holder.capacity + capacity() + this@Holder.limit() }
        val five = run5()
        return "$one $two $three $four $five"
      }
      private fun run5(): Int { val position = 100; return ByteBuffer.allocate(4).run { position + position() } }
    }
    fun isDirect(): Boolean = true
    val int = 77
    fun g(a: Int): String {
      val b = ByteBuffer.allocate(24)
      val r = b.apply { putInt(a); putLong(5L); putFloat(1.5f); putDouble(2.5); flip() }.run { "${int} ${long} ${float} ${double} ${hasRemaining()} $isDirect" }
      val n: ByteBuffer? = if (a > 0) b else null
      val s = n?.run { rewind(); getInt() } ?: -1
      val t = n?.apply { clear(); put(0, 9) }?.get(0)
      val u = StringBuilder("<").apply { ByteBuffer.wrap(byteArrayOf(1, 2)).apply { append(get()); append(get(1)); append(length) } }.toString()
      val v = b.run { fun p(): Int { return position() }
        position(3); p() + this@run.limit() }
      val w = ByteBuffer.allocate(2).run { StringBuilder("ab").run { length + capacity2() + remaining() } }
      val x = with(b) { File("q/z").run { name + remaining() } }
      var y = 0
      ByteBuffer.wrap(byteArrayOf(4, 5, 6)).apply { while (hasRemaining()) { y = y * 10 + get() } }
      val z = ByteBuffer.allocate(4).apply { array()[1] = 7 }.run { listOf(0, 1).map { get(it) }.joinToString() }
      return "$r|$s|$t|$u|$v|$w|$x|$y|$z|${b.run { toString() }}"
    }
    fun capacity2(): Int = 1000
    """";

  private static IrModule Import(string source) {
    var result = KotlinFrontend.Import("Snippet.kt", source);
    return result.Module ?? throw new InvalidOperationException(string.Join(Environment.NewLine, result.Diagnostics));
  }

  // The test design of the issue: apply through a view, run's value, with, the receiver before the class, a variable before the receiver.
  [TestCase(9, "1,0,-2,-1,9,0 12 513 2 4 4 5 100")]
  [TestCase(-1, "1,0,-2,-1,-1,-1 12 513 2 4 4 5 100")]
  public void TheCasesOfTheIssue_AreAsUnderKotlinc(int a, string expected) => AssertRuns("fun k(a: Int): String = Holder(10).f(a)", a, expected);

  // The relative getters as properties and as calls, a function and a property of the file of a name of the buffer's, safe calls, a buffer
  // in a text and a text in a buffer, a file in a buffer, a local function, this@run, a loop, a lambda, toString.
  [TestCase(9, "9 5 1.5 2.5 false false|9|9|<123|27|1004|z21|456|0, 7|java.nio.HeapByteBuffer[pos=3 lim=24 cap=24]")]
  [TestCase(-1, "-1 5 1.5 2.5 false false|-1|null|<123|27|1004|z21|456|0, 7|java.nio.HeapByteBuffer[pos=3 lim=24 cap=24]")]
  public void TheMembersOfTheBuffer_AreTheLambdasOwn_AsUnderKotlinc(int a, string expected) => AssertRuns("fun k(a: Int): String = g(a)", a, expected);

  private static void AssertRuns(string entry, int a, string expected) {
    var module = Import(Source + "\n" + entry);
    var text = LegalizedCSharp.Emit(module, CSharpProfile.Default)[0].Content;
    Assert.Multiple(() => {
      Assert.That(IrInterpreter.InstantiateHosted(module, new FixedHost([], new Dictionary<string, string>())).Call("k", [a]), Is.EqualTo(expected));
      Assert.That(GeneratedCSharp.Compile(text, false).Method("k").Invoke(null, [a]), Is.EqualTo(expected), text);
    });
  }

  /// <summary>Members of the buffer the subset lacks are the buffer's under kotlinc whatever is declared outside, so they are refused; so are other receivers.</summary>
  [TestCase("fun f() { ByteBuffer.allocate(4).apply { mark() } }", "the member 'mark' of java.nio.ByteBuffer")]
  [TestCase("fun slice(): Int = 1\nfun f(): Int = ByteBuffer.allocate(4).run { slice() }", "the member 'slice' of java.nio.ByteBuffer")]
  [TestCase("fun f(): Int = ByteBuffer.allocate(4).run { hashCode() }", "the member 'hashCode' of java.nio.ByteBuffer")]
  [TestCase("val char = 1\nfun f(): Int = ByteBuffer.allocate(4).run { char }", "the member 'char' of java.nio.ByteBuffer")]
  [TestCase("class Q(val isReadOnly: Boolean) { fun f(): Boolean = ByteBuffer.allocate(4).run { isReadOnly } }", "the member 'isReadOnly' of java.nio.ByteBuffer")]
  [TestCase("fun f(b: ByteBuffer?): Int = with(b) { 3 }", "with of a receiver that may be null")]
  [TestCase("fun f(b: ByteBuffer): Int = b.run { asShortBuffer().run { 1 } }", "run of a ShortBuffer")]
  public void WhatTheSubsetLacks_IsRefusedByName(string source, string named) {
    var result = KotlinFrontend.Import("Snippet.kt", "import java.nio.ByteBuffer\n" + source);
    Assert.That(result.Diagnostics.Select(diagnostic => diagnostic.ToString()), Has.Some.Contains("PLY1630").And.Some.Contains(named));
  }

  /// <summary>A number of the name of a member leaves the call to the receiver, a function of the name takes it: of a text as well.</summary>
  [TestCase("fun k(a: Int): String = StringBuilder(\"ab\").run { val append = a; append(append); toString() }", 7, "ab7")]
  [TestCase("fun k(a: Int): String = StringBuilder(\"ab\").run { val append = { x: Int -> x * 2 }; append(a).toString() + this }", 7, "14ab")]
  public void AVariableOfTheName_HidesTheCallOnlyWhereItCanBeCalled(string source, int a, string expected)
    => Assert.That(IrInterpreter.Instantiate(Import(source)).Call("k", [a]), Is.EqualTo(expected));

}
