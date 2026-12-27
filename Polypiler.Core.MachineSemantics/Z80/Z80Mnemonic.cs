namespace Polypiler.Core.MachineSemantics.Z80;

/// <summary>The mnemonics of the documented Z80 instruction set (#1052), as Zilog's UM0080 names them.</summary>
public enum Z80Mnemonic {

  /// <summary><c>ADC</c>: add with carry.</summary>
  ADC,

  /// <summary><c>ADD</c>: add.</summary>
  ADD,

  /// <summary><c>AND</c>: logical AND with A.</summary>
  AND,

  /// <summary><c>BIT</c>: test a bit.</summary>
  BIT,

  /// <summary><c>CALL</c>: call a routine.</summary>
  CALL,

  /// <summary><c>CCF</c>: complement the carry flag.</summary>
  CCF,

  /// <summary><c>CP</c>: compare with A.</summary>
  CP,

  /// <summary><c>CPD</c>: compare and decrement.</summary>
  CPD,

  /// <summary><c>CPDR</c>: compare, decrement and repeat.</summary>
  CPDR,

  /// <summary><c>CPI</c>: compare and increment.</summary>
  CPI,

  /// <summary><c>CPIR</c>: compare, increment and repeat.</summary>
  CPIR,

  /// <summary><c>CPL</c>: complement A.</summary>
  CPL,

  /// <summary><c>DAA</c>: decimal-adjust A.</summary>
  DAA,

  /// <summary><c>DEC</c>: decrement.</summary>
  DEC,

  /// <summary><c>DI</c>: disable interrupts.</summary>
  DI,

  /// <summary><c>DJNZ</c>: decrement B and jump relative unless zero.</summary>
  DJNZ,

  /// <summary><c>EI</c>: enable interrupts.</summary>
  EI,

  /// <summary><c>EX</c>: exchange.</summary>
  EX,

  /// <summary><c>EXX</c>: exchange BC, DE and HL with their shadows.</summary>
  EXX,

  /// <summary><c>HALT</c>: halt until an interrupt.</summary>
  HALT,

  /// <summary><c>IM</c>: set the interrupt mode.</summary>
  IM,

  /// <summary><c>IN</c>: input from a port.</summary>
  IN,

  /// <summary><c>INC</c>: increment.</summary>
  INC,

  /// <summary><c>IND</c>: input and decrement.</summary>
  IND,

  /// <summary><c>INDR</c>: input, decrement and repeat.</summary>
  INDR,

  /// <summary><c>INI</c>: input and increment.</summary>
  INI,

  /// <summary><c>INIR</c>: input, increment and repeat.</summary>
  INIR,

  /// <summary><c>JP</c>: jump.</summary>
  JP,

  /// <summary><c>JR</c>: jump relative.</summary>
  JR,

  /// <summary><c>LD</c>: load.</summary>
  LD,

  /// <summary><c>LDD</c>: load and decrement.</summary>
  LDD,

  /// <summary><c>LDDR</c>: load, decrement and repeat.</summary>
  LDDR,

  /// <summary><c>LDI</c>: load and increment.</summary>
  LDI,

  /// <summary><c>LDIR</c>: load, increment and repeat.</summary>
  LDIR,

  /// <summary><c>NEG</c>: negate A.</summary>
  NEG,

  /// <summary><c>NOP</c>: no operation.</summary>
  NOP,

  /// <summary><c>OR</c>: logical OR with A.</summary>
  OR,

  /// <summary><c>OTDR</c>: output, decrement and repeat.</summary>
  OTDR,

  /// <summary><c>OTIR</c>: output, increment and repeat.</summary>
  OTIR,

  /// <summary><c>OUT</c>: output to a port.</summary>
  OUT,

  /// <summary><c>OUTD</c>: output and decrement.</summary>
  OUTD,

  /// <summary><c>OUTI</c>: output and increment.</summary>
  OUTI,

  /// <summary><c>POP</c>: pop a register pair.</summary>
  POP,

  /// <summary><c>PUSH</c>: push a register pair.</summary>
  PUSH,

  /// <summary><c>RES</c>: reset a bit.</summary>
  RES,

  /// <summary><c>RET</c>: return.</summary>
  RET,

  /// <summary><c>RETI</c>: return from an interrupt.</summary>
  RETI,

  /// <summary><c>RETN</c>: return from a non-maskable interrupt.</summary>
  RETN,

  /// <summary><c>RL</c>: rotate left through carry.</summary>
  RL,

  /// <summary><c>RLA</c>: rotate A left through carry.</summary>
  RLA,

  /// <summary><c>RLC</c>: rotate left circular.</summary>
  RLC,

  /// <summary><c>RLCA</c>: rotate A left circular.</summary>
  RLCA,

  /// <summary><c>RLD</c>: rotate a BCD digit left.</summary>
  RLD,

  /// <summary><c>RR</c>: rotate right through carry.</summary>
  RR,

  /// <summary><c>RRA</c>: rotate A right through carry.</summary>
  RRA,

  /// <summary><c>RRC</c>: rotate right circular.</summary>
  RRC,

  /// <summary><c>RRCA</c>: rotate A right circular.</summary>
  RRCA,

  /// <summary><c>RRD</c>: rotate a BCD digit right.</summary>
  RRD,

  /// <summary><c>RST</c>: restart at a page-zero vector.</summary>
  RST,

  /// <summary><c>SBC</c>: subtract with carry.</summary>
  SBC,

  /// <summary><c>SCF</c>: set the carry flag.</summary>
  SCF,

  /// <summary><c>SET</c>: set a bit.</summary>
  SET,

  /// <summary><c>SLA</c>: shift left arithmetic.</summary>
  SLA,

  /// <summary><c>SRA</c>: shift right arithmetic.</summary>
  SRA,

  /// <summary><c>SRL</c>: shift right logical.</summary>
  SRL,

  /// <summary><c>SUB</c>: subtract from A.</summary>
  SUB,

  /// <summary><c>XOR</c>: logical exclusive OR with A.</summary>
  XOR

}
