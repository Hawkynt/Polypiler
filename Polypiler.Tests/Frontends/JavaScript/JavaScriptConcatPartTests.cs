using System;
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
/// <c>a.concat(b)</c> of Arrays whose length never changes (#2849): an Array of integers joined into one of doubles is copied into
/// doubles, and a receiver JSDoc states as an array joins as an Array does, as ed25519's <c>signature.slice(0, 32).concat(publicKey)</c>.
/// The expected values are node's.
/// </summary>
[TestFixture]
[NonParallelizable]
public sealed class JavaScriptConcatPartTests {

  private const string Source = """
    function weigh(data) { let t = 0; for (let i = 0; i < data.length; i++) t = (t * 31 + data[i]) % 1000003; return t; }
    /** @param {number[]} msg @returns {number} */
    export function after(msg) { const ints = [7, -1]; const all = msg.concat(ints); return all[all.length - 1] + all[0] * 0.5 + all.length; }
    /** @param {number[]} msg @returns {number} */
    export function before(msg) { const ints = [7, -1]; const all = ints.concat(msg); return all[all.length - 1] + all[0] * 0.5 + all.length; }
    /** @param {uint8[]} sig @param {uint8[]} pk @returns {number} */
    export function check(sig, pk) { const r = sig.slice(0, 2); return weigh(r.concat(pk)) + weigh(sig); }
    """;

  private static GeneratedCSharp _compiled = null!;

  [OneTimeSetUp]
  public static void Import() {
    var imported = JavaScriptFrontend.Import("concat.mjs", Source);
    Assert.That(imported.Diagnostics.Where(diagnostic => diagnostic.Severity == DiagnosticSeverity.Error), Is.Empty, string.Join("; ", imported.Diagnostics));
    Assert.That(IrVerifier.Verify(imported.Module!), Is.Empty);
    _compiled = GeneratedCSharp.Compile(LegalizedCSharp.Emit(imported.Module!, CSharpProfile.Default)[0].Content, false);
  }

  /// <summary>A receiver JSDoc states as an array joins as an Array does, concat being no method of a typed array (#2849).</summary>
  [TestCase(new byte[0], new byte[0], 0.0)]
  [TestCase(new byte[] { 1, 2, 3 }, new byte[] { 4 }, 2053.0)]
  [TestCase(new byte[] { 255, 0 }, new byte[] { 9, 9 }, 604877.0)]
  public void StatedReceiver_IsJoined(byte[] signature, byte[] key, double expected)
    => Assert.That(Convert.ToDouble(_compiled.Method("check").Invoke(null, [signature, key])), Is.EqualTo(expected));

  /// <summary>An Array of integers joined to one of doubles, as the receiver or as the argument, is copied into doubles (#2849).</summary>
  [TestCase(new double[0], 4.5)]
  [TestCase(new double[] { 2.5 }, 3.25)]
  [TestCase(new double[] { 1e300, -0.5, 3 }, 5e299)]
  public void IntegersJoinedToDoubles_AreWidened(double[] message, double expected)
    => Assert.That(Convert.ToDouble(_compiled.Method("after").Invoke(null, [message])), Is.EqualTo(expected));

  [TestCase(new double[0], 4.5)]
  [TestCase(new double[] { 2.5 }, 9.0)]
  [TestCase(new double[] { -0.5, 1e300 }, 1e300)]
  public void IntegersJoinedBeforeDoubles_AreWidened(double[] message, double expected)
    => Assert.That(Convert.ToDouble(_compiled.Method("before").Invoke(null, [message])), Is.EqualTo(expected));

}
