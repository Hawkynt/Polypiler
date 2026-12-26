using System;
using System.Linq;
using System.Reflection;
using NUnit.Framework;
using Polypiler.Backends.Testing;
using Polypiler.Core.Backends.CSharp;
using Polypiler.Core.Backends.JavaScript;
using Polypiler.Core.Frontends.Kotlin;
using Polypiler.Core.IR;
using Polypiler.Prototype.Testing;

namespace Polypiler.Tests.Frontends.Kotlin;

/// <summary>
/// <c>HashMap</c> and <c>HashSet</c> in the JVM's order (#2777): the IR's <see cref="MapOrder.JavaHash"/>,
/// kept by the interpreter and the C# backend. The outcomes are those of <c>kotlinc</c> 2.4.21 on
/// Temurin 27; the fixture <c>JavaHashOrder.kt</c> holds the order against them at more keys.
/// </summary>
[TestFixture]
public sealed class KotlinJavaHashTests {

  private const string Declarations = "enum class Color { RED, GREEN, BLUE }\nclass Plain(val n: Int)\ndata class Key(val n: Int)\n";

  private static IrModule Import(string source) {
    var result = KotlinFrontend.Import("Snippet.kt", Declarations + source);
    return result.Module ?? throw new InvalidOperationException(string.Join(Environment.NewLine, result.Diagnostics));
  }

  private static string Run(string source, int a) => PrototypeFixture.InterpretedOutcome(Import(source), new PrototypeCall("f", [a]));

  private static GeneratedCSharp CSharp(string source, string profile) {
    var parsed = CSharpProfile.Parse(profile);
    var text = LegalizedCSharp.Emit(Import(source), parsed)[0].Content;
    Assert.That(GeneratedCSharp.ComplaintsFor(text, parsed.Name, parsed.LanguageVersionName), Is.Empty, text);
    return GeneratedCSharp.Compile(text, false);
  }

  private static string Compiled(string source, int a, string profile) => CSharp(source, profile).Outcome(new PrototypeCall("f", [a]));

  private const string Strings = "fun f(a: Int): String { val m = HashMap<String, Int>(); for (i in 0 until 12 + a) m[\"k$i\"] = i; var t = \"\"; for (k in m.keys) t += \"$k,\"; return t }";
  private const string Zero = "fun f(a: Int): String { val m = HashMap<Int, Int>(0); m[17 + a] = 1; m[1] = 2; m[33] = 3; var t = \"\"; for (k in m.keys) t += \"$k,\"; return t }";
  private const string Small = "fun f(a: Int): String { val m = HashMap<Int, Int>(16); for (k in 0..9) m[k * 64 + a] = k; var t = \"\"; for (k in m.keys) t += \"$k,\"; return t }";
  private const string Longs = "fun f(a: Int): String { val s = hashSetOf(5000000000L + a, -1L, 7L, 1L shl 40); var t = \"\"; for (k in s) t += \"$k,\"; return t }";
  private const string Booleans = "fun f(a: Int): String { val m = hashMapOf(true to a, false to 2); var t = \"\"; for (k in m.keys) t += \"$k,\"; return t }";
  private const string Cleared = "fun f(a: Int): String { val m = HashMap<Int, Int>(2); for (k in 0..20) m[k] = k; m.clear(); m[31 + a] = 0; m[1] = 1; var t = \"\"; for (k in m.keys) t += \"$k,\"; return t }";

  // Strings at the resize from 16 to 32 (12 and 13 keys) and past it; a capacity of 0; a bucket of ten keys in a small table; longs, truth values; clear keeping the table.
  [TestCase(Strings, 0, "k0,k1,k2,k3,k4,k5,k11,k6,k10,k7,k8,k9,")]
  [TestCase(Strings, 1, "k0,k1,k2,k3,k4,k5,k11,k6,k10,k7,k8,k12,k9,")]
  [TestCase(Strings, 3, "k0,k1,k2,k3,k4,k5,k11,k6,k10,k7,k13,k8,k12,k9,k14,")]
  [TestCase(Zero, 0, "17,1,33,")]
  [TestCase(Zero, 1, "1,33,18,")]
  [TestCase(Zero, 3, "20,1,33,")]
  [TestCase(Small, 0, "0,64,128,192,256,320,384,448,512,576,")]
  [TestCase(Small, 3, "3,67,131,195,259,323,387,451,515,579,")]
  [TestCase(Longs, 0, "-1,1099511627776,5000000000,7,")]
  [TestCase(Longs, 3, "-1,1099511627776,5000000003,7,")]
  [TestCase(Booleans, 0, "false,true,")]
  [TestCase(Cleared, 0, "1,31,")]
  [TestCase(Cleared, 1, "32,1,")]
  [TestCase(Cleared, 3, "1,34,")]
  public void TheOrder_IsTheJvms(string source, int a, string expected) {
    Assert.Multiple(() => {
      Assert.That(Run(source, a), Is.EqualTo(expected));
      Assert.That(Compiled(source, a, "net2.0"), Is.EqualTo(expected));
    });
  }

  /// <summary>The C# of the newest profile keeps the order too, through the same nested class.</summary>
  [Test]
  public void TheNewestProfile_KeepsTheOrder()
    => Assert.That(Compiled(Strings, 1, "net10.0"), Is.EqualTo("k0,k1,k2,k3,k4,k5,k11,k6,k10,k7,k8,k12,k9,"));

  /// <summary>An eleventh key in one bucket of a table of 64 would make it a tree of another order: a trap in the interpreter, NotSupportedException in C#.</summary>
  [Test]
  public void ATreeBin_Traps() {
    const string Source = "fun f(a: Int): Int { val m = HashMap<Int, Int>(16); for (k in 0..10) m[k * 64 + a] = k; var t = 0; for (k in m.keys) t += k; return t }";
    Assert.That(Run(Source, 0), Is.EqualTo(PrototypeFixture.Trap(IrTrap.UnsupportedOperation)));
    var method = CSharp(Source, "net2.0").Method("f");
    var thrown = Assert.Throws<TargetInvocationException>(() => method.Invoke(null, [0]));
    Assert.That(thrown!.InnerException, Is.TypeOf<NotSupportedException>());
  }

  /// <summary>A negative initial capacity, which Java refuses with IllegalArgumentException.</summary>
  [Test]
  public void ANegativeCapacity_Traps() {
    const string Source = "fun f(a: Int): Int { val m = HashMap<Int, Int>(a - 1); m[a] = 1; var t = 0; for (k in m.keys) t += 1; return t }";
    Assert.Multiple(() => {
      Assert.That(Run(Source, 1), Is.EqualTo("1"));
      Assert.That(Run(Source, 0), Is.EqualTo(PrototypeFixture.Trap(IrTrap.ArgumentOutOfRange)));
    });
  }

  /// <summary>Enum keys and keys of a class without hashCode are hashed by their identity: the order of insertion, one the JVM may give.</summary>
  [TestCase("fun f(a: Int): Int { val m = HashMap<Color, Int>(); m[Color.BLUE] = a; m[Color.RED] = 1; m[Color.GREEN] = 2; var t = m.size; for (v in m.values) t += v; return t }", 3, "9")]
  [TestCase("fun f(a: Int): Int { val s = HashSet<Plain>(); s.add(Plain(a)); s.add(Plain(2)); var t = 0; for (p in s) t += p.n; return t }", 3, "5")]
  public void IdentityHashedKeys_KeepTheOrderOfInsertion(string source, int a, string expected) {
    var module = Import(source);
    Assert.Multiple(() => {
      Assert.That(IrCollections.JavaHashed(module), Is.Empty);
      Assert.That(module.Caveats, Is.EqualTo(new[] { KotlinFrontend.IdentityHashOrder }));
      Assert.That(PrototypeFixture.InterpretedOutcome(module, new PrototypeCall("f", [a])), Is.EqualTo(expected));
    });
  }

  /// <summary>The JVM's order of hashes it has, and a HashMap of enum keys whose order nothing reads, say nothing of identity hashes.</summary>
  [TestCase("fun f(a: Int): Int { val m = HashMap<Int, Int>(); m[a] = 1; var t = 0; for (k in m.keys) t += k; return t }")]
  [TestCase("fun f(a: Int): Int { val m = HashMap<Color, Int>(); m[Color.RED] = a; return m.size }")]
  public void OtherOrders_HaveNoCaveat(string source)
    => Assert.That(Import(source).Caveats, Is.Empty);

  // Keys with a hashCode of their own the IR has no Java hash for; a load factor; a copy of a collection.
  [TestCase("fun f(a: Int): Int { val m = HashMap<Key, Int>(); m[Key(a)] = 1; var t = 0; for (k in m.keys) t += 1; return t }", "hashCode")]
  [TestCase("fun f(a: Int): Int { val s = hashSetOf(1.5, a.toDouble()); var t = 0; for (k in s) t += 1; return t }", "hashCode")]
  [TestCase("fun f(a: Int): Int { val m = HashMap<Pair<Int, Int>, Int>(); m[a to 1] = 1; var t = 0; for (k in m.keys) t += 1; return t }", "hashCode")]
  [TestCase("fun f(a: Int): Int { val s = HashSet<Char>(); s.add('a'); var t = 0; for (k in s) t += 1; return t }", "Char")]
  [TestCase("fun f(a: Int): Int { val m = HashMap<Int, Int>(16, 0.5f); m[a] = 1; var t = 0; for (k in m.keys) t += 1; return t }", "load factor")]
  [TestCase("fun f(a: Int): Int { val s = HashSet<Int>(listOf(a, 2)); var t = 0; for (k in s) t += 1; return t }", "copy")]
  public void WhatTheOrderCannotKeep_IsRefused(string source, string named) {
    var result = KotlinFrontend.Import("Snippet.kt", Declarations + source);
    Assert.Multiple(() => {
      Assert.That(result.Module, Is.Null);
      Assert.That(result.Diagnostics.Select(diagnostic => diagnostic.Message), Has.Some.Contains(named), string.Join(Environment.NewLine, result.Diagnostics));
    });
  }

  /// <summary>Every backend but C# refuses the order, naming the function; the IR says which functions, classes and globals hold it.</summary>
  [Test]
  public void TheJavaScriptBackend_RefusesTheOrder() {
    var module = Import(Strings);
    Assert.Multiple(() => {
      Assert.That(IrCollections.JavaHashed(module), Does.Contain("f"));
      Assert.That(JavaScriptEmitter.Check(module, JavaScriptProfile.Default).Select(diagnostic => diagnostic.Message + " " + diagnostic.Cause), Has.Some.Contains("JVM's order").And.Some.Contains("f"));
      Assert.Throws<ArgumentNullException>(() => IrCollections.JavaHashed(null!));
    });
  }

  /// <summary>A class field and a global of the order count, as does a map of such maps.</summary>
  [Test]
  public void JavaHashed_NamesClassesAndGlobals() {
    var module = Import("class Holder { val m = HashMap<String, Int>() }\nval table = HashMap<String, HashSet<Int>>()\nfun f(a: Int): Int { val h = Holder(); h.m[\"x\"] = a; for ((k, v) in h.m) table[k] = hashSetOf(v); var t = 0; for (k in table.keys) t += 1; return t }");
    Assert.Multiple(() => {
      Assert.That(IrCollections.JavaHashed(module), Does.Contain("Holder").And.Contain("table").And.Contain("f"));
      Assert.That(IrCollections.IsJavaHashed(IrType.List(IrType.Set(IrType.I32, MapOrder.JavaHash))), Is.True);
      Assert.That(IrCollections.IsJavaHashed(IrType.Map(IrType.I32, IrType.I32, MapOrder.Insertion)), Is.False);
      Assert.That(IrCollections.HasJavaHash(IrType.F64), Is.False);
      Assert.That(IrCollections.HasJavaHash(IrType.I64), Is.True);
      Assert.That(IrCollections.HasJavaHash(IrType.Bool), Is.True);
    });
  }
}
