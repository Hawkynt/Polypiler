using System;
using System.Collections.Generic;
using System.IO;
using System.Linq;
using System.Text.Json;
using System.Text.Json.Nodes;
using Json.Schema;

namespace Polypiler.Tooling.Report;

/// <summary>
/// The description a CI leg uploads beside its gate records (#637): <c>run.json</c> of
/// <c>spec/schemas/run-description.schema.json</c>, written by the workflow step "describe run" — which
/// leg ran, at which commit, in which workflow run, on which operating system, when it finished and
/// which toolchain versions the toolchain probe reported.
/// </summary>
/// <param name="Leg">The leg, <c>&lt;os&gt;-&lt;arch&gt;</c>, for example <c>linux-x64</c>.</param>
/// <param name="Commit">The commit the leg ran: 40 lower-case hexadecimal digits.</param>
/// <param name="RunId">The workflow run's ID.</param>
/// <param name="RunUrl">The workflow run's page.</param>
/// <param name="Os">The operating system the runner reports.</param>
/// <param name="FinishedAt">When the leg finished, as the runner's clock wrote it (ISO 8601, UTC).</param>
/// <param name="Toolchains">The version the toolchain probe reported per key of <c>tooling/toolchains.lock</c>, sorted by key.</param>
public sealed record RunDescription(string Leg, string Commit, string RunId, string RunUrl, string Os, string FinishedAt, IReadOnlyList<KeyValuePair<string, string>> Toolchains) {

  /// <summary>The version the file carries.</summary>
  public const int SchemaVersion = 1;

  /// <summary>The name of the file in a leg's folder.</summary>
  public const string FileName = "run.json";

  private const string Resource = "run-description.schema.json";

  private static readonly JsonDocumentOptions _strict = new() { AllowTrailingCommas = false, CommentHandling = JsonCommentHandling.Disallow, AllowDuplicateProperties = false };

  private static readonly EvaluationOptions _evaluation = new() { OutputFormat = OutputFormat.List };

  private static readonly Lazy<JsonSchema> _schema = new(() => {
    using var reader = new StreamReader(typeof(RunDescription).Assembly.GetManifestResourceStream(Resource)!);
    return JsonSchema.FromText(reader.ReadToEnd(), new BuildOptions { SchemaRegistry = new SchemaRegistry() });
  });

  /// <summary>Reads a description: JSON, then the schema.</summary>
  /// <param name="text">The file's text.</param>
  /// <param name="errors">What is wrong, each as <c>&lt;JSON pointer&gt;: &lt;reason&gt;</c> or <c>not JSON: &lt;reason&gt;</c>; empty when the result is not <see langword="null"/>.</param>
  /// <returns>The description, or <see langword="null"/>.</returns>
  public static RunDescription? Parse(string text, out IReadOnlyList<string> errors) {
    ArgumentNullException.ThrowIfNull(text);
    try {
      using var document = JsonDocument.Parse(text, _strict);
      var results = _schema.Value.Evaluate(document.RootElement, _evaluation);
      if (!results.IsValid) {
        errors = [.. results.Details!
          .Where(node => !node.IsValid && node.Errors is not null)
          .SelectMany(node => node.Errors!.Select(error => $"{Pointer(node.InstanceLocation.ToString())}: {error.Value}"))
          .Distinct()];
        return null;
      }
    } catch (JsonException exception) {
      errors = [$"not JSON: {exception.Message}"];
      return null;
    }

    errors = [];
    var root = JsonNode.Parse(text)!.AsObject();
    return new(Text(root["leg"]), Text(root["commit"]), Text(root["runId"]), Text(root["runUrl"]), Text(root["os"]), Text(root["finishedAt"]),
      [.. root["toolchains"]!.AsObject().Select(entry => KeyValuePair.Create(entry.Key, Text(entry.Value))).OrderBy(entry => entry.Key, StringComparer.Ordinal)]);
  }

  private static string Text(JsonNode? node) => node!.GetValue<string>();

  private static string Pointer(string location) => location.Length == 0 ? "/" : location;

}
