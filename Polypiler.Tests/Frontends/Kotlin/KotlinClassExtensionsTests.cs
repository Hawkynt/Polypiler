using System;
using System.Globalization;
using System.Linq;
using NUnit.Framework;
using Polypiler.Backends.Testing;
using Polypiler.Core.Backends.CSharp;
using Polypiler.Core.Frontends.Kotlin;
using Polypiler.Core.IR;
using Polypiler.Prototype.Testing;

namespace Polypiler.Tests.Frontends.Kotlin;

/// <summary>
/// Extension functions declared in a class (#4301): two receivers, the instance of the class and the value the
/// function is called on; the members of the extension receiver seen first, those of the class through its instance.
/// The outcomes are those of <c>kotlinc</c> 2.4.21.
/// </summary>
[TestFixture]
public sealed class KotlinClassExtensionsTests {

  private const string Tester = "class TestPattern(val k: Int) { fun colour(x: Int, y: Int, w: Int, h: Int): Int = k * (x + y) + w - h }\n"
    + "class Tester {\n  private val w = 10\n  private val h = 3\n  var calls = 0\n"
    + "  private fun TestPattern.at(x: Int, y: Int) = colour(x, y, w, h)\n"
    + "  private fun ByteArray.u16(at: Int) = ((this[at].toInt() and 255) shl 8) or (this[at + 1].toInt() and 255)\n"
    + "  private fun Int.scaled(): Int { calls++; return this * w }\n"
    + "  private fun TestPattern.both() = at(1, 1) + k + this.k + w\n"
    + "  fun run(): String {\n    val p = TestPattern(2)\n    val bytes = byteArrayOf(1, 2, -1, 0)\n"
    + "    return \"${p.at(1, 2)} ${bytes.u16(0)} ${bytes.u16(2)} ${3.scaled()} ${p.both()} ${listOf(1, 2).map { it.scaled() }} $calls\"\n  }\n}\n"
    + "object Holder { private val base = 100\n fun Int.plusBase() = this + base\n fun go() = 5.plusBase() }\n";

  private static IrModule Import(string source) {
    var result = KotlinFrontend.Import("Snippet.kt", source);
    return result.Module ?? throw new InvalidOperationException(string.Join(Environment.NewLine, result.Diagnostics));
  }

  private static string Run(string source, string function = "f") => PrototypeFixture.InterpretedOutcome(Import(source), new PrototypeCall(function, []));

  private static string Refusals(string source) => string.Join("\n", KotlinFrontend.Import("Snippet.kt", source).Diagnostics.Select(diagnostic => diagnostic.Message));

  /// <summary>What a program computes with extensions of its classes, the values of <c>kotlinc</c> 2.4.21 on openjdk 21.</summary>
  // The receiver first: its members, those of the library too, its extensions, and only then the class's.
  [TestCase("class C { val size = 99; fun List<Int>.a() = size; fun List<Int>.b() = this.size + this@C.size; fun run() = listOf(1, 2).a() * 1000 + listOf(1).b() }\nfun go(): Int = C().run()", "2100")]
  [TestCase("class C { val length = 77; fun String.a(): Int = length; fun run() = \"abc\".a() }\nfun go(): Int = C().run()", "3")]
  [TestCase("class C { fun isEmpty(): Boolean = true; fun List<Int>.a(): Boolean = isEmpty(); fun run() = listOf(1).a() }\nfun go(): Boolean = C().run()", "false")]
  [TestCase("class C { fun toLong(): Long = 9L; fun trim(): String = \"C\"; fun Int.a(): Long = toLong(); fun String.b(): String = trim(); fun run(): String = \"${2.a()}[${\" x \".b()}]\" }\nfun go(): String = C().run()", "2[x]")]
  [TestCase("class R(val w: Int) { fun h(): Int = 1 }\nclass C { val w = 10; fun h(): Int = 2; fun only(): Int = 3; fun R.a(): Int = w * 100 + h() * 10 + only(); fun R.b(): Int = this.w + this@C.w + this@C.h(); fun run() = R(5).a() * 100 + R(5).b() }\nfun go(): Int = C().run()", "51317")]
  [TestCase("class R(val q: Int)\nclass C { fun g(): Int = 1; fun R.g(): Int = 2; fun R.t(): Int = g(); fun run() = g() * 10 + R(1).t() }\nfun go(): Int = C().run()", "12")]
  [TestCase("class R(val q: Int)\nfun R.g(): Int = 2\nclass C { fun g(): Int = 1; fun R.t(): Int = g(); fun run() = R(1).t() }\nfun go(): Int = C().run()", "2")]
  [TestCase("class R(val q: Int)\nclass C { fun g(a: Int): Int = a; fun R.g(): Int = 2; fun R.t(): Int = g(10) + g() * 100; fun run() = R(1).t() }\nfun go(): Int = C().run()", "210")]
  [TestCase("class R(val q: Int)\nval R.dbl: Int get() = q * 2\nclass C { val dbl = 1000; fun R.g(): Int = dbl; fun run() = R(4).g() }\nfun go(): Int = C().run()", "8")]
  [TestCase("class C(val k: Int) { val size = 50; fun List<Int>.a(): String = buildString { append(k); append(size) }; fun run() = listOf(1).a() }\nfun go(): String = C(2).run()", "21")]
  [TestCase("class C(val k: Int) { val indices = 5; fun IntArray.a(): Int { var s = 0; for (i in indices) s += this[i]; return s }; fun run() = intArrayOf(4, 5).a() }\nfun go(): Int = C(1).run()", "9")]
  [TestCase("class C { val length = 9; fun isNullOrBlank(): Boolean = false; fun String?.a(): Boolean = isNullOrBlank(); fun String?.b(): Int = if (this != null) length else -1; fun run(): String = \"${\"  \".a()} ${\"abcd\".b()}\" }\nfun go(): String = C().run()", "true 4")]
  // The instance: this@C also where the receiver is a C, the instance around an inner class, that of an enum entry.
  [TestCase("class V(val x: Int) { fun V.plusMe(): Int = x * 10 + this@V.x; fun V.twice(): Int = plusMe() * 2; fun go(o: V) = o.plusMe(); fun go2(o: V) = o.twice() }\nfun go(): Int = V(1).go(V(2)) * 100 + V(1).go2(V(2))", "2144")]
  [TestCase("class C(val k: Int) { fun Int.g(): Int = this + k; inner class I(val j: Int) { fun Int.m(): Int = this * k + j; fun go(): Int = 5.g() * 1000 + 5.m() } }\nfun go(): Int = C(2).I(100).go()", "7110")]
  [TestCase("class C(val k: Int) { inner class I(val j: Int); fun I.g(): Int = k * 10 + j; fun mk(j: Int): I = I(j); fun via(o: C) = o.mk(3).g() }\nfun go(): Int = C(2).via(C(7))", "23")]
  [TestCase("enum class E(val k: Int) { A(1), B(2); fun String.g(n: Int = k): String = name + n + this + ordinal; fun run(): String = \"x\".g() + \"y\".g(9) }\nfun go(): String = E.A.run() + E.B.run()", "A1x0A9y0B2x1B9y1")]
  [TestCase("class C(val k: Int) { fun Int.g(): Int = this + k; fun via(o: C): Int = o.run2() + 1.g(); fun run2(): Int = 100.g() }\nfun go(): Int = C(2).via(C(7))", "110")]
  [TestCase("class C(val k: Int) { fun Int.e(): Int = this + k }\nfun use(c: C, b: C.() -> Int): Int = c.b()\nfun go(): Int = use(C(3)) { 5.e() }", "8")]
  // Each class has its own: the innermost first, one of the file or the library where the class's is out of reach.
  [TestCase("class A { private fun Int.g(): Int = this + 1; fun run() = 5.g() }\nclass B { private fun Int.g(): Int = this + 100; fun run() = 5.g() }\nfun go(): Int = A().run() * 1000 + B().run()", "6105")]
  [TestCase("fun Int.g(): Int = this + 1000\nclass A { fun Int.g(): Int = this + 1; fun run() = 5.g() }\nfun go(): Int = A().run() * 10000 + 5.g()", "61005")]
  [TestCase("open class A(val w: Int) { fun Int.g(): Int = this + w }\nclass B : A(7) { fun run() = 5.g() }\nfun go(): Int = B().run()", "12")]
  [TestCase("open class A { private fun Int.g(): Int = this + 1; fun ra() = 5.g() }\nclass B : A() { private fun Int.g(): Int = this + 100; fun rb() = 5.g() }\nfun go(): Int = B().ra() * 1000 + B().rb()", "6105")]
  [TestCase("class A { fun List<Int>.first(): Int = 7; fun run() = listOf(3, 1).first() }\nfun go(): Int = A().run() * 10 + listOf(3, 1).first()", "73")]
  [TestCase("class Box<T>(val v: T) { fun Int.g(): String = \"$this$v\"; fun run() = 5.g() }\nfun go(): String = Box(2).run() + Box(\"a\").run()", "525a")]
  [TestCase("open class A; class B : A()\nclass C { fun A.h(): Int = 1; fun B.h(): Int = 2; fun run() = B().h() * 10 + A().h() }\nfun go(): Int = C().run()", "21")]
  // A default reads both receivers, also of a constant.
  [TestCase("class R(val q: Int)\nclass C(val k: Int) { fun R.g(a: Int = q, b: Int = this@C.k * 10): Int = a * 1000 + b + q; fun Int.c(a: Int = this + k): Int = a; fun run(): String = \"${R(5).g()} ${R(5).g(1)} ${R(5).g(b = 2)} ${5.c()} ${5.c(1)}\" }\nfun go(): String = C(2).run()", "5025 1025 5007 7 1")]
  [TestCase("class R(var q: Int)\nclass C(val k: Int) { fun R.bump(): R { q++; return this }; fun R.sum(a: Int = q, b: Int = a + k): Int = a * 100 + b; fun run(): String { val r = R(1); val one = r.bump().sum(); val two = r.bump().sum(b = r.bump().q); return \"$one $two ${r.q}\" } }\nfun go(): String = C(2).run()", "204 404 4")]
  [TestCase("class C(val k: Int) { fun C.h(a: Int = k * 10 + this@C.k): Int = a; fun run(o: C) = o.h() }\nfun go(): Int = C(2).run(C(3))", "32")]
  // A character stays one.
  [TestCase("class C(val k: Int) { fun Char.s(): String = \"$this$k\"; fun Char.up(): Char = this + k; fun run(): String = 'a'.s() + 'a'.up() }\nfun go(): String = C(1).run()", "a1b")]
  // A lambda in an extension, a recursion, a member of the class that the extension changes.
  [TestCase("class R(val q: List<Int>)\nclass C(val k: Int) { var c = 0; fun R.g(): List<Int> = q.map { c++; it.h() + k }; fun Int.h(): Int = this * 10; fun run(): String = \"${R(listOf(1, 2)).g()} $c\" }\nfun go(): String = C(2).run()", "[12, 22] 2")]
  [TestCase("class C(var n: Int) { fun Int.fac(): Int { n++; return if (this <= 1) 1 else this * (this - 1).fac() }; fun run(): String = \"${5.fac()} $n\" }\nfun go(): String = C(0).run()", "120 5")]
  public void ExtensionsOfAClass_AreKotlins(string source, string expected) {
    Assert.That(Run(source, "go"), Is.EqualTo(expected));
    var text = LegalizedCSharp.Emit(Import(source), CSharpProfile.Default)[0].Content;
    Assert.That(Convert.ToString(GeneratedCSharp.Compile(text, false).Method("go").Invoke(null, []), CultureInfo.InvariantCulture), Is.EqualTo(expected).IgnoreCase);
  }

  // A function or a property of the library that the subset lacks is refused, not taken for the class's of the name.
  [TestCase("fun plus(o: Int): Int = 50; fun Int.a(): Int = plus(3)", "the function 'plus' of an Int")]
  [TestCase("fun get(i: Int): Char = 'Z'; fun String.a(): Char = get(0)", "the function 'get' of a String")]
  [TestCase("fun get(i: Int): Char = 'Z'; fun String?.a(): Char = if (this == null) 'n' else get(0)", "the function 'get' of a String")]
  [TestCase("fun isTitleCase(): Boolean = true; fun Char.a(): Boolean = isTitleCase()", "the function 'isTitleCase' of a Char")]
  [TestCase("fun not(): Int = 1; fun Boolean.a(): Int = not()", "the function 'not' of a Boolean")]
  [TestCase("fun asIterable(): Int = 1; fun IntArray.a(): Int = asIterable()", "the function 'asIterable' of an IntArray")]
  [TestCase("fun parallelStream(): Int = 1; fun List<Int>.a(): Int = asReversed(); fun asReversed(): Int = 1", "the function 'asReversed' of a List<Int>")]
  [TestCase("fun toProperties(): Int = 1; fun Map<String, String>.a(): Int = toProperties()", "the function 'toProperties' of a Map<String, String>")]
  [TestCase("fun runCatching(a: Int): Int = a; fun R.a(): Int = runCatching(1)", "the function 'runCatching' of a R")]
  [TestCase("val category = 1; fun Char.a(): Int = category", "the member 'category' of a Char")]
  [TestCase("var length = 9; fun StringBuilder.a() { length = 1 }", "the assignment to 'length' of the receiver of an extension")]
  // The receiver of a lambda inside an extension: what is further out is out of reach, not another's of the name.
  [TestCase("val q = 1000; fun use(t: T, b: T.() -> Int): Int = t.b(); fun R.a(): Int = use(T(1)) { z + q }", "the class 'T' has no property 'q'")]
  [TestCase("fun capacity(): Int = 3; fun StringBuilder.a(): Int = capacity()", "the function 'capacity' of a StringBuilder")]
  [TestCase("fun Int.a(): Int = this; fun Int.a(): Int = 2", "the extension 'Int.a' is declared twice with the same parameters")]
  public void WhatTheReceiverHasBeyondTheSubset_IsRefusedByName(string members, string message)
    => Assert.That(Refusals($"class R(val r: Int)\nclass T(val z: Int)\nclass C {{ {members} }}"), Does.Contain(message));

  // A helper of the class whose name the library has for other arguments, or for another type, is the class's.
  [TestCase("fun get(a: Int, b: Int): Int = a + b; fun String.a(): Int = get(1, 2); fun run() = \"x\".a()", "3")]
  [TestCase("fun uppercase(): Int = 4; fun Int.a(): Int = uppercase(); fun run() = 1.a()", "4")]
  // An extension of the class on the receiver of a lambda in a member of it (#4410).
  [TestCase("class T(val z: Int); fun T.e(): Int = z; fun use(t: T, b: T.() -> Int): Int = t.b(); fun run(): Int = use(T(1)) { e() }", "1")]
  public void AHelperOfTheClass_IsReached(string members, string expected)
    => Assert.That(Run($"class C {{ {members} }}\nfun go(): Int = C().run()", "go"), Is.EqualTo(expected));

  // A default a caller outside the module leaves out is an overload that takes both receivers.
  [Test]
  public void ADefault_IsAnOverloadThatTakesBothReceivers() {
    var module = Import("class C(val k: Int) { fun Int.g(a: Int = k): Int = this + a }");
    var overload = module.Functions.Single(function => function.OverloadOf == "C.Int.g");
    Assert.That(overload.Parameters.Select(parameter => parameter.Name), Is.EqualTo(new[] { "dispatch", "this" }));
  }

  // Both receivers; the extension receiver alone; a block body that changes the class; one calling another; in a lambda; an object.
  [Test]
  public void BothReceivers_AreKotlins()
    => Assert.That(Run(Tester + "fun f(): String = Tester().run() + \"|\" + Holder.go()"), Is.EqualTo("13 258 65280 30 25 [10, 20] 3|105"));

  [TestCase("class C { val p = 1\n val Int.twice: Int get() = this * 2\n fun f() = 3.twice }\nfun f(): Int = C().f()", "the extension property 'Int.twice' of a class")]
  [TestCase("interface I { fun Int.twice(): Int = this * 2 }\nfun f(): Int = 1", "the extension function 'Int.twice' of an interface")]
  [TestCase("open class A { open fun Int.g(): Int = 1 }\nclass B : A() { override fun Int.g(): Int = 2 }", "the extension function 'Int.g' that overrides one of a base class")]
  public void TheOutOfScopeForms_AreRefusedByName(string source, string message)
    => Assert.That(Refusals(source), Does.Contain(message));

  [Test]
  public void InCSharp_BothReceiversAreKotlins() {
    var text = LegalizedCSharp.Emit(Import(Tester + "fun f(): String = Tester().run() + \"|\" + Holder.go()"), CSharpProfile.Default)[0].Content;
    Assert.That(GeneratedCSharp.Compile(text, false).Method("f").Invoke(null, []), Is.EqualTo("13 258 65280 30 25 [10, 20] 3|105"));
  }
}
