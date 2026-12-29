using System;
using System.Collections.Generic;
using System.Globalization;
using System.IO;
using System.Linq;
using System.Text.RegularExpressions;
using Polypiler.Core.Frontends.C;
using Polypiler.Prototype.Testing;

namespace Polypiler.Tests.Frontends.C;

/// <summary>A verdict of clang on a fixture: accepted, or refused at the place of its first error.</summary>
/// <param name="File">The fixture's file name.</param>
/// <param name="Accepted">Whether clang accepts it.</param>
/// <param name="Line">The line of the first error.</param>
/// <param name="Column">The column of the first error.</param>
/// <param name="Code">The frontend's code of the refusal; empty in a recorded verdict.</param>
internal sealed record ClangVerdict(string File, bool Accepted, int Line, int Column, string Code) {

  /// <inheritdoc/>
  public override string ToString() => this.Accepted ? $"{this.File} accepted" : $"{this.File} refused {this.Line}:{this.Column}";

}

/// <summary>
/// The C syntax fixtures of <c>tests/fixtures/c/syntax</c> and clang's recorded verdicts on them
/// (<c>tests/fixtures/c/clang-verdicts.txt</c>), which the grammar is held against.
/// </summary>
internal static class CFixture {

  /// <summary>The folder of the C fixtures.</summary>
  public static string Directory { get; } = Path.Combine(PrototypeFixture.RepositoryRoot, "tests", "fixtures", "c");

  /// <summary>The folder of the syntax fixtures.</summary>
  public static string Syntax { get; } = Path.Combine(Directory, "syntax");

  /// <summary>
  /// The C the grammar does not read, by file name, with the construct the refusal names: clang accepts
  /// it with a warning, or refuses it in C17 on the line the frontend names it - a C23 spelling, GNU's
  /// <c>_Complex</c>, a directive other than <c>#include</c>, <c>#pragma</c> and <c>#line</c>, a header
  /// the standard does not name, K&amp;R.
  /// </summary>
  public static IReadOnlyDictionary<string, string> OutsideSubset { get; } = new Dictionary<string, string>(StringComparer.Ordinal) {
    ["C23Alignas.c"] = "'alignas' (C23)",
    ["C23Attribute.c"] = "an attribute specifier sequence (C23)",
    ["C23Binary.c"] = "a binary integer constant (C23)",
    ["C23BitInt.c"] = "'_BitInt' (C23)",
    ["C23Bool.c"] = "'bool' (C23)",
    ["C23Constexpr.c"] = "'constexpr' (C23)",
    ["C23DigitSeparator.c"] = "a digit separator (C23)",
    ["C23LabelAtEnd.c"] = "a label at the end of a compound statement (C23)",
    ["C23LabelDeclaration.c"] = "a label before a declaration (C23)",
    ["C23Nullptr.c"] = "'nullptr' (C23)",
    ["C23StaticAssert.c"] = "'static_assert' (C23)",
    ["C23ThreadLocal.c"] = "'thread_local' (C23)",
    ["C23True.c"] = "'true' (C23)",
    ["C23Typeof.c"] = "'typeof' (C23)",
    ["C23Utf8Char.c"] = "a UTF-8 character constant (C23)",
    ["Complex.c"] = "'_Complex'",
    ["Conditional.c"] = "the preprocessor directive '#if'",
    ["Define.c"] = "the preprocessor directive '#define'",
    ["Imaginary.c"] = "'_Imaginary'",
    ["KAndR.c"] = "a function declarator with an identifier list (K&R)",
    ["LocalInclude.c"] = "the header \"Empty.c\", which is no standard header",
    ["UniversalCharacterName.c"] = "an identifier with a universal character name"
  };

  /// <summary>The recorded verdicts.</summary>
  public static IReadOnlyList<ClangVerdict> Verdicts { get; } = File.ReadAllLines(Path.Combine(Directory, "clang-verdicts.txt"))
    .Where(line => line.Length > 0 && line[0] != '#')
    .Select(Verdict)
    .ToList();

  private static ClangVerdict Verdict(string line) {
    var parts = line.Split(' ', 4);
    if (parts[1] == "accepted")
      return new(parts[0], true, 0, 0, "");

    var place = parts[2].Split(':');
    return new(parts[0], false, int.Parse(place[0], CultureInfo.InvariantCulture), int.Parse(place[1], CultureInfo.InvariantCulture), "");
  }

  /// <summary>The small sources of <c>tests/fixtures/c/snippets.txt</c>, clang's verdict on each, and the construct the frontend names where it is outside the subset.</summary>
  public static IReadOnlyList<(string Source, string Verdict, string? Outside)> Snippets { get; } = File.ReadAllLines(Path.Combine(Directory, "snippets.txt"))
    .Where(line => line.Length > 0 && line[0] != '#')
    .Select(line => line.Split('\t'))
    .Select(columns => (Unescape(columns[1]), columns[0], columns.Length > 2 ? columns[2]["outside ".Length..] : null))
    .ToList();

  /// <summary>A snippet's source from its line: <c>\\</c>, <c>\n</c>, <c>\r</c>, <c>\t</c> and <c>\0</c> escaped.</summary>
  public static string Unescape(string text)
    => Regex.Replace(text, @"\\(.)", match => match.Groups[1].Value switch { "n" => "\n", "r" => "\r", "t" => "\t", "0" => "\0", var other => other });

  /// <summary>The frontend's verdict on a fixture in the form of the recording: accepted, or refused at the place of its diagnostic.</summary>
  public static (ClangVerdict Verdict, string Message) Decide(string file) {
    var result = CFrontend.Parse(file, File.ReadAllText(Path.Combine(Syntax, file)));
    if (result.Tree is not null)
      return (new(file, true, 0, 0, ""), "");

    var diagnostic = result.Diagnostics.Single();
    return (new(file, false, diagnostic.Line, diagnostic.Column, diagnostic.Code), diagnostic.Message);
  }

}
