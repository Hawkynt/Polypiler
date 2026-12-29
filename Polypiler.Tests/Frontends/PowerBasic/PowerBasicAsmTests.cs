using System.Linq;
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

  private const string GetStrLoc = "a$ = \"XYZZY\"\n! push word ptr a$\n! call GetStrLoc\n! mov ES, DX\n! mov BX, AX\n";

  [TestCase("GetStrLoc")]
  [TestCase("GET$LOC")]
  public void GetStrLoc_AnswersTheCharactersAndTheLength(string export)
    => Assert.That(Run(GetStrLoc.Replace("GetStrLoc", export) + "! mov AL, ES:[BX]\n! xor AH, AH\n! mov r%, AX\n! mov c%, CX\nPRINT r%; c%\n"), Is.EqualTo(" 88  5"));

  [Test]
  public void GetStrLoc_IsAFarPointerInTheHandlesSegment()
    => Assert.That(Run("DIM d AS WORD\n" + GetStrLoc + "! mov d, DX\n! mov o%, AX\nPRINT HEX$(d); o%\n"), Is.EqualTo("F001 0"));

  [Test]
  public void AWriteThroughThePointer_ChangesTheBasicString()
    => Assert.That(Run(GetStrLoc + "! mov byte ptr ES:[BX], 65\n! mov word ptr ES:[BX+3], &H2122\nPRINT a$\n"), Is.EqualTo("AYZ\"!"));

  [TestCase("GetStrLen")]
  [TestCase("GET$LEN")]
  public void GetStrLen_AnswersTheLengthInAxAndCx(string export)
    => Assert.That(Run($"a$ = \"XYZZY\"\n! mov AX, a$\n! push AX\n! call {export}\n! mov n%, AX\n! mov c%, CX\nPRINT n%; c%\n"), Is.EqualTo(" 5  5"));

  [Test]
  public void TheEmptyString_IsHandleZero()
    => Assert.That(Run("a$ = \"\"\n! mov AX, a$\n! mov h%, AX\n! push AX\n! call GetStrLoc\n! mov d%, DX\n! mov c%, CX\nPRINT h%; d%; c%\n"), Is.EqualTo(" 0  0  0"));

  [TestCase("4", " 89")]
  [TestCase("5", " 5")]
  public void TheLastByte_IsInsideAndTheNextIsError5(string offset, string expected)
    => Assert.That(Run($"ON ERROR GOTO T\n{GetStrLoc}! mov AL, ES:[BX+{offset}]\n! xor AH, AH\n! mov r%, AX\nPRINT r%\nEND\nT:\nPRINT ERR\nEND\n"), Is.EqualTo(expected));

  [Test]
  public void AWordPastTheEnd_IsError5()
    => Assert.That(Run($"ON ERROR GOTO T\n{GetStrLoc}! mov AX, ES:[BX+4]\nEND\nT:\nPRINT ERR\nEND\n"), Is.EqualTo(" 5"));

  [Test]
  public void TwoStrings_HaveTwoHandles()
    => Assert.That(Run("a$ = \"AB\"\nb$ = \"CD\"\n! mov AX, a$\n! mov BX, b$\n! push BX\n! call GetStrLoc\n! mov ES, DX\n! mov SI, AX\n! mov AL, ES:[SI+1]\n! mov AH, 0\n! mov r%, AX\n! mov AX, a$\n! mov h%, AX\n! mov AX, b$\n! mov k%, AX\nPRINT h%; k%; r%\n"), Is.EqualTo(" 1  2  68"));

  [Test]
  public void ABasicAssignmentAfterThePush_IsWhatTheStringManagerSees()
    => Assert.That(Run("a$ = \"XYZZY\"\n! push word ptr a$\na$ = \"Q\"\n! call GetStrLoc\n! mov ES, DX\n! mov BX, AX\n! mov AL, ES:[BX]\n! mov AH, 0\n! mov r%, AX\n! mov c%, CX\nPRINT r%; c%\n"), Is.EqualTo(" 81  1"));

  [TestCase("! add BX, 2\n! mov AL, ES:[BX-1]\n", " 90")]
  [TestCase("! sub BX, 1\n! mov AL, ES:[BX+2]\n", " 90")]
  public void AnOffset_WrapsIn16Bits(string read, string expected)
    => Assert.That(Run("a$ = \"XZ\"\n! push word ptr a$\n! call GetStrLoc\n! mov ES, DX\n! mov BX, AX\n" + read + "! mov AH, 0\n! mov r%, AX\nPRINT r%\n"), Is.EqualTo(expected));

  [Test]
  public void AWriteThatStandsBeforeTheCall_ChangesTheString()
    => Assert.That(Run("FOR i% = 1 TO 2\nIF i% = 2 THEN\n! mov byte ptr ES:[BX], 65\nELSE\n" + GetStrLoc + "END IF\nNEXT\nPRINT a$\n"), Is.EqualTo("AYZZY"));

  [Test]
  public void AWriteInAProcedureThatStandsBeforeTheCall_ChangesItsString()
    => Assert.That(Run("CALL S\nSUB S\nLOCAL i%, a$\nFOR i% = 1 TO 2\nIF i% = 2 THEN\n! mov byte ptr ES:[BX], 65\nELSE\n" + GetStrLoc + "END IF\nNEXT\nPRINT a$\nEND SUB\n"), Is.EqualTo("AYZZY"));

  [TestCase("")]
  [TestCase("SHARED a$\n")]
  public void AWriteInAnotherProcedure_ChangesTheMainProgramsString(string shared)
    => Assert.That(Run(GetStrLoc + "CALL S\nPRINT a$\nSUB S\n" + shared + "! mov byte ptr ES:[BX], 65\nEND SUB\n"), Is.EqualTo("AYZZY"));

  [Test]
  public void AStringOfTheMainProgram_IsPassedByReference()
    => Assert.That(Run(GetStrLoc + "CALL S(a$)\n! mov AL, ES:[BX]\n! mov AH, 0\n! mov r%, AX\nPRINT a$; r%\nSUB S(x$)\nx$ = \"!\" + x$\nEND SUB\n"), Is.EqualTo("!XYZZY 33"));

  [Test]
  public void PeekAndPoke_ReachTheCharacters()
    => Assert.That(Run(GetStrLoc + "! mov s%, DX\nDEF SEG = s%\nPRINT PEEK(0); PEEKI(0); PEEK$(1, 4)\nPOKE 1, 65\nPOKE$ 2, \"BC\"\nPRINT a$\n"), Is.EqualTo(" 88  22872 YZZY\nXABCY"));

  [Test]
  public void PeekPastTheEnd_IsError5()
    => Assert.That(Run($"ON ERROR GOTO T\n{GetStrLoc}! mov s%, DX\nDEF SEG = s%\nPRINT PEEK(5)\nEND\nT:\nPRINT ERR\nEND\n"), Is.EqualTo(" 5"));

  [Test]
  public void PeekAndPoke_BesideAStringCall_StillReachMemory()
    => Assert.That(Run(GetStrLoc + "DEF SEG = &H2000\nPOKE 3, 42\nPRINT PEEK(3); PEEK(4)\n"), Is.EqualTo(" 42  0"));

  [Test]
  public void AHandleOfAProcedure_IsItsOwnString()
    => Assert.That(Run("DECLARE SUB S(BYVAL x$)\nS \"hi\"\nSUB S(BYVAL x$)\n! push word ptr x$\n! call GetStrLen\n! mov n%, AX\nPRINT n%\nEND SUB\n"), Is.EqualTo(" 2"));

  [Test]
  public void AWriteThroughAProceduresHandle_ChangesItsStringInEachRecursion()
    => Assert.That(Run("CALL R(2)\nSUB R(BYVAL n%)\nLOCAL t$\nt$ = STRING$(n%, 66)\n! push word ptr t$\nIF n% > 1 THEN CALL R(n% - 1)\n! call GetStrLoc\n! mov ES, DX\n! mov BX, AX\n! mov byte ptr ES:[BX], 65\nPRINT t$\nEND SUB\n"), Is.EqualTo("A\nAB"));

  [TestCase("! mov AL, ES:[BX]\n")]
  [TestCase("! push DI\n! call GetStrLen\n")]
  public void AProceduresHandleOutsideIt_IsError5(string use)
    => Assert.That(Run($"ON ERROR GOTO T\nCALL S\n{use}END\nT:\nPRINT ERR\nEND\nSUB S\nLOCAL t$\nt$ = \"AB\"\n! mov DI, t$\n! push DI\n! call GetStrLoc\n! mov ES, DX\n! mov BX, AX\nEND SUB\n"), Is.EqualTo(" 5"));

  [Test]
  public void AStringOfADefFn_IsTheMainPrograms()
    => Assert.That(Run("a$ = \"XYZZY\"\nPRINT FNL%\nDEF FNL%\n! push word ptr a$\n! call GetStrLen\n! mov n%, AX\nFNL% = n%\nEND DEF\n"), Is.EqualTo(" 5"));

  [Test]
  public void AParameterOfADefFn_IsItsOwnString()
    => Assert.That(Run("PRINT FNL%(\"hello\")\nDEF FNL%(s$)\ns$ = s$ + \"!\"\n! push word ptr s$\n! call GetStrLen\n! mov n%, AX\nFNL% = n%\nEND DEF\n"), Is.EqualTo(" 6"));

  [Test]
  public void MemoryWithoutAStringCall_LeavesTheStringsAlone()
    => Assert.That(Run("CALL S\nSUB S\nLOCAL a$\na$ = \"Q\"\n! mov AX, a$\n! mov BX, 0\n! mov [BX], AL\n! mov AL, [BX]\n! mov r%, AX\nPRINT a$; r%\nEND SUB\n"), Is.EqualTo("Q 1"));

  [TestCase("k%", "B 1\nB 1")]
  [TestCase("k%, a$", "B 1\nBB 2")]
  public void AChain_KeepsACommonStringAlone(string common, string expected)
    => Assert.That(PowerBasicRun.Normalized(PowerBasicRun.Output("T.BAS", $"COMMON {common}\nk% = k% + 1\na$ = a$ + \"B\"\n! push word ptr a$\n! call GetStrLen\n! mov n%, AX\nPRINT a$; n%\nIF k% < 2 THEN CHAIN \"T\"\n", program: "/run/T.EXE")), Is.EqualTo(expected));

  [TestCase(255, true)]
  [TestCase(256, false)]
  public void MoreThan255Strings_AreRefused(int count, bool translated) {
    var source = string.Concat(Enumerable.Range(1, count).Select(i => $"! mov AX, v{i}$\n"));
    if (translated)
      Assert.That(Run(source + "PRINT 1\n"), Is.EqualTo(" 1"));
    else
      Refused(source, "PLY1201", "inline assembler on more than 255 strings");
  }

  [TestCase("! push 300\n! call GetStrLoc\n")]
  [TestCase("! push 7\n! call GetStrLoc\n")]
  [TestCase("! mov AX, &HF007\n! mov ES, AX\n! mov AL, ES:[0]\nEND\n! call GetStrLoc\n")]
  public void AHandleThatIsNoString_IsError5(string program)
    => Assert.That(Run($"ON ERROR GOTO T\n{program}END\nT:\nPRINT ERR\nEND\n"), Is.EqualTo(" 5"));

  [TestCase("! push 5\n! call GetStrAlloc\n", "CALL GETSTRALLOC")]
  [TestCase("! push 1\n! call RLS$ALLOC\n", "RLS$ALLOC")]
  [TestCase("! call Foo\n", "CALL FOO")]
  [TestCase("! call GET$ALLOC\n", "CALL GET$ALLOC")]
  [TestCase("! call RlsStrAlloc\n", "CALL RLSSTRALLOC")]
  [TestCase("! call [BX]\n", "CALL of a place")]
  [TestCase("a$ = \"x\"\n! mov a$, AX\n", "a handle written to a STRING variable")]
  [TestCase("SUB S(x$)\n! push word ptr x$\nx$ = \"\"\nEND SUB\n", "inline assembler on x$, a parameter passed by reference")]
  [TestCase("DIM f AS STRING * 4\n! mov AX, f\n", "inline assembler on a STRING * 4 variable")]
  public void TheStringManagerBeyondItsHandles_IsRefusedByName(string program, string message)
    => Refused(program, "PLY1201", message);

  [Test]
  public void Call_WithoutItsTarget_IsMalformed()
    => Refused("! call\n", "PLY1202", "CALL takes 1 operand(s), not 0");
}
