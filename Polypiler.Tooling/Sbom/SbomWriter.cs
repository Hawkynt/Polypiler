using System;
using System.Collections.Generic;
using System.IO;
using System.Linq;
using System.Text.Json.Nodes;
using Polypiler.Core;
using Polypiler.Core.Verification.Manifests;
using Polypiler.Tooling.Licensing;

namespace Polypiler.Tooling.Sbom;

/// <summary>The diagnostics of SBOM generation, as <c>spec/diagnostics.yaml</c> registers them.</summary>
public static class SbomDiagnostics {

  /// <summary><c>PLY0037</c>: a component without a licence. Argument: the component's name.</summary>
  [Diagnostic]
  public static readonly DiagnosticDescriptor Unlicensed = new("PLY0037", DiagnosticSeverity.Error, ExitCode.LicenseBlocker, "SBOM component '{0}' lacks a licence", "licences.sbom");

  /// <summary><c>PLY0005</c>: the output directory cannot be written. Argument: what failed.</summary>
  [Diagnostic]
  public static readonly DiagnosticDescriptor NotWritable = new("PLY0005", DiagnosticSeverity.Error, ExitCode.EnvironmentError, "{0}", "io.write");

  /// <summary><c>PLY0011</c>: two options that exclude each other. Arguments: the options.</summary>
  [Diagnostic]
  public static readonly DiagnosticDescriptor Exclusive = new("PLY0011", DiagnosticSeverity.Error, ExitCode.UsageError, "options '{0}' and '{1}' cannot be combined", "adr-0004.grammar");

}

/// <summary>
/// Writes the three files a generated package carries about what it is made of (#46): the CycloneDX 1.6
/// bill of materials <see cref="SbomFile"/>, the human-readable <see cref="NoticesFile"/> with every
/// licence text, and <see cref="ProvenanceFile"/>. All three come from one <see cref="ComponentInventory"/>,
/// are written all or not at all, and depend on nothing but the inventory, the policy and the licence
/// texts: no time, no host, no random number.
/// </summary>
/// <remarks>
/// The gate comes first. A shipped component needs a licence that parses and that the policy allows in a
/// distribution (<c>PLY0037</c>, <c>PLY0024</c>); a referenced one only a licence that parses, or
/// <c>NOASSERTION</c>. The package's licence is not taken on trust: it is the effective licence of the
/// shipped components (<see cref="EffectiveLicence"/>), and a subject that states a weaker one fails
/// (<c>PLY0024</c>). A package without components keeps the licence it states.
/// </remarks>
public sealed class SbomWriter {

  /// <summary>The bill of materials.</summary>
  public const string SbomFile = "sbom.cdx.json";

  /// <summary>The notices, with an underscore as the repository's notice files have it.</summary>
  public const string NoticesFile = "THIRD_PARTY_NOTICES.md";

  /// <summary>The provenance table.</summary>
  public const string ProvenanceFile = "PROVENANCE.md";

  private readonly LicencePolicy _policy;
  private readonly IReadOnlyDictionary<string, string> _texts;

  /// <summary>Creates a writer.</summary>
  /// <param name="policy">The policy the gate applies.</param>
  /// <param name="texts">The full text of each licence, by SPDX identifier.</param>
  public SbomWriter(LicencePolicy policy, IReadOnlyDictionary<string, string> texts) {
    ArgumentNullException.ThrowIfNull(policy);
    ArgumentNullException.ThrowIfNull(texts);
    this._policy = policy;
    this._texts = texts;
  }

  /// <summary>Writes a file; the writer's own by default, a test injects one that fails.</summary>
  public Action<string, string> WriteFile { get; init; } = File.WriteAllText;

  /// <summary>
  /// The reference texts of a folder such as <c>tooling/licensing/texts</c>, by the file name without
  /// <c>.txt</c>: the copy a project ships (<c>gnu.org/</c>) before the SPDX list's (<c>spdx/</c>).
  /// </summary>
  /// <param name="folder">The folder.</param>
  /// <returns>The texts; none for a folder that does not exist.</returns>
  public static IReadOnlyDictionary<string, string> Texts(string folder) {
    ArgumentNullException.ThrowIfNull(folder);
    var texts = new Dictionary<string, string>(StringComparer.Ordinal);
    if (!Directory.Exists(folder))
      return texts;

    foreach (var file in Directory.EnumerateFiles(folder, "*.txt", SearchOption.AllDirectories).OrderBy(file => Path.GetFileName(Path.GetDirectoryName(file)) == "gnu.org" ? 0 : 1).ThenBy(file => file, StringComparer.Ordinal))
      texts.TryAdd(Path.GetFileNameWithoutExtension(file), File.ReadAllText(file).ReplaceLineEndings("\n"));
    return texts;
  }

  /// <summary>Checks an inventory and writes its three files into a directory.</summary>
  /// <param name="inventory">The inventory.</param>
  /// <param name="directory">The directory; created when missing.</param>
  /// <returns>The diagnostics; empty when the three files were written, otherwise none was.</returns>
  public IReadOnlyList<Diagnostic> Write(ComponentInventory inventory, string directory) {
    ArgumentNullException.ThrowIfNull(inventory);
    ArgumentNullException.ThrowIfNull(directory);
    var bag = new DiagnosticBag();
    if (this.Render(inventory, bag) is not { } files)
      return bag.Items;

    var written = new List<string>();
    try {
      if (File.Exists(directory))
        throw new IOException("it is a file");

      Directory.CreateDirectory(directory);
      foreach (var (name, text) in files) {
        var path = Path.Combine(directory, name);
        written.Add(path);
        this.WriteFile(path, text);
      }
    } catch (Exception exception) when (exception is IOException or UnauthorizedAccessException) {
      foreach (var path in written)
        File.Delete(path);
      return [Diagnostic.Create(SbomDiagnostics.NotWritable, null, $"output path '{directory}' cannot be created: {exception.Message}")];
    }

    return [];
  }

  /// <summary>The three files of an inventory that passes the gate, by name; <see langword="null"/> after reporting why it does not.</summary>
  /// <param name="inventory">The inventory.</param>
  /// <param name="sink">Receives the gate's diagnostics.</param>
  /// <returns>The files.</returns>
  public IReadOnlyList<(string Name, string Text)>? Render(ComponentInventory inventory, IDiagnosticSink sink) {
    ArgumentNullException.ThrowIfNull(inventory);
    ArgumentNullException.ThrowIfNull(sink);
    var expressions = new Dictionary<Component, SpdxExpression?>();
    var failed = false;
    foreach (var component in inventory.Components) {
      var expression = this.Gate(component, sink);
      failed |= expression is null && !(component is { Redistributed: false, Licence: Component.NoAssertion });
      expressions[component] = expression;
    }

    var shipped = inventory.Components.Where(component => component.Redistributed).ToList();
    if (failed)
      return null;

    var licence = inventory.Subject.Licence;
    if (shipped.Count == 0 && this.Gate(inventory.Subject, sink) is null)
      return null;

    if (shipped.Count > 0) {
      var effective = EffectiveLicence.Compute(shipped.Select(component => new LicensedSource(Origin(component), component.Licence)), this._policy, sink)!;
      if (EffectiveLicence.Understates(inventory.Subject.Licence, effective.Licence, this._policy)) {
        sink.Report(LicenceDiagnostics.Refused($"'{inventory.Subject.Name}': output licence '{inventory.Subject.Licence}' understates the effective licence '{effective.Licence}' (because of {string.Join(", ", effective.Because)})"));
        return null;
      }

      licence = effective.Licence;
    }

    var sorted = inventory.Components.OrderBy(component => component.BomRef, StringComparer.Ordinal).ToList();
    return [
      (SbomFile, Bom(inventory.Subject, licence, sorted, expressions)),
      (NoticesFile, Notices(licence, sorted, this._texts)),
      (ProvenanceFile, Provenance(licence, sorted))
    ];
  }

  /// <summary>The parsed licence of a component that passes the gate; <see langword="null"/> after reporting one that does not, and for <c>NOASSERTION</c>.</summary>
  private SpdxExpression? Gate(Component component, IDiagnosticSink sink) {
    if (component is { Redistributed: false, Licence: Component.NoAssertion })
      return null;

    SpdxExpression expression;
    try {
      expression = SpdxExpression.Parse(component.Licence);
    } catch (FormatException) {
      sink.Report(Diagnostic.Create(SbomDiagnostics.Unlicensed, null, component.Name));
      return null;
    }

    if (expression is SpdxLicence { Id: Component.NoAssertion }) {
      sink.Report(Diagnostic.Create(SbomDiagnostics.Unlicensed, null, component.Name));
      return null;
    }

    if (component.Redistributed && this._policy.Evaluate(expression, LicenceMode.Distribution) != LicenceStatus.Allowed) {
      sink.Report(LicenceDiagnostics.Refused($"SBOM component '{component.Name}': licence '{component.Licence}' is denied for distribution"));
      return null;
    }

    return expression;
  }

  private static string Origin(Component component)
    => component.Origin is { } origin ? $"{origin.Repository}@{origin.Commit}:{origin.Path}" : component.Name;

  /// <summary>The CycloneDX 1.6 JSON of the bill.</summary>
  private static string Bom(Component subject, string licence, IReadOnlyList<Component> components, IReadOnlyDictionary<Component, SpdxExpression?> expressions) {
    var listing = string.Join("\n", components.Select(component => string.Join("\t", component.BomRef, component.Kind, component.Licence, component.Origin is { } origin ? Origin(component) : "", component.Sha256 ?? "", component.Redistributed)));
    var bom = new JsonObject {
      ["bomFormat"] = "CycloneDX",
      ["specVersion"] = "1.6",
      ["serialNumber"] = "urn:uuid:" + PackageUrl.NameBased(PackageUrl.SerialNamespace, $"{subject.BomRef}\n{licence}\n{listing}").ToString("D"),
      ["version"] = 1,
      ["metadata"] = new JsonObject {
        ["tools"] = new JsonObject { ["components"] = new JsonArray(new JsonObject { ["type"] = "application", ["name"] = ProductInfo.Name, ["version"] = ProductInfo.Version }) },
        ["component"] = new JsonObject {
          ["type"] = "library",
          ["bom-ref"] = subject.BomRef,
          ["name"] = subject.Name,
          ["version"] = subject.Version,
          ["licenses"] = Licences(SpdxExpression.Parse(licence), licence)
        }
      },
      ["components"] = new JsonArray([.. components.Select(component => (JsonNode)Entry(component, expressions[component]))])
    };
    return CanonicalJson.Serialize(bom) + "\n";
  }

  private static JsonObject Entry(Component component, SpdxExpression? expression) {
    var entry = new JsonObject {
      ["type"] = component.Kind switch {
        ComponentKind.Source => "file",
        ComponentKind.Model => "machine-learning-model",
        ComponentKind.Tool => "application",
        _ => "library"
      },
      ["bom-ref"] = component.BomRef,
      ["name"] = component.Name,
      ["version"] = component.Version,
      ["licenses"] = Licences(expression, component.Licence)
    };
    if (component.Sha256 is { } sha256)
      entry["hashes"] = new JsonArray(new JsonObject { ["alg"] = "SHA-256", ["content"] = sha256 });
    if (component.Origin is { } origin) {
      entry["purl"] = PackageUrl.Of(origin);
      entry["externalReferences"] = new JsonArray(new JsonObject { ["type"] = "vcs", ["url"] = PackageUrl.Repository(origin) });
    }

    entry["properties"] = new JsonArray(new JsonObject { ["name"] = "polypiler:redistributed", ["value"] = component.Redistributed ? "true" : "false" });
    return entry;
  }

  /// <summary>
  /// The <c>licenses</c> of a component: <c>[{"license":{"id"}}]</c> for one identifier,
  /// <c>[{"expression"}]</c> otherwise, and <c>[{"license":{"name":"NOASSERTION"}}]</c> - no SPDX identifier - for none asserted.
  /// </summary>
  private static JsonArray Licences(SpdxExpression? expression, string text) => expression switch {
    null => new JsonArray(new JsonObject { ["license"] = new JsonObject { ["name"] = text } }),
    SpdxLicence licence => new JsonArray(new JsonObject { ["license"] = new JsonObject { ["id"] = licence.Id } }),
    _ => new JsonArray(new JsonObject { ["expression"] = expression.ToString() })
  };

  /// <summary>
  /// The notices: the package's licence, then one section per upstream repository and licence naming the
  /// commit and the files taken, then the full text of every licence named, once each.
  /// </summary>
  private static string Notices(string licence, IReadOnlyList<Component> components, IReadOnlyDictionary<string, string> texts) {
    var text = new List<string> { $"This package is licensed under {licence}.", "", "# Third-party notices", "" };
    if (components.Count == 0)
      text.AddRange(["This package contains no third-party components.", ""]);

    foreach (var group in components.GroupBy(component => (Repository: component.Origin?.Repository ?? "", component.Licence)).OrderBy(group => group.Key.Repository, StringComparer.Ordinal).ThenBy(group => group.Key.Licence, StringComparer.Ordinal)) {
      text.Add($"## {(group.Key.Repository.Length > 0 ? group.Key.Repository : "Components without an upstream repository")} — {group.Key.Licence}");
      text.Add("");
      if (group.Key.Repository.Length > 0) {
        text.Add($"From https://github.com/{group.Key.Repository}, licensed under {group.Key.Licence}:");
        text.Add("");
      }

      foreach (var component in group)
        text.Add(component.Origin is { } origin
          ? $"- `{origin.Path}` at commit {origin.Commit}{(component.Redistributed ? "" : " (referenced, not redistributed)")}"
          : $"- {component.Name} {component.Version}{(component.Redistributed ? "" : " (referenced, not redistributed)")}");
      text.Add("");
    }

    var identifiers = components.Select(component => component.Licence).Append(licence)
      .Where(expression => expression != Component.NoAssertion)
      .SelectMany(expression => SpdxExpression.Parse(expression).Licences).Distinct().Order(StringComparer.Ordinal).ToList();
    if (identifiers.Count > 0) {
      text.AddRange(["# Licence texts", ""]);
      foreach (var identifier in identifiers) {
        text.AddRange([$"## {identifier}", ""]);
        if (texts.TryGetValue(identifier, out var body)) {
          var fence = body.Contains("```", StringComparison.Ordinal) ? "~~~~" : "```";
          text.AddRange([fence + "text", body.TrimEnd('\n'), fence, ""]);
        } else {
          text.AddRange([$"The full text of {identifier} is at https://spdx.org/licenses/{identifier}.html.", ""]);
        }
      }
    }

    return string.Join("\n", text).TrimEnd('\n') + "\n";
  }

  /// <summary>The provenance table: one row per source component, sorted by path, and the package's licence last.</summary>
  private static string Provenance(string licence, IReadOnlyList<Component> components) {
    var rows = components.Where(component => component.Kind == ComponentKind.Source)
      .Select(component => (Path: component.Origin?.Path ?? component.Name, component))
      .OrderBy(row => row.Path, StringComparer.Ordinal)
      .Select(row => $"| {row.Path} | {row.component.Origin?.Repository ?? "—"} | {row.component.Origin?.Commit ?? "—"} | {row.component.Sha256 ?? "—"} | {row.component.Licence} |");
    return string.Join("\n", [
      "# Provenance", "",
      "| Generated from | Repository | Commit | SHA-256 | Licence |",
      "| --- | --- | --- | --- | --- |",
      .. rows, "",
      $"This package is licensed under {licence}."
    ]) + "\n";
  }

}
