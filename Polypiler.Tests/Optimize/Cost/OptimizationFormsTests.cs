using System;
using System.Collections.Generic;
using System.IO;
using System.Linq;
using NUnit.Framework;
using Polypiler.Core;
using Polypiler.Core.Optimize.Cost;
using Polypiler.Prototype.Testing;

namespace Polypiler.Tests.Optimize.Cost;

/// <summary>
/// The optional forms a cost profile declares (#1205): the registry <c>spec/optimize/forms.yaml</c>, the key
/// <c>forms</c> of <c>cost.yaml</c> and the answers of <see cref="CostModel.IsAvailable"/>, one test per row of
/// the issue's test design. The expected answers are written by hand from the fixture profiles.
/// </summary>
[TestFixture]
public sealed class OptimizationFormsTests {

  private static readonly string[] _nine = [
    "data.overlap", "alloc.stack", "storage.soa", "storage.field-order", "storage.hot-cold", "storage.compressed-pointer",
    "storage.transposed", "expression.balanced", "float.reciprocal-multiply"];

  private static string ProblemOf(string forms)
    => Assert.Throws<CostProfileException>(() => TargetCostProfile.Parse(CostFixtures.Minimal + forms + "\n", "p.yaml"))!.Diagnostic.Message;

  private static string[] Available(CostModel model) => [.. _nine.Where(model.IsAvailable)];

  [Test]
  public void TheRegistry_HoldsTheNineFormsOfTheIssueInOrder_EachWithAMeaningAndAConsumer() {
    Assert.That(OptimizationForms.Registered.Select(form => form.Name), Is.EqualTo(_nine));
    Assert.That(OptimizationForms.All.Keys, Is.EquivalentTo(_nine));
    Assert.That(OptimizationForms.All["data.overlap"], Is.EqualTo(new FormInfo("data.overlap",
      "the backend lays out the read-only data image itself and can address a block at an offset inside another", "#1207, #1199")));
    Assert.That(OptimizationForms.Registered, Has.All.Matches<FormInfo>(form => form.Meaning.Length > 0 && form.ConsumedBy.StartsWith('#')));
  }

  [Test]
  public void TheEmbeddedRegistry_IsTheFileOfTheSpec()
    => Assert.That(OptimizationForms.Parse(File.ReadAllText(Path.Combine(PrototypeFixture.RepositoryRoot, "spec", "optimize", "forms.yaml"))), Is.EqualTo(OptimizationForms.Registered));

  [Test]
  public void NoRegisteredForm_IsABuiltInForm()
    => Assert.That(OptimizationForms.All.Keys.Intersect(CostModel.UniversalForms.Concat(["native", "sequence", "helper", "swar", "simd", "threads", "gpu", "npu"])), Is.Empty);

  // Row 1.
  [Test]
  public void TwoListedForms_AreAvailable_AndTheOtherSevenAreNot() {
    var model = CostFixtures.Model("forms-valid");
    Assert.That(Available(model), Is.EqualTo(new[] { "data.overlap", "alloc.stack" }));
    Assert.That(model.Profile.Forms, Is.EquivalentTo(new[] { "data.overlap", "alloc.stack" }));
  }

  // Row 2.
  [Test]
  public void Wide_ListsAllNine() => Assert.That(Available(CostFixtures.Model("wide")), Is.EqualTo(_nine));

  // Row 3.
  [TestCaseSource(nameof(_nine))]
  public void EachRegisteredFormAlone_IsTheOnlyOneAvailable(string form)
    => Assert.That(Available(CostFixtures.Inline($"forms: [{form}]\n")), Is.EqualTo(new[] { form }));

  // Row 5.
  [Test]
  public void BuiltInForms_StayAvailableBesideListedOnes_AndUnchangedByTheKey() {
    const string Vector = "simd:\n  - { width: 128, setup: 4, perBlock: 1 }\n";
    var with = CostFixtures.Inline(Vector + "forms: [alloc.stack]\n");
    var without = CostFixtures.Inline(Vector);

    Assert.That((with.IsAvailable("simd"), with.IsAvailable("simd-128"), with.IsAvailable("alloc.stack")), Is.EqualTo((true, true, true)));
    foreach (var form in CostModel.UniversalForms.Concat(["simd", "simd-128", "swar", "threads", "gpu", "npu", "native"]))
      Assert.That(with.IsAvailable(form), Is.EqualTo(without.IsAvailable(form)), form);
    Assert.That(without.IsAvailable("alloc.stack"), Is.False);
  }

  [Test]
  public void ADeclaredForm_ChangesNoCost() {
    var with = CostFixtures.Inline("forms: [data.overlap]\n");
    var without = CostFixtures.Inline("");
    Assert.That(with.Of(CostFixtures.Rotate), Is.EqualTo(without.Of(CostFixtures.Rotate)));
    Assert.That(with.Placements(CountFact.Constant(100)), Is.EqualTo(without.Placements(CountFact.Constant(100))));
  }

  // Row 6.
  [TestCase("", 0)]
  [TestCase("forms: []\n", 0)]
  [TestCase("forms: [storage.soa]\n", 1)]
  public void TheNumberOfAvailableForms_IsTheNumberListed(string forms, int count) {
    var model = CostFixtures.Inline(forms);
    Assert.That((Available(model).Length, model.Profile.Forms.Count), Is.EqualTo((count, count)));
  }

  [Test]
  public void Narrow_WithoutTheKey_ListsNothing() {
    var model = CostFixtures.Model("narrow");
    Assert.That((Available(model).Length, model.Profile.Forms.Count), Is.EqualTo((0, 0)));
  }

  // Row 7.
  [Test]
  public void FormNames_AreCaseSensitive()
    => Assert.That(ProblemOf("forms: [Data.Overlap]"), Does.StartWith("cost profile 'p.yaml': forms: unknown form 'Data.Overlap' (registered: data.overlap, alloc.stack,"));

  // Row 8.
  [Test]
  public void AnUnregisteredName_IsPly0356NamingTheRegisteredOnes() {
    var path = CostFixtures.PathOf("forms-unknown");
    var diagnostic = Assert.Throws<CostProfileException>(() => TargetCostProfile.Load(path))!.Diagnostic;

    Assert.That((diagnostic.Code, diagnostic.ExitCode, diagnostic.Line), Is.EqualTo(("PLY0356", (ExitCode?)ExitCode.InvalidSource, 6)));
    Assert.That(diagnostic.Message, Is.EqualTo($"cost profile '{path}': forms: unknown form 'data.overlapp' (registered: {string.Join(", ", _nine)})"));
  }

  // Row 9.
  [Test]
  public void ADuplicateEntry_IsPly0356()
    => Assert.That(Assert.Throws<CostProfileException>(() => TargetCostProfile.Load(CostFixtures.PathOf("forms-duplicate")))!.Diagnostic.Message,
      Does.EndWith("forms: 'alloc.stack' listed twice"));

  // Row 10.
  [TestCase("forms: alloc.stack")]
  [TestCase("forms: [1]")]
  [TestCase("forms: [true]")]
  [TestCase("forms: [~]")]
  [TestCase("forms: [0x1F]")]
  [TestCase("forms: [.inf]")]
  [TestCase("forms: [[alloc.stack]]")]
  [TestCase("forms: [{ a: b }]")]
  [TestCase("forms: ['']")]
  [TestCase("forms: { a: b }")]
  public void AnythingButAListOfStrings_IsPly0356(string forms) => Assert.That(ProblemOf(forms), Does.EndWith("forms: expected a list of strings"));

  [Test]
  public void AQuotedNumber_IsAString_AndSoAnUnknownForm() => Assert.That(ProblemOf("forms: ['1']"), Does.Contain("forms: unknown form '1'"));

  [Test]
  public void TheWrongTypeFixture_IsPly0356()
    => Assert.That(Assert.Throws<CostProfileException>(() => TargetCostProfile.Load(CostFixtures.PathOf("forms-wrong-type")))!.Diagnostic.Message,
      Does.EndWith("forms: expected a list of strings"));

  // Row 12.
  [TestCase("nonsense")]
  [TestCase("data.overlapp")]
  [TestCase("")]
  public void ANameNeitherBuiltInNorRegistered_IsNotAvailable(string form) => Assert.That(CostFixtures.Model("wide").IsAvailable(form), Is.False);

  // Row 11: the registry refuses what its schema refuses, and a name registered twice, which no schema states.
  [TestCase("schema: 1\nforms:\n  - { name: a.b, meaning: m, consumedBy: ['#1'] }\n  - { name: a.b, meaning: n, consumedBy: ['#2'] }\n", "forms[1].name: 'a.b' is registered twice")]
  [TestCase("schema: 1\nforms:\n  - { name: a.b, meaning: m, consumedBy: [] }\n", "forms[0].consumedBy: a non-empty list of issues '#<number>' is required")]
  [TestCase("schema: 1\nforms:\n  - { name: a.b, meaning: m, consumedBy: ['1207'] }\n", "forms[0].consumedBy: a non-empty list of issues '#<number>' is required")]
  [TestCase("schema: 1\nforms:\n  - { name: a.b, meaning: m, consumedBy: ['#0'] }\n", "forms[0].consumedBy: a non-empty list of issues '#<number>' is required")]
  [TestCase("schema: 1\nforms:\n  - { name: a.b, meaning: m, consumedBy: ['#'] }\n", "forms[0].consumedBy: a non-empty list of issues '#<number>' is required")]
  [TestCase("schema: 1\nforms:\n  - { name: a.b, meaning: m, consumedBy: [['#1']] }\n", "forms[0].consumedBy: a non-empty list of issues '#<number>' is required")]
  [TestCase("schema: 1\nforms:\n  - { name: a.b, meaning: m, other: ['#1'] }\n", "forms[0].consumedBy: a non-empty list of issues '#<number>' is required")]
  [TestCase("schema: 1\nforms:\n  - { name: a.b, meaning: m }\n", "forms[0]: name, meaning and consumedBy are required, and nothing else")]
  [TestCase("schema: 1\nforms:\n  - a.b\n", "forms[0]: name, meaning and consumedBy are required, and nothing else")]
  [TestCase("schema: 1\nforms:\n  - { name: a.b, meaning: '', consumedBy: ['#1'] }\n", "forms[0].meaning: a non-empty text is required")]
  [TestCase("schema: 1\nforms:\n  - { nam: a.b, meaning: m, consumedBy: ['#1'] }\n", "forms[0].name: a non-empty text is required")]
  [TestCase("schema: 1\nforms:\n  - { name: ab, meaning: m, consumedBy: ['#1'] }\n", "forms[0].name: 'ab' is not a dotted lower-case name")]
  [TestCase("schema: 1\nforms:\n  - { name: A.b, meaning: m, consumedBy: ['#1'] }\n", "forms[0].name: 'A.b' is not a dotted lower-case name")]
  [TestCase("schema: 1\nforms:\n  - { name: a..b, meaning: m, consumedBy: ['#1'] }\n", "forms[0].name: 'a..b' is not a dotted lower-case name")]
  [TestCase("schema: 1\nforms:\n  - { name: a.b-, meaning: m, consumedBy: ['#1'] }\n", "forms[0].name: 'a.b-' is not a dotted lower-case name")]
  [TestCase("schema: 1\nforms:\n  - { name: a.b--c, meaning: m, consumedBy: ['#1'] }\n", "forms[0].name: 'a.b--c' is not a dotted lower-case name")]
  [TestCase("schema: 1\nforms:\n  - { name: a.1b, meaning: m, consumedBy: ['#1'] }\n", "forms[0].name: 'a.1b' is not a dotted lower-case name")]
  [TestCase("schema: 1\nforms:\n  - { name: a.b_c, meaning: m, consumedBy: ['#1'] }\n", "forms[0].name: 'a.b_c' is not a dotted lower-case name")]
  [TestCase("schema: 1\nforms: []\n", "forms: a non-empty list is required")]
  [TestCase("schema: 1\nforms: a\n", "forms: a non-empty list is required")]
  [TestCase("schema: 2\nforms:\n  - { name: a.b, meaning: m, consumedBy: ['#1'] }\n", "schema: 1 is required")]
  [TestCase("schema: '1'\nforms:\n  - { name: a.b, meaning: m, consumedBy: ['#1'] }\n", "schema: 1 is required")]
  [TestCase("schema: 1\n", "one mapping with the keys schema and forms is required")]
  [TestCase("schema: 1\nform: []\n", "one mapping with the keys schema and forms is required")]
  [TestCase("schema: 1\nforms: []\nmore: 1\n", "one mapping with the keys schema and forms is required")]
  [TestCase("- a\n", "one mapping with the keys schema and forms is required")]
  [TestCase("? [a]\n: 1\n? [b]\n: 2\n", "one mapping with the keys schema and forms is required")]
  [TestCase("", "one mapping with the keys schema and forms is required")]
  [TestCase("a: [\n", "")]
  public void AMalformedRegistry_IsRefused(string yaml, string problem)
    => Assert.That(Assert.Throws<FormatException>(() => OptimizationForms.Parse(yaml))!.Message, Does.StartWith("forms.yaml: " + problem));

  [Test]
  public void AWellFormedRegistry_IsReadInOrder()
    => Assert.That(OptimizationForms.Parse("schema: 1\nforms:\n  - { name: b.a-1, meaning: m, consumedBy: ['#12', '#3'] }\n  - { name: a.b.c, meaning: n, consumedBy: ['#1'] }\n"),
      Is.EqualTo(new[] { new FormInfo("b.a-1", "m", "#12, #3"), new FormInfo("a.b.c", "n", "#1") }));

  [Test]
  public void Parse_RefusesNull() => Assert.Throws<ArgumentNullException>(() => OptimizationForms.Parse(null!));

  /// <summary>The measurement "registered forms that a sub-issue consumes": every form names at least one issue, and none is named twice.</summary>
  [Test]
  public void EveryRegisteredForm_NamesTheIssuesThatConsumeIt() {
    var consumers = new List<string>();
    foreach (var form in OptimizationForms.Registered)
      consumers.AddRange(form.ConsumedBy.Split(", "));
    Assert.That(consumers, Is.Unique.And.All.Match("^#[1-9][0-9]*$"));
  }

}
