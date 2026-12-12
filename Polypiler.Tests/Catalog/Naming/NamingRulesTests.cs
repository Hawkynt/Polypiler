using System.IO;
using System.Linq;
using NUnit.Framework;
using Polypiler.Catalog;
using Polypiler.Catalog.Naming;
using Polypiler.Core;
using Polypiler.Tests.Catalog.Store;
using Polypiler.Tooling.Catalog;
using Polypiler.Tooling.Catalog.Store;
using Polypiler.Tooling.Spec;
using Polypiler.Tests.Catalog.Model;

namespace Polypiler.Tests.Catalog.Naming;

/// <summary>The naming rules of a whole catalogue and their place in <c>catalog build</c> (#601).</summary>
[TestFixture]
public sealed class NamingRulesTests {

  private static CatalogProblem[] Check(params string[] ids) => [.. NamingRules.Check(ids.Select(AlgorithmId.Parse))];

  [Test]
  public void TheFixtureCatalogue_BreaksNoRule()
    => Assert.That(NamingRules.Check(NamingTesting.Catalog().Entries.Select(entry => entry.Id)), Is.Empty);

  /// <summary>Test design 14: two IDs with one rendered name, named in the first language of the table.</summary>
  [Test]
  public void TwoIdsWithOneName_Collide() {
    var problem = Check("color.dithering.bayer8x8", "color.dithering.bayer-8x8").Single();
    Assert.That((problem.Rule, problem.EntryId, problem.Message), Is.EqualTo((NamingRules.NamespaceCollision, "color.dithering.bayer-8x8",
      "'color.dithering.bayer-8x8' and 'color.dithering.bayer8x8' both map to 'Hawkynt.Color.Dithering.Bayer8x8' for csharp")));
  }

  [Test]
  public void ThreeIdsWithOneName_AreThreePairsInIdOrder()
    => Assert.That(Check("a.bc-d", "a.b-cd", "a.bcd").Select(problem => problem.Message), Is.EqualTo(new[] {
      "'a.b-cd' and 'a.bc-d' both map to 'Hawkynt.A.BCd' for csharp",
      "'a.b-cd' and 'a.bcd' both map to 'Hawkynt.A.BCd' for csharp",
      "'a.bc-d' and 'a.bcd' both map to 'Hawkynt.A.BcD' for csharp" }));

  [Test]
  public void ATrailingHyphen_CollidesWithoutIt()
    => Assert.That(Check("text.class", "text.class-").Select(problem => problem.Message),
      Is.EqualTo(new[] { "'text.class' and 'text.class-' both map to 'Hawkynt.Text.Class' for csharp" }));

  /// <summary>Test design 15: an ID that is also a namespace.</summary>
  [Test]
  public void AnIdThatIsANamespace_IsNamedOnce() {
    var problems = Check("checksum.crc32", "checksum.crc32.table", "checksum.crc32.table-x", "checksum.crc32-b");
    Assert.That(problems.Select(problem => (problem.Rule, problem.EntryId, problem.Message)), Is.EqualTo(new[] {
      (NamingRules.IdShadowsNamespace, "checksum.crc32", "'checksum.crc32' is both an algorithm and a namespace") }));
  }

  [Test]
  public void ShadowsComeBeforeCollisions_AndDuplicatesCountOnce() {
    var problems = Check("a.b", "a.b.c", "a.b.c", "x.y-z", "x.yz");
    Assert.That(problems.Select(problem => problem.Rule), Is.EqualTo(new[] { NamingRules.IdShadowsNamespace, NamingRules.NamespaceCollision }));
    Assert.That(() => NamingRules.Check(null!), Throws.ArgumentNullException);
  }

  [Test]
  public void NamingProblems_ArePLY0908() {
    var problem = Check("x.y-z", "x.yz").Single();
    var diagnostic = problem.ToDiagnostic("catalog");
    Assert.That((diagnostic.Code, diagnostic.Message, diagnostic.ExitCode), Is.EqualTo(("PLY0908", problem.Message, (ExitCode?)ExitCode.EnvironmentError)));
    Assert.That(new CatalogProblem("unique-id", "twice", "a.b").ToDiagnostic("catalog").Code, Is.EqualTo("PLY0900"));
    Assert.That((NamingRules.IsNamingRule(NamingRules.NamespaceCollision), NamingRules.IsNamingRule(NamingRules.IdShadowsNamespace), NamingRules.IsNamingRule("unique-id"), NamingRules.IsNamingRule(null)),
      Is.EqualTo((true, true, false, false)));
  }

  [Test]
  public void TheSelectorDiagnostics_ArePLY0901() {
    Assert.That(Selector.TryParse("audio.codecs", out var selector), Is.True);
    var none = CatalogDiagnostics.NoMatch(selector);
    var invalid = CatalogDiagnostics.InvalidSelector("a..b", "segment 2 is empty");
    Assert.That((none.Code, none.Message, invalid.Code, invalid.Message), Is.EqualTo(("PLY0901", "selector 'audio.codecs' matches no catalogue entry", "PLY0901", "selector 'a..b' is not valid: segment 2 is empty")));
  }

  /// <summary>The builder holds every built index to the naming rules; the verb reports their problems as PLY0908.</summary>
  [TestCase("color/dithering/bayer8x8.yaml", "color.dithering.bayer8x8", "PLY0908: 'color.dithering.bayer-8x8' and 'color.dithering.bayer8x8' both map to 'Hawkynt.Color.Dithering.Bayer8x8' for csharp")]
  [TestCase("checksum/adler32/table.yaml", "checksum.adler32.table", "PLY0908: 'checksum.adler32' is both an algorithm and a namespace")]
  public void TheBuild_RefusesACatalogueThatBreaksANamingRule(string document, string id, string expected) {
    using var tree = new StoreTree();
    var template = File.ReadAllText(Path.Combine(tree.Spec, "checksum", "adler32.yaml"));
    tree.Write("spec/catalog/color/dithering/bayer-8x8.yaml", template.Replace("checksum.adler32", "color.dithering.bayer-8x8"));
    tree.Write("spec/catalog/" + document, template.Replace("checksum.adler32", id));
    var result = new CatalogIndexBuilder(CatalogTesting.Rules).Build(SpecTree.Load(Path.Combine(tree.Root, "spec")), tree.Catalog);
    Assert.That((result.IndexJson, result.Problems.Single().ToDiagnostic("catalog/index.json").Code), Is.EqualTo(((string?)null, "PLY0908")));

    using var output = new StringWriter();
    using var error = new StringWriter();
    var before = StoreTree.Sha256(tree.Index);
    Assert.That(new BuildVerb(tree.Root).Run([], output, error), Is.EqualTo(1));
    Assert.That((error.ToString().ReplaceLineEndings("\n"), output.ToString()), Is.EqualTo(($"polypiler: error {expected}\n", "")));
    Assert.That(StoreTree.Sha256(tree.Index), Is.EqualTo(before), "a refused build leaves the index as it was");
  }

}
