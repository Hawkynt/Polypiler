using System;
using System.Linq;
using System.Reflection;
using NUnit.Framework;
using Polypiler.Backends.Testing;
using Polypiler.Core.Backends.CSharp;
using Polypiler.Core.Frontends.Kotlin;
using Polypiler.Core.IR;
using Polypiler.Prototype.Testing;

namespace Polypiler.Tests.Frontends.Kotlin;

/// <summary>
/// Kotlin's data classes as values of C# (#2599): <c>Equals(object)</c>, <c>Equals(T)</c> and
/// <c>GetHashCode()</c> over the primary constructor's properties as Kotlin's <c>equals</c> compares
/// them, <c>ToString()</c> as Kotlin writes the object, <c>Pair</c> and <c>Triple</c> alike, a data
/// object's text its name, and <c>copy</c> callable from C# with any of its arguments left out. The
/// expected texts are what <c>kotlinc</c> 2.4.21 on JDK 27 printed for the same values.
/// </summary>
[TestFixture]
public sealed class KotlinCSharpDataClassesTests {

  private static IrModule Import(string source) {
    var result = KotlinFrontend.Import("Snippet.kt", source);
    return result.Module ?? throw new InvalidOperationException(string.Join(Environment.NewLine, result.Diagnostics));
  }

  private static string CSharp(string source, CSharpProfile? profile = null) => LegalizedCSharp.Emit(Import(source), profile ?? CSharpProfile.Default)[0].Content.ReplaceLineEndings("\n");

  /// <summary>What <c>Caller.Run()</c>, C# written beside the translation, returns.</summary>
  private static object? Called(string kotlin, string run) {
    var text = CSharp(kotlin) + "\npublic sealed class Caller {\n  public static object Run() {\n" + run + "\n  }\n}\n";
    return GeneratedCSharp.Compile(text, false).Type("Caller").GetMethod("Run")!.Invoke(null, []);
  }

  private const string Values = "data class Params(val strength: Float, val damping: Int)\ndata class W(val x: Double, val y: Double?)\ndata class P(val a: Int, val b: String)\n"
    + "data class N(val p: P, val name: String?, val c: Char, val ok: Boolean, val l: Long)\nfun one(): Int = 1\n";

  [Test]
  public void TwoEqualDataClasses_AreEqualWithOneHashAndKotlinsText() {
    var result = Called(Values, "var a = new P(1, \"x\");\nvar b = new P(1, \"x\");\nvar c = new P(1, \"y\");\n"
      + "return a.Equals(b) + \" \" + a.Equals((object)b) + \" \" + (a.GetHashCode() == b.GetHashCode()) + \" \" + a.Equals(c) + \" \" + a.Equals(new P(2, \"x\")) + \" \" + a + \" \" + object.ReferenceEquals(a, b);");
    Assert.That(result, Is.EqualTo("True True True False False P(a=1, b=x) False"));
  }

  [Test]
  public void EqualsWithNullOrAnotherType_IsFalse() {
    var result = Called(Values, "var a = new P(1, \"x\");\nreturn a.Equals((P)null) + \" \" + a.Equals((object)null) + \" \" + a.Equals(\"P(a=1, b=x)\") + \" \" + a.Equals(new W(1, null));");
    Assert.That(result, Is.EqualTo("False False False False"));
  }

  // The texts kotlinc printed: floating point as the JVM writes it, null, a nested data class, a character, a Boolean, a Long.
  [TestCase("new Params(0.5f, 3)", "Params(strength=0.5, damping=3)")]
  [TestCase("new W(0.0, null)", "W(x=0.0, y=null)")]
  [TestCase("new W(-0.0, null)", "W(x=-0.0, y=null)")]
  [TestCase("new W(1.0E10, null)", "W(x=1.0E10, y=null)")]
  [TestCase("new W(1.0E-5, null)", "W(x=1.0E-5, y=null)")]
  [TestCase("new W(123.456, null)", "W(x=123.456, y=null)")]
  [TestCase("new W(0.001, null)", "W(x=0.001, y=null)")]
  [TestCase("new W(1234567.0, null)", "W(x=1234567.0, y=null)")]
  [TestCase("new W(1.0E7, null)", "W(x=1.0E7, y=null)")]
  [TestCase("new W(double.NaN, null)", "W(x=NaN, y=null)")]
  [TestCase("new W(double.NegativeInfinity, null)", "W(x=-Infinity, y=null)")]
  [TestCase("new W(double.Epsilon, null)", "W(x=4.9E-324, y=null)")]
  [TestCase("new W(2 * double.Epsilon, null)", "W(x=9.9E-324, y=null)")]
  [TestCase("new W(100.0, null)", "W(x=100.0, y=null)")]
  [TestCase("new W(0.1 + 0.2, null)", "W(x=0.30000000000000004, y=null)")]
  [TestCase("new W(1.5, 2.5)", "W(x=1.5, y=2.5)")]
  [TestCase("new Params(0.1f, -1)", "Params(strength=0.1, damping=-1)")]
  [TestCase("new Params(3.0E9f, -1)", "Params(strength=3.0E9, damping=-1)")]
  [TestCase("new Params(float.Epsilon, -1)", "Params(strength=1.4E-45, damping=-1)")]
  [TestCase("new Params(1.0E-4f, -1)", "Params(strength=1.0E-4, damping=-1)")]
  [TestCase("new Params(16777216f, -1)", "Params(strength=1.6777216E7, damping=-1)")]
  [TestCase("new N(new P(1, \"x\"), null, 'q', true, -5L)", "N(p=P(a=1, b=x), name=null, c=q, ok=true, l=-5)")]
  public void TheText_IsKotlins(string made, string expected)
    => Assert.That(Called(Values, $"return {made}.ToString();"), Is.EqualTo(expected));

  // Kotlin's equals of a data class compares a Float or a Double as compare does: NaN equals NaN, -0.0 is not 0.0.
  // Two equal values have one hash code.
  [TestCase("new Params(float.NaN, 1)", "new Params(float.NaN, 1)", "True True")]
  [TestCase("new W(0.0, null)", "new W(-0.0, null)", "False True")]
  [TestCase("new W(1.0, 0.0)", "new W(1.0, -0.0)", "False True")]
  [TestCase("new W(1.0, null)", "new W(1.0, null)", "True True")]
  [TestCase("new W(1.0, 2.0)", "new W(1.0, null)", "False True")]
  [TestCase("new N(new P(1, \"x\"), \"n\", 'q', true, -5L)", "new N(new P(1, \"x\"), \"n\", 'q', true, -5L)", "True True")]
  [TestCase("new N(new P(1, \"x\"), \"n\", 'q', true, -5L)", "new N(new P(1, \"x\"), \"n\", 'r', true, -5L)", "False True")]
  public void FloatingPointProperties_CompareAsKotlinsEquals(string left, string right, string expected)
    => Assert.That(Called(Values, $"var a = {left};\nvar b = {right};\nreturn a.Equals(b) + \" \" + (!a.Equals(b) || a.GetHashCode() == b.GetHashCode());"), Is.EqualTo(expected));

  // A property of the body is no part of the value; an array is compared by identity.
  [Test]
  public void PropertiesOfTheBodyAndArrays_AreAsKotlinComparesThem() {
    var kotlin = "data class D(val a: Int) {\n  var b = a * 2\n}\ndata class A(val xs: IntArray)\nfun one(): Int = 1";
    var result = Called(kotlin, "var d = new D(1);\nd.b = 9;\nvar xs = new int[] { 1 };\n"
      + "return d.Equals(new D(1)) + \" \" + (d.GetHashCode() == new D(1).GetHashCode()) + \" \" + d + \" \" + new A(xs).Equals(new A(xs)) + \" \" + new A(xs).Equals(new A(new int[] { 1 }));");
    Assert.That(result, Is.EqualTo("True True D(a=1) True False"));
  }

  // The JVM's text of an array is no text a translation can write: the class keeps object's.
  [Test]
  public void AClassWhoseTextKotlinCannotWrite_KeepsObjectsText() {
    var text = CSharp("data class A(val xs: IntArray)\nfun one(): Int = 1");
    Assert.That(text, Does.Contain("public bool Equals(A other)").And.Not.Contain("ToString"));
  }

  [Test]
  public void PairsTriplesAndDataObjects_AreValuesAsInKotlin() {
    var kotlin = "sealed interface S {\n  data object Z : S\n}\nfun pair(): Pair<Int, String> = 1 to \"x\"\nfun triple(): Triple<Double, String, Float> = Triple(1.5, \"c\", 2.5f)\nfun zed(): S = S.Z";
    var compiled = GeneratedCSharp.Compile(CSharp(kotlin), false);
    object Call(string name) => compiled.Method(name).Invoke(null, [])!;
    var (pair, other) = (Call("pair"), Call("pair"));
    var (triple, again) = (Call("triple"), Call("triple"));
    var (zed, same) = (Call("zed"), Call("zed"));
    Assert.Multiple(() => {
      Assert.That(pair.ToString(), Is.EqualTo("(1, x)"));
      Assert.That(pair, Is.EqualTo(other).And.Not.SameAs(other));
      Assert.That(pair.GetHashCode(), Is.EqualTo(other.GetHashCode()));
      Assert.That(triple.ToString(), Is.EqualTo("(1.5, c, 2.5)"));
      Assert.That(triple, Is.EqualTo(again));
      Assert.That(zed.ToString(), Is.EqualTo("Z"));
      Assert.That(zed, Is.SameAs(same));
    });
  }

  // Kotlin's "$p" and C#'s ToString() are one function.
  [Test]
  public void TheTemplateOfAValue_IsItsToString() {
    var kotlin = "data class Params(val strength: Float, val damping: Int)\nsealed interface S {\n  data object Z : S\n}\nfun text(a: Int): String = \"${Params(0.5f, a)} ${S.Z}\"";
    Assert.Multiple(() => {
      Assert.That(PrototypeFixture.InterpretedOutcome(Import(kotlin), new PrototypeCall("text", [3])), Is.EqualTo("Params(strength=0.5, damping=3) Z"));
      Assert.That(GeneratedCSharp.Compile(CSharp(kotlin), false).Method("text").Invoke(null, [3]), Is.EqualTo("Params(strength=0.5, damping=3) Z"));
    });
  }

  // copy from C#: every argument may be left out and keeps the receiver's property; Kotlin's own calls keep working.
  [Test]
  public void Copy_TakesAnyOfItsArgumentsFromCSharp() {
    var kotlin = "data class Params(val strength: Float, val damping: Int)\nfun f(a: Int): Int = Params(0.5f, 1).copy(damping = a).damping + Params(1.5f, a).copy().damping";
    var result = Called(kotlin, "var p = new Params(0.5f, 3);\nreturn p.copy(damping: 5) + \" \" + p.copy() + \" \" + p.copy(strength: 1.5f) + \" \" + p.copy(2.5f, 7) + \" \" + p.copy().Equals(p);");
    Assert.Multiple(() => {
      Assert.That(result, Is.EqualTo("Params(strength=0.5, damping=5) Params(strength=0.5, damping=3) Params(strength=1.5, damping=3) Params(strength=2.5, damping=7) True"));
      Assert.That(PrototypeFixture.InterpretedOutcome(Import(kotlin), new PrototypeCall("f", [4])), Is.EqualTo("8"));
      Assert.That(GeneratedCSharp.Compile(CSharp(kotlin), false).Method("f").Invoke(null, [4]), Is.EqualTo(8));
    });
  }

  // A data class with a nullable property: null may be what a copy writes, so copy takes every argument.
  [Test]
  public void Copy_OfANullableProperty_TakesEveryArgument() {
    var text = CSharp("data class Q(val a: Int, val b: String?)\nfun f(a: Int): Int = Q(a, null).copy(b = \"x\").a");
    Assert.That(text, Does.Contain("public Q copy(int a, string b)"));
  }

  // The profiles without optional parameters, C# 2 and 3, take every argument of copy, which may be null to keep the property.
  [TestCase("net2.0", "2", "copy(float? strength, int? damping)")]
  [TestCase("net3.5", "3", "copy(float? strength, int? damping)")]
  [TestCase("net4.6", "6", "copy(float? strength = null, int? damping = null)")]
  [TestCase("net10.0", "14.0", "copy(float? strength = null, int? damping = null)")]
  public void EveryProfile_CompilesTheValueMembers(string profile, string language, string copy) {
    var text = CSharp("data class Params(val strength: Float, val damping: Int)\nfun f(a: Int): Int = Params(0.5f, 1).copy(damping = a).damping", CSharpProfile.All.Single(candidate => candidate.Name == profile));
    Assert.Multiple(() => {
      Assert.That(GeneratedCSharp.ComplaintsFor(text, profile, language), Is.Empty, text);
      Assert.That(text, Does.Contain(copy).And.Contain("public override string ToString()").And.Contain("public override int GetHashCode()"));
    });
  }

  // The class's value members name the module's functions, which the IR keeps for them.
  [Test]
  public void TheModule_NamesTheValueFunctionsOfEachDataClass() {
    var module = Import("data class P(val a: Int, val b: String)\nsealed interface S {\n  data object Z : S\n}\nfun one(): Int = 1");
    var p = module.Types.OfType<IrClassType>().Single(type => type.Name == "P");
    var z = module.Types.OfType<IrClassType>().Single(type => type.Name == "S_Z");
    Assert.Multiple(() => {
      Assert.That(module.Functions.Select(function => function.Name), Does.Contain(p.Equality).And.Contain(p.Text).And.Contain(z.Text));
      Assert.That(p.EqualityFields.Select(field => field.Name), Is.EqualTo(new[] { "a", "b" }));
      Assert.That(z.Equality, Is.Null);
      Assert.That(IrVerifier.Verify(module), Is.Empty);
    });
  }

}
