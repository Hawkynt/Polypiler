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
}
