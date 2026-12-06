using System;
using System.Collections.Generic;
using System.Globalization;
using System.Linq;
using Polypiler.Core.IR;

namespace Polypiler.Core.Backends.Batch;

public static partial class DosBatchEmitter {

  private sealed partial class Writer {

    private void EmitTablesAndHelpers() {
      // Emit higher-level subroutines first (they may request Level-1 helpers and Level-0 tables!).
      if (this._usedHelpers.Contains("pdec")) this.EmitPdec(signed: true);
      if (this._usedHelpers.Contains("pdecu")) this.EmitPdec(signed: false);
      if (this._usedHelpers.Contains("pdec6")) this.EmitPdec64(signed: true);
      if (this._usedHelpers.Contains("pdec6u")) this.EmitPdec64(signed: false);
      if (this._usedHelpers.Contains("pd64s")) this.EmitSDiv64();
      if (this._usedHelpers.Contains("pd64u")) this.EmitUDiv64();
      if (this._usedHelpers.Contains("pa64")) this.EmitAddSub64(isSub: false);
      if (this._usedHelpers.Contains("ps64")) this.EmitAddSub64(isSub: true);
      if (this._usedHelpers.Contains("pneg64")) this.EmitNeg64();
      if (this._usedHelpers.Contains("pc64u")) this.EmitCmp64(signed: false);
      if (this._usedHelpers.Contains("pc64s")) this.EmitCmp64(signed: true);
      if (this._usedHelpers.Contains("pm64")) this.EmitMul64();
      if (this._usedHelpers.Contains("pshl64")) this.EmitShift64(ShiftKind.Left);
      if (this._usedHelpers.Contains("pshr64")) this.EmitShift64(ShiftKind.RightLogical);
      if (this._usedHelpers.Contains("psar64")) this.EmitShift64(ShiftKind.RightArithmetic);
      if (this._usedHelpers.Contains("pbit64")) this.EmitBit64();
      if (this._usedHelpers.Contains("pmrem")) this.EmitMapRemove();
      if (this._usedHelpers.Contains("pmfnd")) this.EmitMapFind();
      if (this._usedHelpers.Contains("plfnd")) this.EmitListFind();
      if (this._usedHelpers.Contains("pmalc")) this.EmitMapAlloc();
      if (this._usedHelpers.Contains("pstq")) this.EmitStrEq();
      if (this._usedHelpers.Contains("pstc")) this.EmitStrConcat();
      if (this._needsIsa) this.EmitIsaHelper();

      // Level-1 subroutines (may request Level-0 tables).
      if (this._usedHelpers.Contains("psdiv")) this.EmitSDiv32();
      if (this._usedHelpers.Contains("pudiv")) this.EmitUDiv32();
      if (this._usedHelpers.Contains("pmulw")) this.EmitMulWide32();
      if (this._usedHelpers.Contains("pmul")) this.EmitMul32();
      if (this._usedHelpers.Contains("pshl")) this.EmitShift32(ShiftKind.Left);
      if (this._usedHelpers.Contains("pshr")) this.EmitShift32(ShiftKind.RightLogical);
      if (this._usedHelpers.Contains("psar")) this.EmitShift32(ShiftKind.RightArithmetic);
      if (this._usedHelpers.Contains("prol")) this.EmitShift32(ShiftKind.RotateLeft);
      if (this._usedHelpers.Contains("pror")) this.EmitShift32(ShiftKind.RotateRight);
      if (this._usedHelpers.Contains("ppex")) this.EmitPextPdep32(isExtract: true);
      if (this._usedHelpers.Contains("ppdp")) this.EmitPextPdep32(isExtract: false);
      if (this._usedHelpers.Contains("ppcn")) this.EmitPopCount32();
      if (this._usedHelpers.Contains("pclz")) this.EmitClzCtz32(leading: true);
      if (this._usedHelpers.Contains("pctz")) this.EmitClzCtz32(leading: false);
      if (this._usedHelpers.Contains("pmal")) this.EmitMemAlloc();
      if (this._usedHelpers.Contains("pstrw")) this.EmitStrPoolWriteHelper();
      if (this._usedHelpers.Contains("padd")) this.EmitAddSub32Helper(isSub: false);
      if (this._usedHelpers.Contains("psub")) this.EmitAddSub32Helper(isSub: true);
      if (this._usedHelpers.Contains("pneg")) this.EmitNeg32Helper();
      if (this._usedHelpers.Contains("pand")) this.EmitBitwise32Helper('B', "PAND");
      if (this._usedHelpers.Contains("por")) this.EmitBitwise32Helper('O', "POR");
      if (this._usedHelpers.Contains("pxor")) this.EmitBitwise32Helper('X', "PXOR");
      if (this._usedHelpers.Contains("pnot")) this.EmitNot32Helper();
      if (this._usedHelpers.Contains("pcmps")) this.EmitCmp32Helper(signed: true);
      if (this._usedHelpers.Contains("pcmpu")) this.EmitCmp32Helper(signed: false);

      // CLI hex parameter parsers (Level-0 return via PLYN).
      if (this._needsParamParser) this.EmitParamParser(is64: false);
      if (this._needsParamParser64) this.EmitParamParser(is64: true);

      // Level-0 lookup tables (emitted strictly on demand).
      var needsCrumb = this._needsAdder || this._needsAnd || this._needsOr || this._needsXor;
      if (needsCrumb) this.EmitCrumbCodecTables();
      if (this._needsAdder) this.EmitAdderTable();
      if (this._needsNot) this.EmitUnaryNibbleTable('N', x => (~x) & 0xF);
      if (this._needsSignFlip) this.EmitUnaryNibbleTable("KS", x => x ^ 8);
      if (this._needsPopCountTable) this.EmitUnaryNibbleTable("KP", x => System.Numerics.BitOperations.PopCount((uint)x));
      if (this._needsAnd || this._needsOr || this._needsXor) this.EmitBitwiseDriver();
      if (this._needsAnd) this.EmitBinaryCrumbTable("B", (l, r) => l & r);
      if (this._needsOr) this.EmitBinaryCrumbTable("O", (l, r) => l | r);
      if (this._needsXor) this.EmitBinaryCrumbTable("X", (l, r) => l ^ r);
      if (this._needsCompare) this.EmitCompareTable();
      if (this._needsShiftLeft) this.EmitShiftTable("KL", left: true);
      if (this._needsShiftRight) this.EmitShiftTable("KR", left: false);
      if (this._needsInc) this.EmitIncDecTable("IN", inc: true);
      if (this._needsDec) this.EmitIncDecTable("DN", inc: false);
      if (this._needsMemory) this.EmitMemoryTables();
      if (this._needsStrings) this.EmitStringPoolTables();
    }

    private enum ShiftKind { Left, RightLogical, RightArithmetic, RotateLeft, RotateRight }

    // === Level-0 Lookup Tables ===

    private void EmitCrumbCodecTables() {
      // Unpack 4-bit hex nibble -> 2-bit high/low crumbs (ZH, ZL), returning via ZU.
      for (var x = 0; x < 16; ++x) {
        this.Mark($"UH{_hex[x]}");
        this.Set("ZH", (x >> 2).ToString(CultureInfo.InvariantCulture));
        this.Set("ZL", (x & 3).ToString(CultureInfo.InvariantCulture));
        this.Jump("%ZU%");
      }

      // Pack 2-bit high/low crumbs -> 4-bit hex nibble in PLYD, returning via PLYN.
      for (var hi = 0; hi < 4; ++hi)
        for (var lo = 0; lo < 4; ++lo) {
          this.Mark($"PK{hi}{lo}");
          this.Set(_digitResult, _hex[(hi << 2) | lo].ToString());
          this.Jump(Read(_continuation));
        }
    }

    private void EmitAdderTable() {
      // 4-bit nibble adder composed from two 2-bit crumb additions (32-entry table instead of 512).
      this.Mark("A");
      this.Set("ZU", "AU1");
      this.Jump("UH%ZA%");
      this.Mark("AU1");
      this.Set("Z1", "%ZH%");
      this.Set("Z2", "%ZL%");
      this.Set("ZU", "AU2");
      this.Jump("UH%ZB%");
      this.Mark("AU2");
      this.Set("ZU", "AA1");
      this.Jump($"CA%Z2%%ZL%{Read(_carry)}");
      this.Mark("AA1");
      this.Set("Z2", Read(_digitResult));
      this.Set("ZU", "AA2");
      this.Jump($"CA%Z1%%ZH%{Read(_carry)}");
      this.Mark("AA2");
      this.Jump($"PK{Read(_digitResult)}%Z2%");

      for (var left = 0; left < 4; ++left)
        for (var right = 0; right < 4; ++right)
          for (var carry = 0; carry <= 1; ++carry) {
            var sum = left + right + carry;
            this.Mark($"CA{left}{right}{carry}");
            this.Set(_digitResult, (sum & 3).ToString(CultureInfo.InvariantCulture));
            this.Set(_carry, sum < 4 ? "0" : "1");
            this.Jump("%ZU%");
          }
    }

    private void EmitUnaryNibbleTable(char prefix, Func<int, int> fn) => this.EmitUnaryNibbleTable(prefix.ToString(), fn);

    private void EmitUnaryNibbleTable(string prefix, Func<int, int> fn) {
      for (var x = 0; x < 16; ++x) {
        this.Mark($"{prefix}{_hex[x]}");
        this.Set(_digitResult, _hex[fn(x)].ToString());
        this.Jump(Read(_continuation));
      }
    }

    private void EmitBitwiseDriver() {
      this.Mark("PBIT");
      this.Set("ZU", "BU1");
      this.Jump("UH%ZA%");
      this.Mark("BU1");
      this.Set("Z1", "%ZH%");
      this.Set("Z2", "%ZL%");
      this.Set("ZU", "BU2");
      this.Jump("UH%ZB%");
      this.Mark("BU2");
      this.Set("ZU", "BA1");
      this.Jump("%ZO%%Z2%%ZL%");
      this.Mark("BA1");
      this.Set("Z2", Read(_digitResult));
      this.Set("ZU", "BA2");
      this.Jump("%ZO%%Z1%%ZH%");
      this.Mark("BA2");
      this.Jump($"PK{Read(_digitResult)}%Z2%");
    }

    private void EmitBinaryCrumbTable(string prefix, Func<int, int, int> fn) {
      for (var l = 0; l < 4; ++l)
        for (var r = 0; r < 4; ++r) {
          this.Mark($"{prefix}{l}{r}");
          this.Set(_digitResult, fn(l, r).ToString(CultureInfo.InvariantCulture));
          this.Jump("%ZU%");
        }
    }

    private void EmitCompareTable() {
      // Fallthrough nibble comparison ladder (40 lines instead of 768).
      this.Mark("DC");
      this.Line("IF %ZA%==%ZB% GOTO DCEQ");
      this.Jump("DC%ZA%");
      for (var l = 15; l >= 1; --l) {
        this.Mark($"DC{_hex[l]}");
        this.Line($"IF %ZB%=={_hex[l - 1]} GOTO DCG");
      }

      this.Mark("DC0");
      this.Set(_flag, "L");
      this.Jump(Read(_continuation));
      this.Mark("DCG");
      this.Set(_flag, "G");
      this.Jump(Read(_continuation));
      this.Mark("DCEQ");
      this.Set(_flag, "E");
      this.Jump(Read(_continuation));
    }

    private void EmitShiftTable(string prefix, bool left) {
      for (var x = 0; x < 16; ++x)
        for (var c = 0; c <= 1; ++c) {
          var res = left ? ((x << 1) | c) & 0xF : (x >> 1) | (c << 3);
          var cout = left ? (x >> 3) & 1 : x & 1;
          this.Mark($"{prefix}{_hex[x]}{c}");
          this.Set(_digitResult, _hex[res].ToString());
          this.Set(_carry, cout.ToString(CultureInfo.InvariantCulture));
          this.Jump(Read(_continuation));
        }
    }

    private void EmitIncDecTable(string prefix, bool inc) {
      for (var x = 0; x < 16; ++x) {
        var res = inc ? (x + 1) & 0xF : (x - 1) & 0xF;
        var carry = inc ? (x == 15 ? "1" : "0") : (x == 0 ? "1" : "0");
        this.Mark($"{prefix}{_hex[x]}");
        this.Set(_digitResult, _hex[res].ToString());
        this.Set(_carry, carry);
        this.Jump(Read(_continuation));
      }
    }

    private void EmitMemoryTables() {
      // Dynamic indirect read via temporary helper batch file; dynamic write via native LHS expansion.
      this.Mark("MR");
      for (var d = 0; d < _digitCount; ++d) {
        var redir = d == 0 ? ">" : ">>";
        this.Line($"ECHO @SET R0{d}=%%M%ZA%%ZB%{d}%%{redir}_PLY.BAT");
      }

      this.Line("CALL _PLY.BAT");
      this.Jump(Read(_continuation));

      this.Mark("MW");
      for (var d = 0; d < _digitCount; ++d)
        this.Set($"M%ZA%%ZB%{d}", Read(Digit("R0", d)));
      this.Jump(Read(_continuation));
    }

    private void EmitStringPoolTables() {
      this.Mark("GR");
      this.Line("FOR %%D IN (0 1 2 3 4 5) DO SET R0%%D=0");
      this.Line("ECHO @SET PLYS=%%ST%ZA%%ZB%%%>_PLY.BAT");
      this.Line("ECHO @SET R06=%%SL%ZA%%ZB%0%%>>_PLY.BAT");
      this.Line("ECHO @SET R07=%%SL%ZA%%ZB%1%%>>_PLY.BAT");
      this.Line("CALL _PLY.BAT");
      this.Jump(Read(_continuation));

      this.Mark("GQ");
      this.Line("FOR %%D IN (0 1 2 3 4 5) DO SET R1%%D=0");
      this.Line("ECHO @SET PLYQ=%%ST%ZA%%ZB%%%>_PLY.BAT");
      this.Line("ECHO @SET R16=%%SL%ZA%%ZB%0%%>>_PLY.BAT");
      this.Line("ECHO @SET R17=%%SL%ZA%%ZB%1%%>>_PLY.BAT");
      this.Line("CALL _PLY.BAT");
      this.Jump(Read(_continuation));

      this.Mark("GW");
      this.Set("ST%ZA%%ZB%", Read("PLYS"));
      this.Set("SL%ZA%%ZB%0", Read("R16"));
      this.Set("SL%ZA%%ZB%1", Read("R17"));
      this.Jump(Read(_continuation));
    }

    private void EmitParamParser(bool is64) {
      var name = is64 ? "PPAR6" : "PPAR";
      var lp = this.HelperLabel();
      var dn = this.HelperLabel();
      var noShift = this.HelperLabel();
      this.Mark(name);
      this.EmitLoadConst32("R0", 0);
      if (is64)
        this.EmitLoadConst32("R1", 0);
      this.Mark(lp);
      this.Line($"IF \"%1\"==\".\" GOTO {dn}");
      this.Line($"IF \"%1\"==\"\" GOTO {dn}");
      if (is64) {
        for (var d = 0; d < 7; ++d)
          this.Set(Digit("R0", d), Read(Digit("R0", d + 1)));
        this.Set("R07", Read("R10"));
        for (var d = 0; d < 7; ++d)
          this.Set(Digit("R1", d), Read(Digit("R1", d + 1)));
        this.Set("R17", "%1");
      } else {
        for (var d = 0; d < 7; ++d)
          this.Set(Digit("R0", d), Read(Digit("R0", d + 1)));
        this.Set("R07", "%1");
      }

      this.Line("SHIFT");
      this.Jump(lp);
      this.Mark(dn);
      this.Line($"IF NOT \"%1\"==\".\" GOTO {noShift}");
      this.Line("SHIFT");
      this.Mark(noShift);
      this.Jump(Read(_continuation));
    }

    // === Level-1 Subroutines (return via PLYN1) ===

    private void EmitAddSub32Helper(bool isSub) {
      this.RequireAdder();
      if (isSub)
        this.RequireNot();
      this.Mark(isSub ? "PSUB" : "PADD");
      this.Set(_carry, isSub ? "1" : "0");
      for (var d = _digitCount - 1; d >= 0; --d) {
        var rNib = Read(Digit("R1", d));
        if (isSub) {
          var afterNot = this.HelperLabel();
          this.Set(_continuation, afterNot);
          this.Jump($"N{rNib}");
          this.Mark(afterNot);
          rNib = Read(_digitResult);
        }

        this.EmitAddNibble(Read(Digit("R0", d)), rNib, this.HelperLabel());
        this.Set(Digit("R0", d), Read(_digitResult));
      }

      this.Jump(Read(_continuation1));
    }

    private void EmitNeg32Helper() {
      this.RequireAdder();
      this.RequireNot();
      this.Mark("PNEG");
      this.Set(_carry, "1");
      for (var d = _digitCount - 1; d >= 0; --d) {
        var afterNot = this.HelperLabel();
        this.Set(_continuation, afterNot);
        this.Jump($"N{Read(Digit("R0", d))}");
        this.Mark(afterNot);
        this.EmitAddNibble(Read(_digitResult), "0", this.HelperLabel());
        this.Set(Digit("R0", d), Read(_digitResult));
      }

      this.Jump(Read(_continuation1));
    }

    private void EmitNot32Helper() {
      this.RequireNot();
      this.Mark("PNOT");
      for (var d = 0; d < _digitCount; ++d) {
        var resume = this.HelperLabel();
        this.Set(_continuation, resume);
        this.Jump($"N{Read(Digit("R0", d))}");
        this.Mark(resume);
        this.Set(Digit("R0", d), Read(_digitResult));
      }

      this.Jump(Read(_continuation1));
    }

    private void EmitBitwise32Helper(char tablePrefix, string name) {
      if (tablePrefix == 'B') this.RequireAnd();
      else if (tablePrefix == 'O') this.RequireOr();
      else this.RequireXor();
      this.Mark(name);
      this.Set("ZO", tablePrefix.ToString());
      for (var d = 0; d < _digitCount; ++d) {
        var resume = this.HelperLabel();
        this.Set("ZA", Read(Digit("R0", d)));
        this.Set("ZB", Read(Digit("R1", d)));
        this.Set(_continuation, resume);
        this.Jump("PBIT");
        this.Mark(resume);
        this.Set(Digit("R0", d), Read(_digitResult));
      }

      this.Jump(Read(_continuation1));
    }

    private void EmitCmp32Helper(bool signed) {
      this.RequireCompare();
      if (signed) {
        this.RequireSignFlip();
        this.ReserveVar("PLYX", 1);
        this.ReserveVar("PLYY", 1);
      }

      this.Mark(signed ? "PCMPS" : "PCMPU");
      for (var d = 0; d < _digitCount; ++d) {
        string lNib, rNib;
        if (signed && d == 0) {
          var s1 = this.HelperLabel();
          this.Set(_continuation, s1);
          this.Jump($"KS{Read("R00")}");
          this.Mark(s1);
          this.Set("PLYX", Read(_digitResult));
          var s2 = this.HelperLabel();
          this.Set(_continuation, s2);
          this.Jump($"KS{Read("R10")}");
          this.Mark(s2);
          this.Set("PLYY", Read(_digitResult));
          lNib = Read("PLYX");
          rNib = Read("PLYY");
        } else {
          lNib = Read(Digit("R0", d));
          rNib = Read(Digit("R1", d));
        }

        this.EmitCompareNibble(lNib, rNib, this.HelperLabel());
        if (d < _digitCount - 1)
          this.Line($"IF NOT %PLYF%==E GOTO {Read(_continuation1)}");
      }

      this.Jump(Read(_continuation1));
    }

    private void EmitShiftOneBit32(string reg, ShiftKind kind) {
      if (kind is ShiftKind.Left or ShiftKind.RotateLeft) {
        this.RequireShiftLeft();
        this.Set(_carry, "0");
        if (kind == ShiftKind.RotateLeft)
          this.EmitSetIfHighBit(Read(Digit(reg, 0)), _carry, "1");

        for (var d = _digitCount - 1; d >= 0; --d) {
          var resume = this.HelperLabel();
          this.Set(_continuation, resume);
          this.Jump($"KL{Read(Digit(reg, d))}{Read(_carry)}");
          this.Mark(resume);
          this.Set(Digit(reg, d), Read(_digitResult));
        }
      } else {
        this.RequireShiftRight();
        this.Set(_carry, "0");
        if (kind == ShiftKind.RightArithmetic)
          this.EmitSetIfHighBit(Read(Digit(reg, 0)), _carry, "1");
        else if (kind == ShiftKind.RotateRight)
          this.EmitSetIfOdd(Read(Digit(reg, 7)), _carry, "1");

        for (var d = 0; d < _digitCount; ++d) {
          var resume = this.HelperLabel();
          this.Set(_continuation, resume);
          this.Jump($"KR{Read(Digit(reg, d))}{Read(_carry)}");
          this.Mark(resume);
          this.Set(Digit(reg, d), Read(_digitResult));
        }
      }
    }

    private void EmitShift32(ShiftKind kind) {
      this.RequireDec();
      var name = kind switch {
        ShiftKind.Left => "PSHL",
        ShiftKind.RightLogical => "PSHR",
        ShiftKind.RightArithmetic => "PSAR",
        ShiftKind.RotateLeft => "PROL",
        _ => "PROR"
      };
      this.ReserveVar("PLYK", 1);
      this.Mark(name);
      // Low 5 bits of R1: bit 4 = R16 odd, bits 3..0 = R17.
      var no16 = this.HelperLabel();
      this.Set("PLYK", "0");
      this.EmitSetIfOdd("%R16%", "PLYK", "1");
      this.Line($"IF %PLYK%==0 GOTO {no16}");
      // Fast 16-bit shift/rotate (4 nibbles).
      if (kind == ShiftKind.Left) {
        for (var d = 0; d < 4; ++d)
          this.Set(Digit("R0", d), Read(Digit("R0", d + 4)));
        this.Line("FOR %%D IN (4 5 6 7) DO SET R0%%D=0");
      } else if (kind == ShiftKind.RightLogical) {
        for (var d = 7; d >= 4; --d)
          this.Set(Digit("R0", d), Read(Digit("R0", d - 4)));
        this.Line("FOR %%D IN (0 1 2 3) DO SET R0%%D=0");
      } else if (kind == ShiftKind.RightArithmetic) {
        this.Set("PLYK", "0");
        this.EmitSetIfHighBit("%R00%", "PLYK", "F");
        for (var d = 7; d >= 4; --d)
          this.Set(Digit("R0", d), Read(Digit("R0", d - 4)));
        this.Line("FOR %%D IN (0 1 2 3) DO SET R0%%D=%PLYK%");
      } else {
        // Rotate 16 bits swaps high and low 4 nibbles!
        this.Reg(2);
        for (var d = 0; d < 4; ++d)
          this.Set(Digit("R2", d), Read(Digit("R0", d)));
        for (var d = 0; d < 4; ++d)
          this.Set(Digit("R0", d), Read(Digit("R0", d + 4)));
        for (var d = 0; d < 4; ++d)
          this.Set(Digit("R0", d + 4), Read(Digit("R2", d)));
      }

      this.Mark(no16);
      this.Set("PLYK", "%R17%");
      var lp = this.HelperLabel();
      var dn = this.HelperLabel();
      this.Mark(lp);
      this.Line($"IF %PLYK%==0 GOTO {dn}");
      this.EmitShiftOneBit32("R0", kind);
      var afterDec = this.HelperLabel();
      this.Set(_continuation, afterDec);
      this.Jump("DN%PLYK%");
      this.Mark(afterDec);
      this.Set("PLYK", Read(_digitResult));
      this.Jump(lp);
      this.Mark(dn);
      this.Jump(Read(_continuation1));
    }

    private void EmitMul32() {
      // Wrapping 32-bit multiply: R0 = (R0 * R1) mod 2^32. Uses R2 (acc), R3 (a).
      this.RequireAdder();
      this.RequireShiftLeft();
      this.RequireShiftRight();
      this.Reg(2);
      this.Reg(3);
      this.ReserveVar("PLYK", 1);
      var lp = this.HelperLabel();
      var skipAdd = this.HelperLabel();
      var dn = this.HelperLabel();
      this.Mark("PMUL");
      this.EmitCopySlot32("R3", "R0");
      this.EmitLoadConst32("R2", 0);
      this.Mark(lp);
      this.EmitJumpIfZero32("R1", dn);
      this.Set("PLYK", "0");
      this.EmitSetIfOdd("%R17%", "PLYK", "1");
      this.Line($"IF %PLYK%==0 GOTO {skipAdd}");
      // R2 = R2 + R3
      this.Set(_carry, "0");
      for (var d = _digitCount - 1; d >= 0; --d) {
        this.EmitAddNibble(Read(Digit("R2", d)), Read(Digit("R3", d)), this.HelperLabel());
        this.Set(Digit("R2", d), Read(_digitResult));
      }

      this.Mark(skipAdd);
      this.EmitShiftOneBit32("R3", ShiftKind.Left);
      this.EmitShiftOneBit32("R1", ShiftKind.RightLogical);
      this.Jump(lp);
      this.Mark(dn);
      this.EmitCopySlot32("R0", "R2");
      this.Jump(Read(_continuation1));
    }

    private void EmitMulWide32() {
      // Full unsigned 32x32 -> 64-bit product: (R2=hi, R0=lo) = R0 * R1. Uses R3 (a_lo), R4 (a_hi), R5 (acc_lo).
      this.RequireAdder();
      this.RequireShiftLeft();
      this.RequireShiftRight();
      this.Reg(2);
      this.Reg(3);
      this.Reg(4);
      this.Reg(5);
      this.ReserveVar("PLYK", 1);
      var lp = this.HelperLabel();
      var skipAdd = this.HelperLabel();
      var dn = this.HelperLabel();
      this.Mark("PMULW");
      this.EmitCopySlot32("R3", "R0");
      this.EmitLoadConst32("R4", 0);
      this.EmitLoadConst32("R5", 0);
      this.EmitLoadConst32("R2", 0);
      this.Mark(lp);
      this.EmitJumpIfZero32("R1", dn);
      this.Set("PLYK", "0");
      this.EmitSetIfOdd("%R17%", "PLYK", "1");
      this.Line($"IF %PLYK%==0 GOTO {skipAdd}");
      // (R2, R5) += (R4, R3)
      this.Set(_carry, "0");
      for (var d = _digitCount - 1; d >= 0; --d) {
        this.EmitAddNibble(Read(Digit("R5", d)), Read(Digit("R3", d)), this.HelperLabel());
        this.Set(Digit("R5", d), Read(_digitResult));
      }

      for (var d = _digitCount - 1; d >= 0; --d) {
        this.EmitAddNibble(Read(Digit("R2", d)), Read(Digit("R4", d)), this.HelperLabel());
        this.Set(Digit("R2", d), Read(_digitResult));
      }

      this.Mark(skipAdd);
      // Shift 64-bit (R4, R3) left 1 bit.
      this.Set(_carry, "0");
      for (var d = _digitCount - 1; d >= 0; --d) {
        var r = this.HelperLabel();
        this.Set(_continuation, r);
        this.Jump($"KL{Read(Digit("R3", d))}{Read(_carry)}");
        this.Mark(r);
        this.Set(Digit("R3", d), Read(_digitResult));
      }

      for (var d = _digitCount - 1; d >= 0; --d) {
        var r = this.HelperLabel();
        this.Set(_continuation, r);
        this.Jump($"KL{Read(Digit("R4", d))}{Read(_carry)}");
        this.Mark(r);
        this.Set(Digit("R4", d), Read(_digitResult));
      }

      this.EmitShiftOneBit32("R1", ShiftKind.RightLogical);
      this.Jump(lp);
      this.Mark(dn);
      this.EmitCopySlot32("R0", "R5");
      this.Jump(Read(_continuation1));
    }

    private void EmitUDiv32() {
      // Unsigned 32-bit restoring division: R0 / R1 -> R0=quot, R1=rem. Traps DivideByZero if R1==0.
      this.RequireAdder();
      this.RequireNot();
      this.RequireCompare();
      this.RequireShiftLeft();
      this.RequireDec();
      this.RequireExceptions();
      this.Reg(2); // Q
      this.Reg(3); // REM
      this.Reg(4); // Dividend
      this.Reg(5); // Divisor
      this.ReserveVar("PLYK", 1);
      this.ReserveVar("PLYJ", 1);
      var nonZero = this.HelperLabel();
      var lp = this.HelperLabel();
      var noSub = this.HelperLabel();
      var dn = this.HelperLabel();
      this.Mark("PUDIV");
      this.EmitJumpIfNonZero32("R1", nonZero);
      this.EmitSetTrapState(IrExceptionClass.DivideByZeroException, "DivideByZero");
      this.Jump(Read(_continuation1));

      this.Mark(nonZero);
      this.EmitCopySlot32("R4", "R0");
      this.EmitCopySlot32("R5", "R1");
      this.EmitLoadConst32("R2", 0);
      this.EmitLoadConst32("R3", 0);
      this.Set("PLYJ", "2");
      this.Set("PLYK", "0");
      this.Mark(lp);
      // Decrement 2-nibble counter (PLYJ, PLYK) from 0x20 down to 0x00.
      var cntOk = this.HelperLabel();
      var decHi = this.HelperLabel();
      var setLo = this.HelperLabel();
      var decDone = this.HelperLabel();
      this.Line($"IF NOT %PLYK%==0 GOTO {cntOk}");
      this.Line($"IF %PLYJ%==0 GOTO {dn}");
      this.Set(_continuation, decHi);
      this.Jump("DN%PLYJ%");
      this.Mark(decHi);
      this.Set("PLYJ", Read(_digitResult));
      this.Set("PLYK", "F");
      this.Jump(decDone);
      this.Mark(cntOk);
      this.Set(_continuation, setLo);
      this.Jump("DN%PLYK%");
      this.Mark(setLo);
      this.Set("PLYK", Read(_digitResult));
      this.Mark(decDone);

      // Shift MSB of R4 into LSB of R3.
      this.Set(_carry, "0");
      for (var d = _digitCount - 1; d >= 0; --d) {
        var r = this.HelperLabel();
        this.Set(_continuation, r);
        this.Jump($"KL{Read(Digit("R4", d))}{Read(_carry)}");
        this.Mark(r);
        this.Set(Digit("R4", d), Read(_digitResult));
      }

      for (var d = _digitCount - 1; d >= 0; --d) {
        var r = this.HelperLabel();
        this.Set(_continuation, r);
        this.Jump($"KL{Read(Digit("R3", d))}{Read(_carry)}");
        this.Mark(r);
        this.Set(Digit("R3", d), Read(_digitResult));
      }

      // Shift Q (R2) left 1 bit.
      this.EmitShiftOneBit32("R2", ShiftKind.Left);

      // Compare R3 vs R5 (unsigned).
      var cmpDone = this.HelperLabel();
      for (var d = 0; d < _digitCount; ++d) {
        this.EmitCompareNibble(Read(Digit("R3", d)), Read(Digit("R5", d)), this.HelperLabel());
        if (d < _digitCount - 1)
          this.Line($"IF NOT %PLYF%==E GOTO {cmpDone}");
      }

      this.Mark(cmpDone);
      this.Line($"IF %PLYF%==L GOTO {noSub}");
      // R3 = R3 - R5
      this.Set(_carry, "1");
      for (var d = _digitCount - 1; d >= 0; --d) {
        var an = this.HelperLabel();
        this.Set(_continuation, an);
        this.Jump($"N{Read(Digit("R5", d))}");
        this.Mark(an);
        this.EmitAddNibble(Read(Digit("R3", d)), Read(_digitResult), this.HelperLabel());
        this.Set(Digit("R3", d), Read(_digitResult));
      }

      // Set LSB of Q (R27 is even after left shift, so +1 sets bit 0).
      this.Set(_carry, "0");
      this.EmitAddNibble("%R27%", "1", this.HelperLabel());
      this.Set("R27", Read(_digitResult));
      this.Mark(noSub);
      this.Jump(lp);

      this.Mark(dn);
      this.EmitCopySlot32("R0", "R2");
      this.EmitCopySlot32("R1", "R3");
      this.Jump(Read(_continuation1));
    }

    private void EmitSDiv32() {
      // Signed 32-bit div/rem: R0 / R1 -> R0=quot, R1=rem. Uses PLYX (signQ), PLYY (signR), PLYN1 saved in R6/SDRET.
      this.RequireHelper("pudiv");
      this.RequireHelper("pneg");
      this.RequireExceptions();
      this.ReserveVar("PLYX", 1);
      this.ReserveVar("PLYY", 1);
      this.ReserveVar("SDR1", 8);
      var notOv = this.HelperLabel();
      var posA = this.HelperLabel();
      var posB = this.HelperLabel();
      var afterDiv = this.HelperLabel();
      var skipNegQ = this.HelperLabel();
      var skipNegR = this.HelperLabel();
      var retLbl = this.HelperLabel();
      this.Mark("PSDIV");
      this.Set("SDR1", Read(_continuation1));
      // Check INT_MIN / -1.
      this.Line($"IF NOT {PackSlot("R0")}==80000000 GOTO {notOv}");
      this.Line($"IF NOT {PackSlot("R1")}==FFFFFFFF GOTO {notOv}");
      this.EmitSetTrapState(IrExceptionClass.OverflowException, "IntegerOverflow");
      this.Jump("%SDR1%");

      this.Mark(notOv);
      this.Set("PLYX", "0");
      this.Set("PLYY", "0");
      this.EmitSetIfHighBit("%R00%", "PLYY", "1");
      this.EmitSetIfHighBit("%R10%", "PLYX", "1");

      // If R0 < 0: negate R0.
      this.Line($"IF %PLYY%==0 GOTO {posA}");
      var negA = this.HelperLabel();
      this.Set(_continuation1, negA);
      this.Jump("PNEG");
      this.Mark(negA);
      this.Mark(posA);
      // If R1 < 0: negate R1 (swap R0/R1 around PNEG).
      this.Line($"IF %PLYX%==0 GOTO {posB}");
      this.Reg(6);
      this.EmitCopySlot32("R6", "R0");
      this.EmitCopySlot32("R0", "R1");
      var negB = this.HelperLabel();
      this.Set(_continuation1, negB);
      this.Jump("PNEG");
      this.Mark(negB);
      this.EmitCopySlot32("R1", "R0");
      this.EmitCopySlot32("R0", "R6");
      this.Mark(posB);

      this.Set(_continuation1, afterDiv);
      this.Jump("PUDIV");
      this.Mark(afterDiv);
      this.Line($"IF \"%PLYEX%\"==\"1\" GOTO {retLbl}");
      // Negate quotient if PLYX != PLYY.
      this.Line($"IF %PLYX%==%PLYY% GOTO {skipNegQ}");
      var nq = this.HelperLabel();
      this.Set(_continuation1, nq);
      this.Jump("PNEG");
      this.Mark(nq);
      this.Mark(skipNegQ);
      // Negate remainder if PLYY == 1.
      this.Line($"IF %PLYY%==0 GOTO {skipNegR}");
      this.Reg(6);
      this.EmitCopySlot32("R6", "R0");
      this.EmitCopySlot32("R0", "R1");
      var nr = this.HelperLabel();
      this.Set(_continuation1, nr);
      this.Jump("PNEG");
      this.Mark(nr);
      this.EmitCopySlot32("R1", "R0");
      this.EmitCopySlot32("R0", "R6");
      this.Mark(skipNegR);
      this.Mark(retLbl);
      this.Jump("%SDR1%");
    }

    private void EmitPextPdep32(bool isExtract) {
      this.RequireShiftLeft();
      this.RequireShiftRight();
      this.RequireOr();
      this.Reg(2); // DST
      this.Reg(3); // BIT
      this.ReserveVar("PLYX", 1);
      this.ReserveVar("PLYY", 1);
      var lp = this.HelperLabel();
      var skip = this.HelperLabel();
      var noSet = this.HelperLabel();
      var dn = this.HelperLabel();
      this.Mark(isExtract ? "PPEX" : "PPDP");
      this.EmitLoadConst32("R2", 0);
      this.EmitLoadConst32("R3", 1);
      this.Mark(lp);
      this.EmitJumpIfZero32("R1", dn);
      // Shift R1 right 1 bit -> PLYX = carry.
      this.EmitShiftOneBit32("R1", ShiftKind.RightLogical);
      this.Set("PLYX", Read(_carry));
      if (isExtract) {
        // Always shift R0 right 1 bit -> PLYY = carry.
        this.EmitShiftOneBit32("R0", ShiftKind.RightLogical);
        this.Set("PLYY", Read(_carry));
        this.Line($"IF %PLYX%==0 GOTO {skip}");
        this.Line($"IF %PLYY%==0 GOTO {noSet}");
        this.EmitOrIntoReg("R2", "R3");
        this.Mark(noSet);
        this.EmitShiftOneBit32("R3", ShiftKind.Left);
        this.Mark(skip);
      } else {
        this.Line($"IF %PLYX%==0 GOTO {skip}");
        this.EmitShiftOneBit32("R0", ShiftKind.RightLogical);
        this.Line($"IF %PLYC%==0 GOTO {skip}");
        this.EmitOrIntoReg("R2", "R3");
        this.Mark(skip);
        this.EmitShiftOneBit32("R3", ShiftKind.Left);
      }

      this.Jump(lp);
      this.Mark(dn);
      this.EmitCopySlot32("R0", "R2");
      this.Jump(Read(_continuation1));
    }

    private void EmitOrIntoReg(string dst, string src) {
      this.Set("ZO", "O");
      for (var d = 0; d < _digitCount; ++d) {
        var r = this.HelperLabel();
        this.Set("ZA", Read(Digit(dst, d)));
        this.Set("ZB", Read(Digit(src, d)));
        this.Set(_continuation, r);
        this.Jump("PBIT");
        this.Mark(r);
        this.Set(Digit(dst, d), Read(_digitResult));
      }
    }

    private void EmitPopCount32() {
      this.RequirePopCountTable();
      this.RequireAdder();
      this.Reg(2);
      this.Mark("PPCN");
      this.EmitLoadConst32("R2", 0);
      for (var d = 0; d < _digitCount; ++d) {
        var r1 = this.HelperLabel();
        this.Set(_continuation, r1);
        this.Jump($"KP{Read(Digit("R0", d))}");
        this.Mark(r1);
        this.Set(_carry, "0");
        this.EmitAddNibble("%R27%", Read(_digitResult), this.HelperLabel());
        this.Set("R27", Read(_digitResult));
        this.EmitAddNibble("%R26%", "0", this.HelperLabel());
        this.Set("R26", Read(_digitResult));
      }

      this.EmitCopySlot32("R0", "R2");
      this.Jump(Read(_continuation1));
    }

    private void EmitClzCtz32(bool leading) {
      this.RequireInc();
      if (leading) this.RequireShiftLeft();
      else this.RequireShiftRight();
      this.Reg(2);
      var lp = this.HelperLabel();
      var dn = this.HelperLabel();
      this.Mark(leading ? "PCLZ" : "PCTZ");
      this.EmitLoadConst32("R2", 0);
      this.Mark(lp);
      this.Line($"IF %R26%%R27%==20 GOTO {dn}");
      this.EmitShiftOneBit32("R0", leading ? ShiftKind.Left : ShiftKind.RightLogical);
      this.Line($"IF %PLYC%==1 GOTO {dn}");
      var i1 = this.HelperLabel();
      this.Set(_continuation, i1);
      this.Jump("IN%R27%");
      this.Mark(i1);
      this.Set("R27", Read(_digitResult));
      var skipHi = this.HelperLabel();
      this.Line($"IF %PLYC%==0 GOTO {skipHi}");
      var i2 = this.HelperLabel();
      this.Set(_continuation, i2);
      this.Jump("IN%R26%");
      this.Mark(i2);
      this.Set("R26", Read(_digitResult));
      this.Mark(skipHi);
      this.Jump(lp);
      this.Mark(dn);
      this.EmitCopySlot32("R0", "R2");
      this.Jump(Read(_continuation1));
    }

    private void EmitMemAlloc() {
      this.RequireMemory();
      this.RequireInc();
      this.RequireDec();
      this.RequireExceptions();
      this.Reg(2); // saved base
      this.Reg(3); // remaining count (R36, R37)
      var capHi = _hex[this._memoryCapacity >> 4];
      var lp = this.HelperLabel();
      var dn = this.HelperLabel();
      var oom = this.HelperLabel();
      this.Mark("PMAL");
      this.EmitCopySlot32("R3", "R0");
      this.EmitLoadConst32("R2", 0);
      this.Set("R26", "%HP0%");
      this.Set("R27", "%HP1%");
      this.EmitLoadConst32("R0", 0);
      this.Mark(lp);
      this.Line($"IF %R36%%R37%==00 GOTO {dn}");
      this.Line($"IF %HP0%=={capHi} GOTO {oom}");
      // Zero word at (HP0, HP1).
      var wz = this.HelperLabel();
      this.Set("ZA", "%HP0%");
      this.Set("ZB", "%HP1%");
      this.Set(_continuation, wz);
      this.Jump("MW");
      this.Mark(wz);
      // Increment (HP0, HP1).
      var ih = this.HelperLabel();
      var skipH = this.HelperLabel();
      this.Set(_continuation, ih);
      this.Jump("IN%HP1%");
      this.Mark(ih);
      this.Set("HP1", Read(_digitResult));
      this.Line($"IF %PLYC%==0 GOTO {skipH}");
      var ih2 = this.HelperLabel();
      this.Set(_continuation, ih2);
      this.Jump("IN%HP0%");
      this.Mark(ih2);
      this.Set("HP0", Read(_digitResult));
      this.Mark(skipH);
      // Decrement (R36, R37).
      var dr1 = this.HelperLabel();
      var skipD = this.HelperLabel();
      this.Set(_continuation, dr1);
      this.Jump("DN%R37%");
      this.Mark(dr1);
      this.Set("R37", Read(_digitResult));
      this.Line($"IF %PLYC%==0 GOTO {skipD}");
      var dr2 = this.HelperLabel();
      this.Set(_continuation, dr2);
      this.Jump("DN%R36%");
      this.Mark(dr2);
      this.Set("R36", Read(_digitResult));
      this.Mark(skipD);
      this.Jump(lp);
      this.Mark(oom);
      this.EmitSetTrapState(IrExceptionClass.InvalidOperationException, "OutOfMemory");
      this.Jump(Read(_continuation1));
      this.Mark(dn);
      this.EmitCopySlot32("R0", "R2");
      this.Jump(Read(_continuation1));
    }

    private void EmitStrPoolWriteHelper() {
      // Allocates a dynamic string slot from (SH0, SH1), writes PLYS and len (R16, R17), returns handle in R0.
      this.RequireStrings();
      this.RequireInc();
      this.RequireExceptions();
      var oom = this.HelperLabel();
      var ok = this.HelperLabel();
      var afterWr = this.HelperLabel();
      var afterInc = this.HelperLabel();
      var skipHi = this.HelperLabel();
      this.Mark("PSTRW");
      this.Line($"IF %SH0%==2 GOTO {oom}");
      this.Jump(ok);
      this.Mark(oom);
      this.EmitSetTrapState(IrExceptionClass.InvalidOperationException, "OutOfMemory");
      this.Jump(Read(_continuation1));
      this.Mark(ok);
      this.EmitLoadConst32("R0", 0);
      this.Set("R06", "%SH0%");
      this.Set("R07", "%SH1%");
      this.Set("ZA", "%SH0%");
      this.Set("ZB", "%SH1%");
      this.Set(_continuation, afterWr);
      this.Jump("GW");
      this.Mark(afterWr);
      this.Set(_continuation, afterInc);
      this.Jump("IN%SH1%");
      this.Mark(afterInc);
      this.Set("SH1", Read(_digitResult));
      this.Line($"IF %PLYC%==0 GOTO {skipHi}");
      var incH = this.HelperLabel();
      this.Set(_continuation, incH);
      this.Jump("IN%SH0%");
      this.Mark(incH);
      this.Set("SH0", Read(_digitResult));
      this.Mark(skipHi);
      this.Jump(Read(_continuation1));
    }

    // === Level-2 Subroutines (return via PLYN2, may call Level-1 via PLYN1) ===

    private void EmitPdec(bool signed) {
      // Formats R0 (32-bit) into PLYS (decimal text) and R1 (length in R16, R17).
      this.RequireHelper("pudiv");
      if (signed) this.RequireHelper("pneg");
      this.RequireInc();
      this.RequireStrings();
      this.Reg(6); // length counter
      this.ReserveVar("PLYSG", 1);
      var notZero = this.HelperLabel();
      var lp = this.HelperLabel();
      var dn = this.HelperLabel();
      this.Mark(signed ? "PDEC" : "PDECU");
      this.EmitJumpIfNonZero32("R0", notZero);
      this.Set("PLYS", "0");
      this.EmitLoadConst32("R1", 1);
      this.Jump(Read(_continuation2));

      this.Mark(notZero);
      this.Set("PLYSG", "0");
      if (signed) {
        this.EmitSetIfHighBit("%R00%", "PLYSG", "1");
        var pos = this.HelperLabel();
        this.Line($"IF %PLYSG%==0 GOTO {pos}");
        var afterNeg = this.HelperLabel();
        this.Set(_continuation1, afterNeg);
        this.Jump("PNEG");
        this.Mark(afterNeg);
        this.Mark(pos);
      }

      this.Set("PLYS", "");
      this.EmitLoadConst32("R6", 0);
      this.Mark(lp);
      this.EmitJumpIfZero32("R0", dn);
      this.EmitLoadConst32("R1", 10);
      var afterDiv = this.HelperLabel();
      this.Set(_continuation1, afterDiv);
      this.Jump("PUDIV");
      this.Mark(afterDiv);
      this.Set("PLYS", "%R17%%PLYS%");
      this.EmitIncByte("R6");
      this.Jump(lp);
      this.Mark(dn);
      if (signed) {
        var noSign = this.HelperLabel();
        this.Line($"IF %PLYSG%==0 GOTO {noSign}");
        this.Set("PLYS", "-%PLYS%");
        this.EmitIncByte("R6");
        this.Mark(noSign);
      }

      this.EmitCopySlot32("R1", "R6");
      this.Jump(Read(_continuation2));
    }

    private void EmitIncByte(string reg) {
      var a1 = this.HelperLabel();
      var sk = this.HelperLabel();
      this.Set(_continuation, a1);
      this.Jump($"IN{Read(Digit(reg, 7))}");
      this.Mark(a1);
      this.Set(Digit(reg, 7), Read(_digitResult));
      this.Line($"IF %PLYC%==0 GOTO {sk}");
      var a2 = this.HelperLabel();
      this.Set(_continuation, a2);
      this.Jump($"IN{Read(Digit(reg, 6))}");
      this.Mark(a2);
      this.Set(Digit(reg, 6), Read(_digitResult));
      this.Mark(sk);
    }

    private void EmitAddSub64(bool isSub) {
      // (R0, R1) = (R0, R1) +/- (R2, R3). Final carry in PLYC.
      this.RequireAdder();
      if (isSub) this.RequireNot();
      this.Reg(2);
      this.Reg(3);
      this.Mark(isSub ? "PS64" : "PA64");
      this.Set(_carry, isSub ? "1" : "0");
      for (var d = _digitCount - 1; d >= 0; --d) {
        var rNib = Read(Digit("R3", d));
        if (isSub) {
          var an = this.HelperLabel();
          this.Set(_continuation, an);
          this.Jump($"N{rNib}");
          this.Mark(an);
          rNib = Read(_digitResult);
        }

        this.EmitAddNibble(Read(Digit("R1", d)), rNib, this.HelperLabel());
        this.Set(Digit("R1", d), Read(_digitResult));
      }

      for (var d = _digitCount - 1; d >= 0; --d) {
        var rNib = Read(Digit("R2", d));
        if (isSub) {
          var an = this.HelperLabel();
          this.Set(_continuation, an);
          this.Jump($"N{rNib}");
          this.Mark(an);
          rNib = Read(_digitResult);
        }

        this.EmitAddNibble(Read(Digit("R0", d)), rNib, this.HelperLabel());
        this.Set(Digit("R0", d), Read(_digitResult));
      }

      this.Jump(Read(_continuation2));
    }

    private void EmitNeg64() {
      // (R0, R1) = -(R0, R1)
      this.RequireAdder();
      this.RequireNot();
      this.Mark("PNEG64");
      this.Set(_carry, "1");
      for (var d = _digitCount - 1; d >= 0; --d) {
        var an = this.HelperLabel();
        this.Set(_continuation, an);
        this.Jump($"N{Read(Digit("R1", d))}");
        this.Mark(an);
        this.EmitAddNibble(Read(_digitResult), "0", this.HelperLabel());
        this.Set(Digit("R1", d), Read(_digitResult));
      }

      for (var d = _digitCount - 1; d >= 0; --d) {
        var an = this.HelperLabel();
        this.Set(_continuation, an);
        this.Jump($"N{Read(Digit("R0", d))}");
        this.Mark(an);
        this.EmitAddNibble(Read(_digitResult), "0", this.HelperLabel());
        this.Set(Digit("R0", d), Read(_digitResult));
      }

      this.Jump(Read(_continuation2));
    }

    private void EmitCmp64(bool signed) {
      // Compare (R0, R1) vs (R2, R3) -> PLYF (L/G/E).
      this.RequireCompare();
      if (signed) {
        this.RequireSignFlip();
        this.ReserveVar("PLYX", 1);
        this.ReserveVar("PLYY", 1);
      }

      this.Reg(2);
      this.Reg(3);
      this.Mark(signed ? "PC64S" : "PC64U");
      for (var part = 0; part < 2; ++part) {
        var lReg = part == 0 ? "R0" : "R1";
        var rReg = part == 0 ? "R2" : "R3";
        for (var d = 0; d < _digitCount; ++d) {
          string lNib, rNib;
          if (signed && part == 0 && d == 0) {
            var s1 = this.HelperLabel();
            this.Set(_continuation, s1);
            this.Jump("KS%R00%");
            this.Mark(s1);
            this.Set("PLYX", Read(_digitResult));
            var s2 = this.HelperLabel();
            this.Set(_continuation, s2);
            this.Jump("KS%R20%");
            this.Mark(s2);
            this.Set("PLYY", Read(_digitResult));
            lNib = "%PLYX%";
            rNib = "%PLYY%";
          } else {
            lNib = Read(Digit(lReg, d));
            rNib = Read(Digit(rReg, d));
          }

          this.EmitCompareNibble(lNib, rNib, this.HelperLabel());
          if (!(part == 1 && d == _digitCount - 1))
            this.Line($"IF NOT %PLYF%==E GOTO {Read(_continuation2)}");
        }
      }

      this.Jump(Read(_continuation2));
    }

    private void EmitMul64() {
      // Wrapping 64-bit multiply: (R0, R1) = (R0, R1) * (R2, R3). Uses R4..R7.
      this.RequireAdder();
      this.RequireShiftLeft();
      this.RequireShiftRight();
      for (var i = 2; i <= 7; ++i)
        this.Reg(i);
      this.ReserveVar("PLYK", 1);
      var lp = this.HelperLabel();
      var skipAdd = this.HelperLabel();
      var dn = this.HelperLabel();
      var notZ = this.HelperLabel();
      this.Mark("PM64");
      // (R4, R5) = A = (R0, R1); (R6, R7) = ACC = (0, 0); (R2, R3) = B.
      this.EmitCopySlot32("R4", "R0");
      this.EmitCopySlot32("R5", "R1");
      this.EmitLoadConst32("R6", 0);
      this.EmitLoadConst32("R7", 0);
      this.Mark(lp);
      this.EmitJumpIfNonZero32("R2", notZ);
      this.EmitJumpIfZero32("R3", dn);
      this.Mark(notZ);
      this.Set("PLYK", "0");
      this.EmitSetIfOdd("%R37%", "PLYK", "1");
      this.Line($"IF %PLYK%==0 GOTO {skipAdd}");
      this.Set(_carry, "0");
      for (var d = _digitCount - 1; d >= 0; --d) {
        this.EmitAddNibble(Read(Digit("R7", d)), Read(Digit("R5", d)), this.HelperLabel());
        this.Set(Digit("R7", d), Read(_digitResult));
      }

      for (var d = _digitCount - 1; d >= 0; --d) {
        this.EmitAddNibble(Read(Digit("R6", d)), Read(Digit("R4", d)), this.HelperLabel());
        this.Set(Digit("R6", d), Read(_digitResult));
      }

      this.Mark(skipAdd);
      // Shift (R4, R5) left 1 bit.
      this.Set(_carry, "0");
      for (var d = _digitCount - 1; d >= 0; --d) {
        var r = this.HelperLabel();
        this.Set(_continuation, r);
        this.Jump($"KL{Read(Digit("R5", d))}{Read(_carry)}");
        this.Mark(r);
        this.Set(Digit("R5", d), Read(_digitResult));
      }

      for (var d = _digitCount - 1; d >= 0; --d) {
        var r = this.HelperLabel();
        this.Set(_continuation, r);
        this.Jump($"KL{Read(Digit("R4", d))}{Read(_carry)}");
        this.Mark(r);
        this.Set(Digit("R4", d), Read(_digitResult));
      }

      // Shift (R2, R3) right 1 bit.
      this.Set(_carry, "0");
      for (var d = 0; d < _digitCount; ++d) {
        var r = this.HelperLabel();
        this.Set(_continuation, r);
        this.Jump($"KR{Read(Digit("R2", d))}{Read(_carry)}");
        this.Mark(r);
        this.Set(Digit("R2", d), Read(_digitResult));
      }

      for (var d = 0; d < _digitCount; ++d) {
        var r = this.HelperLabel();
        this.Set(_continuation, r);
        this.Jump($"KR{Read(Digit("R3", d))}{Read(_carry)}");
        this.Mark(r);
        this.Set(Digit("R3", d), Read(_digitResult));
      }

      this.Jump(lp);
      this.Mark(dn);
      this.EmitCopySlot32("R0", "R6");
      this.EmitCopySlot32("R1", "R7");
      this.Jump(Read(_continuation2));
    }

    private void EmitUDiv64() {
      // Unsigned 64-bit restoring division: (R0, R1) / (R2, R3) -> (R0, R1)=quot, (R2, R3)=rem.
      this.RequireAdder();
      this.RequireNot();
      this.RequireCompare();
      this.RequireShiftLeft();
      this.RequireDec();
      this.RequireExceptions();
      this.ReserveSlotVars("D6A");
      this.ReserveSlotVars("D6B");
      this.ReserveSlotVars("D6C");
      this.ReserveSlotVars("D6D");
      this.Reg(4); // Q_hi
      this.Reg(5); // Q_lo
      this.Reg(6); // REM_hi
      this.Reg(7); // REM_lo
      this.ReserveVar("PLYJ", 1);
      this.ReserveVar("PLYK", 1);
      var nonZero = this.HelperLabel();
      var lp = this.HelperLabel();
      var noSub = this.HelperLabel();
      var dn = this.HelperLabel();
      this.Mark("PD64U");
      this.EmitJumpIfNonZero32("R2", nonZero);
      this.EmitJumpIfNonZero32("R3", nonZero);
      this.EmitSetTrapState(IrExceptionClass.DivideByZeroException, "DivideByZero");
      this.Jump(Read(_continuation2));

      this.Mark(nonZero);
      this.EmitCopySlot32("D6A", "R0");
      this.EmitCopySlot32("D6B", "R1");
      this.EmitCopySlot32("D6C", "R2");
      this.EmitCopySlot32("D6D", "R3");
      this.EmitLoadConst32("R4", 0);
      this.EmitLoadConst32("R5", 0);
      this.EmitLoadConst32("R6", 0);
      this.EmitLoadConst32("R7", 0);
      this.Set("PLYJ", "4");
      this.Set("PLYK", "0");
      this.Mark(lp);
      var cntOk = this.HelperLabel();
      var decHi = this.HelperLabel();
      var setLo = this.HelperLabel();
      var decDone = this.HelperLabel();
      this.Line($"IF NOT %PLYK%==0 GOTO {cntOk}");
      this.Line($"IF %PLYJ%==0 GOTO {dn}");
      this.Set(_continuation, decHi);
      this.Jump("DN%PLYJ%");
      this.Mark(decHi);
      this.Set("PLYJ", Read(_digitResult));
      this.Set("PLYK", "F");
      this.Jump(decDone);
      this.Mark(cntOk);
      this.Set(_continuation, setLo);
      this.Jump("DN%PLYK%");
      this.Mark(setLo);
      this.Set("PLYK", Read(_digitResult));
      this.Mark(decDone);

      // Shift (D6A, D6B) left 1 bit into (R6, R7).
      this.Set(_carry, "0");
      foreach (var reg in new[] { "D6B", "D6A", "R7", "R6" })
        for (var d = _digitCount - 1; d >= 0; --d) {
          var r = this.HelperLabel();
          this.Set(_continuation, r);
          this.Jump($"KL{Read(Digit(reg, d))}{Read(_carry)}");
          this.Mark(r);
          this.Set(Digit(reg, d), Read(_digitResult));
        }

      // Shift Q (R4, R5) left 1 bit.
      this.Set(_carry, "0");
      foreach (var reg in new[] { "R5", "R4" })
        for (var d = _digitCount - 1; d >= 0; --d) {
          var r = this.HelperLabel();
          this.Set(_continuation, r);
          this.Jump($"KL{Read(Digit(reg, d))}{Read(_carry)}");
          this.Mark(r);
          this.Set(Digit(reg, d), Read(_digitResult));
        }

      // Compare (R6, R7) vs (D6C, D6D).
      var cmpDone = this.HelperLabel();
      for (var p = 0; p < 2; ++p) {
        var lReg = p == 0 ? "R6" : "R7";
        var rReg = p == 0 ? "D6C" : "D6D";
        for (var d = 0; d < _digitCount; ++d) {
          this.EmitCompareNibble(Read(Digit(lReg, d)), Read(Digit(rReg, d)), this.HelperLabel());
          if (!(p == 1 && d == _digitCount - 1))
            this.Line($"IF NOT %PLYF%==E GOTO {cmpDone}");
        }
      }

      this.Mark(cmpDone);
      this.Line($"IF %PLYF%==L GOTO {noSub}");
      // (R6, R7) -= (D6C, D6D)
      this.Set(_carry, "1");
      for (var p = 1; p >= 0; --p) {
        var lReg = p == 0 ? "R6" : "R7";
        var rReg = p == 0 ? "D6C" : "D6D";
        for (var d = _digitCount - 1; d >= 0; --d) {
          var an = this.HelperLabel();
          this.Set(_continuation, an);
          this.Jump($"N{Read(Digit(rReg, d))}");
          this.Mark(an);
          this.EmitAddNibble(Read(Digit(lReg, d)), Read(_digitResult), this.HelperLabel());
          this.Set(Digit(lReg, d), Read(_digitResult));
        }
      }

      this.Set(_carry, "0");
      this.EmitAddNibble("%R57%", "1", this.HelperLabel());
      this.Set("R57", Read(_digitResult));
      this.Mark(noSub);
      this.Jump(lp);

      this.Mark(dn);
      this.EmitCopySlot32("R0", "R4");
      this.EmitCopySlot32("R1", "R5");
      this.EmitCopySlot32("R2", "R6");
      this.EmitCopySlot32("R3", "R7");
      this.Jump(Read(_continuation2));
    }

    private void EmitSDiv64() {
      this.RequireHelper("pd64u");
      this.RequireHelper("pneg64");
      this.RequireExceptions();
      this.ReserveVar("PLYX", 1);
      this.ReserveVar("PLYY", 1);
      this.ReserveVar("SD6R", 8);
      this.ReserveSlotVars("S6H");
      this.ReserveSlotVars("S6L");
      var notOv = this.HelperLabel();
      var posA = this.HelperLabel();
      var posB = this.HelperLabel();
      var afterDiv = this.HelperLabel();
      var skipQ = this.HelperLabel();
      var skipR = this.HelperLabel();
      var retLbl = this.HelperLabel();
      this.Mark("PD64S");
      this.Set("SD6R", Read(_continuation2));
      this.Line($"IF NOT {PackSlot("R0")}==80000000 GOTO {notOv}");
      this.Line($"IF NOT {PackSlot("R1")}==00000000 GOTO {notOv}");
      this.Line($"IF NOT {PackSlot("R2")}==FFFFFFFF GOTO {notOv}");
      this.Line($"IF NOT {PackSlot("R3")}==FFFFFFFF GOTO {notOv}");

      this.EmitSetTrapState(IrExceptionClass.OverflowException, "IntegerOverflow");
      this.Jump("%SD6R%");

      this.Mark(notOv);
      this.Set("PLYX", "0");
      this.Set("PLYY", "0");
      this.EmitSetIfHighBit("%R00%", "PLYY", "1");
      this.EmitSetIfHighBit("%R20%", "PLYX", "1");

      this.Line($"IF %PLYY%==0 GOTO {posA}");
      var na = this.HelperLabel();
      this.Set(_continuation2, na);
      this.Jump("PNEG64");
      this.Mark(na);
      this.Mark(posA);
      this.Line($"IF %PLYX%==0 GOTO {posB}");
      this.EmitCopySlot32("S6H", "R0");
      this.EmitCopySlot32("S6L", "R1");
      this.EmitCopySlot32("R0", "R2");
      this.EmitCopySlot32("R1", "R3");
      var nb = this.HelperLabel();
      this.Set(_continuation2, nb);
      this.Jump("PNEG64");
      this.Mark(nb);
      this.EmitCopySlot32("R2", "R0");
      this.EmitCopySlot32("R3", "R1");
      this.EmitCopySlot32("R0", "S6H");
      this.EmitCopySlot32("R1", "S6L");
      this.Mark(posB);

      this.Set(_continuation2, afterDiv);
      this.Jump("PD64U");
      this.Mark(afterDiv);
      this.Line($"IF \"%PLYEX%\"==\"1\" GOTO {retLbl}");
      this.Line($"IF %PLYX%==%PLYY% GOTO {skipQ}");
      var nq = this.HelperLabel();
      this.Set(_continuation2, nq);
      this.Jump("PNEG64");
      this.Mark(nq);
      this.Mark(skipQ);
      this.Line($"IF %PLYY%==0 GOTO {skipR}");
      this.EmitCopySlot32("S6H", "R0");
      this.EmitCopySlot32("S6L", "R1");
      this.EmitCopySlot32("R0", "R2");
      this.EmitCopySlot32("R1", "R3");
      var nr = this.HelperLabel();
      this.Set(_continuation2, nr);
      this.Jump("PNEG64");
      this.Mark(nr);
      this.EmitCopySlot32("R2", "R0");
      this.EmitCopySlot32("R3", "R1");
      this.EmitCopySlot32("R0", "S6H");
      this.EmitCopySlot32("R1", "S6L");
      this.Mark(skipR);
      this.Mark(retLbl);
      this.Jump("%SD6R%");
    }

    private void EmitShift64(ShiftKind kind) {
      // Shift (R0, R1) by low 6 bits of R2 (bits 5..4 in R26 & 3, bits 3..0 in R27).
      this.RequireDec();
      if (kind == ShiftKind.Left) this.RequireShiftLeft();
      else this.RequireShiftRight();
      this.Reg(2);
      this.ReserveVar("PLYJ", 1);
      this.ReserveVar("PLYK", 1);
      var name = kind == ShiftKind.Left ? "PSHL64" : kind == ShiftKind.RightLogical ? "PSHR64" : "PSAR64";
      var lp = this.HelperLabel();
      var dn = this.HelperLabel();
      this.Mark(name);
      // Mask R26 to 0..3 -> PLYJ, R27 -> PLYK.
      this.Set("PLYJ", "0");
      foreach (var c in "159D") this.Line($"IF %R26%=={c} SET PLYJ=1");
      foreach (var c in "26AE") this.Line($"IF %R26%=={c} SET PLYJ=2");
      foreach (var c in "37BF") this.Line($"IF %R26%=={c} SET PLYJ=3");
      this.Set("PLYK", "%R27%");
      this.Mark(lp);
      var cntOk = this.HelperLabel();
      var decHi = this.HelperLabel();
      var setLo = this.HelperLabel();
      var decDone = this.HelperLabel();
      this.Line($"IF NOT %PLYK%==0 GOTO {cntOk}");
      this.Line($"IF %PLYJ%==0 GOTO {dn}");
      this.Set(_continuation, decHi);
      this.Jump("DN%PLYJ%");
      this.Mark(decHi);
      this.Set("PLYJ", Read(_digitResult));
      this.Set("PLYK", "F");
      this.Jump(decDone);
      this.Mark(cntOk);
      this.Set(_continuation, setLo);
      this.Jump("DN%PLYK%");
      this.Mark(setLo);
      this.Set("PLYK", Read(_digitResult));
      this.Mark(decDone);
      if (kind == ShiftKind.Left) {
        this.Set(_carry, "0");
        foreach (var reg in new[] { "R1", "R0" })
          for (var d = _digitCount - 1; d >= 0; --d) {
            var r = this.HelperLabel();
            this.Set(_continuation, r);
            this.Jump($"KL{Read(Digit(reg, d))}{Read(_carry)}");
            this.Mark(r);
            this.Set(Digit(reg, d), Read(_digitResult));
          }
      } else {
        this.Set(_carry, "0");
        if (kind == ShiftKind.RightArithmetic)
          this.EmitSetIfHighBit("%R00%", _carry, "1");

        foreach (var reg in new[] { "R0", "R1" })
          for (var d = 0; d < _digitCount; ++d) {
            var r = this.HelperLabel();
            this.Set(_continuation, r);
            this.Jump($"KR{Read(Digit(reg, d))}{Read(_carry)}");
            this.Mark(r);
            this.Set(Digit(reg, d), Read(_digitResult));
          }
      }

      this.Jump(lp);
      this.Mark(dn);
      this.Jump(Read(_continuation2));
    }

    private void EmitBit64() {
      // PLYX = B (and), O (or), X (xor), N (not) on (R0, R1) and (R2, R3).
      this.RequireAnd();
      this.RequireOr();
      this.RequireXor();
      this.RequireNot();
      this.Reg(2);
      this.Reg(3);
      this.ReserveVar("PLYX", 1);
      var notLbl = this.HelperLabel();
      this.Mark("PBIT64");
      this.Line($"IF %PLYX%==N GOTO {notLbl}");
      this.Set("ZO", "%PLYX%");
      foreach (var (lReg, rReg) in new[] { ("R0", "R2"), ("R1", "R3") })
        for (var d = 0; d < _digitCount; ++d) {
          var r = this.HelperLabel();
          this.Set("ZA", Read(Digit(lReg, d)));
          this.Set("ZB", Read(Digit(rReg, d)));
          this.Set(_continuation, r);
          this.Jump("PBIT");
          this.Mark(r);
          this.Set(Digit(lReg, d), Read(_digitResult));
        }

      this.Jump(Read(_continuation2));
      this.Mark(notLbl);
      foreach (var lReg in new[] { "R0", "R1" })
        for (var d = 0; d < _digitCount; ++d) {
          var r = this.HelperLabel();
          this.Set(_continuation, r);
          this.Jump($"N{Read(Digit(lReg, d))}");
          this.Mark(r);
          this.Set(Digit(lReg, d), Read(_digitResult));
        }

      this.Jump(Read(_continuation2));
    }

    private void EmitPdec64(bool signed) {
      // Formats 64-bit (R0, R1) into PLYS and length in R1 (R16, R17).
      this.RequireHelper("pd64u");
      if (signed) this.RequireHelper("pneg64");
      this.RequireInc();
      this.RequireStrings();
      this.ReserveVar("PLYSG", 1);
      this.ReserveVar("PD6R", 8);
      this.ReserveSlotVars("P6L");
      var notZ = this.HelperLabel();
      var lp = this.HelperLabel();
      var dn = this.HelperLabel();
      this.Mark(signed ? "PDEC6" : "PDEC6U");
      this.Set("PD6R", Read(_continuation2));
      this.EmitJumpIfNonZero32("R0", notZ);
      this.EmitJumpIfNonZero32("R1", notZ);
      this.Set("PLYS", "0");
      this.EmitLoadConst32("R1", 1);
      this.Jump("%PD6R%");

      this.Mark(notZ);
      this.Set("PLYSG", "0");
      if (signed) {
        this.EmitSetIfHighBit("%R00%", "PLYSG", "1");
        var pos = this.HelperLabel();
        this.Line($"IF %PLYSG%==0 GOTO {pos}");
        var an = this.HelperLabel();
        this.Set(_continuation2, an);
        this.Jump("PNEG64");
        this.Mark(an);
        this.Mark(pos);
      }

      this.Set("PLYS", "");
      this.EmitLoadConst32("P6L", 0);
      this.Mark(lp);
      var cont = this.HelperLabel();
      this.EmitJumpIfNonZero32("R0", cont);
      this.EmitJumpIfZero32("R1", dn);
      this.Mark(cont);
      this.EmitLoadConst32("R2", 0);
      this.EmitLoadConst32("R3", 10);
      var ad = this.HelperLabel();
      this.Set(_continuation2, ad);
      this.Jump("PD64U");
      this.Mark(ad);
      this.Set("PLYS", "%R37%%PLYS%");
      this.EmitIncByte("P6L");
      this.Jump(lp);
      this.Mark(dn);
      if (signed) {
        var ns = this.HelperLabel();
        this.Line($"IF %PLYSG%==0 GOTO {ns}");
        this.Set("PLYS", "-%PLYS%");
        this.EmitIncByte("P6L");
        this.Mark(ns);
      }

      this.EmitCopySlot32("R1", "P6L");
      this.Jump("%PD6R%");
    }

    private void EmitStrEq() {
      // R0 = handle A, R1 = handle B -> PLYF = 1 if equal else 0.
      this.RequireStrings();
      this.ReserveVar(_flag, 1);
      var same = this.HelperLabel();
      var diff = this.HelperLabel();
      var notSame = this.HelperLabel();
      this.Mark("PSTQ");
      for (var d = 0; d < _digitCount; ++d)
        this.Line($"IF NOT {Read(Digit("R0", d))}=={Read(Digit("R1", d))} GOTO {notSame}");
      this.Jump(same);
      this.Mark(notSame);
      this.EmitJumpIfZero32("R0", diff);
      this.EmitJumpIfZero32("R1", diff);
      this.EmitStrReadToPlys("R0");
      this.EmitStrReadToPlyq("R1");
      this.Line($"IF \"%PLYS%\"==\"%PLYQ%\" GOTO {same}");
      this.Mark(diff);
      this.Set(_flag, "0");
      this.Jump(Read(_continuation2));
      this.Mark(same);
      this.Set(_flag, "1");
      this.Jump(Read(_continuation2));
    }

    private void EmitStrConcat() {
      // R0 = handle A, R1 = handle B -> R0 = new concatenated string handle.
      this.RequireStrings();
      this.RequireHelper("padd");
      this.RequireHelper("pstrw");
      this.Reg(2);
      var aNull = this.HelperLabel();
      var aDone = this.HelperLabel();
      var bNull = this.HelperLabel();
      var bDone = this.HelperLabel();
      var afterAdd = this.HelperLabel();
      var afterWr = this.HelperLabel();
      this.Mark("PSTC");
      this.EmitCopySlot32("R2", "R1");
      this.EmitJumpIfZero32("R0", aNull);
      this.EmitStrReadToPlys("R0");
      this.Jump(aDone);
      this.Mark(aNull);
      this.Set("PLYS", "");
      this.EmitLoadConst32("R0", 0);
      this.Mark(aDone);

      this.EmitJumpIfZero32("R2", bNull);
      this.EmitStrReadToPlyq("R2");
      this.Jump(bDone);
      this.Mark(bNull);
      this.Set("PLYQ", "");
      this.EmitLoadConst32("R1", 0);
      this.Mark(bDone);

      this.Set("PLYS", "%PLYS%%PLYQ%");
      this.Set(_continuation1, afterAdd);
      this.Jump("PADD");
      this.Mark(afterAdd);
      this.EmitCopySlot32("R1", "R0");
      this.Set(_continuation1, afterWr);
      this.Jump("PSTRW");
      this.Mark(afterWr);
      this.Jump(Read(_continuation2));
    }

    private void EmitIsaHelper() {
      // R06..R07 = subClassId, R16..R17 = targetTypeId -> PLYF = 1 or 0.
      this.ReserveVar(_flag, 1);
      var yes = this.HelperLabel();
      this.Mark("TISA");
      foreach (var ex in IrExceptionClass.All) {
        var subHex = this._classIds[ex].ToString("X2", CultureInfo.InvariantCulture);
        foreach (var anc in ex.Lineage)
          this.Line($"IF %R06%%R07%%R16%%R17%=={subHex}{this._classIds[anc]:X2} GOTO {yes}");
      }

      foreach (var cl in this._module.Types.OfType<IrClassType>()) {
        var subHex = this._classIds[cl].ToString("X2", CultureInfo.InvariantCulture);
        foreach (var anc in cl.Lineage)
          this.Line($"IF %R06%%R07%%R16%%R17%=={subHex}{this._classIds[anc]:X2} GOTO {yes}");
        foreach (var iface in cl.AllInterfaces)
          this.Line($"IF %R06%%R07%%R16%%R17%=={subHex}{this._interfaceIds[iface]:X2} GOTO {yes}");
      }

      this.Set(_flag, "0");
      this.Jump(Read(_continuation2));
      this.Mark(yes);
      this.Set(_flag, "1");
      this.Jump(Read(_continuation2));
    }

    // Collection helpers: List/Map/Set linked nodes in linear memory.
    // List header (3 words): [0]=len, [1]=headPtr, [2]=ver. Node: [0]=nextPtr, [1]=val (1 or 2 words).
    // Map/Set header (4 words): [0]=cnt, [1]=headPtr, [2]=ver, [3]=order(0=Insertion,1=SlotReuse).
    // Map/Set node: [0]=nextPtr, [1]=used(0/1), [2]=key (1 word), [3]=val (for Map, 1 word).

    private void EmitListFind() {
      // R0 = listPtr, R1 = targetVal, PLYX = isStr (0/1) -> R0 = index or FFFFFFFF (-1).
      this.RequireMemory();
      this.RequireHelper("padd");
      this.RequireHelper("pstq");
      this.ReserveVar("PLYX", 1);
      this.ReserveVar("LFR2", 8);
      this.ReserveSlotVars("LFN");
      this.ReserveSlotVars("LFI");
      this.ReserveSlotVars("LFV");
      var lp = this.HelperLabel();
      var notFound = this.HelperLabel();
      var found = this.HelperLabel();
      var next = this.HelperLabel();
      var cmpRaw = this.HelperLabel();
      this.Mark("PLFND");
      this.Set("LFR2", Read(_continuation2));
      this.EmitCopySlot32("LFV", "R1");
      this.EmitLoadConst32("R1", 1);
      var a1 = this.HelperLabel();
      this.Set(_continuation1, a1);
      this.Jump("PADD");
      this.Mark(a1);
      this.EmitMemRead();
      this.EmitCopySlot32("LFN", "R0");
      this.EmitLoadConst32("LFI", 0);
      this.Mark(lp);
      this.EmitJumpIfZero32("LFN", notFound);
      this.EmitCopySlot32("R0", "LFN");
      this.EmitLoadConst32("R1", 1);
      var a2 = this.HelperLabel();
      this.Set(_continuation1, a2);
      this.Jump("PADD");
      this.Mark(a2);
      this.EmitMemRead();
      this.Line($"IF %PLYX%==0 GOTO {cmpRaw}");
      this.EmitCopySlot32("R1", "LFV");
      var eqLbl = this.HelperLabel();
      this.Set(_continuation2, eqLbl);
      this.Jump("PSTQ");
      this.Mark(eqLbl);
      this.Line($"IF %PLYF%==1 GOTO {found}");
      this.Jump(next);
      this.Mark(cmpRaw);
      for (var d = 0; d < _digitCount; ++d)
        this.Line($"IF NOT {Read(Digit("R0", d))}=={Read(Digit("LFV", d))} GOTO {next}");
      this.Jump(found);
      this.Mark(next);
      this.EmitCopySlot32("R0", "LFN");
      this.EmitMemRead();
      this.EmitCopySlot32("LFN", "R0");
      this.EmitCopySlot32("R0", "LFI");
      this.EmitLoadConst32("R1", 1);
      var a3 = this.HelperLabel();
      this.Set(_continuation1, a3);
      this.Jump("PADD");
      this.Mark(a3);
      this.EmitCopySlot32("LFI", "R0");
      this.Jump(lp);
      this.Mark(found);
      this.EmitCopySlot32("R0", "LFI");
      this.Jump("%LFR2%");
      this.Mark(notFound);
      this.EmitLoadConst32("R0", -1);
      this.Jump("%LFR2%");
    }

    private void EmitMapFind() {
      // R0 = mapPtr, R1 = key, PLYX = isStr (0/1) -> R0 = nodePtr or 00000000 (not found).
      this.RequireMemory();
      this.RequireHelper("padd");
      this.RequireHelper("pstq");
      this.ReserveVar("PLYX", 1);
      this.ReserveVar("MFR2", 8);
      this.ReserveSlotVars("MFN");
      this.ReserveSlotVars("MFK");
      var lp = this.HelperLabel();
      var notFound = this.HelperLabel();
      var found = this.HelperLabel();
      var next = this.HelperLabel();
      var cmpRaw = this.HelperLabel();
      this.Mark("PMFND");
      this.Set("MFR2", Read(_continuation2));
      this.EmitCopySlot32("MFK", "R1");
      this.EmitLoadConst32("R1", 1);
      var a1 = this.HelperLabel();
      this.Set(_continuation1, a1);
      this.Jump("PADD");
      this.Mark(a1);
      this.EmitMemRead();
      this.EmitCopySlot32("MFN", "R0");
      this.Mark(lp);
      this.EmitJumpIfZero32("MFN", notFound);
      // Check used flag at node + 1.
      this.EmitCopySlot32("R0", "MFN");
      this.EmitLoadConst32("R1", 1);
      var a2 = this.HelperLabel();
      this.Set(_continuation1, a2);
      this.Jump("PADD");
      this.Mark(a2);
      this.EmitMemRead();
      this.EmitJumpIfZero32("R0", next);
      // Read key at node + 2.
      this.EmitCopySlot32("R0", "MFN");
      this.EmitLoadConst32("R1", 2);
      var a3 = this.HelperLabel();
      this.Set(_continuation1, a3);
      this.Jump("PADD");
      this.Mark(a3);
      this.EmitMemRead();
      this.Line($"IF %PLYX%==0 GOTO {cmpRaw}");
      this.EmitCopySlot32("R1", "MFK");
      var eqLbl = this.HelperLabel();
      this.Set(_continuation2, eqLbl);
      this.Jump("PSTQ");
      this.Mark(eqLbl);
      this.Line($"IF %PLYF%==1 GOTO {found}");
      this.Jump(next);
      this.Mark(cmpRaw);
      for (var d = 0; d < _digitCount; ++d)
        this.Line($"IF NOT {Read(Digit("R0", d))}=={Read(Digit("MFK", d))} GOTO {next}");
      this.Jump(found);
      this.Mark(next);
      this.EmitCopySlot32("R0", "MFN");
      this.EmitMemRead();
      this.EmitCopySlot32("MFN", "R0");
      this.Jump(lp);
      this.Mark(found);
      this.EmitCopySlot32("R0", "MFN");
      this.Jump("%MFR2%");
      this.Mark(notFound);
      this.EmitLoadConst32("R0", 0);
      this.Jump("%MFR2%");
    }

    private void EmitMapAlloc() {
      // R0 = mapPtr, R1 = nodeWordSize (3 for Set, 4 for Map) -> R0 = nodePtr (already linked, used=1).
      this.RequireMemory();
      this.RequireHelper("padd");
      this.RequireHelper("pmal");
      this.ReserveVar("MAR2", 8);
      this.ReserveSlotVars("MAM");
      this.ReserveSlotVars("MAS");
      this.ReserveSlotVars("MAN");
      this.ReserveSlotVars("MAP");
      var noReuse = this.HelperLabel();
      var reuseLp = this.HelperLabel();
      var reuseNext = this.HelperLabel();
      var allocNew = this.HelperLabel();
      var tailLp = this.HelperLabel();
      var linkHead = this.HelperLabel();
      var done = this.HelperLabel();
      this.Mark("PMALC");
      this.Set("MAR2", Read(_continuation2));
      this.EmitCopySlot32("MAM", "R0");
      this.EmitCopySlot32("MAS", "R1");
      // Check order at map + 3 (1 = SlotReuse).
      this.EmitLoadConst32("R1", 3);
      var a0 = this.HelperLabel();
      this.Set(_continuation1, a0);
      this.Jump("PADD");
      this.Mark(a0);
      this.EmitMemRead();
      this.EmitJumpIfZero32("R0", noReuse);
      // Scan for a node with used == 0.
      this.EmitCopySlot32("R0", "MAM");
      this.EmitLoadConst32("R1", 1);
      var a1 = this.HelperLabel();
      this.Set(_continuation1, a1);
      this.Jump("PADD");
      this.Mark(a1);
      this.EmitMemRead();
      this.EmitCopySlot32("MAN", "R0");
      this.Mark(reuseLp);
      this.EmitJumpIfZero32("MAN", noReuse);
      this.EmitCopySlot32("R0", "MAN");
      this.EmitLoadConst32("R1", 1);
      var a2 = this.HelperLabel();
      this.Set(_continuation1, a2);
      this.Jump("PADD");
      this.Mark(a2);
      this.EmitMemRead();
      this.EmitJumpIfNonZero32("R0", reuseNext);
      // Reuse MAN! Set used=1.
      this.EmitCopySlot32("R0", "MAN");
      this.EmitLoadConst32("R1", 1);
      var a3 = this.HelperLabel();
      this.Set(_continuation1, a3);
      this.Jump("PADD");
      this.Mark(a3);
      this.EmitCopySlot32("R1", "R0");
      this.EmitLoadConst32("R0", 1);
      this.EmitMemWrite();
      this.EmitCopySlot32("R0", "MAN");
      this.Jump(done);
      this.Mark(reuseNext);
      this.EmitCopySlot32("R0", "MAN");
      this.EmitMemRead();
      this.EmitCopySlot32("MAN", "R0");
      this.Jump(reuseLp);

      this.Mark(noReuse);
      this.Mark(allocNew);
      this.EmitCopySlot32("R0", "MAS");
      var am = this.HelperLabel();
      this.Set(_continuation1, am);
      this.Jump("PMAL");
      this.Mark(am);
      this.EmitCopySlot32("MAN", "R0");
      // Set used=1 at MAN + 1.
      this.EmitLoadConst32("R1", 1);
      var a4 = this.HelperLabel();
      this.Set(_continuation1, a4);
      this.Jump("PADD");
      this.Mark(a4);
      this.EmitCopySlot32("R1", "R0");
      this.EmitLoadConst32("R0", 1);
      this.EmitMemWrite();
      // Append MAN to tail of MAM's list (at MAM + 1).
      this.EmitCopySlot32("R0", "MAM");
      this.EmitLoadConst32("R1", 1);
      var a5 = this.HelperLabel();
      this.Set(_continuation1, a5);
      this.Jump("PADD");
      this.Mark(a5);
      this.EmitCopySlot32("MAP", "R0");
      this.EmitMemRead();
      this.EmitJumpIfZero32("R0", linkHead);
      this.Mark(tailLp);
      this.EmitCopySlot32("MAP", "R0");
      this.EmitMemRead();
      this.EmitJumpIfNonZero32("R0", tailLp);
      this.Mark(linkHead);
      this.EmitCopySlot32("R1", "MAP");
      this.EmitCopySlot32("R0", "MAN");
      this.EmitMemWrite();
      this.EmitCopySlot32("R0", "MAN");
      this.Mark(done);
      // Increment count (MAM + 0) and ver (MAM + 2), preserving R0 in MAN.
      this.EmitCopySlot32("R0", "MAM");
      this.EmitMemRead();
      this.EmitLoadConst32("R1", 1);
      var a6 = this.HelperLabel();
      this.Set(_continuation1, a6);
      this.Jump("PADD");
      this.Mark(a6);
      this.EmitCopySlot32("R1", "MAM");
      this.EmitMemWrite();
      this.EmitCopySlot32("R0", "MAM");
      this.EmitLoadConst32("R1", 2);
      var a7 = this.HelperLabel();
      this.Set(_continuation1, a7);
      this.Jump("PADD");
      this.Mark(a7);
      this.EmitCopySlot32("MAP", "R0");
      this.EmitMemRead();
      this.EmitLoadConst32("R1", 1);
      var a8 = this.HelperLabel();
      this.Set(_continuation1, a8);
      this.Jump("PADD");
      this.Mark(a8);
      this.EmitCopySlot32("R1", "MAP");
      this.EmitMemWrite();
      this.EmitCopySlot32("R0", "MAN");
      this.Jump("%MAR2%");
    }

    private void EmitMapRemove() {
      // R0 = mapPtr, R1 = key, PLYX = isStr -> R0 = 1 if removed else 0.
      this.RequireHelper("pmfnd");
      this.RequireHelper("psub");
      this.RequireHelper("padd");
      this.ReserveVar("MRR2", 8);
      this.ReserveSlotVars("MRM");
      this.ReserveSlotVars("MRN");
      var notFound = this.HelperLabel();
      this.Mark("PMREM");
      this.Set("MRR2", Read(_continuation2));
      this.EmitCopySlot32("MRM", "R0");
      var fnd = this.HelperLabel();
      this.Set(_continuation2, fnd);
      this.Jump("PMFND");
      this.Mark(fnd);
      this.EmitJumpIfZero32("R0", notFound);
      this.EmitCopySlot32("MRN", "R0");
      // Set used=0 at node + 1.
      this.EmitLoadConst32("R1", 1);
      var a1 = this.HelperLabel();
      this.Set(_continuation1, a1);
      this.Jump("PADD");
      this.Mark(a1);
      this.EmitCopySlot32("R1", "R0");
      this.EmitLoadConst32("R0", 0);
      this.EmitMemWrite();
      // Decrement count at MRM + 0.
      this.EmitCopySlot32("R0", "MRM");
      this.EmitMemRead();
      this.EmitLoadConst32("R1", 1);
      var a2 = this.HelperLabel();
      this.Set(_continuation1, a2);
      this.Jump("PSUB");
      this.Mark(a2);
      this.EmitCopySlot32("R1", "MRM");
      this.EmitMemWrite();
      // Increment ver at MRM + 2.
      this.EmitCopySlot32("R0", "MRM");
      this.EmitLoadConst32("R1", 2);
      var a3 = this.HelperLabel();
      this.Set(_continuation1, a3);
      this.Jump("PADD");
      this.Mark(a3);
      this.EmitCopySlot32("MRN", "R0");
      this.EmitMemRead();
      this.EmitLoadConst32("R1", 1);
      var a4 = this.HelperLabel();
      this.Set(_continuation1, a4);
      this.Jump("PADD");
      this.Mark(a4);
      this.EmitCopySlot32("R1", "MRN");
      this.EmitMemWrite();
      this.EmitLoadConst32("R0", 1);
      this.Jump("%MRR2%");
      this.Mark(notFound);
      this.EmitLoadConst32("R0", 0);
      this.Jump("%MRR2%");
    }

    private void EmitSetTrapState(IrClassType exClass, string trapName) {
      this.RequireExceptions();
      var idHex = this._classIds[exClass].ToString("X2", CultureInfo.InvariantCulture);
      this.Set("PLYEX", "1");
      this.Set("ET0", idHex[0].ToString());
      this.Set("ET1", idHex[1].ToString());
      this.Set("PLYTR", trapName);
      this.EmitLoadConst32("EO", 0);
    }

    // === Dynamic Dispatch, Struct, Record, and Enum Helpers ===

    private void EmitDynamicTrampolines() {
      if (this._delegateTargets.Count > 0) {
        this.Mark("PDDIS");
        // P0 = delegate ptr, P1..Pk = arguments. Read delId from mem[P0].
        this.EmitCopySlot32("R0", this.ArgReg(0));
        this.EmitMemRead();
        foreach (var (id, label, kind, arity) in this._delegateTargets) {
          var next = this.HelperLabel();
          this.Line($"IF NOT %R06%%R07%=={id:X2} GOTO {next}");
          if (kind == 0) {
            // Static function: shift P1..P<arity> left into P0..P<arity-1>, then tail-jump!
            for (var i = 0; i < arity; ++i)
              this.EmitCopySlot32(this.ArgReg(i), this.ArgReg(i + 1));
          } else if (kind == 2) {
            // Bound instance method: load receiver from mem[P0 + 2] into P0, then tail-jump!
            this.EmitCopySlot32("R0", this.ArgReg(0));
            this.EmitLoadConst32("R1", 2);
            this.CallL1("padd");
            this.EmitMemRead();
            this.EmitCopySlot32(this.ArgReg(0), "R0");
          }

          // For kind == 1 (closure): P0 already holds closurePtr and P1.. hold args!
          this.Jump(label);
          this.Mark(next);
        }

        this.Jump(_end);
      }

      if (this._sequenceTargets.Count > 0) {
        this.Mark("PSDIS");
        // P0 = seqDescriptorPtr. Read seqId from mem[P0] and tail-jump!
        this.EmitCopySlot32("R0", this.ArgReg(0));
        this.EmitMemRead();
        foreach (var (id, label) in this._sequenceTargets)
          this.Line($"IF %R06%%R07%=={id:X2} GOTO {label}");
        this.Jump(_end);
      }

      if (this._usedHelpers.Contains("parrsq")) {
        // Array sequence producer: P0 = seqDescriptorPtr (mem[P0+1] = arrPtr).
        this.ReserveVar("ASQR", 8);
        this.ReserveSlotVars("ASQA");
        this.ReserveSlotVars("ASQL");
        this.ReserveSlotVars("ASQI");
        var lp = this.HelperLabel();
        var dn = this.HelperLabel();
        this.Mark("PARRSQ");
        this.Set("ASQR", Read(_retAddr));
        this.EmitCopySlot32("R0", this.ArgReg(0));
        this.EmitLoadConst32("R1", 1);
        this.CallL1("padd");
        this.EmitMemRead();
        this.EmitCopySlot32("ASQA", "R0");
        this.EmitJumpIfZero32("ASQA", dn);
        this.EmitMemRead();
        this.EmitCopySlot32("ASQL", "R0");
        this.EmitLoadConst32("ASQI", 0);
        this.Mark(lp);
        this.EmitCopySlot32("R0", "ASQI");
        this.EmitCopySlot32("R1", "ASQL");
        this.CallL1("pcmpu");
        this.Line($"IF NOT %PLYF%==L GOTO {dn}");
        this.EmitCopySlot32("R0", "ASQI");
        this.EmitLoadConst32("R1", 1);
        this.CallL1("padd");
        this.EmitCopySlot32("R1", "ASQA");
        this.CallL1("padd");
        this.EmitMemRead();
        var afterCb = this.HelperLabel();
        this.Set(_retAddr, afterCb);
        this.Jump("%PLYCB%");
        this.Mark(afterCb);
        this.Line($"IF NOT \"%PLYFC%\"==\"0\" GOTO {dn}");
        this.EmitCopySlot32("R0", "ASQI");
        this.EmitLoadConst32("R1", 1);
        this.CallL1("padd");
        this.EmitCopySlot32("ASQI", "R0");
        this.Jump(lp);
        this.Mark(dn);
        this.Jump("%ASQR%");
      }
      foreach (var root in this._neededVirtualDispatch) {
        var slotId = this._virtualSlotIds[root];
        this.Mark($"VD{slotId:X3}");
        // Read classId from mem[P0] (tail-jump preserving PLYRA and P0..Pk!).
        this.EmitCopySlot32("R0", "P0");
        this.EmitMemRead();
        foreach (var cl in this._module.Types.OfType<IrClassType>()) {
          if (cl.IsAbstract)
            continue;
          var selected = cl.Select(root);
          if (cl.OwnerOf(selected) is not null)
            this.Line($"IF %R06%%R07%=={this._classIds[cl]:X2} GOTO {FnLabel(this._functionIds[selected.Function])}");
        }

        this.Jump(_end);
      }

      foreach (var ifaceMethod in this._neededInterfaceDispatch) {
        var id = this._interfaceMethodIds[ifaceMethod];
        this.Mark($"ID{id:X3}");
        this.EmitCopySlot32("R0", "P0");
        this.EmitMemRead();
        foreach (var cl in this._module.Types.OfType<IrClassType>()) {
          if (cl.IsAbstract || cl.Implementation(ifaceMethod) is not { } impl)
            continue;
          var selected = cl.Select(impl);
          this.Line($"IF %R06%%R07%=={this._classIds[cl]:X2} GOTO {FnLabel(this._functionIds[selected.Function])}");
        }

        this.Jump(_end);
      }
    }

    private void EmitStructAndRecordHelpers() {
      // Closure/transitive closure for nested struct copy/eq.
      var emittedCopies = new HashSet<IrStructType>(ReferenceEqualityComparer.Instance);
      while (this._neededStructCopies.Count > emittedCopies.Count) {
        var pending = this._neededStructCopies.Where(s => !emittedCopies.Contains(s)).ToList();
        foreach (var st in pending) {
          emittedCopies.Add(st);
          this.EmitStructCopyHelper(st);
        }
      }

      var emittedEqs = new HashSet<IrStructType>(ReferenceEqualityComparer.Instance);
      var emittedRecs = new HashSet<IrClassType>(ReferenceEqualityComparer.Instance);
      while (this._neededStructEqs.Count > emittedEqs.Count || this._neededRecordEqs.Count > emittedRecs.Count) {
        foreach (var st in this._neededStructEqs.Where(s => !emittedEqs.Contains(s)).ToList()) {
          emittedEqs.Add(st);
          this.EmitStructEqHelper(st);
        }

        foreach (var cl in this._neededRecordEqs.Where(c => !emittedRecs.Contains(c)).ToList()) {
          emittedRecs.Add(cl);
          this.EmitRecordEqHelper(cl);
        }
      }
    }

    private void EmitStructCopyHelper(IrStructType st) {
      // Input: P0 = src struct ptr. Output: R0 = new dst struct ptr. Returns via PLYRA.
      var sid = this._structIds[st];
      var ret = $"RC{sid:X2}R";
      var src = $"SC{sid:X2}S";
      var dst = $"SC{sid:X2}D";
      this.ReserveVar(ret, 8);
      this.ReserveSlotVars(src);
      this.ReserveSlotVars(dst);
      this.Mark($"RC{sid:X3}");
      this.Set(ret, Read(_retAddr));
      this.EmitCopySlot32(src, this.ArgReg(0));
      this.EmitLoadConst32("R0", this._structSizes[st]);
      this.CallL1("pmal");
      this.EmitCopySlot32(dst, "R0");
      foreach (var field in st.Fields) {
        var off = this._fieldOffsets[field];
        var words = WordSize(field.Type);
        for (var w = 0; w < words; ++w) {
          this.EmitCopySlot32("R0", src);
          this.EmitLoadConst32("R1", off + w);
          this.CallL1("padd");
          this.EmitMemRead();
          if (field.Type.IsStruct) {
            var nested = field.Type.StructType!;
            this._neededStructCopies.Add(nested);
            this.EmitCopySlot32(this.ArgReg(0), "R0");
            var res = this.Label();
            this.Set(_retAddr, res);
            this.Jump($"RC{this._structIds[nested]:X3}");
            this.Mark(res);
          }

          var tmp = this.Reg(2);
          this.EmitCopySlot32(tmp, "R0");
          this.EmitCopySlot32("R0", dst);
          this.EmitLoadConst32("R1", off + w);
          this.CallL1("padd");
          this.EmitCopySlot32("R1", "R0");
          this.EmitCopySlot32("R0", tmp);
          this.EmitMemWrite();
        }
      }

      this.EmitCopySlot32("R0", dst);
      this.Jump(Read(ret));
    }

    private void EmitStructEqHelper(IrStructType st) {
      // Input: P0 = left ptr, P1 = right ptr. Output: R0 = 1/0. Returns via PLYRA.
      var sid = this._structIds[st];
      var ret = $"RE{sid:X2}R";
      var lhs = $"SE{sid:X2}A";
      var rhs = $"SE{sid:X2}B";
      var fv = $"SE{sid:X2}V";
      this.ReserveVar(ret, 8);
      this.ReserveSlotVars(lhs);
      this.ReserveSlotVars(rhs);
      this.ReserveSlotVars(fv);
      var neq = this.HelperLabel();
      this.Mark($"RE{sid:X3}");
      this.Set(ret, Read(_retAddr));
      this.EmitCopySlot32(lhs, this.ArgReg(0));
      this.EmitCopySlot32(rhs, this.ArgReg(1));
      foreach (var field in st.Fields)
        this.EmitCompareMemoryField(lhs, rhs, fv, this._fieldOffsets[field], field.Type, neq);
      this.EmitLoadConst32("R0", 1);
      this.Jump(Read(ret));
      this.Mark(neq);
      this.EmitLoadConst32("R0", 0);
      this.Jump(Read(ret));
    }

    private void EmitRecordEqHelper(IrClassType cl) {
      // Input: P0 = left ref, P1 = right ref. Output: R0 = 1/0. Returns via PLYRA.
      var cid = this._classIds[cl];
      var ret = $"RQ{cid:X2}R";
      var lhs = $"SQ{cid:X2}A";
      var rhs = $"SQ{cid:X2}B";
      var fv = $"SQ{cid:X2}V";
      this.ReserveVar(ret, 8);
      this.ReserveSlotVars(lhs);
      this.ReserveSlotVars(rhs);
      this.ReserveSlotVars(fv);
      var eq = this.HelperLabel();
      var neq = this.HelperLabel();
      var notRefEq = this.HelperLabel();
      this.Mark($"RQ{cid:X3}");
      this.Set(ret, Read(_retAddr));
      this.EmitCopySlot32(lhs, this.ArgReg(0));
      this.EmitCopySlot32(rhs, this.ArgReg(1));
      for (var d = 0; d < _digitCount; ++d)
        this.Line($"IF NOT {Read(Digit(lhs, d))}=={Read(Digit(rhs, d))} GOTO {notRefEq}");
      this.Jump(eq);
      this.Mark(notRefEq);
      this.EmitJumpIfZero32(lhs, neq);
      this.EmitJumpIfZero32(rhs, neq);
      // Compare classId at offset 0.
      this.EmitCompareMemoryField(lhs, rhs, fv, 0, IrType.I32, neq);
      foreach (var field in cl.AllFields)
        this.EmitCompareMemoryField(lhs, rhs, fv, 1 + this._fieldOffsets[field], field.Type, neq);
      this.Mark(eq);
      this.EmitLoadConst32("R0", 1);
      this.Jump(Read(ret));
      this.Mark(neq);
      this.EmitLoadConst32("R0", 0);
      this.Jump(Read(ret));
    }

    private void EmitCompareMemoryField(string lhs, string rhs, string fv, int offset, IrType fieldType, string neqLabel) {
      var words = WordSize(fieldType);
      for (var w = 0; w < words; ++w) {
        this.EmitCopySlot32("R0", lhs);
        this.EmitLoadConst32("R1", offset + w);
        this.CallL1("padd");
        this.EmitMemRead();
        this.EmitCopySlot32(fv, "R0");
        this.EmitCopySlot32("R0", rhs);
        this.EmitLoadConst32("R1", offset + w);
        this.CallL1("padd");
        this.EmitMemRead();
        if (fieldType.IsString) {
          this.EmitCopySlot32("R1", fv);
          this.CallL2("pstq");
          this.Line($"IF NOT %PLYF%==1 GOTO {neqLabel}");
        } else if (fieldType.IsStruct) {
          var nested = fieldType.StructType!;
          this._neededStructEqs.Add(nested);
          this.EmitCopySlot32(this.ArgReg(0), fv);
          this.EmitCopySlot32(this.ArgReg(1), "R0");
          var res = this.Label();
          this.Set(_retAddr, res);
          this.Jump($"RE{this._structIds[nested]:X3}");
          this.Mark(res);
          this.EmitJumpIfZero32("R0", neqLabel);
        } else if (fieldType.ClassType is { IsRecord: true } rec) {
          this._neededRecordEqs.Add(rec);
          this.EmitCopySlot32(this.ArgReg(0), fv);
          this.EmitCopySlot32(this.ArgReg(1), "R0");
          var res = this.Label();
          this.Set(_retAddr, res);
          this.Jump($"RQ{this._classIds[rec]:X3}");
          this.Mark(res);
          this.EmitJumpIfZero32("R0", neqLabel);
        } else {
          for (var d = 0; d < _digitCount; ++d)
            this.Line($"IF NOT {Read(Digit("R0", d))}=={Read(Digit(fv, d))} GOTO {neqLabel}");
        }
      }
    }

    private void EmitEnumHelpers() {
      var idx = 0;
      foreach (var en in this._neededEnumToString) {
        var ret = $"ES{idx:X2}R";
        this.ReserveVar(ret, 8);
        this.Mark($"ES{idx:X3}");
        this.Set(ret, Read(_retAddr));
        foreach (var member in en.Members) {
          var sid = this.InternString(member.Name);
          var skip = this.HelperLabel();
          var bits = unchecked((uint)member.Value).ToString("X8", CultureInfo.InvariantCulture);
          for (var d = 0; d < _digitCount; ++d)
            this.Line($"IF NOT {Read(Digit("P0", d))}=={bits[d]} GOTO {skip}");
          this.EmitLoadConst32("R0", sid);
          this.Jump(Read(ret));
          this.Mark(skip);
        }

        this.EmitCopySlot32("R0", "P0");
        this.CallL2(en.Underlying.IsSigned ? "pdec" : "pdecu");
        this.CallL1("pstrw");
        this.Jump(Read(ret));
        ++idx;
      }

      idx = 0;
      foreach (var en in this._neededEnumIsDefined) {
        var ret = $"ED{idx:X2}R";
        this.ReserveVar(ret, 8);
        this.Mark($"ED{idx:X3}");
        this.Set(ret, Read(_retAddr));
        foreach (var member in en.Members) {
          var skip = this.HelperLabel();
          var bits = unchecked((uint)member.Value).ToString("X8", CultureInfo.InvariantCulture);
          for (var d = 0; d < _digitCount; ++d)
            this.Line($"IF NOT {Read(Digit("P0", d))}=={bits[d]} GOTO {skip}");
          this.EmitLoadConst32("R0", 1);
          this.Jump(Read(ret));
          this.Mark(skip);
        }

        this.EmitLoadConst32("R0", 0);
        this.Jump(Read(ret));
        ++idx;
      }
    }

  }

}
