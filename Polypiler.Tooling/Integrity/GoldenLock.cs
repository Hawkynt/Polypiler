using System;
using System.Collections.Generic;
using System.IO;
using System.Linq;
using System.Security.Cryptography;
using System.Text.RegularExpressions;
using Polypiler.Core;

namespace Polypiler.Tooling.Integrity;

/// <summary>One golden file as the golden lock records it.</summary>
/// <param name="Path">The file below the repository root, with <c>/</c> separators.</param>
/// <param name="Sha256">The SHA-256 of the file's bytes, 64 lower-case hexadecimal digits.</param>
/// <param name="Bytes">The file's length.</param>
public sealed record GoldenLockEntry(string Path, string Sha256, long Bytes) {

  /// <summary>The entry for a file's bytes.</summary>
  public static GoldenLockEntry For(string path, byte[] content) => new(path, Convert.ToHexStringLower(SHA256.HashData(content)), content.LongLength);

}

/// <summary>
/// The golden lock: the SHA-256 and length of every golden file, each in a file of its own below
/// <see cref="Folder"/>, at the golden's own path with <see cref="Extension"/> appended, holding
/// <c>&lt;sha256&gt; &lt;bytes&gt;</c> and a line break (#2085). Two pull requests that change different
/// golden files therefore change different lock files and never conflict; only two changes of one golden
/// file meet in its lock file. Written only by <c>polypiler-tooling integrity seal</c>.
/// </summary>
public sealed class GoldenLock {

  /// <summary>The folder, below the repository root, that holds the lock file of every golden file.</summary>
  public const string Folder = "tests/fixtures/golden.lock";

  /// <summary>What a lock file's name adds to the name of its golden file.</summary>
  public const string Extension = ".sha256";

  /// <summary>
  /// The change log of the golden changes before #1793, frozen: a line added to it is no entry, as two
  /// pull requests that append to one file conflict.
  /// </summary>
  public const string ChangeLogPath = "tests/fixtures/golden.changes.md";

  /// <summary>
  /// The folder a pull request that changes a golden file adds its entries to, in a file of its own,
  /// <c>&lt;issue&gt;-&lt;slug&gt;.md</c> (#1793).
  /// </summary>
  public const string ChangeFolder = "tests/fixtures/golden.changes";

  private static readonly Regex _text = new("^(?<sha256>[0-9a-f]{64}) (?<bytes>0|[1-9][0-9]{0,18})\\n\\z", RegexOptions.CultureInvariant);

  /// <summary>Creates a lock of entries, which it sorts.</summary>
  public GoldenLock(IEnumerable<GoldenLockEntry> entries) => this.Entries = [.. entries.OrderBy(entry => entry.Path, StringComparer.Ordinal)];

  /// <summary>The entries, sorted by path.</summary>
  public IReadOnlyList<GoldenLockEntry> Entries { get; }

  /// <summary>The entry of a path, or <see langword="null"/>.</summary>
  public GoldenLockEntry? Find(string path) => this.Entries.FirstOrDefault(entry => entry.Path == path);

  /// <summary>The lock file, below the repository root, of a golden file's path.</summary>
  public static string PathOf(string golden) => $"{Folder}/{golden}{Extension}";

  /// <summary>The text of an entry's lock file: <c>&lt;sha256&gt; &lt;bytes&gt;</c> and a line break.</summary>
  public static string Text(GoldenLockEntry entry) => $"{entry.Sha256} {entry.Bytes}\n";

  /// <summary>Reads the entry of a golden file from the text of its lock file.</summary>
  /// <param name="golden">The golden file's path below the repository root.</param>
  /// <param name="text">The lock file's text.</param>
  /// <exception cref="IntegrityException">The text is not <c>&lt;sha256&gt; &lt;bytes&gt;</c> and a line break (<c>PLY0027</c>).</exception>
  public static GoldenLockEntry Parse(string golden, string text) {
    var match = _text.Match(text);
    if (!match.Success || !long.TryParse(match.Groups["bytes"].ValueSpan, System.Globalization.NumberStyles.None, System.Globalization.CultureInfo.InvariantCulture, out var bytes))
      throw new IntegrityException([Invalid(PathOf(golden), "not '<sha256> <bytes>' and a line break")]);
    return new(golden, match.Groups["sha256"].Value, bytes);
  }

  /// <summary>Reads every lock file below a repository root; without the folder the lock is empty.</summary>
  /// <exception cref="IntegrityException">A file of the folder cannot be read, is not named for a golden file or is not a valid entry (<c>PLY0027</c>); every such file is named.</exception>
  public static GoldenLock Load(string root) {
    var folder = Path.Combine(root, Folder.Replace('/', Path.DirectorySeparatorChar));
    if (!Directory.Exists(folder))
      return new([]);

    var entries = new List<GoldenLockEntry>();
    var problems = new List<Diagnostic>();
    foreach (var file in Directory.EnumerateFiles(folder, "*", SearchOption.AllDirectories).Order(StringComparer.Ordinal)) {
      var path = Path.GetRelativePath(root, file).Replace(Path.DirectorySeparatorChar, '/');
      if (!path.EndsWith(Extension, StringComparison.Ordinal) || path.Length == Folder.Length + 1 + Extension.Length) {
        problems.Add(Invalid(path, $"not named '<golden file>{Extension}'"));
        continue;
      }

      try {
        entries.Add(Parse(path[(Folder.Length + 1)..^Extension.Length], File.ReadAllText(file)));
      } catch (IntegrityException exception) {
        problems.AddRange(exception.Diagnostics);
      } catch (Exception exception) when (exception is IOException or UnauthorizedAccessException) {
        problems.Add(Invalid(path, $"cannot be read: {exception.Message}"));
      }
    }

    return problems.Count > 0 ? throw new IntegrityException(problems) : new(entries);
  }

  /// <summary>
  /// Writes the lock files of some golden paths below a repository root: a path given an entry gets its
  /// file, a path given <see langword="null"/> loses it together with the folders that leaves empty;
  /// every other lock file stays as it is.
  /// </summary>
  public static void Write(string root, IReadOnlyDictionary<string, GoldenLockEntry?> changes) {
    var folder = Path.GetFullPath(Path.Combine(root, Folder.Replace('/', Path.DirectorySeparatorChar)));
    foreach (var (golden, entry) in changes) {
      var file = Path.Combine(root, PathOf(golden).Replace('/', Path.DirectorySeparatorChar));
      if (entry is not null) {
        Directory.CreateDirectory(Path.GetDirectoryName(file)!);
        File.WriteAllText(file, Text(entry));
        continue;
      }

      File.Delete(file);
      for (var directory = Path.GetDirectoryName(Path.GetFullPath(file)); directory is not null && directory.Length > folder.Length && Directory.Exists(directory) && !Directory.EnumerateFileSystemEntries(directory).Any(); directory = Path.GetDirectoryName(directory))
        Directory.Delete(directory);
    }
  }

  private static Diagnostic Invalid(string path, string reason) => IntegrityDiagnostics.Modified(path, $"not a valid golden lock file: {reason}");

}

/// <summary>
/// Which files of a repository are golden: below <c>tests/fixtures</c> and <c>tests/vectors</c>, every
/// <c>*.vectors.json</c>, every file in a folder named <c>golden</c>, every
/// <see cref="ProvenanceMarker"/> and every file a marker covers. The golden lock and the change log are
/// never golden themselves, and <c>.git</c> folders are not looked into.
/// </summary>
public sealed class GoldenCoverage {

  /// <summary>The folders, below the repository root, that hold golden files.</summary>
  public static IReadOnlyList<string> Roots { get; } = ["tests/fixtures", "tests/vectors"];

  private GoldenCoverage(IReadOnlyList<ProvenanceMarker> markers, IReadOnlyList<string> files) {
    this.Markers = markers;
    this.Files = files;
  }

  /// <summary>The markers, sorted by path.</summary>
  public IReadOnlyList<ProvenanceMarker> Markers { get; }

  /// <summary>The golden files on disk, below the repository root, sorted by path (ordinal).</summary>
  public IReadOnlyList<string> Files { get; }

  /// <summary>Finds the golden files below a repository root.</summary>
  public static GoldenCoverage Of(string root) {
    var all = new List<string>();
    foreach (var folder in Roots) {
      var full = Path.Combine(root, folder.Replace('/', Path.DirectorySeparatorChar));
      if (Directory.Exists(full))
        all.AddRange(Directory.EnumerateFiles(full, "*", SearchOption.AllDirectories)
          .Select(file => Path.GetRelativePath(root, file).Replace(Path.DirectorySeparatorChar, '/'))
          .Where(file => !file.Split('/').Contains(".git")));
    }

    all.Sort(StringComparer.Ordinal);
    var markers = all.Where(file => file.EndsWith("/" + ProvenanceMarker.FileName, StringComparison.Ordinal))
      .Select(file => ProvenanceMarker.Load(Path.Combine(root, file.Replace('/', Path.DirectorySeparatorChar)), file))
      .ToList();
    var coverage = new GoldenCoverage(markers, []);
    return new(markers, [.. all.Where(coverage.Covers)]);
  }

  /// <summary>Whether a path below the repository root is golden, whether or not the file exists.</summary>
  public bool Covers(string path) {
    if (path == GoldenLock.ChangeLogPath || path.StartsWith(GoldenLock.ChangeFolder + "/", StringComparison.Ordinal) || path.StartsWith(GoldenLock.Folder + "/", StringComparison.Ordinal)
      || !Roots.Any(root => path.StartsWith(root + "/", StringComparison.Ordinal)))
      return false;

    var segments = path.Split('/');
    return segments[^1].EndsWith(VectorFile.Extension, StringComparison.Ordinal)
      || segments[^1] == ProvenanceMarker.FileName
      || segments[..^1].Contains("golden")
      || this.MarkerOf(path) is not null;
  }

  /// <summary>The innermost marker that covers a path, or <see langword="null"/>.</summary>
  public ProvenanceMarker? MarkerOf(string path)
    => this.Markers.Where(marker => marker.Covers(path)).MaxBy(marker => marker.Folder.Length);

}
