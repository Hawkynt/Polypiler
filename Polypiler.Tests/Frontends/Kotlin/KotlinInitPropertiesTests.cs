using System;
using System.Linq;
using NUnit.Framework;
using Polypiler.Core.Frontends.Kotlin;
using Polypiler.Core.IR;
using Polypiler.Prototype.Testing;

namespace Polypiler.Tests.Frontends.Kotlin;

/// <summary>
/// Properties of a class assigned in its <c>init</c> blocks in the Kotlin frontend (#2555): what a
/// snippet computes in the interpreter, and what is refused. The fixture <c>Classes.kt</c> holds the
/// behavior against <c>kotlinc</c>.
/// </summary>
[TestFixture]
public sealed class KotlinInitPropertiesTests {

  private static IrModule Import(string source) {
    var result = KotlinFrontend.Import("Snippet.kt", source);
    return result.Module ?? throw new InvalidOperationException(string.Join(Environment.NewLine, result.Diagnostics));
  }

  private static string Run(string source, params object[] arguments)
    => PrototypeFixture.InterpretedOutcome(Import(source), new PrototypeCall("f", arguments));

  // A val and a var assigned in init, by name and through this, on each branch of an if; read by a
  // method and from outside; two init blocks in order with an initializer between; a private one.
  [TestCase("class C(w: Int) {\n  val half: Int\n  init {\n    half = w / 2\n  }\n}\nfun f(a: Int): Int = C(a).half", 9, "4")]
  [TestCase("class C(w: Int) {\n  var n: Int\n  init {\n    this.n = w + 1\n  }\n  fun bump(): Int {\n    n += 10\n    return n\n  }\n}\nfun f(a: Int): Int = C(a).bump()", 1, "12")]
  [TestCase("class C(w: Int) {\n  private val step: Int\n  val out: Int\n  init {\n    if (w > 10) {\n      step = 2\n      out = w / 2\n    } else {\n      step = 1\n      out = w\n    }\n  }\n  fun steps(): Int = out * 100 + step\n}\nfun f(a: Int): Int = C(a).steps()", 20, "1002")]
  [TestCase("class C(w: Int) {\n  private val step: Int\n  val out: Int\n  init {\n    if (w > 10) {\n      step = 2\n      out = w / 2\n    } else {\n      step = 1\n      out = w\n    }\n  }\n  fun steps(): Int = out * 100 + step\n}\nfun f(a: Int): Int = C(a).steps()", 5, "501")]
  [TestCase("class C(w: Int) {\n  val a: Int\n  init {\n    a = w\n  }\n  val b = a * 2\n  val c: Int\n  init {\n    c = b + a\n  }\n}\nfun f(a: Int): Int = C(a).c", 3, "9")]
  [TestCase("class C(val w: Int) {\n  val area: Long\n  init {\n    val side = w.toLong()\n    area = side * side\n  }\n}\nfun f(a: Int): Long = C(a).area + C(a + 1).area", 2, "13")]
  public void PropertiesAssignedInInit_HaveKotlinsMeaning(string source, int a, string expected)
    => Assert.That(Run(source, a), Is.EqualTo(expected));

  // Only the constructor stores a val of init: a method that assigns it, a function outside, an init
  // of another class, and a val with neither an initializer nor an init that assigns it.
  [TestCase("class C(w: Int) {\n  val n: Int\n  init {\n    n = w\n  }\n  fun reset() {\n    n = 0\n  }\n}", "PLY1630")]
  [TestCase("class C(w: Int) {\n  val n: Int\n  init {\n    n = w\n  }\n}\nfun f(c: C) {\n  c.n = 1\n}", "PLY1630")]
  [TestCase("class C {\n  val n: Int\n}", "PLY1630")]
  [TestCase("class C {\n  val n: Int\n  init {\n    n += 1\n  }\n}", "PLY1630")]
  [TestCase("class C(w: Int) {\n  val n\n  init {\n    n = w\n  }\n}", "PLY1630")]
  public void OutsideTheSubset_IsRefused(string source, string code) {
    var result = KotlinFrontend.Import("Snippet.kt", source);
    Assert.Multiple(() => {
      Assert.That(result.Module, Is.Null);
      Assert.That(result.Diagnostics.Select(diagnostic => diagnostic.Code), Does.Contain(code), string.Join(Environment.NewLine, result.Diagnostics));
    });
  }

}
