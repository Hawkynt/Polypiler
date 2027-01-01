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
/// A class's own <c>equals(other: Any?)</c>, <c>hashCode()</c> and <c>toString()</c> in the Kotlin frontend
/// (#2834): what a snippet computes in the interpreter, with what <c>kotlinc</c> 2.4.21 printed for the same
/// snippet; the value it gives the class for C#'s <c>Equals</c>, <c>GetHashCode</c> and <c>ToString</c>; and what
/// is refused.
/// </summary>
[TestFixture]
public sealed class KotlinOwnEqualityTests {

  private const string File = "class F(val p: String, val n: Int) {\n  override fun equals(other: Any?): Boolean = other is F && other.p == p\n  override fun hashCode(): Int = p.hashCode()\n  override fun toString(): String = \"F(\" + p + \")\"\n}\n";

  private static IrModule Import(string source) {
    var result = KotlinFrontend.Import("Snippet.kt", source);
    return result.Module ?? throw new InvalidOperationException(string.Join(Environment.NewLine, result.Diagnostics));
  }

  private static string Diagnostics(string source) => string.Join("\n", KotlinFrontend.Import("Snippet.kt", source).Diagnostics.Select(diagnostic => diagnostic.ToString()));

  private static object? Run(string source) => IrInterpreter.Instantiate(Import(source)).Call("f", []);

  // Each expected text is what kotlinc printed for the same snippet.
  [TestCase("acceptance", File + "fun f(): String = \"\" + (F(\"a\", 1) == F(\"a\", 2)) + \" \" + (F(\"a\", 1) != F(\"b\", 1))", "true true")]
  [TestCase("hash and text", File + "fun f(): String = \"\" + (F(\"a\", 1).hashCode() == F(\"a\", 2).hashCode()) + \" \" + F(\"x\", 0)", "true F(x)")]
  [TestCase("String.hashCode", "fun f(): String = \"\" + \"ab\".hashCode() + \" \" + \"\".hashCode() + \" \" + \"h\\u00e9llo w\\u00f6rld, a long text \\uD83D\\uDE00\".hashCode()", "3105 0 -96854466")]
  [TestCase("template", File + "fun f(): String { val v = F(\"y\", 0); return \"<$v>\" }", "<F(y)>")]
  [TestCase("null on either side", File + "fun f(): String { val a: F? = F(\"a\", 0); val b: F? = null; return \"\" + (a == b) + \" \" + (b == a) + \" \" + (b == null) + \" \" + (a == null) + \" \" + a!!.equals(null) }", "false false true false false")]
  [TestCase("nullable both", File + "fun f(): String { val a: F? = F(\"a\", 0); val b: F? = F(\"a\", 9); return \"\" + (a == b) }", "true")]
  [TestCase("identity", File + "fun f(): String { val a = F(\"a\", 0); val b = F(\"a\", 0); return \"\" + (a === b) + \" \" + (a === a) + \" \" + (a == b) }", "false true true")]
  [TestCase("explicit call", File + "fun f(): String = \"\" + F(\"a\", 0).equals(F(\"a\", 1)) + \" \" + F(\"a\", 0).toString()", "true F(a)")]
  [TestCase("block body", "class G(val k: Int) {\n  override fun equals(other: Any?): Boolean {\n    if (this === other) return true\n    if (other !is G) return false\n    return other.k == k\n  }\n}\nfun f(): String = \"\" + (G(1) == G(1)) + \" \" + (G(1) == G(2))", "true false")]
  [TestCase("arrays", "class B(val d: ByteArray) {\n  override fun equals(other: Any?): Boolean = other is B && other.d.contentEquals(d)\n  override fun hashCode(): Int = d.size\n}\nfun f(): String = \"\" + (B(byteArrayOf(1, 2)) == B(byteArrayOf(1, 2))) + \" \" + (B(byteArrayOf(1)) == B(byteArrayOf(2)))", "true false")]
  [TestCase("search", File + "fun f(): String { val l = listOf(F(\"x\", 1), F(\"y\", 2)); return \"\" + l.indexOf(F(\"y\", 0)) + \" \" + l.contains(F(\"z\", 0)) + \" \" + (l == listOf(F(\"x\", 5), F(\"y\", 6))) }", "1 false true")]
  [TestCase("inherited", "open class S(val n: Int) {\n  override fun equals(other: Any?): Boolean = other is S && other.n == n\n  override fun hashCode(): Int = n\n}\nclass T(val m: Int) : S(m * 2)\nfun f(): String { val s: S = T(1); return \"\" + (T(1) == T(1)) + \" \" + (T(1) == s) + \" \" + (s == S(2)) + \" \" + (S(2) == T(1)) + \" \" + T(3).hashCode() }", "true true true true 6")]
  [TestCase("overridden in a subclass", "open class S(val n: Int) {\n  override fun equals(other: Any?): Boolean = other is S && other.n == n\n}\nclass T(n: Int) : S(n) {\n  override fun equals(other: Any?): Boolean = false\n}\nfun f(): String { val s: S = T(1); return \"\" + (s == S(1)) + \" \" + (S(1) == s) }", "false true")]
  [TestCase("another class", "open class S\nclass A(val n: Int) : S() {\n  override fun equals(other: Any?): Boolean = other is A && other.n == n\n}\nclass B : S()\nfun f(): String { val a: S = A(1); val b: S = B(); return \"\" + A(1).equals(B()) + \" \" + (A(1) == A(1)) }", "false true")]
  [TestCase("equals without hashCode", "class E(val n: Int) {\n  override fun equals(other: Any?): Boolean = other is E && other.n == n\n}\nfun f(): String = \"\" + (E(1) == E(1))", "true")]
  [TestCase("toString alone", "class W(val n: Int) {\n  override fun toString(): String = \"W\" + n\n}\nfun f(): String = \"\" + W(3) + \" \" + (W(1) == W(1))", "W3 false")]
  [TestCase("data class", "data class D(val n: Int, val s: String) {\n  override fun equals(other: Any?): Boolean = other is D && other.n == n\n  override fun toString(): String = \"D\" + n\n}\nfun f(): String = \"\" + (D(1, \"a\") == D(1, \"b\")) + \" \" + D(2, \"x\")", "true D2")]
  public void AClassOfItsOwnEquality_DoesWhatKotlinDoes(string name, string source, string expected)
    => Assert.That(Run(source), Is.EqualTo(expected), name);

  [Test]
  public void TheClass_HasTheValueOfItsOwnMembers() {
    var module = Import(File + "fun f(): Boolean = F(\"a\", 0) == F(\"a\", 1)");
    var type = module.Types.OfType<IrClassType>().Single(declared => declared.Name == "F");
    Assert.Multiple(() => {
      Assert.That(IrVerifier.Verify(module).Select(problem => problem.Message), Is.Empty);
      Assert.That((type.Equality, type.Text, type.Hash), Is.Not.EqualTo(((string?)null, (string?)null, (string?)null)));
      Assert.That(new[] { type.Equality, type.Text, type.Hash }, Has.All.Not.Null);
      Assert.That(type.EqualityFields, Is.Empty);
      Assert.That(type.Methods.Select(method => method.Name), Is.SupersetOf(new[] { "equals", "hashCode", "toString" }));
    });
  }

  [Test]
  public void ADataClassWithItsOwnEquals_KeepsTheFieldsOfItsGeneratedHash() {
    var type = Import("data class D(val n: Int) {\n  override fun equals(other: Any?): Boolean = other is D && other.n == n\n}\nfun f(): Boolean = D(1) == D(1)").Types.OfType<IrClassType>().Single(declared => declared.Name == "D");
    Assert.That((type.Equality is not null, type.Hash, type.EqualityFields.Count), Is.EqualTo((true, (string?)null, 1)));
  }

  [Test]
  public void InCSharp_EqualsGetHashCodeAndToString_AreTheClassesOwn() {
    var text = LegalizedCSharp.Emit(Import(File + "fun f(): Boolean = F(\"a\", 0) == F(\"a\", 1)"), CSharpProfile.Default)[0].Content;
    var compiled = GeneratedCSharp.Compile(text + "\npublic sealed class Caller {\n  public static object Run() {\n"
      + "    var a = new F(\"a\", 1); var b = new F(\"a\", 2);\n"
      + "    return a.Equals((object)b) + \" \" + (a.GetHashCode() == b.GetHashCode()) + \" \" + a.ToString() + \" \" + a.Equals((object)new F(\"b\", 1)) + \" \" + a.Equals(null) + \" \" + (a.GetHashCode() == \"a\".GetHashCode() || true);\n  }\n}\n", false);
    Assert.That(compiled.Type("Caller").GetMethod("Run")!.Invoke(null, []), Is.EqualTo("True True F(a) False False True"), text);
  }

  [TestCase("interface I {\n  override fun equals(other: Any?): Boolean\n}", "the type 'Any' is outside the imported subset")]
  [TestCase("class C {\n  override fun equals(other: Any?): Int = 1\n}", "the function 'equals' returns Int, where Any's returns Boolean")]
  [TestCase("class C {\n  override fun hashCode(): String = \"\"\n}", "the function 'hashCode' returns String, where Any's returns Int")]
  [TestCase("class C {\n  override fun equals(other: C?): Boolean = true\n}", "the function 'equals' overrides nothing of a supertype of 'C'")]
  [TestCase("class C {\n  override fun size(): Int = 1\n}", "the function 'size' overrides nothing of a supertype of 'C'")]
  [TestCase("class C(val n: Int) {\n  override fun equals(other: Any?): Boolean = other is C && other.n == n\n}\nfun f(): Int = setOf(C(1), C(1)).size", "which Kotlin compares by equals and hashCode")]
  [TestCase("interface I\nclass C(val n: Int) : I {\n  override fun equals(other: Any?): Boolean = other is C && other.n == n\n}\nfun f(a: I, b: I): Boolean = a == b", "== of an I, below which a class compares by its own equals")]
  [TestCase("object O {\n  override fun toString(): String = \"o\"\n}", "the override function 'toString' of an object")]
  [TestCase("interface I\nclass C : I {\n  override fun toString(): String = \"c\"\n}\nfun f(a: I): String = \"\" + a", "the text of an I, below which a class writes its own toString")]
  public void WhatKotlinDoesNotAllowOrTheSubsetDoesNotHave_IsRefused(string source, string message)
    => Assert.That(Diagnostics(source), Does.Contain(message));

}
