using System.Collections.Generic;

namespace Polypiler.Core.Frontends.X86.Asm.Syntax;

/// <summary>A place in the text: the 1-based line and column.</summary>
/// <param name="Line">The line.</param>
/// <param name="Column">The column.</param>
public readonly record struct AsmPosition(int Line, int Column) {

  /// <summary>The place as <c>line:column</c>.</summary>
  public override string ToString() => $"{this.Line}:{this.Column}";

}

/// <summary>A parsed file: its lines that carry a label or a statement, in order. Empty and comment-only lines are not kept.</summary>
/// <param name="Lines">The lines.</param>
public sealed record AsmListing(IReadOnlyList<AsmLine> Lines);

/// <summary>One logical line: a label, a statement, or both.</summary>
/// <param name="At">Where the line's first token stands.</param>
/// <param name="Label">The label the line defines, without its colon, or <see langword="null"/>.</param>
/// <param name="Statement">The statement, or <see langword="null"/>.</param>
public sealed record AsmLine(AsmPosition At, string? Label, AsmStatement? Statement) {

  /// <summary>The columns of a listing line; <see langword="null"/> for a line of a source file.</summary>
  public AsmListingColumns? Listing { get; init; }

}

/// <summary>The columns NASM writes before the source of a listing line.</summary>
/// <param name="Number">The source line number.</param>
/// <param name="Address">The address, or <see langword="null"/> where the line emits nothing.</param>
/// <param name="Bytes">The machine bytes as NASM prints them (hexadecimal pairs, <c>[…]</c> for a relocated value, <c>&lt;rep n&gt;</c>, <c>?</c> for reserved space), continuation lines joined; <see langword="null"/> for none.</param>
public sealed record AsmListingColumns(int Number, ulong? Address, string? Bytes);

/// <summary>A statement: an instruction, a data or reservation directive, or an assembler directive.</summary>
/// <param name="At">Where it starts.</param>
public abstract record AsmStatement(AsmPosition At);

/// <summary>An instruction: its prefixes, its mnemonic (lower case) and its operands.</summary>
public sealed record AsmInstruction(AsmPosition At, IReadOnlyList<string> Prefixes, string? Mnemonic, IReadOnlyList<AsmOperand> Operands) : AsmStatement(At);

/// <summary><c>db</c>, <c>dw</c>, <c>dd</c> or <c>dq</c> with its items; a string item is an <see cref="AsmCharacters"/>.</summary>
public sealed record AsmData(AsmPosition At, string Directive, IReadOnlyList<AsmExpression> Items) : AsmStatement(At);

/// <summary><c>resb</c>, <c>resw</c>, <c>resd</c> or <c>resq</c> with its count.</summary>
public sealed record AsmReserve(AsmPosition At, string Directive, AsmExpression Count) : AsmStatement(At);

/// <summary><c>equ</c>: the line's label stands for the value.</summary>
public sealed record AsmEqu(AsmPosition At, AsmExpression Value) : AsmStatement(At);

/// <summary><c>times</c>: the statement repeated.</summary>
public sealed record AsmTimes(AsmPosition At, AsmExpression Count, AsmStatement Body) : AsmStatement(At);

/// <summary><c>bits 16</c>, <c>bits 32</c> or <c>bits 64</c>.</summary>
public sealed record AsmBits(AsmPosition At, int Bits) : AsmStatement(At);

/// <summary><c>org</c> with the origin.</summary>
public sealed record AsmOrg(AsmPosition At, AsmExpression Origin) : AsmStatement(At);

/// <summary><c>section</c> or <c>segment</c> with the section's name.</summary>
public sealed record AsmSection(AsmPosition At, string Name) : AsmStatement(At);

/// <summary><c>global</c> or <c>extern</c> with the names it declares.</summary>
public sealed record AsmSymbols(AsmPosition At, string Directive, IReadOnlyList<string> Names) : AsmStatement(At);

/// <summary><c>align</c> with the boundary and, where given, the instruction or data directive it pads with (<c>align 8, db 0</c>).</summary>
public sealed record AsmAlign(AsmPosition At, AsmExpression Boundary, AsmStatement? Fill) : AsmStatement(At);

/// <summary>An operand of an instruction.</summary>
/// <param name="At">Where it starts.</param>
public abstract record AsmOperand(AsmPosition At);

/// <summary>A register operand, its name in lower case and its width in bits.</summary>
public sealed record AsmRegisterOperand(AsmPosition At, string Name, int Width) : AsmOperand(At);

/// <summary>An immediate or a jump target: the value, its size keyword and its distance keyword (<c>short</c>, <c>near</c>), where given.</summary>
public sealed record AsmImmediate(AsmPosition At, string? Size, string? Distance, AsmExpression Value) : AsmOperand(At);

/// <summary>
/// A memory operand in its normal form: the size keyword, the segment override, whether it is
/// <c>rel</c> to the instruction pointer, the base and index registers, the scale (1 without index)
/// and the displacement - folded to one number where it is constant, absent where that is 0.
/// </summary>
public sealed record AsmMemory(AsmPosition At, string? Size, string? Segment, bool Relative, string? Base, string? Index, int Scale, AsmExpression? Displacement) : AsmOperand(At);

/// <summary>An expression of NASM's operators (NASM manual 3.5).</summary>
/// <param name="At">Where it starts.</param>
public abstract record AsmExpression(AsmPosition At);

/// <summary>A numeric constant, its value modulo 2^64.</summary>
public sealed record AsmNumber(AsmPosition At, ulong Value) : AsmExpression(At);

/// <summary>A character constant or a string: its characters, the quotes taken off.</summary>
public sealed record AsmCharacters(AsmPosition At, string Text) : AsmExpression(At);

/// <summary>A reference to a symbol: a label, an <c>equ</c> name or an external.</summary>
public sealed record AsmSymbolReference(AsmPosition At, string Name) : AsmExpression(At);

/// <summary>A register inside the brackets of a memory operand, before the operand is put in its normal form.</summary>
public sealed record AsmRegisterReference(AsmPosition At, string Name) : AsmExpression(At);

/// <summary><c>$</c>, the address of the line, or <c>$$</c>, the start of the section.</summary>
public sealed record AsmHere(AsmPosition At, bool SectionStart) : AsmExpression(At);

/// <summary>A unary operator: <c>-</c>, <c>+</c>, <c>~</c> or <c>!</c>.</summary>
public sealed record AsmUnary(AsmPosition At, string Operator, AsmExpression Operand) : AsmExpression(At);

/// <summary>A binary operator: <c>| ^ &amp; &lt;&lt; &gt;&gt; + - * / // % %%</c>.</summary>
public sealed record AsmBinary(AsmPosition At, string Operator, AsmExpression Left, AsmExpression Right) : AsmExpression(At);
