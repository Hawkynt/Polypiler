using System;
using System.IO;
using System.Text.Json;
using System.Text.Json.Nodes;
using Polypiler.Catalog;
using Polypiler.Prototype.Testing;
using Polypiler.Tooling.Catalog;
using Polypiler.Tooling.Licensing;

namespace Polypiler.Tests.Catalog.Model;

/// <summary>The fixtures of <c>tests/fixtures/catalog/model</c>, the repository's licence policy, and copies of the good catalogue to edit.</summary>
internal static class CatalogTesting {

  public static readonly string Fixtures = Path.Combine(PrototypeFixture.RepositoryRoot, "tests", "fixtures", "catalog", "model");

  public static readonly LicencePolicy Policy = LicencePolicy.Load(Path.Combine(PrototypeFixture.RepositoryRoot, "tooling", "licensing", "policy.yaml"));

  public static readonly ILicenceRules Rules = new PolicyLicenceRules(Policy);

  public static string Fixture(string name) => Path.Combine(Fixtures, name);

  public static CatalogLoadResult Load(string path) => CatalogLoader.Load(path, Rules);

  public static Polypiler.Catalog.Catalog Good() => Load(Fixture("good")).Catalog!;

}

/// <summary>A copy of a fixture catalogue in a temporary directory, its index editable as JSON.</summary>
internal sealed class TempCatalog : IDisposable {

  public TempCatalog(string fixture = "good") {
    this.Directory = System.IO.Directory.CreateTempSubdirectory("polypiler-catalog-").FullName;
    var source = CatalogTesting.Fixture(fixture);
    foreach (var file in System.IO.Directory.GetFiles(source, "*", SearchOption.AllDirectories)) {
      var target = Path.Combine(this.Directory, Path.GetRelativePath(source, file));
      System.IO.Directory.CreateDirectory(Path.GetDirectoryName(target)!);
      File.Copy(file, target);
    }
  }

  public string Directory { get; }

  public string Index => Path.Combine(this.Directory, CatalogLoader.IndexFile);

  /// <summary>Edits the index and returns this.</summary>
  public TempCatalog Edit(Action<JsonObject> edit) {
    var root = JsonNode.Parse(File.ReadAllText(this.Index))!.AsObject();
    edit(root);
    File.WriteAllText(this.Index, root.ToJsonString(new JsonSerializerOptions { WriteIndented = true }));
    return this;
  }

  /// <summary>Edits the entry of an ID.</summary>
  public TempCatalog Entry(string id, Action<JsonObject> edit) => this.Edit(root => {
    foreach (var entry in root["entries"]!.AsArray())
      if ((string?)entry!["id"] == id)
        edit(entry.AsObject());
  });

  public CatalogLoadResult Load() => CatalogTesting.Load(this.Directory);

  public void Dispose() => System.IO.Directory.Delete(this.Directory, true);

}
