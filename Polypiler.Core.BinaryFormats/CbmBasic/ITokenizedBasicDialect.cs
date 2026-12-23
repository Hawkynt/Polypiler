using System;
using System.Collections.Generic;

namespace Polypiler.Core.BinaryFormats.CbmBasic;

/// <summary>What a stretch of a line's content is, as its listing shows it.</summary>
public enum BasicTokenKind {

  /// <summary>A keyword token: one byte listed as the keyword's text, π listed as <c>{pi}</c>.</summary>
  Keyword,

  /// <summary>Characters outside strings, remarks and data items, each byte its PETSCII character.</summary>
  Literal,

  /// <summary>A string from its opening quote to its closing quote, or to the end of the line when it is not closed; every byte literal.</summary>
  String,

  /// <summary>Everything after <c>REM</c> to the end of the line; every byte literal.</summary>
  Remark,

  /// <summary>The items after <c>DATA</c> up to the next colon outside quotes; every byte literal.</summary>
  Data,

  /// <summary>One byte outside strings, remarks and data items listed as <c>{$XX}</c>: no printable character, no token, or a byte the tokenizer would read differently as text.</summary>
  Escape

}

/// <summary>A stretch of a line's content and its listing text.</summary>
/// <param name="Kind">What the stretch is.</param>
/// <param name="Offset">Its first byte, counted from the start of the content.</param>
/// <param name="Length">Its number of bytes.</param>
/// <param name="Text">Its listing text; the texts of a line's tokens in order are the line's listing.</param>
public readonly record struct BasicToken(BasicTokenKind Kind, int Offset, int Length, string Text);

/// <summary>
/// A dialect of tokenized BASIC (PRD §21.4): its lines' content bytes, as the file stores them, to the
/// listing text and back. The text form is the one of a <c>LIST</c> in the upper-case/graphics character
/// set: the PETSCII codes <c>$20</c>-<c>$5F</c> as the ASCII character of the same code (<c>\</c> for
/// the pound sign, <c>^</c> and <c>_</c> for the arrows), every other byte as <c>{$XX}</c>.
/// </summary>
public interface ITokenizedBasicDialect {

  /// <summary>The dialect's name, such as <c>c64-basic-v2</c>.</summary>
  string Id { get; }

  /// <summary>Lists a line's content.</summary>
  /// <param name="content">The bytes between the line number and the terminating <c>00</c>.</param>
  /// <param name="line">The line number, for the diagnostics.</param>
  /// <param name="sink">Receives the errors; a byte that is no token is still listed, as an escape.</param>
  /// <returns>The tokens, which cover the content without gaps, in order.</returns>
  IReadOnlyList<BasicToken> Detokenize(ReadOnlySpan<byte> content, ushort line, IDiagnosticSink sink);

  /// <summary>Tokenizes a line's statement text as the machine does when the line is typed.</summary>
  /// <param name="statementText">The text after the line number.</param>
  /// <param name="line">The line number, for the diagnostics.</param>
  /// <param name="sink">Receives the errors; what cannot be encoded is left out of the bytes.</param>
  /// <returns>The content bytes.</returns>
  byte[] Tokenize(string statementText, ushort line, IDiagnosticSink sink);

}
