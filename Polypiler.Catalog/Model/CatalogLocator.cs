using System;
using System.IO;

namespace Polypiler.Catalog;

/// <summary>Finds the catalogue a command uses when none is named.</summary>
public static class CatalogLocator {

  /// <summary>The environment variable that names a catalogue.</summary>
  public const string Variable = "POLYPILER_CATALOG";

  /// <summary>
  /// The catalogue of this process: the value of <see cref="Variable"/>, the nearest <c>catalog/index.json</c> in the
  /// current directory or one of its ancestors, <c>catalog/index.json</c> in the application's base directory, or
  /// <see langword="null"/>.
  /// </summary>
  public static string? Default() => Find(Environment.GetEnvironmentVariable(Variable), Environment.CurrentDirectory, AppContext.BaseDirectory);

  /// <summary>The catalogue <see cref="Default"/> picks, from explicit inputs.</summary>
  /// <param name="variable">The value of <see cref="Variable"/>; unset or empty is ignored.</param>
  /// <param name="currentDirectory">The directory the upward search starts in.</param>
  /// <param name="baseDirectory">The application's base directory.</param>
  /// <returns>The path, or <see langword="null"/>.</returns>
  public static string? Find(string? variable, string currentDirectory, string baseDirectory) {
    ArgumentNullException.ThrowIfNull(currentDirectory);
    ArgumentNullException.ThrowIfNull(baseDirectory);
    if (!string.IsNullOrEmpty(variable))
      return variable;

    for (var directory = new DirectoryInfo(currentDirectory); directory is not null; directory = directory.Parent) {
      var index = Path.Combine(directory.FullName, "catalog", CatalogLoader.IndexFile);
      if (File.Exists(index))
        return index;
    }

    var shipped = Path.Combine(baseDirectory, "catalog", CatalogLoader.IndexFile);
    return File.Exists(shipped) ? shipped : null;
  }

}
