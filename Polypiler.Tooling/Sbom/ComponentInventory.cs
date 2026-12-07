using System;
using System.Collections.Generic;
using System.IO;
using System.Linq;
using System.Text.Json;
using System.Text.Json.Nodes;
using Polypiler.Core.Verification.Manifests;

namespace Polypiler.Tooling.Sbom;

/// <summary>
/// The neutral list of everything a generated package is made from (#46): the package itself and its
/// components. The SBOM, the notices and the provenance file are all written from it, so they cannot
/// disagree. As a file it is JSON:
/// <c>{"subject": component, "components": [component, …]}</c> with each component
/// <c>{"name", "version", "kind", "licence", "origin": {"repository", "commit", "path"} | null, "sha256": … | null, "redistributed"}</c>,
/// the kind one of <c>source</c>, <c>helper</c>, <c>native-library</c>, <c>model</c>, <c>tool</c>.
/// </summary>
/// <param name="Subject">The package.</param>
/// <param name="Components">What it is made from, in any order.</param>
public sealed record ComponentInventory(Component Subject, IReadOnlyList<Component> Components) {

  /// <summary>The names of the kinds in the file.</summary>
  private static readonly Dictionary<string, ComponentKind> _kinds = new(StringComparer.Ordinal) {
    ["source"] = ComponentKind.Source,
    ["helper"] = ComponentKind.Helper,
    ["native-library"] = ComponentKind.NativeLibrary,
    ["model"] = ComponentKind.Model,
    ["tool"] = ComponentKind.Tool
  };

  /// <summary>
  /// The inventory of a translation from its manifest: each input a redistributed <see cref="ComponentKind.Source"/>
  /// with its upstream origin and hash, each helper a redistributed <see cref="ComponentKind.Helper"/>, each native
  /// dependency a <see cref="ComponentKind.NativeLibrary"/> the package references but does not ship. The manifest
  /// records no licence per input, so the caller finds it.
  /// </summary>
  /// <param name="manifest">The manifest.</param>
  /// <param name="subject">The name of the package.</param>
  /// <param name="licenceOf">The licence of an input.</param>
  /// <returns>The inventory; the subject states the manifest's output licence.</returns>
  public static ComponentInventory FromManifest(Manifest manifest, string subject, Func<ManifestInput, string> licenceOf) {
    ArgumentNullException.ThrowIfNull(manifest);
    ArgumentException.ThrowIfNullOrWhiteSpace(subject);
    ArgumentNullException.ThrowIfNull(licenceOf);
    var version = manifest.Compiler.Version;
    var components = new List<Component>();
    foreach (var input in manifest.Inputs) {
      var origin = input.Provenance is { } provenance ? new ComponentOrigin(provenance.Repository, provenance.Commit, provenance.Path) : null;
      components.Add(new(origin?.Path ?? input.Path, origin?.Commit ?? version, ComponentKind.Source, licenceOf(input), origin, input.Sha256, true));
    }

    components.AddRange(manifest.Helpers.Select(helper => new Component(helper.Symbol, version, ComponentKind.Helper, helper.License, null, null, true)));
    components.AddRange(manifest.NativeDependencies.Select(native => new Component(native.Name, native.Version, ComponentKind.NativeLibrary, native.Licence, null, null, false)));
    return new(new Component(subject, version, ComponentKind.Source, manifest.Licensing.OutputLicence, null, null, true), components);
  }

  /// <summary>Reads an inventory file.</summary>
  /// <param name="path">The file.</param>
  /// <returns>The inventory.</returns>
  /// <exception cref="IOException">The file cannot be read.</exception>
  /// <exception cref="InvalidDataException">The file is no inventory: not JSON, a field missing or of the wrong type, an unknown kind, a repository that is not <c>owner/name</c>, or two components with one <see cref="Component.BomRef"/>.</exception>
  public static ComponentInventory Load(string path) {
    ArgumentNullException.ThrowIfNull(path);
    return Parse(File.ReadAllText(path));
  }

  /// <summary>Reads the text of an inventory.</summary>
  /// <param name="text">The JSON.</param>
  /// <returns>The inventory.</returns>
  /// <exception cref="InvalidDataException">The text is no inventory.</exception>
  public static ComponentInventory Parse(string text) {
    ArgumentNullException.ThrowIfNull(text);
    JsonNode? root;
    try {
      root = JsonNode.Parse(text);
    } catch (JsonException exception) {
      throw new InvalidDataException($"not JSON: {exception.Message}", exception);
    }

    if (root is not JsonObject document || document["components"] is not JsonArray components)
      throw new InvalidDataException("expected an object with 'subject' and the array 'components'");

    var inventory = new ComponentInventory(Read(document["subject"], "subject"), [.. components.Select((component, index) => Read(component, $"components[{index}]"))]);
    if (inventory.Components.GroupBy(component => component.BomRef, StringComparer.Ordinal).FirstOrDefault(group => group.Count() > 1) is { } twice)
      throw new InvalidDataException($"two components are '{twice.Key}'");

    return inventory;
  }

  /// <summary>Writes the inventory as a file, in the form <see cref="Load"/> reads.</summary>
  /// <param name="path">The file.</param>
  /// <exception cref="IOException">The file cannot be written.</exception>
  public void Save(string path) {
    ArgumentNullException.ThrowIfNull(path);
    File.WriteAllText(path, this.ToJson());
  }

  /// <summary>The inventory as the text of its file, ending with a line break.</summary>
  public string ToJson()
    => CanonicalJson.Serialize(new JsonObject { ["subject"] = Write(this.Subject), ["components"] = new JsonArray([.. this.Components.Select(Write)]) }) + "\n";

  private static JsonObject Write(Component component) => new() {
    ["name"] = component.Name,
    ["version"] = component.Version,
    ["kind"] = _kinds.Single(kind => kind.Value == component.Kind).Key,
    ["licence"] = component.Licence,
    ["origin"] = component.Origin is { } origin ? new JsonObject { ["repository"] = origin.Repository, ["commit"] = origin.Commit, ["path"] = origin.Path } : null,
    ["sha256"] = component.Sha256,
    ["redistributed"] = component.Redistributed
  };

  private static Component Read(JsonNode? node, string where) {
    if (node is not JsonObject component)
      throw new InvalidDataException($"{where}: expected an object");

    var kind = Text(component, "kind", where);
    if (!_kinds.TryGetValue(kind, out var parsed))
      throw new InvalidDataException($"{where}: unknown kind '{kind}', expected {string.Join(", ", _kinds.Keys)}");

    ComponentOrigin? origin = null;
    if (component["origin"] is JsonObject upstream) {
      origin = new(Text(upstream, "repository", where + ".origin"), Text(upstream, "commit", where + ".origin"), Text(upstream, "path", where + ".origin"));
      if (origin.Repository.Split('/') is not [{ Length: > 0 }, { Length: > 0 }])
        throw new InvalidDataException($"{where}.origin: repository '{origin.Repository}' is not 'owner/name'");
    } else if (component["origin"] is not null) {
      throw new InvalidDataException($"{where}: 'origin' must be an object or null");
    }

    if (component["redistributed"] is not JsonValue redistributed || redistributed.GetValueKind() is not (JsonValueKind.True or JsonValueKind.False))
      throw new InvalidDataException($"{where}: 'redistributed' must be true or false");

    return new(Text(component, "name", where), Text(component, "version", where), parsed,
      component["licence"] is null ? "" : Text(component, "licence", where), origin,
      component["sha256"] is null ? null : Text(component, "sha256", where), redistributed.GetValue<bool>());
  }

  private static string Text(JsonObject node, string name, string where)
    => node[name] is JsonValue value && value.GetValueKind() == JsonValueKind.String
      ? value.GetValue<string>()
      : throw new InvalidDataException($"{where}: '{name}' must be a string");

}
