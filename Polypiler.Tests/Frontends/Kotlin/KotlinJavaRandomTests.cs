using System;
using System.Collections.Generic;
using System.Linq;
using NUnit.Framework;
using Polypiler.Backends.Testing;
using Polypiler.Core.Backends.CSharp;
using Polypiler.Core.Frontends.Kotlin;
using Polypiler.Core.IR;
using Polypiler.Prototype.Testing;

namespace Polypiler.Tests.Frontends.Kotlin;

/// <summary>
/// <c>java.util.Random</c> in the Kotlin frontend (#3970): the 48-bit linear congruential generator the
/// JDK's javadoc specifies, so that a seed gives the JVM's sequence to the bit. Every expected value is
/// what kotlinc 2.4.21 and its JDK printed for the same snippet; a Float or a Double is compared by its
/// raw bits, those of the number the JVM printed.
/// </summary>
[TestFixture]
public sealed class KotlinJavaRandomTests {

  private const string Imported = "import java.util.Random\n";

  private static IrModule Import(string source) {
    var result = KotlinFrontend.Import("Snippet.kt", source);
    return result.Module ?? throw new InvalidOperationException(string.Join(Environment.NewLine, result.Diagnostics));
  }

  private static string Run(string source) => PrototypeFixture.InterpretedOutcome(Import(source), new PrototypeCall("f", []));

  private const string Sequence = Imported + "fun f(): String {\n  val r = Random(42)\n  return \"${r.nextInt()} ${r.nextInt()} ${r.nextLong()} ${r.nextBoolean()} ${r.nextBoolean()} ${r.nextDouble().toRawBits()} ${r.nextFloat().toRawBits()}\"\n}";

  private const string SequenceText = "-1170105035 234785527 -5843495416241995736 false true 4598663022256506966 1059742058";

  [Test]
  public void ASeed_GivesTheJvmsSequence()
    => Assert.That(Run(Sequence), Is.EqualTo(SequenceText));

  // After the seven draws of the sequence: a bound that is no power of two, one that is, the smallest and the largest.
  [Test]
  public void ABound_DrawsAsTheJdkDoes()
    => Assert.That(Run(Imported + "fun f(): String {\n  val r = Random(42)\n  r.nextInt(); r.nextInt(); r.nextLong(); r.nextBoolean(); r.nextBoolean(); r.nextDouble(); r.nextFloat()\n  return \"${r.nextInt(10)} ${r.nextInt(16)} ${r.nextInt(1)} ${r.nextInt(Int.MAX_VALUE)}\"\n}"),
      Is.EqualTo("3 14 0 791955276"));

  [TestCase("fun f(): String {\n  val z = java.util.Random(0)\n  return \"${z.nextFloat().toRawBits()} ${z.nextFloat().toRawBits()} ${z.nextInt(1000)}\"\n}", "1060839604 1062525265 29", TestName = "{m}(full name)")]
  [TestCase(Imported + "fun f(): String {\n  val n = Random(-1L)\n  return \"${n.nextLong()} ${n.nextInt(7)} ${n.nextInt(1 shl 30)}\"\n}", "4961115982468162243 4 588447719", TestName = "{m}(seed -1)")]
  [TestCase(Imported + "fun f(): String {\n  val b = Random(Long.MAX_VALUE)\n  return \"${b.nextInt()} ${b.nextDouble().toRawBits()}\"\n}", "1155099827 4601590065099063808", TestName = "{m}(seed Long.MAX_VALUE)")]
  [TestCase(Imported + "fun f(): String {\n  val n = Random(-1L)\n  n.nextLong()\n  n.setSeed(42)\n  return \"${n.nextInt()}\"\n}", "-1170105035", TestName = "{m}(setSeed)")]
  [TestCase("import java.util.*\nfun f(): String {\n  val s = 42\n  val r = Random(s.toLong())\n  return \"${r.nextInt()}\"\n}", "-1170105035", TestName = "{m}(star import, seed of an Int)")]
  [TestCase(Imported + "fun draw(r: Random): Int = r.nextInt()\nfun f(): String {\n  val r: Random = Random(42)\n  return \"${draw(r)} ${draw(r)}\"\n}", "-1170105035 234785527", TestName = "{m}(parameter and declared type)")]
  [TestCase("class H {\n  private val random = java.util.Random(0)\n  fun next(): Float = random.nextFloat()\n}\nfun f(): String {\n  val h = H()\n  return \"${h.next().toRawBits()} ${h.next().toRawBits()}\"\n}", "1060839604 1062525265", TestName = "{m}(property of a class, as MpvHooks)")]
  public void TheSequence_IsTheJvms(string source, string expected)
    => Assert.That(Run(source), Is.EqualTo(expected));

  [TestCase("0")]
  [TestCase("-5")]
  [TestCase("Int.MIN_VALUE")]
  public void ABoundBelowOne_IsTheJdksError(string bound)
    => Assert.That(Run(Imported + $"fun f(): String = try {{\n  Random(1).nextInt({bound})\n  \"none\"\n}} catch (e: IllegalArgumentException) {{\n  \"${{e.message}}\"\n}}"),
      Is.EqualTo("bound must be positive"));

  // Without a seed the clock seeds it, a fixed one here, so the draws are only checked against the bounds.
  [Test]
  public void WithoutASeed_ItStillDrawsInTheBound()
    => Assert.That(IrInterpreter.InstantiateHosted(Import(Imported + "fun f(): String {\n  val u = Random()\n  var ok = true\n  for (i in 0 until 50) {\n    val x = u.nextInt(5)\n    if (x < 0 || x > 4) ok = false\n  }\n  val d = u.nextDouble()\n  return \"$ok ${d >= 0.0 && d < 1.0}\"\n}"), new FixedHost([], new Dictionary<string, string>()) { MonotonicClock = 123456789 }).Call("f", []),
      Is.EqualTo("true true"));

  [Test]
  public void InCSharp_TheSequenceIsTheJvms() {
    var text = LegalizedCSharp.Emit(Import(Sequence), CSharpProfile.Default)[0].Content;
    Assert.Multiple(() => {
      Assert.That(GeneratedCSharp.Compile(text, false).Method("f").Invoke(null, []), Is.EqualTo(SequenceText));
      Assert.That(text, Does.Not.Contain("System.Random"));
    });
  }

  [TestCase(Imported + "fun f(): Double = Random(1).nextGaussian()", "nextGaussian", TestName = "{m}(nextGaussian)")]
  [TestCase(Imported + "fun f(): Int = Random(1).nextInt(1, 5)", "nextInt", TestName = "{m}(nextInt of origin and bound)")]
  [TestCase(Imported + "fun f(): Unit = Random(1).nextBytes(ByteArray(4))", "nextBytes", TestName = "{m}(nextBytes)")]
  [TestCase(Imported + "fun f(): Int = Random(1, 2).nextInt()", "Random", TestName = "{m}(two arguments)")]
  [TestCase(Imported + "fun f(): Int = Random(\"a\").nextInt()", "Random", TestName = "{m}(seed of a String)")]
  [TestCase(Imported + "fun f(): Int = Random(1).seed", "seed", TestName = "{m}(a property)")]
  public void OutsideTheSubset_IsRefusedByName(string source, string name) {
    var result = KotlinFrontend.Import("Snippet.kt", source);
    Assert.Multiple(() => {
      Assert.That(result.Module, Is.Null);
      Assert.That(string.Join("\n", result.Diagnostics), Does.Contain(name));
    });
  }

  // Without the import, Random is kotlin.random.Random, another generator, which this does not take.
  [Test]
  public void WithoutTheImport_RandomIsNotJavas() {
    var result = KotlinFrontend.Import("Snippet.kt", "fun f(): Int = Random(42).nextInt()");
    Assert.That(result.Module is null || Run("fun f(): String = \"${Random(42).nextInt()}\"") != "-1170105035", Is.True);
  }

  private const string OwnClass = "class Random(val x: Long) { fun nextInt(): Int = 4 }\n";

  private const string OwnFunction = "class Util { fun Random(x: Long): Long = x + 1 }\nclass Root { val util = Util() }\n";

  // A package gives way to a value or an object of the program that is named java.
  [TestCase(OwnFunction + "class W(val java: Root) { fun g(): Long = java.util.Random(7L) }\nfun f(): String = \"${W(Root()).g()}\"", TestName = "{m}(a property of the class)")]
  [TestCase(OwnFunction + "val java = Root()\nfun f(): String = \"${java.util.Random(7L)}\"", TestName = "{m}(a property of the file)")]
  [TestCase(OwnFunction + "object java { val util = Util() }\nfun f(): String = \"${java.util.Random(7L)}\"", TestName = "{m}(an object)")]
  [TestCase(OwnFunction + "fun g(java: Root): Long = java.util.Random(7L)\nfun f(): String = \"${g(Root())}\"", TestName = "{m}(a parameter)")]
  public void JavaOfTheProgram_HidesThePackage(string source)
    => Assert.That(Run(source), Is.EqualTo("8"));

  // A declaration of the file wins over an import with a star, one of a class over every import, and a name imported as another is free.
  [TestCase("import java.util.*\n" + OwnClass + "fun f(): String = \"${Random(3).nextInt()}\"", TestName = "{m}(class, star import)")]
  [TestCase("import java.util.*\nfun Random(x: Long): Long = x + 1\nfun f(): String = \"${Random(3L)}\"", TestName = "{m}(function, star import)")]
  [TestCase("import java.util.Random as JavaRandom\n" + OwnClass + "fun f(): String = \"${Random(3).nextInt()}\"", TestName = "{m}(class, import by another name)")]
  [TestCase(Imported + "class A {\n  class Random(val x: Long) { fun nextInt(): Int = 4 }\n  fun g(): Int = Random(3).nextInt()\n  fun h(r: Random): Int = r.nextInt()\n}\nfun f(): String = \"${A().g()}\"", TestName = "{m}(nested class, import by name)")]
  [TestCase(Imported + "class A {\n  fun Random(x: Long): Long = x + 1\n  fun g(): Long = Random(3L)\n}\nfun f(): String = \"${A().g()}\"", TestName = "{m}(member function, import by name)")]
  [TestCase(Imported + "fun Random(x: Int): Int = 9\nobject A {\n  fun Random(x: Long): Long = x + 1\n  fun g(): Long = Random(3L)\n}\nfun f(): String = \"${A.g()}\"", TestName = "{m}(function of an object, import by name)")]
  [TestCase(Imported + "fun Random(x: Int): Int = 9\nclass A {\n  fun Random(x: Long): Long = x + 1\n  fun g(): Long = Random(3L)\n}\nfun f(): String = \"${A().g()}\"", TestName = "{m}(member function beside one of the file, import by name)")]
  [TestCase(Imported + "class Random(val x: Long) { fun nextInt(): Int = 9 }\nclass A {\n  class Random(val x: Long) { fun nextInt(): Int = 4 }\n  fun g(): Int = Random(3).nextInt()\n}\nfun f(): String = \"${A().g()}\"", TestName = "{m}(nested class beside one of the file, import by name)")]
  public void RandomOfTheProgram_WinsWhereKotlinSaysSo(string source)
    => Assert.That(Run(source), Is.EqualTo("4"));

  // kotlinc takes the class imported by its name before the declaration of the file where the arguments fit it, so neither is taken without a word.
  [TestCase(Imported + OwnClass + "fun f(): Int = Random(3).nextInt()", TestName = "{m}(class)")]
  [TestCase(Imported + OwnClass + "fun f(r: Random): Int = 1", TestName = "{m}(class as a type)")]
  [TestCase(Imported + "fun Random(x: Long): Long = x\nfun f(): String = \"${Random(3L)}\"", TestName = "{m}(function)")]
  [TestCase(Imported + "val t = Random(3L)\nfun Random(x: Long): Long = x\nfun f(): String = \"$t\"", TestName = "{m}(function declared later)")]
  public void ByNameImportedBesideADeclarationOfTheFile_IsRefused(string source) {
    var result = KotlinFrontend.Import("Snippet.kt", source);
    Assert.Multiple(() => {
      Assert.That(result.Module, Is.Null);
      Assert.That(string.Join("\n", result.Diagnostics), Does.Contain("'Random' names both"));
    });
  }

  // An import by name wins over one with a star: Random is another generator here.
  [TestCase("import java.util.*\nimport kotlin.random.Random\n", TestName = "{m}(another class of the name)")]
  [TestCase("import java.util.*\nimport org.example.Dice as Random\n", TestName = "{m}(another class by the name)")]
  public void AnotherRandomImportedByName_IsNotJavas(string imports) {
    var result = KotlinFrontend.Import("Snippet.kt", imports + "fun f(): Int = Random(3).nextInt()");
    Assert.Multiple(() => {
      Assert.That(result.Module, Is.Null);
      Assert.That(string.Join("\n", result.Diagnostics), Does.Contain("Random"));
    });
  }

  // setSeed is a call without a value, whose generator is taken before its seed is computed.
  [Test]
  public void SetSeed_IsACallWithoutAValue()
    => Assert.Multiple(() => {
      Assert.That(string.Join("\n", KotlinFrontend.Import("Snippet.kt", Imported + "fun f(): String {\n  val u = Random(1).setSeed(4)\n  return \"$u\"\n}").Diagnostics), Does.Contain("the text of a Unit"));
      Assert.That(Import(Imported + "fun f(r: Random) = r.setSeed(4)").Functions.Single(function => function.Name == "f").ReturnType, Is.EqualTo(IrType.Void));
      Assert.That(Import(Imported + "class H(var r: Random) {\n  fun swap(): Long {\n    r = Random(8)\n    return 5L\n  }\n}\nfun f(h: H): Unit = h.r.setSeed(h.swap())").Functions.Single(function => function.Name == "f").Body.Statements.OfType<IrFieldStore>(), Is.Empty);
    });

  [TestCase("r.setSeed(42)", TestName = "{m}(statement)")]
  [TestCase("val q: Random? = r\n  q?.setSeed(42)", TestName = "{m}(safe call)")]
  [TestCase("val g = { r.setSeed(42) }\n  g()", TestName = "{m}(end of a lambda)")]
  [TestCase("if (r.nextInt(1) == 0) r.setSeed(42) else r.setSeed(7)", TestName = "{m}(branch)")]
  [TestCase("r.also { it.setSeed(42) }", TestName = "{m}(also)")]
  [TestCase("r.setSeed(r.nextInt(1) + 42L)", TestName = "{m}(seed drawn from it)")]
  public void SetSeed_StartsTheSequenceAgain(string reseed)
    => Assert.That(Run(Imported + $"fun f(): String {{\n  val r = Random(1)\n  {reseed}\n  return \"${{r.nextInt()}}\"\n}}"), Is.EqualTo("-1170105035"));
}
