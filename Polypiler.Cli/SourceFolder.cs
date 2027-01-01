using System;
using System.Collections.Generic;
using System.IO;
using System.Linq;
using System.Text.RegularExpressions;

namespace Polypiler.Cli;

/// <summary>
/// The source files of a folder (#4569): those with the extensions of a language, at any depth, without
/// what a build or a package manager put there. A symbolic link is never followed to a folder, since what
/// lies in the source folder is found where it lies, and to a file only within the source folder.
/// </summary>
public static class SourceFolder {

  /// <summary>How many links a path may lead through, as Linux counts them.</summary>
  private const int MaximumLinks = 40;

  private static readonly string[] _skipped = ["bin", "obj", "node_modules"];

  /// <summary>The files, each once, in no particular order.</summary>
  /// <param name="folder">The full path of the folder.</param>
  /// <param name="extensions">The extensions of the language, each with its dot; their case does not matter.</param>
  /// <param name="excluded">Globs of what to leave out, see <see cref="Matches"/>.</param>
  /// <param name="output">The full path of the output directory, whose files are no sources when it lies in the folder; <see langword="null"/> where nothing is written.</param>
  /// <returns>The full paths.</returns>
  /// <exception cref="IOException">A folder cannot be read.</exception>
  /// <exception cref="UnauthorizedAccessException">A folder may not be read.</exception>
  public static IReadOnlyList<string> Files(string folder, IReadOnlyList<string> extensions, IReadOnlyList<string> excluded, string? output) {
    ArgumentNullException.ThrowIfNull(folder);
    ArgumentNullException.ThrowIfNull(extensions);
    ArgumentNullException.ThrowIfNull(excluded);
    var root = RealPath(folder) + Path.DirectorySeparatorChar;
    var written = output is null ? null : Path.TrimEndingDirectorySeparator(Path.GetFullPath(output));
    var found = new List<string>();
    var pending = new Stack<string>([Path.GetFullPath(folder)]);
    while (pending.TryPop(out var directory))
      foreach (var entry in new DirectoryInfo(directory).EnumerateFileSystemInfos()) {
        var path = Path.GetRelativePath(folder, entry.FullName).Replace('\\', '/');
        if (entry.Name.StartsWith('.') || excluded.Any(glob => Matches(glob, path)))
          continue;

        if (entry is DirectoryInfo) {
          if (entry.LinkTarget is null && !_skipped.Contains(entry.Name) && entry.FullName != written)
            pending.Push(entry.FullName);
        } else if (extensions.Contains(entry.Extension, StringComparer.OrdinalIgnoreCase) && (entry.LinkTarget is null || RealPath(entry.FullName).StartsWith(root, StringComparison.Ordinal))) {
          found.Add(entry.FullName);
        }
      }

    // A link and the file it leads to are one file, which goes by its own name.
    return [.. found.GroupBy(RealPath, StringComparer.Ordinal).Select(same => same.FirstOrDefault(file => new FileInfo(file).LinkTarget is null) ?? same.Min(StringComparer.Ordinal)!)];
  }

  /// <summary>
  /// Whether a glob names a file or folder: <c>*</c> stands for any characters of a name, <c>?</c> for one
  /// and <c>**</c> for any number of folders. A glob without <c>/</c> is held against the name alone, at
  /// any depth; one with <c>/</c> against the whole path from the folder given.
  /// </summary>
  /// <param name="glob">The glob, with <c>/</c> between its names.</param>
  /// <param name="path">The path from the folder given, with <c>/</c> between its names.</param>
  public static bool Matches(string glob, string path) {
    ArgumentNullException.ThrowIfNull(glob);
    ArgumentNullException.ThrowIfNull(path);
    var anchored = glob.TrimEnd('/');
    var subject = anchored.Contains('/') ? path : path[(path.LastIndexOf('/') + 1)..];
    var pattern = Regex.Replace(anchored.TrimStart('/'), @"\*\*/|\*\*|\*|\?|[^*?]+", part => part.Value switch {
      "**/" => "(?:[^/]+/)*",
      "**" => ".*",
      "*" => "[^/]*",
      "?" => "[^/]",
      var text => Regex.Escape(text)
    }, RegexOptions.CultureInvariant);
    return Regex.IsMatch(subject, $@"\A{pattern}\z", RegexOptions.CultureInvariant);
  }

  /// <summary>A path with every symbolic link in it followed; one that leads in a circle stays where the count ends.</summary>
  /// <param name="path">A full path.</param>
  public static string RealPath(string path) {
    ArgumentNullException.ThrowIfNull(path);
    var links = 0;
    var real = Path.GetPathRoot(path)!;
    var rest = new Stack<string>(Names(path[real.Length..]));
    while (rest.TryPop(out var name)) {
      var next = Path.Combine(real, name);
      if (links == MaximumLinks || new FileInfo(next).LinkTarget is not { } target) {
        real = next;
        continue;
      }

      ++links;
      var full = Path.GetFullPath(target, real);
      real = Path.GetPathRoot(full)!;
      foreach (var part in Names(full[real.Length..]))
        rest.Push(part);
    }

    return real;
  }

  /// <summary>The names of a path, the last one first.</summary>
  private static IEnumerable<string> Names(string path)
    => path.Split([Path.DirectorySeparatorChar, Path.AltDirectorySeparatorChar], StringSplitOptions.RemoveEmptyEntries).Reverse();

}
