using System;
using System.Collections.Generic;
using System.Linq;

namespace Polypiler.Core.Frontends.CSharp;

/// <summary>The files of an import as a set (#4568): their order says nothing, and no path is there twice.</summary>
internal static class SourceFiles {

  /// <summary>The path of <see cref="Global"/>, which no file has.</summary>
  private const string ImplicitPath = "<implicit usings>";

  /// <summary>
  /// The usings the .NET 10 SDK writes to <c>GlobalUsings.g.cs</c> for <c>Microsoft.NET.Sdk</c>
  /// (<c>Microsoft.NET.Sdk.CSharp.props</c>).
  /// </summary>
  public static IReadOnlyList<string> SdkUsings { get; } = ["System", "System.Collections.Generic", "System.IO", "System.Linq", "System.Net.Http", "System.Threading", "System.Threading.Tasks"];

  /// <summary>The usings the options give every file, as they follow <c>global using</c>.</summary>
  /// <param name="options">What the project says.</param>
  public static IReadOnlyList<string> Usings(CSharpImportOptions options)
    => [.. (options.ImplicitUsings ? SdkUsings.Select(space => $"global::{space}") : []).Concat(options.Usings).Distinct(StringComparer.Ordinal)];

  /// <summary>A file of usings for all the others.</summary>
  /// <param name="usings">What to use.</param>
  public static CSharpSource Global(IReadOnlyList<string> usings) => new(ImplicitPath, string.Concat(usings.Select(used => $"global using {used};\n")));

  /// <summary>The files in the ordinal order of their paths, in which <c>\</c> and <c>/</c> are one character on every system.</summary>
  /// <param name="files">The files, in any order.</param>
  public static IReadOnlyList<CSharpSource> Sorted(IReadOnlyList<CSharpSource> files) => [.. files.OrderBy(Key, StringComparer.Ordinal)];

  /// <summary>What keeps the files from being a set: there is none, or a path is there twice.</summary>
  /// <param name="files">The files, in the order of <see cref="Sorted"/>.</param>
  public static IReadOnlyList<Diagnostic> Problems(IReadOnlyList<CSharpSource> files) => files.Count == 0
    ? [CSharpFrontend.SourceSetDescriptor.At("no C# file is given")]
    : [.. files.GroupBy(Key, StringComparer.Ordinal).Where(same => same.Count() > 1).Select(same => CSharpFrontend.SourceSetDescriptor.At($"the C# file '{same.First().Path}' is given {same.Count()} times", same.First().Path))];

  private static string Key(CSharpSource file) => file.Path.Replace('\\', '/');

}
