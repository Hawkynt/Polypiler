using System.Linq;
using NUnit.Framework;
using Polypiler.Core.Types;
using Polypiler.Tests.Types.Support;

namespace Polypiler.Tests.Types;

/// <summary>
/// The oracle of the type registry's names (#133): the "Integer Types" table of BitBench's pinned
/// ReadMe.md, written independently of Polypiler. Every row of a family that is available resolves,
/// under its lower-cased name in the namespace <c>bitbench</c> and under every name of its language
/// columns, to an integer of the listed bits and signedness; the rows of a family still pending become
/// part of the test when its issue flips it in <c>spec/types/families.yaml</c>.
/// </summary>
[TestFixture]
public sealed class BitBenchTableTests {

  [Test]
  public void TheReadMe_IsThePinnedOne() => Assert.That(TypeOracles.ReadMeHash(), Is.EqualTo(TypeOracles.ReadMeSha256));

  [Test]
  public void TheIntegerTable_HasTheRowsThePinSays() {
    var rows = TypeOracles.Table("Integer Types");
    Assert.Multiple(() => {
      Assert.That(rows.Select(row => row.Name), Is.EqualTo(new[] {
        "Tiny", "Byte", "Short", "Word", "Int", "DWord", "Long", "QWord",
        "Gray8", "Gray16", "Gray32", "Gray64", "Zigzag8", "Zigzag16", "Zigzag32", "Zigzag64"
      }));
      Assert.That(rows.Count(row => TypeOracles.FamilyOf(row.Format).Available), Is.EqualTo(8));
      Assert.That(rows.Sum(row => row.Aliases.Count), Is.EqualTo(56));
    });
  }

  [Test]
  public void EveryRowOfAnAvailableFamily_ResolvesWithItsBitsAndSignedness() {
    var registry = TypeRegistry.CreateDefault();
    Assert.Multiple(() => {
      foreach (var row in TypeOracles.Table("Integer Types").Where(row => TypeOracles.FamilyOf(row.Format).Available))
        foreach (var (ns, name) in row.Aliases.Prepend(("bitbench", row.Name.ToLowerInvariant()))) {
          var type = registry.ResolveAlias(ns, name);
          Assert.That(type?.Family, Is.EqualTo(TypeFamily.Integer), $"{ns}:{name} ({row.Name})");
          Assert.That(type?.StorageBits, Is.EqualTo(row.Bits), $"{ns}:{name} ({row.Name})");
          Assert.That(type?.IsSigned, Is.EqualTo(row.Signed), $"{ns}:{name} ({row.Name})");
        }
    });
  }

  [Test]
  public void TheRowsOfAPendingFamily_AreNotYetNamed() {
    var registry = TypeRegistry.CreateDefault();
    var pending = TypeOracles.Table("Integer Types").Where(row => !TypeOracles.FamilyOf(row.Format).Available).ToList();
    Assert.That(pending, Has.Count.EqualTo(8));
    Assert.That(pending.Select(row => registry.ResolveAlias("bitbench", row.Name.ToLowerInvariant())), Is.All.Null,
      "a row that resolves belongs to a family whose entry in spec/types/families.yaml should say available");
  }

}
