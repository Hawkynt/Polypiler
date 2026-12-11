using System;
using System.Collections.Generic;
using System.IO;
using System.Linq;
using System.Text.Json;
using System.Text.Json.Nodes;
using Json.Schema;
using NUnit.Framework;
using Polypiler.Core.Optimize.Cost;
using Polypiler.Prototype.Testing;
using YamlDotNet.Core;
using YamlDotNet.RepresentationModel;

namespace Polypiler.Tests.Optimize.Cost;

/// <summary>
/// <c>spec/schemas/cost-profile.schema.json</c> checked by JsonSchema.Net, which shares no code with the
/// loader: the schema against the meta-schema, both test profiles against it (the schema-conformance
/// measurement of #155), and the malformed fixtures refused by schema and loader alike.
/// </summary>
[TestFixture]
public sealed class CostProfileSchemaTests {

  private static readonly JsonSchema _schema = JsonSchema.FromText(File.ReadAllText(Path.Combine(PrototypeFixture.RepositoryRoot, "spec", "schemas", "cost-profile.schema.json")));

  private static JsonElement ToJson(string yaml) {
    var stream = new YamlStream();
    stream.Load(new StringReader(yaml));
    return JsonSerializer.SerializeToElement(Convert(stream.Documents[0].RootNode));
  }

  private static JsonNode? Convert(YamlNode node) => node switch {
    YamlMappingNode mapping => new JsonObject(mapping.Children.Select(pair => new KeyValuePair<string, JsonNode?>(((YamlScalarNode)pair.Key).Value!, Convert(pair.Value)))),
    YamlSequenceNode sequence => new JsonArray([.. sequence.Children.Select(Convert)]),
    YamlScalarNode { Style: ScalarStyle.Plain } plain when long.TryParse(plain.Value, out var number) => JsonValue.Create(number),
    YamlScalarNode scalar => JsonValue.Create(scalar.Value),
    _ => null
  };

  [Test]
  public void Schema_IsValidAgainstTheMetaSchema() {
    using var document = JsonDocument.Parse(File.ReadAllText(Path.Combine(PrototypeFixture.RepositoryRoot, "spec", "schemas", "cost-profile.schema.json")));
    Assert.That(MetaSchemas.Draft202012.Evaluate(document.RootElement).IsValid, Is.True);
  }

  [TestCase("wide", true)]
  [TestCase("narrow", true)]
  [TestCase("invalid-negative", false)]
  [TestCase("invalid-missing-default", false)]
  [TestCase("forms-valid", true)]
  [TestCase("forms-unknown", false)]
  [TestCase("forms-duplicate", false)]
  [TestCase("forms-wrong-type", false)]
  public void Fixture_ConformsToTheSchemaExactlyWhenTheLoaderAcceptsIt(string name, bool valid)
    => Assert.That(_schema.Evaluate(ToJson(File.ReadAllText(CostFixtures.PathOf(name)))).IsValid, Is.EqualTo(valid));

  // #2201: the shipped profiles, and a source the loader takes or refuses.
  [TestCaseSource(typeof(ShippedCostProfilesTests), nameof(ShippedCostProfilesTests.Targets))]
  public void ShippedProfile_ConformsToTheSchema(string target)
    => Assert.That(_schema.Evaluate(ToJson(File.ReadAllText(TargetCostProfile.PathOf(Path.Combine(PrototypeFixture.RepositoryRoot, "spec"), target)))).IsValid, Is.True);

  [TestCase("source: { kind: fixture, issue: \"#1\" }\n", true)]
  [TestCase("source: { kind: measured, report: r.json, run: u, machine: m, runtime: r }\n", true)]
  [TestCase("", false)]
  [TestCase("source: { kind: measured, run: u, machine: m, runtime: r }\n", false)]
  [TestCase("source: { kind: fixture }\n", false)]
  [TestCase("source: { kind: fixture, issue: \"#1\", report: r.json }\n", false)]
  [TestCase("source: { kind: estimated, issue: \"#1\" }\n", false)]
  public void Source_ConformsToTheSchemaExactlyWhenTheLoaderAcceptsIt(string source, bool valid) {
    var yaml = "profile: x\nunknownTripCount: 16\ndefault: { latency: 2, size: 2 }\nloop: { overhead: 2 }\n" + source;
    Assert.That(_schema.Evaluate(ToJson(yaml)).IsValid, Is.EqualTo(valid));
    if (valid)
      Assert.That(() => TargetCostProfile.Parse(yaml, "p.yaml"), Throws.Nothing);
    else
      Assert.That(() => TargetCostProfile.Parse(yaml, "p.yaml"), Throws.TypeOf<CostProfileException>());
  }

  [Test]
  public void UnknownOperationName_IsLeftToTheLoader() {
    Assert.That(_schema.Evaluate(ToJson(File.ReadAllText(CostFixtures.PathOf("invalid-unknown-operation")))).IsValid, Is.True,
      "the schema checks the shape Op.type; only the loader knows the IR's operations");
    Assert.That(_schema.Evaluate(ToJson(CostFixtures.Minimal + "operations:\n  rotate:\n    native: { latency: 1, size: 1 }\n")).IsValid, Is.False);
  }

  private static readonly string _formsSchemaPath = Path.Combine(PrototypeFixture.RepositoryRoot, "spec", "schemas", "optimization-forms.schema.json");

  private static readonly JsonSchema _formsSchema = JsonSchema.FromText(File.ReadAllText(_formsSchemaPath));

  [Test]
  public void TheFormsOfTheSchema_AreTheRegisteredOnes() {
    using var document = JsonDocument.Parse(File.ReadAllText(Path.Combine(PrototypeFixture.RepositoryRoot, "spec", "schemas", "cost-profile.schema.json")));
    var names = document.RootElement.GetProperty("properties").GetProperty("forms").GetProperty("items").GetProperty("enum").EnumerateArray().Select(name => name.GetString());
    Assert.That(names, Is.EqualTo(OptimizationForms.Registered.Select(form => form.Name)));
  }

  [Test]
  public void TheRegistrySchema_IsValidAgainstTheMetaSchema_AndTheRegistryConformsToIt() {
    using var document = JsonDocument.Parse(File.ReadAllText(_formsSchemaPath));
    Assert.That(MetaSchemas.Draft202012.Evaluate(document.RootElement).IsValid, Is.True);
    Assert.That(_formsSchema.Evaluate(ToJson(File.ReadAllText(Path.Combine(PrototypeFixture.RepositoryRoot, "spec", "optimize", "forms.yaml")))).IsValid, Is.True);
  }

  // Row 11 of #1205: a registry the schema refuses, the loader refuses too.
  [TestCase("schema: 1\nforms:\n  - { name: a.b, meaning: m, consumedBy: [] }\n")]
  [TestCase("schema: 1\nforms:\n  - { name: a.b, meaning: m }\n")]
  [TestCase("schema: 1\nforms:\n  - { name: ab, meaning: m, consumedBy: ['#1'] }\n")]
  [TestCase("schema: 1\nforms:\n  - { name: a.b-, meaning: m, consumedBy: ['#1'] }\n")]
  [TestCase("schema: 1\nforms:\n  - { name: a.b, meaning: m, consumedBy: ['1207'] }\n")]
  [TestCase("schema: 2\nforms:\n  - { name: a.b, meaning: m, consumedBy: ['#1'] }\n")]
  [TestCase("schema: 1\nforms: []\n")]
  public void AMalformedRegistry_IsRefusedBySchemaAndLoaderAlike(string yaml) {
    Assert.That(_formsSchema.Evaluate(ToJson(yaml)).IsValid, Is.False);
    Assert.Throws<FormatException>(() => OptimizationForms.Parse(yaml));
  }

}
