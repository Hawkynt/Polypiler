using Polypiler.Core;

namespace Polypiler.Catalog.Import;

/// <summary>Where a descriptor's file is, at which commit, or why it is not there.</summary>
/// <param name="File">The file on disk, or <see langword="null"/>.</param>
/// <param name="Commit">The commit the file is pinned at, 40 lower-case hex digits, or <see langword="null"/>.</param>
/// <param name="Problem">Why the file cannot be used (<c>PLY0025</c>), or <see langword="null"/>.</param>
public sealed record SourceLocation(string? File, string? Commit, Diagnostic? Problem) {

  /// <summary>The file, relative to the repository root, that holds the notice of the file's licence: its nearest licence file, or the file itself when its own header declares the licence.</summary>
  public string? Notice { get; init; }

}

/// <summary>The licence a file carries, or why none could be determined.</summary>
/// <param name="Expression">The SPDX expression, or <see langword="null"/>.</param>
/// <param name="Undetermined">Why there is none, or <see langword="null"/>.</param>
public sealed record SourceLicence(string? Expression, string? Undetermined);

/// <summary>
/// The files an import reads (#600): a repository of the corpus at its pin (#36), or the tree's own repository, and the
/// licence of each file as the licence detector of #40 determines it. Files are opened read-only and never copied.
/// </summary>
public interface ISourceFiles {

  /// <summary>Finds a file.</summary>
  /// <param name="repository">The repository, <c>owner/name</c>.</param>
  /// <param name="path">The file, relative to the repository root, with <c>/</c> separators.</param>
  /// <returns>Where it is, or why it cannot be used.</returns>
  SourceLocation Locate(string repository, string path);

  /// <summary>The licence of a file <see cref="Locate"/> found.</summary>
  /// <param name="repository">The repository.</param>
  /// <param name="path">The file, relative to the repository root.</param>
  /// <returns>The licence, or why none could be determined.</returns>
  SourceLicence Licence(string repository, string path);

}
