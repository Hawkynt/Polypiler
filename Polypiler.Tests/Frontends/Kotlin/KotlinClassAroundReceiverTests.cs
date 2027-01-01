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
/// The members of the class around a lambda with a receiver (#4410): the receiver of the lambda first, then the instance of the class,
/// which the lambda captures. Every expected text is what kotlinc 2.4.21 on JDK 27 printed for the same code.
/// </summary>
[TestFixture]
public sealed class KotlinClassAroundReceiverTests {

  private const string Source = """"
    class Uniforms(val log: MutableList<String>) {
      val size = 3
      var last = 0
      fun set(name: String, x: Int) { log.add("1 $name $x"); last = x }
      fun set(name: String, x: Int, y: Int) { log.add("2 $name $x $y") }
      fun only(): Int = 50
      fun both(): String = "u"
    }
    open class Base(val base: Int) { open fun virtual(): Int = base; fun inherited(): Int = base + 1 }
    class R(val size: Int) : Base(size * 7) {
      private var frame = 0
      private val log = mutableListOf<String>()
      private fun twice(x: Int) = x * 2
      fun both(): String = "r"
      override fun virtual(): Int = -base
      fun draw(u: Uniforms.() -> Unit) { Uniforms(log).u() }
      fun count(u: Uniforms.(Int) -> Int): Int = Uniforms(log).u(frame)
      fun f(a: Int): String {
        frame = a and 255
        val out = mutableListOf<String>()
        draw { set("s", a, size); set("f", frame) }
        out.add(log.joinToString(";")); log.clear()
        draw { set("t", twice(frame), this@R.size); frame += 1 }
        out.add(log.joinToString(";")); log.clear()
        draw { val frame = 100; set("l", frame) }
        out.add(log.joinToString(";") + " " + frame); log.clear()
        val c = count { x -> frame *= 2; last + x + frame + only() + twice(size) + this.size + this@R.size }
        draw { set(both(), virtual(), inherited()); this@R.frame = 7; frame++ ; last = frame }
        out.add("$c " + log.joinToString(";") + " " + frame)
        val text: StringBuilder.() -> Unit = { append(frame); append(twice(4)); append(length) }
        val sb = StringBuilder("<"); text(sb); out.add(sb.toString())
        return out.joinToString("|")
      }
      inner class In(val z: Int) { fun g(): String { var r = ""; draw { set("i", z + frame, twice(z)); r = both() + this@In.z + this@R.both() }; val l = log.last(); log.clear(); return "$r $l" } }
      fun kept(): () -> Int { var h: (() -> Int)? = null; draw { h = { frame += 10; frame } }; return h!! }
      val made = Uniforms(mutableListOf()).let { u -> val b: Uniforms.() -> Int = { size + this@R.size }; u.b() }
    }
    class Counter { var n = 0; fun bump(): Int { n++; return n } }
    fun Counter.twiceIn(b: Counter.() -> Int): Int = this.b() + this.b()
    class Holder { private val c = Counter(); private var seen = 0
      fun run2(): Int = c.twiceIn { seen += n; bump() } * 100 + seen }
    fun k(a: Int): String { val r = R(10); val x = r.f(a); val h = r.kept(); return x + "|" + h() + h() + "|" + r.In(4).g() + "|" + r.made + "|" + Holder().run2() }
    """";

  // The cases of the issue - a private property, both classes with a member of the name, a call, this@R, an assignment, a variable
  // before both - and a value of the lambda, a base class, a text as the receiver, an inner class, a lambda that outlives the call, a
  // lambda in an initializer, and two calls of one lambda that write the class around.
  [TestCase(9, "2 s 9 3;1 f 9|2 t 18 10|1 l 100 10|99 2 u -70 71 8|<883|1828|u4r 2 i 32 8|13|301")]
  [TestCase(-1, "2 s -1 3;1 f 255|2 t 510 10|1 l 100 256|837 2 u -70 71 8|<883|1828|u4r 2 i 32 8|13|301")]
  public void TheClassAround_FollowsTheReceiver_AsUnderKotlinc(int a, string expected) => AssertRuns(Source, a, expected);

  private const string Initializers = """"
    import java.io.File
    class U { var size = 3; val w = 4 }
    fun use(f: U.() -> Int): Int = U().f()
    class A(val size: Int) { val made = use { size } }
    class B(size: Int) { val made = use { size } }
    class C(val size: Int) { val made: Int
      init { made = use { size } } }
    class D(val size: Int) { val made: Int
      init { val k = size; made = k * 10 + use { size = 8; size } + size * 100 } }
    class F2(private val size: Int) { val made = use { this.size + size } }
    class G2(val other: Int) { val size = 9; val made = use { size + other } }
    class H2(val name: String, val length: Int) { val n = File("q/z").run { name + length() }; val l = StringBuilder("abcd").run { length }; val o = StringBuilder("ab").run { name + length } }
    class I2(name: String, length: Int) { val n = File("q/z").run { name }; val l = StringBuilder("abcd").run { length } }
    class J2(val size: Int) { val xs = buildList { add(5); add(size); add(size) }; val t = buildString { append("x"); append(size) } }
    class K2(val size: Int) { val typed = use { size }.toLong() }
    fun k(a: Int): String { val h = H2("nm", 77); val i = I2("nm", 77); val j = J2(40)
      return "${A(10).made} ${B(10).made} ${C(10).made} ${D(5).made} ${F2(10).made} ${G2(1).made} ${h.n} ${h.l} ${h.o} ${i.n} ${i.l} ${j.xs} ${j.t} ${K2(6).typed}" }
    """";

  /// <summary>
  /// In an initializer a parameter of the constructor that is a property comes after the receiver of a lambda, a plain one before
  /// it: for a lambda that is a value, and for one inlined over a file, a text, a list being built.
  /// </summary>
  [Test]
  public void APropertyOfTheConstructor_FollowsTheReceiver_AndAPlainParameterDoesNot()
    => AssertRuns(Initializers, 0, "3 10 3 558 6 4 z0 4 nm2 nm 77 [5, 1, 2] x40 3");

  private static void AssertRuns(string source, int a, string expected) {
    var result = KotlinFrontend.Import("Snippet.kt", source);
    var module = result.Module ?? throw new InvalidOperationException(string.Join(Environment.NewLine, result.Diagnostics));
    var text = LegalizedCSharp.Emit(module, CSharpProfile.Default)[0].Content;
    Assert.Multiple(() => {
      Assert.That(IrInterpreter.InstantiateHosted(module, new FixedHost([], new Dictionary<string, string>())).Call("k", [a]), Is.EqualTo(expected));
      Assert.That(GeneratedCSharp.Compile(text, false).Method("k").Invoke(null, [a]), Is.EqualTo(expected), text);
    });
  }

  private const string Two = "class U { val a = 1 }\nclass V { val b = 2 }\n";
  private const string Calls = "\n  fun u(f: U.() -> Int): Int = f(U())\n  fun v(f: V.() -> Int): Int = f(V())\n";

  /// <summary>What the library gives the receiver and the subset lacks is the receiver's under kotlinc: refused, not taken for the class's of the name.</summary>
  [TestCase("fun plus(o: Int): Int = 50; fun use(b: Int.() -> Int): Int = 5.b(); fun a(): Int = use { plus(3) }", "the function 'plus' of an Int")]
  [TestCase("fun get(i: Int): Char = 'Z'; fun use(b: String.() -> Char): Char = \"ab\".b(); fun a(): Char = use { get(0) }", "the function 'get' of a String")]
  [TestCase("fun isTitleCase(): Boolean = true; fun use(b: Char.() -> Boolean): Boolean = 'c'.b(); fun a(): Boolean = use { isTitleCase() }", "'isTitleCase'")]
  [TestCase("val category = 1; fun use(b: Char.() -> Int): Int = 'c'.b(); fun a(): Int = use { category }", "'category'")]
  [TestCase("fun capacity(): Int = 3; fun use(b: StringBuilder.() -> Int): Int = b(StringBuilder()); fun a(): Int = use { capacity() }", "the function 'capacity' of a StringBuilder")]
  [TestCase("fun mark(): Int = 3; fun use(b: java.nio.ByteBuffer.() -> Int): Int = b(java.nio.ByteBuffer.allocate(1)); fun a(): Int = use { mark() }", "'mark'")]
  public void WhatTheLibraryGivesTheReceiver_IsRefused(string members, string named)
    => Assert.That(KotlinFrontend.Import("Snippet.kt", $"class C {{ {members} }}").Diagnostics.Select(diagnostic => diagnostic.ToString()), Has.Some.Contains("PLY16").And.Some.Contains(named));

  /// <summary>
  /// Where another receiver stands between the lambda and the class - of a lambda or of an extension around it - a name may be that
  /// one's, which the lambda cannot reach, so the class's members stay refused.
  /// </summary>
  [TestCase(Two + "class R { val c = 3" + Calls + "  fun g(): Int = u { v { b + c } } }", "the class 'V' has no property 'c'")]
  [TestCase(Two + "class R { val a = 3" + Calls + "  fun g(): Int = u { v { b + a } } }", "the class 'V' has no property 'a'")]
  [TestCase(Two + "class R { val c = 3" + Calls + "  fun V.e(): Int = u { c } }", "the class 'U' has no property 'c'")]
  public void ReceiverBetweenTheLambdaAndTheClass_IsRefused(string source, string named)
    => Assert.That(KotlinFrontend.Import("Snippet.kt", source).Diagnostics.Select(diagnostic => diagnostic.ToString()), Has.Some.Contains("PLY1630").And.Some.Contains(named));

}
