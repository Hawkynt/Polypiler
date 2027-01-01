using System;
using System.Linq;
using NUnit.Framework;
using Polypiler.Backends.Testing;
using Polypiler.Core;
using Polypiler.Core.Backends.CSharp;
using Polypiler.Core.Frontends.JavaScript;
using Polypiler.Core.IR;
using Polypiler.Core.Optimize;
using Polypiler.Core.Optimize.Passes;
using Polypiler.Core.Optimize.Target;
using Polypiler.Core.Recognize;
using Polypiler.Prototype.Testing;

namespace Polypiler.Tests.Integer;

/// <summary>
/// <c>(a ^ b) &gt;&gt;&gt; 0</c> of two elements of a <c>Uint32Array</c> imports as u32(xor_i32(i32(a), i32(b))), which
/// O0001 folds to xor_u32(a, b) (#3648), as it does <c>&amp;</c> and <c>|</c>: the operators work bit by bit, so the
/// wraps only reinterpret the same 32 bits. The values on the boundaries 0, 2^31 - 1, 2^31 and 2^32 - 1 are node's,
/// before and after the optimizer, in the interpreter and in C#.
/// </summary>
[TestFixture]
public sealed class JavaScriptBitwiseWrapTests {

  private const string Source = """
    /** @param {number} a @param {number} b @param {number} op @returns {number} */
    export function mix(a, b, op) {
      const t = new Uint32Array(1);
      const s = new Uint32Array(1);
      t[0] = a;
      s[0] = b;
      if (op === 0) t[0] = (t[0] ^ s[0]) >>> 0;
      else if (op === 1) t[0] = (t[0] & s[0]) >>> 0;
      else t[0] = (t[0] | s[0]) >>> 0;
      return t[0];
    }
    """;

  private static IrModule _imported = null!;
  private static IrModule _optimized = null!;
  private static GeneratedCSharp _compiled = null!;

  [OneTimeSetUp]
  public static void Import() {
    var result = JavaScriptFrontend.Import("bitwise.mjs", Source);
    Assert.That(result.Diagnostics.Where(diagnostic => diagnostic.Severity == DiagnosticSeverity.Error), Is.Empty, string.Join("; ", result.Diagnostics));
    _imported = result.Module!;
    // The rules, the C# helpers bound in, then the passes, as translate runs them: O0001 is a pass over the legalized module.
    var ruled = Optimizer.Run(_imported, new OptimizerOptions { Target = RuleTarget.Neutral }).Module;
    _optimized = IrPassPipeline.Default.Run(LegalizedCSharp.Helpers(ruled, CSharpProfile.Default, null), new OptimizerOptions { Verify = true }).Module;
    Assert.That(IrVerifier.Verify(_optimized), Is.Empty);
    _compiled = GeneratedCSharp.Compile(LegalizedCSharp.Emit(_optimized, CSharpProfile.Default)[0].Content, false);
  }

  /// <summary>Happy path: after the optimizer no bitwise operator of the function is on 32-bit signed integers.</summary>
  [Test]
  public void Optimized_HasNoSignedBitwise() {
    var operators = IrTree.Nodes(_optimized.Functions.Single(function => function.Name == "mix").Body)
      .OfType<IrBinary>().Where(binary => binary.Op is IrBinaryOp.Xor or IrBinaryOp.And or IrBinaryOp.Or).ToList();
    Assert.That(operators.Select(binary => binary.Type), Is.EqualTo(new[] { IrType.U32, IrType.U32, IrType.U32 }));
  }

  /// <summary>Boundaries of the u32 operands, for each operator: node's values, before and after the fold and in C#.</summary>
  [TestCase(0.0, 0.0, 0.0, 0.0, 0.0)]
  [TestCase(2147483647.0, 2147483648.0, 4294967295.0, 0.0, 4294967295.0)]
  [TestCase(2147483647.0, 4294967295.0, 2147483648.0, 2147483647.0, 4294967295.0)]
  [TestCase(2147483648.0, 4294967295.0, 2147483647.0, 2147483648.0, 4294967295.0)]
  [TestCase(4294967295.0, 4294967295.0, 0.0, 4294967295.0, 4294967295.0)]
  [TestCase(2147483648.0, 2147483648.0, 0.0, 2147483648.0, 2147483648.0)]
  [TestCase(0.0, 2147483647.0, 2147483647.0, 0.0, 2147483647.0)]
  public void Mix_IsNodes(double a, double b, double xor, double and, double or) {
    foreach (var (op, expected) in new[] { (0.0, xor), (1.0, and), (2.0, or) }) {
      Assert.That(Convert.ToDouble(IrInterpreter.Call(_imported, "mix", [a, b, op])), Is.EqualTo(expected), $"imported {op}");
      Assert.That(Convert.ToDouble(IrInterpreter.Call(_optimized, "mix", [a, b, op])), Is.EqualTo(expected), $"optimized {op}");
      Assert.That(Convert.ToDouble(_compiled.Method("mix").Invoke(null, [a, b, op])), Is.EqualTo(expected), $"C# {op}");
    }
  }

}
