using System;
using System.Collections.Generic;
using System.Collections.Immutable;
using System.IO;
using System.Linq;
using System.Text;
using System.Text.Json;
using Polypiler.Core;
using Polypiler.Core.Verification.Oracles;

namespace Polypiler.Catalog.Import;

/// <summary>Where an import reads and writes, and what it runs with.</summary>
/// <param name="TreeRoot">The root of the tree: the extractor scripts, <c>tooling/catalog/protocols.yaml</c> and <c>artifacts/</c> are below it.</param>
/// <param name="SpecRoot">The spec root the documents are written below, as <c>catalog/&lt;id path&gt;.yaml</c>.</param>
/// <param name="CatalogRoot">The catalogue directory the large vectors are written below, as <c>vectors/&lt;id&gt;.vectors.json</c>.</param>
/// <param name="Sources">Finds the descriptor's files and their licences.</param>
/// <param name="Licences">The licence policy.</param>
/// <param name="Runner">Runs the extractors' processes.</param>
public sealed record ImportOptions(string TreeRoot, string SpecRoot, string CatalogRoot, ISourceFiles Sources, ILicenceRules Licences, IExtractorRunner Runner) {

  /// <summary>Whether nothing is written and a file that would change is reported instead.</summary>
  public bool Check { get; init; }

  /// <summary>The extractors, by name.</summary>
  public ImmutableArray<IVectorExtractor> Extractors { get; init; } = [new CipherNodeExtractor(), new ReferenceRunExtractor(), new PublishedExtractor()];

  /// <summary>The registered protocols; read from the tree when <see langword="null"/>.</summary>
  public ProtocolRegistry? Protocols { get; init; }

}

/// <summary>One record of the import log: what became of one entry.</summary>
/// <param name="Id">The entry's ID.</param>
/// <param name="Status"><c>draft</c> or <c>normative</c> as written, or <c>refused</c>.</param>
/// <param name="Upstream">How many vectors of origin <c>upstream</c> were written.</param>
/// <param name="Published">How many of origin <c>published</c>.</param>
/// <param name="Independent">How many of origin <c>independent</c>.</param>
/// <param name="Agreement"><c>reproduced</c>, <c>differs</c> or <c>not-compared</c>.</param>
/// <param name="Detail">The values compared, or why the entry was refused.</param>
public sealed record ImportLogRecord(string Id, string Status, int Upstream, int Published, int Independent, string Agreement, string Detail);

/// <summary>What an import did.</summary>
/// <param name="Diagnostics">The errors, in descriptor order.</param>
/// <param name="Files">Every file the import writes, or would write under <c>--check</c>, relative to the tree root with <c>/</c> separators.</param>
/// <param name="Changed">The files whose bytes differ from what is on disk.</param>
/// <param name="Log">One record per entry.</param>
public sealed record ImportResult(ImmutableArray<Diagnostic> Diagnostics, ImmutableArray<string> Files, ImmutableArray<string> Changed, ImmutableArray<ImportLogRecord> Log) {

  /// <summary>The exit code: <see cref="ExitCode.LicenseBlocker"/> when a licence refused an entry, the code of the first error otherwise, <see cref="ExitCode.Success"/> without one.</summary>
  public ExitCode ExitCode => this.Diagnostics.Any(diagnostic => diagnostic.Code == CatalogDiagnostics.TakeNotPermitted.Code)
    ? ExitCode.LicenseBlocker
    : this.Diagnostics.Length > 0 ? ExitCode.EnvironmentError : ExitCode.Success;

}

/// <summary>
/// Imports a family descriptor into the catalogue (#600): for each entry, finds the file at its pin, bounds what is
/// taken by the file's licence, runs the extractors, checks that their values agree and that a normative entry has an
/// independent one, merges with a document of another family as the entry allows, and writes the document and its
/// large vectors. One failing entry does not stop the others; nothing is written for a failing entry.
/// </summary>
public sealed class FamilyImporter {

  /// <summary>The largest side of a vector, in bytes, that is written inline.</summary>
  public const int InlineLimit = 1024;

  /// <summary>The import log, relative to the tree root; <c>{0}</c> is the family.</summary>
  public const string LogPath = "artifacts/catalog/import/{0}.log.json";

  /// <summary>The family named for a document written by hand.</summary>
  public const string HandWritten = "hand-written";

  /// <summary>The obligation a strong-copyleft file brings into everything generated from its entry (#1116).</summary>
  public static readonly DocumentObligation GplLabel = new("output-licence", "GPL-3.0-or-later", "all");

  private static readonly JsonWriterOptions _json = new() { Indented = true, NewLine = "\n", Encoder = System.Text.Encodings.Web.JavaScriptEncoder.UnsafeRelaxedJsonEscaping };

  /// <summary>Imports a family.</summary>
  /// <param name="family">The descriptor.</param>
  /// <param name="options">Where and with what.</param>
  /// <returns>What it did.</returns>
  public ImportResult Import(FamilyDescriptor family, ImportOptions options) {
    ArgumentNullException.ThrowIfNull(family);
    ArgumentNullException.ThrowIfNull(options);
    var protocols = options.Protocols ?? ProtocolRegistry.Load(options.TreeRoot);
    var diagnostics = new List<Diagnostic>();
    var outputs = new List<(string Path, string Text)>();
    var log = new List<ImportLogRecord>();
    foreach (var entry in family.Entries) {
      var outcome = this.Entry(family, entry, options, protocols);
      diagnostics.AddRange(outcome.Problems);
      outputs.AddRange(outcome.Files);
      log.Add(outcome.Log);
    }

    if (!options.Check)
      outputs.Add((string.Format(System.Globalization.CultureInfo.InvariantCulture, LogPath, family.Family), Log(log)));

    var changed = new List<string>();
    foreach (var (path, text) in outputs) {
      var file = Path.Combine(options.TreeRoot, path.Replace('/', Path.DirectorySeparatorChar));
      if (File.Exists(file) && File.ReadAllText(file) == text)
        continue;
      changed.Add(path);
      if (options.Check)
        continue;
      Directory.CreateDirectory(Path.GetDirectoryName(file)!);
      File.WriteAllText(file, text);
    }

    return new([.. diagnostics], [.. outputs.Select(output => output.Path)], [.. changed], [.. log]);
  }

  private sealed record Outcome(ImmutableArray<Diagnostic> Problems, ImmutableArray<(string Path, string Text)> Files, ImportLogRecord Log);

  private static Outcome Refused(FamilyEntry entry, Diagnostic problem) => Refused(entry, [problem]);

  private static Outcome Refused(FamilyEntry entry, ImmutableArray<Diagnostic> problems)
    => new(problems, [], new(entry.Id.Value, "refused", 0, 0, 0, "not-compared", string.Join("; ", problems.Select(problem => $"{problem.Code}: {problem.Message}"))));

  private Outcome Entry(FamilyDescriptor family, FamilyEntry entry, ImportOptions options, ProtocolRegistry protocols) {
    var id = entry.Id.Value;
    var location = options.Sources.Locate(family.Repository, entry.Path);
    if (location.Problem is { } missing)
      return Refused(entry, missing);

    var licence = options.Sources.Licence(family.Repository, entry.Path);
    var expression = licence.Expression ?? "NOASSERTION";
    var standing = licence.Expression is null ? (LicenceStanding?)null : options.Licences.Standing(licence.Expression);
    if (standing is not LicenceStanding.Allowed and not LicenceStanding.ReferenceOnly)
      return Refused(entry, Diagnostic.Create(CatalogDiagnostics.TakeNotPermitted, null, id, entry.Path, standing is null ? "undetermined" : "denied", expression, "identity"));
    if (standing == LicenceStanding.ReferenceOnly && (family.Take & TakeParts.Source) != 0)
      return Refused(entry, Diagnostic.Create(CatalogDiagnostics.TakeNotPermitted, null, id, entry.Path, "reference-only", expression, "source"));
    if (standing == LicenceStanding.ReferenceOnly && entry.Merge == MergeMode.Source)
      return Refused(entry, Diagnostic.Create(CatalogDiagnostics.TakeNotPermitted, null, id, entry.Path, "reference-only", expression, "merge: source"));

    var vectors = new List<(ImportedVector Vector, int Block)>();
    var provenances = new Dictionary<int, VectorProvenance>();
    if ((family.Take & TakeParts.Vectors) != 0)
      for (var index = 0; index < entry.Vectors.Length; ++index) {
        var block = entry.Vectors[index];
        if (!protocols.IsRegistered(block.Protocol))
          return Refused(entry, Diagnostic.Create(CatalogDiagnostics.ImportFailed, null, id, $"vector is malformed: protocol '{block.Protocol}' is not registered in {ProtocolRegistry.FilePath}"));
        var extractor = options.Extractors.First(candidate => candidate.Name == block.Extractor);
        var result = extractor.Extract(new(entry, block, location.File!, options.TreeRoot, options.Runner));
        if (result.Failure is { } failure)
          return Refused(entry, Diagnostic.Create(CatalogDiagnostics.ImportFailed, null, id, failure));
        var empty = result.Vectors.Select((vector, at) => (vector, at)).FirstOrDefault(pair => pair.vector.Output.IsEmpty);
        if (empty.vector is not null)
          return Refused(entry, Diagnostic.Create(CatalogDiagnostics.ImportFailed, null, id, $"vector is malformed: vector {empty.at} of extractor '{block.Extractor}' has an empty output"));
        vectors.AddRange(result.Vectors.Select(vector => (vector, index)));
        provenances[index] = result.Provenance!;
      }

    var (kept, agreement, detail, disagreement, demoted) = Agree(family, entry, vectors);
    if (disagreement is not null)
      return Refused(entry, disagreement);

    var status = entry.Status == EntryStatus.Normative && !demoted ? "normative" : "draft";
    if (status == "normative" && !kept.Any(pair => pair.Vector.Origin is VectorOrigin.Published or VectorOrigin.Independent))
      return Refused(entry, Diagnostic.Create(CatalogDiagnostics.NoIndependentVector, null, id));

    var documentFile = Path.Combine(options.SpecRoot, CatalogDocument.PathOf(entry.Id).Replace('/', Path.DirectorySeparatorChar));
    var document = Document(family, entry, location, expression, standing == LicenceStanding.ReferenceOnly, options.Licences, status);
    var files = new List<(string, string)>();
    var (inline, sets) = Split(entry, kept, provenances, options, files);
    document = document with { Vectors = inline, VectorSets = sets };

    if (File.Exists(documentFile)) {
      CatalogDocument existing;
      try {
        existing = CatalogDocument.Parse(File.ReadAllText(documentFile));
      } catch (FormatException exception) {
        return Refused(entry, Diagnostic.Create(CatalogDiagnostics.AlreadyDefined, null, id, HandWritten, $"{Relative(options, documentFile)}, unreadable: {exception.Message}"));
      }

      if (existing.Family != family.Family) {
        var owner = existing.Family ?? HandWritten;
        if (entry.Merge == MergeMode.None)
          return Refused(entry, Diagnostic.Create(CatalogDiagnostics.AlreadyDefined, null, id, owner, existing.Descriptor ?? Relative(options, documentFile)));
        var contradiction = Contradiction(id, document, existing, owner);
        if (contradiction is not null)
          return Refused(entry, contradiction);
        document = entry.Merge == MergeMode.Alternate ? AsAlternate(existing, document) : AsSource(existing, document);
      }
    }

    files.Insert(0, (Relative(options, documentFile), document.Write()));
    var counts = document.Vectors.Select(vector => vector.Origin).Concat(document.VectorSets.Select(set => set.Origin)).ToList();
    return new([], [.. files], new(id, document.Status, counts.Count(origin => origin == "upstream"), counts.Count(origin => origin == "published"), counts.Count(origin => origin == "independent"), agreement, detail));
  }

  /// <summary>
  /// Holds the blocks to agreement: two values for the same export and input must be equal; a difference refuses the
  /// entry unless the upstream-side block says <c>onMismatch: demote</c>, which drops its value.
  /// </summary>
  private static (List<(ImportedVector Vector, int Block)> Kept, string Agreement, string Detail, Diagnostic? Disagreement, bool Demoted) Agree(FamilyDescriptor family, FamilyEntry entry, List<(ImportedVector Vector, int Block)> vectors) {
    var dropped = new HashSet<(ImportedVector, int)>();
    var details = new List<string>();
    var reproduced = 0;
    var demoted = false;
    foreach (var group in vectors.GroupBy(pair => (pair.Vector.Export, pair.Vector.InputHex))) {
      var blocks = group.Select(pair => pair.Block).Distinct().Count();
      if (blocks < 2)
        continue;
      var first = group.First();
      var different = group.Where(pair => pair.Vector.OutputHex != first.Vector.OutputHex).ToList();
      if (different.Count == 0) {
        ++reproduced;
        continue;
      }

      var other = different[0];
      var upstreamSide = new[] { first, other }.Where(pair => entry.Vectors[pair.Block].IsUpstream).ToList();
      var independentSide = new[] { first, other }.Except(upstreamSide).ToList();
      if (upstreamSide.Count != 1 || independentSide.Count != 1 || entry.Vectors[upstreamSide[0].Block].OnMismatch != MismatchPolicy.Demote)
        return ([], "differs", "", Diagnostic.Create(CatalogDiagnostics.VectorsDisagree, null, entry.Id.Value, group.Key.InputHex, other.Vector.OutputHex, first.Vector.OutputHex, family.Family), false);

      var upstream = upstreamSide[0];
      var kept = independentSide[0];
      foreach (var pair in group.Where(pair => pair.Block == upstream.Block && pair.Vector.OutputHex != kept.Vector.OutputHex))
        dropped.Add(pair);
      details.Add($"input {group.Key.InputHex}: {upstream.Vector.Origin.ToString().ToLowerInvariant()} {upstream.Vector.OutputHex}, {kept.Vector.Origin.ToString().ToLowerInvariant()} {kept.Vector.OutputHex}");
      demoted = true;
    }

    var remaining = vectors.Where(pair => !dropped.Contains(pair)).ToList();
    return demoted
      ? (remaining, "differs", string.Join("; ", details), null, true)
      : reproduced > 0
        ? (remaining, "reproduced", $"{reproduced} {(reproduced == 1 ? "input" : "inputs")} reproduced", null, false)
        : (remaining, "not-compared", "", null, false);
  }

  private static CatalogDocument Document(FamilyDescriptor family, FamilyEntry entry, SourceLocation location, string licence, bool referenceOnly, ILicenceRules rules, string status) {
    var obligations = entry.Obligations.ToList();
    var artifacts = new List<DocumentArtifact>();
    var redistribution = "blocked";
    if (!referenceOnly) {
      redistribution = "notice-required";
      artifacts.Add(new("notice", location.Notice ?? entry.Path));
      if ((family.Take & TakeParts.Source) != 0)
        artifacts.Add(new("source", entry.Path));
      if (rules.RequiresGpl(licence) && !obligations.Contains(GplLabel))
        obligations.Add(GplLabel);
    }

    return new() {
      Family = family.Family,
      Descriptor = family.File,
      Title = entry.Title,
      Status = status,
      Owner = family.Repository[..family.Repository.IndexOf('/')],
      Issue = family.Issue,
      Algorithm = entry.Id.Value,
      Aliases = entry.Aliases,
      Tags = entry.Tags,
      Summary = entry.Summary,
      Source = new(family.Repository, location.Commit!, entry.Path, entry.Language, entry.Profile, licence),
      Exports = entry.Exports,
      Variants = entry.Variants,
      Requires = entry.Requires,
      Determinism = entry.Determinism,
      Exactness = entry.Exactness,
      Licence = licence,
      Redistribution = redistribution,
      Obligations = [.. obligations],
      Artifacts = [.. artifacts]
    };
  }

  /// <summary>Writes the vectors whose sides fit inline into the document and the others into one vector file per block.</summary>
  private static (ImmutableArray<DocumentVector> Inline, ImmutableArray<DocumentVectorSet> Sets) Split(FamilyEntry entry, List<(ImportedVector Vector, int Block)> vectors, Dictionary<int, VectorProvenance> provenances, ImportOptions options, List<(string, string)> files) {
    var inline = vectors.Where(pair => Fits(pair.Vector)).Select(pair => new DocumentVector(pair.Vector.Export, pair.Vector.InputHex, pair.Vector.OutputHex, Origin(pair.Vector.Origin), pair.Vector.Reference)).ToImmutableArray();
    var sets = ImmutableArray.CreateBuilder<DocumentVectorSet>();
    foreach (var block in vectors.Where(pair => !Fits(pair.Vector)).GroupBy(pair => pair.Block)) {
      var name = sets.Count == 0 ? $"vectors/{entry.Id.Value}.vectors.json" : $"vectors/{entry.Id.Value}.{block.Key + 1}.vectors.json";
      var first = block.First().Vector;
      files.Add((Relative(options, Path.Combine(options.CatalogRoot, name.Replace('/', Path.DirectorySeparatorChar))), VectorFileText(entry, provenances[block.Key], block.Select(pair => pair.Vector))));
      sets.Add(new(first.Export, name, Origin(first.Origin), first.Reference));
    }

    return (inline, sets.ToImmutable());
  }

  private static bool Fits(ImportedVector vector) => vector.Input.Length <= InlineLimit && vector.Output.Length <= InlineLimit;

  private static string Origin(VectorOrigin origin) => origin.ToString().ToLowerInvariant();

  private static string VectorFileText(FamilyEntry entry, VectorProvenance provenance, IEnumerable<ImportedVector> vectors) {
    using var stream = new MemoryStream();
    using (var writer = new Utf8JsonWriter(stream, _json)) {
      writer.WriteStartObject();
      writer.WriteNumber("schema", 1);
      writer.WriteString("fixture", "catalog." + entry.Id.Value);
      writer.WriteStartObject("provenance");
      writer.WriteString("kind", provenance.Kind);
      writer.WriteString("source", provenance.Source);
      writer.WriteString("detail", provenance.Detail);
      writer.WriteString("generatedBy", provenance.GeneratedBy);
      writer.WriteEndObject();
      writer.WriteStartArray("vectors");
      var index = 0;
      foreach (var vector in vectors) {
        writer.WriteStartObject();
        writer.WriteString("name", $"{Origin(vector.Origin)}-{index++}");
        writer.WriteStartObject("input");
        writer.WriteString("hex", vector.InputHex);
        writer.WriteEndObject();
        writer.WriteStartObject("expected");
        writer.WriteString("hex", vector.OutputHex);
        writer.WriteEndObject();
        writer.WriteEndObject();
      }

      writer.WriteEndArray();
      writer.WriteEndObject();
    }

    return Encoding.UTF8.GetString(stream.ToArray()) + "\n";
  }

  /// <summary>The first inline vector of the new document whose export and input the existing one gives another value for.</summary>
  private static Diagnostic? Contradiction(string id, CatalogDocument document, CatalogDocument existing, string owner) {
    foreach (var vector in document.Vectors) {
      var other = existing.Vectors.FirstOrDefault(old => old.Export == vector.Export && old.Input == vector.Input && old.Output != vector.Output);
      if (other is not null)
        return Diagnostic.Create(CatalogDiagnostics.VectorsDisagree, null, id, vector.Input, vector.Output, other.Output, owner);
    }

    return null;
  }

  private static ImmutableArray<T> Union<T>(ImmutableArray<T> first, ImmutableArray<T> second) => [.. first, .. second.Where(item => !first.Contains(item))];

  /// <summary>The existing document with this file among its alternates (replacing an earlier record of the same file) and this entry's vectors appended.</summary>
  private static CatalogDocument AsAlternate(CatalogDocument existing, CatalogDocument document) {
    var alternate = document.Source with { Licence = document.Licence };
    var alternates = existing.Alternates.Where(old => old.Repository != alternate.Repository || old.Path != alternate.Path).Append(alternate);
    return existing with { Alternates = [.. alternates], Vectors = Union(existing.Vectors, document.Vectors), VectorSets = Union(existing.VectorSets, document.VectorSets) };
  }

  /// <summary>This entry's document with the existing source moved to the alternates and the existing vectors kept.</summary>
  private static CatalogDocument AsSource(CatalogDocument existing, CatalogDocument document) {
    var previous = existing.Source with { Licence = existing.Licence };
    var alternates = existing.Alternates.Where(old => old.Repository != document.Source.Repository || old.Path != document.Source.Path).Append(previous);
    return document with { Alternates = [.. alternates], Vectors = Union(document.Vectors, existing.Vectors), VectorSets = Union(document.VectorSets, existing.VectorSets) };
  }

  private static string Relative(ImportOptions options, string file) => Path.GetRelativePath(options.TreeRoot, file).Replace('\\', '/');

  private static string Log(List<ImportLogRecord> records) {
    using var stream = new MemoryStream();
    using (var writer = new Utf8JsonWriter(stream, _json)) {
      writer.WriteStartArray();
      foreach (var record in records) {
        writer.WriteStartObject();
        writer.WriteString("id", record.Id);
        writer.WriteString("status", record.Status);
        writer.WriteStartObject("vectors");
        writer.WriteNumber("upstream", record.Upstream);
        writer.WriteNumber("published", record.Published);
        writer.WriteNumber("independent", record.Independent);
        writer.WriteEndObject();
        writer.WriteString("agreement", record.Agreement);
        writer.WriteString("detail", record.Detail);
        writer.WriteEndObject();
      }

      writer.WriteEndArray();
    }

    return Encoding.UTF8.GetString(stream.ToArray()) + "\n";
  }

}
