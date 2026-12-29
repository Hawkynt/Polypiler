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
/// A getter without a declared type has the type of its expression body, as Kotlin reads it (#4359): of the constructor's
/// properties, of a getter before it, a String, a Boolean, a Float, a Char, private, of an object. The outcomes are those
/// of <c>kotlinc</c> 2.4.21 on Temurin 27.
/// </summary>
[TestFixture]
public sealed class KotlinUntypedGettersTests {

  private const string Getters = "class Signal(val samples: FloatArray, val channels: Int, val rate: Int, val name: String) {\n    val frames get() = samples.size / channels\n    val seconds get() = frames.toDouble() / rate\n    val label get() = \"$name@$rate\"\n    val stereo get() = channels == 2\n    val peak get() = samples.maxOrNull() ?: 0f\n    val first get() = name[0]\n    private val half get() = frames / 2\n    fun halves(): Int = half * 2\n}\n\nobject Rates {\n    val base = 48000\n    val doubled get() = base * 2L\n}\n\nfun f(): String {\n    val s = Signal(floatArrayOf(0.5f, -0.25f, 1f, 0f, 0.75f, 0.1f), 2, 3, \"tone\")\n    return \"${s.frames} ${s.seconds} ${s.label} ${s.stereo} ${s.peak} ${s.first} ${s.halves()} ${Rates.doubled} ${s.frames + 1}\"\n}\n\n";

  private const string Expected = "3 1.0 tone@3 true 1.0 t 2 96000 4";

  private static IrModule Import(string source) {
    var result = KotlinFrontend.Import("Snippet.kt", source);
    return result.Module ?? throw new InvalidOperationException(string.Join(Environment.NewLine, result.Diagnostics));
  }

  [Test]
  public void UntypedGetters_HaveTheirExpressionsType()
    => Assert.That(PrototypeFixture.InterpretedOutcome(Import(Getters), new PrototypeCall("f", [])), Is.EqualTo(Expected));

  [Test]
  public void InCSharp_UntypedGettersHaveTheirExpressionsType() {
    var text = LegalizedCSharp.Emit(Import(Getters), CSharpProfile.Default)[0].Content;
    Assert.That(GeneratedCSharp.Compile(text, false).Method("f").Invoke(null, []), Is.EqualTo(Expected));
  }

  // A block body needs a declared type, as kotlinc says: "this property must have an explicit type".
  [Test]
  public void AnUntypedGetterWithABlockBody_IsRefused()
    => Assert.That(string.Join("\n", KotlinFrontend.Import("Snippet.kt", "class B(val n: Int) {\n    val twice get() { return n * 2 }\n}\nfun f(): Int = B(2).twice").Diagnostics.Select(diagnostic => diagnostic.Message)),
      Does.Contain("a getter with a block body and no declared type"));
}
