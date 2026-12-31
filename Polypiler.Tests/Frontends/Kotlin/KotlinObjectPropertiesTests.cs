using System;
using System.Linq;
using NUnit.Framework;
using Polypiler.Backends.Testing;
using Polypiler.Core.Backends.CSharp;
using Polypiler.Core.Frontends.Kotlin;
using Polypiler.Core.IR;
using Polypiler.Prototype.Testing;

namespace Polypiler.Tests.Frontends.Kotlin;

/// <summary>
/// Object expressions as the values of properties (#3383) beyond the fixture <c>ObjectProperties.kt</c>, which holds the cases of the
/// issue against <c>kotlinc</c>. The expected text is what kotlinc 2.4.21 on JDK 27 printed for the same code.
/// </summary>
[TestFixture]
public sealed class KotlinObjectPropertiesTests {

  // A plain parameter of the constructor before the property of its name; an abstract class whose object calls what a subclass gives;
  // an object in an object; a member of the object before that of the class around; a lambda in the object that writes the class; an
  // object in a lambda, in an init block and in a method; the constants of a companion; a private list of an object.
  private const string Source = """"
    interface L { fun on(x: Int): Int }
    interface Named { val name: String }
    class E2(size: Int) { val size = size + 1; val l = object : L { override fun on(x: Int): Int = size } }
    abstract class Ab(val q: Int) { var hits = 0; val l = object : L { override fun on(x: Int): Int { hits++; return x * q + hits + more() } }; abstract fun more(): Int }
    class Sub : Ab(3) { override fun more(): Int = hits * 100; fun h(): Int = hits }
    class Nest(val z: Int) { var w = 1; val l = object : L { val own = z + 1; override fun on(x: Int): Int { val inner = object : L { override fun on(x: Int): Int = own + x }; return inner.on(x) + w } } }
    class Hide(val name: String) { val n: Named = object : Named { override val name = "in" + this@Hide.name }; fun f(x: Int): Int = x; val l = object : L { fun f(x: Int): Int = -x; override fun on(x: Int): Int = f(x) + this@Hide.f(x * 3) } }
    class Lam(val z: Int) { var t = 0; val l = object : L { override fun on(x: Int): Int { listOf(1, 2).forEach { t += it * z }; return t } }
      fun f(x: Int): Int = listOf(x).map { y -> object : L { override fun on(x: Int): Int = x + z }.on(y) }[0]
      val m: L; init { val d = z * 2; m = object : L { override fun on(x: Int): Int = x + d + t } } 
      fun make(a: Int): L = object : L { override fun on(x: Int): Int { t = a + x; return t } } }
    class Dflt(val a: Int = 5) { val l = object : L { override fun on(x: Int): Int = x + a + Dflt.K + k0 }; companion object { const val K = 100; val k0 = 1000 } }
    object Reg { private val items = mutableListOf<Int>(); val l = object : L { override fun on(x: Int): Int { items.add(x); return items.size } }; fun all() = items.toString() }
    fun k(): String { val s = Sub(); val n = Nest(5); val h = Hide("o"); val la = Lam(3)
      val o = mutableListOf<String>("${E2(20).l.on(0)}", "${s.l.on(2)}", "${s.l.on(2)}", "${s.h()}", "${n.l.on(1)}")
      n.w = 7; o.add("${n.l.on(1)}"); o.add("${h.n.name}"); o.add("${h.l.on(2)}"); o.add("${la.l.on(0)}"); o.add("${la.f(4)}"); o.add("${la.m.on(1)}"); o.add("${la.make(8).on(1)}"); o.add("${la.t}"); o.add("${Dflt().l.on(1)}"); Reg.l.on(4); o.add("${Reg.l.on(9)}"); o.add("${Reg.all()}")
      return o.joinToString(" ") }
    """";

  [Test]
  public void ObjectsInProperties_ReachWhatIsAroundThem_AsUnderKotlinc() {
    var result = KotlinFrontend.Import("Snippet.kt", Source);
    var module = result.Module ?? throw new InvalidOperationException(string.Join(Environment.NewLine, result.Diagnostics));
    var text = LegalizedCSharp.Emit(module, CSharpProfile.Default)[0].Content;
    const string Expected = "20 107 208 2 8 14 ino 4 9 7 16 9 9 1106 2 [4, 9]";
    Assert.Multiple(() => {
      Assert.That(IrInterpreter.Instantiate(module).Call("k", []), Is.EqualTo(Expected));
      Assert.That(GeneratedCSharp.Compile(text, false).Method("k").Invoke(null, []), Is.EqualTo(Expected), text);
    });
  }

  // The object of the property has none of its own state yet when its base class takes a member of the class around, a plain parameter and a constant.
  private const string BaseArguments = """
    open class Base(val k: Int, val s: String) { open fun v() = "$s$k" }
    class M(val b: Int, var c: Int, d: Int) {
      private val own = 40
      val p: Base = object : Base(b + own, "p" + d) { override fun v() = super.v() + c }
      fun make(z: Int): Base = object : Base(own + z, "m") { override fun v() = super.v() + b }
    }
    fun k(): String { val m = M(1, 2, 3); m.c = 8; return m.p.v() + "|" + m.make(5).v() }
    """;

  [Test]
  public void AnObjectWithABaseClass_GivesItMembersOfTheClassAround() {
    var result = KotlinFrontend.Import("Snippet.kt", BaseArguments);
    var module = result.Module ?? throw new InvalidOperationException(string.Join(Environment.NewLine, result.Diagnostics));
    var text = LegalizedCSharp.Emit(module, CSharpProfile.Default)[0].Content;
    Assert.Multiple(() => {
      Assert.That(IrInterpreter.Instantiate(module).Call("k", []), Is.EqualTo("p3418|m451"));
      Assert.That(GeneratedCSharp.Compile(text, false).Method("k").Invoke(null, []), Is.EqualTo("p3418|m451"), text);
    });
  }

  private const string L = "interface L { fun on(x: Int): Int }\n";

  /// <summary>What stays outside is refused for what it is: a supertype of the JDK, no supertype, a member left out, the receiver of an extension, a generic class.</summary>
  [TestCase("class C { val s = object : java.io.FilterInputStream(null) { } }", "the type 'java.io.FilterInputStream' is outside the imported subset")]
  [TestCase("val s = object : java.io.FilterInputStream(null) { }", "the type 'java.io.FilterInputStream' is outside the imported subset")]
  [TestCase("val o = object { val x = 1 }\nfun f(): Int = o.x", "an object expression without a supertype")]
  [TestCase(L + "class C { val l = object : L { } }", "does not implement 'on' of 'L'")]
  [TestCase(L + "class R(val z: Int)\nclass C { fun R.e(): L = object : L { override fun on(x: Int): Int = z } }", "reads 'z' of the receiver around it")]
  [TestCase(L + "class G<T>(val v: T) { val l = object : L { override fun on(x: Int): Int = x } }\nfun f(): Int = G(1).l.on(1)", "an object expression in the generic class 'G'")]
  public void OutsideTheSubset_IsRefusedByName(string source, string named) {
    var result = KotlinFrontend.Import("Snippet.kt", source);
    Assert.That(result.Module, Is.Null);
    Assert.That(result.Diagnostics.Select(diagnostic => diagnostic.ToString()), Has.Some.Contains("PLY1640").And.Some.Contains(named));
  }

}
