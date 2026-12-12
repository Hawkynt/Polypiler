using System.IO;
using Polypiler.Tooling.Licensing;

namespace Polypiler.Tooling.Catalog;

/// <summary>Where the <c>catalog</c> verbs find the licence policy a catalogue is loaded with.</summary>
internal static class CatalogPolicy {

  /// <summary>
  /// The policy file of the nearest directory, from the catalogue upwards, that has one; the repository path under the
  /// current directory when none does.
  /// </summary>
  /// <param name="catalogue">The catalogue directory or its index file.</param>
  /// <param name="currentDirectory">What the fallback is relative to.</param>
  /// <returns>The path of the policy file.</returns>
  public static string FileFor(string catalogue, string currentDirectory) {
    var relative = LicencePolicy.RepositoryPath.Replace('/', Path.DirectorySeparatorChar);
    for (var directory = new DirectoryInfo(catalogue); directory is not null; directory = directory.Parent)
      if (File.Exists(Path.Combine(directory.FullName, relative)))
        return Path.Combine(directory.FullName, relative);
    return Path.Combine(currentDirectory, relative);
  }

}
