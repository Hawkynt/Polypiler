using System;
using System.Linq;
using NUnit.Framework;
using Polypiler.Core.Frontends.Kotlin;
using Polypiler.Core.IR;
using Polypiler.Prototype.Testing;

namespace Polypiler.Tests.Frontends.Kotlin;

/// <summary>
/// Exception classes of the module deriving from Kotlin's in the Kotlin frontend (#2699): each derives
/// from the IR's library class that stands for its supertype and calls its constructor first; a catch
/// of a class of the module selects it and the classes that derive from it. What a snippet computes in
/// the interpreter, with <c>kotlinc</c>'s results, and what is refused. The fixture
/// <c>ExceptionClasses.kt</c> holds the behavior against <c>kotlinc</c> and the C# backend.
/// </summary>
[TestFixture]
public sealed class KotlinExceptionClassesTests {

  private static IrModule Import(string source) {
    var result = KotlinFrontend.Import("Snippet.kt", source);
    return result.Module ?? throw new InvalidOperationException(string.Join(Environment.NewLine, result.Diagnostics));
  }

  private static string Run(string source, int a)
    => PrototypeFixture.InterpretedOutcome(Import(source), new PrototypeCall("f", [a]));

  // MediaItem's shape; a property of its own and a package before the name; a base of the module; a
  // class below NumberFormatException caught as an IllegalArgumentException; the library's own
  // exception past the clause of the module's class.
  [TestCase("class E(message: String) : IllegalArgumentException(message)\nfun f(a: Int): String = try {\n  if (a > 0) throw E(\"big $a\") else \"small\"\n} catch (e: E) {\n  \"E \" + e.message\n}", 2, "E big 2")]
  [TestCase("class E(message: String) : IllegalArgumentException(message)\nfun f(a: Int): String = try {\n  if (a > 0) throw E(\"big $a\") else \"small\"\n} catch (e: E) {\n  \"E \" + e.message\n}", 0, "small")]
  [TestCase("class E(val n: Int) : kotlin.IllegalStateException(\"n=$n\")\nfun f(a: Int): String = try {\n  throw E(a)\n} catch (e: java.lang.RuntimeException) {\n  \"\" + (e as E).n + \" \" + e.message\n}", 5, "5 n=5")]
  [TestCase("open class Base(message: String) : Exception(message)\nclass Leaf : Base(\"leaf\")\nfun f(a: Int): String = try {\n  if (a == 0) throw Leaf() else throw Base(\"base\")\n} catch (e: Leaf) {\n  \"leaf \" + e.message\n} catch (e: Base) {\n  \"base \" + e.message\n}", 0, "leaf leaf")]
  [TestCase("open class Base(message: String) : Exception(message)\nclass Leaf : Base(\"leaf\")\nfun f(a: Int): String = try {\n  if (a == 0) throw Leaf() else throw Base(\"base\")\n} catch (e: Leaf) {\n  \"leaf \" + e.message\n} catch (e: Base) {\n  \"base \" + e.message\n}", 1, "base base")]
  [TestCase("class E(message: String) : NumberFormatException(message)\nfun f(a: Int): String = try {\n  throw E(\"x$a\")\n} catch (e: IllegalArgumentException) {\n  \"iae \" + (e is E) + \" \" + e.message\n}", 3, "iae true x3")]
  [TestCase("class E(message: String) : IllegalArgumentException(message)\nfun f(a: Int): String = try {\n  require(a > 0) { \"neg\" }\n  throw E(\"e\")\n} catch (e: E) {\n  \"E\"\n} catch (e: IllegalArgumentException) {\n  \"iae \" + e.message\n}", 1, "E")]
  [TestCase("class E(message: String) : IllegalArgumentException(message)\nfun f(a: Int): String = try {\n  require(a > 0) { \"neg\" }\n  throw E(\"e\")\n} catch (e: E) {\n  \"E\"\n} catch (e: IllegalArgumentException) {\n  \"iae \" + e.message\n}", -1, "iae neg")]
  public void AnExceptionClassOfTheModule_IsThrownAndCaught(string source, int a, string expected)
    => Assert.That(Run(source, a), Is.EqualTo(expected));

  [Test]
  public void TheClass_DerivesFromTheLibrarysClass() {
    var type = Import("class E(message: String) : IllegalStateException(message)").Types.OfType<IrClassType>().Single(type => type.Name == "E");
    Assert.That(type.Base, Is.SameAs(IrExceptionClass.InvalidOperationException));
  }

  // No call of the constructor, a nullable message, a cause, a named argument, a second class, an
  // interface, a catch of a class of the module that is no exception class.
  [TestCase("class E : IllegalArgumentException", "PLY1640")]
  [TestCase("class E(m: String?) : IllegalArgumentException(m)", "PLY1640")]
  [TestCase("class E(m: String) : RuntimeException(m, null)", "PLY1640")]
  [TestCase("class E(m: String) : RuntimeException(message = m)", "PLY1640")]
  [TestCase("open class B : Exception()\nclass E : B(), IllegalStateException()", "PLY1640")]
  [TestCase("class E : IllegalStateException(), RuntimeException()", "PLY1640")]
  [TestCase("interface I : RuntimeException()", "PLY1640")]
  [TestCase("class C\nfun f(): Int = try {\n  1\n} catch (e: C) {\n  2\n}", "PLY1640")]
  public void OutsideTheSubset_IsRefused(string source, string code) {
    var result = KotlinFrontend.Import("Snippet.kt", source);
    Assert.Multiple(() => {
      Assert.That(result.Module, Is.Null);
      Assert.That(result.Diagnostics.Select(diagnostic => diagnostic.Code), Does.Contain(code), string.Join(Environment.NewLine, result.Diagnostics));
    });
  }

}
