using System;
using System.Collections.Generic;
using System.Globalization;
using System.Linq;

namespace Polypiler.Core.Frontends.CSharp;

/// <summary>
/// A target framework and what the .NET 10 SDK derives from its name: the symbols it defines
/// (<c>Microsoft.NET.Sdk.BeforeCommon.targets</c>) and the language version it gives a project that names
/// none (<c>Microsoft.CSharp.Core.targets</c>).
/// </summary>
internal sealed class ProjectFramework {

  private static readonly string[] _net = ["5.0", "6.0", "7.0", "8.0", "9.0", "10.0"];
  private static readonly string[] _core = ["1.0", "1.1", "2.0", "2.1", "2.2", "3.0", "3.1"];
  private static readonly string[] _standard = ["1.0", "1.1", "1.2", "1.3", "1.4", "1.5", "1.6", "2.0", "2.1"];
  private static readonly string[] _framework = ["20", "30", "35", "40", "45", "451", "452", "46", "461", "462", "47", "471", "472", "48", "481"];

  private ProjectFramework(string name, string identifier, int rank, string languageVersion, IReadOnlyList<string> symbols)
    => (this.Name, this.Identifier, this.Rank, this.LanguageVersion, this.Symbols) = (name, identifier, rank, languageVersion, symbols);

  /// <summary>The name as the project writes it, <c>net10.0</c>.</summary>
  public string Name { get; }

  /// <summary>The value of <c>TargetFrameworkIdentifier</c>, <c>.NETCoreApp</c>.</summary>
  public string Identifier { get; }

  /// <summary>How near the framework is to .NET 10, which the import reads every source as; the highest is taken of several.</summary>
  public int Rank { get; }

  /// <summary>The C# version of a project that names none.</summary>
  public string LanguageVersion { get; }

  /// <summary>The preprocessor symbols the SDK defines for it.</summary>
  public IReadOnlyList<string> Symbols { get; }

  /// <summary>The framework of a name.</summary>
  /// <param name="name">The name.</param>
  /// <returns>The framework, or <see langword="null"/> for one this reader does not know, such as one with a platform.</returns>
  public static ProjectFramework? Of(string name) {
    var key = name.Trim().ToLowerInvariant();
    foreach (var (prefix, versions, make) in new (string, string[], Func<int, ProjectFramework>)[] {
      ("netstandard", _standard, index => new(key, ".NETStandard", 200 + index, _standard[index] == "2.1" ? "8.0" : "7.3", ["NETSTANDARD", Symbol("NETSTANDARD", _standard[index]), .. UpTo("NETSTANDARD", _standard, index)])),
      ("netcoreapp", _core, index => new(key, ".NETCoreApp", 300 + index, index > 4 ? "8.0" : "7.3", ["NETCOREAPP", Symbol("NETCOREAPP", _core[index]), .. UpTo("NETCOREAPP", _core, index)])),
      ("net", _net, index => new(key, ".NETCoreApp", 400 + index, (9 + index).ToString(CultureInfo.InvariantCulture) + ".0", ["NET", Symbol("NET", _net[index]), "NETCOREAPP", .. UpTo("NET", _net, index), .. UpTo("NETCOREAPP", _core, _core.Length - 1)])),
      ("net", _framework, index => new(key, ".NETFramework", 100 + index, "7.3", ["NETFRAMEWORK", "NET" + _framework[index], .. UpTo("NET", _framework, index)]))
    })
      if (key.StartsWith(prefix, StringComparison.Ordinal) && Array.IndexOf(versions, key[prefix.Length..]) is >= 0 and var found)
        return make(found);

    return null;
  }

  private static string Symbol(string name, string version) => name + version.Replace('.', '_');

  private static IEnumerable<string> UpTo(string name, string[] versions, int last) => versions.Take(last + 1).Select(version => Symbol(name, version) + "_OR_GREATER");

}
