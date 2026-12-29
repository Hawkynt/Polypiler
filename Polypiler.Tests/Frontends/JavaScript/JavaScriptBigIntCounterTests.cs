using System.Globalization;
using System.Linq;
using NUnit.Framework;
using Polypiler.Backends.Testing;
using Polypiler.Core;
using Polypiler.Core.Backends.CSharp;
using Polypiler.Core.Frontends.JavaScript;
using Polypiler.Core.IR;
using Polypiler.Prototype.Testing;

namespace Polypiler.Tests.Frontends.JavaScript;

/// <summary>
/// <c>BigInt</c> of the counter of a loop up from a non-negative start is a 64-bit integer of no sign where JSDoc states one (#2850):
/// nothing but the update writes the counter and the update only adds, so it never drops below its start, as the
/// <c>BigInt(r)</c> of a round of <c>block/darkcrypt-threefish512tw.js</c>, added to a stated <c>uint64</c>. The expected values are node's.
/// </summary>
[TestFixture]
public sealed class JavaScriptBigIntCounterTests {

  private const string Counted = """
    /** @param {uint64} a @param {uint64} b @returns {uint64} */
    function add(a, b) { return BigInt.asUintN(64, a + b); }
    /** @param {uint64} a @param {int32} s @returns {uint64} */
    function rotl(a, s) { return BigInt.asUintN(64, (a << BigInt(s)) | (a >> BigInt(64 - s))); }
    /** @param {int32} n @returns {string} */
    export function rounds(n) { let v = BigInt.asUintN(64, BigInt(n)); for (let r = 0; r < 18; r++) v = add(v, BigInt(r)); return String(v); }
    /** @param {int32} n @returns {string} */
    export function widest(n) { let v = BigInt.asUintN(64, BigInt(n)); for (let r = 1; r <= 63; ++r) v = add(rotl(v, 1), BigInt(r)); return String(v); }
    /** @param {int32} n @returns {string} */
    export function hoisted(n) { var v = BigInt.asUintN(64, BigInt(n)); for (var r = 2; r < 5; r++) v = add(v, BigInt(r)); return String(v); }
    /** @param {int64} a @param {int64} b @returns {int64} */
    function less(a, b) { return BigInt.asIntN(64, a * 3n - b); }
    /** @param {int32} n @returns {string} */
    export function signed(n) { let v = BigInt.asIntN(64, BigInt(n)); for (let r = 0; r < 4; r++) v = less(v, BigInt(r)) + (BigInt(r) - 5n) * -BigInt(r); return String(v); }
    """;

  private const string Refused = """
    /** @param {uint64} a @param {uint64} b @returns {uint64} */
    function add(a, b) { return BigInt.asUintN(64, a + b); }
    /** @param {uint64} a @param {int32} s @returns {uint64} */
    function rotl(a, s) { return BigInt.asUintN(64, (a << BigInt(s)) | (a >> BigInt(64 - s))); }
    /** @param {int32} n @returns {string} */
    export function below(n) { let v = BigInt.asUintN(64, BigInt(n)); for (let r = -1; r < 3; r++) v = add(v, BigInt(r)); return String(v); }
    /** @param {int32} n @returns {string} */
    export function down(n) { let v = BigInt.asUintN(64, BigInt(n)); for (let r = 3; r >= 0; r--) v = add(v, BigInt(r)); return String(v); }
    /** @param {int32} n @returns {string} */
    export function unknown(n) { let v = BigInt.asUintN(64, BigInt(n)); for (let r = n; r < 3; r++) v = add(v, BigInt(r)); return String(v); }
    """;

  private static readonly System.Lazy<IrModule> _module = new(() => {
    var imported = JavaScriptFrontend.Import("counters.mjs", Counted, null);
    Assert.That(imported.Diagnostics.Where(diagnostic => diagnostic.Severity == DiagnosticSeverity.Error), Is.Empty, string.Join("; ", imported.Diagnostics));
    Assert.That(IrVerifier.Verify(imported.Module!), Is.Empty);
    return imported.Module!;
  });

  private static readonly System.Lazy<GeneratedCSharp> _compiled = new(() => GeneratedCSharp.Compile(LegalizedCSharp.Emit(_module.Value, CSharpProfile.Default)[0].Content, false));

  /// <summary>
  /// Happy path, boundaries and equivalence classes: a counter from 0 below a literal, one from 1 up to 63 inclusive stepped by
  /// <c>++r</c>, one declared with <c>var</c>, and one beside signed 64-bit integers, each of the least, a small, a negative and the greatest <c>int32</c>.
  /// </summary>
  [TestCase("rounds", 0, "153")]
  [TestCase("rounds", 1, "154")]
  [TestCase("rounds", -1, "152")]
  [TestCase("rounds", 2147483647, "2147483800")]
  [TestCase("widest", 0, "18446744073709551551")]
  [TestCase("widest", 1, "9223372036854775744")]
  [TestCase("widest", -1, "13835058055282163647")]
  [TestCase("widest", 2147483647, "9223372037928517567")]
  [TestCase("hoisted", 0, "9")]
  [TestCase("hoisted", 1, "10")]
  [TestCase("hoisted", -1, "8")]
  [TestCase("hoisted", 2147483647, "2147483656")]
  [TestCase("signed", 0, "42")]
  [TestCase("signed", 1, "123")]
  [TestCase("signed", -1, "-39")]
  [TestCase("signed", 2147483647, "173946175449")]
  public void ABigIntOfACounterUpFromZeroOrMore_IsAUint64(string function, int n, string node) {
    Assert.That(System.Convert.ToString(IrInterpreter.Call(_module.Value, function, [n]), CultureInfo.InvariantCulture), Is.EqualTo(node), "interpreted");
    Assert.That(System.Convert.ToString(_compiled.Value.Method(function).Invoke(null, [n]), CultureInfo.InvariantCulture), Is.EqualTo(node), "C#");
  }

  /// <summary>Error paths: a counter from -1, which a BigInt of no sign cannot hold, a counter down, which falls below its start, and one from a parameter of unknown sign stay refused.</summary>
  [Test]
  public void ACounterFromBelowZeroOrUnknownOrDown_StaysRefused() {
    var imported = JavaScriptFrontend.Import("counters.mjs", Refused, null);
    Assert.That(imported.Diagnostics.Where(diagnostic => diagnostic.Severity == DiagnosticSeverity.Error).Select(diagnostic => diagnostic.Message),
      Has.Exactly(3).EndsWith("'int64 where uint64 is expected' is not supported yet"));
  }
}
