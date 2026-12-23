using System;
using System.Collections.Generic;
using System.Collections.Immutable;
using System.IO;
using System.Linq;
using System.Text;
using System.Text.RegularExpressions;
using System.Threading;
using Microsoft.CodeAnalysis;
using Microsoft.CodeAnalysis.Diagnostics;
using Microsoft.CodeAnalysis.Text;
using Polypiler.Core.Syntax.Generator.Lr;

namespace Polypiler.Core.Syntax.Generator;

/// <summary>One grammar file the project lists: its full path, text and whether it is only a base.</summary>
/// <param name="Path">The full path.</param>
/// <param name="Text">The text, or null where it cannot be read.</param>
/// <param name="IsBase">Whether the file is listed only for the <c>@extends</c> of another grammar.</param>
public sealed record GrammarInput(string Path, string? Text, bool IsBase);

/// <summary>One problem of a grammar as the build reports it.</summary>
/// <param name="Path">The grammar file it is in.</param>
/// <param name="Line">The 1-based line.</param>
/// <param name="Column">The 1-based column.</param>
/// <param name="Message">The problem.</param>
public sealed record GrammarProblem(string Path, int Line, int Column, string Message);

/// <summary>What generating a project's grammars gives: the sources by hint name and the problems.</summary>
/// <param name="Sources">The generated sources, by the file name the parser would have had beside its grammar.</param>
/// <param name="Problems">The problems, each a build error.</param>
public sealed record GrammarBuild(IReadOnlyList<KeyValuePair<string, string>> Sources, IReadOnlyList<GrammarProblem> Problems);

/// <summary>
/// The build step of ADR 1000: every <c>.pgram</c> among a project's <c>AdditionalFiles</c> that declares
/// <c>@class</c>, and every LR grammar (<c>.y</c>, ADR 1001) that declares <c>%define api.parser.class</c>,
/// becomes its parser when the project compiles, as <c>polypiler-tooling grammar generate</c> would write it. A file with the item metadata <c>PolypilerGrammar="base"</c> is read only as the base
/// of another grammar's <c>@extends</c>. A grammar error is the build error <c>PLYG001</c> at its file,
/// line and column.
/// </summary>
[Generator(LanguageNames.CSharp)]
public sealed class GrammarSourceGenerator : IIncrementalGenerator {

  /// <summary>The item metadata that marks a grammar listed only as a base.</summary>
  public const string RoleMetadata = "build_metadata.AdditionalFiles.PolypilerGrammar";

  /// <summary>The build error of a grammar problem.</summary>
  public static readonly DiagnosticDescriptor GrammarError = new("PLYG001", "grammar error", "{0}", "Polypiler.Grammar", DiagnosticSeverity.Error, true);

  private static readonly Regex _placed = new(@"^(?<file>[^:\n]+\.(?:pgram|y)):(?: line )?(?<line>\d+): (?<message>.*)$", RegexOptions.CultureInvariant);
  private static readonly Regex _named = new(@"^(?<file>[^:\n]+\.(?:pgram|y)): (?<message>.*)$", RegexOptions.CultureInvariant);
  private static readonly Regex _atLine = new(@"\bat line (?<line>\d+)\b", RegexOptions.CultureInvariant);
  private static readonly Encoding _utf8 = new UTF8Encoding(false);

  /// <inheritdoc/>
  public void Initialize(IncrementalGeneratorInitializationContext context) {
    var grammars = context.AdditionalTextsProvider
      .Where(file => file.Path.EndsWith(".pgram", StringComparison.OrdinalIgnoreCase) || LrGenerator.IsLrGrammar(file.Path))
      .Combine(context.AnalyzerConfigOptionsProvider)
      .Select((pair, cancellation) => Input(pair.Left, pair.Right, cancellation))
      .Collect();
    context.RegisterSourceOutput(grammars, Emit);
  }

  private static GrammarInput Input(AdditionalText file, AnalyzerConfigOptionsProvider options, CancellationToken cancellation) {
    var role = options.GetOptions(file).TryGetValue(RoleMetadata, out var value) ? value : null;
    return new(Path.GetFullPath(file.Path), file.GetText(cancellation)?.ToString(), string.Equals(role, "base", StringComparison.OrdinalIgnoreCase));
  }

  private static void Emit(SourceProductionContext context, ImmutableArray<GrammarInput> inputs) {
    var build = Generate(inputs);
    foreach (var source in build.Sources)
      context.AddSource(source.Key, SourceText.From(source.Value, _utf8));

    var texts = inputs.ToDictionary(input => input.Path, input => input.Text ?? "", StringComparer.Ordinal);
    foreach (var problem in build.Problems)
      context.ReportDiagnostic(Diagnostic.Create(GrammarError, Locate(problem, texts[problem.Path]), problem.Message));
  }

  private static Location Locate(GrammarProblem problem, string text) {
    var source = SourceText.From(text);
    var line = Math.Min(problem.Line, source.Lines.Count) - 1;
    var span = source.Lines[line].Span;
    var start = Math.Min(span.Start + problem.Column - 1, span.End);
    var position = new LinePosition(line, start - span.Start);
    return Location.Create(problem.Path, TextSpan.FromBounds(start, span.End), new LinePositionSpan(position, new LinePosition(line, span.End - span.Start)));
  }

  /// <summary>Generates the parsers of the grammars a project lists; what the build adds and reports.</summary>
  /// <param name="inputs">The grammar files the project lists.</param>
  public static GrammarBuild Generate(IReadOnlyList<GrammarInput> inputs) {
    ArgumentNullException.ThrowIfNull(inputs);
    var byPath = inputs.ToDictionary(input => input.Path, input => input, StringComparer.Ordinal);
    var sources = new List<KeyValuePair<string, string>>();
    var problems = new List<GrammarProblem>();
    foreach (var input in inputs.OrderBy(input => input.Path, StringComparer.Ordinal)) {
      var lr = LrGenerator.IsLrGrammar(input.Path);
      if (input.IsBase || input.Text is null || !(lr ? LrGenerator.IsGenerated(input.Text) : GrammarGenerator.IsGenerated(input.Text)))
        continue;

      string Read(string path) => byPath.TryGetValue(path, out var file) && file.Text is not null
        ? file.Text
        : throw new FileNotFoundException("it is not among the AdditionalFiles of the project", path);

      try {
        foreach (var parser in lr ? [LrGenerator.Generate(input.Path, Read)] : GrammarGenerator.Generate(input.Path, Read))
          sources.Add(new(Path.GetFileName(parser.Path), parser.Text));
      } catch (GrammarException exception) {
        problems.AddRange(Problems(input, exception, byPath));
      }
    }

    return new(sources, problems);
  }

  private static IEnumerable<GrammarProblem> Problems(GrammarInput input, GrammarException exception, Dictionary<string, GrammarInput> byPath) {
    var lines = exception.Message.Split('\n');
    foreach (var text in lines) {
      var path = input.Path;
      var line = 1;
      var message = text;
      var placed = _placed.Match(text);
      var named = _named.Match(text);
      if (placed.Success) {
        path = Find(input.Path, placed.Groups["file"].Value, byPath);
        line = int.Parse(placed.Groups["line"].Value, System.Globalization.CultureInfo.InvariantCulture);
        message = placed.Groups["message"].Value;
      } else if (named.Success) {
        var name = named.Groups["file"].Value;
        path = Find(input.Path, name, byPath);
        message = string.Equals(Path.GetFileName(path), name, StringComparison.Ordinal) ? named.Groups["message"].Value : text;
        var at = _atLine.Match(message);
        if (at.Success)
          line = int.Parse(at.Groups["line"].Value, System.Globalization.CultureInfo.InvariantCulture);
      }

      var column = lines.Length == 1 && exception.Column > 0 ? exception.Column : FirstColumn(byPath[path].Text!, line);
      yield return new(path, line, column, message);
    }
  }

  /// <summary>The grammar's own file where the message names it, else the base of that name, else (a base that is not listed) the grammar.</summary>
  private static string Find(string grammar, string name, Dictionary<string, GrammarInput> byPath)
    => string.Equals(Path.GetFileName(grammar), name, StringComparison.Ordinal)
      ? grammar
      : byPath.Keys.Where(path => string.Equals(Path.GetFileName(path), name, StringComparison.Ordinal)).OrderBy(path => path, StringComparer.Ordinal).FirstOrDefault() ?? grammar;

  /// <summary>
  /// The column of the line's first character that is no white space. A checker problem names the
  /// line of a rule in the merged grammar, which for a rule of a base can lie past the overlay's end:
  /// the place is then the overlay's last line.
  /// </summary>
  private static int FirstColumn(string text, int line) {
    var lines = text.Replace("\r\n", "\n").Split('\n');
    var content = lines[Math.Min(line, lines.Length) - 1];
    var column = 0;
    while (column < content.Length && char.IsWhiteSpace(content[column]))
      column++;

    return column + 1;
  }

}
