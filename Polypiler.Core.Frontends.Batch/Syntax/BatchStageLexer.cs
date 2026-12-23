using System;
using System.Collections.Generic;
using Polypiler.Core.Syntax;

namespace Polypiler.Core.Frontends.Batch.Syntax;

/// <summary>
/// The token source of one Batch command stage (#1644): the reading of one line of the chain the
/// phase has split, where every form of <c>batch.pgram</c> is anchored. The command forms of cmd anchor
/// their keywords and operands on whitespace and end at the end of the stage, so one token per run of
/// spaces and tabs is what makes <c>[ \t]+</c> and <c>$</c> readable as tokens, and the end token is the
/// anchor. Words are maximal runs that break on the punctuation the quoted forms and the FOR list hold:
/// a run classifies as a name, a canonical decimal, a percent expansion, a positional parameter, an
/// iterator or a label only as a whole, so a misspelling is one word no rule reads, never a token the
/// form anchors on; this is the direction that must never widen what the command forms accept.
/// Two runs are taken raw, because their content is the evaluator's text, not the grammar's: the
/// expression between the quotes of a quoted assignment (whose <c>name=</c> opening the lexer reads, and
/// whose rest it keeps whole up to the closing quote or the end), and the tail of a compound FOR, which
/// the lexer reads raw to the end once the word <c>do</c> stands in front of the parenthesis - the very
/// <c>(.*)</c> the hand-written form captured. A parenthesis after <c>in</c> - and everywhere else, since
/// only the FOR forms read what follows one - starts the bounds: raw runs up to each comma or the closing
/// parenthesis, spaces included, exactly the <c>[^,)]+</c> whose trimming the phase still does.
/// </summary>
internal static class BatchStageLexer {

  /// <summary>Reads one command stage into tokens, the last one the end.</summary>
  /// <param name="text">The command, as the chain split it.</param>
  /// <param name="line">The source line the tokens are placed on.</param>
  /// <returns>The tokens.</returns>
  public static List<BatchToken> Lex(string text, int line) {
    var tokens = new List<BatchToken>(16);
    var position = 0;
    var afterDo = false;
    var afterIn = false;
    while (position < text.Length) {
      var start = position;
      var character = text[position];
      switch (character) {
        case ' ' or '\t':
          do ++position; while (position < text.Length && text[position] is ' ' or '\t');
          tokens.Add(Make(BatchTokenKind.Space, text, line, start, position));
          continue;
        case '(':
          tokens.Add(Make(BatchTokenKind.Punctuation, text, line, start, ++position));
          if (afterDo) {
            afterDo = false;
            afterIn = false;
            if (position < text.Length)
              tokens.Add(Make(BatchTokenKind.Raw, text, line, position, text.Length));

            position = text.Length;
            continue;
          }

          if (afterIn) {
            afterIn = false;
            ReadBounds(tokens, text, line);
          }

          continue;
        case ')' or ',':
          tokens.Add(Make(BatchTokenKind.Punctuation, text, line, start, ++position));
          break;
        case '=':
          tokens.Add(Make(BatchTokenKind.Equal, text, line, start, ++position));
          break;
        case '"':
          // A quote that opens `name=` is a quoted assignment: name and equal read as tokens and the
          // expression follows raw. Any other quote is one token of punctuation: no form anchors on
          // it, so the command it stands in reads as no command, as the hand-written forms refused it.
          if (!TryQuoted(tokens, text, line, ref position))
            tokens.Add(Make(BatchTokenKind.Punctuation, text, line, start, ++position));

          afterDo = false;
          afterIn = false;
          continue;
        default:
          ReadWord(tokens, text, line, ref position, out afterDo, out afterIn);
          continue;
      }

      afterDo = false;
      afterIn = false;
    }

    tokens.Add(Make(BatchTokenKind.End, text, line, position, position));
    return tokens;

    void ReadBounds(List<BatchToken> tokens, string text, int line) {
      while (position < text.Length) {
        if (text[position] == ',') {
          tokens.Add(Make(BatchTokenKind.Punctuation, text, line, position, ++position));
          continue;
        }

        if (text[position] == ')') {
          tokens.Add(Make(BatchTokenKind.Punctuation, text, line, position, ++position));
          return;
        }

        var bound = position;
        while (position < text.Length && text[position] is not (',' or ')'))
          ++position;

        tokens.Add(Make(BatchTokenKind.Bound, text, line, bound, position));
      }
    }

    // A quote that opens `name=` is a quoted assignment: its name and equal read as tokens, and what
    // follows reads raw up to the closing quote, because the SET /A expression is the evaluator's text.
    static bool TryQuoted(List<BatchToken> tokens, string text, int line, ref int position) {
      var name = NameEnd(text, position + 1);
      if (name == position + 1 || name == text.Length || text[name] != '=')
        return false;

      tokens.Add(Make(BatchTokenKind.Punctuation, text, line, position, position + 1));
      tokens.Add(Make(BatchTokenKind.Name, text, line, position + 1, name));
      tokens.Add(Make(BatchTokenKind.Equal, text, line, name, name + 1));
      position = name + 1;
      var rest = position;
      while (position < text.Length && text[position] != '"')
        ++position;

      if (position > rest)
        tokens.Add(Make(ClassifyRest(text, rest, position), text, line, rest, position));

      if (position < text.Length) {
        tokens.Add(Make(BatchTokenKind.Punctuation, text, line, position, position + 1));
        ++position;
      }

      return true;
    }

    static void ReadWord(List<BatchToken> tokens, string text, int line, ref int position, out bool isDo, out bool isIn) {
      var start = position;
      while (position < text.Length && text[position] is not (' ' or '\t' or '=' or '"' or '(' or ')' or ','))
        ++position;

      var kind = Classify(text, start, position);
      tokens.Add(Make(kind, text, line, start, position));
      var span = text.AsSpan(start, position - start);
      isDo = kind == BatchTokenKind.Name && span.Equals("do", StringComparison.OrdinalIgnoreCase);
      isIn = kind == BatchTokenKind.Name && span.Equals("in", StringComparison.OrdinalIgnoreCase);
    }

  }

  /// <summary>The kind of a word read whole: a label, an iterator, an expansion, a parameter, a number, a name.</summary>
  private static BatchTokenKind Classify(string text, int start, int end) {
    var length = end - start;
    var first = text[start];
    if (first == ':' && length > 1 && IsName(text, start + 1, end))
      return BatchTokenKind.Label;
    if (length == 3 && first == '%' && text[start + 1] == '%' && char.IsAsciiLetter(text[start + 2]))
      return BatchTokenKind.Iter;
    if (length >= 3 && first == '%' && text[end - 1] == '%' && IsName(text, start + 1, end - 1))
      return BatchTokenKind.Percent;
    if (length >= 3 && first == '!' && text[end - 1] == '!' && IsName(text, start + 1, end - 1))
      return BatchTokenKind.Delayed;
    if (length == 2 && first == '%' && text[start + 1] is >= '1' and <= '9')
      return BatchTokenKind.Positional;
    if (IsDecimal(text, start, end))
      return BatchTokenKind.Number;
    if (IsName(text, start, end))
      return BatchTokenKind.Name;
    return BatchTokenKind.Word;
  }

  /// <summary>The kind of a raw run between the quotes of a quoted assignment: an operand keeps its kind, anything else is an expression.</summary>
  private static BatchTokenKind ClassifyRest(string text, int start, int end) {
    var length = end - start;
    if (length >= 3 && text[start] == '%' && text[end - 1] == '%' && IsName(text, start + 1, end - 1))
      return BatchTokenKind.Percent;
    if (length >= 3 && text[start] == '!' && text[end - 1] == '!' && IsName(text, start + 1, end - 1))
      return BatchTokenKind.Delayed;
    if (length == 2 && text[start] == '%' && text[start + 1] is >= '1' and <= '9')
      return BatchTokenKind.Positional;
    if (IsDecimal(text, start, end))
      return BatchTokenKind.Number;
    return BatchTokenKind.Raw;
  }

  /// <summary>Where a <c>[A-Za-z_][A-Za-z_0-9]*</c> name ends, the start itself where none stands.</summary>
  private static int NameEnd(string text, int at) {
    if (at >= text.Length || !char.IsAsciiLetter(text[at]) && text[at] != '_')
      return at;

    var end = at + 1;
    while (end < text.Length && (char.IsAsciiLetterOrDigit(text[end]) || text[end] == '_'))
      ++end;

    return end;
  }

  /// <summary>Whether the run is a <c>[A-Za-z_][A-Za-z_0-9]*</c> name.</summary>
  private static bool IsName(string text, int start, int end) {
    if (start == end || !char.IsAsciiLetter(text[start]) && text[start] != '_')
      return false;

    for (var index = start + 1; index < end; ++index)
      if (!char.IsAsciiLetterOrDigit(text[index]) && text[index] != '_')
        return false;

    return true;
  }

  /// <summary>Whether the run is the canonical decimal <c>0|-?[1-9][0-9]*</c> of the operand forms, of any width.</summary>
  private static bool IsDecimal(string text, int start, int end) {
    var signed = text[start] == '-';
    var digits = signed ? start + 1 : start;
    if (digits == end)
      return false;

    if (text[digits] == '0')
      return !signed && digits + 1 == end;

    for (var index = digits; index < end; ++index)
      if (!char.IsAsciiDigit(text[index]))
        return false;

    return true;
  }

  private static BatchToken Make(BatchTokenKind kind, string text, int line, int start, int end)
    => new(kind, text[start..end], new(line, start + 1, start), new(line, end + 1, end));

}
