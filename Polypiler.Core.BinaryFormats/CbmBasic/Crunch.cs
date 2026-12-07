using System;
using System.Collections.Generic;
using System.Globalization;
using System.Linq;
using System.Text;

namespace Polypiler.Core.BinaryFormats.CbmBasic;

/// <summary>
/// The token codec of a table-driven Commodore BASIC dialect (#1008). Tokenizing follows the ROM's CRUNCH
/// (<c>$A579</c>, Leemon, <i>Mapping the Commodore 64</i>): left to right; inside quotes, after <c>REM</c>
/// and after <c>DATA</c> up to a colon outside quotes every character is copied; elsewhere a blank and the
/// characters <c>0</c>-<c>;</c> are copied, <c>?</c> is <c>PRINT</c>, and at every other position the first
/// keyword of the table, in table order, whose text follows is taken - also inside an identifier, so
/// <c>TOTAL</c> starts with <c>TO</c>. Which of these states the line is in follows the bytes stored, so
/// a byte written as an escape counts as the byte it is.
/// <para>
/// Detokenizing lists the content as the tokenizer reads it back: a byte the tokenizer would read
/// differently as text - letters that spell a keyword, a <c>?</c>, a keyword followed by text that makes
/// another one, a byte that is no token - is written as <c>{$XX}</c>, so the tokens of any content give
/// its bytes back exactly.
/// </para>
/// </summary>
internal static class Crunch {

  /// <summary>The colon, which ends the items of <c>DATA</c>.</summary>
  private const byte Colon = 0x3A;

  /// <summary>The quote, which opens and closes a string.</summary>
  private const byte Quote = 0x22;

  /// <summary>Where in a line the tokenizer is, which decides what it does with the next character.</summary>
  private enum Mode { Statement, String, StringInData, Remark, Data }

  /// <summary>A PETSCII byte of statement text and whether an escape wrote it; an escaped byte is never read as part of a keyword.</summary>
  /// <param name="Value">The byte.</param>
  /// <param name="Escaped">Whether it was written as an escape.</param>
  private readonly record struct Unit(byte Value, bool Escaped);

  /// <summary>A token while it is being listed, with the units the tokenizer reads for it.</summary>
  private sealed record Element(BasicTokenKind Kind, int Offset, int Length, Unit[] Units, string? Keyword = null);

  /// <summary>Tokenizes the statement text of a line.</summary>
  public static byte[] Tokenize(string text, ushort line, CbmBasicTokenTable table, IDiagnosticSink sink) {
    var units = Read(text, line, sink);
    var bytes = new List<byte>(units.Count);
    var mode = Mode.Statement;
    for (var index = 0; index < units.Count;) {
      var (value, keyword) = mode == Mode.Statement ? Crunched(units, index, table) : (units[index].Value, null);
      bytes.Add(value);
      mode = Next(mode, value, table);
      index += keyword?.Text.Length ?? 1;
    }

    return [.. bytes];
  }

  /// <summary>Lists the content of a line.</summary>
  public static IReadOnlyList<BasicToken> Detokenize(ReadOnlySpan<byte> content, ushort line, CbmBasicTokenTable table, IDiagnosticSink sink) {
    var elements = Segment(content, line, table, sink);
    for (var index = elements.Count - 1; index >= 0; --index)
      if (elements[index] is { Kind: BasicTokenKind.Literal or BasicTokenKind.Keyword } element && !ReadsBack(elements, index, table))
        elements[index] = Escape(element.Offset, content[element.Offset]);

    var tokens = new List<BasicToken>(elements.Count);
    foreach (var element in elements) {
      var text = element.Keyword ?? Text(element.Units);
      if (element.Kind == BasicTokenKind.Literal && tokens is [.., { Kind: BasicTokenKind.Literal } last])
        tokens[^1] = last with { Length = last.Length + element.Length, Text = last.Text + text };
      else
        tokens.Add(new(element.Kind, element.Offset, element.Length, text));
    }

    return tokens;
  }

  /// <summary>Reads statement text into PETSCII bytes: escapes, lower-case letters folded to upper case, every other character its code.</summary>
  private static List<Unit> Read(string text, ushort line, IDiagnosticSink sink) {
    var units = new List<Unit>(text.Length);
    for (var index = 0; index < text.Length;) {
      if (text[index] == '{') {
        var end = text.IndexOf('}', index);
        if (end < 0) {
          sink.Report(Diagnostic.Create(CbmBasicDiagnostics.MalformedEscape, null, line, text[index..], "it has no closing brace"));
          break;
        }

        var escape = text[index..(end + 1)];
        if (EscapeValue(escape) is not { } value)
          sink.Report(Diagnostic.Create(CbmBasicDiagnostics.MalformedEscape, null, line, escape, $"expected {{$XX}} with two hexadecimal digits or {CbmBasicTokenTable.Pi}"));
        else if (value == 0)
          sink.Report(Diagnostic.Create(CbmBasicDiagnostics.MalformedEscape, null, line, escape, "a line cannot contain a zero byte"));
        else
          units.Add(new(value, true));
        index = end + 1;
        continue;
      }

      Rune.DecodeFromUtf16(text.AsSpan(index), out var rune, out var length);
      var code = rune.Value is >= 'a' and <= 'z' ? rune.Value - 0x20 : rune.Value;
      if (code is >= 0x20 and <= 0x5F)
        units.Add(new((byte)code, false));
      else
        sink.Report(Diagnostic.Create(CbmBasicDiagnostics.NoPetscii, null, line, rune.Value.ToString("X4", CultureInfo.InvariantCulture)));
      index += length;
    }

    return units;
  }

  /// <summary>The byte of an escape: <c>{$XX}</c> in either case, or <c>{pi}</c>; <see langword="null"/> for anything else.</summary>
  private static byte? EscapeValue(string escape) {
    if (string.Equals(escape, CbmBasicTokenTable.Pi, StringComparison.OrdinalIgnoreCase))
      return 0xFF;

    return escape is ['{', '$', _, _, '}'] && byte.TryParse(escape.AsSpan(2, 2), NumberStyles.AllowHexSpecifier, CultureInfo.InvariantCulture, out var value) ? value : null;
  }

  /// <summary>What the tokenizer stores for the unit at an index outside strings, remarks and data: <c>PRINT</c> for <c>?</c>, a keyword, or the unit's byte.</summary>
  private static (byte Value, BasicKeyword? Keyword) Crunched(IReadOnlyList<Unit> units, int index, CbmBasicTokenTable table) {
    var unit = units[index];
    if (unit.Escaped || unit.Value == ' ' || unit.Value is >= (byte)'0' and <= (byte)';')
      return (unit.Value, null);
    if (unit.Value == '?')
      return (table.Print, null);

    return Match(units, index, table) is { } keyword ? (keyword.Value, keyword) : (unit.Value, null);
  }

  /// <summary>The first keyword in table order whose text the units from an index spell, escaped units spelling nothing.</summary>
  private static BasicKeyword? Match(IReadOnlyList<Unit> units, int index, CbmBasicTokenTable table) {
    foreach (var keyword in table.Keywords) {
      var text = keyword.Text;
      if (text == CbmBasicTokenTable.Pi || text.Length > units.Count - index)
        continue;

      var matches = true;
      for (var offset = 0; offset < text.Length && matches; ++offset)
        matches = units[index + offset] is { Escaped: false } unit && unit.Value == text[offset];
      if (matches)
        return keyword;
    }

    return null;
  }

  /// <summary>The state after a byte was stored in a state.</summary>
  private static Mode Next(Mode mode, byte value, CbmBasicTokenTable table) => mode switch {
    Mode.Statement when value == Quote => Mode.String,
    Mode.Statement when value == table.Remark => Mode.Remark,
    Mode.Statement when value == table.Data => Mode.Data,
    Mode.String when value == Quote => Mode.Statement,
    Mode.StringInData when value == Quote => Mode.Data,
    Mode.Data when value == Quote => Mode.StringInData,
    Mode.Data when value == Colon => Mode.Statement,
    _ => mode
  };

  /// <summary>Splits content into keywords, characters, strings, the remark and data items, as the states of the tokenizer pass over it.</summary>
  private static List<Element> Segment(ReadOnlySpan<byte> content, ushort line, CbmBasicTokenTable table, IDiagnosticSink sink) {
    var elements = new List<Element>();
    var mode = Mode.Statement;
    var start = 0;
    for (var index = 0; index < content.Length; ++index) {
      var value = content[index];
      var next = Next(mode, value, table);
      if (mode == Mode.Statement) {
        if (value == Quote)
          start = index;
        else if (value < 0x80)
          elements.Add(new(Printable(value) ? BasicTokenKind.Literal : BasicTokenKind.Escape, index, 1, [new(value, !Printable(value))]));
        else if (table.Keyword(value) is { } keyword)
          elements.Add(keyword.Text == CbmBasicTokenTable.Pi
            ? new(BasicTokenKind.Keyword, index, 1, [new(value, true)], keyword.Text)
            : new(BasicTokenKind.Keyword, index, 1, [.. keyword.Text.Select(character => new Unit((byte)character, false))], keyword.Text));
        else {
          sink.Report(Diagnostic.Create(CbmBasicDiagnostics.NotAToken, null, line, value.ToString("X2", CultureInfo.InvariantCulture), table.Dialect));
          elements.Add(Escape(index, value));
        }

        if (next is Mode.Remark or Mode.Data)
          start = index + 1;
      } else if ((mode == Mode.String && next == Mode.Statement) || (mode == Mode.Data && next == Mode.Statement)) {
        var end = mode == Mode.String ? index + 1 : index;
        if (end > start)
          elements.Add(Literal(mode == Mode.String ? BasicTokenKind.String : BasicTokenKind.Data, content, start, end));
        if (mode == Mode.Data)
          elements.Add(new(BasicTokenKind.Literal, index, 1, [new(Colon, false)]));
      }

      mode = next;
    }

    if (mode != Mode.Statement && start < content.Length)
      elements.Add(Literal(mode switch {
        Mode.String => BasicTokenKind.String,
        Mode.Remark => BasicTokenKind.Remark,
        _ => BasicTokenKind.Data
      }, content, start, content.Length));
    return elements;
  }

  /// <summary>Whether the tokenizer reads the element at an index back as the same byte, given the elements after it as they are listed.</summary>
  private static bool ReadsBack(List<Element> elements, int index, CbmBasicTokenTable table) {
    var units = elements.Skip(index).SelectMany(element => element.Units).Take(table.Keywords.Max(keyword => keyword.Text.Length)).ToList();
    var (value, keyword) = Crunched(units, 0, table);
    var element = elements[index];
    return element.Keyword is null ? keyword is null && value == element.Units[0].Value : element.Units[0].Escaped || keyword?.Text == element.Keyword;
  }

  private static Element Literal(BasicTokenKind kind, ReadOnlySpan<byte> content, int start, int end) {
    var units = new Unit[end - start];
    for (var index = start; index < end; ++index)
      units[index - start] = new(content[index], !Printable(content[index]));
    return new(kind, start, end - start, units);
  }

  private static Element Escape(int offset, byte value) => new(BasicTokenKind.Escape, offset, 1, [new(value, true)]);

  /// <summary>Whether a byte is listed as itself: the PETSCII codes <c>$20</c>-<c>$5F</c>.</summary>
  private static bool Printable(byte value) => value is >= 0x20 and <= 0x5F;

  private static string Text(IEnumerable<Unit> units) {
    var text = new StringBuilder();
    foreach (var unit in units)
      text.Append(unit.Escaped ? "{$" + unit.Value.ToString("X2", CultureInfo.InvariantCulture) + "}" : (char)unit.Value);
    return text.ToString();
  }

}
