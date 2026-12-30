using System;
using System.Collections.Generic;
using Polypiler.Core.Frontends.Perl.Ast;

namespace Polypiler.Core.Frontends.Perl.Syntax;

/// <summary>The hand-written half's operators, postfix chains, primaries and dereferences.</summary>
internal sealed partial class PerlGrammarParser : IQuoteHost {

  // ---------------------------------------------------------------- the values the actions pass

  private sealed record HeadInfo(int Line, string Package, bool Integer);

  /// <summary>An operator and its right operand; a comparison that chains carries the comparisons after it.</summary>
  private sealed record Op(PerlToken Operator, PerlExpr Right) {

    public IReadOnlyList<Op>? Chain { get; init; }

  }

  private sealed record IfClause(PerlExpr Condition, PerlBlock Body);

  private sealed record LoopVariablesInfo(PerlDeclarator? Declarator, List<PerlVariable> Variables);

  private sealed record LoopItem(PerlVariable? Variable);

  private sealed record ForRestInfo(PerlExpr? List, PerlExpr? Condition, PerlExpr? Step, PerlBlock Body, PerlBlock? Continue, bool CStyle) {

    public PerlExpr? Init { get; init; }

    public ForRestInfo WithInit(PerlExpr? init) => this with { Init = init };

  }

  private sealed record CatchInfo(PerlVariable Variable, PerlBlock Body);

  private sealed record PackageInfo(PerlBlock? Body);

  private sealed record SubBodyInfo(PerlBlock? Body);

  private sealed record DefaultInfo(string Operator, PerlExpr? Value);

  private readonly record struct CommaItem(PerlExpr? Operand);

  private sealed record TernaryInfo(PerlToken Operator, PerlExpr Then, PerlExpr Else);

  private enum ArrowKind { Element, Call, Star, Last, Slice, DynamicMethod, Method }

  private sealed record ArrowInfo(ArrowKind Kind, SubscriptInfo? Subscript, List<PerlExpr>? Arguments, PerlToken? Name, PerlExpr? Dynamic, bool Subscripted);

  private sealed record MethodArgsInfo(List<PerlExpr> Arguments, bool Parenthesized);

  private sealed record SubscriptInfo(PerlToken Open, PerlExpr Index, bool Hash);

  private sealed record ParenInfo(PerlExpr? Inner);

  private sealed record OperandInfo(PerlExpr? Operand);

  private sealed record JumpInfo(string? Label, PerlExpr? Operand);

  private sealed record BlockOrArgs(PerlBlock? Block, List<PerlExpr>? Arguments);

  private sealed record DeclInfo(List<PerlVariable> Variables, bool Parenthesized);

  private sealed record DeclItem(PerlVariable? Variable);

  private sealed record PrintInfo(PerlExpr? Handle, List<PerlExpr> Arguments, bool Parenthesized);

  private sealed record ListBlockInfo(HeadInfoList? Head, List<PerlExpr> Rest, bool Parenthesized);

  private sealed record HeadInfoList(PerlBlock? Block, PerlExpr? Handle, PerlExpr? First);

  private enum KnownShape { ClassName, Parenthesized, Plain }

  private sealed record KnownInfo(KnownShape Shape, List<PerlExpr>? Arguments);

  private enum BarewordShape { String, Call, IndirectClass, IndirectVariable }

  private sealed record BarewordInfo(BarewordShape Shape, PerlExpr? Invocant, List<PerlExpr>? Arguments, bool Parenthesized);

  // ---------------------------------------------------------------- operators

  private const int ShiftLevel = 16;

  private static readonly Dictionary<string, int> _binaryLevels = new(StringComparer.Ordinal) {
    ["||"] = 8, ["//"] = 8, ["^^"] = 8,
    ["&&"] = 9,
    ["|"] = 10, ["^"] = 10, ["|."] = 10, ["^."] = 10,
    ["&"] = 11, ["&."] = 11,
    ["=="] = 12, ["!="] = 12, ["<=>"] = 12, ["eq"] = 12, ["ne"] = 12, ["cmp"] = 12, ["~~"] = 12,
    ["<"] = 13, [">"] = 13, ["<="] = 13, [">="] = 13, ["lt"] = 13, ["gt"] = 13, ["le"] = 13, ["ge"] = 13,
    ["isa"] = 14,
    ["<<"] = 16, [">>"] = 16,
    ["+"] = 17, ["-"] = 17, ["."] = 17,
    ["*"] = 18, ["/"] = 18, ["%"] = 18, ["x"] = 18,
    ["=~"] = 19, ["!~"] = 19
  };

  private static readonly HashSet<string> _assignments = new(StringComparer.Ordinal) {
    "=", "**=", "+=", "-=", "*=", "/=", ".=", "%=", "x=", "&=", "|=", "^=", "<<=", ">>=", "&&=", "||=", "//=", "&.=", "|.=", "^.=", "^^="
  };

  private int BinaryLevel(PerlToken token) {
    if (token.AutoQuoted)
      return -1;
    if (token.Kind == PerlTokenKind.Operator && _binaryLevels.TryGetValue(token.Text, out var level))
      return level;
    if (token.Kind == PerlTokenKind.Word && token.Text is "eq" or "ne" or "cmp" or "lt" or "gt" or "le" or "ge" && _binaryLevels.TryGetValue(token.Text, out var word))
      return word;
    if (token.Kind == PerlTokenKind.Word && token.Text == "isa" && this.Feature("isa"))
      return 14;
    return -1;
  }

  private PerlToken? ReadLevel(int level) => this.BinaryLevel(this.PeekOperator()) == level ? this.NextOperator() : null;

  private PerlToken? ReadOp8() => this.ReadLevel(8);

  private PerlToken? ReadOp9() => this.ReadLevel(9);

  private PerlToken? ReadOp10() => this.ReadLevel(10);

  private PerlToken? ReadOp11() => this.ReadLevel(11);

  private PerlToken? ReadIsa() => this.ReadLevel(14);

  private PerlToken? ReadOp16() => this.ReadLevel(ShiftLevel);

  private PerlToken? ReadOp17() => this.ReadLevel(17);

  private PerlToken? ReadOp18() => this.ReadLevel(18);

  private PerlToken? ReadBind() => this.ReadLevel(19);

  /// <summary>The comparisons being chained, innermost last: their level and the last operator of each.</summary>
  private readonly Stack<(int Level, string Last)> _chains = new();

  private PerlToken? ReadComparison(int level) {
    if (this.ReadLevel(level) is not { } token)
      return null;
    this._chains.Push((level, token.Text));
    return token;
  }

  private PerlToken? ReadCmp12() => this.ReadComparison(12);

  private PerlToken? ReadCmp13() => this.ReadComparison(13);

  /// <summary>
  /// A comparison after the first of its level (perlop, "Operator Precedence and Associativity"): the
  /// relational and the equality operators chain, <c>&lt;=&gt;</c>, <c>cmp</c> and <c>~~</c> do not
  /// combine with any operator of their level.
  /// </summary>
  private PerlToken? ReadChain() {
    var (level, last) = this._chains.Peek();
    var token = this.PeekOperator();
    if (this.BinaryLevel(token) != level)
      return null;
    if (!Chains(token.Text) || !Chains(last))
      throw this.Unexpected(token, "an operator of another precedence level");
    this.NextOperator();
    this._chains.Pop();
    this._chains.Push((level, token.Text));
    return token;
  }

  private static bool Chains(string op) => op is not ("<=>" or "cmp" or "~~");

  private Op Comparison(PerlToken first, PerlExpr right, IReadOnlyList<Op> chained) {
    this._chains.Pop();
    return new Op(first, right) { Chain = chained };
  }

  private PerlExpr FoldBinary(PerlExpr left, IReadOnlyList<Op> operators) {
    foreach (var op in operators) {
      var token = op.Operator;
      if (op.Chain is { Count: > 0 } chain) {
        var names = new List<string> { token.Text };
        var operands = new List<PerlExpr> { left, op.Right };
        foreach (var next in chain) {
          names.Add(next.Operator.Text);
          operands.Add(next.Right);
        }
        left = new PerlComparisonChain(names, operands) { Line = token.Line };
        continue;
      }
      if (token.Text is "=~" or "!~" && op.Right is PerlPattern { Target: null } bound) {
        left = bound with { Target = left, Negated = token.Text == "!~", Line = token.Line };
        continue;
      }
      left = new PerlBinary(token.Text, left, op.Right) { Line = token.Line };
    }
    return left;
  }

  private PerlToken CheckNotOperand() {
    if (!this.CanStartTerm(this.PeekTerm()))
      throw this.Unexpected(this.PeekTerm(), "an operand of not");
    return NoToken;
  }

  private PerlExpr CommaList(HeadInfo head, PerlExpr first, IReadOnlyList<CommaItem> rest) {
    if (rest.Count == 0)
      return first;
    var items = new List<PerlExpr> { first };
    foreach (var item in rest)
      if (item.Operand is { } operand)
        items.Add(operand);
    return new PerlList(items) { Line = head.Line };
  }

  private PerlToken? ReadAssignOp() {
    var token = this.PeekOperator();
    return token.Kind == PerlTokenKind.Operator && _assignments.Contains(token.Text) ? this.NextOperator() : null;
  }

  private PerlToken CheckNoSecondRange() {
    var again = this.PeekOperator();
    if (again.Is("..") || again.Is("..."))
      throw this.Unexpected(again, "an operator");
    return NoToken;
  }

  /// <summary>The word after a unary minus that makes a string of both (<c>-bareword</c>).</summary>
  private PerlToken? ReadMinusWord() {
    var next = this.PeekTerm();
    if (next.Kind == PerlTokenKind.Word && !next.SpaceBefore && !this.IsKnownSub(next.Text) && !PerlBuiltins.IsBuiltin(next.Text) && !next.Text.StartsWith("CORE::", StringComparison.Ordinal) && !this.FollowedByCallParen(next))
      return this.NextTerm();
    return null;
  }

  private bool FollowedByCallParen(PerlToken word) => this._lexer.At(this._lexer.SkipSpace(word.End)) == '(';

  /// <summary>Whether a token read as a term can start one.</summary>
  private bool CanStartTerm(PerlToken token) {
    switch (token.Kind) {
      case PerlTokenKind.End:
        return false;
      case PerlTokenKind.Word:
        if (token.AutoQuoted)
          return true;
        return token.Text == "x" || !PerlWordSets.IsOperatorWord(token.Text, this.Feature("isa"));
      case PerlTokenKind.Operator:
        return PerlWordSets.TermOperators.Contains(token.Text);
      default:
        return true;
    }
  }

  // ---------------------------------------------------------------- the postfix chain

  /// <summary>The postfix chains being read, innermost last: the expression so far, and whether it is subscripted.</summary>
  private readonly Stack<(PerlExpr Expression, bool Subscripted)> _postfix = new();

  private PerlExpr SeedChain(PerlExpr primary) {
    this._postfix.Push((primary, primary is PerlElement or PerlSlice or PerlCallReference));
    return primary;
  }

  private PerlExpr EndChain() => this._postfix.Pop().Expression;

  private bool chain_bracket() {
    var (expression, subscripted) = this._postfix.Peek();
    var token = this.PeekOperator();
    return subscripted && (token.Is("[") || token.Is("{") && expression is not PerlSlice);
  }

  private bool chain_call() {
    var (expression, subscripted) = this._postfix.Peek();
    return subscripted && this.PeekOperator().Is("(") && expression is PerlCallReference or PerlElement;
  }

  private PerlExpr ChainSubscript(SubscriptInfo subscript) {
    var (expression, _) = this._postfix.Pop();
    var line = subscript.Open.Line;
    var element = new PerlElement(new PerlDeref(subscript.Hash ? '%' : '@', expression) { Line = line }, subscript.Index, subscript.Hash) { Line = line };
    this._postfix.Push((element, true));
    return element;
  }

  private PerlExpr ChainCall(PerlToken open, List<PerlExpr> arguments) {
    var (expression, _) = this._postfix.Pop();
    var call = new PerlCallReference(expression, arguments) { Line = open.Line };
    this._postfix.Push((call, true));
    return call;
  }

  private PerlExpr ChainArrow(PerlToken arrow, ArrowInfo info) {
    var (expression, _) = this._postfix.Pop();
    var line = arrow.Line;
    PerlExpr result;
    switch (info.Kind) {
      case ArrowKind.Element: {
        var subscript = info.Subscript!;
        result = new PerlElement(new PerlDeref(subscript.Hash ? '%' : '@', expression) { Line = line }, subscript.Index, subscript.Hash) { Line = subscript.Open.Line };
        break;
      }
      case ArrowKind.Call:
        result = new PerlCallReference(expression, info.Arguments) { Line = line };
        break;
      case ArrowKind.Star:
        result = new PerlDeref(info.Name!.Text[0], expression) { Line = line };
        break;
      case ArrowKind.Last:
        result = new PerlLastIndex(new PerlDeref('@', expression) { Line = line }) { Line = line };
        break;
      case ArrowKind.Slice: {
        var subscript = info.Subscript!;
        result = new PerlSlice(new PerlDeref(subscript.Hash ? '%' : '@', expression) { Line = line }, subscript.Index, subscript.Hash, info.Name!.Text == "%") { Line = subscript.Open.Line };
        break;
      }
      case ArrowKind.DynamicMethod:
        result = new PerlMethodCall(expression, null, info.Dynamic, info.Arguments!) { Line = line, Parenthesized = info.Subscripted };
        this._postfix.Push((result, false));
        return result;
      default:
        result = new PerlMethodCall(expression, info.Name!.Text, null, info.Arguments!) { Line = line, Parenthesized = info.Subscripted };
        this._postfix.Push((result, false));
        return result;
    }
    this._postfix.Push((result, info.Subscripted));
    return result;
  }

  /// <summary>An arrow's <c>@*</c>, <c>%*</c>, <c>$*</c>, <c>&amp;*</c> or <c>**</c>, read raw.</summary>
  private PerlToken? ReadArrowStar() {
    var at = this._lexer.SkipSpace(this._lexer.Position);
    var c = this._lexer.At(at);
    if (!(c is '@' or '%' or '$' or '&' or '*' && this._lexer.At(at + 1) == '*'))
      return null;
    this._lexer.Position = at + 2;
    return new PerlToken(PerlTokenKind.Operator, c.ToString(), at, at + 2, this._lexer.LineAt(at));
  }

  /// <summary>An arrow's <c>$#*</c>, read raw.</summary>
  private PerlToken? ReadArrowLast() {
    var at = this._lexer.SkipSpace(this._lexer.Position);
    if (!(this._lexer.At(at) == '$' && this._lexer.At(at + 1) == '#' && this._lexer.At(at + 2) == '*'))
      return null;
    this._lexer.Position = at + 3;
    return new PerlToken(PerlTokenKind.Operator, "$#*", at, at + 3, this._lexer.LineAt(at));
  }

  /// <summary>The sigil of an arrow's slice <c>@[...]</c>, <c>@{...}</c>, <c>%[...]</c>, <c>%{...}</c>, read raw.</summary>
  private PerlToken? ReadArrowSlice() {
    var at = this._lexer.SkipSpace(this._lexer.Position);
    var c = this._lexer.At(at);
    if (!(c is '@' or '%' && this._lexer.At(at + 1) is '[' or '{'))
      return null;
    this._lexer.Position = at + 1;
    return new PerlToken(PerlTokenKind.Operator, c.ToString(), at, at + 1, this._lexer.LineAt(at));
  }

  private PerlToken ReadMethodName() {
    var name = this.ReadIdentifier() ?? throw this.Unexpected(this.PeekTerm(), "a method name or subscript");
    return new PerlToken(PerlTokenKind.Word, name, 0, 0, 0);
  }

  /// <summary>The key of a hash subscript at the position after <c>{</c>: a bareword (also <c>-word</c>) before the <c>}</c>.</summary>
  private PerlToken? ReadHashKeyWord() {
    var at = this._lexer.SkipSpace(this._lexer.Position);
    var start = at;
    if (this._lexer.At(at) == '-')
      ++at;
    if (!PerlLexer.IsIdentifierStart(this._lexer.At(at), this._scope.Utf8))
      return null;
    var end = at;
    while (PerlLexer.IsWordChar(this._lexer.At(end), this._scope.Utf8))
      ++end;
    var close = this._lexer.SkipSpace(end);
    if (this._lexer.At(close) != '}')
      return null;
    this._lexer.Position = close;
    return new PerlToken(PerlTokenKind.Word, this._lexer.Text.Value[start..end], start, end, this._lexer.LineAt(start));
  }

  private List<PerlExpr> Items(PerlExpr expression)
    => expression is PerlList { Parenthesized: false } list ? [.. list.Items] : [expression];

  // ---------------------------------------------------------------- primaries

  /// <summary>The sigil of the variable at the position, read as a term; <c>'\0'</c> where none is.</summary>
  private char PeekSigil() {
    var token = this.PeekTerm();
    return token.Kind == PerlTokenKind.Variable ? token.Sigil : '\0';
  }

  private PerlToken? TakeTerm(bool accepted) => accepted ? this.NextTerm() : null;

  private PerlToken? ReadScalar() => this.TakeTerm(this.PeekSigil() == '$');

  private PerlToken? ReadArray() => this.TakeTerm(this.PeekSigil() == '@');

  private PerlToken? ReadHash() => this.TakeTerm(this.PeekSigil() == '%');

  private PerlToken? ReadLastIndexVar() => this.TakeTerm(this.PeekSigil() == '#');

  private PerlToken? ReadCode() => this.TakeTerm(this.PeekSigil() == '&');

  private PerlToken? ReadGlob() => this.TakeTerm(this.PeekSigil() is not ('\0' or '$' or '@' or '%' or '#' or '&'));

  private PerlToken? ReadKind(PerlTokenKind kind) {
    var token = this.PeekTerm();
    return token.Kind == kind ? this.NextTerm() : null;
  }

  private PerlToken? ReadNumber() => this.ReadKind(PerlTokenKind.Number);

  private PerlToken? ReadVersion() => this.ReadKind(PerlTokenKind.Version);

  private PerlToken? ReadReadLine() => this.ReadKind(PerlTokenKind.ReadLine);

  private PerlToken? ReadFileTest() => this.ReadKind(PerlTokenKind.FileTest);

  private PerlToken? ReadUnderscore() {
    var token = this.PeekTerm();
    return token.Kind == PerlTokenKind.Word && token.Text == "_" && !token.AutoQuoted ? this.NextTerm() : null;
  }

  private PerlExpr? _lastQuote;

  private PerlExpr? ReadQuote() {
    var token = this.PeekTerm();
    if (token.Kind is not (PerlTokenKind.Quote or PerlTokenKind.Match or PerlTokenKind.Substitute or PerlTokenKind.Transliterate or PerlTokenKind.Heredoc or PerlTokenKind.Glob))
      return null;
    var quoted = PerlStrings.ParseQuoted(this, this.NextTerm());
    this._lastQuote = quoted;
    return quoted;
  }

  private bool words_slice() => this._lastQuote is PerlWords && this.PeekOperator().Is("[");

  private bool op_bracket() => this.PeekOperator().Is("[");

  private bool tight_bracket() {
    var token = this.PeekOperator();
    return (token.Is("[") || token.Is("{")) && !token.SpaceBefore;
  }

  private bool tight_brace() {
    var token = this.PeekOperator();
    return token.Is("{") && !token.SpaceBefore;
  }

  private static string VersionString(string text) {
    var parts = text.TrimStart('v').Replace("_", "", StringComparison.Ordinal).Split('.');
    var chars = new System.Text.StringBuilder();
    foreach (var part in parts)
      chars.Append(char.ConvertFromUtf32(Math.Min(int.Parse(part, System.Globalization.CultureInfo.InvariantCulture), 0x10FFFF)));
    return chars.ToString();
  }

  private PerlExpr ScalarVariable(PerlToken variable, SubscriptInfo? subscript) {
    if (subscript is null)
      return this.Variable('$', variable.Text, variable.Line);
    return new PerlElement(this.Variable(subscript.Hash ? '%' : '@', variable.Text, variable.Line), subscript.Index, subscript.Hash) { Line = subscript.Open.Line };
  }

  private PerlExpr ArrayVariable(PerlToken variable, SubscriptInfo? slice) {
    if (slice is null)
      return this.Variable('@', variable.Text, variable.Line);
    return new PerlSlice(this.Variable(slice.Hash ? '%' : '@', variable.Text, variable.Line), slice.Index, slice.Hash, false) { Line = slice.Open.Line };
  }

  private PerlExpr HashVariable(PerlToken variable, SubscriptInfo? slice) {
    if (slice is null)
      return this.Variable('%', variable.Text, variable.Line);
    return new PerlSlice(this.Variable(slice.Hash ? '%' : '@', variable.Text, variable.Line), slice.Index, slice.Hash, true) { Line = slice.Open.Line };
  }

  private PerlExpr CodeCall(PerlToken variable, List<PerlExpr>? arguments) {
    var name = variable.Text.StartsWith("::", StringComparison.Ordinal) ? "main" + variable.Text : variable.Text;
    if (arguments is not null)
      return new PerlCall(name, arguments) { Line = variable.Line, Ampersand = true, Parenthesized = true };
    return new PerlCall(name, null) { Line = variable.Line, Ampersand = true };
  }

  private PerlExpr GlobVariable(PerlToken variable, SubscriptInfo? element) {
    var glob = this.Variable('*', variable.Text, variable.Line);
    return element is null ? glob : new PerlElement(glob, element.Index, true) { Line = element.Open.Line };
  }

  private PerlExpr Quoted(PerlExpr quoted, SubscriptInfo? slice)
    => slice is null ? quoted : new PerlSlice(quoted, slice.Index, false, false) { Line = slice.Open.Line };

  private PerlExpr ParenList(PerlToken open, ParenInfo inner, SubscriptInfo? slice) {
    PerlExpr list = inner.Inner is null
      ? new PerlList([]) { Line = open.Line, Parenthesized = true }
      : inner.Inner is PerlList { Parenthesized: false } items
        ? items with { Parenthesized = true }
        : new PerlList([inner.Inner]) { Line = open.Line, Parenthesized = true };
    return slice is null ? list : new PerlSlice(list, slice.Index, false, false) { Line = slice.Open.Line };
  }

  // ---------------------------------------------------------------- dereferences

  /// <summary>The text of the cast at the position, read as a term; <see langword="null"/> where none is.</summary>
  private string? PeekCast() {
    var token = this.PeekTerm();
    return token.Kind == PerlTokenKind.Cast ? token.Text : null;
  }

  private PerlToken? ReadCastDollar() => this.TakeTerm(this.PeekCast() == "$");

  private PerlToken? ReadCastAt() => this.TakeTerm(this.PeekCast() == "@");

  private PerlToken? ReadCastPercent() => this.TakeTerm(this.PeekCast() == "%");

  private PerlToken? ReadCastAmp() => this.TakeTerm(this.PeekCast() == "&");

  private PerlToken? ReadCastStar() => this.TakeTerm(this.PeekCast() == "*");

  private PerlToken? ReadCastLast() => this.TakeTerm(this.PeekCast() is { } cast && cast is not ("$" or "@" or "%" or "&" or "*"));

  /// <summary>The block of <c>${ ... }</c>, <c>@{ ... }</c>: an expression, or statements whose last value is the reference.</summary>
  private PerlExpr DerefBlock(HeadInfo head, PerlBlock block) {
    if (block.Statements is [PerlExpressionStatement { Modifier: null } only])
      return only.Expression;
    return new PerlDoBlock(block) { Line = head.Line };
  }

  private PerlExpr NestedCast(PerlToken cast, PerlExpr inner, SubscriptInfo? subscript) {
    if (subscript is not null)
      throw this.Unexpected(cast, "a scalar");
    return new PerlDeref('$', inner) { Line = cast.Line };
  }

  private PerlExpr CastScalar(PerlToken cast, PerlExpr inner, SubscriptInfo? subscript) {
    if (subscript is null)
      return new PerlDeref('$', inner) { Line = cast.Line };
    return new PerlElement(new PerlDeref(subscript.Hash ? '%' : '@', inner) { Line = cast.Line }, subscript.Index, subscript.Hash) { Line = subscript.Open.Line };
  }

  private PerlExpr CastSlice(PerlToken cast, PerlExpr inner, char sigil, SubscriptInfo? slice, bool keyValue) {
    if (slice is null)
      return new PerlDeref(sigil, inner) { Line = cast.Line };
    return new PerlSlice(new PerlDeref(slice.Hash ? '%' : '@', inner) { Line = cast.Line }, slice.Index, slice.Hash, keyValue) { Line = slice.Open.Line };
  }

  private PerlExpr CastGlob(PerlToken cast, PerlExpr inner, SubscriptInfo? element) {
    var glob = new PerlDeref('*', inner) { Line = cast.Line };
    return element is null ? glob : new PerlElement(glob, element.Index, true) { Line = element.Open.Line };
  }

  // ---------------------------------------------------------------- the quote host

  bool IQuoteHost.Utf8 => this._scope.Utf8;

  bool IQuoteHost.Feature(string name) => this.Feature(name);

  int IQuoteHost.Line => this._lexer.Line;

  PerlVariable IQuoteHost.Variable(char sigil, string name, int line) => this.Variable(sigil, name, line);

  PerlSyntaxException IQuoteHost.Error(string message, int line) => this.Error(message, line);

  PerlExpr IQuoteHost.ParseEmbedded(PerlText text, int start, int end, bool block) => this.ParseEmbedded(text, start, end, block);

}
