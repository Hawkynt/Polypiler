using System.Collections.Generic;
using Polypiler.Core.Syntax;

namespace Polypiler.Tests.Syntax.Lr;

/// <summary>The hand-written half of the parser of <c>else.y</c>.</summary>
internal sealed partial class ElseParser {

  private readonly TestLexer _lexer;

  public ElseParser(string text) : base(ParserTables) => this._lexer = new TestLexer(text);

  public static string Run(string text) => (string)new ElseParser(text).Parse()!;

  protected override int Lex(int state, out object? value) {
    var token = this._lexer.Next();
    value = token;
    return token.Text switch {
      "" => Terminals.EndOfInput,
      "if" => Terminals.IF,
      "else" => Terminals.ELSE,
      "x" => Terminals.X,
      "e" => Terminals.E,
      ";" => Terminals.Char_3B,
      _ => Terminals.UNDEF
    };
  }

}

/// <summary>The hand-written half of the parser of <c>glr.y</c>: the start token picks the case.</summary>
internal sealed partial class GlrParser {

  private readonly TestLexer _lexer;
  private int _start;

  public GlrParser(int start, string text) : base(ParserTables) {
    this._lexer = new TestLexer(text);
    this._start = start;
  }

  /// <summary>The actions with an effect, in the order they ran.</summary>
  public List<string> Log { get; } = [];

  public static (string Result, List<string> Log) Run(int start, string text) {
    var parser = new GlrParser(start, text);
    var result = (string)parser.Parse()!;
    return (result, parser.Log);
  }

  protected override int Lex(int state, out object? value) {
    if (this._start != 0) {
      value = null;
      this.TokenLocation = -1;
      var start = this._start;
      this._start = 0;
      return start;
    }

    var token = this._lexer.Next();
    value = token;
    this.TokenLocation = token.Offset;
    return token.Kind switch {
      TestLexer.Kind.End => Terminals.EndOfInput,
      TestLexer.Kind.Number => Terminals.NUM,
      TestLexer.Kind.Name => token.Text switch {
        "a" => Terminals.A,
        "x" => Terminals.X,
        "c" => Terminals.C,
        "d" => Terminals.D,
        _ => char.IsAsciiLetterUpper(token.Text[0]) ? Terminals.TYPENAME : Terminals.ID
      },
      _ => TestLexer.Terminal(token, new Dictionary<char, int> { ['('] = Terminals.Char_28, [')'] = Terminals.Char_29, [';'] = Terminals.Char_3B, ['+'] = Terminals.Char_2B }, Terminals.UNDEF)
    };
  }

  protected override SourcePosition PositionOf(object? value) => TestLexer.PositionOf(value);

}

/// <summary>The hand-written half of the parser of <c>slash.y</c>: the lexer asks the state what a slash is.</summary>
internal sealed partial class SlashParser {

  private TestLexer _lexer;

  public SlashParser(string text) : base(ParserTables) => this._lexer = new TestLexer(text);

  public static string Run(string text) => (string)new SlashParser(text).Parse()!;

  private string Nested(string text) {
    var saved = this._lexer;
    this._lexer = new TestLexer(text);
    try {
      return (string)this.Parse()!;
    } finally {
      this._lexer = saved;
    }
  }

  protected override int Lex(int state, out object? value) {
    if (this._lexer.PeekChar() == '/' && this.Accepts(state, Terminals.REGEX)) {
      value = this._lexer.ReadUntil('/');
      return Terminals.REGEX;
    }

    if (this._lexer.PeekChar() == '"') {
      value = this._lexer.ReadUntil('"');
      return Terminals.STRING;
    }

    var token = this._lexer.Next();
    value = token;
    return token.Kind switch {
      TestLexer.Kind.End => Terminals.EndOfInput,
      TestLexer.Kind.Number => Terminals.NUM,
      TestLexer.Kind.Name => Terminals.NAME,
      _ => TestLexer.Terminal(token, new Dictionary<char, int> { ['/'] = Terminals.Char_2F, ['+'] = Terminals.Char_2B, ['('] = Terminals.Char_28, [')'] = Terminals.Char_29 }, Terminals.UNDEF)
    };
  }

}
