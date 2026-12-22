using System.Linq;
using NUnit.Framework;
using Polypiler.Backends.Testing;
using Polypiler.Core;
using Polypiler.Core.Backends.CSharp;
using Polypiler.Core.Frontends.JavaScript;
using Polypiler.Core.IR;
using Polypiler.Prototype.Testing;

namespace Polypiler.Tests.Collections;

/// <summary>
/// An empty Array stored into a field and filled through it (#2632) - <c>this.rk = roundKeys</c> of <c>block/clefia.js</c>,
/// <c>this.cvStack = newCvStack()</c> of the BLAKE3 files - is the array of the field, and <c>pop</c> of a list of arrays, lists
/// or strings gives null for undefined (#2633). The expected values are node's.
/// </summary>
[TestFixture]
public sealed class JavaScriptFilledThroughTests {

  private const string Rows = """
    export class K {
      constructor() { /** @type {uint32[][]|null} */ this.rk = null; }
      /** @param {number} n @returns {void} */
      setup(n) {
        /** @type {uint8[][]} */
        const roundKeys = [];
        this.rk = roundKeys;
        for (let i = 0; i < n; i++) {
          const t = new Array(4);
          for (let j = 0; j < 4; j++) t[j] = ((i + 1) * 0x01010101 + j) >>> 0;
          this.rk[i] = t.slice(0, 4);
        }
      }
      /** @returns {number} */
      sum() { let s = this.rk.length * 1000; for (let i = 0; i < this.rk.length; i++) for (let j = 0; j < this.rk[i].length; j++) s += this.rk[i][j]; return s; }
    }
    /** @param {number} n @returns {number} */
    export function f(n) { const k = new K(); k.setup(n); return k.sum(); }
    """;

  private const string Stack = """
    /** @returns {uint32[][]} */
    function newStack() { const stack = []; return stack; }
    export class T {
      constructor() { this.s = newStack(); }
      /** @param {number} n @returns {number} */
      run(n) {
        this.s = newStack();
        for (let i = 0; i < n; i++) { const row = new Array(2); row[0] = i >>> 0; row[1] = (i * 0x10001) >>> 0; this.s.push(row); }
        let total = this.s.length;
        while (this.s.length > 1) { const a = this.s.pop(); const b = this.s.pop(); const m = new Array(2); m[0] = (a[0] + b[1]) >>> 0; m[1] = (a[1] ^ b[0]) >>> 0; this.s.push(m); }
        const last = this.s.pop();
        const gone = this.s.pop();
        return total * 100000 + (last === undefined ? -1 : last[0] + last[1]) + (gone === undefined ? 7 : 0);
      }
    }
    /** @param {number} n @returns {number} */
    export function f(n) { return new T().run(n); }
    """;

  private const string Numbers = """
    export class V {
      constructor() { this.v = null; }
      /** @param {number} n @returns {number} */
      fill(n) { const a = []; this.v = a; for (let i = 0; i < n; i++) this.v.push(i * 3 + 0.5); let s = 0; for (let i = 0; i < this.v.length; i++) s += this.v[i]; return s + a.length; }
    }
    /** @param {number} n @returns {number} */
    export function f(n) { return new V().fill(n); }
    """;

  private const string Popped = """
    /** @param {number} n @returns {number} */
    export function f(n) {
      const l = [];
      for (let i = 0; i < n; i++) l.push("ab".repeat(i + 1));
      const last = l.pop();
      const rows = [];
      for (let i = 0; i < n; i++) { const r = new Uint8Array(2); r[0] = i; r[1] = 255; rows.push(r); }
      const row = rows.pop();
      return (last === undefined ? -1 : last.length) * 1000 + (row === undefined ? -1 : row[0] + row[1]) + l.length * 10;
    }
    """;

  private const string Tested = """
    /** @param {number} n @returns {number} */
    export function f(n) {
      const l = []; for (let i = 0; i < n; i++) l.push("ab");
      const s = l.pop();
      const rows = []; for (let i = 0; i < n; i++) { const r = new Array(2); r[0] = i; r[1] = 1; rows.push(r); }
      const r = rows.pop();
      return (s === null ? 1 : 0) + (s == null ? 10 : 0) + (r === null ? 100 : 0) + (r == null ? 1000 : 0) + (s === undefined ? 10000 : 0) + (r === undefined ? 100000 : 0);
    }
    """;

  private const string Mixed = """
    export class K {
      constructor() { this.rk = null; }
      /** @param {number} n @returns {number} */
      setup(n) { const a = []; this.rk = a; a.push("x"); for (let i = 0; i < n; i++) { const t = new Array(2); t[0] = i; t[1] = 1; this.rk[i] = t; } return this.rk.length; }
    }
    /** @param {number} n @returns {number} */
    export function f(n) { return new K().setup(n); }
    """;

  private static double Run(string source, double n) {
    var imported = JavaScriptFrontend.Import("filled.mjs", source, null);
    Assert.That(imported.Diagnostics.Where(diagnostic => diagnostic.Severity == DiagnosticSeverity.Error), Is.Empty, string.Join("; ", imported.Diagnostics));
    Assert.That(IrVerifier.Verify(imported.Module!), Is.Empty);
    var compiled = GeneratedCSharp.Compile(LegalizedCSharp.Emit(imported.Module!, CSharpProfile.Default)[0].Content, false);
    var expected = System.Convert.ToDouble(IrInterpreter.Call(imported.Module!, "f", [n]));
    Assert.That(System.Convert.ToDouble(compiled.Method("f").Invoke(null, [n])), Is.EqualTo(expected));
    return expected;
  }

  private static IrType FieldType(string source, string key)
    => JavaScriptFrontend.Import("filled.mjs", source, null).Module!.Types.OfType<IrClassType>().SelectMany(type => type.Fields).Single(field => field.Name == key).Type;

  /// <summary>Happy path and boundaries (no row, one, three): the local the rows are stored through the field of is a list of word rows.</summary>
  [TestCase(0.0, 0.0)]
  [TestCase(1.0, 67373042.0)]
  [TestCase(3.0, 404235234.0)]
  public void AnArrayFilledThroughAField_HasTheFieldsType(double n, double node) {
    Assert.That(FieldType(Rows, "rk").ToString(), Is.EqualTo("list<u32[]>"));
    Assert.That(Run(Rows, n), Is.EqualTo(node));
  }

  /// <summary>
  /// Equivalence class: the empty stack a helper returns is the field's list as well, and its pop gives null on an empty stack;
  /// boundaries no row, one and three.
  /// </summary>
  [TestCase(0.0, 6.0)]
  [TestCase(1.0, 100007.0)]
  [TestCase(3.0, 496621.0)]
  public void AnArrayAHelperReturns_HasTheFieldsType(double n, double node) {
    Assert.That(FieldType(Stack, "s").ToString(), Is.EqualTo("list<u32[]>"));
    Assert.That(Run(Stack, n), Is.EqualTo(node));
  }

  /// <summary>Equivalence class: an empty Array filled with numbers through a field, read through the local as well.</summary>
  [TestCase(0.0, 0.0)]
  [TestCase(1.0, 1.5)]
  [TestCase(3.0, 13.5)]
  public void AnArrayOfNumbersFilledThroughAField_IsRead(double n, double node)
    => Assert.That(Run(Numbers, n), Is.EqualTo(node));

  /// <summary>Equivalence classes (a list of strings, a list of typed arrays) and the boundary of the empty list, whose pop is undefined.</summary>
  [TestCase(0.0, -1001.0)]
  [TestCase(1.0, 2255.0)]
  [TestCase(3.0, 6277.0)]
  public void PopOfAListOfReferences_IsTheLastOrUndefined(double n, double node)
    => Assert.That(Run(Popped, n), Is.EqualTo(node));

  /// <summary>Equivalence class: what pop gives of an empty list is undefined and no null, as === null, == null and === undefined tell.</summary>
  [TestCase(0.0, 111010.0)]
  [TestCase(1.0, 0.0)]
  public void PopOfAnEmptyListOfReferences_IsUndefinedAndNoNull(double n, double node)
    => Assert.That(Run(Tested, n), Is.EqualTo(node));

  /// <summary>Error path: pop of a list whose elements may be null, which would give null for undefined as well, stays refused.</summary>
  [Test]
  public void PopOfAListOfElementsThatMayBeNull_IsRefused()
    => Assert.That(JavaScriptFrontend.Import("filled.mjs", "export function f() { const a = ['x', null]; a.push('y'); const s = a.pop(); return s === null ? 1 : 0; }", null)
      .Diagnostics.Select(diagnostic => diagnostic.Message), Has.Some.Contains("the value of pop of a list of string"));

  /// <summary>Error path: an Array the program fills with strings itself and with rows through the field stays refused.</summary>
  [Test]
  public void AnArrayFilledWithAnotherKindItself_IsRefused()
    => Assert.That(JavaScriptFrontend.Import("filled.mjs", Mixed, null).Diagnostics.Where(diagnostic => diagnostic.Severity == DiagnosticSeverity.Error), Is.Not.Empty);
}
