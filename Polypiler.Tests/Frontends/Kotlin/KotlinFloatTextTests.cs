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
/// The text of a <c>Float</c> and a <c>Double</c> in a template, a concatenation, <c>toString()</c>, <c>println</c>,
/// <c>%s</c> and a collection's text in the Kotlin frontend (#3304), the JVM's (<c>Double.toString</c> of JDK 19 on):
/// what a snippet computes in the interpreter, with what <c>kotlinc</c> 2.4.21 on JDK 27 printed for the same snippet;
/// and the C#.
/// </summary>
[TestFixture]
public sealed class KotlinFloatTextTests {

  private static IrModule Import(string source) {
    var result = KotlinFrontend.Import("Snippet.kt", source);
    return result.Module ?? throw new InvalidOperationException(string.Join(Environment.NewLine, result.Diagnostics));
  }

  // Each expected text is what kotlinc printed for the same snippet.
  [TestCase("a template, a concatenation and toString", "fun f(): String = \"${1.5} \" + 2.0 + \" \" + 1.0f.toString() + \" \" + 0.1f + \" \" + (1f/3) + \" \" + 1.0/3", "1.5 2.0 1.0 0.1 0.33333334 0.3333333333333333")]
  [TestCase("the edges of the plain layout", "fun f(): String = \"${1e-3} ${9.99e-4} ${9999999.0} ${9999999.5} ${1e7} ${1e-3f} ${9.99e-4f} ${9999999f} ${1e7f}\"", "0.001 9.99E-4 9999999.0 9999999.5 1.0E7 0.001 9.99E-4 9999999.0 1.0E7")]
  [TestCase("the smallest numbers, two digits where one would do", "fun f(): String = \"${Double.MIN_VALUE} ${2*Double.MIN_VALUE} ${3*Double.MIN_VALUE} ${Float.MIN_VALUE} ${3*Float.MIN_VALUE}\"", "4.9E-324 9.9E-324 1.5E-323 1.4E-45 4.2E-45")]
  [TestCase("the largest numbers and the edges of the normal ones", "fun f(): String = \"${Double.MAX_VALUE} ${Float.MAX_VALUE} ${2.2250738585072014E-308} ${2.225073858507201E-308} ${1.17549435E-38f}\"", "1.7976931348623157E308 3.4028235E38 2.2250738585072014E-308 2.225073858507201E-308 1.1754944E-38")]
  [TestCase("not a number, the infinities, the zeros and whole numbers", "fun f(): String = \"${Double.NaN} ${Double.POSITIVE_INFINITY} ${Float.NEGATIVE_INFINITY} ${-0.0} ${0.0f} ${Long.MAX_VALUE.toDouble()} ${16777217f}\"", "NaN Infinity -Infinity -0.0 0.0 9.223372036854776E18 1.6777216E7")]
  [TestCase("nullable numbers", "fun g(x: Double?): String = \"$x\"\nfun h(x: Float?): String? = x?.toString()\nfun f(): String = g(null) + \" \" + g(-2.5) + \" \" + h(null) + \" \" + h(0.3f)", "null -2.5 null 0.3")]
  [TestCase("the text of collections and of data classes", "data class P(val a: Double, val b: Float?)\nfun f(): String = listOf(1.5, -0.0).toString() + \" \" + mapOf(1 to 0.5f) + \" \" + P(1e10, null) + \" \" + P(0.25, 1.5f)", "[1.5, -0.0] {1=0.5} P(a=1.0E10, b=null) P(a=0.25, b=1.5)")]
  [TestCase("%s of format", "fun f(): String = \"%s|%s\".format(1.5, 1e-5f)", "1.5|1.0E-5")]
  [TestCase("the exponents", "fun f(): String = 1.0E23.toString() + \" \" + 123456789.0 + \" \" + 1.0E21", "1.0E23 1.23456789E8 1.0E21")]
  public void AFloatingPointText_IsWhatKotlinWrites(string name, string source, string expected) {
    var module = Import(source);
    Assert.Multiple(() => {
      Assert.That(IrVerifier.Verify(module).Select(problem => problem.Message), Is.Empty, name);
      Assert.That(IrInterpreter.Instantiate(module).Call("f", []), Is.EqualTo(expected), name);
    });
  }

  [Test]
  public void FloatingPointTexts_RunInCSharp() {
    var module = Import("fun g(x: Double?): String = \"$x\"\nfun f(): String = \"${1.5} ${1e7} ${9999999.0} ${Double.MIN_VALUE} ${0.1f} ${-0.0} ${Double.NaN} \" + g(null) + \" \" + listOf(2.5f) + \" \" + 1e-5.toString()");
    var text = LegalizedCSharp.Emit(module, CSharpProfile.Default)[0].Content;
    Assert.That(GeneratedCSharp.Compile(text, false).Method("f").Invoke(null, []), Is.EqualTo("1.5 1.0E7 9999999.0 4.9E-324 0.1 -0.0 NaN null [2.5] 1.0E-5"), text);
  }

  // println writes the same text as a template: kotlinc printed 0.5 and 1.0E-5.
  [Test]
  public void APrintedFloatingPointNumber_IsItsText() {
    var module = Import("fun main() {\n  println(0.5)\n  println(1e-5f)\n}\nfun f(): String = \"${0.5} ${1e-5f}\"");
    var printed = module.Functions.SelectMany(function => IrClosures.Within(function.Body)).OfType<IrWriteLine>().Select(write => write.Value).ToList();
    Assert.Multiple(() => {
      Assert.That(IrVerifier.Verify(module).Select(problem => problem.Message), Is.Empty);
      Assert.That(printed, Has.Count.EqualTo(2).And.All.InstanceOf<IrCall>());
      Assert.That(IrInterpreter.Instantiate(module).Call("f", []), Is.EqualTo("0.5 1.0E-5"));
    });
  }

  // The Formatter's other conversions of a number stay outside the subset; %f is in it (#4415).
  [Test]
  public void AScientificFormatOfADouble_IsRefused()
    => Assert.That(string.Join("\n", KotlinFrontend.Import("Snippet.kt", "fun f(x: Double): String = \"%e\".format(x)").Diagnostics), Does.Contain("PLY1630"));

}
