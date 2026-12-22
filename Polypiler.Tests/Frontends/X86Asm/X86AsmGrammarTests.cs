using System;
using System.Linq;
using NUnit.Framework;
using Polypiler.Core.Frontends.X86.Asm;
using Polypiler.Core.Frontends.X86.Asm.Syntax;

namespace Polypiler.Tests.Frontends.X86Asm;

/// <summary>
/// The lexer, the tables and the hand-written half of the x86 assembler grammar (#1684), case by
/// case: every spelling of a line the corpus and the probes leave out, and every refusal by its
/// message and place.
/// </summary>
[TestFixture]
public sealed class X86AsmGrammarTests {

  private static AsmListing Read(string text) => X86AsmGrammarParser.ReadSource(text);

  private static AsmStatement Statement(string text) => Read(text).Lines.Single().Statement!;

  private static X86AsmException Refusal(string text) => Assert.Throws<X86AsmException>(() => Read(text))!;

  // ---------------------------------------------------------------------------------------------
  // Lines and labels

  /// <summary>A preprocessor directive is named whole, the % of a macro-local name included.</summary>
  [TestCase("%%local: nop", "%%local")]
  [TestCase("  %if 1", "%if")]
  [TestCase("%", "%")]
  public void APreprocessorDirective_IsNamed(string text, string name)
    => Assert.That(Refusal(text).Message, Is.EqualTo($"assembler construct '{name}' is outside the accepted subset"));

  /// <summary>A label without its colon stands before every kind of statement.</summary>
  [TestCase("foo rep movsb", typeof(AsmInstruction))]
  [TestCase("foo db 1", typeof(AsmData))]
  [TestCase("foo resw 2", typeof(AsmReserve))]
  [TestCase("foo times 2 nop", typeof(AsmTimes))]
  [TestCase("foo equ 3", typeof(AsmEqu))]
  public void ALabelWithoutColon_PrecedesAStatement(string text, Type statement) {
    var line = Read(text).Lines.Single();
    Assert.That((line.Label, line.Statement!.GetType()), Is.EqualTo(("foo", statement)));
  }

  /// <summary>A refused word after a label without colon is refused by name, not read as a mnemonic.</summary>
  [Test]
  public void ALabelWithoutColon_BeforeARefusedWord_IsRefusedByName()
    => Assert.That(Refusal("blob incbin \"x\"").Message, Is.EqualTo("assembler construct 'incbin' is outside the accepted subset"));

  /// <summary>A line of a label alone, with its colon, is kept; an empty line is not.</summary>
  [Test]
  public void ALabelAlone_IsKept_AndEmptyLinesAreNot()
    => Assert.That(Read("\n\nfoo:\n\n").Lines.Select(line => (line.At, line.Label, line.Statement)), Is.EqualTo(new[] { (new AsmPosition(3, 1), (string?)"foo", (AsmStatement?)null) }));

  /// <summary>Lines end with LF or CR LF, and a continuation with either.</summary>
  [Test]
  public void LineBreaks_AreLfOrCrLf() {
    var listing = Read("nop\r\nnop\r\nmov ax, 1 + \\\r\n 2\r\n");
    Assert.That(listing.Lines.Select(line => line.At.Line), Is.EqualTo(new[] { 1, 2, 3 }));
    Assert.That(((AsmImmediate)((AsmInstruction)listing.Lines[2].Statement!).Operands[1]).Value, Is.TypeOf<AsmBinary>());
  }

  /// <summary>A backslash before the end of the file continues nothing; one inside a line is a stray character.</summary>
  [Test]
  public void Backslashes_ContinueOnlyAtTheEndOfALine() {
    Assert.That(Read("nop \\").Lines, Has.Count.EqualTo(1));
    Assert.That(Refusal("nop \\ nop").Message, Is.EqualTo("assembler syntax: unexpected character '\\'"));
  }

  /// <summary>A comment that ends with a backslash swallows the next line, CR LF or not, as NASM's joined lines do.</summary>
  [TestCase("nop ; x \\\nret\n")]
  [TestCase("nop ; x \\\r\nret\r\n")]
  public void ACommentContinuation_SwallowsTheNextLine(string text)
    => Assert.That(Read(text).Lines.Select(line => ((AsmInstruction)line.Statement!).Mnemonic), Is.EqualTo(new[] { "nop" }));

  /// <summary>Form feeds, vertical tabs and a lone CR are blanks.</summary>
  [Test]
  public void OtherBlanks_AreSkipped() => Assert.That(Read("\fnop\v\r\n").Lines, Has.Count.EqualTo(1));

  /// <summary>The <c>..@</c> labels and <c>$</c>-escaped names are symbols; other <c>..</c> names are not.</summary>
  [Test]
  public void SpecialNames_AreCheckedOnTheirLabel() {
    Assert.That(Read("..@x: jmp ..@x").Lines.Single().Label, Is.EqualTo("..@x"));
    Assert.That(Refusal("..start:").Message, Is.EqualTo("assembler syntax: '..start' is not a special symbol NASM knows"));
  }

  // ---------------------------------------------------------------------------------------------
  // Directives

  /// <summary>The directives of the subset, each with its node.</summary>
  [Test]
  public void TheDirectives_ReadAsTheirNodes() {
    var lines = Read("segment .data\nsection .text\nglobal a, b\nextern c\nalign 16\nalign 4, nop\nbits 64\norg 0x7c00\na:\nb:\nresq 1\n").Lines;
    Assert.That(lines[0].Statement, Is.EqualTo(new AsmSection(new(1, 1), ".data")));
    Assert.That(lines[1].Statement, Is.EqualTo(new AsmSection(new(2, 1), ".text")));
    Assert.That(lines[4].Statement, Is.EqualTo(new AsmAlign(new(5, 1), new AsmNumber(new(5, 7), 16), null)));
    Assert.That(lines[6].Statement, Is.EqualTo(new AsmBits(new(7, 1), 64)));
    Assert.That(lines[7].Statement, Is.EqualTo(new AsmOrg(new(8, 1), new AsmNumber(new(8, 5), 0x7c00))));
    Assert.That(lines[10].Statement, Is.EqualTo(new AsmReserve(new(11, 1), "resq", new AsmNumber(new(11, 6), 1))));
    Assert.That(((AsmSymbols)lines[3].Statement!).Directive, Is.EqualTo("extern"));
    Assert.That(((AsmSymbols)lines[2].Statement!).Names, Is.EqualTo(new[] { "a", "b" }));
    Assert.That(((AsmAlign)lines[5].Statement!).Fill, Is.TypeOf<AsmInstruction>());
  }

  /// <summary>A data list ends with a string or with a comma, which NASM ignores; a comma before another comma is a missing item.</summary>
  [Test]
  public void DataLists_EndWithAStringOrAComma() {
    Assert.That(((AsmData)Statement("db 1, \"ab\"")).Items.Last(), Is.EqualTo(new AsmCharacters(new(1, 7), "ab")));
    Assert.That(((AsmData)Statement("dd 1, 2,")).Items, Has.Count.EqualTo(2));
    Assert.That(((AsmData)Statement("db 'a' + 1")).Items.Single(), Is.TypeOf<AsmBinary>());
    Assert.That(Refusal("db 1,,").Message, Is.EqualTo("assembler syntax: expected a data item, found ','"));
  }

  /// <summary>Every refusal of a directive's operand, by its message.</summary>
  [TestCase("bits", "expected a number, found the end of the line")]
  [TestCase("bits 128", "bits must be 16, 32 or 64, found '128'")]
  [TestCase("section", "expected a name, found the end of the line")]
  [TestCase("extern 1", "expected a name, found '1'")]
  [TestCase("times 2", "expected an instruction or a data directive, found the end of the line")]
  [TestCase("equ 1", "'equ' must follow a label")]
  [TestCase("org", "expected an expression, found the end of the line")]
  public void ADirectiveWithoutItsOperand_IsRefused(string text, string message)
    => Assert.That(Refusal(text).Message, Is.EqualTo("assembler syntax: " + message));

  // ---------------------------------------------------------------------------------------------
  // Instructions and operands

  /// <summary>Prefixes stand before a mnemonic or alone.</summary>
  [Test]
  public void Prefixes_StandBeforeAMnemonicOrAlone() {
    Assert.That(Statement("LOCK REP stosb"), Is.EqualTo(new AsmInstruction(new(1, 1), ["lock", "rep"], "stosb", [])).Using<AsmInstruction>(SameInstruction));
    Assert.That(Statement("repne"), Is.EqualTo(new AsmInstruction(new(1, 1), ["repne"], null, [])).Using<AsmInstruction>(SameInstruction));
  }

  private static bool SameInstruction(AsmInstruction left, AsmInstruction right)
    => left.At == right.At && left.Mnemonic == right.Mnemonic && left.Prefixes.SequenceEqual(right.Prefixes) && left.Operands.Count == right.Operands.Count;

  /// <summary>The operand forms: register, sized and plain memory, sized immediate, distance.</summary>
  [Test]
  public void TheOperandForms_ReadAsTheirNodes() {
    var mov = (AsmInstruction)Statement("mov ax, word ptr [bx]");
    Assert.That(mov.Operands, Is.EqualTo(new AsmOperand[] {
      new AsmRegisterOperand(new(1, 5), "ax", 16),
      new AsmMemory(new(1, 9), "word", null, false, "bx", null, 1, null)
    }));
    var push = (AsmInstruction)Statement("push qword ptr 4");
    Assert.That(push.Operands.Single(), Is.EqualTo(new AsmImmediate(new(1, 6), "qword", null, new AsmNumber(new(1, 16), 4))));
    var jump = (AsmInstruction)Statement("x: jmp near x");
    Assert.That(jump.Operands.Single(), Is.EqualTo(new AsmImmediate(new(1, 8), null, "near", new AsmSymbolReference(new(1, 13), "x"))));
  }

  /// <summary>Every refusal of an operand, by its message.</summary>
  [TestCase("mov ax,", "expected an operand, found the end of the line")]
  [TestCase("mov ax, [", "expected an expression, found the end of the line")]
  [TestCase("mov ax, [bx", "expected ']', found the end of the line")]
  [TestCase("mov ax, rip", "'rip' can only address memory")]
  [TestCase("mov ax, 1+bx", "register 'bx' outside the brackets of a memory operand")]
  [TestCase("mov ax, -bx", "register 'bx' outside the brackets of a memory operand")]
  [TestCase("mov ax, [ax:bx]", "'ax' is not a segment register")]
  public void AMalformedOperand_IsRefused(string text, string message)
    => Assert.That(Refusal(text).Message, Is.EqualTo("assembler syntax: " + message));

  /// <summary>A register file outside the subset is refused by name as an operand.</summary>
  [TestCase("mov eax, mm0", "mm0")]
  [TestCase("mov eax, st7", "st7")]
  [TestCase("mov dr7, eax", "dr7")]
  public void ARefusedRegister_IsRefusedByName(string text, string name)
    => Assert.That((Refusal("bits 32\n" + text).Code, Refusal("bits 32\n" + text).Message), Is.EqualTo(("PLY3781", $"assembler construct '{name}' is outside the accepted subset")));

  /// <summary>A mnemonic the table does not list is named; so is a word that stands where a mnemonic should.</summary>
  [TestCase("movaps xmm0, xmm1", "movaps")]
  [TestCase("eax", "eax")]
  [TestCase("x: y: nop", "y")]
  public void AnUnknownMnemonic_IsNamed(string text, string name) {
    var refusal = Refusal(text);
    Assert.That((refusal.Code, refusal.Message), Is.EqualTo(("PLY3782", $"'{name}' is not a known x86 mnemonic")));
  }

  // ---------------------------------------------------------------------------------------------
  // Memory operands (test-design row 3)

  private static AsmMemory Memory(string text, int bits = 32)
    => (AsmMemory)((AsmInstruction)Read($"bits {bits}\nlea eax, {text}\nlabel:\n").Lines[1].Statement!).Operands[1];

  /// <summary>The normal forms: base, index and scale whatever the order of the terms; constants folded; 0 dropped.</summary>
  [TestCase("[ebx+ecx*1]", "ebx", "ecx", 1)]
  [TestCase("[ebx+ecx*2+0]", "ebx", "ecx", 2)]
  [TestCase("[8*ecx]", null, "ecx", 8)]
  [TestCase("[ecx*2]", null, "ecx", 2)]
  [TestCase("[esp+ebx]", "esp", "ebx", 1)]
  [TestCase("[ebx+esp]", "esp", "ebx", 1)]
  [TestCase("[eax*9]", "eax", "eax", 8)]
  [TestCase("[5]", null, null, 1)]
  public void AMemoryOperand_HasItsNormalForm(string text, string? @base, string? index, int scale) {
    var memory = Memory(text);
    Assert.That((memory.Base, memory.Index, memory.Scale), Is.EqualTo((@base, index, scale)));
  }

  /// <summary>A displacement of constants is folded, wrapping modulo 2^64; one with a symbol keeps its terms in order.</summary>
  [Test]
  public void ADisplacement_IsFoldedOrKept() {
    Assert.That(Memory("[ebx+1-2]").Displacement, Is.EqualTo(new AsmNumber(new(2, 15), ulong.MaxValue)));
    Assert.That(Memory("[ebx-label]").Displacement, Is.EqualTo(new AsmUnary(new(2, 15), "-", new AsmSymbolReference(new(2, 15), "label"))));
    Assert.That(Memory("[label-1+ebx]").Displacement, Is.EqualTo(new AsmBinary(new(2, 11), "-", new AsmSymbolReference(new(2, 11), "label"), new AsmNumber(new(2, 17), 1))));
  }

  /// <summary>The 16-bit forms pair bx or bp with si or di, either order; si or di alone is the index.</summary>
  [TestCase("[si+bp]", "bp", "si")]
  [TestCase("[di]", null, "di")]
  [TestCase("[bp+8]", "bp", null)]
  public void A16BitAddress_PairsItsRegisters(string text, string? @base, string? index) {
    var memory = Memory(text, 16);
    Assert.That((memory.Base, memory.Index), Is.EqualTo((@base, index)));
  }

  /// <summary><c>rel</c> and <c>rip</c> address relative to the instruction pointer.</summary>
  [Test]
  public void RipRelative_IsKept() {
    Assert.That(Memory("[rel label]", 64).Relative, Is.True);
    Assert.That(Memory("[rip+4]", 64).Base, Is.EqualTo("rip"));
  }

  /// <summary>Every address no encoding has, by its message.</summary>
  [TestCase("[eax*2+ebx+ecx]", 32, "too many registers")]
  [TestCase("[eax*3+ebx]", 32, "scale must be 1, 2, 4 or 8")]
  [TestCase("[eax*0]", 32, "scale must be 1, 2, 4 or 8")]
  [TestCase("[ebx*2+esp*2]", 32, "an address may contain at most one index register")]
  [TestCase("[esp+esp]", 32, "'esp' cannot be an index register")]
  [TestCase("[ebx+rsp*2]", 64, "the registers of an address must have one width")]
  [TestCase("[rax+rip]", 64, "'rip' cannot be combined with another register")]
  [TestCase("[bx+bp]", 16, "a 16-bit address pairs bx or bp with si or di")]
  [TestCase("[si*2]", 16, "a 16-bit address pairs bx or bp with si or di")]
  [TestCase("[ebx*ecx]", 32, "a register may only be added, or multiplied by a number")]
  [TestCase("[2*ebx*2]", 32, "a register may only be added, or multiplied by a number")]
  [TestCase("[-ebx]", 32, "a register may only be added, or multiplied by a number")]
  [TestCase("[ds]", 32, "'ds' cannot address memory")]
  public void AnAddressNoEncodingHas_IsRefused(string text, int bits, string message)
    => Assert.That(Refusal($"bits {bits}\nlea eax, {text}\n").Message, Is.EqualTo("assembler syntax: invalid effective address: " + message));

  // ---------------------------------------------------------------------------------------------
  // Expressions and constants

  private static AsmExpression Value(string text) => ((AsmImmediate)((AsmInstruction)Statement("push " + text)).Operands.Single()).Value;

  /// <summary>Every spelling of a number (NASM manual 3.4.1).</summary>
  [TestCase("0x1F", 31UL)]
  [TestCase("0h1f", 31UL)]
  [TestCase("1fh", 31UL)]
  [TestCase("1fx", 31UL)]
  [TestCase("0d19", 19UL)]
  [TestCase("0t19", 19UL)]
  [TestCase("19d", 19UL)]
  [TestCase("19t", 19UL)]
  [TestCase("0o17", 15UL)]
  [TestCase("0q17", 15UL)]
  [TestCase("17o", 15UL)]
  [TestCase("17q", 15UL)]
  [TestCase("0b101", 5UL)]
  [TestCase("0y101", 5UL)]
  [TestCase("101b", 5UL)]
  [TestCase("101y", 5UL)]
  [TestCase("1_000", 1000UL)]
  [TestCase("18446744073709551615", ulong.MaxValue)]
  [TestCase("0xffff_ffff_ffff_ffff", ulong.MaxValue)]
  public void ANumber_HasItsValue(string text, ulong value) => Assert.That(Value(text), Is.EqualTo(new AsmNumber(new(1, 6), value)));

  /// <summary>Every number NASM refuses, by its message: a digit outside the radix, none at all, a value past 64 bits, the deprecated $ prefix, a fraction.</summary>
  [TestCase("0b2", "'0b2' is not a valid number")]
  [TestCase("19a", "'19a' is not a valid number")]
  [TestCase("0x", "'0x' is not a valid number")]
  [TestCase("1.5", "'1.5' is not a valid number")]
  [TestCase("18446744073709551616", "'18446744073709551616' does not fit in 64 bits")]
  [TestCase("$0ff", "the $ prefix of hexadecimal numbers is deprecated, found '$0ff'")]
  public void AnInvalidNumber_IsRefused(string text, string message)
    => Assert.That(Refusal("push " + text).Message, Is.EqualTo("assembler syntax: " + message));

  /// <summary>The operators bind as NASM's precedence says, lowest first: | ^ &amp; shifts additive multiplicative unary.</summary>
  [Test]
  public void TheOperators_BindByPrecedence() {
    Assert.That(Text(Value("1 | 2 ^ 3 & 4 << 5 + 6 * -7")), Is.EqualTo("(1 | (2 ^ (3 & (4 << (5 + (6 * -(7)))))))"));
    Assert.That(Text(Value("1 - 2 - 3")), Is.EqualTo("((1 - 2) - 3)"));
    Assert.That(Text(Value("8 >> 1 // 2 % 3 %% 4 / 5")), Is.EqualTo("(8 >> ((((1 // 2) % 3) %% 4) / 5))"));
    Assert.That(Text(Value("~!+(1)")), Is.EqualTo("~(!(+(1)))"));
    Assert.That(Text(Value("$ - $$ + 'a'")), Is.EqualTo("(($ - $$) + 'a')"));
  }

  private static string Text(AsmExpression expression) => expression switch {
    AsmNumber number => number.Value.ToString(System.Globalization.CultureInfo.InvariantCulture),
    AsmHere here => here.SectionStart ? "$$" : "$",
    AsmCharacters characters => $"'{characters.Text}'",
    AsmUnary unary => $"{unary.Operator}({Text(unary.Operand)})",
    AsmBinary binary => $"({Text(binary.Left)} {binary.Operator} {Text(binary.Right)})",
    _ => expression.ToString()
  };

  /// <summary>An operator without its right operand is refused where the operand is missing.</summary>
  [TestCase("push 1 |")]
  [TestCase("push 1 ^")]
  [TestCase("push 1 &")]
  [TestCase("push 1 <<")]
  [TestCase("push 1 *")]
  [TestCase("push -")]
  [TestCase("push (")]
  public void AnOperatorWithoutOperand_IsRefused(string text)
    => Assert.That(Refusal(text).Message, Is.EqualTo("assembler syntax: expected an expression, found the end of the line"));

  /// <summary>A parenthesis that does not close, and one character no token starts with.</summary>
  [Test]
  public void StrayPunctuation_IsRefused() {
    Assert.That(Refusal("push (1").Message, Is.EqualTo("assembler syntax: expected ')', found the end of the line"));
    Assert.That(Refusal("push 1 < 2").Message, Is.EqualTo("assembler syntax: expected the end of the line, found '<'"));
  }

  /// <summary>Strings: single and double quotes hold any character but their own; a backquoted string is outside the subset, an open one is refused.</summary>
  [Test]
  public void Strings_AreQuoted() {
    Assert.That(Value("'a\"b'"), Is.EqualTo(new AsmCharacters(new(1, 6), "a\"b")));
    Assert.That(Refusal("push `a\\`b`").Code, Is.EqualTo("PLY3781"));
    Assert.That(Refusal("push `a\\").Message, Is.EqualTo("assembler syntax: unterminated string"));
    Assert.That(Refusal("push 'a\nnop").At, Is.EqualTo(new AsmPosition(1, 6)));
  }

  /// <summary>An expression nested past the parser's limit is refused, not a crash.</summary>
  [Test]
  public void ADeepExpression_IsRefused() {
    var refusal = Refusal("push " + new string('(', 2000) + "1" + new string(')', 2000));
    Assert.That((refusal.Code, refusal.Message, refusal.OracleLine), Is.EqualTo(("PLY3780", "assembler syntax: the expression is nested too deeply", 1)));
  }

  // ---------------------------------------------------------------------------------------------
  // Checks

  /// <summary>The mode starts at 16 bits and follows <c>bits</c>; each check names the mode.</summary>
  [Test]
  public void TheMode_DecidesTheRegisters() {
    Assert.That(Refusal("mov rax, 1").Message, Is.EqualTo("assembler syntax: register 'rax' is not available in bits 16"));
    Assert.That(Read("bits 64\nmov rax, 1\nbits 32\nmov eax, 1\n").Lines, Has.Count.EqualTo(4));
    Assert.That(Refusal("bits 64\nmov ax, [bx]\n").Message, Is.EqualTo("assembler syntax: 16-bit addresses are not available in bits 64"));
    Assert.That(Refusal("bits 64\nmov ax, [ebx+si*2]\n").Message, Does.StartWith("assembler syntax: invalid effective address"));
  }

  /// <summary>Every place a symbol is used is checked: data, reserve, equ, times, org, align and its fill, operands and addresses.</summary>
  [TestCase("db x")]
  [TestCase("resb x")]
  [TestCase("y equ x")]
  [TestCase("times x nop")]
  [TestCase("times 2 db x")]
  [TestCase("org x")]
  [TestCase("align x")]
  [TestCase("align 4, db x")]
  [TestCase("push ~x")]
  [TestCase("push 1 + x")]
  [TestCase("mov ax, [bx+x]")]
  public void AnUndefinedSymbol_IsRefusedWhereverItIsUsed(string text) {
    var refusal = Refusal(text);
    Assert.That((refusal.Code, refusal.Message), Is.EqualTo(("PLY3783", "symbol 'x' is not defined")));
  }

  /// <summary>External and later symbols resolve; a local label belongs to the label before it.</summary>
  [Test]
  public void Symbols_ResolveAcrossTheFile() {
    Assert.That(Read("extern x, y\ndd x, y, z\nz:\n").Lines, Has.Count.EqualTo(3));
    Assert.That(Read("a:\n.l: jmp .l\nb:\n.l: jmp a.l\n").Lines, Has.Count.EqualTo(4));
    Assert.That(Refusal("a:\n.l: nop\nb:\n.l: nop\nb:\n").Message, Is.EqualTo("symbol 'b' is defined twice (first at line 3)"));
  }

  // ---------------------------------------------------------------------------------------------
  // Listings

  /// <summary>A listing's blank lines and NASM's warnings are no part of it; CR LF ends its lines too.</summary>
  [Test]
  public void AListing_SkipsBlanksAndWarnings() {
    const string text = "     1                                  bits 32\r\n\r\n     2 00000000 ????????                        resb 4\r\n     2          ******************       warning: zeroing\r\n";
    var lines = X86AsmGrammarParser.ReadListing(text).Lines;
    Assert.That(lines.Select(line => line.Listing), Is.EqualTo(new[] { new AsmListingColumns(1, null, null), new AsmListingColumns(2, 0, "????????") }));
  }

  /// <summary>A listing line whose address column is not hexadecimal is refused.</summary>
  [Test]
  public void AListingAddress_IsHexadecimal() {
    var refusal = Assert.Throws<X86AsmException>(() => X86AsmGrammarParser.ReadListing("     1 0000000G 90                              nop\n"))!;
    Assert.That((refusal.Message, refusal.At), Is.EqualTo(("assembler syntax: '0000000G' is not a listing address", new AsmPosition(1, 8))));
  }

  /// <summary>The last listing line may go without its line break.</summary>
  [Test]
  public void AListing_EndsWithOrWithoutALineBreak()
    => Assert.That(X86AsmGrammarParser.ReadListing("     1 00000000 90                              nop").Lines.Single().Listing, Is.EqualTo(new AsmListingColumns(1, 0, "90")));

  /// <summary>A line shorter than the number column is no listing line; an empty listing is empty.</summary>
  [Test]
  public void AListing_HasItsNumberColumn() {
    Assert.That(() => X86AsmGrammarParser.ReadListing("    1\n"), Throws.TypeOf<X86AsmException>().With.Message.EqualTo("assembler syntax: not a NASM listing line"));
    Assert.That(X86AsmGrammarParser.ReadListing("").Lines, Is.Empty);
  }

  /// <summary>Bytes continue only on a line of the same number with no source.</summary>
  [Test]
  public void ListingBytes_ContinueOnlyOnTheirLine() {
    const string text = "     1 00000000 0102-                   db 1, 2, 3\n     2 00000002 03                      db 3\n";
    var lines = X86AsmGrammarParser.ReadListing(text).Lines;
    Assert.That(lines.Select(line => line.Listing!.Bytes), Is.EqualTo(new[] { "0102", "03" }));
  }

  // ---------------------------------------------------------------------------------------------
  // Tables

  /// <summary>The mnemonic table: the decoder's groups and the SDM's alternate condition spellings, nothing else.</summary>
  [TestCase("mov", true)]
  [TestCase("cmpxchg8b", true)]
  [TestCase("jz", true)]
  [TestCase("setnae", true)]
  [TestCase("cmovpe", true)]
  [TestCase("loopnz", true)]
  [TestCase("movq", false)]
  [TestCase("syscall", false)]
  public void TheMnemonicTable_ListsTheSubset(string mnemonic, bool listed) => Assert.That(AsmTables.Mnemonics.Contains(mnemonic), Is.EqualTo(listed));

  /// <summary>The register files outside the subset, at and past their last number.</summary>
  [TestCase("xmm31", true)]
  [TestCase("xmm32", false)]
  [TestCase("xmm01", false)]
  [TestCase("xmm", false)]
  [TestCase("st", false)]
  [TestCase("k7", true)]
  [TestCase("k8", false)]
  [TestCase("cr15", true)]
  [TestCase("bnd3", true)]
  [TestCase("tr7", true)]
  [TestCase("zmm0", true)]
  [TestCase("ymm100", false)]
  [TestCase("mmx", false)]
  public void TheRefusedRegisters_EndAtTheirLastNumber(string name, bool refused) => Assert.That(AsmTables.IsRefusedRegister(name), Is.EqualTo(refused));

  /// <summary>The registers by width and mode.</summary>
  [Test]
  public void TheRegisters_HaveTheirWidths() {
    Assert.That(AsmTables.Registers["r15b"], Is.EqualTo(new AsmRegister(8, AsmRegisterKind.General, true)));
    Assert.That(AsmTables.Registers["bh"], Is.EqualTo(new AsmRegister(8, AsmRegisterKind.General, false)));
    Assert.That(AsmTables.Registers["fs"], Is.EqualTo(new AsmRegister(16, AsmRegisterKind.Segment, false)));
    Assert.That(AsmTables.Registers, Has.Count.EqualTo(8 + 4 + 8 * 3 + 8 * 4 + 6 + 1));
  }

  /// <summary>The reserved words are no symbols.</summary>
  [TestCase("mov", true)]
  [TestCase("eax", true)]
  [TestCase("lock", true)]
  [TestCase("dword", true)]
  [TestCase("incbin", true)]
  [TestCase("ptr", true)]
  [TestCase("xmm0", true)]
  [TestCase("label", false)]
  public void TheReservedWords_AreNoSymbols(string name, bool reserved) => Assert.That(AsmTables.IsReserved(name), Is.EqualTo(reserved));

  /// <summary>The generated parser lists the grammar's keywords.</summary>
  [Test]
  public void TheKeywords_AreTheGrammars() {
    Assert.That(X86AsmGrammarParser.Keywords, Does.Contain("bits").And.Contain("ptr"));
    Assert.That(X86AsmGrammarParser.SoftKeywords, Is.Empty);
  }

  /// <summary>The lexer's character classes (NASM manual 3.1).</summary>
  [Test]
  public void TheCharacterClasses_AreNasms() {
    Assert.That("._?a".All(AsmLexer.IsNameStart) && !AsmLexer.IsNameStart('1') && !AsmLexer.IsNameStart('$'), Is.True);
    Assert.That("_$#@~.?z9".All(AsmLexer.IsNameCharacter) && !AsmLexer.IsNameCharacter('-'), Is.True);
  }

  /// <summary>The lexer refuses a null text.</summary>
  [Test]
  public void TheLexer_RefusesNull() {
    Assert.That(() => AsmLexer.Source(null!), Throws.ArgumentNullException);
    Assert.That(() => AsmLexer.Listing(null!), Throws.ArgumentNullException);
    Assert.That(() => AsmTables.IsRefusedRegister(null!), Throws.ArgumentNullException);
    Assert.That(() => AsmChecks.Check(null!), Throws.ArgumentNullException);
  }

}
