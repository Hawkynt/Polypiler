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
/// <c>run</c>, <c>apply</c>, <c>with</c> and a lambda with a receiver inside them, over an instance of a class of the program, a text, a
/// number, a collection or a <c>MessageDigest</c> (#3145): a name is a local's, else the innermost receiver's that has it, else the class's
/// around, else the file's. Every expected text is what kotlinc 2.4.21 on JDK 27 printed for the same code.
/// </summary>
[TestFixture]
public sealed class KotlinAnyReceiverTests {

  private const string Declarations = """"
    import java.security.MessageDigest
    import java.io.File
    class Box(var n: Int) { var tag = "box"; fun bump(by: Int): Int { n += by; return n }; fun show(): String = "Box($n,$tag)"; fun length() = 77; fun append(x: Int): String = "own$x" }
    class Pt(val x: Int, val y: Int)
    data class D(val a: Int, val b: String)
    enum class E { P, Q }
    class Act(val step: (Int) -> Int)
    open class Base(val k: Int) { open fun v() = k }
    class Der(k: Int) : Base(k) { override fun v() = k * 2 }
    fun Box.twice(): Int = n * 2
    val Box.half: Int get() = n / 2
    fun bump(by: Int): Int = -by
    fun bump(): Int = 500
    fun inferred() = top + 1
    val top = 500
    val x = 9000
    fun x() = 41
    class Holder(var top: Int)
    fun build(f: Box.() -> Int): Int = f(Box(100))
    fun text(f: StringBuilder.() -> Unit): String { val s = StringBuilder(); s.f(); return s.toString() }
    fun tag(s: String) = "t$s"
    var log = ""
    fun make(n: Int): Box { log += "make$n "; return Box(n) }
    interface G { fun g(): Int }
    class Outer(val name: String) {
      val n = 99; var c = 0
      fun tagOf(): String = "outer"
      fun bump(by: Int): Int = by * 1000
      fun go(): String {
        val b = Box(1).apply { bump(10); tag = name + "-" + tagOf() + "-" + this@Outer.n; c++ }
        return b.show() + Box(2).run { n + this@Outer.n } + Pt(3, 4).run { bump(x) + y + n } + c
      }
      fun Box.ext(): String = Pt(5, 6).run { "$x$n$name" + bump(1) }
      fun ex() = Box(7).ext()
    }
    """";

  private const string Cases = Declarations + "\n" + """"
    fun k01(): String = buildString { Pt(1, 2).run { append(x); append(y); append(length) } }
    fun k02(): String = File("a/b.kt").run { Box(3).run { name + n + extension } }
    fun k03(): Int = Box(1).run { build { n + 7 } + n }
    fun k04(): String = Box(1).run { text { append(n); append("-"); append(length) } }
    fun k05(): Int = Box(1).run { Pt(10, 20).run { x + n + bump(y) } }
    fun k06(): Int = Box(1).run { inferred() } + Holder(3).run { top + inferred() }
    fun k07(): Int = Box(8).run { bump() + bump(2) }
    fun k08(): String = "abc".run { length.toString() + uppercase() + tag("q") + this + this[1] }
    fun k09(): String = listOf(3, 1, 2).run { "$size ${first()} ${sum()} ${map { it + size }}" }
    fun k10(): String = mutableListOf(1).apply { add(5); add(size) }.toString()
    fun k11(): String = with(E.Q) { "$name $ordinal" }
    fun k12(): Int = with(Der(21)) { v() + k }
    fun k13(): Int = Box(9).run { twice() + half }
    fun k14(): String = Box(1).run { this@run.n.toString() + this.show() } + Box(2).apply { this@apply.n = 6 }.show()
    fun k15(): String = Box(4).run { if (n > 3) return@run "big"; "small" }
    fun k16(): String { var v = Box(1); val w = v.apply { v = Box(50); bump(1) }; return w.show() + v.show() }
    fun k17(): String = Box(1).apply { n++; n += 5; ++n; tag += "!" }.show()
    fun k18(): String { val b = Box(1); val x = b.run { n++ }; return "$x ${b.show()}" }
    fun k19(): String { val b = Box(1).apply { val g = { bump(5) }; g(); g() }; return b.show() }
    fun k20(): Int { fun bump(by: Int): Int { return 100 + by }; return Box(1).run { bump(1) } }
    fun k21(): Int = Box(1).run { fun loc(a: Int): Int { return a + n }; n = 5; loc(2) }
    fun k22(): String { val m: Box? = if (log == "zz") null else Box(3); return (m?.run { n * 2 } ?: -1).toString() + m?.apply { bump(1) }?.show() }
    fun k23(): String { val h = MessageDigest.getInstance("SHA-1").apply { update(byteArrayOf(97)); update(byteArrayOf(98, 99)) }.digest(); return "${h.size} ${h[0]} ${h[19]}" }
    fun k24(): String = 'a'.run { "$code $this" } + 'b'.run { this } + 7.run { this + 1 } + 2.5.run { toInt() }
    fun k25(): String = Outer("o").go() + Outer("p").ex()
    fun k26(): String { val s = make(3).apply { bump(4); tag = "t$n" }; return s.show() + log }
    fun k27(): Int = Box(1).run { val o = object : G { val n = 30; override fun g() = n + 1 }; o.g() + n }
    fun k28(): String { val n = 1000; return Box(7).run { n.toString() + this.n } }
    fun k29(): Int = intArrayOf(4, 5).run { this[0] + size + sum() }
    fun k30(): String = Pt(1, 2).run { x().toString() + x }
    fun k31(): String = Box(3).run { buildString { append(n); append(length); append(show()) } }
    fun k32(): String = Box(3).run { buildList { add(n); add(size); add(bump(1)) }.toString() }
    fun k33(): Int { val a = Box(1); return a.n + a.run { bump(5) } * 10 + a.n * 100 }
    fun k34(): Int { var t = 0; for (i in 0 until 5) Box(i).run { if (n == 1) return@run; if (n == 3) return t; t += n }; return -1 }
    fun k35(): String { val m: Box? = if (log == "zz") null else Box(3); return m?.apply { bump(1) }?.show() ?: "null" }
    fun k36(): String { val m: Box? = if (log == "zz") null else Box(3); return "a" + m?.apply { bump(1) }?.show() }
    fun k37(): String { val m: Box? = if (log == "zz") null else Box(3); return "a" + m?.run { bump(1) } }
    fun k38(): String { val m: java.io.File? = if (log == "zz") null else java.io.File("k"); return "a" + m?.apply { name }?.path }
    fun k39(): String { val m: Box? = if (log == "") null else Box(3); return (m?.run { n } ?: -1).toString() + "${m?.apply { tag = "q" }?.tag}" }
    fun k40(): String { val m: Box? = if (log == "zz") null else Box(3); return if (m != null) m.run { show() } + with(m) { n } else "" }
    fun k41(): String { val m: Box? = if (log == "zz") null else Box(3); return "a" + m?.let { it.bump(1) } }
    fun k42(): String { val m: Box? = if (log == "zz") null else Box(3); return (m?.run { n * 2 } ?: -1).toString() + m?.let { it.bump(1) } }
    fun k43(): String { val m: Box? = if (log == "zz") null else Box(3); val s = m?.also { it.bump(1) }?.show(); val t = m?.apply { bump(1) }?.show(); return "$s$t" }
    fun k44(): String { val g: Box.() -> Int = { run { n } + Pt(4, 5).run { x + n } }; return g(Box(2)).toString() }
    fun k45(): String = buildString { append(build { val k = length; n + k }) }
    fun k46(): String = Box(6).run { listOf(1, 2).map { it + n }.joinToString { "$it$tag" } }
    fun k47(): String = Box(6).run { when { n > 5 -> "big"; else -> tag } }
    fun k48(): String { var s = ""; Box(6).run { while (n > 3) { n -= 1; s += n } }; return s }
    fun k49(): String { val a = Box(1); a.apply { n = 4 }.apply { tag = "z$n" }; return a.show() }
    fun k50(): String = Box(1).apply { Box(2).apply { n += 5 }.let { n += it.n } }.show()
    fun k51(): String = "x".run { Box(1).run { length().toString() + length } }
    fun k52(): String { val c = "ab"[1].run { this }; return "$c" }
    fun k53(): String = Box(3).run { { n * 2 } }.invoke().toString()
    fun k54(): String = Pt(1, 2).run { val x = 50; fun q(): Int { return x + y }; "${q()} ${this.x}" }
    fun k55(): String = with(Outer("w")) { tagOf() + n + bump(2) }
    class Ini(val n: Int) { val a = Box(5).run { n * 2 }; val b: Int; init { b = Box(6).run { n } + n }; val t = Pt(1, 2).run { n + x } }
    class Cfg { var size = 1; var title = ""; fun add(s: String) { title += s }; val inner = Box(3) }
    fun Box.viaExt(): String = Pt(8, 9).run { "$n$x" } + Box(44).run { n } + run { n }
    fun Pt.deep(): Int = Box(2).apply { n += x }.run { n * y }
    object Glob { var n = 70; fun hit() = Box(1).run { n } + n; fun only() = Box(1).run { q() }; fun q() = n }
    val lz = Box(12).run { n + top }
    class Sub : Cfg2() { fun go() = Box(2).run { own() + n } }
    open class Cfg2 { fun own() = 300 }
    fun k56(): String { val i = Ini(100); return "${i.a} ${i.b} ${i.t}" }
    fun k57(): String = Box(3).viaExt()
    fun k58(): Int = Pt(5, 10).deep()
    fun k59(): Int = Glob.hit() + Glob.only()
    fun k60(): Int = lz + Sub().go()
    fun k61(): String = Cfg().apply { size = 4; add("x"); inner.apply { n = size; tag = title } }.run { title + size + inner.show() }
    fun k62(): String = mutableListOf("a").apply { Cfg().apply { add("z"); size += 1 }.let { add(it.title + it.size) } }.toString()
    fun k63(): String = listOf(Box(1), Box(2)).map { it.run { n * 10 } }.toString()
    fun k64(): String { var total = 0; listOf(Box(1), Box(2)).forEach { it.apply { total += n } }; return "$total" }
    fun k65(): Int = try { Box(1).run { if (n == 1) throw IllegalStateException("x"); n } } catch (e: IllegalStateException) { 9 }
    fun k66(): String { val s: String? = if (log == "zz") null else "abc"; return s?.run { substring(1) + length } ?: "-" }
    fun k67(): String = "a,b".run { split(",") }.run { joinToString("+") + size }
    fun k68(): String = Box(5).let { b -> with(b) { b.n = 8; "$n" } }
    fun k69(): Int { val b = Box(2); return b.n + with(b) { n = 10; n } + b.n }
    fun k70(): String = Box(1).run { val tag = "local"; "$tag ${this.tag}" }
    fun k71(): Int = Box(1).run { n.run { this + n } }
    fun k72(): String = E.P.run { when (this) { E.P -> name + ordinal; E.Q -> "q" } }
    fun k73(): Int = Box(1).run outer@{ Box(2).run { this@outer.n * 10 + n } }
    fun k74(): Int = Box(3).run { arrayOf(1, 2).size + n }
    fun k75(): Long = 5L.run { this * 2 }
    """";

  private static readonly Lazy<IrModule> _module = new(() => {
    var result = KotlinFrontend.Import("Snippet.kt", Cases);
    return result.Module ?? throw new InvalidOperationException(string.Join(Environment.NewLine, result.Diagnostics));
  });

  private static readonly Lazy<(GeneratedCSharp Compiled, string Text)> _compiled = new(() => {
    var text = LegalizedCSharp.Emit(_module.Value, CSharpProfile.Default)[0].Content;
    return (GeneratedCSharp.Compile(text, false), text);
  });

  [TestCase("k01", "122")]
  [TestCase("k02", "b.kt3kt")]
  [TestCase("k03", "108")]
  [TestCase("k04", "1-2")]
  [TestCase("k05", "32")]
  [TestCase("k06", "1005")]
  [TestCase("k07", "510")]
  [TestCase("k08", "3ABCtqabcb")]
  [TestCase("k09", "3 3 6 [6, 4, 5]")]
  [TestCase("k10", "[1, 5, 2]")]
  [TestCase("k11", "Q 1")]
  [TestCase("k12", "63")]
  [TestCase("k13", "22")]
  [TestCase("k14", "1Box(1,box)Box(6,box)")]
  [TestCase("k15", "big")]
  [TestCase("k16", "Box(2,box)Box(50,box)")]
  [TestCase("k17", "Box(8,box!)")]
  [TestCase("k18", "1 Box(2,box)")]
  [TestCase("k19", "Box(11,box)")]
  [TestCase("k20", "101")]
  [TestCase("k21", "7")]
  [TestCase("k22", "6Box(4,box)")]
  [TestCase("k23", "20 -87 -99")]
  [TestCase("k24", "97 ab82")]
  [TestCase("k25", "Box(11,o-outer-99)1013103157p8")]
  [TestCase("k26", "Box(7,t7)make3 ")]
  [TestCase("k27", "32")]
  [TestCase("k28", "10007")]
  [TestCase("k29", "15")]
  [TestCase("k30", "411")]
  [TestCase("k31", "31Box(3,box)")]
  [TestCase("k32", "[3, 1, 4]")]
  [TestCase("k33", "661")]
  [TestCase("k34", "2")]
  [TestCase("k35", "Box(4,box)")]
  [TestCase("k36", "aBox(4,box)")]
  [TestCase("k37", "a4")]
  [TestCase("k38", "ak")]
  [TestCase("k39", "-1null")]
  [TestCase("k40", "Box(3,box)3")]
  [TestCase("k41", "a4")]
  [TestCase("k42", "64")]
  [TestCase("k43", "Box(4,box)Box(5,box)")]
  [TestCase("k44", "8")]
  [TestCase("k45", "100")]
  [TestCase("k46", "7box, 8box")]
  [TestCase("k47", "big")]
  [TestCase("k48", "543")]
  [TestCase("k49", "Box(4,z4)")]
  [TestCase("k50", "Box(8,box)")]
  [TestCase("k51", "771")]
  [TestCase("k52", "b")]
  [TestCase("k53", "6")]
  [TestCase("k54", "52 1")]
  [TestCase("k55", "outer992000")]
  [TestCase("k56", "10 106 101")]
  [TestCase("k57", "38443")]
  [TestCase("k58", "70")]
  [TestCase("k59", "141")]
  [TestCase("k60", "814")]
  [TestCase("k61", "x4Box(4,x)")]
  [TestCase("k62", "[a, z2]")]
  [TestCase("k63", "[10, 20]")]
  [TestCase("k64", "3")]
  [TestCase("k65", "9")]
  [TestCase("k66", "bc3")]
  [TestCase("k67", "a+b2")]
  [TestCase("k68", "8")]
  [TestCase("k69", "22")]
  [TestCase("k70", "local box")]
  [TestCase("k71", "2")]
  [TestCase("k72", "P0")]
  [TestCase("k73", "12")]
  [TestCase("k74", "5")]
  [TestCase("k75", "10")]
  public void ANameInTheLambda_IsTheInnermostReceivers_AsUnderKotlinc(string function, string expected) {
    // A case starts afresh: some write a variable of the file.
    var interpreted = IrInterpreter.InstantiateHosted(_module.Value, new FixedHost([], new Dictionary<string, string>())).Call(function, []);
    Assert.That(Convert.ToString(interpreted), Is.EqualTo(expected));
  }

  /// <summary>The compiled C# of the cases that read and write no variable of the file.</summary>
  [TestCase("k01", "122")]
  [TestCase("k02", "b.kt3kt")]
  [TestCase("k03", "108")]
  [TestCase("k04", "1-2")]
  [TestCase("k05", "32")]
  [TestCase("k06", "1005")]
  [TestCase("k07", "510")]
  [TestCase("k08", "3ABCtqabcb")]
  [TestCase("k09", "3 3 6 [6, 4, 5]")]
  [TestCase("k10", "[1, 5, 2]")]
  [TestCase("k11", "Q 1")]
  [TestCase("k12", "63")]
  [TestCase("k13", "22")]
  [TestCase("k14", "1Box(1,box)Box(6,box)")]
  [TestCase("k15", "big")]
  [TestCase("k16", "Box(2,box)Box(50,box)")]
  [TestCase("k17", "Box(8,box!)")]
  [TestCase("k18", "1 Box(2,box)")]
  [TestCase("k19", "Box(11,box)")]
  [TestCase("k20", "101")]
  [TestCase("k21", "7")]
  [TestCase("k23", "20 -87 -99")]
  [TestCase("k24", "97 ab82")]
  [TestCase("k25", "Box(11,o-outer-99)1013103157p8")]
  [TestCase("k27", "32")]
  [TestCase("k28", "10007")]
  [TestCase("k29", "15")]
  [TestCase("k30", "411")]
  [TestCase("k31", "31Box(3,box)")]
  [TestCase("k32", "[3, 1, 4]")]
  [TestCase("k33", "661")]
  [TestCase("k34", "2")]
  [TestCase("k44", "8")]
  [TestCase("k45", "100")]
  [TestCase("k46", "7box, 8box")]
  [TestCase("k47", "big")]
  [TestCase("k48", "543")]
  [TestCase("k49", "Box(4,z4)")]
  [TestCase("k50", "Box(8,box)")]
  [TestCase("k51", "771")]
  [TestCase("k52", "b")]
  [TestCase("k53", "6")]
  [TestCase("k54", "52 1")]
  [TestCase("k55", "outer992000")]
  [TestCase("k56", "10 106 101")]
  [TestCase("k57", "38443")]
  [TestCase("k58", "70")]
  [TestCase("k59", "141")]
  [TestCase("k60", "814")]
  [TestCase("k61", "x4Box(4,x)")]
  [TestCase("k62", "[a, z2]")]
  [TestCase("k63", "[10, 20]")]
  [TestCase("k64", "3")]
  [TestCase("k65", "9")]
  [TestCase("k67", "a+b2")]
  [TestCase("k68", "8")]
  [TestCase("k69", "22")]
  [TestCase("k70", "local box")]
  [TestCase("k71", "2")]
  [TestCase("k72", "P0")]
  [TestCase("k73", "12")]
  [TestCase("k74", "5")]
  [TestCase("k75", "10")]
  public void TheCSharp_ComputesTheSame(string function, string expected)
    => Assert.That(Convert.ToString(_compiled.Value.Compiled.Method(function).Invoke(null, [])), Is.EqualTo(expected), _compiled.Value.Text);

  private static string Refusal(string source) {
    var result = KotlinFrontend.Import("Snippet.kt", Declarations + "\n" + source);
    Assert.That(result.Module, Is.Null);
    return string.Join(Environment.NewLine, result.Diagnostics);
  }

  /// <summary>What the receiver has under kotlinc and the subset lacks, and what may be the receiver's, is never taken for a declaration outside.</summary>
  [TestCase("fun f(): Box = Box(1).apply { x -> bump(x) }", "apply with a lambda of parameters is outside the imported subset")]
  [TestCase("fun f(): Int = Box(1).run { missing }", "the name 'missing' is not declared")]
  [TestCase("fun f(): Int = Box(1).run { missing(1) }", "the function 'missing' is not declared")]
  [TestCase("fun plus(o: Int): Int = 50\nfun f(): Int = 5.run { plus(3) }", "the member 'plus' of an Int")]
  [TestCase("fun getAlgorithm(): String = \"mine\"\nval provider = 3\nfun f(): Int = MessageDigest.getInstance(\"MD5\").run { provider }", "the member 'provider' of java.security.MessageDigest")]
  [TestCase("fun f(): String = buildString { Box(1).run { append(\"s\") } }", "a String where an Int is expected")]
  [TestCase("fun f(): String = buildString { val g: Box.() -> Int = { append(\"i\"); n }; append(Box(5).g()) }", "a String where an Int is expected")]
  [TestCase("fun f(): String = \"abc\".run { length = 4; this }", "the assignment to 'length' of the receiver of the lambda")]
  [TestCase("fun f(): Int = Box(1).run { val o = object : G { override fun g() = n + 1 }; o.g() }", "an object expression that reads 'n' of the receiver around it")]
  [TestCase("fun f(): Int = Box(1).run { val o = object : G { override fun g() = this@run.n }; o.g() }", "an object expression that reads 'this@run' of the receiver around it")]
  [TestCase("fun f(): Int = File(\"a\").run { val o = object : G { override fun g() = name.length }; o.g() }", "an object expression that reads 'name' of the receiver around it")]
  [TestCase("fun some(): Box? = null\nfun f(): Int = some().run { n }", "run of a receiver that may be null")]
  [TestCase("fun f(): Int { val g = { 1 }; return g.run { invoke() } }", "whose lambda sees its receiver as this, is outside the imported subset: the members of its type are not known")]
  [TestCase("fun g(f: UShort.() -> Int): Int = f(1.toUShort())\nfun f(): Int = Box(1).run { g { 2 } }", "as its receiver inside another's is outside the imported subset")]
  public void WhatTheSubsetLacks_IsRefused(string source, string expected)
    => Assert.That(Refusal(source), Does.Contain(expected));

}
