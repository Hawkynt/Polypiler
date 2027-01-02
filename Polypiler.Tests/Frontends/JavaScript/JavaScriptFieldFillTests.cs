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
/// <c>o.a.fill(v)</c> and <c>rows[r].fill(v)</c> store their value into every element of the Array a field or a row holds (#4957), so a
/// test for <c>null</c> of an element is made rather than decided. The expected values are node's.
/// </summary>
[TestFixture]
public sealed class JavaScriptFieldFillTests {

  private const string Item = "class T { /** @param {int32} id */ constructor(id) { /** @type {int32} */ this.id = id; } }\n";

  private static IrModule Imported(string source) {
    var imported = JavaScriptFrontend.Import("snippet.mjs", source);
    Assert.That(imported.Diagnostics.Where(diagnostic => diagnostic.Severity == DiagnosticSeverity.Error), Is.Empty, string.Join("; ", imported.Diagnostics));
    Assert.That(IrVerifier.Verify(imported.Module!), Is.Empty);
    return imported.Module!;
  }

  private static void Check(string source, int argument, double expected) {
    var module = Imported(source);
    Assert.That(Convert.ToDouble(IrInterpreter.Call(module, "f", [argument])), Is.EqualTo(expected));
    var compiled = GeneratedCSharp.Compile(LegalizedCSharp.Emit(module, CSharpProfile.Default)[0].Content, false);
    Assert.That(Convert.ToDouble(compiled.Method("f").Invoke(null, [argument])), Is.EqualTo(expected));
  }

  /// <summary>Happy path: the table of lists compression/brotli.js builds, whose list is made at the first element of its key.</summary>
  [TestCase(0, -1)]
  [TestCase(1, 1)]
  [TestCase(6, 2)]
  public void ListsOfAFieldFilledWithNull_AreMadeWhereTheyAreMissing(int n, double expected)
    => Check(Item + """
      class Slot { constructor() { /** @type {T[][]} */ this.byByte = new Array(4); this.byByte.fill(null); } }
      /** @param {int32} n @returns {int32} */
      export function f(n) {
        const slot = new Slot();
        for (let i = 0; i < n; ++i) {
          if (slot.byByte[i & 3] === null) {
            /** @type {T[]} */
            const list = [];
            slot.byByte[i & 3] = list;
          }
          slot.byByte[i & 3].push(new T(i));
        }
        const first = slot.byByte[0];
        return first === null ? -1 : first.length;
      }
      """, n, expected);

  /// <summary>Equivalence classes: the kinds of elements that were decided, and every spelling of the test.</summary>
  [Test]
  public void EverySpellingOfTheTest_ReadsTheElement(
      [Values("T[]", "string", "string[]")] string element,
      [Values("X === null", "!(X !== null)", "!X", "X == null")] string test) {
    var made = element switch { "T[]" => "[new T(i)]", "string" => "\"a\" + i", _ => "[\"a\"]" };
    Check(Item + $$"""
      class Slot { constructor() { /** @type {({{element}})[]} */ this.a = new Array(4); this.a.fill(null); } }
      /** @param {int32} n @returns {int32} */
      export function f(n) {
        const s = new Slot();
        let made = 0;
        for (let i = 0; i < n; ++i)
          if ({{test.Replace("X", "s.a[i & 3]")}}) { ++made; s.a[i & 3] = {{made}}; }
        return made;
      }
      """, 6, 4);
  }

  /// <summary>Equivalence classes: a field of a base class, an Array that grows, <c>undefined</c>, and a row of a variable or of a field.</summary>
  [TestCase("class B { constructor() { /** @type {string[][]} */ this.a = new Array(3); this.a.fill(null); } } class K extends B { Has(i) { return this.a[i] !== null; } Put(i) { this.a[i] = [\"x\"]; } }",
    "const s = new K(); s.Put(n % 3); let c = 0; for (let i = 0; i < 3; ++i) if (s.Has(i)) c += i + 10; return c;", 5, 12)]
  [TestCase("class S { constructor() { /** @type {string[]} */ this.a = []; this.a.push(\"a\", \"b\"); } Clear() { this.a.fill(null); } }",
    "const s = new S(); if (n > 2) s.Clear(); let c = 0; for (const e of s.a) if (e === null) ++c; return c;", 3, 2)]
  [TestCase("class S { constructor() { /** @type {string[]} */ this.a = new Array(3); this.a.fill(undefined); } }",
    "const s = new S(); let c = 0; for (let i = 0; i < n; ++i) if (s.a[i % 3] === undefined) { ++c; s.a[i % 3] = \"q\"; } return c;", 5, 3)]
  [TestCase("", "/** @type {string[][]} */ const a = [new Array(3), new Array(3)]; a[0].fill(null); a[1].fill(null); let c = 0; for (let i = 0; i < n; ++i) if (a[i & 1][i % 3] === null) { ++c; a[i & 1][i % 3] = \"q\"; } return c;", 9, 6)]
  [TestCase("class S { constructor() { /** @type {string[][]} */ this.a = [new Array(3), new Array(3)]; this.a[0].fill(null); this.a[1].fill(null); } }",
    "const s = new S(); let c = 0; for (let i = 0; i < n; ++i) if (s.a[i & 1][i % 3] === null) { ++c; s.a[i & 1][i % 3] = \"q\"; } return c;", 9, 6)]
  public void OtherHoldersOfAFilledArray_HoldTheValue(string declared, string body, int argument, double expected)
    => Check($"{declared}\n/** @param {{int32}} n @returns {{int32}} */\nexport function f(n) {{ {body} }}", argument, expected);

  /// <summary>Boundary: a number past the range of the elements, which the field takes as an element store does.</summary>
  [TestCase(2, 3)]
  [TestCase(5, 3000000000)]
  public void AFillPastTheRangeOfTheElements_WidensTheField(int n, double expected)
    => Check("class S { constructor() { this.a = [1, 2, 3]; } }\n/** @param {int32} n @returns {number} */\nexport function f(n) { const s = new S(); if (n > 3) s.a.fill(3000000000); return s.a[n % 3]; }", n, expected);

  /// <summary>Boundary: an Array no statement gives null keeps the test decided, and a typed array keeps its elements.</summary>
  [TestCase("/** @type {string[]} */ this.a = new Array(3); this.a.fill(\"z\");", "s.a[n % 3] === null ? 1 : 0")]
  [TestCase("this.a = new Uint8Array(3); this.a.fill(0);", "s.a[n % 3]")]
  public void AnArrayWithoutNull_IsNotTestedForIt(string made, string result) {
    var source = $"class S {{ constructor() {{ {made} }} }}\n/** @param {{int32}} n @returns {{int32}} */\nexport function f(n) {{ const s = new S(); return {result}; }}";
    Assert.That(IrPrinter.Print(Imported(source)), Does.Not.Contain("IsNull"));
    Check(source, 1, 0);
  }

  /// <summary>Error path: the fill of a part of an Array of strings stays refused by name.</summary>
  [Test]
  public void AFillOfAPart_IsRefused() {
    var imported = JavaScriptFrontend.Import("refused.mjs", "class S { constructor() { /** @type {string[]} */ this.a = new Array(5); this.a.fill(null, 1, 3); } }\n/** @param {int32} n @returns {int32} */\nexport function f(n) { const s = new S(); return s.a[n] === null ? 1 : 0; }");
    Assert.That(imported.Diagnostics.Select(diagnostic => diagnostic.Message), Has.Some.Contains("'fill on string[]' is not supported yet"));
  }

}
