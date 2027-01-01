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
/// A branch of an <c>if</c> whose <c>Array.isArray</c> the type of the variable decides against reaches nothing in the inference (#2650),
/// as the lowering leaves it out: the <c>Feed</c> of <c>block/newdes.js</c>, which pushes a stated <c>uint8[]</c> itself where it is no
/// Array, keeps its buffer a list of bytes. The expected values are node's.
/// </summary>
[TestFixture]
public sealed class JavaScriptArrayTestGuardTests {

  private const string Feeds = """
    class C {
      constructor() { this.buffer = []; }
      /** @param {uint8[]} data */
      Feed(data) {
        if (Array.isArray(data)) {
          this.buffer = this.buffer.concat(data);
        } else {
          this.buffer.push(data);
        }
      }
      /** @returns {number} */
      Sum() { let s = 0; for (let i = 0; i < this.buffer.length; ++i) s += this.buffer[i]; return s; }
    }
    /** @param {number} k @returns {number} */
    export function f(k) { const c = new C(); c.Feed([k & 255, 2]); c.Feed([3]); return c.Sum(); }
    """;

  private const string Negated = """
    class C {
      constructor() { this.buffer = []; }
      /** @param {uint8[]} data */
      Feed(data) {
        if (!Array.isArray(data)) {
          this.buffer.push(data);
        } else {
          for (let i = 0; i < data.length; ++i) this.buffer.push(data[i]);
        }
      }
      /** @returns {number} */
      Sum() { let s = 0; for (let i = 0; i < this.buffer.length; ++i) s = s * 3 + this.buffer[i]; return s; }
    }
    /** @param {number} k @returns {number} */
    export function g(k) { const c = new C(); const l = []; l.push(k & 255); l.push(9); c.Feed(l); c.Feed([4]); return c.Sum(); }
    /** @param {number} x @returns {number} */
    export function h(x) { const a = []; if (Array.isArray(x)) { a.push([x]); } else { a.push(x + 1); } return a[0]; }
    """;

  private const string Absent = """
    function len(d) { let s; if (Array.isArray(d)) { s = d.length; } else { s = -1; } return s; }
    /** @param {number} n @returns {number} */
    export function p(n) { return len(n > 0 ? [n, 2] : null) * 10 + len(null); }
    """;

  private const string Undecided = """
    function k(x) { if (Array.isArray(x)) return x.length; return x; }
    /** @param {number} n @returns {number} */
    export function m(n) { return k([n]) + k(n); }
    """;

  private static IrModule Imported(string source) {
    var imported = JavaScriptFrontend.Import("guards.mjs", source, null);
    Assert.That(imported.Diagnostics.Where(diagnostic => diagnostic.Severity == DiagnosticSeverity.Error), Is.Empty, string.Join("; ", imported.Diagnostics));
    Assert.That(IrVerifier.Verify(imported.Module!), Is.Empty);
    return imported.Module!;
  }

  private static double Run(IrModule module, string function, double n) {
    var compiled = GeneratedCSharp.Compile(LegalizedCSharp.Emit(module, CSharpProfile.Default)[0].Content, false);
    var expected = System.Convert.ToDouble(IrInterpreter.Call(module, function, [n]));
    Assert.That(System.Convert.ToDouble(compiled.Method(function).Invoke(null, [n])), Is.EqualTo(expected));
    return expected;
  }

  /// <summary>Happy path: an array of fixed length that is an Array leaves the push of itself out, and the buffer holds bytes.</summary>
  [TestCase(0.0, 5.0)]
  [TestCase(7.0, 12.0)]
  [TestCase(255.0, 260.0)]
  public void AStatedArrayThatIsAnArray_LeavesTheElseOut(double k, double node) {
    var module = Imported(Feeds);
    Assert.That(module.Types.OfType<IrClassType>().Single(type => type.Name == "C").Fields.Single(field => field.Name == "buffer").Type.ToString(), Is.EqualTo("u8[]"));
    Assert.That(Run(module, "f", k), Is.EqualTo(node));
  }

  /// <summary>Equivalence classes: a negated test, a list as well as an array of fixed length, and a number, whose then is left out.</summary>
  [TestCase("g", 0.0, 31.0)]
  [TestCase("g", 5.0, 76.0)]
  [TestCase("g", 255.0, 2326.0)]
  [TestCase("h", 1.0, 2.0)]
  [TestCase("h", -4.0, -3.0)]
  public void ANegatedTestAndANumber_LeaveTheirDeadBranchOut(string function, double n, double node)
    => Assert.That(Run(Imported(Negated), function, n), Is.EqualTo(node));

  /// <summary>Boundary: an array a null may be keeps the test of null, and both of its branches.</summary>
  [TestCase(0.0, -11.0)]
  [TestCase(4.0, 19.0)]
  public void AnArrayThatMayBeNull_KeepsBothBranches(double n, double node)
    => Assert.That(Run(Imported(Absent), "p", n), Is.EqualTo(node));

  /// <summary>Error path: a value the calls make an Array and a number decides nothing, and stays refused for the two kinds.</summary>
  [Test]
  public void AValueOfTwoKinds_IsStillRefused() {
    var imported = JavaScriptFrontend.Import("guards.mjs", Undecided, null);
    Assert.That(imported.Diagnostics.Where(diagnostic => diagnostic.Severity == DiagnosticSeverity.Error).Select(diagnostic => diagnostic.Message),
      Has.Some.Contains("holds both number and float64[]"));
  }
}
