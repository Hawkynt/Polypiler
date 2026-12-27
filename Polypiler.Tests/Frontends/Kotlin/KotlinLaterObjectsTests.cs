using System;
using System.Globalization;
using System.IO;
using System.Linq;
using NUnit.Framework;
using Polypiler.Backends.Testing;
using Polypiler.Core.Backends.CSharp;
using Polypiler.Core.Frontends.Kotlin;
using Polypiler.Core.IR;
using Polypiler.Prototype.Testing;

namespace Polypiler.Tests.Frontends.Kotlin;

/// <summary>
/// The initializer of a property that reads a property of a top-level object declared later (#3862): Kotlin
/// initialises an object when it is first used, so the read initialises the later object first. The
/// properties of the object read are lowered first, so the module's initializer computes them first. What
/// kotlinc 2.4.21 prints for the same objects is the expected outcome.
/// </summary>
[TestFixture]
public sealed class KotlinLaterObjectsTests {

  private static string Outcome(KotlinImportResult result) {
    var module = result.Module ?? throw new InvalidOperationException(string.Join(Environment.NewLine, result.Diagnostics));
    return PrototypeFixture.InterpretedOutcome(module, new PrototypeCall("f", []));
  }

  private static string Run(string source) => Outcome(KotlinFrontend.Import("Snippet.kt", source));

  private const string Objects = "object E {\n  class Choice(val files: N.D2)\n  private val SINGLE = listOf(Choice(N.REALSR))\n"
    + "  val plain = N.name + \"!\"\n  val chained = A.x * 2\n  fun first(): String = SINGLE[0].files.folder\n}\n\n"
    + "object A {\n  val x = B.y + 1\n}\n\nobject B {\n  val y = 20\n}\n\n"
    + "object N {\n  data class D2(val folder: String)\n  val REALSR = D2(\"realsr\")\n  val name: String = \"n\"\n}\n\n"
    + "val top = N.name.length + B.y\n\n";

  // A string with a declared type, a value of a class nested in the object read, a chain through two later
  // objects, and a property of the file above the objects it reads.
  [TestCase("fun f(): String = E.plain", "n!")]
  [TestCase("fun f(): String = E.first()", "realsr")]
  [TestCase("fun f(): Int = E.chained", "42")]
  [TestCase("fun f(): Int = top", "21")]
  public void APropertyReadingALaterObject_HasItsValue(string main, string expected)
    => Assert.That(Run(Objects + main), Is.EqualTo(expected));

  // The object read declared just before, as it always was: the order changes nothing.
  [Test]
  public void AnObjectDeclaredBefore_IsReadAsBefore()
    => Assert.That(Run("object B {\n  val y = 20\n}\n\nobject A {\n  val x = B.y + 1\n}\n\nfun f(): Int = A.x"), Is.EqualTo("21"));

  // The object read in another file of the translation, given after the file that reads it.
  [Test]
  public void AnObjectOfALaterFile_IsReadFirst() {
    var result = KotlinFrontend.Import([
      new KotlinSource("Main.kt", "package p\nobject E {\n  private val SINGLE = listOf(N.REALSR, N.name)\n  fun f(): String = SINGLE.joinToString()\n}\n\nfun f(): String = E.f()"),
      new KotlinSource("Models.kt", "package p\nobject N {\n  val REALSR = \"realsr\"\n  val name: String = \"n\"\n}")
    ]);
    Assert.That(Outcome(result), Is.EqualTo("realsr, n"));
  }

  // The later object's statics are the module's globals, computed before those of the object that reads them.
  [Test]
  public void TheLaterObject_IsInitialisedFirst() {
    var module = KotlinFrontend.Import("Snippet.kt", "object A {\n  val x = B.y + 1\n}\n\nobject B {\n  val y = listOf(20).size\n}\n\nfun f(): Int = A.x").Module!;
    var names = module.Globals.Select(global => global.Name).ToList();
    Assert.That(names.IndexOf("B.y"), Is.LessThan(names.IndexOf("A.x")), string.Join(", ", names));
  }

  // Two objects whose initializers read each other have no order: the refusal stays where it stands.
  [Test]
  public void TwoObjectsReadingEachOther_AreRefused() {
    var result = KotlinFrontend.Import("Snippet.kt", "object P {\n  val a: Int = Q.b\n}\n\nobject Q {\n  val b: Int = P.a + 1\n}\n\nfun f(): Int = P.a");
    Assert.Multiple(() => {
      Assert.That(result.Module, Is.Null);
      Assert.That(result.Diagnostics.Select(diagnostic => diagnostic.Message), Has.Some.Contains("'Q' has no property 'b'"), string.Join(Environment.NewLine, result.Diagnostics));
    });
  }

  // Initializers that print: the object read prints first, then the one that reads it, as kotlinc 2.4.21
  // prints "N.b 41", "E.a 41" and 42 for main() { println(E.a) }. When they run - at load, not at the first use -
  // is the difference import-differences.md names; the order of the two is Kotlin's.
  [Test, NonParallelizable]
  public void InitializersThatPrint_PrintInKotlinsOrder() {
    const string Source = "object E {\n  val a = N.b.also { println(\"E.a \" + it) } + 1\n}\n\nobject N {\n  val b = 41.also { println(\"N.b \" + it) }\n}\n\nfun f(): Int = E.a";
    var module = KotlinFrontend.Import("Snippet.kt", Source).Module!;
    var compiled = GeneratedCSharp.Compile(LegalizedCSharp.Emit(module, CSharpProfile.Default)[0].Content, false);
    using var output = new StringWriter(CultureInfo.InvariantCulture) { NewLine = "~" };
    var previous = Console.Out;
    object? value;
    try {
      Console.SetOut(output);
      value = compiled.Method("f").Invoke(null, []);
    } finally {
      Console.SetOut(previous);
    }

    Assert.That((value, output.ToString()), Is.EqualTo(((object?)42, "N.b 41~E.a 41~")));
  }

}
