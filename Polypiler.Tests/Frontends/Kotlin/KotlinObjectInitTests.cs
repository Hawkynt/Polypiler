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
/// An object, a companion and an object with supertypes are initialized on their first use, as Kotlin
/// initializes them (#3879): a read of a static, a call of a function, an instance of a companion's class.
/// The side effects of the initializers happen there, once, and an object never used is never
/// initialized; an <c>init</c> block runs in source order with the properties around it. The C# is
/// compiled and run; the lines it prints are those kotlinc 2.4.21 prints for the same program with
/// <c>main</c> for <c>f</c>.
/// </summary>
[TestFixture, NonParallelizable]
public sealed class KotlinObjectInitTests {

  private static IrModule Import(string source) {
    var result = KotlinFrontend.Import("Snippet.kt", source);
    return result.Module ?? throw new InvalidOperationException(string.Join(Environment.NewLine, result.Diagnostics));
  }

  /// <summary>The lines <c>f</c> of the program prints in C#, each ended by '~'.</summary>
  private static string Printed(string source) {
    var compiled = GeneratedCSharp.Compile(LegalizedCSharp.Emit(Import(source), CSharpProfile.Default)[0].Content, false);
    using var output = new StringWriter(CultureInfo.InvariantCulture) { NewLine = "~" };
    var previous = Console.Out;
    try {
      Console.SetOut(output);
      compiled.Method("f").Invoke(null, []);
    } finally {
      Console.SetOut(previous);
    }

    return output.ToString();
  }

  private const string Objects = "object E {\n  val a = N.b.also { println(\"E.a \" + it) } + 1\n}\n\nobject N {\n  val b = 41.also { println(\"N.b \" + it) }\n}\n\n"
    + "object Never {\n  val c = 3.also { println(\"Never.c \" + it) }\n}\n\n";

  // The object read first prints after the line before its use; the one it reads before it; one never used never.
  [Test]
  public void AnObject_IsInitializedOnItsFirstUse()
    => Assert.That(Printed(Objects + "fun f() {\n  println(\"main\")\n  println(E.a)\n}"), Is.EqualTo("main~N.b 41~E.a 41~42~"));

  // A second use initializes nothing again.
  [Test]
  public void AnObjectUsedTwice_IsInitializedOnce()
    => Assert.That(Printed(Objects + "fun f() {\n  println(E.a)\n  println(E.a)\n}"), Is.EqualTo("N.b 41~E.a 41~42~42~"));

  // A call of a function of the object is a use of it, before its arguments.
  [Test]
  public void ACallOfAFunction_InitializesTheObject()
    => Assert.That(Printed("object O {\n  val x = 1.also { println(\"O \" + it) }\n  fun g(): Int = 2\n}\n\nfun f() {\n  println(\"before g\")\n  println(O.g())\n  println(O.x)\n}"),
      Is.EqualTo("before g~O 1~2~1~"));

  // init blocks run in source order with the properties around them; a val without an initializer they assign.
  [Test]
  public void InitBlocks_RunInSourceOrder()
    => Assert.That(Printed("object I {\n  val a: Int\n  val b: String\n  init {\n    println(\"I init\")\n    a = 5\n  }\n  var c = 1\n  init {\n    c = 2\n    b = \"b$c\"\n  }\n}\n\n"
      + "fun f() {\n  println(\"before I\")\n  println(\"${I.a} ${I.b} ${I.c}\")\n}"), Is.EqualTo("before I~I init~5 b2 2~"));

  // An init block before a property's initializer: the initializer has the last word, as in Kotlin.
  [Test]
  public void APropertyAfterAnInitBlock_KeepsItsInitializer()
    => Assert.That(Printed("object W {\n  init {\n    println(\"W\")\n  }\n  var x = 1\n}\n\nfun f() {\n  W.x = W.x + 1\n  println(W.x)\n}"), Is.EqualTo("W~2~"));

  // A companion is initialized with its class: by the first instance, before the next line.
  [Test]
  public void ACompanion_IsInitializedByTheFirstInstance()
    => Assert.That(Printed("class C(val n: Int) {\n  companion object {\n    val k = 10.also { println(\"C.k \" + it) }\n  }\n}\n\nfun f() {\n  println(\"main\")\n  val c = C(1)\n  println(\"made\")\n  println(c.n + C.k)\n}"),
      Is.EqualTo("main~C.k 10~made~11~"));

  // An object with supertypes makes its instance on its first use in C#.
  [Test]
  public void AnObjectWithSupertypes_IsMadeOnItsFirstUse()
    => Assert.That(Printed("interface Shape {\n  fun area(): Int\n}\n\nobject Square : Shape {\n  init {\n    println(\"Square\")\n  }\n  override fun area(): Int = 4\n}\n\n"
      + "fun f() {\n  println(\"before Square\")\n  val s: Shape = Square\n  println(s.area())\n}"), Is.EqualTo("before Square~Square~4~"));

  // A const val is the constant: reading it initializes nothing.
  [Test]
  public void AConstVal_InitializesNothing()
    => Assert.That(Printed("object K {\n  const val LIMIT = 7\n  val x = 1.also { println(\"K \" + it) }\n}\n\nfun f() {\n  println(K.LIMIT)\n}"), Is.EqualTo("7~"));

  // The statements move out of the module's initializer into the object's, a static method of its class.
  [Test]
  public void TheObjectsStatements_AreItsOwnInitializer() {
    var module = Import(Objects + "fun f(): Int = E.a");
    var initializers = module.Functions.Where(function => function.Name.EndsWith(".kotlin_initialize", StringComparison.Ordinal)).Select(function => function.Name).ToList();
    Assert.Multiple(() => {
      Assert.That(initializers, Is.EquivalentTo(new[] { "E.kotlin_initialize", "N.kotlin_initialize", "Never.kotlin_initialize" }));
      Assert.That(module.Initializer, Is.Null);
      Assert.That(module.Globals.Select(global => global.Name), Has.Member("E.kotlin_initialized"));
    });
  }

  // An init block of the file's own object, and an array property an init block assigns, are refused.
  [TestCase("object Snippet {\n  init {\n    println(1)\n  }\n}\nfun f(): Int = 1", "an init block of the file's object")]
  [TestCase("object A {\n  val xs: IntArray\n  init {\n    xs = IntArray(2)\n  }\n}\nfun f(): Int = A.xs.size", "the array property 'xs' that an init block assigns")]
  public void OutsideTheSubset_IsRefused(string source, string message) {
    var result = KotlinFrontend.Import("Snippet.kt", source);
    Assert.Multiple(() => {
      Assert.That(result.Module, Is.Null);
      Assert.That(result.Diagnostics.Select(diagnostic => diagnostic.Message), Has.Some.Contains(message), string.Join(Environment.NewLine, result.Diagnostics));
    });
  }

}
