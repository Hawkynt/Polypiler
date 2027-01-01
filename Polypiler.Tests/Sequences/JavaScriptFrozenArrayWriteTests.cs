using System;
using System.Collections.Generic;
using System.Linq;
using NUnit.Framework;
using Polypiler.Backends.Testing;
using Polypiler.Core;
using Polypiler.Core.Backends.CSharp;
using Polypiler.Core.Frontends.JavaScript;
using Polypiler.Core.IR;
using Polypiler.Prototype.Testing;

namespace Polypiler.Tests.Sequences;

/// <summary>
/// A write to an Array <c>Object.freeze</c> may have frozen (#3477): where the freeze is known it throws node's <c>TypeError</c>, with
/// node's message, after the operands are evaluated; where it is only possible it is refused by name; an Array no freeze reaches keeps
/// its code. The expected values are node's on the same source.
/// </summary>
[TestFixture]
public sealed class JavaScriptFrozenArrayWriteTests {

  private const string Source = """
    const TABLE = Object.freeze([4, 5]);
    export function stored(i) { const a = Object.freeze([1, 2, 3]); try { a[i] = 9; return 'stored'; } catch (e) { return e.message; } }
    export function stepped(i) { const a = Object.freeze([1, 2, 3]); try { a[i]++; return 'stepped'; } catch (e) { return e.message; } }
    export function added(i) { const a = Object.freeze([1, 2, 3]); try { a[i] += 5; return 'added'; } catch (e) { return e.message; } }
    export function measured(n) { const a = Object.freeze([1, 2, 3]); try { a.length = n; return 'measured'; } catch (e) { return e.message; } }
    export function pushed(n) { const a = [1, 2]; Object.freeze(a); try { a.push(n); return 'pushed'; } catch (e) { return e.message; } }
    export function unshifted(n) { const a = [1, 2]; Object.freeze(a); try { a.unshift(n); return 'unshifted'; } catch (e) { return e.message; } }
    export function popped(n) { const a = n > 0 ? [1, 2, 3] : []; Object.freeze(a); try { a.pop(); return 'popped'; } catch (e) { return e.message; } }
    export function shifted(n) { const a = n === 0 ? [] : n === 1 ? [7] : [7, 8]; Object.freeze(a); try { a.shift(); return 'shifted'; } catch (e) { return e.message; } }
    export function before(n) { const a = [1, 2, 3]; a[0] = n; a.push(4); Object.freeze(a); try { a[1] = n; return 'after'; } catch (e) { return e.message + ' ' + a[0] + ' ' + a.length; } }
    export function never(n) { const a = [1, 2, 3]; a[0] = n; a.push(n); return a[0] + a[3]; }
    export function order(n) { const a = Object.freeze([1, 2, 3]); let log = 0; try { a[(log = log * 10 + 1, 0)] = (log = log * 10 + 2, n); } catch (e) { log = log * 10 + 3; } return log; }
    export function pushOrder(n) { const a = Object.freeze([1]); let log = 0; try { a.push((log = 7, n)); } catch (e) { log = log * 10 + 3; } return log; }
    export function global(i) { try { TABLE[i] = 1; return 'stored'; } catch (e) { return e.message; } }
    export function read(i) { return TABLE[i] * 10 + TABLE.length; }
    """;

  private const string Assigned = "Cannot assign to read only property '{0}' of object '[object Array]'";
  private const string Added = "Cannot add property {0}, object is not extensible";
  private const string Deleted = "Cannot delete property '{0}' of [object Array]";

  private static ImportResult _imported = null!;
  private static GeneratedCSharp _compiled = null!;

  private static ImportResult Translate(string source, string path = "m.mjs") => JavaScriptFrontend.Import(path, source);

  /// <summary>A script imported as the command line imports it: linked as a module graph, its wrapper and its exports read and blanked.</summary>
  /// <summary>
  /// What a translation refuses of the frozen writes: its errors, and the writes it made on the promise that the target types what it lets
  /// out read-only (#3753), which every target that does not refuses.
  /// </summary>
  private static IEnumerable<Diagnostic> Refusals(ImportResult result) => [.. result.Diagnostics, .. (result.Module?.FrozenBoundary.Writes ?? []).Select(AsRefusal)];

  /// <summary>
  /// The refusal a write made on the frozen boundary had before the boundary was marked (#3753), from the warning that names it, so that
  /// a test asks of either alike that the write is not made silently.
  /// </summary>
  private static Diagnostic AsRefusal(Diagnostic warning)
    => warning with { Message = $"'{warning.Message[..warning.Message.IndexOf(" of '", StringComparison.Ordinal)]} of an Array that may be frozen' is not supported yet" };

  /// <summary>The warning of a write made on the frozen boundary of a target that does not enforce it (#3753).</summary>
  private static string Unenforced(string write, string array)
    => $"{write} of '{array}', into which outside code may pass a frozen Array: the frozen case is not enforced on this target";

  private static ImportResult Linked(string source) => JavaScriptFrontend.Import("m.js", source, read: _ => null);

  [OneTimeSetUp]
  public static void Import() {
    _imported = Translate(Source);
    Assert.That(_imported.Diagnostics.Where(diagnostic => diagnostic.Severity == DiagnosticSeverity.Error), Is.Empty, string.Join("; ", _imported.Diagnostics));
    Assert.That(IrVerifier.Verify(_imported.Module!), Is.Empty);
    _compiled = GeneratedCSharp.Compile(LegalizedCSharp.Emit(_imported.Module!, CSharpProfile.Default)[0].Content, false);
  }

  private static object? Run(string function, double argument) {
    var interpreted = IrInterpreter.Call(_imported.Module!, function, [argument]);
    Assert.That(_compiled.Method(function).Invoke(null, [argument]), Is.EqualTo(interpreted));
    return interpreted;
  }

  /// <summary>
  /// Happy path and error paths: each write to an Array its declaration or an earlier statement freezes throws node's TypeError, whose
  /// message tells an element that exists from one that would be added, and an empty Array from a full one.
  /// </summary>
  [TestCase("stored", 0.0, Assigned, "0")]
  [TestCase("stored", 2.0, Assigned, "2")]
  [TestCase("stored", 3.0, Added, "3")]
  [TestCase("stored", -1.0, Added, "-1")]
  [TestCase("stepped", 1.0, Assigned, "1")]
  [TestCase("stepped", 5.0, Added, "5")]
  [TestCase("added", 0.0, Assigned, "0")]
  [TestCase("added", 3.0, Added, "3")]
  [TestCase("measured", 0.0, Assigned, "length")]
  [TestCase("measured", 3.0, Assigned, "length")]
  [TestCase("pushed", 5.0, Added, "2")]
  [TestCase("unshifted", 5.0, Added, "2")]
  [TestCase("popped", 1.0, Deleted, "2")]
  [TestCase("popped", 0.0, Assigned, "length")]
  [TestCase("shifted", 0.0, Assigned, "length")]
  [TestCase("shifted", 1.0, Deleted, "0")]
  [TestCase("shifted", 2.0, Assigned, "0")]
  [TestCase("global", 0.0, Assigned, "0")]
  [TestCase("global", 2.0, Added, "2")]
  public void AWriteToAFrozenArray_ThrowsNodesTypeError(string function, double argument, string message, string property)
    => Assert.That(Run(function, argument), Is.EqualTo(string.Format(System.Globalization.CultureInfo.InvariantCulture, message, property)));

  /// <summary>
  /// Boundaries and equivalence classes: the writes before the freeze are made and the first after it throws; the operands are evaluated
  /// in order before the throw; an Array no freeze reaches keeps its writes, and a frozen one its reads.
  /// </summary>
  [TestCase("before", 6.0, "Cannot assign to read only property '1' of object '[object Array]' 6 4")]
  [TestCase("never", 6.0, 12.0)]
  [TestCase("order", 6.0, 123.0)]
  [TestCase("pushOrder", 6.0, 73.0)]
  [TestCase("read", 1.0, 52.0)]
  public void AWriteBeforeTheFreeze_IsMade(string function, double argument, object expected)
    => Assert.That(expected is string ? Run(function, argument) : Convert.ToDouble(Run(function, argument)), Is.EqualTo(expected));

  /// <summary>An operand with no effect is not evaluated before the throw: a target would write a statement that does nothing, which Perl warns of.</summary>
  [Test]
  public void AnOperandWithoutEffect_IsNotWritten() {
    var result = Translate("const T = Object.freeze([[1], [2]]); export function f(n) { try { T[n & 1] = [5, 6]; } catch (e) { return e.message; } return ''; }");
    Assert.That(result.Module, Is.Not.Null, string.Join("; ", result.Diagnostics));
    Assert.That(LegalizedCSharp.Emit(result.Module!, CSharpProfile.Default)[0].Content, Does.Contain("Cannot assign to read only property").And.Not.Contains("_ = new"));
  }

  /// <summary>A frozen Array is no deviation any more: the import names no caveat for it.</summary>
  [Test]
  public void AFrozenArray_CarriesNoCaveat()
    => Assert.That(_imported.Caveats.Select(caveat => caveat.Id), Does.Not.Contain("js-frozen"));

  /// <summary>
  /// Error paths and equivalence classes: an Array frozen on one path only, through an alias, in another function or in a loop is only
  /// possibly frozen there, as node throws on the path that froze it; the issue's constructor that pushes onto a list one caller may have
  /// frozen; the writes to a frozen Array whose throw depends on its length or range; a store outside strict code, which JavaScript ignores.
  /// </summary>
  [TestCase("export function f(n) { const a = [1]; if (n < 0) Object.freeze(a); a.push(2); return a.length; }", "push of an Array that may be frozen")]
  [TestCase("export function f() { const a = [1]; const b = a; Object.freeze(b); a.push(2); return a.length; }", "push of an Array that may be frozen")]
  [TestCase("function freeze(x) { Object.freeze(x); } export function f() { const a = [1]; freeze(a); a[0] = 2; return a[0]; }", "a store into an element of an Array that may be frozen")]
  [TestCase("export function f() { const a = []; for (let i = 0; i < 2; i++) { a.push(i); Object.freeze(a); } return a.length; }", "push of an Array that may be frozen")]
  [TestCase("export function f(n) { const a = [1]; if (n < 0) Object.freeze(a); a.length = 0; return a.length; }", "a store of length of an Array that may be frozen")]
  [TestCase("export function f(n) { const a = [1]; if (n < 0) Object.freeze(a); a[0]++; return a[0]; }", "a step of an element of an Array that may be frozen")]
  [TestCase("""
    class Frozen {
      /** @param {int32} n @param {Frozen[]} other @param {int32[]} list */
      constructor(n, other, list) { other.push(this); list.push(n); /** @type {int32} */ this.n = n; }
    }
    export function frozen(n) {
      /** @type {Frozen[]} */ const other = [];
      /** @type {int32[]} */ const list = [];
      if (n < 0) Object.freeze(list);
      try { const made = new Frozen(n, other, list); other.push(made); } catch (e) { }
      return other[0].n + 1;
    }
    """, "push of an Array that may be frozen")]
  [TestCase("export function f() { const a = Object.freeze([3, 1]); a.splice(0, 1); return a.length; }", "splice of a frozen Array")]
  [TestCase("export function f() { const a = Object.freeze([3, 1]); a.fill(0); return a[0]; }", "fill of a frozen Array")]
  [TestCase("export function f() { const a = Object.freeze([3, 1]); a.sort(); return a[0]; }", "sort of a frozen Array")]
  [TestCase("export function f() { const a = Object.freeze([3, 1]); a.reverse(); return a[0]; }", "reverse of a frozen Array")]
  [TestCase("export function f() { const a = Object.freeze([3, 1]); a.copyWithin(0, 1); return a[0]; }", "copyWithin of a frozen Array")]
  public void APossibleFreeze_IsRefused(string source, string message) {
    var result = Translate(source);
    Assert.That(result.Diagnostics.Select(diagnostic => diagnostic.Message), Has.Some.Contains($"'{message}' is not supported yet"), string.Join("; ", result.Diagnostics));
  }

  /// <summary>
  /// Equivalence classes of the ways a frozen Array reaches a write through a generator, <c>push.apply</c>, a field a key names, a member
  /// run by <c>call</c>, and functions that only hand an Array of Arrays on. Each write throws in node and is refused by name.
  /// </summary>
  [TestCase("function* g(a) { yield a; } export function f() { let s = 0; for (const v of g(Object.freeze([1]))) { v[0] = 9; s += v[0]; } return s; }", "a store into an element")]
  [TestCase("function* h() { yield Object.freeze([1]); } function* g() { yield* h(); } export function f() { let s = 0; for (const v of g()) { v[0] = 9; s += v[0]; } return s; }", "a store into an element")]
  [TestCase("export function f(n) { const a = [1, 2]; if (n > 3) Object.freeze(a); a.push.apply(a, [n]); return a.length; }", "push")]
  [TestCase("const T = [Object.freeze([1, 2])]; export function f() { const l = []; l.push.apply(l, T); l[0][0] = 9; return l[0][0]; }", "a store into an element")]
  [TestCase("class V { constructor(k, m) { this.k = k; this.m = m; } } function g(v, key) { return v[key]; } export function f() { const v = new V(Object.freeze([1]), [4]); const a = g(v, 'k'); a[0] = 9; return a[0]; }", "a store into an element")]
  [TestCase("class V { constructor(k, m) { this.k = k; this.m = m; } } function g(v, key) { return v[key]; } export function f(n) { const v = new V(Object.freeze([1]), [4]); const a = g(v, n > 0 ? 'k' : 'm'); a[0] = 9; return a[0]; }", "a store into an element")]
  [TestCase("class V { constructor(k, m) { this.k = k; this.m = m; } } function g(v, key) { Object.freeze(v[key]); } export function f() { const v = new V([1], [4]); g(v, 'k'); v.k[0] = 9; return v.k[0]; }", "a store into an element")]
  [TestCase("class V { constructor(k, m) { this.k = k; this.m = m; } } export function f() { const v = new V(Object.freeze([1]), [4]); for (const k of Object.keys(v)) v[k][0] = 9; return v.k[0]; }", "a store into an element")]
  [TestCase("class V { constructor(k, m) { this.k = k; this.m = m; } } class I { constructor() { this.k = [0]; this.m = [0]; } } export function f() { const v = new V(Object.freeze([1]), [4]); const i = new I(); for (const k of Object.keys(v)) i[k] = v[k]; i.k[0] = 9; return i.k[0]; }", "a store into an element")]
  [TestCase("function A(k) { this.k = k; } A.prototype.w = function (i) { this.k[i] = 9; return this.k[i]; }; function B(k) { A.call(this, k); this.z = 1; } B.prototype = Object.create(A.prototype); B.prototype.constructor = B; export function f() { const b = new B(Object.freeze([1])); return b.w(0); }", "a store into an element")]
  [TestCase("function A(k) { this.k = Object.freeze(k); } function B(k) { A.call(this, k); this.z = 1; } B.prototype = Object.create(A.prototype); B.prototype.constructor = B; export function f() { const k = [1]; const b = new B(k); k[0] = 9; return b.k[0]; }", "a store into an element")]
  [TestCase("class A { constructor() { this.q = 0; } w(a) { a[0] = 9; return a[0]; } } export function f() { const o = new A(); return A.prototype.w.call(o, Object.freeze([1])); }", "a store into an element")]
  [TestCase("const T = [Object.freeze([1])]; function id(a) { return a; } function w(a) { a[0][0] = 9; return a[0][0]; } export function f() { return w(id(id(T))); }", "a store into an element")]
  [TestCase("function fr(a) { a.forEach(r => { Object.freeze(r); }); } function v(a) { fr(a); } export function f() { const l = [[1], [3]]; v(l); l[0][0] = 9; return l[0][0]; }", "a store into an element")]
  [TestCase("function g(a) { Object.freeze(a); return a; } export function f() { const a = g([1, 2]).reverse(); return a[0]; }", "reverse")]
  [TestCase("function g() { const r = [1, 2]; Object.freeze(r); return r; } export function f() { const a = g().reverse(); return a[0]; }", "reverse")]
  public void AFreezeThatTakesALongerWay_IsRefused(string source, string write) => AFreezeThatReachesAWrite_IsRefused(source, write);

  /// <summary>The same ways beside a frozen Array that takes another key, class or call: the write reaches an Array nothing froze, and is made as node makes it.</summary>
  [TestCase("class V { constructor(k, m) { this.k = k; this.m = m; } } function g(v, key) { return v[key]; } export function f(n) { const v = new V(Object.freeze([1]), [4]); const a = g(v, 'm'); const b = g(v, 'k'); a[0] = n; return a[0] + b[0]; }", 6.0)]
  [TestCase("class V { constructor(k, m) { this.k = k; this.m = m; } } class I { constructor() { this.k = [0]; this.m = [0]; } } export function f(n) { const v = new V(Object.freeze([1]), [4]); const i = new I(); for (const k of Object.keys(v)) i[k] = v[k]; i.m[0] = n; return i.m[0] + v.k[0]; }", 6.0)]
  [TestCase("function* g(n) { yield [n]; } const T = Object.freeze([1]); export function f(n) { let s = 0; for (const v of g(n)) { v[0] += 1; s += v[0]; } return s + T[0] - 1; }", 6.0)]
  [TestCase("function g(a, b) { a.push.apply(a, b); return a.length; } const T = Object.freeze([1, 2]); export function f(n) { return g([n], T) + 3; }", 6.0)]
  [TestCase("function A(k) { this.k = k; } function B(k) { A.call(this, k); this.z = 1; } B.prototype = Object.create(A.prototype); B.prototype.constructor = B; const T = Object.freeze([1]); export function f(n) { const b = new B([n]); b.k[0] = n; return b.k[0] + T[0]; }", 6.0)]
  [TestCase("function id(a) { return a; } const T = Object.freeze([[1]]); export function f(n) { const l = id([[n]]); l[0][0] = n; return l[0][0] + T[0][0]; }", 6.0)]
  [TestCase("function g(n) { const r = []; for (let i = 0; i < 2; i++) r.push(n + i); return r; } export function f(n) { const a = Object.freeze(g(n).reverse()); return a[0]; }", 6.0)]
  [TestCase("const T = Object.freeze([1, 6]); export function f(n) { const a = Object.freeze(T.slice().reverse()); return n * 0 + a[0] * T[0]; }", 6.0)]
  [TestCase("export function f(n) { const a = Object.freeze([n, 6].reverse().reverse()); return a[1]; }", 6.0)]
  public void AnotherArrayOnTheSameWay_IsWritten(string source, double expected) {
    var result = Translate(source);
    Assert.That(result.Diagnostics.Where(diagnostic => diagnostic.Severity == DiagnosticSeverity.Error), Is.Empty, string.Join("; ", result.Diagnostics));
    Assert.That(Convert.ToDouble(IrInterpreter.Call(result.Module!, "f", [5.0])), Is.EqualTo(expected));
  }

  /// <summary>
  /// Equivalence classes of the ways a frozen Array reaches a write: a field, a result, an element of an array, a loop over one, the
  /// parameter of a callback of forEach and of reduce, the result of map, a destructuring, a choice, a getter, a
  /// constructor's super call and a static field. Each write may meet the frozen Array, which node throws on, and is refused by name.
  /// </summary>
  [TestCase("class H { constructor(t) { this.t = t; } bump() { this.t[0] = 1; } } export function f() { const h = new H(Object.freeze([1])); h.bump(); return 1; }", "a store into an element")]
  [TestCase("function g() { return Object.freeze([1]); } export function f() { const a = g(); a.push(1); return a.length; }", "push")]
  [TestCase("const T = Object.freeze([Object.freeze([1]), [2]]); export function f() { const r = T[1]; r.push(3); return r.length; }", "push")]
  [TestCase("const T = [Object.freeze([1])]; export function f() { let n = 0; for (const r of T) { r.push(1); n++; } return n; }", "push")]
  [TestCase("export function f() { const T = [Object.freeze([1])]; T.forEach(r => { r.push(2); }); return T.length; }", "push")]
  [TestCase("export function f() { const T = [Object.freeze([1])]; return T.reduce((s, r) => { r.push(1); return s + 1; }, 0); }", "push")]
  [TestCase("export function f() { const T = [1]; const U = T.map(() => Object.freeze([1])); U[0][0] = 2; return U.length; }", "a store into an element")]
  [TestCase("export function f() { const [r] = [Object.freeze([1])]; r.push(2); return r.length; }", "push")]
  [TestCase("export function f(n) { const a = n > 0 ? Object.freeze([1]) : [2]; a.push(3); return a.length; }", "push")]
  [TestCase("class H { constructor() { this._t = Object.freeze([1]); } get t() { return this._t; } } export function f() { const h = new H(); h.t.push(1); return 1; }", "push")]
  [TestCase("class B { constructor(t) { this.t = t; } } class D extends B { constructor() { super(Object.freeze([1])); } } export function f() { const d = new D(); d.t.push(1); return 1; }", "push")]
  [TestCase("class S { static T = Object.freeze([1]); } export function f() { S.T.push(1); return S.T.length; }", "push")]
  public void AFreezeThatReachesAWrite_IsRefused(string source, string write) {
    var result = Translate(source);
    Assert.That(result.Diagnostics.Select(diagnostic => diagnostic.Message), Has.Some.Contains($"'{write} of an Array that may be frozen' is not supported yet"), string.Join("; ", result.Diagnostics));
  }

  /// <summary>
  /// Error paths: a frozen Array that leaves the file - the result of an exported function, an exported variable, a field of an exported
  /// class - may come back to an exported function from outside, as <c>bump(table())</c> throws in node: its write to its parameter is
  /// refused by name.
  /// </summary>
  [TestCase("const T = Object.freeze([1, 2]); export function table() { return T; } /** @param {number[]} a */ export function bump(a) { a[0] = 5; return a[0]; }", "a store into an element")]
  [TestCase("export const T = Object.freeze([1, 2]); /** @param {number[]} a */ export function bump(a) { a[0] = 5; return a[0]; }", "a store into an element")]
  [TestCase("export class H { constructor() { this.t = Object.freeze([1]); } } /** @param {number[]} a */ export function bump(a) { a[0] = 5; return a[0]; }", "a store into an element")]
  [TestCase("export class S { static T = Object.freeze([1]); } /** @param {number[]} a */ export function bump(a) { a[0] = 5; return a[0]; }", "a store into an element")]
  [TestCase("const T = Object.freeze([1, 2]); /** @param {function(number[]): number} f */ export function give(f) { return f(T); } export function run() { return give(a => a.length); } /** @param {number[]} a */ export function bump(a) { a[0] = 5; return a[0]; }", "a store into an element")]
  public void AFrozenArrayThatLeavesTheFile_MakesExportedParametersPossiblyFrozen(string source, string write) {
    var result = Translate(source);
    Assert.That(Refusals(result).Select(diagnostic => diagnostic.Message), Has.Some.Contains($"'{write} of an Array that may be frozen' is not supported yet"), string.Join("; ", result.Diagnostics));
  }

  /// <summary>
  /// Error paths: a frozen Array a script exports - a property of module.exports or of exports, one the global object or the root of an UMD
  /// wrapper is given (the factory's result) - may come back to a public function from outside: its write to its parameter is refused.
  /// </summary>
  [TestCase("\"use strict\"; const T = Object.freeze([1, 2]); /** @param {number[]} a */ function bump(a) { a[0] = 5; return a[0]; } module.exports = { T, bump };")]
  [TestCase("\"use strict\"; const T = Object.freeze([1, 2]); /** @param {number[]} a */ function bump(a) { a[0] = 5; return a[0]; } module.exports.T = T; module.exports.bump = bump;")]
  [TestCase("\"use strict\"; const T = [1, 2]; Object.freeze(T); /** @param {number[]} a */ function bump(a) { a[0] = 5; return a[0]; } exports.T = T; exports.bump = bump;")]
  [TestCase("\"use strict\"; /** @param {number[]} a */ function bump(a) { a[0] = 5; return a[0]; } exports.T = Object.freeze([1, 2]); exports.bump = bump;")]
  [TestCase("\"use strict\"; /** @param {number[]} a */ function bump(a) { a[0] = 5; return a[0]; } module.exports = { T: Object.freeze([1, 2]), bump };")]
  [TestCase("\"use strict\"; const T = Object.freeze([1, 2]); /** @param {number[]} a */ function bump(a) { a[0] = 5; return a[0]; } globalThis.T = T;")]
  [TestCase("\"use strict\"; const T = [1, 2]; Object.freeze(T); /** @param {number[]} a */ function bump(a) { a[0] = 5; return a[0]; } globalThis.L = [0, ...[T]];")]
  [TestCase("\"use strict\"; const T = [1, 2]; /** @param {number[]} a */ function bump(a) { a[0] = 5; return a[0]; } globalThis.T = Object.freeze(T);")]
  [TestCase("(function (root, factory) { if (typeof module === \"object\" && module.exports) { module.exports = factory(); } else { root.R = factory(); } })(this, function () { \"use strict\"; const T = Object.freeze([1, 2]); /** @param {number[]} a */ function bump(a) { a[0] = 5; return a[0]; } return { T, bump }; });")]
  public void AFrozenArrayAScriptExports_MakesPublicParametersPossiblyFrozen(string source) {
    var result = Linked(source);
    Assert.That(Refusals(result).Select(diagnostic => diagnostic.Message), Has.Some.Contains("'a store into an element of an Array that may be frozen' is not supported yet"), string.Join("; ", result.Diagnostics));
  }

  /// <summary>Error path: an export the script computes with Object.freeze of what no declaration can hold (#3783), which the link blanks with the rest, is refused by name.</summary>
  [TestCase("module.exports = { T: Object.freeze(make()), bump };")]
  [TestCase("module.exports.T = Object.freeze(make()); module.exports.bump = bump;")]
  public void AnExportComputedWithAFreeze_IsRefused(string exports) {
    var result = Linked("\"use strict\"; function make() { return [1, 2]; } /** @param {number[]} a */ function bump(a) { a[0] = 5; return a[0]; } " + exports);
    Assert.That(result.Diagnostics.Select(diagnostic => diagnostic.Message), Has.Some.Contains("'an export computed with Object.freeze' is not supported yet"), string.Join("; ", result.Diagnostics));
  }

  /// <summary>Boundary: an export computed by freezing an object literal, as argon2.js exports its Argon2Type, freezes no Array.</summary>
  [Test]
  public void AnExportThatFreezesAnObject_IsNoFrozenArray() {
    var result = Linked("\"use strict\"; /** @param {number[]} a */ function bump(a) { a[0] = 5; return a[0]; } module.exports = { bump, Kind: Object.freeze({ A: 1 }) };");
    Assert.That(result.Diagnostics.Where(diagnostic => diagnostic.Severity == DiagnosticSeverity.Error), Is.Empty, string.Join("; ", result.Diagnostics));
  }

  /// <summary>Boundary: a script that exports its function and keeps its frozen table leaves the parameter writable.</summary>
  [TestCase("\"use strict\"; const T = Object.freeze([1, 2]); /** @param {number[]} a */ function bump(a) { a[0] = 5; return a[0]; } /** @returns {number} */ function first() { return T[0]; } module.exports = { bump, first };")]
  [TestCase("(function (root, factory) { if (typeof module === \"object\" && module.exports) { module.exports = factory(); } else { root.R = factory(); } })(this, function () { \"use strict\"; const T = Object.freeze([1, 2]); /** @param {number[]} a */ function bump(a) { a[0] = 5; return a[0]; } return { bump }; });")]
  public void AFrozenTableAScriptKeeps_LeavesPublicParametersWritable(string source) {
    var result = Linked(source);
    Assert.That(result.Diagnostics.Where(diagnostic => diagnostic.Severity == DiagnosticSeverity.Error), Is.Empty, string.Join("; ", result.Diagnostics));
    Assert.That(Convert.ToDouble(IrInterpreter.Call(result.Module!, "bump", [new double[] { 1.0 }])), Is.EqualTo(5.0));
  }

  /// <summary>Boundary: a frozen Array the file keeps to itself never reaches an exported parameter, whose writes are made as node makes them.</summary>
  [Test]
  public void AFrozenArrayKeptInTheFile_LeavesExportedParametersWritable() {
    var result = Translate("const T = Object.freeze([1, 2]); export function first() { return T[0]; } /** @param {number[]} a */ export function bump(a) { a[0] = 5; return a[0]; }");
    Assert.That(result.Diagnostics.Where(diagnostic => diagnostic.Severity == DiagnosticSeverity.Error), Is.Empty, string.Join("; ", result.Diagnostics));
    Assert.That(Convert.ToDouble(IrInterpreter.Call(result.Module!, "bump", [new double[] { 1.0 }])), Is.EqualTo(5.0));
  }

  /// <summary>
  /// Boundary: what a script declares at its top level is internal to the translation, as the locals of an UMD factory are to node, and a
  /// declaration nested in a top-level one is no top-level name: neither leaves the file, and the writes to the file's own Arrays and to
  /// its public parameters are made as node makes them.
  /// </summary>
  [TestCase("""
    "use strict";
    const K = [16, 24];
    Object.freeze(K);
    class Box {
      constructor() { /** @type {number[]} */ this.items = []; }
      /** @param {number} n */
      add(n) { for (let i = 0; i < K.length; i++) this.items.push(K[i] * n); return this.items.length; }
    }
    /** @param {number} n */
    function f(n) { const b = new Box(); return b.add(n) * 100 + K.indexOf(24); }
    /** @param {number[]} a */
    function bump(a) { a[0] = 5; return a[0]; }
    """, 201.0)]
  [TestCase("""
    "use strict";
    const O = {
      /** @param {number} n */
      first(n) { const T = Object.freeze([1, 2]); return T[0] + n; }
    };
    /** @param {number} n */
    function f(n) { return O.first(n); }
    /** @param {number[]} a */
    function bump(a) { a[0] = 5; return a[0]; }
    """, 3.0)]
  public void AFrozenArrayOfAScript_LeavesItsPublicParametersWritable(string source, double expected) {
    var result = Translate(source, "m.js");
    Assert.That(result.Diagnostics.Where(diagnostic => diagnostic.Severity == DiagnosticSeverity.Error), Is.Empty, string.Join("; ", result.Diagnostics));
    Assert.That(Convert.ToDouble(IrInterpreter.Call(result.Module!, "f", [2.0])), Is.EqualTo(expected));
    Assert.That(Convert.ToDouble(IrInterpreter.Call(result.Module!, "bump", [new double[] { 1.0 }])), Is.EqualTo(5.0));
  }

  /// <summary>
  /// Boundary: a helper that makes a new Array on each call, as OpCodes.Hex32ToDWords does, returns one no other call holds - a frozen
  /// table made by one call leaves the Arrays of the others, the helper's own and the fields of an exported class writable; so does a
  /// helper that fills and returns what such a helper made, as lucifer.js builds its tables from OpCodes.CreateArray.
  /// </summary>
  [TestCase("const O = { /** @param {number} n */ words(n) { const w = []; for (let i = 0; i < n; i++) w.push(i); return w; } }; const K = Object.freeze(O.words(2)); export class H { constructor() { this.s = O.words(3); } run() { this.s[0] = 7; this.s.push(1); return this.s[0] + K[1] + this.s.length; } } export function f() { return new H().run(); }", 12.0)]
  [TestCase("/** @param {number} n */ function made(n) { return new Array(n).fill(0); } /** @param {number} n */ function lit(n) { return [n, n]; } const K = Object.freeze(lit(1)); export function f() { const a = lit(2); a[0] = 5; return a[0] + K[0] + made(1).length; }", 7.0)]
  [TestCase("/** @param {number} n */ function make(n) { const a = new Array(n); for (let i = 0; i < n; i++) a[i] = 0; return a; } /** @param {number} k */ function build(k) { const t = make(3); for (let x = 0; x < 3; x++) t[x] = x * k; return t; } const T = build(2); Object.freeze(T); export function f() { return T[2] + build(5)[1]; }", 9.0)]
  public void AFreshArrayOfEachCall_IsWritten(string source, double expected) {
    var result = Translate(source);
    Assert.That(result.Diagnostics.Where(diagnostic => diagnostic.Severity == DiagnosticSeverity.Error), Is.Empty, string.Join("; ", result.Diagnostics));
    Assert.That(Convert.ToDouble(IrInterpreter.Call(result.Module!, "f", [])), Is.EqualTo(expected));
  }

  /// <summary>
  /// Error paths: a helper whose result another call may hold - one Array it keeps, a local it stores, hands on, freezes, reassigns or a
  /// closure sees, a parameter it gives back - shares what one call's freeze freezes: the write is refused by name.
  /// </summary>
  [TestCase("const C = [1]; function get() { return C; } const K = Object.freeze(get()); export function f() { const a = get(); a.push(1); return a.length + K.length; }")]
  [TestCase("let last = [0]; function mk() { const w = [1]; last = w; return w; } const K = Object.freeze(mk()); export function f() { const a = mk(); a.push(1); return a.length + K.length + last.length; }")]
  [TestCase("/** @param {number[]} x */ function id(x) { return x; } const K = Object.freeze(id([1])); export function f() { const a = id([2]); a.push(1); return a.length + K.length; }")]
  [TestCase("function mk() { let w = [1]; w = [2]; return w; } const K = Object.freeze(mk()); export function f() { const a = mk(); a.push(1); return a.length + K.length; }")]
  [TestCase("function mk() { const w = [1]; const r = () => w.length; return r() > 0 ? w : [3]; } const K = Object.freeze(mk()); export function f() { const a = mk(); a.push(1); return a.length + K.length; }")]
  public void AResultAnotherCallMayHold_IsRefused(string source) {
    var result = Translate(source);
    Assert.That(result.Diagnostics.Select(diagnostic => diagnostic.Message), Has.Some.Contains("of an Array that may be frozen' is not supported yet"), string.Join("; ", result.Diagnostics));
  }

  /// <summary>The helpers of the sha512-shaped cases, a required file as OpCodes.js is, which the link keeps to itself.</summary>
  private static readonly string Ops = """
    (function (root, factory) { if (typeof module === "object" && module.exports) { module.exports = factory(); } else { root.O = factory(); } })(this, function () {
      "use strict";
      const O = {
        /** @param {number[]} d @param {number[]} s */
        copy(d, s) { for (let i = 0; i < s.length; i++) d[i] = s[i]; },
        /** @param {number[]} a */
        clear(a) { for (let i = 0; i < a.length; i++) a[i] = 0; }
      };
      return O;
    });
    """.ReplaceLineEndings("\n");

  /// <summary>A sha512-shaped entry: an exported class with a frozen table, and an instance whose method <c>feed</c> is the one given.</summary>
  private static ImportResult Hashed(string feed) => JavaScriptFrontend.Import("m.js", $$"""
    (function (root, factory) { if (typeof module === "object" && module.exports) { module.exports = factory(require("./ops")); } else { root.M = factory(root.O); } })(this, function (O) {
      "use strict";
      class Algo { constructor() { /** @type {number[]} */ this.INITIAL_HASH = Object.freeze([1, 2]); } }
      class Inst {
        /** @param {Algo} algo */
        constructor(algo) { /** @type {number[]} */ this._h = algo.INITIAL_HASH.slice(); /** @type {number[]} */ this._buf = [0, 0]; }
        {{feed}}
        result() { this._h[0] = 9; return this._h; }
      }
      function f() { const inst = new Inst(new Algo()); return inst.feed([3, 4]) * 100 + inst.result()[0] * 10 + inst._buf[0]; }
      return { Algo, Inst, f };
    });
    """.ReplaceLineEndings("\n"), read: path => path.EndsWith("ops.js", StringComparison.Ordinal) || path.EndsWith("ops", StringComparison.Ordinal) ? Ops : null);

  /// <summary>
  /// Happy path, the shape of block/gost.js (#3753): a frozen table in a public field leaves the module, so outside code may hand it to
  /// the public method - in JavaScript. The field is marked read-only at the boundary, the method's write is made (7, as node gives), and
  /// it is listed as made on that promise, which the note names.
  /// </summary>
  [Test]
  public void AFrozenTableOfAPublicField_IsMarkedAndThePublicWriteIsMadeOnThatPromise() {
    var result = Translate("export class G { constructor() { /** @type {number[]} */ this.S = Object.freeze([1, 2]); } /** @param {number[]} s */ t(s) { s[0] = 5; return s[0] + this.S[1]; } } export function run() { return new G().t([0, 0]); }");
    Assert.That(result.Diagnostics.Where(diagnostic => diagnostic.Severity == DiagnosticSeverity.Error), Is.Empty, string.Join("; ", result.Diagnostics));
    var boundary = result.Module!.FrozenBoundary;
    Assert.That(boundary.Fields.Select(field => field.Name), Is.EqualTo(new[] { "S" }));
    Assert.That(boundary.Writes.Select(write => (write.Code, write.Severity, write.Message)),
      Is.EqualTo(new[] { (JavaScriptFrontend.UnenforcedFreeze, DiagnosticSeverity.Warning, Unenforced("a store into an element", "s")) }));
    Assert.That(boundary.Writes[0].Line, Is.EqualTo(1));
    Assert.That(result.Caveats.Single(caveat => caveat.Id == JavaScriptFrontend.FrozenBoundaryCaveat).Description, Does.StartWith("read-only at the boundary: field G.S; writes safe only so: "));
    Assert.That(IrVerifier.Verify(result.Module), Is.Empty);
    Assert.That(Convert.ToDouble(IrInterpreter.Call(result.Module, "run", [])), Is.EqualTo(7.0));
  }

  /// <summary>
  /// Equivalence, one per place a frozen table leaves by: an exported variable, a static field and the result of an exported function
  /// are marked, and the public write is made on that promise.
  /// </summary>
  [TestCase("export class S { static T = Object.freeze([1, 2]); }", "global", 7.0)]
  [TestCase("const K = Object.freeze([1, 2]); export function table() { return K; }", "result", 7.0)]
  public void AFrozenTableEachWayItLeaves_IsMarked(string table, string kind, double expected) {
    var result = Translate(table + " /** @param {number[]} s */ export function t(s) { s[0] = 5; return s[0] + 2; } export function run() { return t([0, 0]); }");
    Assert.That(result.Diagnostics.Where(diagnostic => diagnostic.Severity == DiagnosticSeverity.Error), Is.Empty, string.Join("; ", result.Diagnostics));
    var boundary = result.Module!.FrozenBoundary;
    var marked = kind switch {
      "global" => boundary.Globals.Count,
      _ => boundary.Results.Count
    };
    Assert.That(marked, Is.EqualTo(1), IrFrozenBoundary.Describe(result.Module));
    Assert.That(boundary.Writes, Has.Count.EqualTo(1));
    Assert.That(Convert.ToDouble(IrInterpreter.Call(result.Module, "run", [])), Is.EqualTo(expected));
  }

  /// <summary>
  /// #3753 ruling: a frozen Array the translation itself passes into the parameter is no boundary write but a write that may meet a frozen
  /// Array, refused by name - JavaScript throws TypeError there in strict code, and a write made as written would go through - while the
  /// unfrozen call of the test above is the boundary warning. A freeze at the call site, and the frozen field handed back, alike.
  /// </summary>
  [TestCase("return new G().t(Object.freeze([0, 0]));")]
  [TestCase("const g = new G(); return g.t(g.S);")]
  public void AFrozenArrayTheTranslationPassesIntoTheParameter_IsRefusedNotWarned(string body) {
    var result = Translate("export class G { constructor() { /** @type {number[]} */ this.S = Object.freeze([1, 2]); } /** @param {number[]} s */ t(s) { s[0] = 5; return s[0] + this.S[1]; } } export function run() { " + body + " }");
    Assert.That(result.Diagnostics.Where(diagnostic => diagnostic.Severity == DiagnosticSeverity.Error).Select(diagnostic => (diagnostic.Code, diagnostic.Message)),
      Has.Some.EqualTo((JavaScriptFrontend.Unsupported, "'a store into an element of an Array that may be frozen' is not supported yet")), string.Join("; ", result.Diagnostics));
    Assert.That(result.Module?.FrozenBoundary.Writes ?? [], Is.Empty);
  }

  /// <summary>
  /// Boundary: a frozen table that stays inside and an exported table nothing freezes mark nothing and list no write; a frozen table
  /// handed to a function the module does not know may come back through any public parameter, which stays refused by name.
  /// </summary>
  [Test]
  public void ATableThatLeavesUnfrozenOrOnlyThroughAnUnknownCallee_IsNotMarked() {
    var inside = Translate("export const T = [1, 2]; const U = Object.freeze([3]); /** @param {number[]} s */ export function t(s) { s[0] = U[0]; return s[0] + T[1]; } export function run() { return t([0, 0]); }");
    Assert.That(inside.Diagnostics.Where(diagnostic => diagnostic.Severity == DiagnosticSeverity.Error), Is.Empty, string.Join("; ", inside.Diagnostics));
    Assert.That(inside.Module!.FrozenBoundary.IsEmpty, Is.True, IrFrozenBoundary.Describe(inside.Module));
    Assert.That(inside.Caveats.Select(caveat => caveat.Id), Does.Not.Contain(JavaScriptFrontend.FrozenBoundaryCaveat));
    Assert.That(Convert.ToDouble(IrInterpreter.Call(inside.Module, "run", [])), Is.EqualTo(5.0));
  }

  /// <summary>
  /// A bcrypt-pbkdf-shaped entry: an exported class with a frozen table, an internal class <c>Box</c> whose method writes its parameter,
  /// and an exported <c>f</c> with the body given.
  /// </summary>
  private static ImportResult Boxed(string box, string body, string exports = "Algo, f") => JavaScriptFrontend.Import("m.js", $$"""
    (function (root, factory) { if (typeof module === "object" && module.exports) { module.exports = factory(); } else { root.M = factory(); } })(this, function () {
      "use strict";
      class Algo { constructor() { /** @type {number[]} */ this.TABLE = Object.freeze([1, 2]); } }
      class Box {
        /** @param {number[]} data */
        put(data) { data[0] = 5; return data[0] + data[1]; }
        {{box}}
      }
      function f() { {{body}} }
      return { {{exports}} };
    });
    """.ReplaceLineEndings("\n"), read: _ => null);

  /// <summary>
  /// Boundary, the shape of kdf/bcrypt-pbkdf.js's EksBlowfish: a class no export names and whose objects never leave the file is internal,
  /// so outside code calls none of its methods, and the Array its method writes is the one the file hands it (7, as node gives).
  /// </summary>
  [Test]
  public void AClassWhoseObjectsStayInside_WritesItsParameters() {
    var result = Boxed("", "const box = new Box(); return box.put([0, 2]);");
    Assert.That(result.Diagnostics.Where(diagnostic => diagnostic.Severity == DiagnosticSeverity.Error), Is.Empty, string.Join("; ", result.Diagnostics));
    Assert.That(result.Module!.FrozenBoundary.Writes, Is.Empty);
    Assert.That(Convert.ToDouble(IrInterpreter.Call(result.Module!, "f", [])), Is.EqualTo(7.0));
  }

  /// <summary>
  /// Error paths, one per route an object of the class leaves by: returned from an exported function, kept in an Array that is, the class
  /// itself exported, and a method handing on <c>this</c> - outside code may then call the method with the exported frozen table, and the
  /// write is refused by name, or made on the promise that the target types the table read-only at the boundary (#3753).
  /// </summary>
  [TestCase("", "const box = new Box(); box.put([0, 2]); return box;")]
  [TestCase("", "const box = new Box(); box.put([0, 2]); return [box];")]
  [TestCase("", "const box = new Box(); return box.put([0, 2]);", "Algo, f, Box")]
  [TestCase("self() { return this; }", "const box = new Box(); return box.put([0, 2]);")]
  public void AClassWhoseObjectsMayLeave_IsRefused(string box, string body, string exports = "Algo, f") {
    var result = Boxed(box, body, exports);
    Assert.That(Refusals(result).Select(diagnostic => diagnostic.Message), Has.Some.Contains("'a store into an element of an Array that may be frozen' is not supported yet"), string.Join("; ", result.Diagnostics));
  }

  /// <summary>
  /// Boundary, the shape of hash/sha512.js: an exported class holds a frozen table, which outside code may hand to any public parameter.
  /// What it hands flows into the helpers the parameter is passed to, and the internal buffers the same helpers take keep their own class:
  /// their writes are made as node makes them (290), and only a write a public parameter may reach is refused by name (#3477).
  /// </summary>
  [Test]
  public void AFrozenTableOfAnExportedClass_LeavesTheBuffersHelpersShareWritable() {
    var result = Hashed("/** @param {number[]} data */ feed(data) { O.copy(this._buf, data); O.clear(this._buf); return this._buf.length; }");
    Assert.That(result.Diagnostics.Where(diagnostic => diagnostic.Severity == DiagnosticSeverity.Error), Is.Empty, string.Join("; ", result.Diagnostics));
    Assert.That(Convert.ToDouble(IrInterpreter.Call(result.Module!, "f", [])), Is.EqualTo(290.0));
  }

  /// <summary>
  /// Error paths of the same shape: a write through the public parameter itself, and a buffer the parameter is stored into, which the
  /// shared helper then writes - outside code's frozen table really reaches both, and each is refused by name.
  /// </summary>
  [TestCase("/** @param {number[]} data */ feed(data) { O.copy(this._buf, data); data[0] = 1; return this._buf.length; }", "m.js")]
  [TestCase("/** @param {number[]} data */ feed(data) { this._buf = data; O.clear(this._buf); return this._buf.length; }", "ops")]
  public void AnOutsideTableThatReachesAWrite_IsRefused(string feed, string file) {
    var result = Hashed(feed);
    var refused = Refusals(result).Where(diagnostic => diagnostic.Message.Contains("'a store into an element of an Array that may be frozen' is not supported yet")).ToList();
    Assert.That(refused, Has.Count.EqualTo(1), string.Join("; ", result.Diagnostics));
    Assert.That(refused[0].File, Does.Contain(file), string.Join("; ", result.Diagnostics));
  }

  /// <summary>
  /// Boundary: an exported frozen table makes the public parameter possibly frozen, and a local that held it and has just been given a new
  /// Array - <c>s = []</c>, as hkdf.js gives an empty salt - writes the new one, as node does; a helper whose parameter meets a frozen
  /// literal of its own, as ecdsa.js's helpers do, leaves the Array a caller hands it writable, and so does an Array literal that holds a
  /// pad beside the parameter, as ecdsa.js's hmac joins them; a row a loop body declares, fills and then freezes is a new one each time,
  /// as lucifer.js builds its diffusion rows.
  /// </summary>
  [TestCase("const T = Object.freeze([1]); export function table() { return T; } /** @param {number[]} salt */ export function f(salt) { let s = salt; if (salt.length === 0) { s = []; for (let i = 0; i < 2; i++) s.push(0); } return s.length; } export function run() { return f([]); }", 2.0)]
  [TestCase("const T = Object.freeze([1]); export function table() { return T; } const EMPTY = Object.freeze([0]); /** @param {number[]} d */ function pick(d) { const x = d.length > 1 ? d : EMPTY; return x.length; } /** @param {number[]} salt */ export function f(salt) { const pad = new Array(2); pad[0] = pick(pad); return pad[0] + salt.length; } export function run() { return f([]); }", 2.0)]
  [TestCase("export function f() { const rows = []; for (let r = 0; r < 2; r++) { const p = []; for (let m = 0; m < 3; m++) p.push(m + r); rows.push(Object.freeze(p)); } return rows.length * 10 + rows[1][2]; } export function run() { return f(); }", 23.0)]
  [TestCase("const T = Object.freeze([1]); export function table() { return T; } /** @param {number[]} message */ export function f(message) { const pad = new Array(2); for (let i = 0; i < 2; i++) pad[i] = i + 1; const parts = [pad, message]; pad.push(3); return parts.length + pad[1] + message.length; } export function run() { return f([5]); }", 5.0)]
  public void AnArrayJustMadeOrOnlyMetByANewFreeze_IsWritten(string source, double expected) {
    var result = Translate(source);
    Assert.That(result.Diagnostics.Where(diagnostic => diagnostic.Severity == DiagnosticSeverity.Error), Is.Empty, string.Join("; ", result.Diagnostics));
    Assert.That(Convert.ToDouble(IrInterpreter.Call(result.Module!, "run", [])), Is.EqualTo(expected));
  }

  /// <summary>
  /// Error paths: the local may still hold the parameter where the write stands - after the block that gave it a new Array, after a
  /// statement that hands it on, in a loop that gives it the parameter back, as an element of an Array literal beside it - and the write
  /// is refused by name.
  /// </summary>
  [TestCase("const T = Object.freeze([1]); export function table() { return T; } /** @param {number[]} salt */ export function f(salt) { let s = salt; if (salt.length === 0) { s = []; } s.push(0); return s.length; }")]
  [TestCase("const T = Object.freeze([1]); export function table() { return T; } /** @param {number[]} salt */ export function f(salt) { let s = salt; let t = s; s = []; t = s; s.push(0); return s.length + t.length; }")]
  [TestCase("const T = Object.freeze([1]); export function table() { return T; } /** @param {number[]} salt */ export function f(salt) { let s = salt; s = []; for (let i = 0; i < 2; i++) { s.push(0); s = salt; } return s.length; }")]
  [TestCase("const T = Object.freeze([1]); export function table() { return T; } /** @param {number[]} message */ export function f(message) { const pad = [1]; const parts = [pad, message]; parts[1].push(0); return parts.length; }")]
  public void ALocalThatMayStillHoldTheParameter_IsRefused(string source) {
    var result = Translate(source);
    Assert.That(Refusals(result).Select(diagnostic => diagnostic.Message), Has.Some.Contains("'push of an Array that may be frozen' is not supported yet"), string.Join("; ", result.Diagnostics));
  }

  /// <summary>
  /// Equivalence classes: a spread, a slice, Array.from and map of a frozen Array are new Arrays, which the writes change as node does;
  /// a frozen object freezes no Array.
  /// </summary>
  [TestCase("export function f() { const a = Object.freeze([1]); const b = [...a]; b.push(2); return b.length * 10 + a.length; }", 21.0)]
  [TestCase("export function f() { const a = Object.freeze([1]); const b = a.slice(); b.push(2); return b.length * 10 + a.length; }", 21.0)]
  [TestCase("export function f() { const a = Object.freeze([1]); const b = Array.from(a); b[1] = 2; return b.length * 10 + a.length; }", 21.0)]
  [TestCase("export function f() { const a = Object.freeze([1, 2]); const b = a.map(x => x * 2); b[0] = 7; return b[0] * 10 + a[0]; }", 71.0)]
  [TestCase("const E = Object.freeze({ A: 4 }); export function f() { const a = [1]; a[0] = E.A; a.push(2); return a[0] * 10 + a.length; }", 42.0)]
  public void ACopyOfAFrozenArray_IsWritten(string source, double expected) {
    var result = Translate(source);
    Assert.That(result.Diagnostics.Where(diagnostic => diagnostic.Severity == DiagnosticSeverity.Error), Is.Empty, string.Join("; ", result.Diagnostics));
    Assert.That(Convert.ToDouble(IrInterpreter.Call(result.Module!, "f", [])), Is.EqualTo(expected));
  }

  /// <summary>Outside strict code JavaScript ignores a store into a frozen Array, where a method still throws: the store is refused by name.</summary>
  [Test]
  public void AStoreOutsideStrictCode_IsRefused() {
    var result = Translate("function f() { var a = Object.freeze([1]); a[0] = 2; return a[0]; }", "m.js");
    Assert.That(result.Diagnostics.Select(diagnostic => diagnostic.Message), Has.Some.Contains("'a store into an element of a frozen Array outside strict code' is not supported yet"), string.Join("; ", result.Diagnostics));
  }
}
