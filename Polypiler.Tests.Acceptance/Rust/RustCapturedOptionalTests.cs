using System.Threading.Tasks;
using NUnit.Framework;
using Polypiler.Core.Verification.Runners;
using Polypiler.Prototype.Testing;
using Polypiler.Tests.Acceptance.Infra;

namespace Polypiler.Tests.Acceptance.Rust;

/// <summary>
/// An optional number a closure captures and assigns, shared in an <c>Rc&lt;Cell&lt;Option&lt;T&gt;&gt;&gt;</c>, as the
/// counter of compression/arj.js read from an array that may hold none (#2907), built by <c>rustc</c>. It gives what
/// the interpreter gives.
/// </summary>
[TestFixture, Category("Acceptance"), Category("EndToEnd")]
[Layer("rust")]
public sealed class RustCapturedOptionalTests {

  private const string Methods = """
    public static int F(int k) {
      int? c;
      if (k > 0) c = k; else c = null;
      Func<int> f = () => { c = (c ?? 10) - 1; return c ?? 0; };
      var sum = 0;
      while (f() >= 0) sum = sum * 3 + (c ?? 0);
      return sum;
    }
    """;

  [TestCase(OverflowChecks.Panic)]
  [TestCase(OverflowChecks.Wrap)]
  public async Task AnOptionalAClosureAssigns_RunsAsTheInterpreterDoes(OverflowChecks checks) {
    var module = PrototypeFixture.Import("Counter.cs", "using System; " + PrototypeFixture.Wrap(Methods));
    PrototypeCall[] calls = [new PrototypeCall("F", [0]), new PrototypeCall("F", [1]), new PrototypeCall("F", [4])];
    var expected = System.Array.ConvertAll(calls, call => PrototypeFixture.InterpretedOutcome(module, call));
    Assert.That(expected, Is.EqualTo(new[] { "250959", "0", "102" }));
    Assert.That(await RustRun.OutcomesAsync(module, calls, checks), Is.EqualTo(expected));
  }

}
