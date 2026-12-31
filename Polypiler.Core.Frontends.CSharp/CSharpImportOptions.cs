using System.Collections.Generic;

namespace Polypiler.Core.Frontends.CSharp;

/// <summary>What the project of the files says about their compilation, for an import of a set of files (#4568).</summary>
public sealed record CSharpImportOptions {

  /// <summary>
  /// Whether arithmetic outside any <c>checked</c> or <c>unchecked</c> traps on overflow, as the
  /// compiler option <c>CheckForOverflowUnderflow</c> makes it.
  /// </summary>
  public bool CheckedByDefault { get; init; }

  /// <summary>
  /// Whether every file has the usings the .NET 10 SDK adds to a project of <c>Microsoft.NET.Sdk</c> with
  /// <c>ImplicitUsings</c>: <c>System</c>, <c>System.Collections.Generic</c>, <c>System.IO</c>,
  /// <c>System.Linq</c>, <c>System.Net.Http</c>, <c>System.Threading</c> and <c>System.Threading.Tasks</c>.
  /// </summary>
  public bool ImplicitUsings { get; init; }

  /// <summary>The instantiations of public generic methods to lower besides those the module uses.</summary>
  public IReadOnlyList<CSharpInstantiation> Instantiations { get; init; } = [];

}
