using System;
using System.Collections.Generic;
using System.Globalization;
using System.IO;
using System.Linq;
using YamlDotNet.RepresentationModel;

namespace Polypiler.Core.BinaryFormats.CbmBasic;

/// <summary>A keyword token: its byte and its listing text.</summary>
/// <param name="Value">The byte.</param>
/// <param name="Text">The text, upper case.</param>
public sealed record BasicKeyword(byte Value, string Text);

/// <summary>
/// The token table of a dialect, read from its document <c>spec/binary/&lt;dialect&gt;/tokens.yaml</c>: the
/// keywords in the order of the table, which is the order the tokenizer tries them in.
/// </summary>
public sealed class CbmBasicTokenTable {

  /// <summary>The text of π, which is no keyword the tokenizer matches but an escape it reads.</summary>
  public const string Pi = "{pi}";

  private readonly BasicKeyword?[] _byValue = new BasicKeyword?[256];

  private CbmBasicTokenTable(string dialect, IReadOnlyList<BasicKeyword> keywords) {
    this.Dialect = dialect;
    this.Keywords = keywords;
    foreach (var keyword in keywords)
      this._byValue[keyword.Value] = keyword;
    this.Remark = keywords.Single(keyword => keyword.Text == "REM").Value;
    this.Data = keywords.Single(keyword => keyword.Text == "DATA").Value;
    this.Print = keywords.Single(keyword => keyword.Text == "PRINT").Value;
  }

  /// <summary>The dialect the table is of.</summary>
  public string Dialect { get; }

  /// <summary>The keywords in table order.</summary>
  public IReadOnlyList<BasicKeyword> Keywords { get; }

  /// <summary>The token of <c>REM</c>, after which the rest of the line is a remark.</summary>
  public byte Remark { get; }

  /// <summary>The token of <c>DATA</c>, after which the items run to the next colon outside quotes.</summary>
  public byte Data { get; }

  /// <summary>The token of <c>PRINT</c>, which <c>?</c> abbreviates.</summary>
  public byte Print { get; }

  /// <summary>The keyword of a byte, or <see langword="null"/> when the byte is no token.</summary>
  /// <param name="value">The byte.</param>
  public BasicKeyword? Keyword(byte value) => this._byValue[value];

  /// <summary>Reads a token table document.</summary>
  /// <param name="yaml">The document.</param>
  /// <returns>The table.</returns>
  /// <remarks>The document is one the binary spec family validated; one that is not a token table with the keywords <c>REM</c>, <c>DATA</c> and <c>PRINT</c> throws.</remarks>
  public static CbmBasicTokenTable Read(TextReader yaml) {
    ArgumentNullException.ThrowIfNull(yaml);
    var stream = new YamlStream();
    stream.Load(yaml);
    var spec = (YamlMappingNode)((YamlMappingNode)stream.Documents[0].RootNode)["spec"];
    var keywords = ((YamlSequenceNode)spec["tokens"]).Cast<YamlMappingNode>()
      .Select(row => new BasicKeyword(byte.Parse(Text(row, "value")[2..], NumberStyles.AllowHexSpecifier, CultureInfo.InvariantCulture), Text(row, "text")))
      .ToList();
    return new(Text(spec, "dialect"), keywords);
  }

  private static string Text(YamlMappingNode node, string key) => ((YamlScalarNode)node[key]).Value!;

}
