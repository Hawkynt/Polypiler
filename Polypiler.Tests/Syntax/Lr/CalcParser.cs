using System;
using System.Collections.Generic;
using Polypiler.Core.Syntax;

namespace Polypiler.Tests.Syntax.Lr;

/// <summary>The hand-written half of the parser of <c>calc.y</c>: the lexer callback and what the tests read.</summary>
internal sealed partial class CalcParser {

  private static readonly Dictionary<char, int> _chars = new() {
    ['='] = Terminals.Char_3D, ['<'] = Terminals.Char_3C, ['-'] = Terminals.Char_2D, ['+'] = Terminals.Char_2B, ['*'] = Terminals.Char_2A,
    ['/'] = Terminals.Char_2F, ['^'] = Terminals.Char_5E, [';'] = Terminals.Char_3B, ['('] = Terminals.Char_28, [')'] = Terminals.Char_29
  };

  private readonly TestLexer _lexer;

  public CalcParser(string text) : base(ParserTables) => this._lexer = new TestLexer(text);

  /// <summary>The lines, each the parenthesized text of its expression.</summary>
  public List<string> Lines { get; private set; } = [];

  /// <summary>How often the mid-rule action of an assignment ran.</summary>
  public int Assignments { get; private set; }

  /// <summary>Where the lines start, as their reductions read the locations.</summary>
  public List<int> Starts { get; } = [];

  /// <summary>The states the lexer was called in, in order.</summary>
  public List<int> LexedIn { get; } = [];

  /// <summary>The count of assignments each time the lexer was called.</summary>
  public List<int> AssignmentsAtLex { get; } = [];

  /// <summary>Where a test sets it: what <see cref="LrParser.Shifts"/> answers for <c>;</c> and <c>)</c> each time the lexer is called.</summary>
  public List<string>? Probes { get; init; }

  /// <summary>Parses a text; its lines.</summary>
  public static List<string> Run(string text) {
    var parser = new CalcParser(text);
    parser.Parse();
    return parser.Lines;
  }

  /// <summary>The tables the parser runs on.</summary>
  public LrTables TheTables => this.Tables;

  /// <summary>Parses; what the start symbol's action left (nothing: it has no value).</summary>
  public object? ParseAll() => this.Parse();

  /// <summary>The terminals the first state takes.</summary>
  public IReadOnlyList<int> ExpectedAtStart() => this.Expected(0);

  /// <summary>Bison's message for a terminal read in the first state.</summary>
  public string MessageAtStart(int terminal) => this.ErrorMessage(0, terminal);

  protected override int Lex(int state, out object? value) {
    this.LexedIn.Add(state);
    this.Probes?.Add($"{this.Shifts(Terminals.Char_3B)}/{this.Shifts(Terminals.Char_29)}");
    this.AssignmentsAtLex.Add(this.Assignments);
    var token = this._lexer.Next();
    this.TokenLocation = token.Offset;
    value = token.Kind == TestLexer.Kind.End ? null : token;
    return token.Kind switch {
      TestLexer.Kind.End => Terminals.EndOfInput,
      TestLexer.Kind.Number => Terminals.NUM,
      TestLexer.Kind.Name => Terminals.NAME,
      _ => TestLexer.Terminal(token, _chars, Terminals.UNDEF)
    };
  }

  protected override SourcePosition PositionOf(object? value) => TestLexer.PositionOf(value);

}
