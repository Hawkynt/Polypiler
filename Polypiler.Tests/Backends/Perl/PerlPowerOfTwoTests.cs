using System;
using System.Linq;
using NUnit.Framework;
using Polypiler.Cli;
using Polypiler.Core.Backends.Perl;
using Polypiler.Core.Frontends.JavaScript;
using Polypiler.Core.IR;

namespace Polypiler.Tests.Backends.Perl;

/// <summary>
/// A power of 2 in Perl (#3180): Perl has no correctly rounded <c>pow</c>, so a power is the portable
/// implementation, which is slow there; <c>Math.pow(2, k)</c> of packing code is <c>Exp2</c> instead.
/// </summary>
[TestFixture]
public sealed class PerlPowerOfTwoTests {

  // The shape of Pack in Cipher's asymmetric/cross.js:994.
  private const string Source = """
    export function squeeze(values, count, bits) {
      let sum = 0;
      for (let i = 0; i < count; ++i) {
        const bitPos = i * bits;
        sum += values[i] * Math.pow(2, bitPos % 8);
      }
      return sum;
    }
    export function raise(x, y) { return Math.pow(x, y); }
    export function check() { return squeeze([1, 2, 3, 4, 5], 5, 3); }
    """;

  private static readonly Lazy<IrModule> _module = new(() => JavaScriptFrontend.Import("pack.mjs", Source).Module!);

  private static readonly Lazy<IrModule> _legalized = new(() => PerlEmitter.Legalize(_module.Value, () => PrecomputedImplementations.Module));

  private static readonly Lazy<string> _perl = new(() => PerlEmitter.Emit(_legalized.Value).Single(file => file.Path.EndsWith(".pm", StringComparison.Ordinal)).Content);

  /// <summary>The text of a sub of the emitted module, up to its closing brace.</summary>
  private static string Sub(string name) {
    var start = _perl.Value.IndexOf($"sub {name} ", StringComparison.Ordinal);
    Assert.That(start, Is.GreaterThanOrEqualTo(0), name);
    var text = _perl.Value[start..];
    return text[..text.IndexOf("\n}", StringComparison.Ordinal)];
  }

  [Test]
  public void APowerOfTwo_CallsNoPow() {
    Assert.That(PerlEmitter.Check(_legalized.Value), Is.Empty);
    Assert.That(Sub("squeeze"), Does.Contain("_float_exp2(").And.Not.Contain("_float_pow"));
  }

  [Test]
  public void APowerOfAnotherBase_StaysPow()
    => Assert.That(Sub("raise"), Does.Contain("_float_pow"));

  [Test]
  public void ThePackedSum_IsTheSame() {
    // bitPos % 8 is 0, 3, 6, 1, 4: 1 + 2*8 + 3*64 + 4*2 + 5*16 = 297, as the module before the legalization computes it.
    Assert.That(IrInterpreter.Call(_module.Value, "check", []), Is.EqualTo(297.0));
    Assert.That(IrInterpreter.Call(_legalized.Value, "check", []), Is.EqualTo(297.0));
  }

}
