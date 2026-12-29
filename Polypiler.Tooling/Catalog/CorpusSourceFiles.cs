using System;
using System.IO;
using System.Linq;
using Polypiler.Catalog.Import;
using Polypiler.Tooling.Corpus;
using Polypiler.Tooling.Licensing;

namespace Polypiler.Tooling.Catalog;

/// <summary>
/// The files of <c>catalog import</c> (#600): a repository of <c>tooling/corpus/corpus.yaml</c> is read from its imported
/// pin under <c>corpus/upstream/&lt;owner&gt;/&lt;repo&gt;@&lt;commit&gt;/</c> (#36), with the repository's declared licence
/// choosing among licence texts that several identifiers share; <see cref="OwnRepository"/> is read from the tree itself
/// at the commit its checkout is at. The licence of a file is what the detector of #40 determines.
/// </summary>
/// <param name="treeRoot">The tree root.</param>
/// <param name="manifest">The corpus manifest.</param>
/// <param name="detector">The licence detector.</param>
/// <param name="commitOf">The commit a directory's checkout is at, or anything that is not 40 hex digits outside one.</param>
public sealed class CorpusSourceFiles(string treeRoot, CorpusManifest manifest, LicenceDetector detector, Func<string, string> commitOf) : ISourceFiles {

  /// <summary>The repository this tree is: its files are read from the tree.</summary>
  public const string OwnRepository = "Hawkynt/Polypiler";

  /// <summary>The licence this repository declares (README, LICENSE): it selects among the licence texts that several identifiers share.</summary>
  public const string OwnLicence = "LGPL-3.0-or-later";

  /// <summary>The commit of a tree that is no git checkout.</summary>
  public const string Uncommitted = "0000000000000000000000000000000000000000";

  private static bool IsOwn(string repository) => string.Equals(repository, OwnRepository, StringComparison.OrdinalIgnoreCase);

  /// <inheritdoc/>
  public SourceLocation Locate(string repository, string path) {
    ArgumentNullException.ThrowIfNull(repository);
    ArgumentNullException.ThrowIfNull(path);
    if (IsOwn(repository)) {
      var commit = commitOf(treeRoot);
      var pin = commit.Length == 40 && commit.All(char.IsAsciiHexDigitLower) ? commit : Uncommitted;
      return this.Found(treeRoot, path, repository, pin);
    }

    var pinned = manifest.Repository(repository);
    if (pinned is null)
      return new(null, null, CorpusDiagnostics.Path($"'{path}' does not exist in {repository}", $"the repository is not listed in {CorpusManifest.RepositoryPath}"));
    return this.Found(CorpusImporter.FilePath(treeRoot, repository, pinned.Commit, "."), path, repository, pinned.Commit);
  }

  private SourceLocation Found(string root, string path, string repository, string commit) {
    if (CorpusManifest.PathProblem(path) is { } problem)
      return new(null, null, CorpusDiagnostics.Path($"'{path}' does not exist in {repository} at {commit}", problem));
    var file = Path.GetFullPath(Path.Combine(root, path.Replace('/', Path.DirectorySeparatorChar)));
    if (!File.Exists(file))
      return new(null, null, CorpusDiagnostics.Path($"'{path}' does not exist in {repository} at {commit}", IsOwn(repository) ? "no such file in the tree" : "it is not imported; run 'polypiler-tooling corpus import'"));
    return new(file, commit, null) { Notice = Notice(root, file) };
  }

  /// <summary>The file itself when it declares its licence in a header, else its nearest licence file, relative to the repository root.</summary>
  private static string Notice(string root, string file) {
    var top = Path.GetFullPath(root).TrimEnd(Path.DirectorySeparatorChar);
    string head;
    using (var reader = new StreamReader(file))
      head = string.Join('\n', Enumerable.Range(0, LicenceDetector.HeaderLines).Select(_ => reader.ReadLine()).TakeWhile(line => line is not null));
    if (!head.Contains("SPDX-License-Identifier:", StringComparison.Ordinal))
      for (var folder = Path.GetDirectoryName(file)!; ; folder = Path.GetDirectoryName(folder)!) {
        var licence = LicenceDetector.LicenceFileNames.Select(name => Path.Combine(folder, name)).FirstOrDefault(File.Exists);
        if (licence is not null)
          return Path.GetRelativePath(top, licence).Replace('\\', '/');
        if (folder.Length <= top.Length)
          break;
      }

    return Path.GetRelativePath(top, file).Replace('\\', '/');
  }

  /// <inheritdoc/>
  public SourceLicence Licence(string repository, string path) {
    ArgumentNullException.ThrowIfNull(repository);
    ArgumentNullException.ThrowIfNull(path);
    var location = this.Locate(repository, path);
    if (location.File is null)
      return new(null, location.Problem!.Message);

    LicenceDetection detection;
    if (IsOwn(repository)) {
      detection = detector.Detect(treeRoot, location.File, path, OwnLicence);
    } else {
      var pinned = manifest.Repository(repository)!;
      detection = detector.Detect(CorpusImporter.FilePath(treeRoot, repository, pinned.Commit, "."), location.File, $"{repository}@{pinned.Commit}/{path}", pinned.Licence);
    }

    return detection.Expression is not null && detection.Undetermined is null && detection.Disagreement is null
      ? new(detection.Licence, null)
      : new(null, detection.Undetermined ?? detection.Disagreement ?? "no licence was found");
  }

}
