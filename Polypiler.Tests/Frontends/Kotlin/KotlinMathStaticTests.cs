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
/// Properties of the file, an object and a companion whose value calls a math function the static
/// initializer of a global does not hold (#4226): <c>pow</c>, <c>exp</c>, <c>sqrt</c> times <c>ln</c>.
/// The initializer of the module, or of the object for its own (#3879), computes them in source order. The values are those of <c>kotlinc</c>
/// 2.4.21 on the JDK.
/// </summary>
[TestFixture]
public sealed class KotlinMathStaticTests {

  private const string Loudness = "import kotlin.math.*\n\n"
    + "val TOP = sqrt(2.0) * ln(3.0)\n"
    + "object O { val V = exp(1.0) - 1.0 }\n"
    + "class M {\n  companion object {\n"
    + "    val R = floor(2.5)\n"
    + "    val GATE = 10.0.pow((-70.0 - -0.691) / 10.0)\n"
    + "    val TWICE = GATE * 2.0\n"
    + "    private val COEFF = 1f - exp(-1f / 20f)\n"
    + "    fun c(): Float = COEFF\n  }\n}\n"
    + "fun gate(): String = \"${M.GATE}\"\n"
    + "fun coeff(a: Float): String = \"${M.c() * a}\"\n"
    + "fun others(): String = \"$TOP ${O.V}\"\n"
    + "fun twice(): String = \"${M.TWICE}\"\n"
    + "fun r(): String = \"${M.R}\"\n";

  private static IrModule Import(string source) {
    var result = KotlinFrontend.Import("Snippet.kt", source);
    return result.Module ?? throw new InvalidOperationException(string.Join(Environment.NewLine, result.Diagnostics));
  }

  private static string Run(string function, params object[] arguments)
    => PrototypeFixture.InterpretedOutcome(Import(Loudness), new PrototypeCall(function, arguments));

  // MediaDroyd's gate of LoudnessMeter and coefficient of PeakDetect; the file and an object; a later property that reads one.
  [TestCase("gate", "1.1724653045822981E-7")]
  [TestCase("others", "1.5536723984241867 1.718281828459045")]
  [TestCase("twice", "2.3449306091645962E-7")]
  public void AMathFunction_IsComputedByAnInitializer(string function, string expected)
    => Assert.That(Run(function), Is.EqualTo(expected));

  [TestCase(1f, "0.048770547")]
  [TestCase(2f, "0.097541094")]
  public void AFloatCoefficient_HasKotlinsValue(float a, string expected)
    => Assert.That(Run("coeff", a), Is.EqualTo(expected));

  // A table of coefficients: its global holds one array for its whole life, whose elements the initializer computes; of the
  // file, an object that reads a property before, a companion's floats, lengths of a computed Int, a write and a reader after it.
  [TestCase("val T = doubleArrayOf(exp(1.0), 2.0.pow(0.5), 3.0)\nfun f(): String {\n  val a = \"${T[0]} ${T[1]} ${T[2]} ${T.size}\"\n  T[1] = 7.0\n  return \"$a ${T[1]}\"\n}", "2.718281828459045 1.4142135623730951 3.0 3 7.0")]
  [TestCase("object O {\n  val A = sin(0.5)\n  val T = doubleArrayOf(A, cos(0.5), A * 2.0)\n  val N = T.size\n}\nfun f(): String = \"${O.T[0]} ${O.T[1]} ${O.T[2]} ${O.N}\"", "0.479425538604203 0.8775825618903728 0.958851077208406 3")]
  [TestCase("class M {\n  companion object {\n    private val C = floatArrayOf(exp(-1f), 1f - exp(-1f / 20f))\n    fun g(i: Int) = C[i]\n  }\n}\nfun f(): String = \"${M.g(0)} ${M.g(1)}\"", "0.36787945 0.048770547")]
  [TestCase("val BASE = 2.0.pow(5).toInt()\nval T = intArrayOf(BASE, BASE + 1, 3)\nval S = T[0] + T[1] + T[2]\nfun f(): String = \"$S\"", "68")]
  public void ATableOfMathFunctions_IsFilledByAnInitializer(string source, string expected) {
    var module = Import("import kotlin.math.*\n\n" + source);
    var text = LegalizedCSharp.Emit(module, CSharpProfile.Default)[0].Content;
    Assert.Multiple(() => {
      Assert.That(PrototypeFixture.InterpretedOutcome(module, new PrototypeCall("f", [])), Is.EqualTo(expected));
      Assert.That(GeneratedCSharp.Compile(text, false).Method("f").Invoke(null, []), Is.EqualTo(expected));
    });
  }

  // An array of strings or of arrays has no such global yet: refused by name, not ill-typed.
  [TestCase("val T = arrayOf(\"a${exp(0.0)}\", \"b\")\nfun f(): String = T[0]")]
  [TestCase("val T = arrayOf(doubleArrayOf(exp(1.0)), doubleArrayOf(2.0))\nfun f(): String = \"${T[0][0]}\"")]
  public void AnArrayOfOtherElements_IsRefused(string source) {
    var result = KotlinFrontend.Import("Snippet.kt", "import kotlin.math.*\n\n" + source);
    Assert.That(result.Diagnostics.Select(diagnostic => diagnostic.ToString()), Has.Some.Contains("PLY1630").And.Some.Contains("the property 'T' makes an array"));
  }

  // A value the static initializer holds stays one where no statement runs before it: floor is among its intrinsics.
  [Test]
  public void AStaticValue_StaysAStaticInitializer() {
    var module = Import(Loudness);
    Assert.Multiple(() => {
      Assert.That(Run("r"), Is.EqualTo("2.0"));
      Assert.That(module.Globals.Single(global => global.Name.EndsWith("R", StringComparison.Ordinal) && global.Type == IrType.F64).Initializer, Is.Not.Null);
      Assert.That(module.Globals.Single(global => global.Name.EndsWith("GATE", StringComparison.Ordinal)).Initializer, Is.Null);
    });
  }

  [Test]
  public void InCSharp_TheValuesAreKotlins() {
    var source = Loudness + "fun f(): String = gate() + \"|\" + coeff(1f) + \"|\" + others() + \"|\" + twice()";
    var text = LegalizedCSharp.Emit(Import(source), CSharpProfile.Default)[0].Content;
    Assert.That(GeneratedCSharp.Compile(text, false).Method("f").Invoke(null, []),
      Is.EqualTo("1.1724653045822981E-7|0.048770547|1.5536723984241867 1.718281828459045|2.3449306091645962E-7"));
  }
}
