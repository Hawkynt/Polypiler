using System;
using System.Collections.Generic;
using System.IO;
using System.Linq;
using Polypiler.Core.Frontends.Kotlin.Syntax;

namespace Polypiler.Core.Frontends.Kotlin;

/// <summary>
/// The preludes of ADR 1002: classes of the JDK written in Kotlin, kept as resources under <c>Runtime/</c> in the
/// tree of their packages, and parsed with a program only when one of its files imports them.
/// </summary>
internal static class KotlinRuntime {

  /// <summary>The classes there are, by their JDK names: the resource and the classes each needs too.</summary>
  private static readonly Dictionary<string, (string Path, string[] Needs)> _classes = new(StringComparer.Ordinal) {
    ["java.util.zip.Inflater"] = ("java/util/zip/Inflater.kt", ["java.util.zip.DataFormatException"]),
    ["java.util.zip.DataFormatException"] = ("java/util/zip/DataFormatException.kt", [])
  };

  /// <summary>A class a program uses: its JDK name, its simple name and the name its file is known by in diagnostics.</summary>
  internal sealed record Prelude(string Name, string SimpleName, string FileName) {

    /// <summary>The prefix of the names of the IR its declarations have, which the emitted code shows as runtime support: <c>JdkRuntime_java_util_zip_</c>.</summary>
    public string Prefix => "JdkRuntime_" + this.Name[..(this.Name.LastIndexOf('.') + 1)].Replace('.', '_');

  }

  /// <summary>The classes the imports of the files name, with the ones they need, each once, in the order they are first needed.</summary>
  /// <param name="files">The parsed files of the program.</param>
  /// <returns>The classes.</returns>
  public static IReadOnlyList<Prelude> Used(IEnumerable<KFile> files) {
    var used = new List<Prelude>();
    var seen = new HashSet<string>(StringComparer.Ordinal);
    void Add(string name) {
      if (!seen.Add(name))
        return;

      var (path, needs) = _classes[name];
      used.Add(new(name, name[(name.LastIndexOf('.') + 1)..], "<runtime>/" + path));
      foreach (var needed in needs)
        Add(needed);
    }

    foreach (var import in files.SelectMany(file => file.Imports)) {
      if (_classes.ContainsKey(import))
        Add(import);
      else if (import.EndsWith(".*", StringComparison.Ordinal))
        foreach (var name in _classes.Keys.Where(name => name[..name.LastIndexOf('.')] == import[..^2]).Order(StringComparer.Ordinal))
          Add(name);
    }

    return used;
  }

  /// <summary>The text of a class's Kotlin source.</summary>
  public static string Text(Prelude prelude) {
    // The resource is named after the path, with the separator of the system it was built on.
    var wanted = "Polypiler.Core.Frontends.Kotlin.Runtime/" + _classes[prelude.Name].Path;
    var assembly = typeof(KotlinRuntime).Assembly;
    using var stream = assembly.GetManifestResourceStream(assembly.GetManifestResourceNames().Single(name => name.Replace('\\', '/') == wanted))!;
    using var reader = new StreamReader(stream);
    return reader.ReadToEnd();
  }

}
