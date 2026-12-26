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
/// <c>toString()</c> of a character, an integer, a boolean and a string in the Kotlin frontend, also of a nullable one
/// and called safely: what a snippet computes in the interpreter, with what <c>kotlinc</c> 2.4.21 on the JVM printed
/// for the same snippet; the C#; and what is refused, a floating-point number among it, whose JVM text the subset does not write.
/// </summary>
[TestFixture]
public sealed class KotlinPrimitiveTextTests {

  private static IrModule Import(string source) {
    var result = KotlinFrontend.Import("Snippet.kt", source);
    return result.Module ?? throw new InvalidOperationException(string.Join(Environment.NewLine, result.Diagnostics));
  }

  // Each expected text is what kotlinc printed for the same snippet.
  [TestCase("a character", "fun f(): String = 'a'.toString() + 'b'.toString().length", "a1")]
  [TestCase("a character of a string", "fun f(): String = \"ab\"[1].toString() + \"ab\".first().toString()", "ba")]
  [TestCase("a character of a loop", "fun f(): String { var r = \"\"; for (c in \"xy\") r += c.toString().uppercase(); return r }", "XY")]
  [TestCase("a nullable character holding one", "fun g(c: Char?): String = c.toString()\nfun f(): String = g('z')", "z")]
  [TestCase("a nullable character holding none", "fun g(c: Char?): String = c.toString()\nfun f(): String = g(null)", "null")]
  [TestCase("a character called safely", "fun g(c: Char?): String? = c?.toString()\nfun f(): String = g('w') + \" \" + (g(null) == null)", "w true")]
  [TestCase("integers", "fun f(): String = Long.MIN_VALUE.toString() + 3.toByte().toString() + (-5).toShort().toString() + 7u.toString()", "-92233720368547758083-57")]
  [TestCase("a nullable Int", "fun g(n: Int?): String = n.toString()\nfun f(): String = g(null) + g(-7)", "null-7")]
  [TestCase("a Long called safely", "fun g(x: Long?): String? = x?.toString()\nfun f(): String = g(2L) + (g(null) == null)", "2true")]
  [TestCase("a boolean and a string", "fun f(): String = true.toString() + \"s\".toString()", "trues")]
  public void APrimitiveText_IsWhatKotlinWrites(string name, string source, string expected) {
    var module = Import(source);
    Assert.Multiple(() => {
      Assert.That(IrVerifier.Verify(module).Select(problem => problem.Message), Is.Empty, name);
      Assert.That(IrInterpreter.Instantiate(module).Call("f", []), Is.EqualTo(expected), name);
    });
  }

  [Test]
  public void PrimitiveTexts_RunInCSharp() {
    var module = Import("fun g(c: Char?): String = c.toString()\nfun h(c: Char?): String? = c?.toString()\nfun f(): String = 'a'.toString() + g(null) + g('z') + h('w') + (h(null) == null) + true.toString() + 7L.toString()");
    var text = LegalizedCSharp.Emit(module, CSharpProfile.Default)[0].Content;
    Assert.That(GeneratedCSharp.Compile(text, false).Method("f").Invoke(null, []), Is.EqualTo("anullzwtruetrue7"), text);
  }

  [TestCase("fun f(): String = 'a'.toString(16)")]
  [TestCase("fun f(): String = true.toString { }")]
  public void APrimitiveTextWithArguments_IsRefused(string source)
    => Assert.That(string.Join("\n", KotlinFrontend.Import("Snippet.kt", source).Diagnostics), Does.Contain("the member 'toString'"));

  // A floating-point number's JVM text (1.0E21, -0.0) is written for a data class's property only (#2599); a template refuses it, and so does this.
  [TestCase("fun f(): String = 1.5.toString()")]
  [TestCase("fun f(x: Float?): String = x.toString()")]
  [TestCase("fun f(x: Double?): String? = x?.toString()")]
  public void AFloatingPointText_IsRefused(string source)
    => Assert.That(string.Join("\n", KotlinFrontend.Import("Snippet.kt", source).Diagnostics), Does.Contain("PLY1620").And.Contain("is the JVM's"));

}
