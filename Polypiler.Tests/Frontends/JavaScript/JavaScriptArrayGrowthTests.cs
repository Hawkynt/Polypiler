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
/// An Array written past its length grows (#2431), as ECMA-262 §10.4.2.1 grows it: one the function makes is a list unless
/// every write of an element is proven inside its length - a literal index below it, the counter of a <c>for</c> loop up to
/// below a literal no greater, below <c>a.length</c> or below the unchanged length it was made with. The expected values are node's.
/// </summary>
[TestFixture]
public sealed class JavaScriptArrayGrowthTests {

  private const string Source = """
    export function empty(n) { const a = []; for (let i = 0; i < n; i++) a[i] = i * 2; return a.length * 100 + (n > 0 ? a[n - 1] : 0); }
    export function past(n) { const a = new Array(6); for (let i = 0; i < a.length; i++) a[i] = 0; for (let i = 0; i < 4; i++) { a[2 * i] = i + n; a[2 * i + 1] = i; } return a.length * 1000 + a[7] * 100 + a[6]; }
    export function atLength(n) { const a = new Array(2); a[0] = 1; a[1] = 2; a[n] = 7; return a.length * 10 + a[n]; }
    function literalBound() { const a = new Array(4); for (let i = 0; i < 4; i++) a[i] = i; return a; }
    function namedBound(n) { const a = new Array(n); for (let i = 0; i < n; i++) a[i] = i; return a; }
    function lengthBound(n) { const a = [0, 0, 0]; for (let i = 0; i < a.length; i++) a[i] = n; a[1] = 5; return a; }
    export function proven(n) { return literalBound()[3] + namedBound(n).length * 10 + lengthBound(n)[1] * 100; }
    function boxes(n) { const a = new Array(2); a[0] = 1; a[1] = 2; a[n] = 3; const b = [4, 5]; return [a, b]; }
    export function nested(n) { const t = boxes(n); return t[0].length * 100 + t[1][1] * 10 + t[0][n]; }
    export function pushed(n) { const parts = []; const grown = []; for (let i = 0; i < n; i++) grown.push(i); const fixed = [7, 8]; parts.push(grown); parts.push(fixed); return parts[0].length * 100 + parts[1][1] * 10 + parts.length; }
    /** @returns {uint32[][]} */
    function table(n) { const a = []; for (let i = 0; i < n; i++) a.push(i); return [a, [9]]; }
    export function stated(n) { const t = table(n); return t[0].length * 10 + t[1][0]; }
    /** @param {int32[]} lengths */
    function largest(lengths) { let m = 0; for (let i = 0; i < lengths.length; i++) if (lengths[i] > m) m = lengths[i]; return m; }
    function grownLengths(n) { const a = new Array(2); a[0] = 1; a[1] = 2; a[n] = 4 + n; return a; }
    export function copiedIn(n) { const typed = new Int32Array(3); typed[1] = 5; return largest(grownLengths(n)) * 10 + largest(typed) + typed[1]; }
    export function bigs(n) { const a = new Array(2); a[0] = 1n; a[1] = 2n; a[n] = 5n; return Number(a[n] + BigInt(a.length)); }
    function scoped() { const a = new Array(3); for (let i = 0; i < 3; i++) a[i] = i; const b = []; for (let i = 0; i < 4; i += 2) b.push(i); return a; }
    """;

  private static ImportResult _imported = null!;
  private static GeneratedCSharp _compiled = null!;

  [OneTimeSetUp]
  public static void Import() {
    _imported = JavaScriptFrontend.Import("growth.mjs", Source);
    Assert.That(_imported.Diagnostics.Where(diagnostic => diagnostic.Severity == DiagnosticSeverity.Error), Is.Empty, string.Join("; ", _imported.Diagnostics));
    Assert.That(IrVerifier.Verify(_imported.Module!), Is.Empty);
    _compiled = GeneratedCSharp.Compile(LegalizedCSharp.Emit(_imported.Module!, CSharpProfile.Default)[0].Content, false);
  }

  /// <summary>
  /// Happy path, boundaries and equivalence classes: <c>[]</c> filled by index from none to three elements, an Array of six
  /// written up to index 7 as feal.js writes its subkeys, a write at the length that appends and one inside, and Arrays
  /// whose writes are proven inside.
  /// </summary>
  [TestCase("empty", 0.0, 0.0)]
  [TestCase("empty", 1.0, 100.0)]
  [TestCase("empty", 3.0, 304.0)]
  [TestCase("past", 0.0, 8303.0)]
  [TestCase("past", 3.0, 8306.0)]
  [TestCase("atLength", 0.0, 27.0)]
  [TestCase("atLength", 1.0, 27.0)]
  [TestCase("atLength", 2.0, 37.0)]
  [TestCase("proven", 0.0, 503.0)]
  [TestCase("proven", 3.0, 533.0)]
  [TestCase("nested", 0.0, 253.0)]
  [TestCase("nested", 2.0, 353.0)]
  [TestCase("pushed", 0.0, 82.0)]
  [TestCase("pushed", 2.0, 282.0)]
  [TestCase("stated", 0.0, 9.0)]
  [TestCase("stated", 2.0, 29.0)]
  [TestCase("copiedIn", 0.0, 50.0)]
  [TestCase("copiedIn", 2.0, 70.0)]
  [TestCase("bigs", 0.0, 7.0)]
  [TestCase("bigs", 2.0, 8.0)]
  public void ArrayWrittenPastItsLength_Grows(string function, double argument, double expected) {
    Assert.That(Convert.ToDouble(IrInterpreter.Call(_imported.Module!, function, [argument])), Is.EqualTo(expected));
    Assert.That(Convert.ToDouble(_compiled.Method(function).Invoke(null, [argument])), Is.EqualTo(expected));
  }

  /// <summary>Equivalence classes: an Array whose writes are proven inside its length stays a fixed array.</summary>
  [TestCase("literalBound")]
  [TestCase("namedBound")]
  [TestCase("lengthBound")]
  [TestCase("scoped")]
  public void ArrayWrittenInside_StaysFixed(string function)
    => Assert.That(_imported.Module!.Functions.Single(candidate => candidate.Name == function).ReturnType.IsArray, Is.True);

  /// <summary>
  /// Error path: a write past the length and one more of an Array new Array(n) makes, which leaves a hole in JavaScript, still traps:
  /// the holes of new Array(n) read as zeros, and only an Array made empty or of its elements grows with holes (#2732).
  /// </summary>
  [Test]
  public void WriteLeavingAHoleInANewArray_Traps()
    => Assert.That(() => IrInterpreter.Call(_imported.Module!, "atLength", [3.0]), Throws.InstanceOf<IrTrapException>());

  /// <summary>
  /// Equivalence classes of arrays of arrays: an Array that grows makes the literal it is listed in, the list it is pushed into
  /// and the arrays listed beside it lists, and a parameter both a list and a typed array reach, which the function only reads, a list.
  /// </summary>
  [TestCase("boxes", true)]
  [TestCase("table", true)]
  [TestCase("largest", false)]
  public void ArrayOfAGrowingArray_IsAList(string function, bool result) {
    var imported = _imported.Module!.Functions.Single(candidate => candidate.Name == function);
    var type = result ? imported.ReturnType : imported.Parameters[0].Type;
    Assert.That(type.IsList, Is.True);
    if (result)
      Assert.That(type.Element!.IsList, Is.True);
  }

  /// <summary>
  /// Error path: a parameter both a list and a typed array the caller keeps reach is refused where the function writes an element of
  /// it, hands it on to one that writes it or calls a method of it - the copy would hide the write from the caller, which reads the
  /// typed array after.
  /// </summary>
  [TestCase("lengths[0] = 0; return lengths.length;")]
  [TestCase("lengths[0]++; return 0;")]
  [TestCase("return other(lengths);")]
  [TestCase("return lengths.indexOf(1);")]
  [TestCase("delete lengths[0]; return 0;")]
  [TestCase("for (lengths[0] of [1]) {} return 0;")]
  [TestCase("[lengths[0]] = [1]; return 0;")]
  [TestCase("return lengths.byteLength;")]
  public void ListAndTypedArrayIntoAParameterNotOnlyRead_AreRefused(string body)
    => Assert.That(Errors(body, true), Has.Some.Contains("int32[] another place may hold where a list is expected"));

  /// <summary>
  /// Equivalence class of the typed arrays: a new one nothing else holds may be copied into the list the parameter is, whatever the
  /// function does with it, since nobody is left to see the copy differ.
  /// </summary>
  [TestCase("lengths[0] = 0; return lengths.length;")]
  [TestCase("return other(lengths);")]
  [TestCase("return lengths.indexOf(1);")]
  public void ListAndANewTypedArrayIntoAParameterNotOnlyRead_AreAList(string body)
    => Assert.That(Errors(body), Is.Empty);

  /// <summary>
  /// Equivalence classes of reads: an element, the length, and the name as a key or a property of something else, or
  /// as a variable of a nested function that declares its own, are reads only, and so is a hand-over to a function that only
  /// reads it (#2756).
  /// </summary>
  [TestCase("return lengths[0] + lengths.length;")]
  [TestCase("return reader(lengths);")]
  [TestCase("const o = { lengths: 2 }; return o.lengths + lengths[1];")]
  [TestCase("const f = () => { const lengths = [1]; lengths[0] = 2; return lengths[0]; }; return f() + lengths[0];")]
  public void ListAndTypedArrayIntoAParameterOnlyRead_AreAList(string body)
    => Assert.That(Errors(body), Is.Empty);

  private static string[] Errors(string body, bool kept = false) {
    var caller = kept
      ? "export function run(n) { const t = new Int32Array(2); const r = used(t); return used(grown(n)) + r + t[0]; }"
      : "export function run(n) { return used(grown(n)) + used(new Int32Array(2)); }";
    var source = $$"""
      /** @param {int32[]} values */
      function other(values) { values[0] = 9; return values.length; }
      /** @param {int32[]} values */
      function reader(values) { return values[0] + values.length; }
      /** @param {int32[]} lengths */
      function used(lengths) { {{body}} }
      function grown(n) { const a = new Array(2); a[n] = 1; return a; }
      {{caller}}
      """;
    var imported = JavaScriptFrontend.Import("copied.mjs", source);
    return [.. imported.Diagnostics.Where(diagnostic => diagnostic.Severity == DiagnosticSeverity.Error).Select(diagnostic => diagnostic.Message)];
  }

}
