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
/// <c>reverse</c>, <c>shift</c>, <c>unshift</c> and <c>splice</c> of a list (#2488), as values and as statements, change the list in place as
/// ECMA-262 §23.1.3 does: <c>reverse</c> yields the list itself, <c>shift</c> the first element or <c>undefined</c>, <c>splice</c>
/// the list of what it removes. The expected texts are node's.
/// </summary>
[TestFixture]
public sealed class JavaScriptListMethodTests {

  private const string Source = """
    function show(a) { let s = ""; for (let i = 0; i < a.length; i++) s += (i ? "," : "") + a[i]; return s; }
    export function rev(n) { const a = []; for (let i = 0; i < n; i++) a.push(i * 2); const b = a.slice().reverse(); a.reverse(); b.push(9); return show(a) + "|" + show(b); }
    export function same(n) { const a = [1, 2, 3]; a.push(n); const b = a.reverse(); b[0] = 7; return show(a); }
    export function shifted(n) { const q = []; for (let i = 0; i < n; i++) q.push(i + 1); const f = q.shift(); q.shift(); return (f === undefined ? "u" : String(f)) + "|" + show(q); }
    export function spliced(n) { const a = [1, 2, 3, 4, 5]; a.push(6); const r = a.splice(n, 2); const t = a.splice(-2); return show(r) + "|" + show(t) + "|" + show(a); }
    export function counted(n) { const a = [1, 2, 3, 4]; a.push(5); const r = a.splice(1, n); return show(r) + "|" + show(a); }
    export function dropped(n) { const a = [1, 2, 3, 4]; a.push(5); a.splice(n); a.splice(0, 2); return show(a); }
    export function words(n) { const w = ["a", "b", "c"]; w.push("d"); w.shift(); w.reverse(); return w.join("") + n; }
    export function fieldQueue(n) { const o = new Queue(); for (let i = 0; i < n; i++) o.items.push(i); o.items.shift(); return show(o.items); }
    class Queue { constructor() { this.items = []; } }
    export function front(n) { const a = [3]; a.push(4); a.unshift(n, n + 1); a.unshift(0); return show(a); }
    export function built(n) { const b = []; for (let i = 0; i < n; i++) b.unshift(i & 255); return show(b); }
    """;

  private static ImportResult _imported = null!;
  private static GeneratedCSharp _compiled = null!;

  [OneTimeSetUp]
  public static void Import() {
    _imported = JavaScriptFrontend.Import("lists.mjs", Source);
    Assert.That(_imported.Diagnostics.Where(diagnostic => diagnostic.Severity == DiagnosticSeverity.Error), Is.Empty, string.Join("; ", _imported.Diagnostics));
    Assert.That(IrVerifier.Verify(_imported.Module!), Is.Empty);
    _compiled = GeneratedCSharp.Compile(LegalizedCSharp.Emit(_imported.Module!, CSharpProfile.Default)[0].Content, false);
  }

  /// <summary>
  /// Happy path, boundaries and equivalence classes: reverse of none, one and four elements, of a copy and of the list itself,
  /// whose value is the same list; shift of an empty list, of one and of three elements; splice at the start, at the end, past
  /// it, before it and from the end, with a count of none, a negative one, a fraction and more than there are, without a count;
  /// a list of strings; a list a field holds; unshift of two values and of one, onto a list and onto an empty one.
  /// </summary>
  [TestCase("rev", 0.0, "|9")]
  [TestCase("rev", 1.0, "0|0,9")]
  [TestCase("rev", 4.0, "6,4,2,0|6,4,2,0,9")]
  [TestCase("same", 4.0, "7,3,2,1")]
  [TestCase("shifted", 0.0, "u|")]
  [TestCase("shifted", 1.0, "1|")]
  [TestCase("shifted", 3.0, "1|3")]
  [TestCase("spliced", 0.0, "1,2|5,6|3,4")]
  [TestCase("spliced", -1.0, "6|4,5|1,2,3")]
  [TestCase("spliced", 5.0, "6|4,5|1,2,3")]
  [TestCase("spliced", 9.0, "|5,6|1,2,3,4")]
  [TestCase("spliced", -9.0, "1,2|5,6|3,4")]
  [TestCase("counted", 0.0, "|1,2,3,4,5")]
  [TestCase("counted", 2.0, "2,3|1,4,5")]
  [TestCase("counted", -1.0, "|1,2,3,4,5")]
  [TestCase("counted", 9.0, "2,3,4,5|1")]
  [TestCase("counted", 1.5, "2|1,3,4,5")]
  [TestCase("dropped", 0.0, "")]
  [TestCase("dropped", 2.0, "")]
  [TestCase("dropped", -2.0, "3")]
  [TestCase("dropped", 9.0, "3,4,5")]
  [TestCase("words", 1.0, "dcb1")]
  [TestCase("fieldQueue", 0.0, "")]
  [TestCase("fieldQueue", 3.0, "1,2")]
  [TestCase("front", 1.0, "0,1,2,3,4")]
  [TestCase("built", 0.0, "")]
  [TestCase("built", 3.0, "2,1,0")]
  public void ListMethod_ChangesTheListAsNodeDoes(string function, double argument, string expected) {
    Assert.That(IrInterpreter.Call(_imported.Module!, function, [argument]), Is.EqualTo(expected));
    Assert.That(_compiled.Method(function).Invoke(null, [argument]), Is.EqualTo(expected));
  }

  /// <summary>Error path: the value of shift of a list of Maps, which no absent value of the IR holds, is refused as the value of pop is.</summary>
  [Test]
  public void ValueOfShiftOfMaps_IsRefused() {
    var imported = JavaScriptFrontend.Import("m.mjs", "export function f() { const a = []; a.push(new Map()); const m = a.shift(); return 0; }");
    Assert.That(imported.Diagnostics.Select(diagnostic => diagnostic.Message), Has.Some.EndsWith("'the value of shift of a list of Map<float64, float64>' is not supported yet"));
  }

}
