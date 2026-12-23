using System;
using System.Linq;
using NUnit.Framework;
using Polypiler.Core.Frontends.Kotlin;
using Polypiler.Core.IR;
using Polypiler.Prototype.Testing;

namespace Polypiler.Tests.Frontends.Kotlin;

/// <summary>
/// Private members used by nested classes and local functions in the Kotlin frontend (#2717): Kotlin's
/// private is the class with everything nested in it, so a member that a local function or a local
/// class may use - which the lowering puts in another class - is internal in the IR; a nested class
/// stays nested (#2601) and leaves it private. The fixture <c>PrivateAccess.kt</c> holds the behavior against <c>kotlinc</c> and the compiled C#.
/// </summary>
[TestFixture]
public sealed class KotlinPrivateAccessTests {

  private static IrModule Import(string source) {
    var result = KotlinFrontend.Import("Snippet.kt", source);
    return result.Module ?? throw new InvalidOperationException(string.Join(Environment.NewLine, result.Diagnostics));
  }

  private static IrClassType Class(IrModule module, string name) => module.Types.OfType<IrClassType>().Single(type => type.Name == name);

  // A local function, a local class: code the lowering puts in another class.
  [TestCase("object D {\n  private fun p(x: Int): Int = x + 1\n  fun m(a: Int): Int {\n    fun local(): Int = p(a)\n    return local()\n  }\n}", "D", "p")]
  [TestCase("class O {\n  private fun p(): Int = 3\n  fun m(): Int {\n    class L(val o: O) {\n      fun q(): Int = o.p()\n    }\n    return L(this).q()\n  }\n}", "O", "p")]
  public void APrivateMethodWithNestedCode_IsInternal(string source, string type, string method)
    => Assert.That(Class(Import(source), type).Methods.Single(member => member.Name == method).Visibility, Is.EqualTo(IrVisibility.Internal));

  [TestCase("class O {\n  private var k = 5\n  fun m(): Int {\n    fun bump() { k++ }\n    bump()\n    return k\n  }\n}", "O", "k")]
  public void APrivateFieldWithNestedCode_IsInternal(string source, string type, string field)
    => Assert.That(Class(Import(source), type).Fields.Single(member => member.Name == field).Visibility, Is.EqualTo(IrVisibility.Internal));

  // A nested class or object stays nested in the class around it (#2601), so it reads the private
  // members as they are.
  [TestCase("class O {\n  private fun p(): Int = 3\n  class N {\n    fun q(): Int = O().p()\n  }\n}", "O", "p", IrVisibility.Private)]
  [TestCase("class O {\n  private fun p(): Int = 3\n  object N {\n    fun q(): Int = O().p()\n  }\n}", "O", "p", IrVisibility.Private)]
  [TestCase("object D {\n  private fun p(x: Int): Int = x * 2\n  class Inner {\n    fun q(a: Int): Int = p(a)\n  }\n}", "D", "p", IrVisibility.Private)]
  public void APrivateMethodWithANestedClass_StaysPrivate(string source, string type, string method, IrVisibility expected)
    => Assert.That(Class(Import(source), type).Methods.Single(member => member.Name == method).Visibility, Is.EqualTo(expected));

  [Test]
  public void APrivateFieldWithANestedClass_StaysPrivate()
    => Assert.That(Class(Import("class O {\n  private val k = 5\n  class N {\n    fun q(o: O): Int = o.k\n  }\n}"), "O").Fields.Single(member => member.Name == "k").Visibility, Is.EqualTo(IrVisibility.Private));

  // Without nested code a private member stays private; a public one stays public.
  [TestCase("class C {\n  private fun p(): Int = 1\n  fun q(): Int = p()\n}", "C", "p", IrVisibility.Private)]
  [TestCase("class C {\n  private fun p(): Int = 1\n  fun q(): Int = p() + listOf(1).map { it + 1 }.size\n}", "C", "p", IrVisibility.Private)]
  [TestCase("class O {\n  fun p(): Int = 3\n  class N\n}", "O", "p", IrVisibility.Public)]
  public void WithoutNestedCode_TheVisibilityStays(string source, string type, string method, IrVisibility expected)
    => Assert.That(Class(Import(source), type).Methods.Single(member => member.Name == method).Visibility, Is.EqualTo(expected));

  [TestCase(1, "2")]
  [TestCase(-3, "-2")]
  public void TheLocalFunction_CallsThePrivateMember(int a, string expected)
    => Assert.That(PrototypeFixture.InterpretedOutcome(Import("object D {\n  private fun p(x: Int): Int = x + 1\n  fun m(a: Int): Int {\n    fun local(): Int = p(a)\n    return local()\n  }\n}\nfun f(a: Int): Int = D.m(a)"), new PrototypeCall("f", [a])), Is.EqualTo(expected));

}
