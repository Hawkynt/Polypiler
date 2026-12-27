using System.Linq;
using NUnit.Framework;
using Polypiler.Core.Frontends.JavaScript;
using Polypiler.Core.IR;

namespace Polypiler.Tests.Frontends.JavaScript;

/// <summary>
/// The int32 copy of a function whose JSDoc int32 parameters the calls widen to doubles (#3410): the function begins with a guard that
/// runs the copy where every widened argument is an integer the int32 holds and not -0, and its own body otherwise. Every value as node
/// gives it.
/// </summary>
[TestFixture]
public sealed class JavaScriptGuardedCopyTests {

  private const string Source = """
    /** @param {int32[]} t @param {int32} at @param {int32} bits @returns {number} */
    function pick(t, at, bits) { return t[at & 3] + t[bits & 3] * ((at * bits) % 8) + 1 / at; }
    /** @param {int32[]} t @param {int32} x @returns {number} */
    function down(t, x) { return x <= 0 ? t[x & 3] + 1 / x : down(t, x - 1); }
    /** @param {int32} x @returns {number} */
    function twice(x) { return x * 2; }
    /** @param {int32[]} t @param {int32} x @returns {number} */
    function bump(t, x) { x = x + 1; return t[x & 3]; }
    /** @param {int32[]} t @param {int32} x @returns {number} */
    export function shown(t, x) { return t[x & 3]; }
    export function run(a, b) { return pick([5, 7, 11, 13], a, b); }
    export function fall(x) { return down([5, 7, 11, 13], x); }
    export function rest(x) { return twice(x) + bump([5, 7, 11, 13], x) + shown([5, 7, 11, 13], x / 2); }
    """;

  // A script: its functions are public, called from outside as well as by the file.
  private const string Script = """
    /** @param {int32[]} t @param {int32} at @param {int32} bits @returns {number} */
    function pick(t, at, bits) { return t[at & 3] + t[bits & 3] * ((at * bits) % 8) + 1 / at; }
    function run(a, b) { return pick([5, 7, 11, 13], a, b); }
    """;

  private static readonly System.Lazy<IrModule> _script = new(() => {
    var imported = JavaScriptFrontend.Import("guarded.js", Script);
    Assert.That(imported.Diagnostics, Is.Empty);
    return imported.Module!;
  });

  private static readonly System.Lazy<IrModule> _module = new(() => {
    var imported = JavaScriptFrontend.Import("guarded.mjs", Source);
    Assert.That(imported.Diagnostics, Is.Empty);
    return imported.Module!;
  });

  private static IrFunction? Copy(string name) => _module.Value.Functions.SingleOrDefault(function => function.Name == name + "<int32>");

  private static IrFunction? Guard(string name) => _module.Value.Functions.SingleOrDefault(function => function.Name == name + "<guarded>");

  private static IrFunction Function(string name) => _module.Value.Functions.Single(function => function.Name == name);

  private static string[] Called(IrFunction function) => [.. IrTree.Nodes(function.Body).OfType<IrCall>().Select(call => call.Function)];

  [TestCase("pick")]
  [TestCase("down")]
  public void AFunctionWhoseStatedIntegersTheCallsWiden_GetsAGuardedInt32Copy(string name) {
    Assert.That(Copy(name), Is.Not.Null, name);
    Assert.That(Copy(name)!.Parameters.Skip(1).Select(parameter => parameter.Type), Is.All.EqualTo(IrType.I32));
    Assert.That(Copy(name)!.SpecialisedFrom, Is.EqualTo(name));
    Assert.That(Function(name).Parameters.Skip(1).Select(parameter => parameter.Type), Is.All.EqualTo(IrType.F64));
    Assert.That(Guard(name)!.Body.Statements, Has.Count.EqualTo(2));
    Assert.That(Guard(name)!.Body.Statements[0], Is.InstanceOf<IrIf>());
    Assert.That(Called(Guard(name)!), Is.EquivalentTo(new[] { name + "<int32>", name }));
    Assert.That(Called(Function(name)), Does.Not.Contain(name + "<int32>"));
  }

  [Test]
  public void TheCallsOfTheFile_CallTheGuard() {
    Assert.That(Called(Function("run")), Does.Contain("pick<guarded>").And.No.EqualTo("pick"));
    Assert.That(Called(Function("rest")), Does.Contain("twice").And.Contain("bump").And.Contain("shown"));
  }

  // One that lowers to nothing less, one that writes its parameter, and one the file exports, whose stated int32 a caller from outside
  // passes: no copy, no guard.
  [TestCase("twice")]
  [TestCase("bump")]
  [TestCase("shown")]
  public void AnyOtherFunction_GetsNoCopy(string name) {
    Assert.That(Copy(name), Is.Null, name);
    Assert.That(Guard(name), Is.Null, name);
  }

  [Test]
  public void TheCopysOwnCall_GoesThroughTheGuard() {
    Assert.That(Called(Copy("down")!), Does.Contain("down<guarded>").And.No.EqualTo("down<int32>"));
    Assert.That(Called(Function("down")), Does.Contain("down<guarded>"));
  }

  /// <summary>A public function keeps its body and its signature for a caller from outside; the calls of the file call the guard.</summary>
  [Test]
  public void APublicFunction_KeepsItsBody() {
    var pick = _script.Value.Functions.Single(function => function.Name == "pick");
    Assert.That(pick.IsPublic, Is.True);
    Assert.That(pick.Parameters.Skip(1).Select(parameter => parameter.Type), Is.All.EqualTo(IrType.F64));
    Assert.That(IrTree.Nodes(pick.Body).OfType<IrCall>(), Is.Empty);
    Assert.That(_script.Value.Functions.Select(function => function.Name), Does.Contain("pick<int32>").And.Contain("pick<guarded>"));
    Assert.That(IrTree.Nodes(_script.Value.Functions.Single(function => function.Name == "run").Body).OfType<IrCall>().Select(call => call.Function), Is.EquivalentTo(new[] { "pick<guarded>" }));
    Assert.That(IrInterpreter.Call(_script.Value, "run", [2147483647.0, 2147483647.0]), Is.EqualTo(13.000000000465661));
    Assert.That(IrInterpreter.Call(_script.Value, "pick", [new[] { 5, 7, 11, 13 }, -0.0, 3.0]), Is.EqualTo(double.NegativeInfinity));
  }

  // The copy (int32 and its edges, a product past 2^53 whose remainder is that of the rounded double) and the original (past the int32
  // on either side, NaN, a fraction, -0).
  [TestCase(3.0, 5.0, 62.333333333333336)]
  [TestCase(2147483647.0, 2147483647.0, 13.000000000465661)]
  [TestCase(-2147483648.0, 2147483647.0, 4.999999999534339)]
  [TestCase(2147483648.0, 1.0, 5.000000000465661)]
  [TestCase(-2147483649.0, 1.0, 5.999999999534339)]
  [TestCase(double.NaN, 1.0, double.NaN)]
  [TestCase(1.5, 2.0, 40.666666666666664)]
  [TestCase(-0.0, 3.0, double.NegativeInfinity)]
  [TestCase(3.0, -0.0, 13.333333333333334)]
  [TestCase(3.0, double.NaN, double.NaN)]
  public void TheGuardedFunction_IsNodes(double at, double bits, double expected)
    => Assert.That(IrInterpreter.Call(_module.Value, "run", [at, bits]), Is.EqualTo(expected));

  [TestCase(3.0, double.PositiveInfinity)]
  [TestCase(0.0, double.PositiveInfinity)]
  [TestCase(-0.0, double.NegativeInfinity)]
  [TestCase(2.5, 3.0)]
  [TestCase(-3.0, 6.666666666666667)]
  public void TheRecursiveFunction_IsNodes(double x, double expected)
    => Assert.That(IrInterpreter.Call(_module.Value, "fall", [x]), Is.EqualTo(expected));

  // Through the guard and from outside alike: twice 2x, bump the element after x, shown the element x / 2 & 3 picks.
  [TestCase(3.0, 6.0 + 5.0 + 7.0)]
  [TestCase(2.0, 4.0 + 13.0 + 7.0)]
  [TestCase(-0.0, 0.0 + 7.0 + 5.0)]
  [TestCase(5.5, 11.0 + 11.0 + 11.0)]
  public void TheRest_IsNodes(double x, double expected)
    => Assert.That(IrInterpreter.Call(_module.Value, "rest", [x]), Is.EqualTo(expected));

  // #3881: the copy takes int32 for the widened parameters only; any other takes what the calls pass, as the original does. A stated
  // uint64 the calls pass doubles stays a double, so total * 8 is no BigInt times a Number; a stated int32[] the calls pass doubles in
  // stays a float64[].
  private const string Others = """
    /** @param {int} pending @param {uint64} total @returns {number} */
    function blocks(pending, total) { return (pending & 63) * 3 + (pending < 56 ? total * 8 : total) + 1 / pending; }
    /** @param {int32[]} probs @param {int32} at @param {int32} bits @returns {number} */
    function tree(probs, at, bits) { return probs[(at + bits) & 3] + ((at * bits) % 8) + 1 / at; }
    export function hash(p, n) { return blocks(p, n); }
    export function code(at, bits) { const probs = [0.5, 1024, 2048, 1.25]; return tree(probs, at, bits); }
    """;

  private static readonly System.Lazy<IrModule> _others = new(() => {
    var imported = JavaScriptFrontend.Import("others.mjs", Others);
    Assert.That(imported.Diagnostics, Is.Empty);
    return imported.Module!;
  });

  [TestCase("blocks", 1)]
  [TestCase("tree", 0)]
  public void TheCopysOtherParameters_TakeWhatTheCallsPass(string name, int index) {
    var copy = _others.Value.Functions.SingleOrDefault(function => function.Name == name + "<int32>");
    Assert.That(copy, Is.Not.Null, name);
    var original = _others.Value.Functions.Single(function => function.Name == name);
    Assert.That(copy!.Parameters[index].Type, Is.EqualTo(original.Parameters[index].Type));
    Assert.That(copy.Parameters.Where((_, at) => at != index).Select(parameter => parameter.Type), Is.All.EqualTo(IrType.I32));
  }

  // Through the copy (integers) and the original (a fraction, -0, past the int32).
  [TestCase(3.0, 10.0, 9.0 + 80.0 + 1.0 / 3.0)]
  [TestCase(60.0, 10.0, 180.0 + 10.0 + 1.0 / 60.0)]
  [TestCase(2.5, 10.0, 6.0 + 80.0 + 0.4)]
  [TestCase(-0.0, 1.0, double.NegativeInfinity)]
  [TestCase(4294967296.0, 1.5, 0.0 + 1.5 + 1.0 / 4294967296.0)]
  public void TheCopyOverABigIntStatedDouble_IsNodes(double pending, double total, double expected)
    => Assert.That(IrInterpreter.Call(_others.Value, "hash", [pending, total]), Is.EqualTo(expected));

  [TestCase(1.0, 2.0, 1.25 + 2.0 + 1.0)]
  [TestCase(2.0, 2.0, 0.5 + 4.0 + 0.5)]
  [TestCase(1.5, 1.5, 1.25 + 2.25 + 1.0 / 1.5)]
  public void TheCopyOverADoubleArray_IsNodes(double at, double bits, double expected)
    => Assert.That(IrInterpreter.Call(_others.Value, "code", [at, bits]), Is.EqualTo(expected));

}
