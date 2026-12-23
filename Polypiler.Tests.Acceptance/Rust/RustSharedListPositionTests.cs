using System.Threading.Tasks;
using NUnit.Framework;
using Polypiler.Core.Verification.Runners;
using Polypiler.Prototype.Testing;
using Polypiler.Tests.Acceptance.Infra;

namespace Polypiler.Tests.Acceptance.Rust;

/// <summary>
/// Removals and insertions at positions of a list a field holds, in Rust (#2503), built by <c>rustc</c>: at a computed
/// position, at the end, at a position a call gives and at a constant one. They give what the interpreter gives, where
/// they panicked with 'already borrowed'.
/// </summary>
[TestFixture, Category("Acceptance"), Category("EndToEnd")]
[Layer("rust")]
public sealed class RustSharedListPositionTests {

  private const string Source = """
    using System.Collections.Generic;
    public sealed class Bag {
      private readonly List<int> _items = new List<int>();
      public int Run(int n) {
        for (var i = 0; i < 6; ++i) _items.Add(i * n);
        _items.RemoveAt(_items.Count - 2);
        _items.Insert(_items.Count, 99);
        _items.RemoveAt(Pick(_items.Count));
        _items.RemoveAt(0);
        var sum = 0;
        for (var k = 0; k < _items.Count; ++k) sum = sum * 3 + _items[k];
        return sum;
      }
      private static int Pick(int count) => count - 1;
    }
    public static class S { public static int F(int n) => new Bag().Run(n); }
    """;

  [TestCase(OverflowChecks.Panic)]
  [TestCase(OverflowChecks.Wrap)]
  public async Task PositionsOfASharedList_RunAsTheInterpreterDoes(OverflowChecks checks) {
    var module = PrototypeFixture.Import("Bag.cs", Source);
    PrototypeCall[] calls = [new("F", [2]), new("F", [5])];
    var expected = System.Array.ConvertAll(calls, call => PrototypeFixture.InterpretedOutcome(module, call));
    Assert.That(expected, Is.EqualTo(new[] { "118", "295" }));
    Assert.That(await RustRun.OutcomesAsync(module, calls, checks), Is.EqualTo(expected));
  }

}
