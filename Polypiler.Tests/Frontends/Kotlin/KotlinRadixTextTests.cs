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
/// <c>toString(radix)</c> of the signed integers in the Kotlin frontend (#2920): what a snippet computes in the
/// interpreter, with what <c>kotlinc</c> 2.4.21 on the JVM printed for the same snippet; the C#; and what is refused.
/// </summary>
[TestFixture]
public sealed class KotlinRadixTextTests {

  private static IrModule Import(string source) {
    var result = KotlinFrontend.Import("Snippet.kt", source);
    return result.Module ?? throw new InvalidOperationException(string.Join(Environment.NewLine, result.Diagnostics));
  }

  // Each expected text is what kotlinc printed for the same snippet.
  [TestCase("hexadecimal", "fun f(): String = 255.toString(16) + \" \" + (-255).toString(16)", "ff -ff")]
  [TestCase("the smallest Int", "fun f(): String = Int.MIN_VALUE.toString(2)", "-10000000000000000000000000000000")]
  [TestCase("the largest Int in radix 36", "fun f(): String = Int.MAX_VALUE.toString(36) + \" \" + 35.toString(36)", "zik0zj z")]
  [TestCase("zero", "fun f(): String = 0.toString(7)", "0")]
  [TestCase("the smallest Long", "fun f(): String = Long.MIN_VALUE.toString(16) + \" \" + (-1L).toString(36)", "-8000000000000000 -1")]
  [TestCase("a Byte and a Short", "fun f(): String = (-1).toByte().toString(16) + \" \" + 300.toShort().toString(2)", "-1 100101100")]
  [TestCase("a radix below 2", "fun f(): String = try { 5.toString(1) } catch (e: IllegalArgumentException) { \"\" + e.message }", "radix 1 was not in valid range 2..36")]
  [TestCase("a radix above 36", "fun f(): String = try { 5.toString(37) } catch (e: IllegalArgumentException) { \"\" + e.message }", "radix 37 was not in valid range 2..36")]
  public void ARadixText_IsWhatKotlinWrites(string name, string source, string expected) {
    var module = Import(source);
    Assert.Multiple(() => {
      Assert.That(IrVerifier.Verify(module).Select(problem => problem.Message), Is.Empty, name);
      Assert.That(IrInterpreter.Instantiate(module).Call("f", []), Is.EqualTo(expected), name);
    });
  }

  [Test]
  public void RadixTexts_RunInCSharp() {
    var module = Import("fun f(): String = 255.toString(16) + \" \" + Int.MIN_VALUE.toString(36) + \" \" + Long.MIN_VALUE.toString(16) + \" \" + (try { 5.toString(37) } catch (e: IllegalArgumentException) { \"\" + e.message })");
    var text = LegalizedCSharp.Emit(module, CSharpProfile.Default)[0].Content;
    Assert.That(GeneratedCSharp.Compile(text, false).Method("f").Invoke(null, []), Is.EqualTo("ff -zik0zk -8000000000000000 radix 37 was not in valid range 2..36"), text);
  }

  [Test]
  public void ARadixTextOfAnUnsignedInteger_IsRefused()
    => Assert.That(string.Join("\n", KotlinFrontend.Import("Snippet.kt", "fun f(): String = 5u.toString(16)").Diagnostics), Does.Contain("the member 'toString'"));

}
