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
/// An array whose elements a method appends to a list, <c>l.push.apply(l, a)</c> or <c>l.push(...a)</c>, is only read there (#2849):
/// the list holds the elements, not the array, so a caller's narrower numbers are copied into the wider ones the method takes.
/// ed25519's <c>Feed</c> appends its data so. The expected values are node's.
/// </summary>
[TestFixture]
[NonParallelizable]
public sealed class JavaScriptAppendReadTests {

  private const string Source = """
    class Keep {
      constructor() { /** @type {number[]} */ this.items = []; }
      /** @param {uint8[]} d @returns {number} */ add(d) { this.items.push.apply(this.items, d); return this.items.length * 100 + this.items[0]; }
      /** @param {uint8[]} d @returns {number} */ spread(d) { this.items.push(...d); return this.items.length * 100 + this.items[this.items.length - 1]; }
    }
    export class Bag {
      /** @param {uint8[]} a @returns {number} */ one(a) { return new Keep().add(a); }
      /** @param {uint8[]} a @returns {number} */ two(a) { return new Keep().spread(a); }
      /** @param {uint8[]} data @returns {number} */
      check(data) { return this.one(data) + this.one([0.5, 9]) * 1000 + this.two(data) * 1000000 + this.two([2.5]) * 1000000000; }
    }
    """;

  private static GeneratedCSharp _compiled = null!;

  [OneTimeSetUp]
  public static void Import() {
    var imported = JavaScriptFrontend.Import("bag.mjs", Source);
    Assert.That(imported.Diagnostics.Where(diagnostic => diagnostic.Severity == DiagnosticSeverity.Error), Is.Empty, string.Join("; ", imported.Diagnostics));
    Assert.That(IrVerifier.Verify(imported.Module!), Is.Empty);
    _compiled = GeneratedCSharp.Compile(LegalizedCSharp.Emit(imported.Module!, CSharpProfile.Default)[0].Content, false);
  }

  /// <summary>Happy path and equivalence classes: push.apply and a spread push, of one byte and of three up to 255.</summary>
  [TestCase(new byte[] { 7 }, 102607200607.0)]
  [TestCase(new byte[] { 1, 2, 255 }, 103055200801.0)]
  public void AppendedBytes_AreCopiedIntoDoubles(byte[] data, double expected) {
    var type = _compiled.Type("Bag");
    Assert.That(Convert.ToDouble(type.GetMethod("check")!.Invoke(Activator.CreateInstance(type), [data])), Is.EqualTo(expected));
  }

  /// <summary>Error path: an array kept itself, not its elements, is no read, and the call stays refused by name.</summary>
  [Test]
  public void KeptArray_IsRefused()
    => Assert.That(JavaScriptFrontend.Import("bag.mjs", Source.Replace("this.items.push.apply(this.items, d);", "this.items.push.apply(this.items, d); this.kept = d;", StringComparison.Ordinal))
      .Diagnostics.Select(diagnostic => diagnostic.Message), Has.Some.EqualTo("'uint8[] where float64[] is expected' is not supported yet"));

  /// <summary>
  /// Rows appended to a list stay the caller's rows (#2849): a write through the list's row reaches the caller's, as node's 91.5
  /// says, so their array counts as kept, not as only read, and no copy of it is taken for the call.
  /// </summary>
  [Test]
  public void AppendedRows_StayShared() {
    var imported = JavaScriptFrontend.Import("rows.mjs", """
      class Keep {
        constructor() { /** @type {number[][]} */ this.items = []; }
        /** @param {number[][]} d @returns {number} */ add(d) { this.items.push(...d); this.items[0][0] = 9; return this.items.length; }
      }
      /** @returns {number[][]} */
      function fixedRows() { const r = [[2.5], [4]]; return r; }
      /** @returns {number} */
      export function run() { const grown = []; grown.push([1.5]); const k = new Keep(); const f = fixedRows(); k.add(f); k.add(grown); return f[0][0] * 10 + grown[0][0]; }
      """);
    Assert.That(imported.Diagnostics.Where(diagnostic => diagnostic.Severity == DiagnosticSeverity.Error), Is.Empty, string.Join("; ", imported.Diagnostics));
    var compiled = GeneratedCSharp.Compile(LegalizedCSharp.Emit(imported.Module!, CSharpProfile.Default)[0].Content, false);
    Assert.That(Convert.ToDouble(compiled.Method("run").Invoke(null, [])), Is.EqualTo(91.5));
  }

}
