using System;
using System.Collections.Generic;
using System.Globalization;
using System.Linq;
using System.Text;

namespace Polypiler.Core.BinaryFormats.CbmBasic;

/// <summary>
/// The listing of a program (#1008): one line per program line, the decimal line number, one blank, then
/// the detokenized content with no blank added or removed, each line ended by <c>\n</c>.
/// </summary>
public static class CbmBasicListing {

  /// <summary>Lists a program.</summary>
  /// <param name="program">The program.</param>
  /// <param name="dialect">The dialect its content is tokenized in.</param>
  /// <param name="sink">Receives the errors of the lines.</param>
  /// <returns>The listing.</returns>
  public static string ToText(CbmBasicProgram program, ITokenizedBasicDialect dialect, IDiagnosticSink sink) {
    ArgumentNullException.ThrowIfNull(program);
    ArgumentNullException.ThrowIfNull(dialect);
    ArgumentNullException.ThrowIfNull(sink);
    var text = new StringBuilder();
    foreach (var line in program.Lines)
      text.Append(line.Number.ToString(CultureInfo.InvariantCulture)).Append(' ').AppendJoin("", dialect.Detokenize(line.Content.Span, line.Number, sink).Select(token => token.Text)).Append('\n');
    return text.ToString();
  }

  /// <summary>Tokenizes a listing: every line that is not empty is a line number, an optional blank and the statement text.</summary>
  /// <param name="listing">The listing, lines separated by <c>\n</c> or <c>\r\n</c>.</param>
  /// <param name="dialect">The dialect to tokenize in.</param>
  /// <param name="sink">Receives the errors; a line without a valid line number is left out.</param>
  /// <returns>The lines, in the order of the listing.</returns>
  public static IReadOnlyList<(ushort Number, byte[] Content)> FromText(string listing, ITokenizedBasicDialect dialect, IDiagnosticSink sink) {
    ArgumentNullException.ThrowIfNull(listing);
    ArgumentNullException.ThrowIfNull(dialect);
    ArgumentNullException.ThrowIfNull(sink);
    var lines = new List<(ushort, byte[])>();
    var texts = listing.Split('\n');
    for (var index = 0; index < texts.Length; ++index) {
      var text = texts[index].TrimEnd('\r');
      if (text.Length == 0)
        continue;

      var digits = text.TakeWhile(char.IsAsciiDigit).Count();
      var number = digits is > 0 and <= 5 ? int.Parse(text.AsSpan(0, digits), CultureInfo.InvariantCulture) : -1;
      if (number is < 0 or > CbmBasicPrgLoader.MaxLineNumber) {
        sink.Report(Diagnostic.Create(CbmBasicDiagnostics.ListingLineNumber, null, index + 1));
        continue;
      }

      var statement = text[digits..];
      lines.Add(((ushort)number, dialect.Tokenize(statement.StartsWith(' ') ? statement[1..] : statement, (ushort)number, sink)));
    }

    return lines;
  }

}
