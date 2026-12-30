using System;
using System.Collections.Generic;
using System.Globalization;
using System.Linq;

namespace Polypiler.Core.Frontends.PowerBasic.Parsing;

/// <summary>What an operand of an instruction of the inline assembler is.</summary>
internal enum PbAsmOperandKind { Register, Immediate, Variable, Memory }

/// <summary>
/// An operand of the inline assembler: a register (its number in the registers of <c>REG</c>, the part of
/// it and its width), a number, a PowerBASIC variable, or a place in memory - <see cref="Segment"/>
/// (the register of <c>DS</c> or <c>ES</c>, or <see cref="PbAsm.StackSegment"/>) and the offset of
/// <see cref="Bases"/> and <see cref="Value"/>. <see cref="Bits"/> is the width a register has or
/// <c>BYTE PTR</c> and <c>WORD PTR</c> give, 0 where neither says.
/// </summary>
internal sealed record PbAsmOperand(PbAsmOperandKind Kind, int Register, int Part, int Bits, long Value, PbExpr? Variable, int Segment, IReadOnlyList<int> Bases);

/// <summary>An instruction of the inline assembler that the lowering computes on the registers of <c>REG</c>.</summary>
internal sealed record PbAsm(string Mnemonic, IReadOnlyList<PbAsmOperand> Operands, PbAt At) : PbStatement(At) {

  /// <summary>The number of the registers of <c>DS</c>, <c>ES</c> and <c>SP</c> in those of <c>REG</c>.</summary>
  public const int DataSegment = 8, ExtraSegment = 9, StackPointer = 10;

  /// <summary>The segment of a place addressed through <c>BP</c>: the stack's, which no register of <c>REG</c> holds.</summary>
  public const int StackSegment = -1;

  /// <summary>Why the instruction cannot be read, which the lowering reports; <see langword="null"/> for one that can.</summary>
  public string? Error { get; init; }
}

/// <summary>The condition of a jump of the inline assembler, by its number in the helpers' <c>PlyAsmCond%</c>; a <c>LOOP</c> counts <c>CX</c> down first.</summary>
internal sealed record PbAsmCondition(int Condition, bool Loop, PbAt At) : PbExpr(At);

/// <summary>
/// The lines of the inline assembler, <c>! instruction</c>, read as PB-Compiler's text assembler reads
/// them (Hawkynt/PB-Compiler@8e2e306416a9cc53b55e049126cdb5bb4563e66e, Asm/TextAssembler.cs;
/// LGPL-3.0-or-later): a mnemonic, operands split by commas, registers by name, <c>BYTE PTR</c> and
/// <c>WORD PTR</c>, a segment before a colon, a place in brackets, numbers in PowerBASIC's radixes or with
/// an <c>h</c>, and every other name a variable or a label of the program. A jump becomes an <c>IF</c>
/// with a <c>GOTO</c>, so that the labels of the program are its targets; what reaches the machine itself
/// - ports, interrupts of the processor, the coprocessor and the vector units - is refused by name.
/// </summary>
internal sealed partial class PbParser {

  private static readonly Dictionary<string, (int Register, int Part, int Bits)> _registers = new(StringComparer.OrdinalIgnoreCase) {
    ["AX"] = (1, 0, 16), ["BX"] = (2, 0, 16), ["CX"] = (3, 0, 16), ["DX"] = (4, 0, 16), ["SI"] = (5, 0, 16), ["DI"] = (6, 0, 16),
    ["BP"] = (7, 0, 16), ["DS"] = (8, 0, 16), ["ES"] = (9, 0, 16), ["SP"] = (10, 0, 16),
    ["AL"] = (1, 1, 8), ["AH"] = (1, 2, 8), ["BL"] = (2, 1, 8), ["BH"] = (2, 2, 8), ["CL"] = (3, 1, 8), ["CH"] = (3, 2, 8),
    ["DL"] = (4, 1, 8), ["DH"] = (4, 2, 8)
  };

  /// <summary>The jumps by their condition's number in <c>PlyAsmCond%</c>, 0 for one that always jumps.</summary>
  private static readonly Dictionary<string, int> _jumps = new(StringComparer.OrdinalIgnoreCase) {
    ["JMP"] = 0, ["JE"] = 1, ["JZ"] = 1, ["JNE"] = 2, ["JNZ"] = 2, ["JC"] = 3, ["JB"] = 3, ["JNAE"] = 3, ["JNC"] = 4, ["JAE"] = 4, ["JNB"] = 4,
    ["JA"] = 5, ["JNBE"] = 5, ["JBE"] = 6, ["JNA"] = 6, ["JL"] = 7, ["JNGE"] = 7, ["JGE"] = 8, ["JNL"] = 8, ["JG"] = 9, ["JNLE"] = 9,
    ["JLE"] = 10, ["JNG"] = 10, ["JS"] = 11, ["JNS"] = 12, ["JO"] = 13, ["JNO"] = 14, ["JCXZ"] = 17,
    ["LOOP"] = 0, ["LOOPE"] = 1, ["LOOPZ"] = 1, ["LOOPNE"] = 2, ["LOOPNZ"] = 2
  };

  /// <summary>The instructions the lowering computes.</summary>
  private static readonly HashSet<string> _instructions = new(StringComparer.OrdinalIgnoreCase) {
    "MOV", "XCHG", "ADD", "ADC", "SUB", "SBB", "CMP", "AND", "OR", "XOR", "TEST", "INC", "DEC", "NEG", "NOT",
    "SHL", "SAL", "SHR", "SAR", "ROL", "ROR", "MUL", "IMUL", "DIV", "IDIV", "CBW", "CWD", "PUSH", "POP",
    "INT", "NOP", "CLC", "STC", "CMC", "CALL"
  };

  /// <summary>The instructions of the machine itself: ports, the processor's state, the coprocessor's and the vector units'.</summary>
  private static readonly HashSet<string> _machine = new(StringComparer.Ordinal) {
    "IN", "OUT", "INSB", "INSW", "OUTSB", "OUTSW", "CLI", "STI", "HLT", "LOCK", "WAIT", "ESC", "IRET", "INTO", "LGDT", "LIDT",
    "LMSW", "PUSHF", "POPF"
  };

  /// <summary>Whether an upper-case mnemonic is one of <see cref="_machine"/>, the coprocessor's (<c>F</c>…) or the vector units'.</summary>
  private static bool ReachesTheMachine(string mnemonic)
    => _machine.Contains(mnemonic) || mnemonic[0] == 'F' || mnemonic[0] == 'P' && mnemonic.Length > 4
      || mnemonic[..Math.Min(4, mnemonic.Length)] is "MOVD" or "MOVQ" || mnemonic[^Math.Min(2, mnemonic.Length)..] is "PS" or "PD";

  /// <summary>A line of the inline assembler as a statement.</summary>
  private static PbStatement Asm(PbToken token) {
    var at = At(token);
    var text = WithoutAsmComment(token.Rest).Trim();
    if (text.Length == 0)
      return new PbAsm("NOP", [], at);
    var space = text.IndexOfAny([' ', '\t']);
    var mnemonic = (space < 0 ? text : text[..space]).ToUpperInvariant();
    var rest = space < 0 ? "" : text[(space + 1)..].Trim();
    if (mnemonic.EndsWith(':') && rest.Length == 0)
      return new PbLabel(mnemonic[..^1], at);
    if (_jumps.TryGetValue(mnemonic, out var condition)) {
      if (rest.StartsWith("FAR ", StringComparison.OrdinalIgnoreCase) || rest.Contains(':') || rest.Length == 0 || !IsName(rest))
        return new PbUnsupported($"{mnemonic} {rest}".TrimEnd(), at);
      var loop = mnemonic.StartsWith("LOOP", StringComparison.Ordinal);
      if (condition == 0 && !loop)
        return new PbGoTo(rest, at);
      return new PbIf([new PbIfBranch(new PbAsmCondition(condition, loop, at), [new PbGoTo(rest, at)])], null, at);
    }

    if (ReachesTheMachine(mnemonic))
      return new PbUnsupported(mnemonic, at);
    if (!_instructions.Contains(mnemonic))
      return new PbUnsupported($"the instruction {mnemonic}", at);
    var operands = new List<PbAsmOperand>();
    foreach (var part in SplitOperands(rest)) {
      if (Operand(part, at) is not { } operand)
        return new PbAsm(mnemonic, [], at) { Error = $"'{part}' is no operand of {mnemonic}" };
      operands.Add(operand);
    }

    return new PbAsm(mnemonic, operands, at);
  }

  /// <summary>The text of a line before its comment, which <c>;</c> starts: no operand is quoted.</summary>
  private static string WithoutAsmComment(string text) {
    var at = text.IndexOf(';');
    return at < 0 ? text : text[..at];
  }

  private static IEnumerable<string> SplitOperands(string text)
    => text.Length == 0 ? [] : text.Split(',').Select(part => part.Trim());

  private static bool IsName(string text)
    => text.Length > 0 && (char.IsAsciiLetter(text[0]) || text[0] == '_') && text.All(c => char.IsAsciiLetterOrDigit(c) || "_%&!#$?@.".Contains(c));

  /// <summary>An operand of an instruction, or <see langword="null"/> for text that is none.</summary>
  private static PbAsmOperand? Operand(string text, PbAt at) {
    var bits = 0;
    foreach (var (prefix, width) in new[] { ("BYTE PTR ", 8), ("WORD PTR ", 16) }) {
      if (text.StartsWith(prefix, StringComparison.OrdinalIgnoreCase)) {
        bits = width;
        text = text[prefix.Length..].Trim();
      }
    }

    var segment = -2;
    var colon = text.IndexOf(':');
    if (colon == 2 && _registers.TryGetValue(text[..2], out var over) && over.Register is PbAsm.DataSegment or PbAsm.ExtraSegment) {
      segment = over.Register;
      text = text[3..].Trim();
    }

    if (text.Length == 0)
      return null;
    if (segment == -2 && bits == 0 && _registers.TryGetValue(text, out var register))
      return new PbAsmOperand(PbAsmOperandKind.Register, register.Register, register.Part, register.Bits, 0, null, 0, []);
    if (text.StartsWith('[') && text.EndsWith(']'))
      return Memory(text[1..^1], segment, bits);
    if (segment == -2 && Number(text) is { } value)
      return new PbAsmOperand(PbAsmOperandKind.Immediate, 0, 0, bits, value, null, 0, []);
    if (segment == -2 && IsName(text) && !_registers.ContainsKey(text))
      return new PbAsmOperand(PbAsmOperandKind.Variable, 0, 0, bits, 0, Variable(text, at), 0, []);
    return null;
  }

  /// <summary>A place in memory, <c>[BX+SI+4]</c>: base registers and a displacement.</summary>
  private static PbAsmOperand? Memory(string text, int segment, int bits) {
    var bases = new List<int>();
    long displacement = 0;
    foreach (var term in text.Replace("-", "+-", StringComparison.Ordinal).Split('+').Select(term => term.Trim()).Where(term => term.Length > 0)) {
      if (_registers.TryGetValue(term, out var register) && register is { Bits: 16, Register: 2 or 5 or 6 or 7 }) {
        bases.Add(register.Register);
      } else if (Number(term.TrimStart('-')) is { } value) {
        displacement += term.StartsWith('-') ? -value : value;
      } else {
        return null;
      }
    }

    if (segment == -2)
      segment = bases.Contains(7) ? PbAsm.StackSegment : PbAsm.DataSegment;
    return new PbAsmOperand(PbAsmOperandKind.Memory, 0, 0, bits, displacement, null, segment, bases);
  }

  /// <summary>A number: decimal, <c>&amp;H</c>, <c>&amp;O</c>, <c>&amp;B</c>, or hexadecimal with an <c>h</c> after it.</summary>
  private static long? Number(string text) {
    var styles = NumberStyles.AllowLeadingSign;
    var digits = text;
    var radix = 10;
    if (text.StartsWith("&H", StringComparison.OrdinalIgnoreCase)) {
      (digits, radix) = (text[2..], 16);
    } else if (text.StartsWith("&O", StringComparison.OrdinalIgnoreCase)) {
      (digits, radix) = (text[2..], 8);
    } else if (text.StartsWith("&B", StringComparison.OrdinalIgnoreCase)) {
      (digits, radix) = (text[2..], 2);
    } else if (text.Length > 1 && char.IsAsciiDigit(text[0]) && text.EndsWith("h", StringComparison.OrdinalIgnoreCase)) {
      (digits, radix) = (text[..^1], 16);
    }

    if (digits.Length == 0)
      return null;
    if (radix == 10)
      return long.TryParse(digits, styles, CultureInfo.InvariantCulture, out var decimalValue) ? decimalValue : null;
    long result = 0;
    foreach (var digit in digits) {
      var value = char.IsAsciiDigit(digit) ? digit - '0' : char.IsAsciiLetter(digit) ? char.ToUpperInvariant(digit) - 'A' + 10 : radix;
      if (value >= radix)
        return null;
      result = result * radix + value;
      if (result > uint.MaxValue)
        return null;
    }

    return result;
  }

  /// <summary>A variable the instruction names, with its type suffix.</summary>
  private static PbExpr Variable(string text, PbAt at) {
    var suffix = text.Length > 1 && "%&!#$?@".Contains(text[^1]) ? text[^1].ToString() : "";
    if (suffix.Length > 0 && text.Length > 2 && "%&!#$?@".Contains(text[^2]))
      suffix = text[^2..];
    return new PbName(text[..^suffix.Length], suffix, at);
  }
}
