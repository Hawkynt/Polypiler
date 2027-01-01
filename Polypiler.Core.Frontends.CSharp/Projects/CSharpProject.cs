using System;
using System.Collections.Generic;
using System.IO;
using System.Linq;
using Microsoft.CodeAnalysis.CSharp;

namespace Polypiler.Core.Frontends.CSharp;

/// <summary>A source file of a project.</summary>
/// <param name="Path">Its full path.</param>
/// <param name="Symbols">The preprocessor symbols its project defines.</param>
public sealed record CSharpProjectFile(string Path, IReadOnlyList<string> Symbols);

/// <summary>What reading a project gave: the project, or why it is not read.</summary>
/// <param name="Project">The project, or <see langword="null"/> where it is refused.</param>
/// <param name="Diagnostic">The refusal, or <see langword="null"/>.</param>
public sealed record CSharpProjectResult(CSharpProject? Project, Diagnostic? Diagnostic);

/// <summary>
/// A <c>.csproj</c> with the projects it references (#4570), read as data: neither MSBuild nor anything
/// the files name is run, and no package is restored. What the reader does not know is refused by name
/// where the import depends on it, never left out without a word.
/// </summary>
public sealed class CSharpProject {

  /// <summary>The code for something in a project file the reader does not know.</summary>
  public const string NotUnderstood = "PLY1005";

  /// <summary>The registered diagnostic of <see cref="NotUnderstood"/>, as <c>spec/diagnostics.yaml</c> records it.</summary>
  [Diagnostic]
  public static readonly DiagnosticDescriptor NotUnderstoodDescriptor = new(NotUnderstood, DiagnosticSeverity.Error, ExitCode.UnsupportedConstruct, "{0}", "csharp.project");

  /// <summary>The code for a file a project names and that is not there, or a project without a source file.</summary>
  public const string Missing = "PLY1006";

  /// <summary>The registered diagnostic of <see cref="Missing"/>, as <c>spec/diagnostics.yaml</c> records it.</summary>
  [Diagnostic]
  public static readonly DiagnosticDescriptor MissingDescriptor = new(Missing, DiagnosticSeverity.Error, ExitCode.InvalidSource, "{0}", "csharp.project-files");

  private CSharpProject(IReadOnlyList<ProjectEvaluation> projects) {
    this.ProjectFiles = [.. projects.SelectMany(project => project.Read).Distinct(StringComparer.Ordinal)];
    this.Sources = [.. projects.SelectMany(project => project.Sources.Select(source => new CSharpProjectFile(source, project.Symbols))).DistinctBy(source => source.Path, StringComparer.Ordinal)];
    this.Options = new() {
      CheckedByDefault = projects[0].IsChecked,
      AllowUnsafe = projects.Any(project => project.AllowsUnsafe),
      LanguageVersion = projects[0].LanguageVersion,
      Usings = [.. projects.SelectMany(project => project.Usings).Distinct(StringComparer.Ordinal)],
      Packages = [.. projects.SelectMany(project => project.Packages).Distinct(StringComparer.OrdinalIgnoreCase).Order(StringComparer.OrdinalIgnoreCase)]
    };
  }

  /// <summary>The project files read: the one given, those it references, and the files beside and above them they take properties from.</summary>
  public IReadOnlyList<string> ProjectFiles { get; }

  /// <summary>The source files of all the projects, each once.</summary>
  public IReadOnlyList<CSharpProjectFile> Sources { get; }

  /// <summary>How the projects have their files compiled.</summary>
  public CSharpImportOptions Options { get; }

  /// <summary>Reads a project and every project it references, each once.</summary>
  /// <param name="path">The full path of the project file.</param>
  /// <param name="nameOf">What diagnostics call a file, by its full path.</param>
  /// <returns>The project, or the refusal.</returns>
  /// <exception cref="IOException">A file cannot be read.</exception>
  /// <exception cref="UnauthorizedAccessException">A file may not be read.</exception>
  public static CSharpProjectResult Read(string path, Func<string, string> nameOf) {
    ArgumentNullException.ThrowIfNull(path);
    ArgumentNullException.ThrowIfNull(nameOf);
    try {
      var projects = new List<ProjectEvaluation>();
      var found = new List<string> { Path.GetFullPath(path) };
      for (var index = 0; index < found.Count; ++index) {
        projects.Add(ProjectEvaluation.Of(found[index], nameOf));
        found.AddRange(projects[index].References.Except(found, StringComparer.Ordinal));
      }

      for (var index = 0; index < projects.Count; ++index)
        Check(projects[index], nameOf(found[index]), projects[0], nameOf(found[0]));
      if (projects.TrueForAll(project => project.Sources.Count == 0))
        throw ProjectRefusal.Missing("the project has no C# file", nameOf(found[0]));

      return new(new(projects), null);
    } catch (ProjectRefusal refusal) {
      return new(null, refusal.Diagnostic);
    }
  }

  /// <summary>All the files are one compilation, so what holds for a whole compilation has to be the same in every project.</summary>
  private static void Check(ProjectEvaluation project, string name, ProjectEvaluation first, string firstName) {
    if (!LanguageVersionFacts.TryParse(project.LanguageVersion, out var version))
      throw ProjectRefusal.NotUnderstood($"the language version '{project.LanguageVersion}'", name);

    if (LanguageVersionFacts.TryParse(first.LanguageVersion, out var other) && version.MapSpecifiedToEffectiveVersion() != other.MapSpecifiedToEffectiveVersion())
      throw ProjectRefusal.NotUnderstood($"projects of two language versions, {project.LanguageVersion} and {first.LanguageVersion} in '{firstName}'", name);

    if (project.IsChecked != first.IsChecked)
      throw ProjectRefusal.NotUnderstood($"CheckForOverflowUnderflow, which is not the same in '{firstName}'", name);
  }

}
