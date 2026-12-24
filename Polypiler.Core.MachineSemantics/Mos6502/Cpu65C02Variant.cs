namespace Polypiler.Core.MachineSemantics.Mos6502;

/// <summary>The three 65C02 opcode sets (#1029); the profile's <c>cpu</c> names one, the bytes never decide.</summary>
public enum Cpu65C02Variant {

  /// <summary><c>synertek65c02</c>, the base CMOS set (also sold as 65SC02): no bit instructions, no <c>STP</c>/<c>WAI</c>.</summary>
  Synertek,

  /// <summary><c>rockwell65c02</c>: the base set and the 32 bit instructions <c>RMB</c>/<c>SMB</c>/<c>BBR</c>/<c>BBS</c>.</summary>
  Rockwell,

  /// <summary><c>wdc65c02</c>, the W65C02S: the Rockwell set and <c>STP</c>, <c>WAI</c>.</summary>
  Wdc

}
