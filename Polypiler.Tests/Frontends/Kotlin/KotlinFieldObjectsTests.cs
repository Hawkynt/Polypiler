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
/// A property of a class without a declared type whose initializer names an object with supertypes (#4337): the
/// object's class is the field's type while the types of the fields are worked out, before its global exists. The
/// outcomes are those of <c>kotlinc</c> 2.4.21.
/// </summary>
[TestFixture]
public sealed class KotlinFieldObjectsTests {

  private const string Fields = "class T {\n    private val v = S.P.X\n    private val w = S.Y\n    private val probe = { x: Int -> if (x < 0) S.P.X else S.P.Z(x) }\n    fun g(): String = \"${v == S.P.X} $v ${w.n} ${probe(-1) == S.P.X} ${probe(2) is S.P.Z}\"\n}\nclass S {\n    sealed interface P {\n        data object X : P\n        data class Z(val k: Int) : P\n    }\n    object Y : R { val n = 4; override fun r() = n }\n}\ninterface R { fun r(): Int }\nfun f(): String = T().g()\n";

  private const string Expected = "true X 4 true true";

  private static IrModule Import(string source) {
    var result = KotlinFrontend.Import("Snippet.kt", source);
    return result.Module ?? throw new InvalidOperationException(string.Join(Environment.NewLine, result.Diagnostics));
  }

  // A data object two levels down, an object with a property one level down, both in a lambda with a data class.
  [Test]
  public void FieldsOfObjects_AreKotlins()
    => Assert.That(PrototypeFixture.InterpretedOutcome(Import(Fields), new PrototypeCall("f", [])), Is.EqualTo(Expected));

  private const string Objects = "interface R { fun r(): Int; val p: Int; val d: Int get() = 5 }\nopen class Sh(val c: Int) { val q = c + 1 }\nclass S {\n  object Y : R { val n = 4; val u = n + 1; val s = \"txt\"; val ch = 'c'; val g get() = n * 3; const val K = 12; override fun r() = n; override val p = 8 }\n  object U : Sh(6)\n}\n";

  // A property of such an object, declared or inferred, its own or inherited, of a class whose fields come later.
  [TestCase("S.Y.n", "4")]
  [TestCase("S.Y.u + 1", "6")]
  [TestCase("S.Y.s", "txt")]
  [TestCase("S.Y.ch", "c")]
  [TestCase("S.Y.g", "12")]
  [TestCase("S.Y.K", "12")]
  [TestCase("S.Y.p", "8")]
  [TestCase("S.Y.d", "5")]
  [TestCase("S.U.c", "6")]
  [TestCase("S.U.q", "7")]
  [TestCase("\"${S.Y.n} ${S.U.q}\"", "4 7")]
  [TestCase("S.Y.let { it.n }", "4")]
  public void PropertiesOfObjects_InAnUntypedField_AreKotlins(string initializer, string expected)
    => Assert.That(PrototypeFixture.InterpretedOutcome(Import($"class T {{ val v = {initializer} }}\n{Objects}fun f(): String = \"${{T().v}}\"\n"), new PrototypeCall("f", [])), Is.EqualTo(expected));

  // An inner class is rewritten with the instance around it; the objects beside it stay objects with supertypes.
  [TestCase("val v = J", "true")]
  [TestCase("val v: J = J", "true")]
  [TestCase("val v = Ou.J", "true")]
  public void ObjectsBesideAnInnerClass_AreKotlins(string property, string expected)
    => Assert.That(PrototypeFixture.InterpretedOutcome(Import($"interface R {{ fun r(): Int }}\nclass Ou {{\n  object J : R {{ override fun r() = 2 }}\n  inner class Ne {{ {property} }}\n}}\nfun f(): String = \"${{Ou().Ne().v === Ou.J}}\"\n"), new PrototypeCall("f", [])), Is.EqualTo(expected));

  [Test]
  public void PropertiesThatNeedEachOthersType_AreRefusedByName()
    => Assert.That(string.Join("\n", KotlinFrontend.Import("Snippet.kt", "interface R\nclass T { val v = A.a }\nobject A : R { val a = B.b }\nobject B : R { val b = A.a }\nfun f(): Int = 1\n").Diagnostics.Select(diagnostic => diagnostic.Message)),
      Does.Contain("the type of the property 'a' is needed before it is declared"));

  // The instances are made in the order their initializers need them, through the classes they construct and derive from too.
  [TestCase("object A : R { val v = B; val n = B.k }\nobject B : R { val k = 6 }\nfun f(): String = \"${A.v === B} ${A.n}\"\n", "true 6")]
  [TestCase("object A : R { val v: R = B }\nobject B : R\nfun f(): String = \"${A.v === B}\"\n", "true")]
  [TestCase("object A : R { val h = H() }\nclass H { val v = B.k }\nobject B : R { val k = 6 }\nfun f(): String = \"${A.h.v}\"\n", "6")]
  [TestCase("object A : H()\nopen class H { val v = B.k }\nobject B : R { val k = 6 }\nfun f(): String = \"${A.v}\"\n", "6")]
  [TestCase("object A : H(B.k)\nopen class H(val v: Int)\nobject B : R { val k = 6 }\nfun f(): String = \"${A.v}\"\n", "6")]
  [TestCase("object A : R { val v: Int; init { v = B.k } }\nobject B : R { val k = 6 }\nfun f(): String = \"${A.v}\"\n", "6")]
  [TestCase("object A : R { val n = 5; val l: () -> Int = { B.v }; fun g() = l() }\nobject B : R { val v = A.n + 1 }\nfun f(): String = \"${A.g()}\"\n", "6")]
  [TestCase("interface G { fun g(): Int }\nobject A : R { val n = 5; val o: G; init { o = object : G { override fun g() = B.v } } }\nobject B : R { val v = A.n + 1 }\nfun f(): String = \"${A.o.g()}\"\n", "6")]
  [TestCase("object A : R { val l = listOf(1, 2).map { it + B.k } }\nobject B : R { val k = 6 }\nfun f(): String = \"${A.l}\"\n", "[7, 8]")]
  public void ObjectsThatReadLaterObjects_AreKotlins(string source, string expected)
    => Assert.That(PrototypeFixture.InterpretedOutcome(Import("interface R\n" + source), new PrototypeCall("f", [])), Is.EqualTo(expected));

  // Inside the object its name is the instance itself, whose global is still to be stored while it is made.
  [TestCase("val n = 5; val v = A.n + 1", "6")]
  [TestCase("val n: Int = 5; val v: Int = A.n + 1", "6")]
  [TestCase("val n = 5; val v: Int; init { v = A.n + 2 }", "7")]
  public void AnObjectThatNamesItself_IsKotlins(string members, string expected)
    => Assert.That(PrototypeFixture.InterpretedOutcome(Import($"interface R\nobject A : R {{ {members} }}\nfun f(): String = \"${{A.v}}\"\n"), new PrototypeCall("f", [])), Is.EqualTo(expected));

  // A character read before its static is lowered stays one.
  [TestCase("class T { val v = c; companion object { val c = 'c' } }", "c")]
  [TestCase("class T { val v = O.c }\nobject O { val c = 'c' }", "c")]
  [TestCase("class T { val v = O.c }\nobject O { val c: Char = 'c' }", "c")]
  [TestCase("class T { val v = O.c }\nobject O { val c = 7 }", "7")]
  public void StaticsInAnUntypedField_KeepTheirCharacters(string source, string expected)
    => Assert.That(PrototypeFixture.InterpretedOutcome(Import(source + "\nfun f(): String = \"${T().v}\"\n"), new PrototypeCall("f", [])), Is.EqualTo(expected));

  // The constructor a field's type needed is declared before its class is refused.
  [Test]
  public void AClassRefusedAfterItsConstructorWasRead_IsRefusedByName()
    => Assert.That(string.Join("\n", KotlinFrontend.Import("Snippet.kt", "class T { val z = Z(3).a }\nclass Z(n: Int) {\n  val a = b(n)\n  fun b(i: Int): Int = i\n  fun b(s: String): String = s\n}\nfun f(): Int = T().z\n").Diagnostics.Select(diagnostic => diagnostic.Message)),
      Does.Contain("the result of the function 'b' is needed before it is declared"));

  [Test]
  public void ANestedNameThatIsNoObject_IsRefusedByName()
    => Assert.That(string.Join("\n", KotlinFrontend.Import("Snippet.kt", "class T {\n  private val v = S.Q\n  fun g(): Int = 1\n}\nclass S {\n  class Q\n}\nfun f(): Int = T().g()\n").Diagnostics.Select(diagnostic => diagnostic.Message)),
      Does.Contain("'S' has no property 'Q'"));

  [Test]
  public void InCSharp_FieldsOfObjectsAreKotlins() {
    var text = LegalizedCSharp.Emit(Import(Fields), CSharpProfile.Default)[0].Content;
    Assert.That(GeneratedCSharp.Compile(text, false).Method("f").Invoke(null, []), Is.EqualTo(Expected));
  }
}
