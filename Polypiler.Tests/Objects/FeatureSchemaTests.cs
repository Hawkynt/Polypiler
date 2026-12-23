using System.Collections.Generic;
using System.IO;
using System.Linq;
using System.Text.Json;
using System.Text.Json.Nodes;
using Json.Schema;
using NUnit.Framework;
using Polypiler.Prototype.Testing;
using YamlDotNet.Core;
using YamlDotNet.RepresentationModel;

namespace Polypiler.Tests.Objects;

/// <summary>
/// <c>spec/schemas/features.schema.json</c> (#150) checked by JsonSchema.Net, which shares no code with
/// <c>FeatureRegistry</c>: the schema against the meta-schema, the shipped registry against it, and the
/// invalid fixtures whose rule a schema can state refused by it as by the loader.
/// </summary>
[TestFixture]
public sealed class FeatureSchemaTests {

  private static string SchemaPath => Path.Combine(PrototypeFixture.RepositoryRoot, "spec", "schemas", "features.schema.json");

  private static readonly JsonSchema _schema = JsonSchema.FromText(File.ReadAllText(SchemaPath));

  private static JsonElement ToJson(string path) {
    var stream = new YamlStream();
    stream.Load(new StringReader(File.ReadAllText(path)));
    return JsonSerializer.SerializeToElement(Convert(stream.Documents[0].RootNode));
  }

  private static JsonNode? Convert(YamlNode node) => node switch {
    YamlMappingNode mapping => new JsonObject(mapping.Children.Select(pair => new KeyValuePair<string, JsonNode?>(((YamlScalarNode)pair.Key).Value!, Convert(pair.Value)))),
    YamlSequenceNode sequence => new JsonArray([.. sequence.Children.Select(Convert)]),
    YamlScalarNode { Style: ScalarStyle.Plain, Value: "null" } => null,
    YamlScalarNode { Style: ScalarStyle.Plain, Value: "true" or "false" } truth => JsonValue.Create(truth.Value == "true"),
    YamlScalarNode { Style: ScalarStyle.Plain } plain when long.TryParse(plain.Value, out var number) => JsonValue.Create(number),
    YamlScalarNode scalar => JsonValue.Create(scalar.Value),
    _ => null
  };

  [Test]
  public void Schema_IsValidAgainstTheMetaSchema() {
    using var document = JsonDocument.Parse(File.ReadAllText(SchemaPath));
    Assert.That(MetaSchemas.Draft202012.Evaluate(document.RootElement).IsValid, Is.True);
  }

  [Test]
  public void TheShippedRegistry_ConformsToTheSchema()
    => Assert.That(_schema.Evaluate(ToJson(FeatureRegistryTests.Shipped)).IsValid, Is.True);

  [TestCase("name-not-kebab.yaml")]
  [TestCase("unknown-row.yaml")]
  [TestCase("planned-without-lowering.yaml")]
  [TestCase("planned-without-fallbacks.yaml")]
  public void AnInvalidFixture_IsRefusedByTheSchemaToo(string fixture)
    => Assert.That(_schema.Evaluate(ToJson(FeatureRegistryTests.Fixture(fixture))).IsValid, Is.False);

  [Test]
  public void ADuplicateName_IsLeftToTheLoader()
    => Assert.That(_schema.Evaluate(ToJson(FeatureRegistryTests.Fixture("duplicate-name.yaml"))).IsValid, Is.True,
      "a schema cannot state that names are unique across items; FeatureRegistry.Load does");

}
