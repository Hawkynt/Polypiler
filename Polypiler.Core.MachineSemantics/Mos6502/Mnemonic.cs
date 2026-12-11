namespace Polypiler.Core.MachineSemantics.Mos6502;

/// <summary>
/// The 56 documented mnemonics of the NMOS 6502, as the MCS6500 programming manual names them, followed by those
/// the 65C02 variants add (#1029). The four bit instructions are one member each; their bit number is
/// <see cref="Mos6502Instruction.BitIndex"/>.
/// </summary>
public enum Mnemonic {

  /// <summary><c>ADC</c>: add with carry.</summary>
  ADC,

  /// <summary><c>AND</c>: and with the accumulator.</summary>
  AND,

  /// <summary><c>ASL</c>: arithmetic shift left.</summary>
  ASL,

  /// <summary><c>BCC</c>: branch if carry clear.</summary>
  BCC,

  /// <summary><c>BCS</c>: branch if carry set.</summary>
  BCS,

  /// <summary><c>BEQ</c>: branch if equal (zero set).</summary>
  BEQ,

  /// <summary><c>BIT</c>: test bits.</summary>
  BIT,

  /// <summary><c>BMI</c>: branch if minus.</summary>
  BMI,

  /// <summary><c>BNE</c>: branch if not equal (zero clear).</summary>
  BNE,

  /// <summary><c>BPL</c>: branch if plus.</summary>
  BPL,

  /// <summary><c>BRK</c>: force interrupt.</summary>
  BRK,

  /// <summary><c>BVC</c>: branch if overflow clear.</summary>
  BVC,

  /// <summary><c>BVS</c>: branch if overflow set.</summary>
  BVS,

  /// <summary><c>CLC</c>: clear carry.</summary>
  CLC,

  /// <summary><c>CLD</c>: clear decimal mode.</summary>
  CLD,

  /// <summary><c>CLI</c>: clear interrupt disable.</summary>
  CLI,

  /// <summary><c>CLV</c>: clear overflow.</summary>
  CLV,

  /// <summary><c>CMP</c>: compare with the accumulator.</summary>
  CMP,

  /// <summary><c>CPX</c>: compare with X.</summary>
  CPX,

  /// <summary><c>CPY</c>: compare with Y.</summary>
  CPY,

  /// <summary><c>DEC</c>: decrement memory.</summary>
  DEC,

  /// <summary><c>DEX</c>: decrement X.</summary>
  DEX,

  /// <summary><c>DEY</c>: decrement Y.</summary>
  DEY,

  /// <summary><c>EOR</c>: exclusive or with the accumulator.</summary>
  EOR,

  /// <summary><c>INC</c>: increment memory.</summary>
  INC,

  /// <summary><c>INX</c>: increment X.</summary>
  INX,

  /// <summary><c>INY</c>: increment Y.</summary>
  INY,

  /// <summary><c>JMP</c>: jump.</summary>
  JMP,

  /// <summary><c>JSR</c>: jump to subroutine.</summary>
  JSR,

  /// <summary><c>LDA</c>: load the accumulator.</summary>
  LDA,

  /// <summary><c>LDX</c>: load X.</summary>
  LDX,

  /// <summary><c>LDY</c>: load Y.</summary>
  LDY,

  /// <summary><c>LSR</c>: logical shift right.</summary>
  LSR,

  /// <summary><c>NOP</c>: no operation.</summary>
  NOP,

  /// <summary><c>ORA</c>: or with the accumulator.</summary>
  ORA,

  /// <summary><c>PHA</c>: push the accumulator.</summary>
  PHA,

  /// <summary><c>PHP</c>: push the processor status.</summary>
  PHP,

  /// <summary><c>PLA</c>: pull the accumulator.</summary>
  PLA,

  /// <summary><c>PLP</c>: pull the processor status.</summary>
  PLP,

  /// <summary><c>ROL</c>: rotate left.</summary>
  ROL,

  /// <summary><c>ROR</c>: rotate right.</summary>
  ROR,

  /// <summary><c>RTI</c>: return from interrupt.</summary>
  RTI,

  /// <summary><c>RTS</c>: return from subroutine.</summary>
  RTS,

  /// <summary><c>SBC</c>: subtract with borrow.</summary>
  SBC,

  /// <summary><c>SEC</c>: set carry.</summary>
  SEC,

  /// <summary><c>SED</c>: set decimal mode.</summary>
  SED,

  /// <summary><c>SEI</c>: set interrupt disable.</summary>
  SEI,

  /// <summary><c>STA</c>: store the accumulator.</summary>
  STA,

  /// <summary><c>STX</c>: store X.</summary>
  STX,

  /// <summary><c>STY</c>: store Y.</summary>
  STY,

  /// <summary><c>TAX</c>: transfer the accumulator to X.</summary>
  TAX,

  /// <summary><c>TAY</c>: transfer the accumulator to Y.</summary>
  TAY,

  /// <summary><c>TSX</c>: transfer the stack pointer to X.</summary>
  TSX,

  /// <summary><c>TXA</c>: transfer X to the accumulator.</summary>
  TXA,

  /// <summary><c>TXS</c>: transfer X to the stack pointer.</summary>
  TXS,

  /// <summary><c>TYA</c>: transfer Y to the accumulator.</summary>
  TYA,

  /// <summary><c>BRA</c>: branch always (65C02).</summary>
  BRA,

  /// <summary><c>PHX</c>: push X (65C02).</summary>
  PHX,

  /// <summary><c>PHY</c>: push Y (65C02).</summary>
  PHY,

  /// <summary><c>PLX</c>: pull X (65C02).</summary>
  PLX,

  /// <summary><c>PLY</c>: pull Y (65C02).</summary>
  PLY,

  /// <summary><c>STZ</c>: store zero (65C02).</summary>
  STZ,

  /// <summary><c>TRB</c>: test and reset bits (65C02).</summary>
  TRB,

  /// <summary><c>TSB</c>: test and set bits (65C02).</summary>
  TSB,

  /// <summary><c>RMB0</c>–<c>RMB7</c>: reset a bit of a page-zero byte (Rockwell and WDC 65C02).</summary>
  RMB,

  /// <summary><c>SMB0</c>–<c>SMB7</c>: set a bit of a page-zero byte (Rockwell and WDC 65C02).</summary>
  SMB,

  /// <summary><c>BBR0</c>–<c>BBR7</c>: branch if a bit of a page-zero byte is reset (Rockwell and WDC 65C02).</summary>
  BBR,

  /// <summary><c>BBS0</c>–<c>BBS7</c>: branch if a bit of a page-zero byte is set (Rockwell and WDC 65C02).</summary>
  BBS,

  /// <summary><c>STP</c>: stop the clock until reset (WDC 65C02).</summary>
  STP,

  /// <summary><c>WAI</c>: wait for an interrupt (WDC 65C02).</summary>
  WAI

}
