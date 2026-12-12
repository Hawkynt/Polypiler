using System.Globalization;

namespace Polypiler.Core.Backends.Batch;

public static partial class DosBatchEmitter {

  private sealed partial class Writer {

    // === Limb access: the representation primitives of the limb library (ADR 0303) ===
    //
    // A value of 64 bits is held in R1 (the high 32 bits) and R0 (the low), each eight hexadecimal digits,
    // the most significant first; one of 32 bits has R1 all zeros. A bit position q (0 to 63) lies in the
    // digit q / 4 counted from the least significant one, at bit q % 4 of it. A limb of four bits at a
    // position divisible by four is one digit, read or written by one SET; any other limb is taken bit by
    // bit. Every operation on a digit is a nibble table of the profile. Both subroutines are Level 1:
    // they return through PLYN1 and use only Level-0 tables.

    private const string _limbFlag = "YZ";

    /// <summary>The digit variable of R0/R1 that holds the digit <paramref name="index"/> counted from the least significant one.</summary>
    private static string LimbDigit(int index) => index < _digitCount ? Digit("R0", _digitCount - 1 - index) : Digit("R1", 2 * _digitCount - 1 - index);

    private void RequireLimbAccess() {
      this.RequireAnd();
      this.RequireOr();
      this.RequireNot();
      this.RequireInc();
      for (var r = 0; r <= 4; ++r)
        this.Reg(r);
      foreach (var name in new[] { _limbFlag, "YD", "YB", "YK", "YI", "Y6", "Y7", "YH", "YL", "YM", "YN", "YV" })
        this.ReserveVar(name, 1);
    }

    /// <summary>
    /// Jumps to <paramref name="outside"/> unless the position in R2 is 0 to 63 and the width in R3 is
    /// 1 to 8: a limb outside the value reads 0 and is written nowhere.
    /// </summary>
    private void EmitLimbRequestCheck(string outside) {
      this.Line($"IF NOT {Read("R20")}{Read("R21")}{Read("R22")}{Read("R23")}{Read("R24")}{Read("R25")}==000000 GOTO {outside}");
      this.Line($"IF NOT {Read("R30")}{Read("R31")}{Read("R32")}{Read("R33")}{Read("R34")}{Read("R35")}{Read("R36")}==0000000 GOTO {outside}");
      this.Set(_limbFlag, "0");
      this.Line($"FOR %%H IN (0 9 A B C D E F) DO IF {Read("R37")}==%%H SET {_limbFlag}=1");
      this.Line($"FOR %%H IN (4 5 6 7 8 9 A B C D E F) DO IF {Read("R26")}==%%H SET {_limbFlag}=1");
      this.Line($"IF {Read(_limbFlag)}==1 GOTO {outside}");
    }

    /// <summary>Jumps to <paramref name="general"/> unless the width is 4 and the position divisible by 4, the limb then one digit.</summary>
    private void EmitWholeDigitCheck(string general, string table) {
      this.Line($"IF NOT {Read("R37")}==4 GOTO {general}");
      this.Set(_limbFlag, "0");
      this.Line($"FOR %%H IN (0 4 8 C) DO IF {Read("R27")}==%%H SET {_limbFlag}=1");
      this.Line($"IF {Read(_limbFlag)}==0 GOTO {general}");
      this.Jump($"{table}{Read("R26")}{Read("R27")}");
    }

    /// <summary>
    /// PLMB: R0 becomes the limb of the value in R1:R0 at the position in R2 of the width in R3, the bits
    /// above the value reading 0; a position or width outside reads 0.
    /// </summary>
    private void EmitLimbRead() {
      this.RequireLimbAccess();
      this.Mark("PLMB");
      this.EmitLimbRequestCheck("YLZ");
      this.Set("YH", "0");
      this.EmitWholeDigitCheck("YLG", "YA");
      for (var p = 0; p < 64; p += 4) {
        this.Mark($"YA{p:X2}");
        this.Set("YL", Read(LimbDigit(p / 4)));
        this.Jump("YLR");
      }

      // Bit by bit: bit i of the limb is bit q = position + i of the value, while q is below 64.
      this.Mark("YLG");
      this.Set("YH", "0");
      this.Set("YL", "0");
      this.Set("YI", "0");
      this.Set("Y6", Read("R26"));
      this.Set("Y7", Read("R27"));
      this.Mark("YLL");
      this.Line($"IF {Read("YI")}=={Read("R37")} GOTO YLR");
      this.EmitLimbBitLocate("YLN");
      this.EmitBitwiseNibble("B", Read("YD"), Read("YB"), this.HelperLabel());
      this.Line($"IF {Read(_digitResult)}==0 GOTO YLN");
      this.EmitLimbBitOfLimb();
      this.Line($"IF {Read("YN")}==H GOTO YLUH");
      this.EmitBitwiseNibble("O", Read("YL"), Read("YM"), this.HelperLabel());
      this.Set("YL", Read(_digitResult));
      this.Jump("YLN");
      this.Mark("YLUH");
      this.EmitBitwiseNibble("O", Read("YH"), Read("YM"), this.HelperLabel());
      this.Set("YH", Read(_digitResult));
      this.Mark("YLN");
      this.EmitLimbStep();
      this.Jump("YLL");

      this.Mark("YLR");
      this.Line("FOR %%D IN (0 1 2 3 4 5) DO SET R0%%D=0");
      this.Set("R06", Read("YH"));
      this.Set("R07", Read("YL"));
      this.Jump(Read(_continuation1));
      this.Mark("YLZ");
      this.EmitLoadConst32("R0", 0);
      this.Jump(Read(_continuation1));
    }

    /// <summary>
    /// PWLB: R1:R0 becomes the value with the limb at the position in R2 of the width in R3 replaced by
    /// the lowest bits of R4, bits above the value dropped; a position or width outside writes nothing.
    /// </summary>
    private void EmitLimbWrite() {
      this.RequireLimbAccess();
      this.Mark("PWLB");
      this.EmitLimbRequestCheck("YWZ");
      this.EmitWholeDigitCheck("YWG", "YW");
      for (var p = 0; p < 64; p += 4) {
        this.Mark($"YW{p:X2}");
        this.Set(LimbDigit(p / 4), Read("R47"));
        this.Jump("YWZ");
      }

      // Bit by bit: bit q = position + i of the value becomes bit i of the limb, while q is below 64.
      this.Mark("YWG");
      this.Set("YI", "0");
      this.Set("Y6", Read("R26"));
      this.Set("Y7", Read("R27"));
      this.Mark("YWL");
      this.Line($"IF {Read("YI")}=={Read("R37")} GOTO YWZ");
      this.EmitLimbBitLocate("YWN");
      // Bit i of the limb: YM is its mask in the digit YN names (L the low digit of R4, H the next).
      this.EmitLimbBitOfLimb();
      this.Set("YV", Read("R47"));
      this.Line($"IF {Read("YN")}==H SET YV={Read("R46")}");
      this.EmitBitwiseNibble("B", Read("YV"), Read("YM"), this.HelperLabel());
      this.Line($"IF {Read(_digitResult)}==0 GOTO YWC");
      this.EmitBitwiseNibble("O", Read("YD"), Read("YB"), this.HelperLabel());
      this.Jump("YWS");
      this.Mark("YWC");
      var complement = this.HelperLabel();
      this.Set(_continuation, complement);
      this.Jump($"N{Read("YB")}");
      this.Mark(complement);
      this.EmitBitwiseNibble("B", Read("YD"), Read(_digitResult), this.HelperLabel());
      this.Mark("YWS");
      this.Set("YD", Read(_digitResult));
      this.Set(_continuation, "YWN");
      this.Jump($"YT{Read("Y6")}{Read("YK")}");
      this.Mark("YWN");
      this.EmitLimbStep();
      this.Jump("YWL");
      this.Mark("YWZ");
      this.Jump(Read(_continuation1));
    }

    /// <summary>
    /// Finds the digit of bit q (Y6 Y7): YD becomes the digit, YB the mask of the bit in it, YK and Y6 name
    /// it for YT; a q of 64 or more jumps to <paramref name="beyond"/>.
    /// </summary>
    private void EmitLimbBitLocate(string beyond) {
      this.Set(_limbFlag, "0");
      this.Line($"FOR %%H IN (4 5 6 7 8 9 A B C D E F) DO IF {Read("Y6")}==%%H SET {_limbFlag}=1");
      this.Line($"IF {Read(_limbFlag)}==1 GOTO {beyond}");
      var located = this.HelperLabel();
      this.Set(_continuation, located);
      this.Jump($"YQ{Read("Y7")}");
      this.Mark(located);
      var read = this.HelperLabel();
      this.Set(_continuation, read);
      this.Jump($"YS{Read("Y6")}{Read("YK")}");
      this.Mark(read);
    }

    /// <summary>YM becomes the mask of bit i (YI) of a limb within its digit, YN L or H for the low or the high digit.</summary>
    private void EmitLimbBitOfLimb() {
      var found = this.HelperLabel();
      this.Set(_continuation, found);
      this.Jump($"YM{Read("YI")}");
      this.Mark(found);
    }

    /// <summary>The next bit: i and q one more, q in two digits.</summary>
    private void EmitLimbStep() {
      var next = this.HelperLabel();
      this.Set(_continuation, next);
      this.Jump($"IN{Read("YI")}");
      this.Mark(next);
      this.Set("YI", Read(_digitResult));
      var low = this.HelperLabel();
      this.Set(_continuation, low);
      this.Jump($"IN{Read("Y7")}");
      this.Mark(low);
      this.Set("Y7", Read(_digitResult));
      var done = this.HelperLabel();
      this.Line($"IF {Read(_carry)}==0 GOTO {done}");
      var high = this.HelperLabel();
      this.Set(_continuation, high);
      this.Jump($"IN{Read("Y6")}");
      this.Mark(high);
      this.Set("Y6", Read(_digitResult));
      this.Mark(done);
    }

    /// <summary>
    /// The tables of the limb access: YQ splits the low digit of a bit position into the digit within
    /// its group of four (YK) and the mask of the bit (YB); YS reads and YT writes the digit of a group
    /// and that digit; YM gives the mask of bit i of a limb and whether it lies in its low or high digit.
    /// </summary>
    private void EmitLimbTables() {
      for (var x = 0; x < 16; ++x) {
        this.Mark($"YQ{_hex[x]}");
        this.Set("YK", (x >> 2).ToString(CultureInfo.InvariantCulture));
        this.Set("YB", _hex[1 << (x & 3)].ToString());
        this.Jump(Read(_continuation));
      }

      for (var group = 0; group < 4; ++group)
        for (var within = 0; within < 4; ++within) {
          this.Mark($"YS{group}{within}");
          this.Set("YD", Read(LimbDigit(group * 4 + within)));
          this.Jump(Read(_continuation));
        }

      for (var group = 0; group < 4; ++group)
        for (var within = 0; within < 4; ++within) {
          this.Mark($"YT{group}{within}");
          this.Set(LimbDigit(group * 4 + within), Read("YD"));
          this.Jump(Read(_continuation));
        }

      for (var bit = 0; bit < 8; ++bit) {
        this.Mark($"YM{bit}");
        this.Set("YM", _hex[1 << (bit & 3)].ToString());
        this.Set("YN", bit < 4 ? "L" : "H");
        this.Jump(Read(_continuation));
      }
    }

    /// <summary>Copies a value of 32 or 64 bits into R1:R0, R1 zero for 32 bits.</summary>
    private void EmitLimbValue(SlotRef value) {
      if (value.Is64) {
        this.EmitCopySlot32("R1", value.Hi!);
        this.EmitCopySlot32("R0", value.Lo);
      } else {
        this.EmitLoadConst32("R1", 0);
        this.EmitCopySlot32("R0", value.Lo);
      }
    }

    /// <summary>The limb tables are needed by either subroutine and written once.</summary>
    private bool UsesLimbAccess => this._usedHelpers.Contains("plmb") || this._usedHelpers.Contains("pwlb");

  }

}
