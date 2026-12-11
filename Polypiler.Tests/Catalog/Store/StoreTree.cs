using System;
using System.IO;
using System.Security.Cryptography;
using Polypiler.Prototype.Testing;

namespace Polypiler.Tests.Catalog.Store;

/// <summary>
/// A copy of <c>tests/fixtures/catalog/store/tree-a</c> in a temporary directory, with another fixture tree laid over it
/// (#602): <c>tree-stale</c>, <c>tree-orphan</c> and <c>tree-big</c> hold only what differs from <c>tree-a</c>.
/// </summary>
internal sealed class StoreTree : IDisposable {

  public static readonly string Fixtures = Path.Combine(PrototypeFixture.RepositoryRoot, "tests", "fixtures", "catalog", "store");

  public StoreTree(string? overlay = null) {
    this.Root = Directory.CreateTempSubdirectory("polypiler-catalog-store-").FullName;
    Copy(Path.Combine(Fixtures, "tree-a"), this.Root);
    if (overlay is not null)
      Copy(Path.Combine(Fixtures, overlay), this.Root);
  }

  public string Root { get; }

  public string Catalog => Path.Combine(this.Root, "catalog");

  public string Index => Path.Combine(this.Catalog, "index.json");

  public string Spec => Path.Combine(this.Root, "spec", "catalog");

  public string File(string relative) => Path.Combine(this.Root, relative.Replace('/', Path.DirectorySeparatorChar));

  public void Write(string relative, string text) {
    var file = this.File(relative);
    Directory.CreateDirectory(Path.GetDirectoryName(file)!);
    System.IO.File.WriteAllText(file, text);
  }

  public void Delete(string relative) {
    var path = this.File(relative);
    if (Directory.Exists(path))
      Directory.Delete(path, true);
    else
      System.IO.File.Delete(path);
  }

  public static string Sha256(string file) => Convert.ToHexStringLower(SHA256.HashData(System.IO.File.ReadAllBytes(file)));

  public void Dispose() {
    foreach (var file in Directory.EnumerateFiles(this.Root, "*", SearchOption.AllDirectories))
      System.IO.File.SetAttributes(file, FileAttributes.Normal);
    foreach (var directory in Directory.EnumerateDirectories(this.Root, "*", SearchOption.AllDirectories))
      if (!OperatingSystem.IsWindows())
        System.IO.File.SetUnixFileMode(directory, UnixFileMode.UserRead | UnixFileMode.UserWrite | UnixFileMode.UserExecute);
    Directory.Delete(this.Root, true);
  }

  private static void Copy(string source, string target) {
    foreach (var file in Directory.GetFiles(source, "*", SearchOption.AllDirectories)) {
      var to = Path.Combine(target, Path.GetRelativePath(source, file));
      Directory.CreateDirectory(Path.GetDirectoryName(to)!);
      System.IO.File.Copy(file, to, true);
    }
  }

}
