using System;
using System.Collections.Generic;
using System.IO;

namespace Polypiler.Core.BinaryFormats.CbmBasic;

/// <summary>
/// The C64's BASIC V2 (ROM 901226-01) as a tokenized dialect (#1008): the token table of
/// <c>spec/binary/c64-basic-v2/tokens.yaml</c>, the crunch rules of the ROM, and the listing text of its
/// upper-case/graphics character set.
/// </summary>
public sealed class CbmBasicV2Dialect : ITokenizedBasicDialect {

  private const string TableResource = "Polypiler.Core.BinaryFormats.CbmBasic.c64-basic-v2.tokens.yaml";

  private static readonly Lazy<CbmBasicTokenTable> _table = new(() => {
    using var stream = typeof(CbmBasicV2Dialect).Assembly.GetManifestResourceStream(TableResource)!;
    using var reader = new StreamReader(stream);
    return CbmBasicTokenTable.Read(reader);
  });

  private CbmBasicV2Dialect() { }

  /// <summary>The dialect.</summary>
  public static CbmBasicV2Dialect Instance { get; } = new();

  /// <summary>Its token table.</summary>
  public static CbmBasicTokenTable Table => _table.Value;

  /// <inheritdoc/>
  public string Id => CbmBasicDialects.C64BasicV2;

  /// <inheritdoc/>
  public IReadOnlyList<BasicToken> Detokenize(ReadOnlySpan<byte> content, ushort line, IDiagnosticSink sink) {
    ArgumentNullException.ThrowIfNull(sink);
    return Crunch.Detokenize(content, line, Table, sink);
  }

  /// <inheritdoc/>
  public byte[] Tokenize(string statementText, ushort line, IDiagnosticSink sink) {
    ArgumentNullException.ThrowIfNull(statementText);
    ArgumentNullException.ThrowIfNull(sink);
    return Crunch.Tokenize(statementText, line, Table, sink);
  }

}
