using NUnit.Framework;
using Polypiler.Backends.Testing;
using Polypiler.Prototype.Testing;

namespace Polypiler.Tests.Backends.Rust;

/// <summary>
/// A removal or an insertion at a position of a shared list in Rust (#2503): the change borrows the list exclusively
/// before its arguments are evaluated, so the position, which reads the list's length, is bound first -
/// <c>let at = ply_list_index(i, c.borrow().len()); c.borrow_mut().remove(at);</c> - where it read the length under
/// the exclusive borrow and panicked with 'already borrowed'.
/// </summary>
[TestFixture]
public sealed class SharedListPositionEmitTests {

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

  private static string Emitted() {
    var module = PrototypeFixture.Import("Bag.cs", Source);
    Assert.That(RustCrates.Check(module), Is.Empty);
    return RustCrates.ModuleText(RustCrates.Emit(module));
  }

  [Test]
  public void ARemovalAtAComputedPosition_BindsThePositionFirst() {
    var text = Emitted();
    Assert.That(text, Does.Contain("let at = ply_list_index(index, self.items.borrow().clone().borrow().len());\n        self.items.borrow().clone().borrow_mut().remove(at);"));
  }

  [Test]
  public void AnInsertionAtTheEnd_BindsThePositionFirst()
    => Assert.That(Emitted(), Does.Contain("self.items.borrow().clone().borrow_mut().insert(at1, 99);"));

  [Test]
  public void ARemovalAtAConstantPosition_BindsThePositionFirst()
    => Assert.That(Emitted(), Does.Contain("let at3 = ply_list_index(0, self.items.borrow().clone().borrow().len());"));

  [Test]
  public void TheLengthIsNeverReadUnderTheExclusiveBorrow()
    => Assert.That(Emitted(), Does.Not.Contain("borrow_mut().len()"));

}
