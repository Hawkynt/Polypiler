using System;
using System.Linq;
using NUnit.Framework;
using Polypiler.Core.Frontends.Kotlin;
using Polypiler.Core.IR;
using Polypiler.Prototype.Testing;

namespace Polypiler.Tests.Frontends.Kotlin;

/// <summary>
/// Observed, vetoable and own delegated properties in the Kotlin frontend (#2566), and the computed
/// <c>var</c> without a backing field they are written out to: what a snippet computes in the
/// interpreter, and what stays refused with the code of its family. The fixture <c>Delegates.kt</c>
/// holds the behavior against <c>kotlinc</c>.
/// </summary>
[TestFixture]
public sealed class KotlinObservedDelegatesTests {

  private const string Imports = "import kotlin.properties.Delegates\nimport kotlin.reflect.KProperty\n";

  private const string Own = "class Own(var v: Int) {\n  operator fun getValue(thisRef: Any?, property: KProperty<*>): Int = v + property.name.length\n  operator fun setValue(thisRef: Any?, property: KProperty<*>, value: Int) { v = value * 2 }\n}\n";

  private static IrModule Import(string source) {
    var result = KotlinFrontend.Import("Snippet.kt", Imports + source);
    return result.Module ?? throw new InvalidOperationException(string.Join(Environment.NewLine, result.Diagnostics));
  }

  private static string Run(string source, int a) => PrototypeFixture.InterpretedOutcome(Import(source), new PrototypeCall("f", [a]));

  // The feature's scenario; observable after the store, vetoable before it and keeping the old value on
  // false, the property's name, a compound assignment; an own delegate of the file, of an object and of
  // a class; a delegated property read before any write; the lambda given in parentheses.
  [TestCase("var log = 0\nvar x: Int by Delegates.observable(1) { _, old, new -> log = old * 10 + new }\nfun f(a: Int): Int { x = 5; return log }", 0, "15")]
  [TestCase("var log = 0\nvar x: Int by Delegates.observable(1) { _, _, _ -> log = x }\nfun f(a: Int): Int { x = a; return log }", 4, "4")]
  [TestCase("var x: Int by Delegates.vetoable(1) { _, old, new -> new > old }\nfun f(a: Int): Int { x = a; return x }", 3, "3")]
  [TestCase("var x: Int by Delegates.vetoable(1) { _, old, new -> new > old }\nfun f(a: Int): Int { x = a; return x }", -2, "1")]
  [TestCase("var log = 0\nvar x: Int by Delegates.vetoable(1) { _, _, new ->\n  log++\n  new > 0\n}\nfun f(a: Int): Int { x = a; return log * 100 + x }", -2, "101")]
  [TestCase("var seen = \"\"\nvar x: Int by Delegates.observable(0) { p, _, new -> seen = p.name + new }\nfun f(a: Int): Int { x = a; return seen.length }", 31, "3")]
  [TestCase("var x: Int by Delegates.observable(2) { _, _, _ -> }\nfun f(a: Int): Int { x += a; x *= 2; return x }", 3, "10")]
  [TestCase("var x: Int by Delegates.observable(7, { _, _, _ -> })\nfun f(a: Int): Int = x + a", 1, "8")]
  [TestCase(Own + "var xy: Int by Own(1)\nfun f(a: Int): Int { val before = xy; xy = a; return before * 100 + xy }", 3, "308")]
  [TestCase(Own + "object S {\n  var n: Int by Own(0)\n  val m: Int by Own(4)\n}\nfun f(a: Int): Int { S.n = a; return S.n * 10 + S.m }", 3, "75")]
  [TestCase(Own + "class C(k: Int) {\n  val own: Int by Own(k)\n  var level: Int by Delegates.vetoable(0) { _, _, new -> new >= 0 }\n}\nfun f(a: Int): Int { val c = C(a); val first = c.level; c.level = a; return c.own * 100 + c.level * 10 + first }", 3, "630")]
  [TestCase(Own + "class C(k: Int) {\n  var level: Int by Delegates.vetoable(0) { _, _, new -> new >= 0 }\n}\nfun f(a: Int): Int { val c = C(a); c.level = a; return c.level }", -3, "0")]
  [TestCase("object S {\n  var hits = 0\n  var n: Int by Delegates.observable(0) { _, o, w -> hits += w - o }\n}\nfun f(a: Int): Int { S.n = a; S.n = a + 2; return S.hits }", 3, "5")]
  [TestCase("class C {\n  var log = 0\n  var n: Int by Delegates.observable(0) { _, _, w -> log = w * 3 }\n  fun set(a: Int) { n = a }\n}\nfun f(a: Int): Int { val c = C(); c.set(a); return c.log + c.n }", 2, "8")]
  public void Delegates_HaveKotlinsMeaning(string source, int a, string expected)
    => Assert.That(Run(source, a), Is.EqualTo(expected));

  // A var of a declared type with a getter and a setter and no backing field, as written by hand.
  [TestCase("var store = 0\nvar x: Int\n  get() = store + 1\n  set(v) { store = v * 3 }\nfun f(a: Int): Int { x = a; return x }", 2, "7")]
  [TestCase("object O {\n  var store = 0\n  var x: Int\n    get() = store\n    set(value) { store = value - 1 }\n}\nfun f(a: Int): Int { O.x = a; return O.x }", 2, "1")]
  [TestCase("class C {\n  var store = 0\n  var x: Int\n    get() = store * 2\n    set(value) { store = value }\n}\nfun f(a: Int): Int { val c = C(); c.x = a; c.x += 1; return c.x }", 2, "10")]
  public void ComputedVars_HaveKotlinsMeaning(string source, int a, string expected)
    => Assert.That(Run(source, a), Is.EqualTo(expected));

  // The class of the property's name is declared once where something takes it, and not where the file has one of its own.
  [Test]
  public void ThePropertysClass_IsDeclaredWhereTaken_AndOnlyThen() {
    static int Holders(IrModule module) => module.Types.OfType<IrClassType>().Count(type => type.Name == "KProperty");
    Assert.That(Holders(Import("var x: Int by Delegates.observable(0) { _, _, _ -> }\nfun f(a: Int): Int = x")), Is.Zero);
    Assert.That(Holders(Import("var x: Int by Delegates.observable(0) { p, _, _ -> }\nfun f(a: Int): Int = x")), Is.EqualTo(1));
    Assert.That(Holders(Import(Own + "var y: Int by Own(0)\nvar z: Int by Own(1)\nfun f(a: Int): Int = y + z")), Is.EqualTo(1));
    Assert.That(Holders(Import("object Names {\n  class KProperty(val name: String)\n}\nvar x: Int by Delegates.observable(0) { p, _, _ -> }\nfun f(a: Int): Int = x + a")), Is.EqualTo(1), "a class nested in another is not the one the name means");
    var own = Import("class KProperty(val name: String) {\n  val size = name.length * 2\n}\nvar log = 0\nvar x: Int by Delegates.observable(0) { p, _, _ -> log = p.size }\nfun f(a: Int): Int { x = a; return log }");
    Assert.That((Holders(own), PrototypeFixture.InterpretedOutcome(own, new PrototypeCall("f", [1]))), Is.EqualTo((1, "2")), "the file's own class of the name is the one it takes");
  }

  // A delegate class whose operator functions are kept as they are: getValue of another arity, a plain function of the name.
  [Test]
  public void OtherFunctionsOfADelegateClass_AreKept()
    => Assert.That(Run("class Own(var v: Int) {\n  operator fun getValue(thisRef: Any?, property: KProperty<*>): Int = v\n  fun getValue(): Int = v * 10\n  fun setValue(a: Int, b: Int, c: Int) { v = a + b + c }\n}\nval x: Int by Own(2)\nfun f(a: Int): Int = x + a + Own(1).getValue()", 1), Is.EqualTo("13"));

  [TestCase("class C(val m: Map<String, Int>) {\n  val x: Int by m\n}", "PLY1640")]
  [TestCase("interface I {\n  fun g(): Int\n}\nclass C(d: I) : I by d", "PLY1640")]
  [TestCase("val x: Int by Delegates.observable(0) { _, _, _ -> }", "PLY1640")]
  [TestCase("var x by Delegates.observable(0) { _, _, _ -> }", "PLY1640")]
  [TestCase("var x: Int by Delegates.observable(0)", "PLY1640")]
  [TestCase("var x: Int by Delegates.observable(0) { _, new -> }", "PLY1640")]
  [TestCase("var x: Int by Delegates.observable(0) { _, _, new -> return@observable }", "PLY1640")]
  [TestCase("var x: Int by Delegates.vetoable(0) { _, _, _ -> }", "PLY1640")]
  [TestCase("class Own {\n  operator fun getValue(thisRef: Any?, property: KProperty<*>): Int = if (thisRef == null) 0 else 1\n}\nval x: Int by Own()", "PLY1640")]
  [TestCase("class Own {\n  operator fun getValue(property: KProperty<*>): Int = 0\n}\nval x: Int by Own()", "PLY1640")]
  [TestCase(Own + "var x by Own(1)", "PLY1640")]
  [TestCase("class Other(val v: Int)\nval x: Int by Other(1)", "PLY1640")]
  [TestCase("var x: Int\n  get() = 1\n  set(v) { }\nval y = 2\nfun f(a: Int): Int {\n  y = a\n  return y\n}", "PLY1630")]
  [TestCase("class C {\n  val store = 0\n  val x: Int\n    get() = store\n}\nfun f(a: Int): Int {\n  val c = C()\n  c.x = a\n  return 0\n}", "PLY1630")]
  public void OutsideTheSubset_IsRefused(string source, string code) {
    var result = KotlinFrontend.Import("Snippet.kt", Imports + source);
    Assert.Multiple(() => {
      Assert.That(result.Module, Is.Null);
      Assert.That(result.Diagnostics.Select(diagnostic => diagnostic.Code), Does.Contain(code), string.Join(Environment.NewLine, result.Diagnostics));
    });
  }

}
