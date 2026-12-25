using System;
using System.Linq;
using NUnit.Framework;
using Polypiler.Cli;
using Polypiler.Core.Backends.Perl;
using Polypiler.Core.Frontends.JavaScript;
using Polypiler.Core.IR;

namespace Polypiler.Tests.Backends.Perl;

/// <summary>
/// The lane index of Cipher's asymmetric/cross.js KeccakF in Perl (#3344): <c>const i = 2 * x</c> shares its name with the
/// counter <c>i</c> of a later loop, an int32. O0030 makes the index an integer under a name of its own, so no read of a lane
/// passes the 2^53 guard of a float index. The expected values are node's on the same source.
/// </summary>
[TestFixture]
public sealed class PerlLaneIndexTests {

  private const string Source = """
    const kC = new Int32Array(10);
    /** @param {int32[]} s */
    function theta(s) {
      const c = kC;
      for (let x = 0; x < 5; ++x) {
        const i = 2 * x;
        c[i] = s[i] ^ s[i + 10];
        c[i + 1] = s[i + 1] ^ s[i + 11];
      }
      let sum = 0;
      for (let i = 0; i < 25; ++i) sum = (sum + s[2 * i] * (i + 1)) | 0;
      return (c[3] + c[8] + sum) | 0;
    }
    export function run(n) { const s = []; for (let k = 0; k < 50; ++k) s.push((n * 31 + k * 7) | 0); return theta(s); }
    """;

  private static readonly Lazy<IrModule> _module = new(() => JavaScriptFrontend.Import("lanes.mjs", Source).Module!);

  private static readonly Lazy<IrModule> _legalized = new(() => PerlEmitter.Legalize(_module.Value, () => PrecomputedImplementations.Module));

  private static readonly Lazy<string> _perl = new(() => PerlEmitter.Emit(_legalized.Value).Single(file => file.Path.EndsWith(".pm", StringComparison.Ordinal)).Content);

  [Test]
  public void TheLaneIndex_IsAnInteger() {
    Assert.That(PerlEmitter.Check(_legalized.Value), Is.Empty);
    Assert.That(_legalized.Value.Functions.Single(function => function.Name == "theta").Locals.Where(local => local.Name.StartsWith('i')).Select(local => local.Type),
      Is.All.EqualTo(IrType.I32));
    var start = _perl.Value.IndexOf("sub _theta ", StringComparison.Ordinal);
    Assert.That(start, Is.GreaterThanOrEqualTo(0));
    var theta = _perl.Value[start..];
    Assert.That(theta[..theta.IndexOf("\n}", StringComparison.Ordinal)], Does.Not.Contain("9007199254740992"));
  }

  [TestCase(0, 72948.0)]
  [TestCase(5, 123703.0)]
  [TestCase(-123456, -1243745996.0)]
  public void TheSum_IsNodes(int argument, double expected) {
    foreach (var module in new[] { _module.Value, _legalized.Value }) {
      object typed = module.Functions.Single(function => function.Name == "run").Parameters[0].Type.IsInteger ? (object)argument : (double)argument;
      Assert.That(Convert.ToDouble(IrInterpreter.Call(module, "run", [typed])), Is.EqualTo(expected));
    }
  }

}
