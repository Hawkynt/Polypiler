using System;
using System.Linq;
using NUnit.Framework;
using Polypiler.Cli;
using Polypiler.Core.Backends.Perl;
using Polypiler.Core.Frontends.JavaScript;
using Polypiler.Core.IR;
using Polypiler.Core.Optimize;
using Polypiler.Core.Optimize.Passes;

namespace Polypiler.Tests.Backends.Perl;

/// <summary>
/// Cipher's OpCodes.Not32 in Perl (#3355): a function that only returns <c>(~a) &gt;&gt;&gt; 0</c> is a wrapper as Xor32 is, so its
/// caller holds the complement and perl pays no sub call for it. The expected values are node's on the same source.
/// </summary>
[TestFixture]
public sealed class PerlUnaryWrapperTests {

  private const string Source = """
    const OpCodes = {
      /** @param {int32} a @param {int32} b @returns {uint32} */
      Xor32: function(a, b) { return (a ^ b) >>> 0; },
      /** @param {int32} a @returns {uint32} */
      Not32: function(a) { return (~a) >>> 0; },
    };
    /** @param {int32[]} s */
    function f(s) { return OpCodes.Xor32(s[0], OpCodes.Not32(s[1])); }
    export function run(n) { return f([n | 0, 5]); }
    """;

  private static readonly Lazy<IrModule> _module = new(() => JavaScriptFrontend.Import("op.mjs", Source).Module!);

  private static readonly Lazy<IrModule> _legalized = new(() => PerlEmitter.Legalize(_module.Value, () => PrecomputedImplementations.Module));

  [Test]
  public void TheComplement_IsWrittenInTheCaller() {
    Assert.That(PerlEmitter.Check(_legalized.Value), Is.Empty);
    var calls = IrTree.Nodes(_legalized.Value.Functions.Single(function => function.Name == "f").Body).OfType<IrCall>().Select(call => call.Function);
    Assert.That(calls, Has.None.EqualTo("Not32").And.None.EqualTo("Xor32"));
    var perl = PerlEmitter.Emit(_legalized.Value).Single(file => file.Path.EndsWith(".pm", StringComparison.Ordinal)).Content;
    var start = perl.IndexOf("sub _f ", StringComparison.Ordinal);
    Assert.That(start, Is.GreaterThanOrEqualTo(0));
    Assert.That(perl[start..][..perl[start..].IndexOf("\n}", StringComparison.Ordinal)], Does.Not.Contain("not32("));
  }

  /// <summary>
  /// Not32(7), the mask of siphash128.js: the value stands in the caller, and the passes fold on in it, as before the complement was
  /// a wrapper - the function is one they look into only because its call was evaluated.
  /// </summary>
  [Test]
  public void TheComplementOfAConstant_IsItsValue_AndTheCallerIsFolded() {
    const string source = """
      /** @param {int32} a @returns {uint32} */
      function Not32(a) { return (~a) >>> 0; }
      /** @param {int32} n @returns {uint32} */
      export function run(n) { return (n & Not32(7)) >>> 0; }
      """;
    var legalized = PerlEmitter.Legalize(JavaScriptFrontend.Import("mask.mjs", source).Module!, () => PrecomputedImplementations.Module);
    var optimized = IrPassPipeline.Default.Run(legalized, new OptimizerOptions());
    Assert.That(optimized.Applications.Select(application => application.Id), Does.Contain("O0002"));
    var body = IrTree.Nodes(optimized.Module.Functions.Single(function => function.Name == "run").Body).ToList();
    Assert.That(body.OfType<IrUnary>(), Is.Empty);
    Assert.That(body.OfType<IrCall>(), Is.Empty);
    foreach (var (argument, expected) in new[] { (0, 0L), (15, 8L), (-1, 4294967288L), (int.MinValue, 2147483648L) }) {
      var parameter = optimized.Module.Functions.Single(function => function.Name == "run").Parameters[0].Type;
      Assert.That(Convert.ToInt64(IrInterpreter.Call(optimized.Module, "run", [parameter.IsInteger ? (object)argument : (double)argument])), Is.EqualTo(expected), $"run({argument})");
    }
  }

  [TestCase(0, 4294967290.0)]
  [TestCase(-1, 5.0)]
  [TestCase(int.MaxValue, 2147483653.0)]
  [TestCase(123, 4294967169.0)]
  public void TheResult_IsNodes(int argument, double expected) {
    foreach (var module in new[] { _module.Value, _legalized.Value }) {
      object typed = module.Functions.Single(function => function.Name == "run").Parameters[0].Type.IsInteger ? (object)argument : (double)argument;
      Assert.That(Convert.ToDouble(IrInterpreter.Call(module, "run", [typed])), Is.EqualTo(expected));
    }
  }

}
