using System.Linq;
using NUnit.Framework;
using Polypiler.Core.Frontends.JavaScript;
using Polypiler.Core.IR;

namespace Polypiler.Tests.Frontends.JavaScript;

/// <summary>
/// The int32 fields of an object parameter that an int32 copy reads bounded (#3405): cross.js's FpVecByMatrix computes
/// <c>p.n - p.k</c>, <c>i * nk</c> and <c>row + j</c> of int32 fields, whose differences and products leave the int32 in doubles. The copy
/// reads them as integers of [0, 2^15 - 1], so all of them are int32, and the guard tests that the fields hold such integers; any other
/// object runs the function itself. Every value as node gives it.
/// </summary>
[TestFixture]
public sealed class JavaScriptBoundedFieldTests {

  private const string Source = """
    class Params {
      /** @param {int32} n @param {int32} k */
      constructor(n, k) {
        /** @type {int32} */
        this.n = n;
        /** @type {int32} */
        this.k = k;
      }
    }
    class Moving {
      /** @param {int32} n */
      constructor(n) {
        /** @type {int32} */
        this.n = n;
      }
      grow() { this.n = this.n + 1; }
    }
    /** @param {Params} p @param {int32[]} e @returns {number} */
    function mul(p, e) {
      const nk = p.n - p.k;
      const acc = new Float64Array(nk);
      for (let i = 0; i < p.k; ++i) {
        const row = i * nk;
        for (let j = 0; j < nk; ++j) acc[j] += e[i] * ((row + j) % 7);
      }
      let sum = 0;
      for (let j = 0; j < nk; ++j) sum += acc[j] % 127;
      return sum;
    }
    /** @param {Moving} m @param {int32[]} e @returns {number} */
    function moved(m, e) { const half = m.n - 1; let s = 0; for (let j = 0; j < half; ++j) s += e[j & 1]; return s; }
    export function run(which) {
      const p = which === 0 ? new Params(5, 3) : which === 1 ? new Params(32767, 1) : which === 2 ? new Params(32768, 1) : which === 3 ? new Params(3, 3) : new Params(40000, 2);
      return mul(p, [3, 5, 7]);
    }
    export function step(n) { const m = new Moving(4); if (n > 0) m.grow(); return moved(m, [2, 9]); }
    class Early {
      /** @param {int32} n */
      constructor(n) {
        /** @type {number} */
        this.first = early(this, [3, 5, 7, 9]);
        /** @type {int32} */
        this.n = n;
      }
    }
    /** @param {Early} p @param {int32[]} t @returns {number} */
    function early(p, t) { const half = p.n - 1; let s = 0; for (let j = 0; j < half; ++j) s += t[j & 3]; return s; }
    export function made(n) { const p = new Early(n); return early(p, [3, 5, 7, 9]); }
    class Linked {
      /** @param {int32} n @param {Linked|null} other */
      constructor(n, other) {
        /** @type {int32} */
        this.n = n;
        if (other !== null) other.n = 3;
      }
    }
    /** @param {Linked} p @param {int32[]} t @returns {number} */
    function linked(p, t) {
      let s = 0;
      const half = p.n - 1;
      for (let j = 0; j < half; ++j) s += t[j & 3];
      const q = new Linked(1, p);
      return s * 10 + p.n + q.n;
    }
    export function relinked() { const p = new Linked(5, null); return linked(p, [3, 5, 7, 9]); }
    class Options {
      constructor() {
        /** @type {int32} */
        this.n = 4;
        /** @type {int32} */
        this.k = 2;
      }
    }
    /** @param {Options} into @param {Options} from */
    function copyKeys(into, from) { for (const key of Object.keys(from)) into[key] = from[key]; }
    /** @param {Options} p @param {int32[]} t @returns {number} */
    function keyed(p, t) { const half = p.n - p.k; let s = 0; for (let j = 0; j < half; ++j) s += t[j & 3]; return s; }
    export function copied() { const p = new Options(), q = new Options(); copyKeys(p, q); return keyed(p, [3, 5, 7, 9]); }
    """;

  private static readonly System.Lazy<IrModule> _module = new(() => {
    var imported = JavaScriptFrontend.Import("bounded.mjs", Source);
    Assert.That(imported.Diagnostics, Is.Empty);
    return imported.Module!;
  });

  private static IrFunction? Named(string name) => _module.Value.Functions.SingleOrDefault(function => function.Name == name);

  private static int Conversions(IrFunction function) => IrTree.Nodes(function.Body).OfType<IrConvert>().Count(convert => convert is { Type.IsInteger: true, Operand.Type.IsFloat: true });

  [Test]
  public void AFunctionOfBoundedFields_GetsAnInt32CopyThatConvertsFewerDoubles() {
    Assert.That(Named("mul<int32>"), Is.Not.Null);
    // The counters bounded by nk are int32, so no index converts a double: only the length of the new array still does.
    Assert.That(Named("mul<int32>")!.Locals.Where(local => local.Name == "j").Select(local => local.Type), Is.All.EqualTo(IrType.I32));
    Assert.That(Conversions(Named("mul<int32>")!), Is.EqualTo(1));
    Assert.That(Conversions(Named("mul")!), Is.EqualTo(5));
    Assert.That(IrTree.Nodes(Named("mulGuarded")!.Body).OfType<IrIsNull>(), Has.Exactly(1).Items);
    Assert.That(IrTree.Nodes(Named("run")!.Body).OfType<IrCall>().Select(call => call.Function), Does.Contain("mulGuarded"));
  }

  /// <summary>A field a method writes may change while the copy runs: no copy.</summary>
  [Test]
  public void AFieldAMethodWrites_IsNotBounded() {
    Assert.That(Named("moved<int32>"), Is.Null);
    Assert.That(Named("movedGuarded"), Is.Null);
  }

  /// <summary>
  /// A constructor that hands its object to a call before it stores the field: JavaScript reads undefined there, which no int32 holds
  /// and the guard could not tell from 0, so the field is not bounded and the function gets no copy.
  /// </summary>
  [Test]
  public void AFieldOfAnObjectItsConstructorHandsOn_IsNotBounded() {
    Assert.That(Named("early<int32>"), Is.Null);
    Assert.That(Named("earlyGuarded"), Is.Null);
  }

  /// <summary>A constructor that stores the field of another object may change one the copy reads: only its stores into <c>this</c> leave the field bounded.</summary>
  [Test]
  public void AFieldAConstructorStoresIntoAnotherObject_IsNotBounded() {
    Assert.That(Named("linked<int32>"), Is.Null);
    Assert.That(Named("linkedGuarded"), Is.Null);
    Assert.That(IrInterpreter.Call(_module.Value, "relinked", []), Is.EqualTo(244.0));
  }

  /// <summary>A key loop stores every field of its object, which no store in the file names.</summary>
  [Test]
  public void AFieldAKeyLoopStores_IsNotBounded() {
    Assert.That(Named("keyed<int32>"), Is.Null);
    Assert.That(Named("keyedGuarded"), Is.Null);
    Assert.That(IrInterpreter.Call(_module.Value, "copied", []), Is.EqualTo(8.0));
  }

  // The copy: small, n at 2^15 - 1, no iteration; the function itself: n at 2^15 and past it.
  [TestCase(0, 91.0)]
  [TestCase(1, 294885.0)]
  [TestCase(3, 0.0)]
  [TestCase(2, 294903.0)]
  [TestCase(4, 959952.0)]
  public void TheGuardedFunction_IsNodes(int which, double expected)
    => Assert.That(IrInterpreter.Call(_module.Value, "run", [(double)which]), Is.EqualTo(expected));

  [TestCase(0, 13.0)]
  [TestCase(1, 22.0)]
  public void TheUnboundedFunction_IsNodes(int n, double expected)
    => Assert.That(IrInterpreter.Call(_module.Value, "step", [(double)n]), Is.EqualTo(expected));

}
