using System;
using System.Collections.Generic;
using System.Text;
using Polypiler.Core.Frontends.Go.Syntax;
using Polypiler.Core.Syntax;
using Polypiler.Tests.Syntax.Go;

namespace Polypiler.Tests.Syntax.Lr;

/// <summary>
/// A node of Go's expressions as the three parsers of the LR spike's second comparison build it: a
/// leaf, a unary or binary operator, a selector (<c>.</c>), an index or a call. A node of an operator
/// whose left operand is still missing is pending: the PEG half builds a loop of them and folds it.
/// </summary>
internal sealed class GoExprNode(string op, GoExprNode? left, GoExprNode? right, List<GoExprNode>? arguments) {

  public string Op { get; } = op;

  public GoExprNode? Left { get; } = left;

  public GoExprNode? Right { get; } = right;

  public List<GoExprNode>? Arguments { get; } = arguments;

  public static GoExprNode Leaf(string text) => new(text, null, null, null);

  public static GoExprNode Unary(string op, GoExprNode operand) => new(op, operand, null, null);

  public static GoExprNode Binary(string op, GoExprNode left, GoExprNode right) => new(op, left, right, null);

  public static GoExprNode Call(GoExprNode function, List<GoExprNode> arguments) => new("call", function, null, arguments);

  public static GoExprNode Pending(string op, GoExprNode right) => new(op, null, right, null);

  public static GoExprNode PendingCall(List<GoExprNode> arguments) => new("call", null, null, arguments);

  /// <summary>Applies pending operators to a first operand, left to right.</summary>
  public static GoExprNode Fold(GoExprNode first, List<GoExprNode> pending) {
    var result = first;
    foreach (var next in pending)
      result = new(next.Op, result, next.Right, next.Arguments);

    return result;
  }

  public override string ToString() {
    var text = new StringBuilder();
    this.Write(text);
    return text.ToString();
  }

  private void Write(StringBuilder text) {
    if (this.Left is null) {
      text.Append(this.Op);
      return;
    }

    text.Append('(').Append(this.Op).Append(' ');
    this.Left.Write(text);
    if (this.Right is not null) {
      text.Append(' ');
      this.Right.Write(text);
    }

    foreach (var argument in this.Arguments ?? []) {
      text.Append(' ');
      argument.Write(text);
    }

    text.Append(')');
  }

}

/// <summary>Go's expressions by precedence climbing, as go/parser's binaryExpr reads them: the baseline of the comparison.</summary>
internal sealed class GoExprHandParser {

  private readonly GoSpikeTokens _tokens;
  private GoSpikeToken _token;

  public GoExprHandParser(string text) {
    this._tokens = new(new GoSource(text));
    this._token = this._tokens.Next();
  }

  public static List<GoExprNode> Run(string text) {
    var parser = new GoExprHandParser(text);
    var lines = new List<GoExprNode>();
    while (parser._token.Kind != GoTokenKind.Eof) {
      lines.Add(parser.Binary(1));
      parser.Expect(GoTokenKind.Semicolon);
    }

    return lines;
  }

  private GoSpikeToken Next() {
    var token = this._token;
    this._token = this._tokens.Next();
    return token;
  }

  private void Expect(GoTokenKind kind) {
    if (this._token.Kind != kind)
      throw new SyntaxErrorException(new SyntaxError(this._token.Start, $"expected {kind.Spelling()}, found {this._token.Text}"));

    this.Next();
  }

  private GoExprNode Binary(int minimum) {
    var left = this.Unary();
    while (this._token.Kind.Precedence() is var precedence && precedence >= minimum) {
      var op = this.Next();
      left = GoExprNode.Binary(op.Text, left, this.Binary(precedence + 1));
    }

    return left;
  }

  private GoExprNode Unary() {
    if (this._token.Kind is GoTokenKind.Add or GoTokenKind.Sub or GoTokenKind.Not or GoTokenKind.Xor or GoTokenKind.Mul or GoTokenKind.And or GoTokenKind.Arrow) {
      var op = this.Next();
      return GoExprNode.Unary(op.Text, this.Unary());
    }

    var primary = this.Operand();
    while (true) {
      switch (this._token.Kind) {
        case GoTokenKind.Period:
          this.Next();
          var name = this._token;
          this.Expect(GoTokenKind.Ident);
          primary = GoExprNode.Binary(".", primary, GoExprNode.Leaf(name.Text));
          continue;
        case GoTokenKind.LBrack:
          this.Next();
          var index = this.Binary(1);
          this.Expect(GoTokenKind.RBrack);
          primary = GoExprNode.Binary("index", primary, index);
          continue;
        case GoTokenKind.LParen:
          this.Next();
          var arguments = new List<GoExprNode>();
          while (this._token.Kind != GoTokenKind.RParen) {
            arguments.Add(this.Binary(1));
            if (this._token.Kind != GoTokenKind.Comma)
              break;

            this.Next();
          }

          this.Expect(GoTokenKind.RParen);
          primary = GoExprNode.Call(primary, arguments);
          continue;
        default:
          return primary;
      }
    }
  }

  private GoExprNode Operand() {
    switch (this._token.Kind) {
      case GoTokenKind.Int or GoTokenKind.Ident:
        return GoExprNode.Leaf(this.Next().Text);
      case GoTokenKind.LParen:
        this.Next();
        var inner = this.Binary(1);
        this.Expect(GoTokenKind.RParen);
        return inner;
      default:
        throw new SyntaxErrorException(new SyntaxError(this._token.Start, $"expected operand, found {this._token.Text}"));
    }
  }

}

/// <summary>The hand-written half of the parser of <c>goexpr.y</c>: the scanner's kinds as the grammar's terminals.</summary>
internal sealed partial class GoExprLrParser {

  private static readonly int[] _terminals = TerminalMap();

  private readonly GoSpikeTokens _tokens;

  public GoExprLrParser(string text) : base(ParserTables) => this._tokens = new(new GoSource(text));

  public List<GoExprNode> Result { get; private set; } = [];

  public static List<GoExprNode> Run(string text) {
    var parser = new GoExprLrParser(text);
    parser.Parse();
    return parser.Result;
  }

  private static int[] TerminalMap() {
    var map = new int[Enum.GetValues<GoTokenKind>().Length];
    Array.Fill(map, Terminals.UNDEF);
    (GoTokenKind, int)[] pairs = [
      (GoTokenKind.Eof, Terminals.EndOfInput), (GoTokenKind.Ident, Terminals.IDENT), (GoTokenKind.Int, Terminals.INT),
      (GoTokenKind.LOr, Terminals.OROR), (GoTokenKind.LAnd, Terminals.ANDAND),
      (GoTokenKind.Eql, Terminals.EQL), (GoTokenKind.Neq, Terminals.NEQ), (GoTokenKind.Lss, Terminals.LSS), (GoTokenKind.Leq, Terminals.LEQ),
      (GoTokenKind.Gtr, Terminals.GTR), (GoTokenKind.Geq, Terminals.GEQ),
      (GoTokenKind.Add, Terminals.ADD), (GoTokenKind.Sub, Terminals.SUB), (GoTokenKind.Or, Terminals.OR), (GoTokenKind.Xor, Terminals.XOR),
      (GoTokenKind.Mul, Terminals.MUL), (GoTokenKind.Quo, Terminals.QUO), (GoTokenKind.Rem, Terminals.REM), (GoTokenKind.Shl, Terminals.SHL),
      (GoTokenKind.Shr, Terminals.SHR), (GoTokenKind.And, Terminals.AND), (GoTokenKind.AndNot, Terminals.ANDNOT),
      (GoTokenKind.Not, Terminals.NOT), (GoTokenKind.Arrow, Terminals.ARROW), (GoTokenKind.LParen, Terminals.LPAREN), (GoTokenKind.RParen, Terminals.RPAREN),
      (GoTokenKind.LBrack, Terminals.LBRACK), (GoTokenKind.RBrack, Terminals.RBRACK), (GoTokenKind.Comma, Terminals.COMMA),
      (GoTokenKind.Period, Terminals.PERIOD), (GoTokenKind.Semicolon, Terminals.SEMI)
    ];
    foreach (var (kind, terminal) in pairs)
      map[(int)kind] = terminal;

    return map;
  }

  protected override int Lex(int state, out object? value) {
    var token = this._tokens.Next();
    value = token;
    return _terminals[(int)token.Kind];
  }

  protected override SourcePosition PositionOf(object? value) => ((GoSpikeToken)value!).Start;

}

/// <summary>The hand-written half of the parser of <c>goexpr.pgram</c>: the operator classes as tokens.</summary>
internal sealed partial class GoExprPegParser {

  public GoExprPegParser(string text) : base(new GoSpikeTokens(new GoSource(text))) { }

  public static List<GoExprNode> Run(string text) => new GoExprPegParser(text).ParseStart();

  private GoSpikeToken? Take(bool matches) {
    if (!matches) {
      this.Fail();
      return null;
    }

    return this.TokenAt(this.Mark++);
  }

  private GoSpikeToken? Operator1() => this.Take(this.Peek().Kind.Precedence() == 1);

  private GoSpikeToken? Operator2() => this.Take(this.Peek().Kind.Precedence() == 2);

  private GoSpikeToken? Operator3() => this.Take(this.Peek().Kind.Precedence() == 3);

  private GoSpikeToken? Operator4() => this.Take(this.Peek().Kind.Precedence() == 4);

  private GoSpikeToken? Operator5() => this.Take(this.Peek().Kind.Precedence() == 5);

  private GoSpikeToken? UnaryOperator()
    => this.Take(this.Peek().Kind is GoTokenKind.Add or GoTokenKind.Sub or GoTokenKind.Not or GoTokenKind.Xor or GoTokenKind.Mul or GoTokenKind.And or GoTokenKind.Arrow);

}
