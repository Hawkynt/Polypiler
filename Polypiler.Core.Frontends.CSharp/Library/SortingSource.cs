using System;
using System.Collections.Generic;
using System.IO;
using System.Linq;

namespace Polypiler.Core.Frontends.CSharp;

/// <summary>The C# source of the sorts (#3937), <c>Library/Sorting.cs</c>, which is imported beside a source that may sort.</summary>
internal static class SortingSource {

  /// <summary>The name of the class in metadata.</summary>
  public const string ClassName = "Polypiler.Library.Sorting";

  private static readonly Lazy<CSharpSource> _source = new(() => {
    using var reader = new StreamReader(typeof(SortingSource).Assembly.GetManifestResourceStream($"{ClassName}.cs")!);
    return new($"{ClassName}.cs", reader.ReadToEnd());
  });

  /// <summary>The files of an import, with the sorts behind them where one of them may call a sort of .NET.</summary>
  /// <param name="files">The files of the source.</param>
  /// <returns>The files to compile.</returns>
  public static IReadOnlyList<CSharpSource> Beside(IReadOnlyList<CSharpSource> files)
    => files.Any(file => file.Text.Contains("Sort", StringComparison.Ordinal)) ? [.. files, _source.Value] : files;

}
