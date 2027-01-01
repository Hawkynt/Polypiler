using System;
using System.Collections.Generic;
using System.IO;
using System.Linq;
using System.Text.RegularExpressions;

namespace Polypiler.Core.Frontends.CSharp;

/// <summary>
/// The file patterns of a project, as MSBuild reads them: <c>*</c> and <c>?</c> within a name, <c>**</c>
/// for any number of folders, <c>/</c> and <c>\</c> alike, and no regard to case on any system.
/// </summary>
internal static class ProjectGlob {

  private static readonly EnumerationOptions _everything = new() { RecurseSubdirectories = true, AttributesToSkip = 0, IgnoreInaccessible = true };

  /// <summary>The files an <c>Include</c> names: those there are for a pattern, the one it names for any other text, there or not.</summary>
  /// <param name="folder">The folder of the project.</param>
  /// <param name="pattern">The pattern.</param>
  /// <returns>Full paths, a pattern's in ordinal order.</returns>
  public static IEnumerable<string> Files(string folder, string pattern) {
    if (!HasWildcard(pattern))
      return [Full(folder, pattern)];

    var fixedPart = Fixed(folder, pattern, out _);
    if (!Directory.Exists(fixedPart))
      return [];

    var matches = Matcher(folder, pattern);
    return Directory.EnumerateFiles(fixedPart, "*", _everything).Where(matches).Order(StringComparer.Ordinal);
  }

  /// <summary>Whether a full path is one of those a pattern, or a path without one, names.</summary>
  /// <param name="folder">The folder of the project.</param>
  /// <param name="pattern">The pattern.</param>
  public static Func<string, bool> Matcher(string folder, string pattern) {
    if (!HasWildcard(pattern)) {
      var path = Full(folder, pattern);
      return file => file.Equals(path, StringComparison.OrdinalIgnoreCase);
    }

    var start = Slashes(Path.TrimEndingDirectorySeparator(Fixed(folder, pattern, out var rest))).TrimEnd('/');
    var expression = Regex.Replace(rest, @"\*\*/+|\*\*|\*|\?|/+|[^*?/]+", part => part.Value[0] switch {
      '*' when part.Value.StartsWith("**", StringComparison.Ordinal) => part.Value.Length > 2 ? "(?:[^/]+/)*" : ".*",
      '*' => "[^/]*",
      '?' => "[^/]",
      '/' => "/",
      _ => Regex.Escape(part.Value)
    }, RegexOptions.CultureInvariant);
    var regex = new Regex($@"\A{Regex.Escape(start)}/{expression}\z", RegexOptions.CultureInvariant | RegexOptions.IgnoreCase);
    return file => regex.IsMatch(Slashes(file));
  }

  /// <summary>A path of a project file as a full path of this system.</summary>
  /// <param name="folder">The folder it starts from.</param>
  /// <param name="path">The path, with <c>/</c> or <c>\</c>.</param>
  public static string Full(string folder, string path) => Path.GetFullPath(Slashes(path), folder);

  private static bool HasWildcard(string pattern) => pattern.AsSpan().ContainsAny('*', '?');

  /// <summary>The folder before the first name with a wildcard, and the pattern from there.</summary>
  private static string Fixed(string folder, string pattern, out string rest) {
    var path = Slashes(pattern);
    var end = path.LastIndexOf('/', path.AsSpan().IndexOfAny('*', '?')) + 1;
    rest = path[end..];
    return end == 0 ? folder : Full(folder, path[..end]);
  }

  private static string Slashes(string path) => path.Replace('\\', '/');

}
