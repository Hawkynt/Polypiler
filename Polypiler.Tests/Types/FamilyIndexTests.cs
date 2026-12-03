using System;
using System.Linq;
using NUnit.Framework;
using Polypiler.Core.Types;
using Polypiler.Tests.Types.Support;

namespace Polypiler.Tests.Types;

/// <summary>
/// The family index <c>spec/types/families.yaml</c> (#133): every family names a <see cref="TypeFamily"/>
/// and the issue that delivers it, and every spelling of an available family resolves to a type of it.
/// </summary>
[TestFixture]
public sealed class FamilyIndexTests {

  [Test]
  public void EveryEntry_NamesAFamilyAndAnIssue() {
    var entries = TypeOracles.Families();
    Assert.Multiple(() => {
      Assert.That(entries, Has.Count.EqualTo(30));
      Assert.That(entries.Select(entry => entry.Name), Is.Unique);
      Assert.That(entries.Select(entry => entry.Family), Is.All.Matches<string>(family => Enum.TryParse<TypeFamily>(family, out _)));
      Assert.That(entries.Select(entry => entry.Issue), Is.All.Positive);
      Assert.That(entries.Where(entry => entry.Issue == 133).Select(entry => entry.Available), Is.All.True, "this issue's families are delivered");
    });
  }

  [Test]
  public void EverySpellingOfAnAvailableFamily_Resolves() {
    var registry = TypeRegistry.CreateDefault();
    Assert.Multiple(() => {
      foreach (var entry in TypeOracles.Families().Where(entry => entry.Available))
        foreach (var spelling in entry.Resolves)
          Assert.That(registry.Resolve(spelling)?.Family.ToString(), Is.EqualTo(entry.Family), $"{spelling} of '{entry.Name}'");
    });
  }

  [Test]
  public void EveryBuiltin_IsInAnAvailableFamily() {
    var listed = TypeOracles.Families().Where(entry => entry.Available).SelectMany(entry => entry.Resolves).ToHashSet(StringComparer.Ordinal);
    Assert.That(TypeSpec.Builtins().Select(type => type.Id.Spelling), Is.SubsetOf(listed));
  }

}
