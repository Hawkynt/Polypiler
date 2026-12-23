using System;
using System.Collections.Generic;
using System.IO;
using System.Linq;
using System.Text;
using System.Text.Encodings.Web;
using System.Text.Json;
using Polypiler.Core.Verification.Gates;

namespace Polypiler.Catalog;

/// <summary>
/// The canonical form of <c>index.json</c> (#602): the entries sorted ordinally by ID, every property in the order
/// <see cref="CatalogLoader"/> lists it, two-space indent, LF line ends, one trailing newline, UTF-8 without a byte
/// order mark, vector bytes as upper-case hex. Nothing of the machine, the time or the path enters it, so the same
/// entries always give the same bytes.
/// </summary>
public static class IndexWriter {

  /// <summary>The schema version the index is written in.</summary>
  public const int SchemaVersion = 1;

  private static readonly JsonWriterOptions _options = new() {
    Indented = true,
    IndentSize = 2,
    NewLine = "\n",
    Encoder = JavaScriptEncoder.UnsafeRelaxedJsonEscaping
  };

  /// <summary>Writes entries as the text of <c>index.json</c>.</summary>
  /// <param name="entries">The entries, in any order.</param>
  /// <returns>The text, ending in one line break.</returns>
  /// <exception cref="ArgumentNullException"><paramref name="entries"/> is null.</exception>
  public static string Serialize(IEnumerable<CatalogEntry> entries) {
    ArgumentNullException.ThrowIfNull(entries);
    using var stream = new MemoryStream();
    using (var writer = new Utf8JsonWriter(stream, _options)) {
      writer.WriteStartObject();
      writer.WriteNumber("schemaVersion", SchemaVersion);
      writer.WriteStartArray("entries");
      foreach (var entry in entries.OrderBy(entry => entry.Id))
        Entry(writer, entry);
      writer.WriteEndArray();
      writer.WriteEndObject();
    }

    return Encoding.UTF8.GetString(stream.ToArray()) + "\n";
  }

  private static void Entry(Utf8JsonWriter writer, CatalogEntry entry) {
    writer.WriteStartObject();
    writer.WriteString("id", entry.Id.Value);
    writer.WriteString("title", entry.Title);
    writer.WriteString("summary", entry.Summary);
    Strings(writer, "aliases", entry.Aliases);
    Strings(writer, "tags", entry.Tags);
    writer.WritePropertyName("source");
    Source(writer, entry.Source);
    writer.WriteStartArray("alternates");
    foreach (var alternate in entry.Alternates)
      Source(writer, alternate);
    writer.WriteEndArray();
    writer.WriteStartArray("exports");
    foreach (var export in entry.Exports) {
      writer.WriteStartObject();
      writer.WriteString("name", export.Name);
      writer.WriteString("signature", export.Signature);
      writer.WriteEndObject();
    }

    writer.WriteEndArray();
    writer.WriteStartArray("variants");
    foreach (var variant in entry.Variants) {
      writer.WriteStartObject();
      writer.WriteString("name", variant.Name);
      writer.WriteStartObject("parameters");
      foreach (var (name, value) in variant.Parameters)
        writer.WriteString(name, value);
      writer.WriteEndObject();
      writer.WriteEndObject();
    }

    writer.WriteEndArray();
    writer.WriteStartArray("vectors");
    foreach (var vector in entry.Vectors) {
      writer.WriteStartObject();
      writer.WriteString("export", vector.Export);
      writer.WriteString("input", Convert.ToHexString(vector.Input.Span));
      writer.WriteString("output", Convert.ToHexString(vector.Output.Span));
      writer.WriteString("origin", Kebab(vector.Origin));
      writer.WriteString("reference", vector.Reference);
      writer.WriteEndObject();
    }

    writer.WriteEndArray();
    writer.WriteStartArray("vectorSets");
    foreach (var set in entry.VectorSets) {
      writer.WriteStartObject();
      writer.WriteString("export", set.Export);
      writer.WriteString("file", set.File);
      writer.WriteString("origin", Kebab(set.Origin));
      writer.WriteString("reference", set.Reference);
      writer.WriteEndObject();
    }

    writer.WriteEndArray();
    writer.WriteString("determinism", entry.Determinism.ToString().ToLowerInvariant());
    writer.WriteString("exactness", entry.Exactness.ToString().ToLowerInvariant());
    writer.WriteString("licence", entry.Licence);
    writer.WriteString("redistribution", entry.Redistribution == Redistribution.NoticeRequired ? "notice-required" : entry.Redistribution.ToString().ToLowerInvariant());
    writer.WriteStartArray("obligations");
    foreach (var obligation in entry.Obligations) {
      writer.WriteStartObject();
      writer.WriteString("kind", Kebab(obligation.Kind));
      writer.WriteString("text", obligation.Text);
      writer.WriteString("appliesTo", obligation.AppliesTo);
      writer.WriteEndObject();
    }

    writer.WriteEndArray();
    writer.WriteStartArray("targets");
    foreach (var target in entry.Targets) {
      writer.WriteStartObject();
      writer.WriteString("language", target.Language);
      writer.WriteString("profile", target.Profile);
      writer.WriteString("state", GateStates.Name(target.State));
      writer.WriteEndObject();
    }

    writer.WriteEndArray();
    writer.WriteEndObject();
  }

  private static void Strings(Utf8JsonWriter writer, string name, IEnumerable<string> values) {
    writer.WriteStartArray(name);
    foreach (var value in values)
      writer.WriteStringValue(value);
    writer.WriteEndArray();
  }

  private static void Source(Utf8JsonWriter writer, SourceArtifact source) {
    writer.WriteStartObject();
    writer.WriteString("repository", source.Repository);
    writer.WriteString("commit", source.Commit);
    writer.WriteString("path", source.Path);
    writer.WriteString("language", source.Language);
    if (source.Profile is null)
      writer.WriteNull("profile");
    else
      writer.WriteString("profile", source.Profile);
    writer.WriteEndObject();
  }

  private static string Kebab(VectorOrigin origin) => origin.ToString().ToLowerInvariant();

  private static string Kebab(ObligationKind kind) => kind switch {
    ObligationKind.SourceOffer => "source-offer",
    ObligationKind.NoRedistribution => "no-redistribution",
    ObligationKind.ResearchOnly => "research-only",
    _ => kind.ToString().ToLowerInvariant()
  };

}
