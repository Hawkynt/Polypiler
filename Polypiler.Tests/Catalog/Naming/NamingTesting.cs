using System.IO;
using Polypiler.Prototype.Testing;
using Polypiler.Tests.Catalog.Model;

namespace Polypiler.Tests.Catalog.Naming;

/// <summary>The fixtures of <c>tests/fixtures/catalog/naming</c> (#601).</summary>
internal static class NamingTesting {

  public static readonly string Fixtures = Path.Combine(PrototypeFixture.RepositoryRoot, "tests", "fixtures", "catalog", "naming");

  /// <summary>The seven-entry catalogue, loaded with the repository's licence policy.</summary>
  public static Polypiler.Catalog.Catalog Catalog() => CatalogTesting.Load(Path.Combine(Fixtures, "catalog")).Catalog!;

}
