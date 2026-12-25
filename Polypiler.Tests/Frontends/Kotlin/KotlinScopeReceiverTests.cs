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
/// <c>run</c> and <c>apply</c> with a receiver (#3145): the receiver evaluated once, the lambda inlined with
/// it as <c>this</c>, a name or a call resolved among its members and extensions after the locals and
/// before the enclosing class and the file, innermost receiver first. The outcomes are those of
/// <c>kotlinc</c> 2.4.21.
/// </summary>
[TestFixture]
public sealed class KotlinScopeReceiverTests {

  private const string Prelude = "import java.security.MessageDigest\n\nvar log = \"\"\nclass Box(var n: Int) {\n  var tag = \"box\"\n  fun bump(by: Int): Int { n += by; return n }\n  fun show(): String = \"Box($n,$tag)\"\n}\nfun Box.twice(): Int = n * 2\nval shared = \"top\"\nfun bump(by: Int): Int = -by\nfun make(n: Int): Box { log += \"make$n \"; return Box(n) }\nclass Outer(val name: String) {\n  val n = 99\n  fun tagOf(): String = \"outer\"\n  fun go(): String {\n    val b = Box(1).apply { bump(10); tag = name + \"-\" + tagOf() + \"-\" + this@Outer.n }\n    val r = Box(2).run { n + this@Outer.n }\n    return \"${b.show()} $r\"\n  }\n}\nval top = 500\nclass Holder(var top: Int)\nfun build(f: Box.() -> Int): Int = f(Box(0))\n";

  private static IrModule Import(string source) {
    var result = KotlinFrontend.Import("Snippet.kt", Prelude + source);
    return result.Module ?? throw new InvalidOperationException(string.Join(Environment.NewLine, result.Diagnostics));
  }

  private static string Run(string source) => PrototypeFixture.InterpretedOutcome(Import(source), new PrototypeCall("f", []));

  // apply: a member called, a property assigned and read, the receiver the result, evaluated once.
  [TestCase("fun f(): String { val a = make(3).apply { bump(4); tag = \"t$n\" }; return \"${a.show()} $log\" }", "Box(7,t7) make3 ")]
  // run: the lambda's value; a member and an extension; this.
  [TestCase("fun f(): Int = Box(5).run { bump(1) + twice() }", "18")]
  [TestCase("fun f(): Int = Box(5).run { this.n * 10 }", "50")]
  // A local wins over a member of the receiver.
  [TestCase("fun f(): Int { val n = 1000; return Box(7).run { n } }", "1000")]
  // A member of the receiver wins over a function of the file of its name.
  [TestCase("fun f(): Int = Box(8).run { bump(2) }", "10")]
  [TestCase("fun f(): String = Box(9).apply { this.tag = shared }.tag", "top")]
  // The enclosing class: its members where the receiver has none, this@Outer, the receiver's n before the class's.
  [TestCase("fun f(): String = Outer(\"o\").go()", "Box(11,o-outer-99) 101")]
  // Nested receivers: the inner one first; a local of the outer lambda; a local of the function before both.
  [TestCase("fun f(): Int = Box(1).run { Box(2).run { bump(1) } }", "3")]
  [TestCase("fun f(): Int { val n = 1000; return Box(1).run { val outerN = this.n; Box(20).run { outerN + n } } }", "1001")]
  // Safe calls on null.
  [TestCase("fun f(): String { val maybe: Box? = null; return maybe?.apply { bump(1) }?.show() ?: \"null\" }", "null")]
  [TestCase("fun f(): Int { val maybe: Box? = null; return maybe?.run { n } ?: -1 }", "-1")]
  // A receiver of the library: a String, a MessageDigest as MediaDroyd's MediaControls has it.
  [TestCase("fun f(): Int = \"abc\".run { length * 2 }", "6")]
  [TestCase("fun f(): String { val h = MessageDigest.getInstance(\"SHA-1\").apply { update(byteArrayOf(97)); update(byteArrayOf(98, 99)) }.digest(); return \"${h.size} ${h[0]} ${h[19]}\" }", "20 -87 -99")]
  // A label return.
  [TestCase("fun f(): String = Box(4).run { if (n > 3) return@run \"big\"; \"small\" }", "big")]
  // The receiver is the value of the variable before the lambda changes it.
  [TestCase("fun f(): String { var v = Box(1); val w = v.apply { v = Box(50); bump(1) }; return \"${w.show()} ${v.show()}\" }", "Box(2,box) Box(50,box)")]
  // The inner receiver's n without a local of the name; safe calls on a value.
  [TestCase("fun f(): Int = Box(1).run { val outerN = this.n; Box(20).run { outerN + n } }", "21")]
  [TestCase("fun f(): Int { val m: Box? = Box(3); return m?.run { n * 2 } ?: -1 }", "6")]
  [TestCase("fun f(): String { val m: Box? = Box(3); return m?.apply { bump(1) }?.show() ?: \"null\" }", "Box(4,box)")]
  // Increments and compound assignments of the receiver's property; the value of n++.
  [TestCase("fun f(): String = Box(1).apply { n++; n += 5 }.show()", "Box(7,box)")]
  [TestCase("fun f(): String { val b = Box(1); val x = b.run { n++ }; return \"$x ${b.show()}\" }", "1 Box(2,box)")]
  // A Char receiver; a lambda value that captures the receiver.
  [TestCase("fun f(): Int = 'a'.run { code + 1 }", "98")]
  [TestCase("fun f(): String = Box(1).apply { val g = { bump(5) }; g(); g() }.show()", "Box(11,box)")]
  // A member of the receiver wins over a property of the file of its name; a local function wins over a member.
  [TestCase("fun f(): Int = Holder(3).run { top }", "3")]
  [TestCase("fun f(): Int { fun bump(by: Int) = 100 + by; return Box(1).run { bump(1) } }", "101")]
  public void TheReceiver_IsThisAsKotlincHasIt(string source, string expected)
    => Assert.That(Run(source), Is.EqualTo(expected));

  // The translation into C# runs as the interpreter.
  [Test]
  public void TheCSharp_RunsAsTheInterpreter() {
    var module = Import("fun f(): String { val a = make(3).apply { bump(4); tag = \"t$n\" }; val n = 1000; return \"${a.show()} \" + Box(5).run { bump(1) + twice() + n } + \" \" + Outer(\"o\").go() }");
    var compiled = GeneratedCSharp.Compile(LegalizedCSharp.Emit(module, CSharpProfile.Net100)[0].Content, false);
    Assert.That(compiled.Outcome(new PrototypeCall("f", [])), Is.EqualTo(PrototypeFixture.InterpretedOutcome(module, new PrototypeCall("f", []))));
  }

  private static string Refusal(string source) {
    var result = KotlinFrontend.Import("Snippet.kt", Prelude + source);
    Assert.That(result.Module, Is.Null);
    return string.Join(Environment.NewLine, result.Diagnostics.Select(diagnostic => diagnostic.Message));
  }

  // A lambda of parameters; this@apply, which names no class; a lambda with a receiver inside, where two receivers would be this; a name neither has.
  [TestCase("fun f(): Box = Box(1).apply { x -> bump(x) }", "the lambda of apply takes 0 parameters")]
  [TestCase("fun f(): Int = Box(1).run { this@run.n }", "'this@run' names no class whose instance the body has")]
  [TestCase("fun f(): Int = Box(1).run { build { n + 7 } }", "a lambda with a receiver inside run or apply, where both receivers would be this, is outside the imported subset")]
  [TestCase("fun f(): Int = Box(1).run { missing }", "the name 'missing' is not declared")]
  [TestCase("fun f(): Int = Box(1).run { missing(1) }", "the function 'missing' is not declared")]
  public void WhatTheSubsetLacks_IsRefused(string source, string expected)
    => Assert.That(Refusal(source), Does.Contain(expected));

}
