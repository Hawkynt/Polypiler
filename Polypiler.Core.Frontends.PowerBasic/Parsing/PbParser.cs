using System;
using System.Collections.Generic;
using System.Linq;
using Polypiler.Core.Syntax;

namespace Polypiler.Core.Frontends.PowerBasic.Parsing;

/// <summary>The <c>AS</c> clause of a variable: its type, and whether it says <c>SHARED</c>.</summary>
internal sealed record PbAsClause(PbTypeRef Type, bool Shared);

/// <summary>The parentheses after a variable's name: its bounds, empty for <c>()</c>.</summary>
internal sealed record PbDimensions(List<PbBound> Bounds);

/// <summary>The test of a <c>DO</c> loop: <c>UNTIL</c> or <c>WHILE</c>, and the condition.</summary>
internal sealed record PbDoTest(bool Until, PbExpr Condition);

/// <summary>The body of a <c>DEF FN</c>: the expression of a single-line one, or the statements up to <c>END DEF</c>.</summary>
internal sealed record PbDefBody(PbExpr? Value, List<PbStatement>? Statements);

/// <summary>A part of a block: the token it starts at and its lines, or the label a single-line <c>IF</c> goes to.</summary>
internal sealed record PbPart(PbToken? Start, List<List<PbStatement>> Lines, PbToken? GoTo = null);

/// <summary>An <c>ELSEIF</c> of a block <c>IF</c>.</summary>
internal sealed record PbElseIfPart(PbExpr Condition, PbPart Part);

/// <summary>What follows <c>IF condition</c>.</summary>
internal sealed record PbIfShape(PbPart Then, List<PbElseIfPart> ElseIfs, PbPart? Else, PbToken? Close);

/// <summary>A <c>CASE</c> of a <c>SELECT</c>: its clauses, <see langword="null"/> for <c>CASE ELSE</c>, and its part.</summary>
internal sealed record PbArm(List<PbCaseClause>? Clauses, PbPart Part);

/// <summary>The arms of a <c>SELECT CASE</c>.</summary>
internal sealed record PbSelectShape(List<PbArm> Arms, PbToken? Close);

/// <summary>What follows the expression a statement starts with: <c>= value</c>, or the arguments of a <c>SUB</c>.</summary>
internal sealed record PbCallTail(bool Assign, List<PbExpr> Values) {

  /// <summary>pb36's compound assignment <c>target OP= value</c> (#4233) as written, <see langword="null"/> for <c>=</c> and a call.</summary>
  public string? Compound { get; init; }

}

/// <summary>What follows an expression: <c>.member</c> or an argument list.</summary>
internal sealed record PbSuffix(string? Member, List<PbExpr>? Arguments, string Suffix = "") {

  /// <summary>Whether the member is pb36's null-conditional one, <c>?.member</c> (#4208).</summary>
  public bool IsConditional { get; init; }

}

/// <summary>A binary operator and its right operand.</summary>
internal sealed record PbOperation(string Operator, PbExpr Right);

/// <summary>A range of letters of <c>DEFINT</c> and its kind.</summary>
internal sealed record PbLetters(char From, char To);

/// <summary>
/// The parser of a PowerBASIC 3.5 program, generated from <c>powerbasic.pgram</c> into
/// <c>PbParser.g.cs</c>. This is the hand-written half: the lexer as the token source, the tokens the
/// grammar reads by method, the frontend's messages for a missing item, the hook of a single-line
/// <c>IF</c>, and the helpers the actions build <see cref="PbNode"/>s with. The first error ends the
/// parse with a <see cref="PbSyntaxException"/>.
/// </summary>
internal sealed partial class PbParser {

  /// <summary>The rules a parse may nest: deeper than any program, so that a source nested past the stack is refused rather than crashing it.</summary>
  public new const int MaxNesting = 200_000;

  private static readonly HashSet<string> _reserved = new(StringComparer.OrdinalIgnoreCase) {
    "AND", "OR", "XOR", "EQV", "IMP", "NOT", "MOD", "TO", "STEP", "THEN", "ELSE", "ELSEIF", "END", "NEXT", "LOOP", "WEND",
    "WHILE", "UNTIL", "CASE", "SELECT", "IF", "DO", "FOR", "DIM", "REDIM", "STATIC", "SHARED", "LOCAL", "EXIT", "GOTO", "GOSUB",
    "RETURN", "ON", "PRESERVE", "FUNCTION", "SUB", "TYPE", "DECLARE", "BYVAL", "BYREF", "AS", "CALL", "PRINT", "LET", "DEF",
    "ITERATE", "INCR", "DECR", "SWAP", "READ", "RESTORE", "ERASE", "SHIFT", "ROTATE", "STOP", "SYSTEM", "USING"
  };

  /// <summary>
  /// The statements PowerBASIC 3.5 has that the frontend reads by name and does not import yet: file and
  /// device input and output, the screen and the keyboard, error handling and the machine. Each becomes a
  /// <see cref="PbUnsupported"/> the lowering reports.
  /// </summary>
  private static readonly HashSet<string> _unimported = new(StringComparer.OrdinalIgnoreCase) {
    "OPEN", "CLOSE", "KILL", "INPUT", "LINE", "WRITE", "GET", "PUT", "GET$", "PUT$", "SEEK", "LOCK", "UNLOCK", "FIELD", "LSET", "RSET", "RESET",
    "NAME", "CHDIR", "MKDIR", "RMDIR", "CHDRIVE", "FILES", "LOCATE", "COLOR", "CLS", "BEEP", "SOUND", "PLAY", "SCREEN", "PSET",
    "PRESET", "CIRCLE", "PAINT", "DRAW", "VIEW", "WINDOW", "PALETTE", "PCOPY", "WIDTH", "KEY", "LPRINT", "POKEI", "POKEL",
    "OUT", "WAIT", "BLOAD", "BSAVE", "RANDOMIZE", "SLEEP", "DELAY", "SHELL", "RUN",
    "ENVIRON", "TIMER", "COM", "PEN", "STRIG", "MTIMER", "MEMSET", "ARRAY", "PUBLIC", "EXTERNAL",
    "CLEAR", "TRON", "TROFF", "MOUSE"
  };

  /// <summary>The statements that set the default type of names by their first letter.</summary>
  private static readonly HashSet<string> _defTypes = new(StringComparer.OrdinalIgnoreCase) {
    "DEFINT", "DEFLNG", "DEFQUD", "DEFSNG", "DEFDBL", "DEFEXT", "DEFSTR", "DEFBYT", "DEFWRD", "DEFDWD", "DEFFIX", "DEFBCD", "DEFFLX"
  };

  private readonly Stack<(PbAt At, PbExpr Subject)> _subjects = new();
  private int _singleLine;

  private readonly bool _pb36;

  /// <summary>Whether the program names a type parameter or type arguments, which <see cref="PbGenerics"/> then expands (#4220).</summary>
  private bool _generic;

  private PbParser(ITokenSource<PbToken> tokens, bool pb36) : base(tokens) {
    base.MaxNesting = MaxNesting;
    this._pb36 = pb36;
  }

  /// <summary>Reads a program from its tokens, of PowerBASIC 3.5 or, with <paramref name="pb36"/>, of PB-Compiler's pb36.</summary>
  /// <exception cref="PbSyntaxException">The tokens are no program of the grammar.</exception>
  public static PbProgram Parse(List<PbToken> tokens, bool pb36 = false) {
    var parser = new PbParser(new PbTokenSource(tokens), pb36);
    var program = parser.ParseProgram();
    return parser._generic ? PbGenerics.Expand(program) : program;
  }

  /// <summary>The counter of the element an array initializer fills next, and that of its ranges and spreads.</summary>
  private const string InitIndex = "PLYINITK", InitItem = "PLYINITT";

  /// <summary>pb36's <c>DEFER statement</c> (#4194).</summary>
  private PbDefer Defer(PbToken keyword, PbStatement statement)
    => this._pb36 ? new(statement, At(keyword)) : throw new PbSyntaxException(keyword.File, keyword.Line, "DEFER needs the pb36 dialect");

  /// <summary>
  /// pb36's <c>USING v = Type(args)</c> or <c>USING v AS Type</c> (#4180): <c>v</c> declared as the <c>TYPE</c>, its
  /// constructor run by the assignment, and <c>v.Dispose</c> deferred to the end of the enclosing block.
  /// </summary>
  private List<PbStatement> Using(PbToken keyword, PbToken name, PbTypeRef? type, PbExpr? value) {
    if (!this._pb36)
      throw new PbSyntaxException(keyword.File, keyword.Line, "USING needs the pb36 dialect");
    var at = At(keyword);
    if (type is null && value is not PbCall { Target: PbName constructor })
      throw new PbSyntaxException(keyword.File, keyword.Line, $"USING {name.Text} = needs a constructor call: write USING {name.Text} = <type>(...)");
    type ??= new PbTypeRef(((PbName)((PbCall)value!).Target).Name.ToUpperInvariant(), null, at);
    List<PbStatement> statements = [new PbDim(PbDeclareKind.Dim, false, false, [new PbVariable(name.Text, name.Suffix, [], false, type, false, at)], at)];
    if (value is not null)
      statements.Add(new PbAssign(new PbName(name.Text, name.Suffix, at), value, at));
    statements.Add(new PbDefer(new PbMemberCall(new PbName(name.Text, name.Suffix, at), "Dispose", "", [], at), at));
    return statements;
  }

  /// <summary>The <c>USING v AS Type(args)</c> pb36 removed.</summary>
  private List<PbStatement> UsingAsCall(PbToken keyword, PbToken name, PbToken type)
    => throw new PbSyntaxException(keyword.File, keyword.Line, this._pb36
      ? $"USING {name.Text} AS {type.Text}(...) was removed in pb36: write USING {name.Text} = {type.Text}(...) to run the constructor, as DIM {name.Text} = {type.Text}(...) does"
      : "USING needs the pb36 dialect");

  /// <summary>
  /// pb36's <c>DIM a() = { ... }</c> (#4127) as the statements PB-Compiler lowers it to: the <c>DIM</c>, from 0 to
  /// the count of the elements less one where it gives no bounds, then each element stored in turn, values, the
  /// numbers of a range <c>lo TO hi</c> up or down, and the elements of a spread <c>..arr</c>; what lies past the
  /// array's upper bound is dropped, and the elements it does not reach keep their zero.
  /// </summary>
  private List<PbStatement> Initialized(PbToken keyword, PbVariable variable, List<PbInitElement> elements) {
    if (!this._pb36)
      throw new PbSyntaxException(keyword.File, keyword.Line, "an array initializer literal ('= { ... }') needs the pb36 dialect");
    var at = At(keyword);
    var array = new PbName(variable.Name, variable.Suffix, at);
    var index = new PbName(InitIndex, "&", at);
    var item = new PbName(InitItem, "&", at);
    PbExpr Number(long value) => new PbInteger(value, "", false, 1, at);
    PbExpr Binary(PbExpr left, string operation, PbExpr right) => new PbBinary(left, operation, right, at);
    PbExpr Call(string name, PbExpr argument) => new PbCall(new PbName(name, "", at), [argument], at);
    PbStatement Set(PbExpr place, PbExpr value) => new PbAssign(place, value, at);

    // without a suffix or a type the elements give the array its type: a value itself, a range its ends, a
    // spread an element of its array
    List<PbExpr>? inferredFrom = variable.Type is null && variable.Suffix.Length == 0
      ? [.. elements.SelectMany(element => element.Spread is { } spread
        ? [new PbCall(spread, [Call("LBOUND", spread)], at)]
        : element.To is { } to ? new[] { element.Value!, to } : [element.Value!])]
      : null;

    var bounds = variable.Bounds;
    if (bounds.Count == 0) {
      // the count of the elements: a value is one, a range its numbers, a spread its array's elements
      var values = elements.Count(element => element is { To: null, Spread: null });
      PbExpr count = Number(values);
      foreach (var element in elements.Where(element => element is not { To: null, Spread: null }))
        count = Binary(count, "+", element.Spread is { } spread
          ? Binary(Binary(Call("UBOUND", spread), "-", Call("LBOUND", spread)), "+", Number(1))
          : Binary(Call("ABS", Binary(element.To!, "-", element.Value!)), "+", Number(1)));
      bounds = [new PbBound(Number(0), Binary(count, "-", Number(1)))];
    }

    PbStatement Store(PbExpr value) => new PbIf([new PbIfBranch(Binary(index, "<=", Call("UBOUND", array)), [Set(new PbCall(array, [index], at), value)])], null, at);
    var next = Set(index, Binary(index, "+", Number(1)));
    var code = new List<PbStatement> {
      new PbDim(PbDeclareKind.Dim, false, false, [variable with { Bounds = bounds, IsArray = true, Elements = inferredFrom }], at),
      Set(index, Call("LBOUND", array))
    };
    foreach (var element in elements) {
      if (element.Spread is { } spread) {
        code.Add(new PbFor(item, Call("LBOUND", spread), Call("UBOUND", spread), null, [Store(new PbCall(spread, [item], at)), next], at));
      } else if (element.To is { } to) {
        // a range runs down where it ends below its start: the step is the sign of the distance, 1 for none
        var step = Binary(Call("SGN", Binary(to, "-", element.Value!)), "OR", Number(1));
        code.Add(new PbFor(item, element.Value!, to, step, [Store(item), next], at));
      } else {
        code.Add(Store(element.Value!));
        code.Add(next);
      }
    }

    return code;
  }

  /// <summary>pb36's removed <c>[ ... ]</c> literal, which PB-Compiler refuses and asks braces for.</summary>
  private static List<PbInitElement> Bracketed(PbToken bracket) => throw BracketsRemoved(bracket);

  /// <summary>PB-Compiler's refusal of the removed <c>[ ... ]</c> literal.</summary>
  private static PbSyntaxException BracketsRemoved(PbToken bracket)
    => new(bracket.File, bracket.Line, "'[ ]' collection literals were removed in pb36: write { ... }");

  /// <summary>The loops of <see cref="ForEach"/> so far, which number their hidden counters.</summary>
  private int _eaches;

  /// <summary>
  /// pb36's <c>FOR EACH v IN array ... NEXT</c> (#4134) as the counted loop PB-Compiler lowers it to: a hidden
  /// counter from the array's <c>LBOUND</c> to its <c>UBOUND</c> that copies the element it reaches into <c>v</c>
  /// before the body.
  /// </summary>
  private PbFor ForEach(PbToken keyword, PbExpr variable, PbName array, List<PbStatement> body) {
    if (!this._pb36)
      throw new PbSyntaxException(keyword.File, keyword.Line, "FOR EACH ... IN needs the pb36 dialect");
    var at = At(keyword);
    var index = new PbName(EachIndex + ++this._eaches, "&", at);
    PbExpr Bound(string name) => new PbCall(new PbName(name, "", at), [array], at);
    return new PbFor(index, Bound("LBOUND"), Bound("UBOUND"), null, [new PbAssign(variable, new PbCall(array, [index], at), at), .. body], at);
  }

  /// <summary>A <c>FOR EACH</c> over a range, which pb36 no longer counts over (PB-Compiler's message).</summary>
  private PbName EachRange(PbToken at)
    => throw new PbSyntaxException(at.File, at.Line, this._pb36 ? "FOR EACH no longer counts over a range in pb36: write FOR v = lo TO hi [STEP s]" : "FOR EACH ... IN needs the pb36 dialect");

  /// <summary>A <c>FOR EACH</c> over a list of values, which is no source in pb36 (PB-Compiler's message).</summary>
  private PbName EachList(PbToken at)
    => throw new PbSyntaxException(at.File, at.Line, this._pb36 ? "FOR EACH expects an array, a slice or a generator" : "FOR EACH ... IN needs the pb36 dialect");

  /// <summary>A <c>FOR EACH</c> over the removed <c>[ ... ]</c> literal.</summary>
  private static PbName EachBracketed(PbToken bracket) => throw BracketsRemoved(bracket);

  /// <summary>The stem of the hidden counters of <see cref="ForEach"/>.</summary>
  private const string EachIndex = "PLYEACH";

  private static PbAt At(PbToken token) => new(token.File, token.Line);

  /// <summary>The arguments of a statement of the run-time library, a left-out one <see langword="null"/>.</summary>
  private static PbArrayStatement ArrayStatement(PbToken keyword, PbToken operation, PbToken array, PbExpr? start, PbExpr? count, List<PbArrayOption>? options)
    => new(operation.Is("SCAN"), new PbName(array.Text, array.Suffix, At(array)), start, count, options ?? [], At(keyword));

  private static List<PbExpr?> Given(List<PbArgument>? arguments) => arguments is null ? [] : [.. arguments.Select(argument => argument.Value)];

  // ---------------------------------------------------------------------------------------------
  // Tokens

  private PbToken? Take(bool matches) {
    if (!matches) {
      this.Fail();
      return null;
    }

    return this.TokenAt(this.Mark++);
  }

  /// <summary>A keyword: a name without a suffix spelled as it, without regard to case.</summary>
  protected override PbToken? ExpectKeyword(string text) {
    var token = this.Peek();
    return this.Take(token.Kind == PbTokenKind.Name && token.Suffix.Length == 0 && string.Equals(token.Text, text, StringComparison.OrdinalIgnoreCase));
  }

  /// <summary>An operator or a delimiter: a symbol spelled as it.</summary>
  protected override PbToken? ExpectOperator(string text) {
    var token = this.Peek();
    return this.Take(token.Kind == PbTokenKind.Symbol && token.Text == text);
  }

  private PbToken? Identifier() => this.Take(this.Peek() is { Kind: PbTokenKind.Name } token && !(token.Suffix.Length == 0 && _reserved.Contains(token.Text)));

  /// <summary>A label: a name that is no reserved word at the start of its line.</summary>
  private PbToken? LabelName() => this.Take(this.Peek() is { Kind: PbTokenKind.Name, LineStart: true, Suffix: "" } token && !_reserved.Contains(token.Text));

  /// <summary>A line number: an integer at the start of its line.</summary>
  private PbToken? LineNumber() => this.Take(this.Peek() is { Kind: PbTokenKind.Integer, LineStart: true, Radix: false });

  private PbToken? Shift() => this.Take(this.Peek() is { Kind: PbTokenKind.Symbol, Text: "<<" or ">>" or ">>>" or "<<>" or "<>>" or "<<<" or "|" });

  private PbToken? Compound() => this.Take(this.Peek() is { Kind: PbTokenKind.Symbol, Text: "+=" or "-=" or "*=" or "/=" or "\\=" or "^=" or "&=" or "<<=" or ">>=" or ">>>=" or "<<>=" or "<>>=" or "<<<=" or "|=" });

  private PbToken? Comparison() => this.Take(this.Peek() is { Kind: PbTokenKind.Symbol, Text: "=" or "<>" or "<" or "<=" or ">" or ">=" });

  private PbToken? Unimported() => this.Take(this.Peek() is { Kind: PbTokenKind.Name } token && _unimported.Contains(token.Text + token.Suffix));

  private PbToken? DefType() => this.Take(this.Peek() is { Kind: PbTokenKind.Name, Suffix: "" } token && _defTypes.Contains(token.Text));

  private PbToken? LineEnd() => this.Take(this.Peek().Kind is PbTokenKind.End or PbTokenKind.Eof);

  private PbToken? Any() => this.Take(this.Peek().Kind is not (PbTokenKind.End or PbTokenKind.Eof));

  /// <summary>The token at the position, consumed by nothing: what a node's line and an error's place are taken from.</summary>
  private PbToken Here() => this.Peek();

  // ---------------------------------------------------------------------------------------------
  // Errors: the frontend's messages

  private PbSyntaxException Error(string message) => new(this.Peek().File, this.Peek().Line, message);

  /// <summary>A keyword or a symbol that must follow.</summary>
  protected override Exception ForcedTokenMissing(string expected) => this.Error($"expected '{expected}' but found '{this.Peek().Describe()}'");

  /// <summary>A construct that must follow, by the rule that reads it.</summary>
  protected override Exception ForcedResultMissing(string expected) => expected switch {
    "Primary" => this.Error($"expected an expression but found '{this.Peek().Describe()}'"),
    "TypeRef" => this.Error("expected a type"),
    "NAME" => this.Error($"expected a word but found '{this.Peek().Describe()}'"),
    "IfForm" => this.Error($"expected 'THEN' but found '{this.Peek().Describe()}'"),
    "JumpWord" => this.Error($"expected 'GOTO' or 'GOSUB' but found '{this.Peek().Describe()}'"),
    "Direction" => this.Error($"expected 'LEFT' or 'RIGHT' but found '{this.Peek().Describe()}'"),
    "StatementTail" or "EndStatement" => this.Error($"unexpected '{this.Peek().Describe()}'"),
    // Every other forced construct is a name, or a rule that never fails.
    _ => this.Error($"expected a name but found '{this.Peek().Describe()}'")
  };

  /// <summary>A source nested past <see cref="MaxNesting"/> rules.</summary>
  protected override Exception NestingExceeded() => this.Error($"the program nests deeper than {MaxNesting} levels");

  // ---------------------------------------------------------------------------------------------
  // Hooks and predicates

  private void EnterSingle() => ++this._singleLine;

  private void LeaveSingle() => --this._singleLine;

  /// <summary>Whether the statement ends here: the end of the line, <c>:</c>, or <c>ELSE</c> in a single-line <c>IF</c>.</summary>
  private bool AtStatementEnd {
    get {
      var token = this.Peek();
      return token.Kind is PbTokenKind.End or PbTokenKind.Eof || token.Kind == PbTokenKind.Symbol && token.Text == ":" || this._singleLine > 0 && token.Is("ELSE");
    }
  }

  private bool more() => !this.AtStatementEnd;

  private bool at_end() => this.AtStatementEnd;

  /// <summary>Whether <c>ON</c> starts a computed jump: a <c>GOTO</c> or <c>GOSUB</c> follows on its line.</summary>
  private bool on_jump() {
    for (var index = this.Mark; this.TokenAt(index).Kind is not (PbTokenKind.End or PbTokenKind.Eof); ++index) {
      if (this.TokenAt(index).Is("GOTO") || this.TokenAt(index).Is("GOSUB"))
        return true;
    }

    return false;
  }

  /// <summary>Whether <c>GET$</c> starts the statement.</summary>
  private bool bytes_get() => this.Peek() is { Kind: PbTokenKind.Name, Suffix: "$" } token && token.Text.Equals("GET", StringComparison.OrdinalIgnoreCase);

  /// <summary>Whether <c>PUT$</c> starts the statement.</summary>
  private bool bytes_put() => this.Peek() is { Kind: PbTokenKind.Name, Suffix: "$" } token && token.Text.Equals("PUT", StringComparison.OrdinalIgnoreCase);

  // ---------------------------------------------------------------------------------------------
  // Nodes

  private static PbOpen Open(PbToken keyword, PbExpr path, PbToken mode, PbExpr number, PbExpr? length) {
    var named = mode.Text.ToUpperInvariant() switch {
      "INPUT" => PbFileMode.Input,
      "OUTPUT" => PbFileMode.Output,
      "APPEND" => PbFileMode.Append,
      "RANDOM" => PbFileMode.Random,
      "BINARY" => PbFileMode.Binary,
      _ => throw new PbSyntaxException(mode.File, mode.Line, $"unknown file mode '{mode.Text}'")
    };
    return new(path, named, number, length, At(keyword));
  }

  /// <summary><c>OPEN mode$, #n, path[, length]</c>: the mode is a string constant whose first letter names it.</summary>
  private static PbOpen LegacyOpen(PbToken keyword, PbExpr mode, PbExpr number, PbExpr path, PbExpr? length) {
    var letter = mode is PbString { Value: var text } && text.Trim().Length > 0 ? char.ToUpperInvariant(text.Trim()[0]) : ' ';
    var named = letter switch {
      'I' => PbFileMode.Input,
      'O' => PbFileMode.Output,
      'A' => PbFileMode.Append,
      'R' => PbFileMode.Random,
      'B' => PbFileMode.Binary,
      _ => throw new PbSyntaxException(keyword.File, keyword.Line, "the mode of OPEN is a string constant of I, O, A, R or B")
    };
    return new(path, named, number, length, At(keyword));
  }

  /// <summary>The program: its statements in order, the members of each <c>TYPE</c> after it as procedures of their own.</summary>
  private static PbProgram Program(List<List<PbStatement>> lines)
    => new([.. Flatten(lines).SelectMany(statement => statement is PbTypeDeclaration { TypeParameters.Count: 0 } declaration ? [declaration, .. declaration.Methods] : new[] { statement })]);

  private static PbDim Dim(PbToken keyword, PbDeclareKind kind, bool shared, bool preserve, List<PbVariable> variables, bool @virtual = false, bool common = false) => new(kind, shared, preserve, variables, At(keyword)) { Virtual = @virtual, Common = common };

  private static PbDim DimAt(PbToken keyword, bool shared, PbVariable variable, PbExpr segment) => new(PbDeclareKind.Dim, shared, false, [variable], At(keyword)) { Segment = segment };

  private static PbVariable Variable(PbToken name, PbDimensions? dimensions, PbAsClause? type)
    => new(name.Text, name.Suffix, dimensions?.Bounds ?? [], dimensions is not null, type?.Type, type?.Shared == true, At(name));

  /// <summary>The block an <c>EXIT</c> or <c>ITERATE</c> names; <c>LOOP</c> is the innermost <c>DO</c> or <c>WHILE</c> loop, both of which are <c>DO</c> loops here.</summary>
  private static string LoopKind(PbToken word) => word.Text.ToUpperInvariant() is "LOOP" or "WHILE" ? "DO" : word.Text.ToUpperInvariant();

  private static List<PbArrayName> Names(PbToken first, List<PbToken> rest) => [new(first.Text, first.Suffix), .. rest.Select(name => new PbArrayName(name.Text, name.Suffix))];

  private PbLetters Letters(PbToken from, PbToken? to) {
    if (from.Text.Length != 1 || !char.IsAsciiLetter(from.Text[0]) || to is not null && (to.Text.Length != 1 || !char.IsAsciiLetter(to.Text[0])))
      throw new PbSyntaxException(from.File, from.Line, "expected a letter or a range of letters");

    var first = char.ToUpperInvariant(from.Text[0]);
    return new(first, to is null ? first : char.ToUpperInvariant(to.Text[0]));
  }

  private static PbDefType DefType(PbToken keyword, List<PbLetters> ranges) => new(keyword.Text.ToUpperInvariant(), [.. ranges.Select(range => (range.From, range.To))], At(keyword));

  private PbData Data(PbToken data) {
    var items = new List<(string, bool)>();
    var text = data.Rest;
    var at = 0;
    while (true) {
      while (at < text.Length && text[at] is ' ' or '\t')
        ++at;
      if (at < text.Length && text[at] == '"') {
        var close = text.IndexOf('"', at + 1);
        items.Add((close < 0 ? text[(at + 1)..] : text[(at + 1)..close], true));
        at = close < 0 ? text.Length : close + 1;
        while (at < text.Length && text[at] != ',')
          ++at;
      } else {
        var comma = text.IndexOf(',', at);
        var end = comma < 0 ? text.Length : comma;
        items.Add((text[at..end].Trim(), false));
        at = end;
      }

      if (at >= text.Length)
        break;
      ++at;
    }

    return new(items, At(data));
  }

  private PbProcedure Procedure(PbToken keyword, bool isFunction, bool isDefFn, PbToken name, List<PbParameter>? parameters, PbTypeRef? returns, List<PbStatement> body)
    => new(isFunction, isDefFn, name.Text, name.Suffix, parameters ?? [], returns, false, body, At(keyword));

  /// <summary>
  /// pb36's <c>FUNCTION F(...) [AS type] = expression</c> (#4143): a function whose body is the one assignment of
  /// its result, as PB-Compiler desugars it; there is no <c>END FUNCTION</c>.
  /// </summary>
  private PbProcedure ExpressionBodied(PbToken keyword, PbToken name, List<PbParameter>? parameters, PbTypeRef? returns, PbExpr value) {
    if (!this._pb36)
      throw new PbSyntaxException(keyword.File, keyword.Line, "a FUNCTION of one expression ('FUNCTION f(...) = expression') needs the pb36 dialect");
    return this.Procedure(keyword, true, false, name, parameters, returns, [new PbAssign(new PbName(name.Text, name.Suffix, At(name)), value, At(keyword))]);
  }

  /// <summary>
  /// A variable of <c>DIM</c> with pb36's initializer <c>= value</c> (#4143), which the lowering stores after the
  /// declaration; a scalar's only, an array takes a literal <c>{ ... }</c>.
  /// </summary>
  private PbVariable WithInitializer(PbVariable variable, PbExpr? value) {
    if (value is null)
      return variable;
    if (!this._pb36)
      throw new PbSyntaxException(variable.At.File, variable.At.Line, "an initializer of DIM ('DIM x = value') needs the pb36 dialect");
    if (variable.IsArray)
      throw new PbSyntaxException(variable.At.File, variable.At.Line, $"the array '{variable.Name}' takes its initializer as a literal '{{ ... }}'");
    return variable with { Initializer = value };
  }

  private PbProcedure DefFn(PbToken keyword, PbToken name, List<PbParameter>? parameters, PbDefBody body) {
    if (!name.Text.StartsWith("FN", StringComparison.OrdinalIgnoreCase))
      throw new PbSyntaxException(name.File, name.Line, $"the name of DEF FN starts with FN: '{name.Text}'");

    var statements = body.Statements ?? [new PbAssign(new PbName(name.Text, name.Suffix, At(name)), body.Value!, At(name))];
    return new(true, true, name.Text, name.Suffix, parameters ?? [], null, false, statements, At(keyword));
  }

  /// <summary>
  /// <c>TYPE name … END TYPE</c>. Under pb36 a <c>SUB</c> or <c>FUNCTION</c> member (#4177) is lifted to the
  /// procedure <c>name.member</c> whose first parameter <c>THIS</c> is the record, passed by reference, as
  /// PB-Compiler lowers it (docs/PB36-LANGUAGE.md, "TYPE methods").
  /// </summary>
  private PbTypeDeclaration TypeDeclaration(PbToken start, PbToken name, List<PbNode> members, PbToken end, List<PbTypeParameter>? typeParameters) {
    if (end.Kind == PbTokenKind.Eof)
      throw new PbSyntaxException(start.File, start.Line, "TYPE has no END TYPE");
    var methods = new List<PbProcedure>();
    List<PbProcedure> procedures = [.. members.SelectMany(member => member switch { PbAutoProperty auto => [auto.Get, auto.Set], PbProcedure procedure => [procedure], _ => Array.Empty<PbProcedure>() })];
    foreach (var member in procedures) {
      if (!this._pb36)
        throw new PbSyntaxException(member.At.File, member.At.Line, "TYPE methods (SUB, FUNCTION and PROPERTY members) need the pb36 dialect");
      var receiver = new PbParameter(Receiver, "", false, false, new PbTypeRef(name.Text.ToUpperInvariant(), null, member.At), member.At);
      if (member.Accessor is null) {
        methods.Add(member with { Name = name.Text + "." + member.Name, Parameters = [receiver, .. member.Parameters], Member = member.Name });
        continue;
      }

      // A SET takes its type from its own AS, else from its GET.
      var parameters = member.Parameters;
      if (member.Accessor == "SET" && parameters[0].Type is null) {
        var type = procedures.FirstOrDefault(other => other.Accessor == "GET" && other.Name.Equals(member.Name, StringComparison.OrdinalIgnoreCase))?.Returns
          ?? throw new PbSyntaxException(member.At.File, member.At.Line, $"PROPERTY SET {member.Name} has no type: write PROPERTY SET {member.Name} AS <type> (or give its PROPERTY GET an AS type)");
        parameters = [parameters[0] with { Type = type }];
      }

      methods.Add(member with {
        Name = name.Text + "." + member.Accessor.ToLowerInvariant() + "_" + member.Name,
        Parameters = [receiver, .. parameters],
        Member = member.Name,
        Backing = BackingField + member.Name
      });
    }

    return new(name.Text, [.. members.OfType<PbVariable>()], At(start)) { Methods = methods, TypeParameters = this.Parameters(typeParameters) };
  }

  private const string GenericDialect = "compile-time generics ('TYPE Name OF T', 'AS Name OF type') need the pb36 dialect";

  /// <summary>The type parameters of a generic declaration (#4220), checked for the dialect and for a name given twice.</summary>
  private List<PbTypeParameter> Parameters(List<PbTypeParameter>? parameters) {
    if (parameters is null)
      return [];
    var first = parameters[0].At;
    if (!this._pb36)
      throw new PbSyntaxException(first.File, first.Line, GenericDialect);
    this._generic = true;
    var seen = new HashSet<string>(StringComparer.OrdinalIgnoreCase);
    foreach (var parameter in parameters)
      if (!seen.Add(parameter.Name))
        throw new PbSyntaxException(parameter.At.File, parameter.At.Line, $"duplicate type parameter '{parameter.Name}'");
    return parameters;
  }

  private PbTypeParameter TypeParameter(PbToken name, PbToken? constraint) {
    var bound = constraint?.Text.ToUpperInvariant();
    if (bound is not (null or "NUMERIC" or "ANY"))
      throw new PbSyntaxException(constraint!.File, constraint.Line, $"unknown constraint '{constraint.Text}' of type parameter '{name.Text}': write NUMERIC or ANY");
    return new(name.Text.ToUpperInvariant(), bound, At(name));
  }

  /// <summary>A procedure, generic where it has type parameters.</summary>
  private PbProcedure Generic(PbProcedure procedure, List<PbTypeParameter>? parameters)
    => parameters is null ? procedure : procedure with { TypeParameters = this.Parameters(parameters) };

  /// <summary>The name of a generic procedure called with its type arguments, <c>Max OF LONG</c>.</summary>
  private PbName GenericName(PbToken name, List<PbTypeRef> arguments) {
    if (!this._pb36)
      throw new PbSyntaxException(name.File, name.Line, GenericDialect);
    this._generic = true;
    return new(name.Text, name.Suffix, At(name)) { TypeArguments = arguments };
  }

  /// <summary>The stem of the hidden field a pb36 property keeps its value in, which its accessors name <c>FIELD</c>.</summary>
  internal const string BackingField = "PLYFIELD";

  /// <summary>The name a property's accessors give its hidden field.</summary>
  internal const string FieldWord = "FIELD";

  /// <summary>The parameter of a property's <c>SET</c> that holds the value it is given.</summary>
  internal const string ValueWord = "VALUE";

  /// <summary>
  /// pb36's <c>PROPERTY GET P [AS T]</c> or <c>PROPERTY SET P [AS T]</c> (#4178): a <c>FUNCTION</c> or a <c>SUB</c>
  /// taking <c>BYVAL VALUE</c>, its body the block, the one-liner's expression (a GET's result, what a SET stores in
  /// the hidden field) or, bodiless, the hidden field read or written.
  /// </summary>
  private PbProcedure Accessor(PbToken keyword, PbToken accessor, PbToken name, PbTypeRef? type, PbExpr? value, List<PbStatement>? block) {
    var at = At(keyword);
    var isGet = accessor.Is("GET");
    PbExpr Field() => new PbName(FieldWord, "", at);
    List<PbStatement> body = block ?? (isGet
      ? [new PbAssign(new PbName(name.Text, name.Suffix, at), value ?? Field(), at)]
      : [new PbAssign(Field(), value ?? new PbName(ValueWord, "", at), at)]);
    List<PbParameter> parameters = isGet ? [] : [new PbParameter(ValueWord, "", true, false, type, at)];
    return new(isGet, false, name.Text, name.Suffix, parameters, isGet ? type : null, false, body, at) { Accessor = isGet ? "GET" : "SET" };
  }

  /// <summary>pb36's <c>PROPERTY P AS T</c>: an automatic <c>GET</c> and <c>SET</c> over one hidden field.</summary>
  private PbAutoProperty AutoProperty(PbToken keyword, PbToken name, PbTypeRef type)
    => new(this.Accessor(keyword, Word(keyword, "GET"), name, type, null, null), this.Accessor(keyword, Word(keyword, "SET"), name, type, null, null), At(keyword));

  private static PbToken Word(PbToken at, string text) => new(PbTokenKind.Name, text, at.File, at.Line, at.Start.Column, at.Start.Offset);

  /// <summary>A property accessor with parentheses, which pb36 reserves for indexed properties.</summary>
  private PbNode PropertyParentheses(PbToken accessor, PbToken name) {
    var word = accessor.Text.ToUpperInvariant();
    throw new PbSyntaxException(name.File, name.Line, this.Peek().Is(")")
      ? $"a parameterless PROPERTY {word} takes no parentheses: write PROPERTY {word} {name.Text} AS <type> (parentheses are reserved for indexed properties)"
      : word == "SET"
        ? $"the explicit setter parameter was removed in pb36: write PROPERTY SET {name.Text} AS <type> and read the incoming value as VALUE"
        : $"indexed properties are not supported: write PROPERTY GET {name.Text} AS <type>");
  }

  /// <summary>A property one-liner written with <c>=&gt;</c>, which pb36 removed.</summary>
  private static PbNode PropertyArrow(PbToken accessor, PbToken name)
    => throw new PbSyntaxException(name.File, name.Line, accessor.Is("GET")
      ? $"'=>' was removed from PROPERTY one-liners in pb36: write PROPERTY GET {name.Text} AS <type> = <expression>"
      : $"'=>' was removed from PROPERTY one-liners in pb36: write PROPERTY SET {name.Text} AS <type> = <expression> (the expression, in terms of VALUE, is what gets stored)");

  /// <summary>
  /// Whether the accessor header just read opens a block: an <c>END PROPERTY</c> starts a line before the next
  /// member (<c>PROPERTY</c>, <c>SUB</c>, <c>FUNCTION name</c>) or <c>END TYPE</c>, none of which stands inside an
  /// accessor's body (PB-Compiler's HasEndPropertyAhead). A lookahead, so what it takes is given back.
  /// </summary>
  private PbToken? PropertyBlockAhead() {
    for (var index = this.Mark; ; ++index) {
      var token = this.TokenAt(index);
      if (token.Kind == PbTokenKind.Eof)
        return null;
      if (!token.LineStart)
        continue;
      if (token.Is("END") && this.TokenAt(index + 1) is var next && (next.Is("PROPERTY") || next.Is("TYPE")))
        return next.Is("PROPERTY") ? this.Take(true) : null;
      if (token.Is("PROPERTY") || token.Is("SUB") || token.Is("FUNCTION") && this.TokenAt(index + 1).Kind == PbTokenKind.Name)
        return null;
    }
  }

  /// <summary>The parameter of a <c>TYPE</c> member that names the record it is called on.</summary>
  internal const string Receiver = "THIS";

  /// <summary>pb36's call of a <c>TYPE</c> member as a statement: <c>o.M a</c>, <c>o.M(a)</c> or <c>o.M</c>.</summary>
  private static PbMemberCall? MemberCall(PbExpr subject, IReadOnlyList<PbExpr> tail, PbAt at) => subject switch {
    PbMember member => new(member.Target, member.Name, member.Suffix, tail, at),
    PbCall { Target: PbMember member } call => new(member.Target, member.Name, member.Suffix, [.. call.Arguments, .. tail], at),
    _ => null
  };

  /// <summary>pb36's <c>TYPE Name AS type</c> (#4242), another name of an existing type.</summary>
  private PbTypeAlias TypeAlias(PbToken start, PbToken name, PbTypeRef type)
    => this._pb36 ? new(name.Text, type, At(start)) : throw new PbSyntaxException(start.File, start.Line, "type aliases ('TYPE Name AS type') need the pb36 dialect");

  /// <summary>pb36's <c>ENUM Name [AS type] ... END ENUM</c> (#4242).</summary>
  private PbEnum Enumeration(PbToken start, PbToken name, PbTypeRef? type, List<PbEnumMember> members, PbToken end) {
    if (!this._pb36)
      throw new PbSyntaxException(start.File, start.Line, "ENUM declarations need the pb36 dialect");
    return end.Kind == PbTokenKind.Eof ? throw new PbSyntaxException(start.File, start.Line, "ENUM has no END ENUM") : new(name.Text, type, members, At(start));
  }

  private PbTypeDeclaration UnionDeclaration(PbToken start, PbToken name, List<PbVariable> fields, PbToken end)
    => end.Kind == PbTokenKind.Eof ? throw new PbSyntaxException(start.File, start.Line, "UNION has no END UNION") : new(name.Text, fields, At(start)) { IsUnion = true };

  private const string NullableDialect = "nullable types ('AS T?', NOTHING, '??' and '?.') need the pb36 dialect";

  /// <summary>pb36's <c>??</c> (#4208).</summary>
  private string Coalescing(PbToken keyword)
    => !this._pb36 ? throw new PbSyntaxException(keyword.File, keyword.Line, NullableDialect)
      : keyword.GluedCoalesce ? throw new PbSyntaxException(keyword.File, keyword.Line, GluedCoalesce)
      : "??";

  private const string GluedCoalesce = "a '??' glued to a value is the WORD suffix in pb36: put a space before '??' to coalesce, e.g. a ?? 15";

  /// <summary>pb36's <c>?.m</c> after an element or parentheses (#4208).</summary>
  private PbSuffix Conditional(PbToken mark, PbToken member)
    => this._pb36 ? new(member.Text, null, member.Suffix) { IsConditional = true } : throw new PbSyntaxException(mark.File, mark.Line, NullableDialect);

  /// <summary>A name in an expression; under pb36 a <c>??</c> suffix glued to a value after it is refused, as PB-Compiler refuses it.</summary>
  private PbName Named(PbToken name)
    => this._pb36 && name.GluedCoalesce
      ? throw new PbSyntaxException(name.File, name.Line, GluedCoalesce)
      : new(name.Text, name.Suffix, At(name));

  /// <summary>A type after <c>AS</c>: under pb36 a type keyword or <c>TYPE</c> with one <c>?</c>, glued or after a blank, is its nullable (#4208), and a generic one has its type arguments (#4220).</summary>
  private PbTypeRef TypeReference(PbToken name, PbExpr? length, List<PbTypeRef>? arguments, PbToken? pointer, PbToken? mark) {
    if (arguments is not null) {
      if (!this._pb36)
        throw new PbSyntaxException(name.File, name.Line, GenericDialect);
      this._generic = true;
    }

    var nullable = name.Suffix == "?" || mark is not null;
    if (nullable && !this._pb36)
      throw new PbSyntaxException(name.File, name.Line, NullableDialect);
    return new(name.Text.ToUpperInvariant(), length, At(name)) { IsPointer = pointer is not null, Arguments = arguments, IsNullable = nullable };
  }

  /// <summary>pb36's ternary <c>IF(c, a, b)</c> (#4198).</summary>
  private PbTernary Ternary(PbToken keyword, PbExpr condition, PbExpr whenTrue, PbExpr whenFalse)
    => this._pb36 ? new(condition, whenTrue, whenFalse, At(keyword)) : throw new PbSyntaxException(keyword.File, keyword.Line, "the ternary IF() needs the pb36 dialect");

  /// <summary><c>AND</c> or <c>OR</c>, or pb36's short-circuit <c>ANDALSO</c> or <c>ORELSE</c> (#4198).</summary>
  private string Logical(PbToken keyword) {
    var operation = keyword.Text.ToUpperInvariant();
    return this._pb36 || operation is "AND" or "OR" ? operation : throw new PbSyntaxException(keyword.File, keyword.Line, $"{operation} needs the pb36 dialect");
  }

  /// <summary>The statements of a block, which ends at its closing words or, where they are missing, at the end of the source with an error at the line it starts on.</summary>
  private static List<PbStatement> Block(PbToken start, List<List<PbStatement>> lines, PbToken end, string closer)
    => end.Kind == PbTokenKind.Eof ? throw new PbSyntaxException(start.File, start.Line, $"the block has no closing {closer}") : Flatten(lines);

  private static List<PbStatement> Flatten(List<List<PbStatement>> lines) {
    var statements = new List<PbStatement>();
    foreach (var line in lines)
      statements.AddRange(line);

    return statements;
  }

  private static List<PbStatement> Statements(PbPart part, PbAt at)
    => part.GoTo is { } target ? [new PbGoTo(target.Text, at)] : Flatten(part.Lines);

  private PbIfShape IfShape(PbPart first, List<PbElseIfPart> elseIfs, PbPart? otherwise, PbToken close) {
    if (close.Kind == PbTokenKind.Eof)
      throw new PbSyntaxException(close.File, (otherwise ?? (elseIfs.Count > 0 ? elseIfs[^1].Part : first)).Start!.Line, "the block has no closing END IF");

    return new(first, elseIfs, otherwise, close);
  }

  private PbIf If(PbToken keyword, PbExpr condition, PbIfShape shape) {
    var at = At(keyword);
    var branches = new List<PbIfBranch> { new(condition, Statements(shape.Then, at)) };
    foreach (var elseIf in shape.ElseIfs)
      branches.Add(new(elseIf.Condition, Flatten(elseIf.Part.Lines)));

    return new(branches, shape.Else is null ? null : Statements(shape.Else, at), at);
  }

  private PbSelectShape SelectShape(PbArm first, List<PbArm> more, PbToken close) {
    var arms = new List<PbArm>(more.Count + 1) { first };
    arms.AddRange(more);
    if (close.Kind == PbTokenKind.Eof)
      throw new PbSyntaxException(close.File, arms[^1].Part.Start!.Line, "the block has no closing END SELECT");

    return new(arms, close);
  }

  private PbSelect Select(PbToken keyword, PbExpr subject, PbSelectShape shape) {
    var cases = new List<PbCase>();
    List<PbStatement>? otherwise = null;
    foreach (var arm in shape.Arms) {
      if (arm.Clauses is { } clauses)
        cases.Add(new(clauses, Flatten(arm.Part.Lines)));
      else
        otherwise = Flatten(arm.Part.Lines);
    }

    return new(subject, cases, otherwise, At(keyword));
  }

  private static PbDo Do(PbToken keyword, PbDoTest? pre, List<PbStatement> body, PbDoTest? post) {
    if (pre is not null && post is not null)
      throw new PbSyntaxException(keyword.File, keyword.Line, "a DO loop has a test at both ends");

    return post is not null ? new(false, post.Until, post.Condition, body, At(keyword)) : new(true, pre?.Until == true, pre?.Condition, body, At(keyword));
  }

  private static PbOnJump OnJump(PbToken keyword, PbExpr selector, PbToken word, List<PbToken> labels)
    => new(selector, [.. labels.Select(label => label.Text)], word.Is("GOSUB"), At(keyword));

  private PbExpr PushSubject(PbToken start, PbExpr subject) {
    this._subjects.Push((At(start), subject));
    return subject;
  }

  private const string ShiftDialect = "shift and rotate operators (<<, >>, >>>, <<>, <>>) need the pb36 dialect";

  /// <summary>A shift or rotate operator of pb36 (#4233), checked for the dialect and for the operators pb36 removed.</summary>
  private string ShiftOperator(PbToken op) => this._pb36
    ? op.Text switch {
      "<<<" => throw new PbSyntaxException(op.File, op.Line, "'<<<' was removed in pb36: write '<<' (it is the same shift)"),
      "|" => throw new PbSyntaxException(op.File, op.Line, "'|' was removed in pb36: write OR"),
      var text => text
    }
    : throw new PbSyntaxException(op.File, op.Line, ShiftDialect);

  /// <summary>pb36's <c>target OP= value</c> (#4233), which <see cref="Finish"/> makes <c>target = target OP value</c>.</summary>
  private PbCallTail CompoundTail(PbToken op, PbExpr value) {
    if (!this._pb36)
      throw new PbSyntaxException(op.File, op.Line, "compound assignment operators (+=, -=, *=, /=, \\=, ^=, &=, <<=, >>=, >>>=, <<>=, <>>=) need the pb36 dialect");
    if (op.Text is "<<<=" or "|=")
      throw new PbSyntaxException(op.File, op.Line, op.Text == "|=" ? "'|=' was removed in pb36: write target = target OR value" : "'<<<=' was removed in pb36: write '<<=' (it is the same shift)");
    return new(true, [value]) { Compound = op.Text };
  }

  /// <summary>pb36's <c>x IN lo TO hi</c> or <c>x IN {a, lo TO hi}</c> (#4233): the OR of a test per element, <c>x</c> evaluated in each.</summary>
  private PbExpr Membership(PbExpr value, List<PbInitElement>? elements) {
    if (elements is null)
      return value;
    if (!this._pb36)
      throw new PbSyntaxException(value.At.File, value.At.Line, "membership test ('x IN lo TO hi', 'x IN {a, b, lo TO hi}') needs the pb36 dialect");
    PbExpr Test(PbInitElement element) => element.To is null
      ? new PbBinary(value, "=", element.Value!, value.At)
      : new PbBinary(new PbBinary(value, ">=", element.Value!, value.At), "AND", new PbBinary(value, "<=", element.To, value.At), value.At);
    return elements.Skip(1).Aggregate(Test(elements[0]), (tests, element) => new PbBinary(tests, "OR", Test(element), value.At));
  }

  /// <summary><c>target = target OP value</c> for a compound assignment, the target read on both sides as pbc reads it.</summary>
  private static PbAssign Compounded(PbExpr target, PbCallTail tail, PbAt at) {
    // &= appends as & does, which the parser reads as +.
    var op = tail.Compound![..^1] == "&" ? "+" : tail.Compound[..^1];
    return new PbAssign(target, new PbBinary(target, op, tail.Values[0], at), at) { Compound = tail.Compound };
  }

  private PbStatement Finish(PbCallTail tail) {
    var (at, subject) = this._subjects.Pop();
    if (tail.Compound is not null)
      return Compounded(subject, tail, at);

    if (tail.Assign) {
      // MID$(target, start[, length]) = value replaces characters of the target.
      if (subject is PbCall { Target: PbName { Name: var mid, Suffix: "$" }, Arguments: { Count: 2 or 3 } arguments } && string.Equals(mid, "MID", StringComparison.OrdinalIgnoreCase))
        return new PbMidAssign(arguments[0], arguments[1], arguments.Count == 3 ? arguments[2] : null, tail.Values[0], at);
      // ASC(target, position) = code replaces one character of the target.
      if (subject is PbCall { Target: PbName { Name: var asc, Suffix: "" }, Arguments: [var target, var position] } && string.Equals(asc, "ASC", StringComparison.OrdinalIgnoreCase))
        return new PbAscAssign(target, position, tail.Values[0], at);
      return new PbAssign(subject, tail.Values[0], at);
    }

    if (this._pb36 && MemberCall(subject, tail.Values, at) is { } member)
      return member;

    return subject switch {
      PbName name => new PbCallStatement(name.Name, name.Suffix, tail.Values, at) { TypeArguments = name.TypeArguments },
      // After type arguments the parentheses can only be the argument list's.
      PbCall { Target: PbName { TypeArguments: not null } name } call => new PbCallStatement(name.Name, name.Suffix, [.. call.Arguments, .. tail.Values], at) { TypeArguments = name.TypeArguments },
      // Without CALL, parentheses around the first argument make it an expression, passed by value.
      PbCall { Target: PbName name, Arguments: [var first] } call => new PbCallStatement(name.Name, name.Suffix, [new PbParenthesized(first, first.At), .. tail.Values], at),
      PbCall { Target: PbName name } call => new PbCallStatement(name.Name, name.Suffix, [.. call.Arguments, .. tail.Values], at),
      _ => throw new PbSyntaxException(at.File, at.Line, "expected '=' after the target of an assignment")
    };
  }

  private static PbExpr Fold(PbExpr left, List<PbOperation>? operations) {
    if (operations is null)
      return left;

    // ANDALSO and ORELSE are the ternary IF(a, b <> 0, 0) and IF(a, -1, b <> 0), as pb36 lowers them
    foreach (var operation in operations) {
      var at = left.At;
      PbExpr True() => new PbUnary("-", new PbInteger(1, "", false, 1, at), at);
      PbExpr Truth(PbExpr value) => new PbBinary(value, "<>", new PbInteger(0, "", false, 1, at), at);
      left = operation.Operator switch {
        "ANDALSO" => new PbTernary(left, Truth(operation.Right), new PbInteger(0, "", false, 1, at), at),
        "ORELSE" => new PbTernary(left, True(), Truth(operation.Right), at),
        "??" => new PbCoalesce(left, operation.Right, at),
        _ => new PbBinary(left, operation.Operator, operation.Right, at)
      };
    }

    return left;
  }

  private PbExpr Suffixes(PbExpr primary, List<PbSuffix>? suffixes) {
    if (suffixes is null)
      return primary;

    var first = true;
    foreach (var suffix in suffixes) {
      // pb36's x?.m (#4208): a single '?' before a member is the null-conditional access, not a BYTE suffix
      if (first && this._pb36 && primary is PbName { Suffix: "?" } nullable && suffix.Member is { } conditional)
        primary = new PbNullMember(nullable with { Suffix = "" }, conditional, suffix.Suffix, primary.At);
      else if (suffix.IsConditional)
        primary = new PbNullMember(primary, suffix.Member!, suffix.Suffix, primary.At);
      else
        primary = suffix.Member is { } member ? new PbMember(primary, member, primary.At, suffix.Suffix) : new PbCall(primary, suffix.Arguments!, primary.At);
      first = false;
    }

    return primary;
  }

}
