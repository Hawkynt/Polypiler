using System;
using System.Collections.Generic;
using System.Collections.Immutable;
using System.IO;
using System.Linq;
using System.Threading;
using Microsoft.CodeAnalysis;
using Microsoft.CodeAnalysis.CSharp;
using Microsoft.CodeAnalysis.Diagnostics;
using Microsoft.CodeAnalysis.Text;
using NUnit.Framework;
using Polypiler.Core.Syntax.Generator;

namespace Polypiler.Tests.Tooling.Grammar;

/// <summary>
/// The build step of #1691: the source generator run by Roslyn's driver on additional files, as the
/// compiler runs it when a frontend builds - the sources it adds, the base grammars it only reads and
/// the grammar errors it reports as <c>PLYG001</c> at their file, line and column.
/// </summary>
[TestFixture]
public sealed class GrammarSourceGeneratorTests {

  private const string Header = """
    @class P
    @namespace "N"
    @token_type "Token<Kind>"
    @token_kind Kind
    @tokens '''
    NAME Name
    ENDMARKER End
    '''

    """;

  /// <summary>The line of the first rule after <see cref="Header"/>.</summary>
  private const int FirstRuleLine = 9;

  private sealed class File(string path, string? text) : AdditionalText {
    public override string Path { get; } = path;
    public override SourceText? GetText(CancellationToken cancellationToken = default) => text is null ? null : SourceText.From(text);
  }

  private sealed class Options(IReadOnlyDictionary<string, string> values) : AnalyzerConfigOptions {
    public override bool TryGetValue(string key, out string value) {
      var found = values.TryGetValue(key, out var text);
      value = text ?? "";
      return found;
    }
  }

  private sealed class Provider(IReadOnlyDictionary<string, Options> byPath) : AnalyzerConfigOptionsProvider {
    private static readonly Options _none = new(new Dictionary<string, string>());
    public override AnalyzerConfigOptions GlobalOptions => _none;
    public override AnalyzerConfigOptions GetOptions(SyntaxTree tree) => _none;
    public override AnalyzerConfigOptions GetOptions(AdditionalText textFile) => byPath.TryGetValue(textFile.Path, out var options) ? options : _none;
  }

  private static string Full(string name) => Path.GetFullPath(Path.Combine("grammars", name));

  /// <summary>Runs the generator on files given by name; a name ending in <c>!base</c> carries <c>PolypilerGrammar="base"</c>.</summary>
  private static GeneratorDriverRunResult Run(params (string Name, string? Text)[] files) {
    var texts = new List<AdditionalText>();
    var options = new Dictionary<string, Options>(StringComparer.Ordinal);
    foreach (var (name, text) in files) {
      var isBase = name.EndsWith("!base", StringComparison.Ordinal);
      var path = Full(isBase ? name[..^5] : name);
      texts.Add(new File(path, text));
      if (isBase)
        options[path] = new(new Dictionary<string, string> { [GrammarSourceGenerator.RoleMetadata] = "base" });
    }

    var driver = CSharpGeneratorDriver.Create([new GrammarSourceGenerator().AsSourceGenerator()], texts, CSharpParseOptions.Default, new Provider(options));
    return driver.RunGenerators(CSharpCompilation.Create("G")).GetRunResult();
  }

  private static string Expected(string name, string text) => GrammarGenerator.Generate(Full(name), _ => text)[0].Text;

  private static string Place(Diagnostic diagnostic) {
    var span = diagnostic.Location.GetLineSpan();
    return $"{Path.GetFileName(span.Path)}({span.StartLinePosition.Line + 1},{span.StartLinePosition.Character + 1})";
  }

  private static string[] Errors(GeneratorDriverRunResult result) => [.. result.Diagnostics.Select(diagnostic => {
    Assert.That((diagnostic.Id, diagnostic.Severity), Is.EqualTo(("PLYG001", DiagnosticSeverity.Error)));
    return $"{Place(diagnostic)}: {diagnostic.GetMessage(System.Globalization.CultureInfo.InvariantCulture)}";
  })];

  /// <summary>Test design 1: one grammar gives one source, the emitter's text in UTF-8 without a byte order mark, named as its file was.</summary>
  [Test]
  public void AGrammar_GivesItsParser() {
    var text = Header + "start: NAME $\n";
    var result = Run(("a.pgram", text));
    var source = result.Results.Single().GeneratedSources.Single();
    Assert.That((source.HintName, result.Diagnostics.Length), Is.EqualTo(("P.g.cs", 0)));
    Assert.That(source.SourceText.ToString(), Is.EqualTo(Expected("a.pgram", text)));
    Assert.That(source.SourceText.Encoding!.GetPreamble(), Is.Empty);
  }

  /// <summary>Test design 2: an overlay reads its base, which is listed only as a base and generates nothing of its own.</summary>
  [Test]
  public void AnOverlay_ReadsItsBase() {
    var basis = Header.Replace("@class P", "@class Base", StringComparison.Ordinal) + "start: NAME $\n";
    const string overlay = "@extends \"base.pgram\"\n@class Over\n@replace start: NAME NAME $\n";
    var result = Run(("base.pgram!base", basis), ("over.pgram", overlay));
    Assert.That(result.Results.Single().GeneratedSources.Select(source => source.HintName), Is.EqualTo(new[] { "Over.g.cs" }));
    Assert.That(result.Diagnostics, Is.Empty);

    var both = Run(("base.pgram", basis), ("over.pgram", overlay));
    Assert.That(both.Results.Single().GeneratedSources.Select(source => source.HintName), Is.EquivalentTo(new[] { "Base.g.cs", "Over.g.cs" }));
  }

  /// <summary>Test design 3: a grammar with <c>@guards generate</c> gives a parser per <c>@profile_output</c>.</summary>
  [Test]
  public void ProfileOutputs_GiveAParserEach() {
    var text = Header + "@axis version\n@guards generate\n@profile_output \"Old version=3.9\"\n@profile_output \"New version=3.10\"\n"
      + "start: | @version >= 3.10 NAME NAME $ | NAME $\n";
    var result = Run(("a.pgram", text));
    Assert.That(result.Results.Single().GeneratedSources.Select(source => source.HintName), Is.EquivalentTo(new[] { "Old.g.cs", "New.g.cs" }));
  }

  /// <summary>Test design 6 and 7: a grammar without <c>@class</c>, another file, an unreadable grammar and a base alone give nothing.</summary>
  [Test]
  public void WhatDoesNotGenerate_GivesNothing() {
    var result = Run(("inspect.pgram", "start: NAME $\n"), ("notes.txt", Header), ("lost.pgram", null), ("only.pgram!base", Header + "start: NAME $\n"));
    Assert.That((result.Results.Single().GeneratedSources.Length, result.Diagnostics.Length), Is.EqualTo((0, 0)));
  }

  /// <summary>Test design 4 and the scenario: an undefined rule is an error at its alternative's line, at the line's first character.</summary>
  [Test]
  public void AnUndefinedRule_IsAnErrorAtItsLine() {
    var result = Run(("a.pgram", Header + "start: NAME $\n  | nope\n"));
    Assert.That(result.Results.Single().GeneratedSources, Is.Empty);
    Assert.That(Errors(result), Is.EqualTo(new[] { $"a.pgram({FirstRuleLine + 1},3): undefined rule 'nope' at line {FirstRuleLine + 1}" }));
  }

  /// <summary>Several problems are an error each; a problem of the reader is at the token's column.</summary>
  [Test]
  public void Problems_AreAnErrorEach_AtTheirColumn() {
    var several = Run(("a.pgram", Header + "start: x $\nother: y\n"));
    Assert.That(Errors(several), Is.EqualTo(new[] {
      $"a.pgram({FirstRuleLine},1): undefined rule 'x' at line {FirstRuleLine}",
      $"a.pgram({FirstRuleLine + 1},1): undefined rule 'y' at line {FirstRuleLine + 1}"
    }));

    var reader = Run(("a.pgram", Header + "start (x): NAME\n"));
    Assert.That(Errors(reader), Is.EqualTo(new[] { $"a.pgram({FirstRuleLine},8): expected 'memo', found 'x'" }));
  }

  /// <summary>
  /// Test design 5: a base that is not listed is an error at the overlay's first line; a problem of the
  /// base is placed in the base; a problem without a line is at line 1; a line past the overlay's end is
  /// its last line.
  /// </summary>
  [Test]
  public void ProblemsElsewhere_ArePlacedWhereTheyCanBe() {
    Assert.That(Errors(Run(("over.pgram", "@extends \"base.pgram\"\n@class Over\n"))),
      Is.EqualTo(new[] { "over.pgram(1,1): base.pgram: cannot be read: it is not among the AdditionalFiles of the project" }));
    Assert.That(Errors(Run(("base.pgram!base", "start (x): NAME\n"), ("over.pgram", "@extends \"base.pgram\"\n@class Over\n"))),
      Is.EqualTo(new[] { "base.pgram(1,8): expected 'memo', found 'x'" }));
    Assert.That(Errors(Run(("a.pgram", "@class P\nstart: NAME $\n"))),
      Is.EqualTo(new[] { "a.pgram(1,1): the grammar names no token type: @token_type" }));
    Assert.That(Errors(Run(("a.pgram", Header + "@profile_output \"\"\nstart: NAME $\n"))),
      Is.EqualTo(new[] { "a.pgram(1,1): @profile_output is empty" }));
    Assert.That(Errors(Run(("base.pgram!base", Header + "\n\n\nstart: NAME $\nother: nope\n"), ("over.pgram", "@extends \"base.pgram\"\n@class Over\n"))),
      Is.EqualTo(new[] { $"over.pgram(3,1): undefined rule 'nope' at line {FirstRuleLine + 4}" }));
  }

  /// <summary>The pure function behind the build step refuses no input list.</summary>
  [Test]
  public void Generate_NeedsItsInputs() => Assert.Throws<ArgumentNullException>(() => GrammarSourceGenerator.Generate(null!));

}
