using NUnit.Framework;

namespace Polypiler.Tests.Frontends.PowerBasic;

/// <summary>
/// The inline assembler (#2776), computed on the registers of <c>REG</c>. The expected values are what
/// PB-Compiler's x64 build prints for the same lines, except <c>ROL</c>, <c>ROR</c> and <c>LOOP</c>, which
/// that build does not lift yet: theirs are the values the Intel 64 and IA-32 Architectures Software
/// Developer's Manual, vol. 2, gives.
/// </summary>
[TestFixture]
public sealed class PowerBasicAsmTests {

  private static string Run(string source) => PowerBasicRun.Normalized(PowerBasicRun.Output("T.BAS", source));

  private static void Refused(string program, string code, string message) {
    var exception = Assert.Catch(() => PowerBasicRun.Module("T.BAS", program))!;
    Assert.That(exception.Message, Does.Contain(code).And.Contain(message));
  }

  [TestCase("DIM v AS WORD\n!MOV AX, 1234\n!MOV v, AX\nPRINT v\n", " 1234")]
  [TestCase("DIM i AS INTEGER\n!MOV AX, -1\n!MOV i, AX\nPRINT i\n", "-1")]
  [TestCase("DIM b AS BYTE\n!MOV AX, &H1FF\n!MOV b, AL\nPRINT b\n", " 255")]
  [TestCase("DIM i AS INTEGER\ni = -2\n!MOV AX, i\n!MOV BX, AX\n!MOV i, BX\nPRINT i\n", "-2")]
  [TestCase("DIM w AS WORD\n!MOV AX, 0FFh\n!MOV AH, &B11\n!MOV w, AX\nPRINT w\n", " 1023")]
  public void Mov_MovesBetweenRegistersVariablesAndNumbers(string program, string expected)
    => Assert.That(Run(program), Is.EqualTo(expected));

  [TestCase("ROL AX, 1", " 3")]
  [TestCase("ROR AX, 1", "-16384")]
  [TestCase("ROL AX, 0", "-32767")]
  public void Rotations_TurnTheBitsRound(string rotation, string expected)
    => Assert.That(Run($"DIM i AS INTEGER\n!MOV AX, &H8001\n!{rotation}\n!MOV i, AX\nPRINT i\n"), Is.EqualTo(expected));

  [TestCase("ROL AX, 1", " 1")]
  [TestCase("ROR AX, 1", " 1")]
  [TestCase("SHL AX, 1", " 1")]
  [TestCase("SHR AX, 1", " 1")]
  public void Shifts_LeaveTheLastBitOutInTheCarry(string shift, string expected)
    => Assert.That(Run($"!MOV AX, &H8001\n!{shift}\n!MOV CX, 0\n!JNC D\n!MOV CX, 1\nD:\n!MOV c%, CX\nPRINT c%\n"), Is.EqualTo(expected));

  [Test]
  public void Loop_CountsCxDown()
    => Assert.That(Run("!MOV CX, 3\n!MOV AX, 0\nL:\n!ADD AX, 10\n!LOOP L\n!MOV n%, AX\nPRINT n%\n"), Is.EqualTo(" 30"));

  [TestCase("LOOPE", " 10")]
  [TestCase("LOOPNE", " 30")]
  public void ConditionalLoop_StopsOnTheZeroFlag(string loop, string expected)
    => Assert.That(Run($"!MOV CX, 3\n!MOV AX, 0\nL:\n!ADD AX, 10\n!CMP AX, 0\n!{loop} L\n!MOV n%, AX\nPRINT n%\n"), Is.EqualTo(expected));

  [TestCase("!MOV AX, 0\n!CMP AX, 0", "JE", " 1")]
  [TestCase("!MOV AX, 1\n!CMP AX, 2", "JB", " 1")]
  [TestCase("!MOV AX, 3\n!CMP AX, 2", "JBE", " 0")]
  [TestCase("!MOV AX, 3\n!CMP AX, 2", "JG", " 1")]
  [TestCase("!MOV AX, 2\n!CMP AX, 2", "JGE", " 1")]
  [TestCase("!MOV AX, -1\n!CMP AX, 2", "JLE", " 1")]
  [TestCase("!MOV AX, -1\n!OR AX, AX", "JS", " 1")]
  [TestCase("!MOV AX, 1\n!OR AX, AX", "JNS", " 1")]
  [TestCase("!MOV AX, &H7FFF\n!ADD AX, 1", "JO", " 1")]
  [TestCase("!MOV AX, 1\n!ADD AX, 1", "JNO", " 1")]
  [TestCase("!MOV CX, 0", "JCXZ", " 1")]
  [TestCase("!STC", "JC", " 1")]
  [TestCase("!STC\n!CMC", "JC", " 0")]
  [TestCase("!STC\n!CLC", "JC", " 0")]
  [TestCase("!MOV AX, 5\n!TEST AX, 4", "JNE", " 1")]
  public void Jumps_FollowTheFlags(string setup, string jump, string expected)
    => Assert.That(Run($"{setup}\n!MOV BX, 0\n!{jump} T\n!JMP D\nT:\n!MOV BX, 1\nD:\n!MOV t%, BX\nPRINT t%\n"), Is.EqualTo(expected));

  [TestCase("!MOV AL, 20\n!MOV BL, 13\n!MUL BL", " 260")]
  [TestCase("!MOV AL, -2\n!MOV BL, 3\n!IMUL BL", "-6")]
  [TestCase("!MOV AX, 7\n!MOV BL, 2\n!DIV BL", " 259")]
  [TestCase("!MOV AX, -7\n!MOV BL, 2\n!IDIV BL", "-3")]
  [TestCase("!MOV AL, -5\n!CBW", "-5")]
  [TestCase("!MOV AX, 100\n!MOV BX, 3\n!SBB AX, BX", " 97")]
  [TestCase("!MOV AX, 6\n!AND AX, 3\n!XOR AX, 7", " 5")]
  [TestCase("!MOV AX, 1\n!DEC AX\n!DEC AX", "-1")]
  [TestCase("!MOV AX, 3\n!SAL AX, 2", " 12")]
  public void Arithmetic_ComputesAsThe8086(string program, string expected)
    => Assert.That(Run($"{program}\n!MOV r%, AX\nPRINT r%\n"), Is.EqualTo(expected));

  [Test]
  public void Imul_OfAWord_FillsDxAx()
    => Assert.That(Run("!MOV AX, -300\n!MOV BX, 300\n!IMUL BX\n!MOV a%, AX\n!MOV d%, DX\nPRINT a%; d%\n"), Is.EqualTo(" 41072 -2").Or.EqualTo("-24464 -2"));

  [TestCase("!MOV AX, 1\n!MOV BL, 0\n!DIV BL", "11")]
  [TestCase("!MOV AX, 1000\n!MOV BL, 2\n!DIV BL", "11")]
  [TestCase("!MOV DX, 1\n!MOV AX, 0\n!MOV BX, 1\n!DIV BX", "11")]
  [TestCase("!MOV AX, 1000\n!MOV BL, 2\n!IDIV BL", "11")]
  public void Divide_ByZeroOrTooFar_IsError11(string program, string expected)
    => Assert.That(Run($"ON ERROR GOTO T\n{program}\nEND\nT:\nPRINT ERR\nEND\n"), Is.EqualTo(" " + expected));

  [Test]
  public void Memory_IsWhatPokeAndPeekSee() {
    const string program = "DEF SEG = &HA000\nPOKE 100, 77\nPOKE 101, 1\nDEF SEG\n!MOV AX, &HA000\n!MOV ES, AX\n!MOV BX, 100\n!MOV AX, ES:[BX]\n!MOV w%, AX\n!MOV BYTE PTR ES:[BX+2], 9\n!MOV AX, &HA000\n!MOV DS, AX\n!MOV SI, 1\n!MOV AL, [BX+SI+1]\n!MOV b%, AL\nPRINT w%; b%\n";
    Assert.That(Run(program), Is.EqualTo(" 333  9"));
  }

  [Test]
  public void Memory_ThroughBp_IsTheStack()
    => Assert.That(Run("!MOV AX, 42\n!PUSH AX\n!MOV BP, SP\n!MOV AX, [BP]\n!MOV WORD PTR [BP], 7\n!POP BX\n!MOV a%, AX\n!MOV b%, BX\nPRINT a%; b%\n"), Is.EqualTo(" 42  7"));

  [Test]
  public void Registers_AreTheOnesRegSees()
    => Assert.That(Run("REG 2, 40\n!MOV AX, BX\n!ADD AX, 2\n!MOV BX, AX\nPRINT REG(2)\n"), Is.EqualTo(" 42"));

  [Test]
  public void Int21_WritesACharacter()
    => Assert.That(Run("!MOV AH, 2\n!MOV DL, 66 ; a B\nPRINT\n!INT &H21\n"), Is.EqualTo("\nB"));

  /// <summary>PB-Compiler reads no <c>ASM</c>; the statement is the issue's (#2776), another way to write <c>!</c>.</summary>
  [TestCase("ASM MOV AX, 3 ' three\nASM MOV n%, AX\nPRINT n%\n", " 3")]
  [TestCase("n% = 1 : asm\tadd n%, 4\nPRINT n%\n", " 5")]
  [TestCase("asm% = 3\nPRINT asm%\n", " 3")]
  public void Asm_IsAnotherWayToWriteTheExclamationMark(string program, string expected)
    => Assert.That(Run(program), Is.EqualTo(expected));

  [Test]
  public void Asm_OfAPort_IsRefusedByName()
    => Refused("ASM OUT DX, AL\n", "PLY1201", "'OUT'");

  [Test]
  public void Nop_AndAnEmptyLine_DoNothing()
    => Assert.That(Run("!NOP\n!\nPRINT 1\n"), Is.EqualTo(" 1"));

  [TestCase("!OUT DX, AL\n", "PLY1201", "'OUT'")]
  [TestCase("!CLI\n", "PLY1201", "'CLI'")]
  [TestCase("!FLD x#\n", "PLY1201", "'FLD'")]
  [TestCase("!PADDW AX, BX\n", "PLY1201", "'PADDW'")]
  [TestCase("!INT &H33\n", "PLY1201", "INT of a vector")]
  [TestCase("!INT AX\n", "PLY1201", "INT of a vector")]
  [TestCase("!LES BX, x\n", "PLY1201", "the instruction LES")]
  [TestCase("!JMP FAR x\n", "PLY1201", "JMP FAR x")]
  [TestCase("!JNZ ES:x\n", "PLY1201", "JNZ ES:x")]
  [TestCase("!JNZ\n", "PLY1201", "JNZ")]
  [TestCase("DIM l AS LONG\n!MOV l, AX\n", "PLY1201", "inline assembler on a LONG variable")]
  [TestCase("!INSB\n", "PLY1201", "'INSB'")]
  [TestCase("!POPF\n", "PLY1201", "'POPF'")]
  [TestCase("!MOVD AX, BX\n", "PLY1201", "'MOVD'")]
  [TestCase("!MOVQ AX, BX\n", "PLY1201", "'MOVQ'")]
  [TestCase("!ADDPS AX, BX\n", "PLY1201", "'ADDPS'")]
  [TestCase("!MULPD AX, BX\n", "PLY1201", "'MULPD'")]
  [TestCase("!J\n", "PLY1201", "the instruction J")]
  [TestCase("!PUSHA\n", "PLY1201", "'PUSHA'")]
  [TestCase("DIM q AS QUAD\n!MOV AX, q&&\n", "PLY1201", "inline assembler on a QUAD variable")]
  public void TheMachine_IsRefusedByName(string program, string code, string message)
    => Refused(program, code, message);

  [TestCase("!MOV AX\n", "MOV takes 2 operand(s), not 1")]
  [TestCase("!MOV AX, [CX]\n", "'[CX]' is no operand of MOV")]
  [TestCase("!MOV AX, 3 + \n", "is no operand of MOV")]
  [TestCase("!MOV 3, AX\n", "a number is no place an instruction can write")]
  [TestCase("!MOV [BX], 3\n", "the width of the operands is not known")]
  [TestCase("!MOV AL, BX\n", "MOV of operands of 8 and 16 bits")]
  [TestCase("!ADD AX, BYTE PTR [BX]\n", "ADD of operands of 16 and 8 bits")]
  [TestCase("!XCHG AX, BL\n", "XCHG of operands of 16 and 8 bits")]
  [TestCase("!PUSH AL\n", "PUSH of 8 bits")]
  [TestCase("!POP BYTE PTR [BX]\n", "POP of 8 bits")]
  [TestCase("!JNZ Nowhere\n", "Nowhere")]
  [TestCase("!MOV AX, &HZZ\n", "is no operand")]
  [TestCase("!MOV AX, ES:\n", "is no operand")]
  [TestCase("!MOV AX, 9Gh\n", "is no operand")]
  [TestCase("!MOV AX, AX:[BX]\n", "is no operand")]
  [TestCase("!MOV AX, DS:5\n", "is no operand")]
  [TestCase("!MOV AX, &H\n", "is no operand")]
  [TestCase("!MOV AX, &H-1\n", "is no operand")]
  [TestCase("!MOV AX, &O8\n", "is no operand")]
  [TestCase("!MOV AX, &H123456789\n", "is no operand")]
  [TestCase("!MOV AX, x-y\n", "is no operand")]
  public void Malformed_IsRefused(string program, string message)
    => Refused(program, "PLY1202", message);

  [TestCase("DIM w AS WORD\n!MOV AX, &O17\n!MOV w, AX\nPRINT w\n", " 15")]
  [TestCase("DIM w AS WORD\n!MOV AX, &HffFF\n!MOV w, AX\nPRINT w\n", " 65535")]
  [TestCase("DIM w AS WORD\n!MOV AX, 1Ah ; ten and sixteen\n!MOV w, AX\nPRINT w\n", " 26")]
  [TestCase("DIM w AS WORD\n!MOV w, 7\n!INC w\nPRINT w\n", " 8")]
  [TestCase("DIM b AS BYTE\nb = 200\n!MOV AL, b\n!NOT AL\n!MOV b, AL\nPRINT b\n", " 55")]
  [TestCase("DIM x AS INTEGER\nx = 9\n!MOV AX, x\n!MOV n%, AX\nPRINT n%\n", " 9")]
  [TestCase("!MOV AX, 1\n!JMP over\n!MOV AX, 2\n!over:\n!MOV n%, AX\nPRINT n%\n", " 1")]
  public void Operands_OfEveryForm_AreRead(string program, string expected)
    => Assert.That(Run(program), Is.EqualTo(expected));

  /// <summary>The values are those PB-Compiler's DOS build prints under DOSBox-X.</summary>
  [TestCase("DIM w AS WORD\nw = &HC3FE\n!MOV AX, &H1234\n!MOV w, AL\nPRINT w\n", " 49972")]
  [TestCase("DIM w AS WORD\nw = &HC3FE\n!MOV BYTE PTR w, 7\nPRINT w\n", " 49927")]
  [TestCase("DIM w AS WORD\nw = &HC3FE\n!ADD BYTE PTR w, 200\nPRINT w\n", " 50118")]
  [TestCase("DIM w AS WORD\nw = &HC3FE\n!INC BYTE PTR w\nPRINT w\n", " 50175")]
  [TestCase("DIM i AS INTEGER\ni = -2\n!MOV BYTE PTR i, 5\nPRINT i\n", "-251")]
  [TestCase("DIM b AS BYTE\nb = 7\n!INC WORD PTR b\nPRINT b\n", " 8")]
  public void AByte_WrittenToAWord_LeavesItsHighByte(string program, string expected)
    => Assert.That(Run(program), Is.EqualTo(expected));

  [Test]
  public void AParameterByValue_IsAVariable()
    => Assert.That(Run("CALL V(7)\nPRINT F%(4)\nEND\nSUB V(BYVAL a%)\n!MOV AX, a%\n!ADD AX, 10\n!MOV a%, AX\nPRINT a%\nEND SUB\nFUNCTION F%(BYVAL a%)\n!MOV AX, a%\n!ADD AX, AX\n!MOV F%, AX\nEND FUNCTION\n"), Is.EqualTo(" 17\n 8"));

  [TestCase("!MOV AX, a%")]
  [TestCase("!MOV a%, AX")]
  [TestCase("!INC WORD PTR a%")]
  public void AParameterByReference_IsRefused(string line)
    => Refused($"q% = 7\nCALL V(q%)\nPRINT q%\nEND\nSUB V(a%)\n{line}\nEND SUB\n", "PLY1201", "inline assembler on a%, a parameter passed by reference");

  [Test]
  public void AVariableNamedAsAParameterOfAnotherType_IsNotTheParameter()
    => Assert.That(Run("q& = 7\nCALL V(q&)\nEND\nSUB V(a&)\n!MOV AX, 3\n!MOV a%, AX\nPRINT a%; a&\nEND SUB\n"), Is.EqualTo(" 3  7"));

  [Test]
  public void Memory_AtANegativeDisplacement_IsBelowTheBase()
    => Assert.That(Run("DEF SEG = &H2000\nPOKE 8, 42\nDEF SEG\n!MOV AX, &H2000\n!MOV DS, AX\n!MOV BX, 10\n!MOV AL, BYTE PTR [BX-2]\n!MOV AH, 0\n!MOV n%, AX\nPRINT n%\n"), Is.EqualTo(" 42"));
}
