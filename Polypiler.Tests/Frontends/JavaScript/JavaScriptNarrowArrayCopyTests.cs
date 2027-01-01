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
/// An array of narrower numbers passed where an array of wider ones is expected, by a method that only reads it, is copied into
/// the wider type (#2519): Simplex-code's <c>DetectError</c> hands its bytes to <c>decode</c>, which another call widens to
/// doubles. The expected values are node's.
/// </summary>
[TestFixture]
[NonParallelizable]
public sealed class JavaScriptNarrowArrayCopyTests {

  private const string Source = """
    export class Weigh {
      /** @param {uint8[]} a @returns {number} */
      sum(a) { let s = 0; for (let i = 0; i < a.length; ++i) s += a[i] * (i + 1); return s; }
      /** @param {uint8[]} data @returns {number} */
      check(data) { return this.sum(data) + this.sum([0.25, data.length]) * 1000; }
      /** @param {int32[]} words @returns {number} */
      words(words) { return this.sum(words); }
    }
    """;

  private static ImportResult _imported = null!;
  private static GeneratedCSharp _compiled = null!;

  [OneTimeSetUp]
  public static void Import() {
    _imported = JavaScriptFrontend.Import("weigh.mjs", Source);
    Assert.That(_imported.Diagnostics.Where(diagnostic => diagnostic.Severity == DiagnosticSeverity.Error), Is.Empty, string.Join("; ", _imported.Diagnostics));
    Assert.That(IrVerifier.Verify(_imported.Module!), Is.Empty);
    _compiled = GeneratedCSharp.Compile(LegalizedCSharp.Emit(_imported.Module!, CSharpProfile.Default)[0].Content, false);
  }

  /// <summary>The method that reads takes the wider array; those that hand it theirs keep the arrays JSDoc states.</summary>
  [Test]
  public void TheParameters_KeepTheirTypes() {
    IrType Parameter(string name) => _imported.Module!.Functions.Single(function => function.Name == name).Parameters[^1].Type;
    Assert.That(Parameter("Weigh.sum"), Is.EqualTo(IrType.Array(IrType.F64)));
    Assert.That(Parameter("Weigh.check"), Is.EqualTo(IrType.Array(IrType.U8)));
    Assert.That(Parameter("Weigh.words"), Is.EqualTo(IrType.Array(IrType.I32)));
  }

  /// <summary>Happy path, boundaries and equivalence classes: no, one and three bytes up to 255, and words of either sign.</summary>
  [TestCase(new byte[0], 250.0)]
  [TestCase(new byte[] { 255 }, 2505.0)]
  [TestCase(new byte[] { 1, 2, 255 }, 7020.0)]
  public void Bytes_AreCopiedIntoDoubles(byte[] data, double expected)
    => Assert.That(Invoke("check", data), Is.EqualTo(expected));

  [TestCase(new int[0], 0.0)]
  [TestCase(new[] { -1 }, -1.0)]
  [TestCase(new[] { 70000, -2 }, 69996.0)]
  public void Words_AreCopiedIntoDoubles(int[] words, double expected)
    => Assert.That(Invoke("words", words), Is.EqualTo(expected));

  /// <summary>Error path: a method that writes an element of the parameter takes no copy, and the calls stay refused by name.</summary>
  [Test]
  public void WrittenParameter_IsRefused()
    => Assert.That(JavaScriptFrontend.Import("weigh.mjs", Source.Replace("sum(a) { let s = 0;", "sum(a) { a[0] = 1; let s = 0;", StringComparison.Ordinal))
      .Diagnostics.Select(diagnostic => diagnostic.Message), Has.Some.EqualTo("'uint8[] where float64[] is expected' is not supported yet"));

  private static double Invoke(string method, object argument) {
    var type = _compiled.Type("Weigh");
    return Convert.ToDouble(type.GetMethod(method)!.Invoke(Activator.CreateInstance(type), [argument]));
  }

}
