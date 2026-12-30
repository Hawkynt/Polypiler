using System;
using System.Collections.Generic;
using System.Globalization;
using System.Linq;
using Polypiler.Core.Syntax;

namespace Polypiler.Core.Frontends.X86.Asm.Syntax;

/// <summary>
/// The parser of Intel-syntax x86 assembler text, generated from <c>asm-x86.pgram</c> - the NASM
/// language of the NASM manual, chapter 3, for the accepted subset - into
/// <c>X86AsmGrammarParser.g.cs</c>. This is the hand-written half: the lexer as the token source,
/// the names told apart by the tables (mnemonics, registers, prefixes, size keywords, refused
/// words), keywords matched without regard to case, the values of numbers and strings, the normal
/// form of a memory operand, and the messages of the refusals. After the parse,
/// <see cref="AsmChecks"/> checks what a line alone cannot show: the registers a mode has and the
/// symbols a file defines.
/// </summary>
public sealed partial class X86AsmGrammarParser {

  private X86AsmGrammarParser(List<AsmToken> tokens) : base(new ListSource(tokens)) {
  }

  /// <summary>Parses a source file and checks it.</summary>
  /// <param name="text">The source.</param>
  /// <returns>Its lines that carry a label or a statement.</returns>
  /// <exception cref="X86AsmException">The text is not assembler text of the accepted subset.</exception>
  public static AsmListing ReadSource(string text) => Read(AsmLexer.Source(text), static parser => parser.ParseSource());

  /// <summary>Parses a NASM listing (<c>nasm -l</c>) and checks its source.</summary>
  /// <param name="text">The listing.</param>
  /// <returns>Its lines that carry a label or a statement, each with its columns.</returns>
  /// <exception cref="X86AsmException">The text is not a listing of assembler text of the accepted subset.</exception>
  public static AsmListing ReadListing(string text) => Read(AsmLexer.Listing(text), static parser => parser.ParseListing());

  private static AsmListing Read(List<AsmToken> tokens, Func<X86AsmGrammarParser, AsmListing> start) {
    AsmListing listing;
    try {
      listing = start(new X86AsmGrammarParser(tokens));
    } catch (SyntaxNestingException exception) {
      throw new X86AsmException(AsmDiagnostics.Syntax, new(exception.Position.Line, exception.Position.Column), exception.Position.Line,
        "the expression is nested too deeply");
    }

    AsmChecks.Check(listing);
    return listing;
  }

  /// <summary>A binary operator and its right operand, before the fold.</summary>
  private sealed record AsmOperation(AsmToken Operator, AsmExpression Right);

  private sealed class ListSource(List<AsmToken> tokens) : ITokenSource<AsmToken> {

    private int _next;

    public AsmToken Next() => tokens[Math.Min(this._next++, tokens.Count - 1)];

  }

  // ---------------------------------------------------------------------------------------------
  // Tokens

  private AsmToken? Symbol() {
    var token = this.Peek();
    return this.Take(token.Kind == AsmTokenKind.Name && (token.Text[0] == '$' || !AsmTables.IsReserved(token.Word)));
  }

  private AsmToken? AnyName() => this.Take(this.Peek().Kind == AsmTokenKind.Name);

  private AsmToken? Register() => this.TakeWord(AsmTables.Registers.ContainsKey);

  private AsmToken? Mnemonic() => this.TakeWord(AsmTables.Mnemonics.Contains);

  private AsmToken? Prefix() => this.TakeWord(AsmTables.Prefixes.Contains);

  private AsmToken? Size() => this.TakeWord(AsmTables.Sizes.Contains);

  private AsmToken? Refused() => this.TakeWord(static word => AsmTables.RefusedWords.Contains(word) || AsmTables.IsRefusedRegister(word));

  private AsmToken? RefusedWord() => this.TakeWord(AsmTables.RefusedWords.Contains);

  private AsmToken Here() => this.Peek();

  private AsmToken? TakeWord(Func<string, bool> listed) {
    var token = this.Peek();
    return this.Take(token.Kind == AsmTokenKind.Name && listed(token.Word));
  }

  private AsmToken? Take(bool matches) {
    if (!matches) {
      this.Fail();
      return null;
    }

    var token = this.Peek();
    this.Mark++;
    return token;
  }

  /// <summary>A keyword of the grammar: a name, matched without regard to case (NASM manual 3.1).</summary>
  protected override AsmToken? ExpectKeyword(string text) {
    var token = this.Peek();
    return this.Take(token.Kind == AsmTokenKind.Name && token.Word == text);
  }

  /// <summary>An operator of the grammar, matched exactly.</summary>
  protected override AsmToken? ExpectOperator(string text) {
    var token = this.Peek();
    return this.Take(token.Kind == AsmTokenKind.Operator && token.Text == text);
  }

  // ---------------------------------------------------------------------------------------------
  // Errors

  /// <summary>A missing token: <c>expected 'x', found 'y'</c>, or the lexer's message where the token is an error.</summary>
  protected override Exception ForcedTokenMissing(string expected) => this.Missing($"'{expected}'");

  /// <summary>A missing rule, by what it reads.</summary>
  protected override Exception ForcedResultMissing(string expected) => this.Missing(expected switch {
    "EOL" => "the end of the line",
    "NUMBER" => "a number",
    "ANYNAME" or "NameList" => "a name",
    "Operand" => "an operand",
    "DataItem" => "a data item",
    "TimesBody" => "an instruction or a data directive",
    _ => "an expression"
  });

  private X86AsmException Missing(string expected) {
    var token = this.Peek();
    return Error(token, token.Kind == AsmTokenKind.Error ? token.Text : $"expected {expected}, found {Describe(token)}");
  }

  // The lexer ends every line, the last one too, with EOL: no rule finds the end of the input where it wanted more.
  private static string Describe(AsmToken token) => token.Kind == AsmTokenKind.Eol ? "the end of the line" : $"'{token.Text}'";

  private static X86AsmException Error(AsmToken token, string message)
    => new(AsmDiagnostics.Syntax, At(token), token.LogicalLine, message);

  private Exception Outside(AsmToken token) => new X86AsmException(AsmDiagnostics.Outside, At(token), token.LogicalLine, token.Text);

  private Exception Outside(AsmToken token, string what)
    => new X86AsmException(AsmDiagnostics.Outside, At(token), token.LogicalLine, $"{what} {token.Text}");

  private Exception UnknownMnemonic(AsmToken token) => new X86AsmException(AsmDiagnostics.UnknownMnemonic, At(token), token.LogicalLine, token.Text);

  // ---------------------------------------------------------------------------------------------
  // Nodes

  private static AsmPosition At(AsmToken token) => new(token.Start.Line, token.Start.Column);

  private static string Lower(AsmToken token) => token.Word;

  private static string SymbolName(AsmToken token) => token.Text[0] == '$' ? token.Text[1..] : token.Text;

  private static List<string> Names(List<AsmToken> tokens) => tokens.ConvertAll(SymbolName);

  private static List<T> Cons<T>(T first, IReadOnlyList<T> rest) {
    var list = new List<T>(rest.Count + 1) { first };
    list.AddRange(rest);
    return list;
  }

  /// <summary>An operand and the operations after it, folded to the left: <c>1 - 2 - 3</c> is <c>(1 - 2) - 3</c>.</summary>
  private static AsmExpression Fold(AsmExpression first, IReadOnlyList<AsmOperation> operations) {
    var result = first;
    foreach (var operation in operations)
      result = new AsmBinary(result.At, operation.Operator.Text, result, operation.Right);

    return result;
  }

  private AsmListing Listing(IReadOnlyList<AsmLine> lines) => new(lines.Where(line => line.Label is not null || line.Statement is not null).ToList());

  private AsmLine Line(AsmToken here, AsmToken? label, AsmStatement? statement) {
    if (statement is AsmEqu && label is null)
      throw Error(here, "'equ' must follow a label");

    if (label is not null && label.Text.StartsWith("..", StringComparison.Ordinal) && !label.Text.StartsWith("..@", StringComparison.Ordinal))
      throw Error(label, $"'{label.Text}' is not a special symbol NASM knows");

    return new AsmLine(At(here), label is null ? null : SymbolName(label), statement);
  }

  private AsmLine Columns(AsmLine line, AsmToken number, AsmToken? address, AsmToken? bytes) {
    if (address is not null && !ulong.TryParse(address.Text, NumberStyles.AllowHexSpecifier, CultureInfo.InvariantCulture, out _))
      throw Error(address, $"'{address.Text}' is not a listing address");

    return line with {
      Listing = new AsmListingColumns(int.Parse(number.Text, CultureInfo.InvariantCulture),
        address is null ? null : ulong.Parse(address.Text, NumberStyles.AllowHexSpecifier, CultureInfo.InvariantCulture), bytes?.Text)
    };
  }

  private AsmBits Bits(AsmToken keyword, AsmToken number) {
    var value = this.Number(number).Value;
    return value is 16 or 32 or 64
      ? new AsmBits(At(keyword), (int)value)
      : throw Error(number, $"bits must be 16, 32 or 64, found '{number.Text}'");
  }

  private AsmInstruction Instruction(AsmToken here, IReadOnlyList<AsmToken> prefixes, AsmToken? mnemonic, IReadOnlyList<AsmOperand>? operands)
    => new(At(here), prefixes.Select(Lower).ToList(), mnemonic is null ? null : Lower(mnemonic), operands ?? []);

  private AsmRegisterOperand RegisterOperand(AsmToken token) {
    var name = Lower(token);
    var register = AsmTables.Registers[name];
    return register.Kind == AsmRegisterKind.InstructionPointer
      ? throw Error(token, $"'{name}' can only address memory")
      : new AsmRegisterOperand(At(token), name, register.Width);
  }

  /// <summary>An immediate's expression, which holds no register: NASM reads one only inside brackets.</summary>
  private AsmExpression Immediate(AsmExpression expression)
    => FirstRegister(expression) is { } register
      ? throw new X86AsmException(AsmDiagnostics.Syntax, register.At, this.Peek().LogicalLine, $"register '{register.Name}' outside the brackets of a memory operand")
      : expression;

  private static AsmRegisterReference? FirstRegister(AsmExpression expression) => expression switch {
    AsmRegisterReference register => register,
    AsmUnary unary => FirstRegister(unary.Operand),
    AsmBinary binary => FirstRegister(binary.Left) ?? FirstRegister(binary.Right),
    _ => null
  };

  /// <summary>
  /// The value of a numeric constant in one of NASM's spellings (manual 3.4.1): a prefix <c>0x 0h</c>,
  /// <c>0d 0t</c>, <c>0o 0q</c>, <c>0b 0y</c>, or a suffix <c>h x</c>, <c>d t</c>, <c>o q</c>,
  /// <c>b y</c>, else decimal; underscores separate digits. The <c>$</c> prefix is refused, as NASM's
  /// number-deprecated-hex warning is under <c>-Werror</c>. A value past 64 bits is refused, as
  /// NASM's number-overflow warning is under <c>-Werror</c>.
  /// </summary>
  private AsmNumber Number(AsmToken token) {
    var text = token.Text.Replace("_", "", StringComparison.Ordinal).ToLowerInvariant();
    if (text[0] == '$')
      throw Error(token, $"the $ prefix of hexadecimal numbers is deprecated, found '{token.Text}'");

    var (radix, digits) = text switch {
      ['0', 'x' or 'h', .. var rest] => (16, rest),
      ['0', 'd' or 't', .. var rest] => (10, rest),
      ['0', 'o' or 'q', .. var rest] => (8, rest),
      ['0', 'b' or 'y', .. var rest] => (2, rest),
      [.. var rest, 'h' or 'x'] => (16, rest),
      [.. var rest, 'd' or 't'] => (10, rest),
      [.. var rest, 'o' or 'q'] => (8, rest),
      [.. var rest, 'b' or 'y'] => (2, rest),
      _ => (10, text)
    };
    UInt128 value = 0;
    foreach (var c in digits) {
      var digit = c <= '9' ? c - '0' : c - 'a' + 10;
      if (c is < '0' or > '9' and < 'a' or > 'z' || digit >= radix)
        throw Error(token, $"'{token.Text}' is not a valid number");

      value = value * (uint)radix + (uint)digit;
      if (value > ulong.MaxValue)
        throw Error(token, $"'{token.Text}' does not fit in 64 bits");
    }

    return digits.Length == 0 ? throw Error(token, $"'{token.Text}' is not a valid number") : new AsmNumber(At(token), (ulong)value);
  }

  /// <summary>A character constant or string: the characters between the quotes; a backquoted string, whose escapes the subset leaves out, is refused.</summary>
  private AsmCharacters Characters(AsmToken token)
    => token.Text[0] == '`'
      ? throw new X86AsmException(AsmDiagnostics.Outside, At(token), token.LogicalLine, "backquoted string")
      : new AsmCharacters(At(token), token.Text[1..^1]);

  // ---------------------------------------------------------------------------------------------
  // Memory operands (NASM manual 3.3)

  /// <summary>
  /// The normal form of the address in brackets: the expression's terms of + and - are split into
  /// registers - alone, or times a number - and the rest, the displacement. One register times 2, 4
  /// or 8 is the index; with no scaled register the first is the base and the second the index;
  /// a register times 3, 5 or 9 alone is base and index (<c>[eax*5]</c> is <c>[eax+eax*4]</c>).
  /// <c>esp</c>/<c>rsp</c> is never an index, so it trades places with the base. 16-bit addresses
  /// pair <c>bx</c> or <c>bp</c> with <c>si</c> or <c>di</c>. A constant displacement is folded, and 0
  /// is none.
  /// </summary>
  private AsmMemory Memory(AsmToken open, AsmToken? relative, AsmToken? segment, AsmExpression expression) {
    if (segment is not null && AsmTables.Registers[Lower(segment)].Kind != AsmRegisterKind.Segment)
      throw Error(segment, $"'{Lower(segment)}' is not a segment register");

    var registers = new List<(AsmRegisterReference Register, ulong Factor)>();
    var rest = new List<(AsmExpression Term, bool Negative)>();
    this.Terms(open, expression, false, registers, rest);
    var scaled = registers.Where(term => term.Factor != 1).ToList();
    var plain = registers.Where(term => term.Factor == 1).Select(term => term.Register).ToList();
    string? index = null;
    string? @base = null;
    var scale = 1;
    if (scaled.Count > 1)
      throw EffectiveAddress(open, scaled[1].Register, "an address may contain at most one index register");

    if (scaled.Count == 1) {
      var (register, factor) = scaled[0];
      if (factor is 3 or 5 or 9 && plain.Count == 0) {
        (@base, index, scale) = (register.Name, register.Name, (int)factor - 1);
      } else if (factor is 2 or 4 or 8) {
        (index, scale) = (register.Name, (int)factor);
      } else {
        throw EffectiveAddress(open, register, "scale must be 1, 2, 4 or 8");
      }

      if (plain.Count > 1)
        throw EffectiveAddress(open, plain[1], "too many registers");

      @base ??= plain.FirstOrDefault()?.Name;
    } else if (plain.Count > 2) {
      throw EffectiveAddress(open, plain[2], "too many registers");
    } else {
      @base = plain.ElementAtOrDefault(0)?.Name;
      index = plain.ElementAtOrDefault(1)?.Name;
    }

    (@base, index) = this.Arrange(open, registers, @base, index, scale);
    return new AsmMemory(At(open), null, segment is null ? null : Lower(segment), relative is not null, @base, index, index is null ? 1 : scale, Displacement(rest));
  }

  private void Terms(AsmToken open, AsmExpression expression, bool negative, List<(AsmRegisterReference, ulong)> registers, List<(AsmExpression, bool)> rest) {
    switch (expression) {
      case AsmBinary { Operator: "+" or "-" } sum:
        this.Terms(open, sum.Left, negative, registers, rest);
        this.Terms(open, sum.Right, negative ^ sum.Operator == "-", registers, rest);
        return;
      case AsmRegisterReference register when !negative:
        registers.Add((register, 1));
        return;
      case AsmBinary { Operator: "*", Left: AsmRegisterReference register, Right: AsmNumber factor } when !negative:
        registers.Add((register, factor.Value));
        return;
      case AsmBinary { Operator: "*", Left: AsmNumber factor, Right: AsmRegisterReference register } when !negative:
        registers.Add((register, factor.Value));
        return;
    }

    if (FirstRegister(expression) is { } misplaced)
      throw EffectiveAddress(open, misplaced, "a register may only be added, or multiplied by a number");

    rest.Add((expression, negative));
  }

  private (string? Base, string? Index) Arrange(AsmToken open, List<(AsmRegisterReference Register, ulong Factor)> registers, string? @base, string? index, int scale) {
    var first = registers.Count == 0 ? null : registers[0].Register;
    foreach (var (register, _) in registers) {
      var entry = AsmTables.Registers[register.Name];
      if (entry.Kind == AsmRegisterKind.Segment || entry.Width == 8)
        throw EffectiveAddress(open, register, $"'{register.Name}' cannot address memory");

      if (entry.Width != AsmTables.Registers[first!.Name].Width)
        throw EffectiveAddress(open, register, "the registers of an address must have one width");
    }

    if (@base == "rip" || index == "rip")
      return index is null ? (@base, null) : throw EffectiveAddress(open, first!, "'rip' cannot be combined with another register");

    if (first is not null && AsmTables.Registers[first.Name].Width == 16) {
      if (@base is "si" or "di" && index is null or "bx" or "bp")
        (@base, index) = (index, @base);

      var valid = (@base is null or "bx" or "bp") && (index is null or "si" or "di") && scale == 1;
      return valid ? (@base, index) : throw EffectiveAddress(open, first, "a 16-bit address pairs bx or bp with si or di");
    }

    if (index is "esp" or "rsp") {
      if (scale != 1 || @base is "esp" or "rsp")
        throw EffectiveAddress(open, first!, $"'{index}' cannot be an index register");

      (@base, index) = (index, @base);
    }

    return (@base, index);
  }

  private X86AsmException EffectiveAddress(AsmToken open, AsmRegisterReference register, string message)
    => new(AsmDiagnostics.Syntax, register.At, open.LogicalLine, $"invalid effective address: {message}");

  private static AsmExpression? Displacement(List<(AsmExpression Term, bool Negative)> terms) {
    if (terms.Count == 0)
      return null;

    if (terms.All(term => term.Term is AsmNumber)) {
      var sum = terms.Aggregate(0UL, (total, term) => term.Negative ? total - ((AsmNumber)term.Term).Value : total + ((AsmNumber)term.Term).Value);
      return sum == 0 ? null : new AsmNumber(terms[0].Term.At, sum);
    }

    var (head, negative) = terms[0];
    var result = negative ? new AsmUnary(head.At, "-", head) : head;
    foreach (var (term, minus) in terms.Skip(1))
      result = new AsmBinary(result.At, minus ? "-" : "+", result, term);

    return result;
  }

}
