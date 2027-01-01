using System.Linq;
using System.Numerics;
using NUnit.Framework;
using Polypiler.Backends.Testing;
using Polypiler.Core;
using Polypiler.Core.Backends.CSharp;
using Polypiler.Core.Frontends.JavaScript;
using Polypiler.Core.IR;
using Polypiler.Prototype.Testing;

namespace Polypiler.Tests.BigInt;

/// <summary>
/// A helper whose JSDoc states BigInt parameters, called with Numbers (#2677): the stated BigInt is a hint the calls decide, as a
/// stated 64-bit integer is (#1401), so <c>XorN(0x47, 0x50)</c> computes on Numbers as <c>checksum/xor-checksum.js</c> does. A helper
/// the file calls with Numbers here and BigInts there gets a copy per kind, and an operator BigInts have as well waits for an
/// operand no value has reached yet rather than make it a Number for good. <c>RotL64n</c> is the shape of <c>aead/ketje.js</c>'s
/// helpers, called with BigInts only. The expected values are node's.
/// </summary>
[TestFixture]
public sealed class JavaScriptBigIntHelperKindTests {

  private const string Source = """
    const Ops = {
      /**
       * @param {BigInt} a - First operand
       * @param {BigInt} b - Second operand
       * @returns {BigInt} a ^ b
       */
      XorN: function(a, b) { return a ^ b; },
      /**
       * @param {BigInt} value - the word
       * @param {int32} positions - how far
       * @returns {BigInt} the word rotated left in 64 bits
       */
      RotL64n: function(value, positions) {
        const mask = (1n << 64n) - 1n;
        const n = BigInt(positions & 63);
        return ((value << n) | (value >> (64n - n))) & mask;
      }
    };
    export function numbers() { return Ops.XorN(Ops.XorN(Ops.XorN(Ops.XorN(0x47, 0x50), 0x52), 0x4D), 0x43); }
    export function zeros() { return Ops.XorN(0, 0); }
    export function bigs() { return Ops.XorN(0x1234n, 0xFFn); }
    export function rotated() { return Ops.RotL64n(0x8000000000000001n, 4) & 0xFFFFn; }
    function twice(n) { return n <= 0 ? 0 : twice(n - 1) * 2 + 1; }
    export function recursion() { return twice(3); }
    """;

  private static readonly string[] Exports = ["numbers", "zeros", "bigs", "rotated", "recursion"];

  private static IrModule _module = null!;
  private static GeneratedCSharp _compiled = null!;

  [OneTimeSetUp]
  public static void Import() {
    var result = JavaScriptFrontend.Import("kinds.mjs", Source, Exports);
    Assert.That(result.Diagnostics.Where(diagnostic => diagnostic.Severity == DiagnosticSeverity.Error), Is.Empty, string.Join("; ", result.Diagnostics));
    Assert.That(IrVerifier.Verify(result.Module!), Is.Empty);
    _module = result.Module!;
    _compiled = GeneratedCSharp.Compile(LegalizedCSharp.Emit(_module, CSharpProfile.Default)[0].Content, false);
  }

  /// <summary>Happy path and boundaries: Numbers only, zeros, BigInts only, a 64-bit rotation of BigInts, and a recursion of Numbers.</summary>
  [TestCase("numbers", 75.0)]
  [TestCase("zeros", 0.0)]
  [TestCase("recursion", 7.0)]
  public void NumbersCalls_ComputeOnNumbers(string function, double expected) {
    Assert.That(System.Convert.ToDouble(IrInterpreter.Call(_module, function, [])), Is.EqualTo(expected));
    Assert.That(System.Convert.ToDouble(_compiled.Method(function).Invoke(null, [])), Is.EqualTo(expected));
  }

  /// <summary>Equivalence class of the kinds: the calls with BigInts compute on BigInts.</summary>
  [TestCase("bigs", 4811)]
  [TestCase("rotated", 24)]
  public void BigIntCalls_ComputeOnBigInts(string function, int expected) {
    // A BigInt of a range a 64-bit integer holds may be one; its value is what counts.
    Assert.That(IrInterpreter.Call(_module, function, [])!.ToString(), Is.EqualTo(new BigInteger(expected).ToString()));
    Assert.That(_compiled.Method(function).Invoke(null, [])!.ToString(), Is.EqualTo(new BigInteger(expected).ToString()));
    Assert.That(_module.Functions.Single(candidate => candidate.Name == function).ReturnType.IsBigInt || _module.Functions.Single(candidate => candidate.Name == function).ReturnType.IsLong, Is.True);
  }

  /// <summary>The helper the file calls with both kinds is two functions, one of Numbers and one of BigInts; the other keeps one.</summary>
  [Test]
  public void TheHelperOfBothKinds_IsCopiedPerKind() {
    var copies = _module.Functions.Where(function => function.Name.StartsWith("XorN", System.StringComparison.Ordinal)).ToList();
    Assert.That(copies.Select(function => function.Parameters[0].Type.IsBigInt).Order(), Is.EqualTo(new[] { false, true }));
    Assert.That(_module.Functions.Count(function => function.Name.StartsWith("RotL64n", System.StringComparison.Ordinal)), Is.EqualTo(1));
  }

  /// <summary>A helper the file calls with Numbers only is one function of Numbers, and an exported one is too.</summary>
  [TestCase(null)]
  [TestCase("f")]
  public void NumbersOnly_IsOneFunctionOfNumbers(string? exported) {
    const string source = "/**\n * @param {BigInt} a\n * @param {BigInt} b\n * @returns {BigInt}\n */\nfunction XorN(a, b) { return a ^ b; }\nexport function f() { return XorN(XorN(1, 2), 4); }";
    var result = JavaScriptFrontend.Import("numbers.mjs", source, exported is null ? null : [exported]);
    Assert.That(result.Diagnostics.Where(diagnostic => diagnostic.Severity == DiagnosticSeverity.Error), Is.Empty, string.Join("; ", result.Diagnostics));
    Assert.That(System.Convert.ToDouble(IrInterpreter.Call(result.Module!, "f", [])), Is.EqualTo(7.0));
    Assert.That(result.Module!.Functions.Single(function => function.Name.StartsWith("XorN", System.StringComparison.Ordinal)).Parameters[0].Type.IsBigInt, Is.False);
  }

  /// <summary>
  /// Equivalence classes of the operators over a helper's result: + and ~ of a call whose helper has not decided its result yet wait for
  /// it, as block/hpc.js and block/present.js compute (#2677), and a field the operator itself computes is a Number.
  /// </summary>
  [TestCase("export function f() { return Ops.Shl(1n, 4n) + 1n; }", "17")]
  [TestCase("export function f() { return ~Ops.Shl(0xFn, 4n) & 0xFFn; }", "15")]
  [TestCase("export function f() { const m = ~Ops.Shl(0xFn, 4n); return Ops.And(m, 0xFFn); }", "15")]
  [TestCase("class C { constructor() { this.count = 0; } step() { this.count = (this.count | 0) + 1; return this.count; } }\nexport function f() { const c = new C(); c.step(); return c.step(); }", "2")]
  public void AnOperatorOverAHelpersResult_WaitsForIt(string body, string expected) {
    const string helpers = "const Ops = {\n  /**\n   * @param {BigInt} value\n   * @param {BigInt} n\n   * @returns {BigInt}\n   */\n  Shl: function(value, n) { return value << n; },\n"
      + "  /**\n   * @param {BigInt} a\n   * @param {BigInt} b\n   * @returns {BigInt}\n   */\n  And: function(a, b) { return a & b; }\n};\n";
    var result = JavaScriptFrontend.Import("waits.mjs", helpers + body, ["f"]);
    Assert.That(result.Diagnostics.Where(diagnostic => diagnostic.Severity == DiagnosticSeverity.Error), Is.Empty, string.Join("; ", result.Diagnostics));
    Assert.That(IrInterpreter.Call(result.Module!, "f", [])!.ToString(), Is.EqualTo(expected));
  }

  /// <summary>Error path: one call that passes a Number and a BigInt together throws the TypeError it throws in JavaScript (#4387).</summary>
  [Test]
  public void ANumberBesideABigInt_Throws() {
    var result = JavaScriptFrontend.Import("mixed.mjs", "/**\n * @param {BigInt} a\n * @param {BigInt} b\n * @returns {BigInt}\n */\nfunction XorN(a, b) { return a ^ b; }\nexport function mixed() { return XorN(1, 2n); }", ["mixed"]);
    Assert.That(result.Diagnostics, Is.Empty);
    Assert.That(() => IrInterpreter.Call(result.Module!, "mixed", []), Throws.Exception.With.Message.Contains("Cannot mix BigInt and other types"));
  }

}
