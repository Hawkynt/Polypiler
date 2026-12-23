using System;
using System.Collections.Generic;
using Polypiler.Core.Frontends.Perl.Ast;

namespace Polypiler.Core.Frontends.Perl.Syntax;

/// <summary>
/// The hand-written half's words: what a word in term position is - a keyword, a builtin and the shape
/// of its arguments, a known sub, a bareword - decided as perl decides it from the word, the subs known
/// so far and what follows.
/// </summary>
internal sealed partial class PerlGrammarParser {

  private bool IsKnownSub(string name) => this._subs.ContainsKey(this.Qualify(name.StartsWith("::", StringComparison.Ordinal) ? "main" + name : name));

  private KnownSub? FindSub(string name) {
    var qualified = this.Qualify(name.StartsWith("::", StringComparison.Ordinal) ? "main" + name : name);
    if (this._subs.TryGetValue(qualified, out var known))
      return known;
    if (!name.Contains("::", StringComparison.Ordinal))
      return null;
    var split = qualified.LastIndexOf("::", StringComparison.Ordinal);
    var module = qualified[..split];
    if (!this._usedModules.Contains(module))
      return null;
    var shortName = qualified[(split + 2)..];
    if (PerlPragmas.ExportedPrototype(module, shortName) is { } prototype)
      return new KnownSub(prototype, true);
    return PerlPragmas.DefaultExports(module) is { } exports && System.Linq.Enumerable.Contains(exports, shortName) ? new KnownSub(null, true) : null;
  }

  // ---------------------------------------------------------------- the classes of a word

  private enum WordClass {
    Auto, Package, File, Line, Local, Decl, Sub, Do, Eval, Return, Jump, Goto, Not,
    Print, ListBlock, Require, Unary, List, Term, Known, Bareword
  }

  private PerlToken? _classified;
  private WordClass _class;
  private string _className = "";
  private KnownSub? _classKnown;

  /// <summary>
  /// What a word in term position is, as perl's parser of words decides: a keyword, a builtin where it
  /// is active and no sub overrides it, a known sub, else a bareword. A <c>CORE::</c> word names the
  /// builtin; a word that cannot stand here is refused.
  /// </summary>
  private WordClass Classify(PerlToken token) {
    if (ReferenceEquals(token, this._classified))
      return this._class;
    var name = token.Text;
    var line = token.Line;
    this._classKnown = null;
    WordClass Done(WordClass result) {
      this._classified = token;
      this._class = result;
      this._className = name;
      return result;
    }

    if (token.AutoQuoted)
      return Done(WordClass.Auto);

    var core = false;
    if (name.StartsWith("CORE::", StringComparison.Ordinal) && !name.StartsWith("CORE::GLOBAL::", StringComparison.Ordinal) && !name[6..].Contains("::", StringComparison.Ordinal)) {
      name = name[6..];
      core = true;
      if (!PerlBuiltins.IsBuiltin(name))
        throw this.Error($"CORE::{name} is not a keyword", line);
      if (name is "given" or "when" or "default" or "break")
        throw new PerlUnsupportedException($"the switch feature (CORE::{name})", line);
      if (name is "my" or "our" or "state")
        return Done(WordClass.Decl);
      if (name is "local")
        return Done(WordClass.Local);
    }

    if (!core) {
      switch (name) {
        case "__PACKAGE__":
          return Done(WordClass.Package);
        case "__FILE__":
          return Done(WordClass.File);
        case "__LINE__":
          return Done(WordClass.Line);
        case "my" or "our":
          return Done(WordClass.Decl);
        case "local":
          return Done(WordClass.Local);
        case "state" when this.Feature("state"):
          return Done(WordClass.Decl);
        case "sub":
          return Done(WordClass.Sub);
        case "do":
          return Done(WordClass.Do);
        case "eval":
          return Done(WordClass.Eval);
        case "return":
          return Done(WordClass.Return);
        case "dump":
          throw this.Error("dump() must be written as CORE::dump() as of Perl 5.30", line);
        case "last" or "next" or "redo":
          return Done(WordClass.Jump);
        case "goto":
          return Done(WordClass.Goto);
        case "not":
          return Done(WordClass.Not);
        case "if" or "unless" or "while" or "until" or "foreach" or "for" or "else" or "elsif" or "package" or "use" or "no" or "format":
          throw this.Error($"unexpected '{name}'", line);
      }
    }

    var known = core ? null : this.FindSub(name);
    if (PerlBuiltins.IsBuiltin(name) && (core || known is null || PerlBuiltins.IsStrong(name)) && this.IsActiveBuiltin(name, core)) {
      switch (name) {
        case "print" or "printf" or "say" or "exec" or "system":
          return Done(WordClass.Print);
        case "sort" or "map" or "grep" or "any" or "all":
          return Done(WordClass.ListBlock);
        case "require":
          return Done(WordClass.Require);
        case "defined" or "undef" or "exists" or "delete" or "scalar" or "pos" or "glob" or "study" or "prototype" or "lock":
          return Done(WordClass.Unary);
        case "split" or "chomp" or "chop" or "select" or "return" or "local":
          return Done(WordClass.List);
        case "given" or "when" or "default" or "try" or "catch" or "finally" or "defer" or "class" or "field" or "method" or "ADJUST" or "isa"
          or "__DATA__" or "__END__" or "format":
          throw this.Error($"unexpected '{name}'", line);
        case "BEGIN" or "END" or "INIT" or "CHECK" or "UNITCHECK" or "AUTOLOAD" or "DESTROY":
          return Done(WordClass.Bareword);
      }
      return Done(PerlBuiltins.Shape(name) switch {
        PerlBuiltinShape.Term => WordClass.Term,
        PerlBuiltinShape.Unary => WordClass.Unary,
        _ => WordClass.List
      });
    }

    if (known is not null) {
      var result = Done(WordClass.Known);
      this._classKnown = known;
      return result;
    }

    return Done(WordClass.Bareword);
  }

  /// <summary>Whether a builtin is a keyword where it stands: feature keywords only with their feature.</summary>
  private bool IsActiveBuiltin(string name, bool core) {
    if (core)
      return true;
    return !PerlWordSets.FeatureKeywords.TryGetValue(name, out var feature) || this.Feature(feature);
  }

  /// <summary>The word at the position where it is of the class, taken.</summary>
  private PerlToken? ReadWordOf(WordClass wanted) {
    var token = this.PeekTerm();
    if (token.Kind != PerlTokenKind.Word || this.Classify(token) != wanted)
      return null;
    return this.NextTerm();
  }

  private string WordName => this._className;

  private PerlToken? ReadAutoQuoted() => this.ReadWordOf(WordClass.Auto);

  private PerlToken? ReadPackageWord() => this.ReadWordOf(WordClass.Package);

  private PerlToken? ReadFileWord() => this.ReadWordOf(WordClass.File);

  private PerlToken? ReadLineWord() => this.ReadWordOf(WordClass.Line);

  private PerlToken? ReadLocalWord() => this.ReadWordOf(WordClass.Local);

  private PerlToken? ReadDoWord() => this.ReadWordOf(WordClass.Do);

  private PerlToken? ReadEvalWord() => this.ReadWordOf(WordClass.Eval);

  private PerlToken? ReadReturnWord() => this.ReadWordOf(WordClass.Return);

  private PerlToken? ReadJumpWord() => this.ReadWordOf(WordClass.Jump);

  private PerlToken? ReadGotoWord() => this.ReadWordOf(WordClass.Goto);

  private PerlToken? ReadNotWord() => this.ReadWordOf(WordClass.Not);

  private PerlToken? ReadRequireWord() => this.ReadWordOf(WordClass.Require);

  private PerlToken? ReadListWord() => this.ReadWordOf(WordClass.List);

  private PerlToken? ReadTermWord() => this.ReadWordOf(WordClass.Term);

  private PerlToken? ReadDeclWord() {
    if (this.ReadWordOf(WordClass.Decl) is not { } word)
      return null;
    this._declWord = this.WordName;
    this._declLine = word.Line;
    this._declKind = this.DeclaratorOf(this.WordName);
    return word;
  }

  private string _unaryName = "";

  private PerlToken? ReadUnaryWord() {
    if (this.ReadWordOf(WordClass.Unary) is not { } word)
      return null;
    this._unaryName = this.WordName;
    return word;
  }

  private static string CoreName(string name)
    => name.StartsWith("CORE::", StringComparison.Ordinal) && !name.StartsWith("CORE::GLOBAL::", StringComparison.Ordinal) && !name[6..].Contains("::", StringComparison.Ordinal) ? name[6..] : name;

  // ---------------------------------------------------------------- the arguments of the builtins

  /// <summary>Whether the arguments of the last builtin read stood in parentheses: read after its arguments, as the call is built.</summary>
  private bool _lastParenthesized;

  private PerlToken ResetParenthesized() {
    this._lastParenthesized = false;
    return NoToken;
  }

  private PerlToken? ReadArgumentsParen() {
    if (!this.PeekTerm().Is("("))
      return null;
    var token = this.NextTerm();
    this._lastParenthesized = true;
    return token;
  }

  /// <summary>A <c>//</c> after <c>shift</c>, <c>pop</c>, <c>getc</c>, <c>umask</c> or <c>undef</c>: the operator, so no operand.</summary>
  private bool slash_slash_follows() {
    if (this._unaryName is not ("shift" or "pop" or "getc" or "umask" or "undef"))
      return false;
    var at = this._lexer.SkipSpace(this._lexer.Position);
    return this._lexer.At(at) == '/' && this._lexer.At(at + 1) == '/';
  }

  private PerlToken? SkipEmptyParens() {
    if (this._lexer.At(this._lexer.SkipSpace(this._lexer.Position)) != '(' || this._lexer.At(this._lexer.SkipSpace(this._lexer.SkipSpace(this._lexer.Position) + 1)) != ')')
      return null;
    this.NextTerm();
    this.NextTerm();
    return NoToken;
  }

  private PerlExpr BuiltinCall(PerlToken word, List<PerlExpr> arguments)
    => new PerlCall(CoreName(word.Text), arguments) { Line = word.Line, Builtin = true, Parenthesized = this._lastParenthesized };

  private PerlToken? ReadRequireModule() {
    var token = this.PeekTerm();
    if (token.Kind == PerlTokenKind.Word && !token.AutoQuoted && !PerlBuiltins.IsBuiltin(token.Text) && !this.IsKnownSub(token.Text))
      return this.NextTerm();
    return null;
  }

  private PerlExpr RequireCall(PerlToken word, List<PerlExpr> arguments) => new PerlCall("require", arguments) { Line = word.Line, Builtin = true };

  private PerlExpr DoExpression(PerlToken word, BlockOrArgs rest) {
    if (rest.Block is { } block)
      return new PerlDoBlock(block) { Line = word.Line };
    if (rest.Arguments!.Count == 0)
      throw this.Unexpected(this.PeekTerm(), "a block or a file after do");
    return new PerlCall("do", rest.Arguments) { Line = word.Line, Builtin = true };
  }

  private PerlExpr EvalExpression(PerlToken word, BlockOrArgs rest) {
    if (rest.Block is { } block)
      return new PerlEvalBlock(block) { Line = word.Line };
    return new PerlCall("eval", rest.Arguments!) { Line = word.Line, Builtin = true };
  }

  private PerlToken? ReadLoopLabel() {
    var token = this.PeekTerm();
    if (token.Kind == PerlTokenKind.Word && !token.AutoQuoted && this.CanStartTerm(token) && !PerlBuiltins.IsBuiltin(token.Text) && !this.IsKnownSub(token.Text) && !this.FollowedByCallParen(token))
      return this.NextTerm();
    return null;
  }

  private bool jump_operand() {
    var token = this.PeekTerm();
    return this.CanStartTerm(token) && !token.Is("{");
  }

  private PerlToken? ReadGotoLabel() {
    var token = this.PeekTerm();
    if (token.Kind == PerlTokenKind.Word && !token.AutoQuoted && !PerlBuiltins.IsBuiltin(token.Text) && !this.IsKnownSub(token.Text) && !this.FollowedByCallParen(token))
      return this.NextTerm();
    return null;
  }

  // ---------------------------------------------------------------- print and the list operators with a block

  private PerlToken? _printWord;

  private PerlToken? ReadPrintWord() {
    if (this.ReadWordOf(WordClass.Print) is not { } word)
      return null;
    this._printWord = word;
    return word;
  }

  private PerlToken CheckCommaAfterHandle() {
    var word = this._printWord!;
    if (CoreName(word.Text) is "print" or "printf" or "say")
      this.CheckCommaAfterWord("filehandle", word.Line);
    return NoToken;
  }

  /// <summary>
  /// Refuses a comma after the word that follows <c>print</c>, <c>printf</c>, <c>say</c> or <c>sort</c> (perl's
  /// <c>checkcomma</c>): such a word is a filehandle or a sort sub unless it is a keyword or a known sub.
  /// </summary>
  private void CheckCommaAfterWord(string what, int line) {
    var start = this._lexer.SkipSpace(this._lexer.Position);
    if (this._lexer.At(start) == '(')
      start = this._lexer.SkipSpace(start + 1);
    if (!PerlLexer.IsIdentifierStart(this._lexer.At(start), this._scope.Utf8))
      return;
    var end = start;
    while (PerlLexer.IsWordChar(this._lexer.At(end), this._scope.Utf8))
      ++end;
    if (this._lexer.At(this._lexer.SkipSpace(end)) != ',')
      return;
    var word = this._lexer.Text.Value[start..end];
    if (!PerlBuiltins.IsBuiltin(word) && !_statementKeywords.Contains(word) && !this.IsKnownSub(word))
      throw this.Error($"No comma allowed after {what}", line);
  }

  private PerlToken? ReadHandleWord() {
    var token = this.PeekTerm();
    return token.Kind == PerlTokenKind.Word && !token.AutoQuoted && this.IsHandleWord(token) ? this.NextTerm() : null;
  }

  private PerlToken? ReadHandleVariable() {
    var token = this.PeekTerm();
    return token.Kind == PerlTokenKind.Variable && token.Sigil == '$' && this.IsHandleVariable(token) ? this.NextTerm() : null;
  }

  private bool IsHandleWord(PerlToken token) {
    if (PerlBuiltins.IsBuiltin(token.Text) && this.IsActiveBuiltin(token.Text, false) || this.IsKnownSub(token.Text) || token.Text.StartsWith("CORE::", StringComparison.Ordinal))
      return false;
    var after = this._lexer.SkipSpace(token.End);
    var c = this._lexer.At(after);
    if (c is ';' or ')' or '\0' or '}')
      return IsUpperIdentifier(token.Text);
    if ("(,=.?:[{".Contains(c) || c == '-' && this._lexer.At(after + 1) == '>')
      return false;
    if (after == token.End)
      return false;
    return "\"'`$@\\<-+%&".Contains(c) || char.IsAsciiLetterOrDigit(c) || c == '_';
  }

  private static bool IsUpperIdentifier(string text) {
    foreach (var c in text)
      if (!(char.IsAsciiLetterUpper(c) || char.IsAsciiDigit(c) || c is '_' or ':'))
        return false;
    return true;
  }

  private bool IsHandleVariable(PerlToken token) {
    if (!IsLexicalName(token.Text) && !char.IsAsciiLetter(token.Text[0]) && token.Text[0] != '_')
      return false;
    var end = token.End;
    var after = this._lexer.SkipSpace(end);
    if (after == end)
      return false;
    var c = this._lexer.At(after);
    var c1 = this._lexer.At(after + 1);
    if (c is '"' or '\'' or '`' or '$' or '@' or '\\' or '(')
      return true;
    if (char.IsAsciiDigit(c))
      return true;
    if (c == '<')
      return c1 == '<' ? PerlLexer.IsIdentifierStart(this._lexer.At(after + 2), false) || "\"'~".Contains(this._lexer.At(after + 2)) : c1 is '$' or '>' || PerlLexer.IsIdentifierStart(c1, false);
    if (PerlLexer.IsIdentifierStart(c, this._scope.Utf8)) {
      var wordEnd = this._lexer.ScanIdentifier(after);
      var word = this._lexer.Text.Value[after..wordEnd];
      return !PerlWordSets.IsOperatorWord(word, true);
    }
    return false;
  }

  private PerlExpr PrintCall(PerlToken word, PrintInfo rest)
    => new PerlCall(CoreName(word.Text), rest.Arguments) { Line = word.Line, Builtin = true, Handle = rest.Handle, Parenthesized = rest.Parenthesized };

  /// <summary>The list operators with a block being read, innermost last.</summary>
  private readonly Stack<string> _listBlocks = new();

  private PerlToken? ReadListBlockWord() {
    if (this.ReadWordOf(WordClass.ListBlock) is not { } word)
      return null;
    this._listBlocks.Push(this.WordName);
    this._listBlockLine = word.Line;
    return word;
  }

  private PerlToken CheckCommaAfterSortName() {
    if (this._listBlocks.Peek() == "sort")
      this.CheckCommaAfterWord("subroutine name", this._listBlockLine);
    return NoToken;
  }

  private int _listBlockLine;

  private bool list_block() {
    var token = this.PeekTerm();
    return token.Is("{") && (this._listBlocks.Peek() is "sort" or "any" or "all" || !this.LooksLikeAnonHash(token.End, statement: false));
  }

  private PerlToken CheckNoListAfterBlock() {
    if (this.PeekOperator().Is(","))
      throw this.Unexpected(this.PeekOperator(), "the list after the block");
    return NoToken;
  }

  private PerlToken? ReadSortWord() {
    var token = this.PeekTerm();
    if (this._listBlocks.Peek() == "sort" && token.Kind == PerlTokenKind.Word && !token.AutoQuoted && !PerlBuiltins.IsBuiltin(token.Text) && this.StartsTermAfter(token.End))
      return this.NextTerm();
    return null;
  }

  private PerlToken? ReadSortVariable() {
    var token = this.PeekTerm();
    if (this._listBlocks.Peek() == "sort" && token.Kind == PerlTokenKind.Variable && token.Sigil == '$' && this.StartsTermAfter(token.End))
      return this.NextTerm();
    return null;
  }

  private bool map_first() {
    var token = this.PeekTerm();
    return this._listBlocks.Peek() is "map" or "grep" && this.CanStartTerm(token) && !token.Is(")");
  }

  private PerlToken ReadMapSeparatorParen() => this.ReadMapSeparator(parenthesized: true);

  private PerlToken ReadMapSeparatorCommand() => this.ReadMapSeparator(parenthesized: false);

  private PerlToken ReadMapSeparator(bool parenthesized) {
    if (!this.AcceptOperator(",") && !this.AcceptOperator("=>") && !(parenthesized && this.PeekOperator().Is(")")))
      throw this.Unexpected(this.PeekOperator(), "',' after the first argument of " + this._listBlocks.Peek());
    return NoToken;
  }

  private bool StartsTermAfter(int position) {
    var after = this._lexer.SkipSpace(position);
    if (after == position)
      return false;
    var c = this._lexer.At(after);
    return "$@(%\"'".Contains(c) || char.IsAsciiDigit(c) || PerlLexer.IsIdentifierStart(c, this._scope.Utf8) && !(c == 'x' && !PerlLexer.IsWordChar(this._lexer.At(after + 1)));
  }

  private PerlExpr ListBlockCall(PerlToken word, ListBlockInfo rest) {
    var name = this._listBlocks.Pop();
    var arguments = new List<PerlExpr>();
    if (rest.Head?.First is { } first)
      arguments.Add(first);
    arguments.AddRange(rest.Rest);
    return new PerlCall(name, arguments) { Line = word.Line, Builtin = true, Block = rest.Head?.Block, Handle = rest.Head?.Handle, Parenthesized = rest.Parenthesized };
  }

  // ---------------------------------------------------------------- known subs

  /// <summary>The calls of known subs being read, innermost last: the name and what is known of the sub.</summary>
  private readonly Stack<(string Name, KnownSub Known, int Line)> _known = new();

  private PerlToken? ReadKnownWord() {
    if (this.ReadWordOf(WordClass.Known) is not { } word)
      return null;
    this._known.Push((this.WordName, this._classKnown!, word.Line));
    return word;
  }

  private bool known_class() {
    var token = this.PeekOperator();
    return token.Is("->") && !token.SpaceBefore && this._known.Peek().Known.Prototype != "";
  }

  private bool prototype_empty() => this._known.Peek().Known.Prototype == "";

  private bool prototype_block() => this._known.Peek().Known.Prototype is { } prototype && prototype.StartsWith('&') && this.PeekTerm().Is("{");

  private bool known_block_list() => this._known.Peek().Known.Prototype!.Length > 1 && this.CanStartTerm(this.PeekTerm());

  private bool imported_block() => this._known.Peek().Known is { Prototype: null, Imported: true } && this.PeekTerm().Is("{");

  private PerlToken RefuseImportedBlock() {
    var (name, _, line) = this._known.Peek();
    throw new PerlUnsupportedException($"a call of {name} with a block, whose prototype is not known", line);
  }

  private bool prototype_unary() => this._known.Peek().Known.Prototype is { } prototype && PerlBuiltins.ShapeOf(prototype) == PerlBuiltinShape.Unary && !prototype.StartsWith('&');

  private List<PerlExpr> Prepend(PerlExpr first, List<PerlExpr>? rest) {
    var items = new List<PerlExpr> { first };
    if (rest is not null)
      items.AddRange(rest);
    return items;
  }

  private PerlExpr KnownCall(PerlToken word, KnownInfo rest) {
    var (name, _, _) = this._known.Pop();
    var qualified = name.StartsWith("::", StringComparison.Ordinal) ? "main" + name : name;
    return rest.Shape switch {
      KnownShape.ClassName => new PerlString(qualified) { Line = word.Line, Bareword = true },
      KnownShape.Parenthesized => new PerlCall(qualified, rest.Arguments) { Line = word.Line, Parenthesized = true },
      _ => new PerlCall(qualified, rest.Arguments) { Line = word.Line }
    };
  }

  // ---------------------------------------------------------------- barewords

  /// <summary>What a word perl does not know is, decided after it: the shape, its string, and whether its variable can only be an invocant.</summary>
  private sealed record BarewordDecision(BarewordShape Shape, string Value, bool Indirect);

  private readonly Stack<BarewordDecision> _barewords = new();

  private PerlToken? ReadBareword() {
    if (this.ReadWordOf(WordClass.Bareword) is not { } word)
      return null;
    this._barewords.Push(this.DecideBareword(word, this.WordName));
    return word;
  }

  private BarewordDecision DecideBareword(PerlToken token, string name) {
    var line = token.Line;
    var qualified = name.StartsWith("::", StringComparison.Ordinal) ? "main" + name : name;
    var text = new BarewordDecision(BarewordShape.String, qualified, false);
    if (name.EndsWith("::", StringComparison.Ordinal))
      return text with { Value = name[..^2] };
    var next = this.PeekOperator();
    if (next.Is("->"))
      return text;
    if (next.Is("("))
      return text with { Shape = BarewordShape.Call };
    if (next.Is("=>") || next.Is(","))
      return text;

    var after = this._lexer.SkipSpace(token.End);
    var c = this._lexer.At(after);
    var spaced = after > token.End;
    var isQualified = name.Contains("::", StringComparison.Ordinal);

    // What follows is an operator however the word is defined.
    if (!spaced || this.IsOperatorAfterBareword(c, after))
      return text;

    // An operator after a word perl does not know as a sub, the start of a term after one it knows.
    var ambiguous = c is '-' or '+' or '/' or '<' or '*' or '%' or '&' || c == '.' && char.IsAsciiDigit(this._lexer.At(after + 1));
    if (ambiguous) {
      if (this.MayImport || isQualified)
        throw new PerlUnsupportedException($"'{token.Text} {c}', whose parse depends on whether a module or BEGIN code defines {token.Text}", line);
      return text;
    }

    // An indirect object: `new Foo(...)`, `new Foo`.
    var termToken = this.PeekTerm();
    if (termToken.Kind == PerlTokenKind.Word && !termToken.AutoQuoted && this.IndirectClass(termToken) && !this.MayImport && !isQualified)
      return text with { Shape = BarewordShape.IndirectClass };

    // An indirect object held in a variable: `new $class(...)`, `method $obj LIST`.
    if (termToken.Kind == PerlTokenKind.Variable && termToken.Sigil == '$' && !isQualified && this.IndirectInvocant(termToken) is var indirect && (indirect || !this.MayImport))
      return text with { Shape = BarewordShape.IndirectVariable, Indirect = indirect };

    if (!this.CanStartTerm(termToken))
      return text;
    if (this.MayImport || isQualified)
      throw new PerlUnsupportedException($"'{name}' followed by a term: a call only if a module or BEGIN code defines {name}", line);
    if (termToken.Is("{") || termToken.Is("[") || termToken.Is("("))
      throw new PerlUnsupportedException($"the bareword {name} followed by '{termToken.Text}'", line);
    throw this.Error($"bareword \"{name}\" followed by a term (\"{Near(termToken)}\")", line);
  }

  private bool bareword_call() => this._barewords.Peek().Shape == BarewordShape.Call;

  private bool bareword_class() => this._barewords.Peek().Shape == BarewordShape.IndirectClass;

  private bool bareword_variable() => this._barewords.Peek().Shape == BarewordShape.IndirectVariable;

  private bool indirect_list() => this._barewords.Peek().Indirect && this.CanStartTerm(this.PeekTerm());

  private PerlToken? ReadIndirectClass() => this.PeekTerm().Kind == PerlTokenKind.Word ? this.NextTerm() : null;

  private PerlToken? ReadIndirectVariable() => this.PeekTerm().Kind == PerlTokenKind.Variable ? this.NextTerm() : null;

  private string ClassName(PerlToken word) => word.Text.EndsWith("::", StringComparison.Ordinal) ? word.Text[..^2] : word.Text;

  private PerlExpr BarewordCall(PerlToken word, BarewordInfo rest) {
    var decision = this._barewords.Pop();
    return rest.Shape switch {
      BarewordShape.Call => new PerlCall(decision.Value, rest.Arguments) { Line = word.Line, Parenthesized = true },
      BarewordShape.IndirectClass or BarewordShape.IndirectVariable => new PerlMethodCall(rest.Invocant!, decision.Value, null, rest.Arguments!) { Line = word.Line, Parenthesized = rest.Parenthesized },
      _ => new PerlString(decision.Value) { Line = word.Line, Bareword = true }
    };
  }

  /// <summary>
  /// Whether <c>word $var</c> can only be an indirect method call: the variable is followed by a
  /// parenthesized list or a term, which no call of a sub <c>word</c> could take.
  /// </summary>
  private bool IndirectInvocant(PerlToken variable) {
    var after = this._lexer.SkipSpace(variable.End);
    if (after == variable.End)
      return false;
    var c = this._lexer.At(after);
    if (c is '(' or '"' or '\'' or '$' or '@' || char.IsAsciiDigit(c))
      return true;
    if (PerlLexer.IsIdentifierStart(c, this._scope.Utf8)) {
      var end = this._lexer.ScanIdentifier(after);
      return !PerlWordSets.IsOperatorWord(this._lexer.Text.Value[after..end], true);
    }
    return false;
  }

  private bool IndirectClass(PerlToken token) {
    var text = token.Text;
    if (PerlBuiltins.IsBuiltin(text) || this.IsKnownSub(text) || _statementKeywords.Contains(text) || text is "isa")
      return false;
    var after = this._lexer.SkipSpace(token.End);
    var c = this._lexer.At(after);
    if (c is '(' or ';' or ')' or ',' or '}' or '\0')
      return true;
    return after > token.End && ("$@\"'".Contains(c) || char.IsAsciiDigit(c) || PerlLexer.IsIdentifierStart(c, this._scope.Utf8) && !this.IsOperatorAfterBareword(c, after));
  }

  /// <summary>Whether what follows a bareword is an operator perl would read as one after a word it does not know as a sub.</summary>
  private bool IsOperatorAfterBareword(char c, int at) {
    var c1 = this._lexer.At(at + 1);
    switch (c) {
      case '\0' or ';' or ')' or ']' or '}' or ',' or ':' or '=' or '.' or '|' or '^' or '>' or '?':
        return true;
      case '!' when c1 is '=' or '~':
        return true;
      case '~' when c1 == '~':
        return true;
      case '<' when c1 is '=' or '<' && !"\"'~".Contains(this._lexer.At(at + 2)) && !PerlLexer.IsIdentifierStart(this._lexer.At(at + 2), false):
        return true;
      case '&' when c1 == '&':
        return true;
      case '*' when c1 == '*':
        return true;
      case '|' or '/' when c1 == c:
        return true;
    }
    if (PerlLexer.IsIdentifierStart(c, false)) {
      var end = this._lexer.ScanIdentifier(at);
      var word = this._lexer.Text.Value[at..end];
      return PerlWordSets.IsOperatorWord(word, this.Feature("isa"));
    }
    return false;
  }

  /// <summary>
  /// Whether the <c>{</c> before <paramref name="after"/> opens an anonymous hash rather than a block,
  /// guessed as perl guesses (perlfunc, map; perlref): an empty pair of braces is a hash after
  /// <c>map</c> and a block at a statement; a first word or string followed by <c>=&gt;</c>, or by a
  /// comma unless the word is lower case, makes a hash.
  /// </summary>
  private bool LooksLikeAnonHash(int after, bool statement) {
    var at = this._lexer.SkipSpace(after);
    var c = this._lexer.At(at);
    if (c == '}')
      return !statement;
    var first = c;
    var t = at;
    var quoted = false;
    if (c is '\'' or '"' or '`') {
      ++t;
      while (t < this._lexer.End && this._lexer.At(t) != c) {
        if (this._lexer.At(t) == '\\')
          ++t;
        ++t;
      }
      ++t;
      quoted = true;
    } else if (c == 'q' && !PerlLexer.IsWordChar(this._lexer.At(t + 1)) || c == 'q' && this._lexer.At(t + 1) is 'q' && !PerlLexer.IsWordChar(this._lexer.At(t + 2))) {
      var open = this._lexer.SkipSpace(t + (this._lexer.At(t + 1) == 'q' ? 2 : 1));
      if (!"=,\0}".Contains(this._lexer.At(open))) {
        try {
          var (_, end) = this._lexer.ScanDelimited(open);
          t = end;
          quoted = true;
        } catch (PerlSyntaxException) {
          return false;
        }
      }
    }
    if (!quoted) {
      if (!PerlLexer.IsWordChar(c, this._scope.Utf8))
        return false;
      while (PerlLexer.IsWordChar(this._lexer.At(t), this._scope.Utf8))
        ++t;
    }
    t = this._lexer.SkipSpace(t);
    var next = this._lexer.At(t);
    if (next == '=' && this._lexer.At(t + 1) == '>')
      return true;
    return next == ',' && (quoted || !char.IsAsciiLetterLower(first));
  }

}
