using System;
using System.Collections.Generic;
using System.Globalization;
using System.Numerics;
using Polypiler.Core.IR;

namespace Polypiler.Core.Backends.Batch;

public static partial class BatchEmitter {

  private sealed partial class UnifiedEmitter {

    private sealed partial class FunctionWriter {

      private void EmitBigConst(IrBigConst bigConst, int slot) {
        this._owner._usesBigInt = true;
        var val = bigConst.Value;
        if (val.IsZero) {
          this.EmitSetSlotLiteral(slot, "b0");
          return;
        }

        var sign = val.Sign;
        var mag = BigInteger.Abs(val);
        var limbs = new List<int>();
        while (!mag.IsZero) {
          limbs.Add((int)(mag & 32767));
          mag >>= 15;
        }

        this.Line("set /a \"_HID+=1\"");
        this.Line("set \"_bc_h=b!_HID!\"");
        this.Line($"set \"_BI_!_bc_h!_s={sign.ToString(CultureInfo.InvariantCulture)}\"");
        this.Line($"set \"_BI_!_bc_h!_n={limbs.Count.ToString(CultureInfo.InvariantCulture)}\"");
        for (var i = 0; i < limbs.Count; ++i)
          this.Line($"set \"_BI_!_bc_h!_{i.ToString(CultureInfo.InvariantCulture)}={limbs[i].ToString(CultureInfo.InvariantCulture)}\"");
        this.EmitVarToSlot("_bc_h", slot);
      }

      private void EmitBigIntUnary(IrUnary unary, int slot) {
        this._owner._usesBigInt = true;
        this.EmitExpr(unary.Operand, slot);
        this.EmitSlotToVar(slot, "_bu_a");
        if (unary.Op == IrUnaryOp.Negate) {
          this._owner.RequireHelper("bi_neg");
          this.Line("call :__ply_bi_neg \"!_bu_a!\"");
          this.EmitVarToSlot("_RET", slot);
        } else {
          this._owner.RequireHelper("bi_not");
          this.Line("call :__ply_bi_not \"!_bu_a!\"");
          this.EmitVarToSlot("_RET", slot);
        }
      }

      private void EmitBigIntBinary(IrBinary binary, int slot) {
        this._owner._usesBigInt = true;
        this.EmitExpr(binary.Left, slot);
        this.EmitExpr(binary.Right, slot + 1);
        this.EmitSlotToVar(slot, "_bb_a");
        this.EmitSlotToVar(slot + 1, "_bb_b");
        switch (binary.Op) {
          case IrBinaryOp.Add:
            this._owner.RequireHelper("bi_add");
            this.Line("call :__ply_bi_add \"!_bb_a!\" \"!_bb_b!\" \"0\"");
            this.EmitVarToSlot("_RET", slot);
            break;
          case IrBinaryOp.Subtract:
            this._owner.RequireHelper("bi_add");
            this.Line("call :__ply_bi_add \"!_bb_a!\" \"!_bb_b!\" \"1\"");
            this.EmitVarToSlot("_RET", slot);
            break;
          case IrBinaryOp.Multiply:
            this._owner.RequireHelper("bi_mul");
            this.Line("call :__ply_bi_mul \"!_bb_a!\" \"!_bb_b!\"");
            this.EmitVarToSlot("_RET", slot);
            break;
          case IrBinaryOp.Divide:
          case IrBinaryOp.Remainder:
            this._owner.RequireHelper("bi_divrem");
            this.Line("call :__ply_bi_divrem \"!_bb_a!\" \"!_bb_b!\"");
            this.EmitCheckUnwind();
            this.EmitVarToSlot(binary.Op == IrBinaryOp.Remainder ? "_REM" : "_RET", slot);
            break;
          case IrBinaryOp.And:
          case IrBinaryOp.Or:
          case IrBinaryOp.Xor:
            this._owner.RequireHelper("bi_bit");
            var bmode = binary.Op == IrBinaryOp.And ? "0" : binary.Op == IrBinaryOp.Or ? "1" : "2";
            this.Line($"call :__ply_bi_bit \"!_bb_a!\" \"!_bb_b!\" \"{bmode}\"");
            this.EmitVarToSlot("_RET", slot);
            break;
          case IrBinaryOp.ShiftLeft:
          case IrBinaryOp.ShiftRight:
            this._owner.RequireHelper("bi_shift");
            var isRight = binary.Op == IrBinaryOp.ShiftRight ? "1" : "0";
            this.Line($"call :__ply_bi_shift \"!_bb_a!\" \"!_bb_b!\" \"{isRight}\"");
            this.EmitVarToSlot("_RET", slot);
            break;
          default:
            this._owner.RequireHelper("bi_cmp");
            this.Line("call :__ply_bi_cmp \"!_bb_a!\" \"!_bb_b!\"");
            var cmpOp = binary.Op switch {
              IrBinaryOp.Equal => "EQU",
              IrBinaryOp.NotEqual => "NEQ",
              IrBinaryOp.Less => "LSS",
              IrBinaryOp.LessOrEqual => "LEQ",
              IrBinaryOp.Greater => "GTR",
              _ => "GEQ"
            };
            this.EmitFrame($"if !_RET! {cmpOp} 0 (set \"{this.SlotVar(slot)}=1\") else (set \"{this.SlotVar(slot)}=0\")");
            break;
        }
      }

      private void EmitBigIntConvert(IrConvert convert, int slot) {
        this._owner._usesBigInt = true;
        var src = convert.Operand.Type.Integral;
        var dst = convert.Type.Integral;
        this.EmitExpr(convert.Operand, slot);
        this.EmitSlotToVar(slot, "_bc_v");

        if (dst.IsBigInt) {
          if (src.IsFloat) {
            if (src == IrType.F32) {
              this._owner.RequireHelper("f32_conv");
              this.Line("call :__ply_f32_to_f64 \"!_bc_v!\"");
              this.Line("set \"_bc_v=!_RET!\"");
            }

            this._owner.RequireHelper("f64_to_bi");
            this.Line("call :__ply_f64_to_bi \"!_bc_v!\"");
            this.EmitCheckUnwind();
            this.EmitVarToSlot("_RET", slot);
            return;
          }

          this._owner.RequireHelper("bi_from_i64");
          if (src.IsLong) {
            this.Line($"call :__ply_bi_from_i64 \"!_bc_v!\" \"{(src.IsSigned ? "1" : "0")}\"");
          } else if (!src.IsSigned) {
            this.Line("call :__ply_bi_from_i64 \"0:!_bc_v!\" \"0\"");
          } else {
            this.Line("set /a \"_bc_h=-((_bc_v>>31)&1)\" & call :__ply_bi_from_i64 \"!_bc_h!:!_bc_v!\" \"1\"");
          }

          this.EmitVarToSlot("_RET", slot);
          return;
        }

        // BigInt -> f64 or fixed-width integer
        if (dst == IrType.F64) {
          this._owner.RequireHelper("bi_to_f64");
          this.Line("call :__ply_bi_to_f64 \"!_bc_v!\"");
          this.EmitVarToSlot("_RET", slot);
          return;
        }

        this._owner.RequireHelper("bi_to_int");
        var trap = convert.Contract == IrConversion.Trap ? "1" : "0";
        this.Line($"call :__ply_bi_to_int \"!_bc_v!\" \"{dst.Bits}\" \"{(dst.IsSigned ? "1" : "0")}\" \"{(dst.IsLong ? "1" : "0")}\" \"{trap}\"");
        this.EmitCheckUnwind();
        this.EmitVarToSlot("_RET", slot);
        if (!dst.IsLong)
          this.EmitNarrowMaskSlot(dst, slot);
      }

    }

    private void ExpandBigIntHelperDependencies(Action<string, string[]> dep) {
      dep("bi_not", ["bi_add"]);
      dep("bi_add", ["bi_ucmp", "bi_uadd", "bi_usub", "bi_copy"]);
      dep("bi_cmp", ["bi_ucmp"]);
      dep("bi_divrem", ["bi_ucmp", "bi_copy", "trap"]);
      dep("bi_from_i64", ["neg64"]);
      dep("bi_to_int", ["neg64", "trap"]);
      dep("bi_to_f64", ["int_to_f64"]);
      dep("f64_to_bi", ["ushr64", "bi_from_i64", "bi_shift", "trap"]);
      dep("bi_parse", ["strlen", "strcode", "trap"]);
    }

    private void EmitBigIntHelpers(List<string> lines) {
      if (this._usedHelpers.Contains("bi_copy")) {
        lines.Add(":__ply_bi_copy");
        lines.Add("set \"_bc_a=%~1\" & set \"_bc_ns=%~2\"");
        lines.Add("for %%A in (!_bc_a!) do set /a \"_bc_s=_BI_%%A_s, _bc_n=_BI_%%A_n\"");
        lines.Add("if !_bc_s! EQU 0 (set \"_RET=b0\" & goto :eof)");
        lines.Add("set /a \"_HID+=1\" & set \"_bc_r=b!_HID!\"");
        lines.Add("set \"_BI_!_bc_r!_s=!_bc_ns!\" & set \"_BI_!_bc_r!_n=!_bc_n!\"");
        lines.Add("set /a \"_bc_m=_bc_n-1\"");
        lines.Add("for /l %%I in (0,1,!_bc_m!) do for %%A in (!_bc_a!) do set \"_BI_!_bc_r!_%%I=!_BI_%%A_%%I!\"");
        lines.Add("set \"_RET=!_bc_r!\"");
        lines.Add("goto :eof");
      }

      if (this._usedHelpers.Contains("bi_neg")) {
        lines.Add(":__ply_bi_neg");
        lines.Add("set \"_bn_a=%~1\"");
        lines.Add("for %%A in (!_bn_a!) do set /a \"_bn_s=_BI_%%A_s, _bn_n=_BI_%%A_n\"");
        lines.Add("if !_bn_s! EQU 0 (set \"_RET=b0\" & goto :eof)");
        lines.Add("set /a \"_bn_ns=-_bn_s, _HID+=1\" & set \"_bn_r=b!_HID!\"");
        lines.Add("set \"_BI_!_bn_r!_s=!_bn_ns!\" & set \"_BI_!_bn_r!_n=!_bn_n!\"");
        lines.Add("set /a \"_bn_m=_bn_n-1\"");
        lines.Add("for /l %%I in (0,1,!_bn_m!) do for %%A in (!_bn_a!) do set \"_BI_!_bn_r!_%%I=!_BI_%%A_%%I!\"");
        lines.Add("set \"_RET=!_bn_r!\"");
        lines.Add("goto :eof");
      }

      if (this._usedHelpers.Contains("bi_not")) {
        lines.Add(":__ply_bi_not");
        lines.Add("set \"_bnt_a=%~1\"");
        lines.Add("set /a \"_HID+=1\" & set \"_bnt_o=b!_HID!\"");
        lines.Add("set \"_BI_!_bnt_o!_s=1\" & set \"_BI_!_bnt_o!_n=1\" & set \"_BI_!_bnt_o!_0=1\"");
        lines.Add("call :__ply_bi_add \"!_bnt_a!\" \"!_bnt_o!\" \"0\"");
        lines.Add("for %%R in (!_RET!) do set /a \"_bnt_s=-_BI_%%R_s\" & set \"_BI_%%R_s=!_bnt_s!\"");
        lines.Add("goto :eof");
      }

      if (this._usedHelpers.Contains("bi_ucmp")) {
        lines.Add(":__ply_bi_ucmp");
        lines.Add("set \"_uc_a=%~1\" & set \"_uc_b=%~2\"");
        lines.Add("for %%A in (!_uc_a!) do set /a \"_uc_na=_BI_%%A_n\"");
        lines.Add("for %%B in (!_uc_b!) do set /a \"_uc_nb=_BI_%%B_n\"");
        lines.Add("if !_uc_na! LSS !_uc_nb! (set \"_RET=-1\" & goto :eof)");
        lines.Add("if !_uc_na! GTR !_uc_nb! (set \"_RET=1\" & goto :eof)");
        lines.Add("set /a \"_uc_i=_uc_na-1\"");
        lines.Add(":_bi_uc_lp");
        lines.Add("if !_uc_i! LSS 0 (set \"_RET=0\" & goto :eof)");
        lines.Add("for %%A in (!_uc_a!) do for %%B in (!_uc_b!) do for %%I in (!_uc_i!) do set /a \"_uc_va=_BI_%%A_%%I, _uc_vb=_BI_%%B_%%I\"");
        lines.Add("if !_uc_va! LSS !_uc_vb! (set \"_RET=-1\" & goto :eof)");
        lines.Add("if !_uc_va! GTR !_uc_vb! (set \"_RET=1\" & goto :eof)");
        lines.Add("set /a \"_uc_i-=1\" & goto :_bi_uc_lp");
      }

      if (this._usedHelpers.Contains("bi_cmp")) {
        lines.Add(":__ply_bi_cmp");
        lines.Add("set \"_cm_a=%~1\" & set \"_cm_b=%~2\"");
        lines.Add("for %%A in (!_cm_a!) do set /a \"_cm_sa=_BI_%%A_s\"");
        lines.Add("for %%B in (!_cm_b!) do set /a \"_cm_sb=_BI_%%B_s\"");
        lines.Add("if !_cm_sa! LSS !_cm_sb! (set \"_RET=-1\" & goto :eof)");
        lines.Add("if !_cm_sa! GTR !_cm_sb! (set \"_RET=1\" & goto :eof)");
        lines.Add("if !_cm_sa! EQU 0 (set \"_RET=0\" & goto :eof)");
        lines.Add("call :__ply_bi_ucmp \"!_cm_a!\" \"!_cm_b!\"");
        lines.Add("if !_cm_sa! LSS 0 set /a \"_RET=-_RET\"");
        lines.Add("goto :eof");
      }

      if (this._usedHelpers.Contains("bi_uadd")) {
        lines.Add(":__ply_bi_uadd");
        lines.Add("set \"_ua_a=%~1\" & set \"_ua_b=%~2\" & set \"_ua_sg=%~3\"");
        lines.Add("for %%A in (!_ua_a!) do set /a \"_ua_na=_BI_%%A_n\"");
        lines.Add("for %%B in (!_ua_b!) do set /a \"_ua_nb=_BI_%%B_n\"");
        lines.Add("set /a \"_ua_m=_ua_na\"");
        lines.Add("if !_ua_nb! GTR !_ua_m! set /a \"_ua_m=_ua_nb\"");
        lines.Add("set /a \"_HID+=1, _ua_c=0, _ua_i=0\" & set \"_ua_r=b!_HID!\"");
        lines.Add(":_bi_ua_lp");
        lines.Add("if !_ua_i! GEQ !_ua_m! goto :_bi_ua_dn");
        lines.Add("set /a \"_ua_va=0, _ua_vb=0\"");
        lines.Add("if !_ua_i! LSS !_ua_na! for %%A in (!_ua_a!) do for %%I in (!_ua_i!) do set /a \"_ua_va=_BI_%%A_%%I\"");
        lines.Add("if !_ua_i! LSS !_ua_nb! for %%B in (!_ua_b!) do for %%I in (!_ua_i!) do set /a \"_ua_vb=_BI_%%B_%%I\"");
        lines.Add("set /a \"_ua_sm=_ua_va+_ua_vb+_ua_c, _ua_d=_ua_sm&32767, _ua_c=_ua_sm>>15\"");
        lines.Add("set \"_BI_!_ua_r!_!_ua_i!=!_ua_d!\"");
        lines.Add("set /a \"_ua_i+=1\" & goto :_bi_ua_lp");
        lines.Add(":_bi_ua_dn");
        lines.Add("if !_ua_c! GTR 0 (set \"_BI_!_ua_r!_!_ua_i!=!_ua_c!\" & set /a \"_ua_i+=1\")");
        lines.Add("if !_ua_i! EQU 0 (set \"_RET=b0\" & goto :eof)");
        lines.Add("set \"_BI_!_ua_r!_s=!_ua_sg!\" & set \"_BI_!_ua_r!_n=!_ua_i!\"");
        lines.Add("set \"_RET=!_ua_r!\"");
        lines.Add("goto :eof");
      }

      if (this._usedHelpers.Contains("bi_usub")) {
        lines.Add(":__ply_bi_usub");
        lines.Add("set \"_us_a=%~1\" & set \"_us_b=%~2\" & set \"_us_sg=%~3\"");
        lines.Add("for %%A in (!_us_a!) do set /a \"_us_na=_BI_%%A_n\"");
        lines.Add("for %%B in (!_us_b!) do set /a \"_us_nb=_BI_%%B_n\"");
        lines.Add("set /a \"_HID+=1, _us_bw=0, _us_i=0\" & set \"_us_r=b!_HID!\"");
        lines.Add(":_bi_us_lp");
        lines.Add("if !_us_i! GEQ !_us_na! goto :_bi_us_nm");
        lines.Add("set /a \"_us_vb=0\"");
        lines.Add("for %%A in (!_us_a!) do for %%I in (!_us_i!) do set /a \"_us_va=_BI_%%A_%%I\"");
        lines.Add("if !_us_i! LSS !_us_nb! for %%B in (!_us_b!) do for %%I in (!_us_i!) do set /a \"_us_vb=_BI_%%B_%%I\"");
        lines.Add("set /a \"_us_df=_us_va-_us_vb-_us_bw\"");
        lines.Add("if !_us_df! LSS 0 (set /a \"_us_df+=32768, _us_bw=1\") else (set /a \"_us_bw=0\")");
        lines.Add("set \"_BI_!_us_r!_!_us_i!=!_us_df!\"");
        lines.Add("set /a \"_us_i+=1\" & goto :_bi_us_lp");
        lines.Add(":_bi_us_nm");
        lines.Add("if !_us_i! LEQ 0 (set \"_RET=b0\" & goto :eof)");
        lines.Add("set /a \"_us_t=_us_i-1\"");
        lines.Add("for %%I in (!_us_t!) do set /a \"_us_tv=_BI_!_us_r!_%%I\"");
        lines.Add("if !_us_tv! EQU 0 (set /a \"_us_i-=1\" & goto :_bi_us_nm)");
        lines.Add("set \"_BI_!_us_r!_s=!_us_sg!\" & set \"_BI_!_us_r!_n=!_us_i!\"");
        lines.Add("set \"_RET=!_us_r!\"");
        lines.Add("goto :eof");
      }

      if (this._usedHelpers.Contains("bi_add")) {
        lines.Add(":__ply_bi_add");
        lines.Add("set \"_ba_a=%~1\" & set \"_ba_b=%~2\" & set /a \"_ba_sub=%~3\"");
        lines.Add("for %%A in (!_ba_a!) do set /a \"_ba_sa=_BI_%%A_s\"");
        lines.Add("for %%B in (!_ba_b!) do set /a \"_ba_sb=_BI_%%B_s\"");
        lines.Add("if !_ba_sub! EQU 1 set /a \"_ba_sb=-_ba_sb\"");
        lines.Add("if !_ba_sa! EQU 0 (call :__ply_bi_copy \"!_ba_b!\" \"!_ba_sb!\" & goto :eof)");
        lines.Add("if !_ba_sb! EQU 0 (call :__ply_bi_copy \"!_ba_a!\" \"!_ba_sa!\" & goto :eof)");
        lines.Add("if !_ba_sa! EQU !_ba_sb! (call :__ply_bi_uadd \"!_ba_a!\" \"!_ba_b!\" \"!_ba_sa!\" & goto :eof)");
        lines.Add("call :__ply_bi_ucmp \"!_ba_a!\" \"!_ba_b!\"");
        lines.Add("if !_RET! EQU 0 (set \"_RET=b0\" & goto :eof)");
        lines.Add("if !_RET! GTR 0 (call :__ply_bi_usub \"!_ba_a!\" \"!_ba_b!\" \"!_ba_sa!\" & goto :eof)");
        lines.Add("call :__ply_bi_usub \"!_ba_b!\" \"!_ba_a!\" \"!_ba_sb!\"");
        lines.Add("goto :eof");
      }

      if (this._usedHelpers.Contains("bi_mul")) {
        lines.Add(":__ply_bi_mul");
        lines.Add("set \"_bm_a=%~1\" & set \"_bm_b=%~2\"");
        lines.Add("for %%A in (!_bm_a!) do set /a \"_bm_sa=_BI_%%A_s, _bm_na=_BI_%%A_n\"");
        lines.Add("for %%B in (!_bm_b!) do set /a \"_bm_sb=_BI_%%B_s, _bm_nb=_BI_%%B_n\"");
        lines.Add("if !_bm_sa! EQU 0 (set \"_RET=b0\" & goto :eof)");
        lines.Add("if !_bm_sb! EQU 0 (set \"_RET=b0\" & goto :eof)");
        lines.Add("set /a \"_HID+=1, _bm_sr=_bm_sa*_bm_sb, _bm_nr=_bm_na+_bm_nb, _bm_m=_bm_nr-1\" & set \"_bm_r=b!_HID!\"");
        lines.Add("for /l %%K in (0,1,!_bm_m!) do set \"_BI_!_bm_r!_%%K=0\"");
        lines.Add("set /a \"_bm_ma=_bm_na-1, _bm_mb=_bm_nb-1\"");
        lines.Add("for /l %%I in (0,1,!_bm_ma!) do (");
        lines.Add("  for %%A in (!_bm_a!) do set /a \"_bm_va=_BI_%%A_%%I, _bm_c=0\"");
        lines.Add("  for /l %%J in (0,1,!_bm_mb!) do (");
        lines.Add("    set /a \"_bm_k=%%I+%%J\"");
        lines.Add("    for %%B in (!_bm_b!) do for %%K in (!_bm_k!) do set /a \"_bm_p=_bm_va*_BI_%%B_%%J+_BI_!_bm_r!_%%K+_bm_c, _bm_d=_bm_p&32767, _bm_c=_bm_p>>15\"");
        lines.Add("    for %%K in (!_bm_k!) do set \"_BI_!_bm_r!_%%K=!_bm_d!\"");
        lines.Add("  )");
        lines.Add("  set /a \"_bm_e=%%I+_bm_nb\"");
        lines.Add("  for %%E in (!_bm_e!) do (set /a \"_bm_t=_BI_!_bm_r!_%%E+_bm_c\" & set \"_BI_!_bm_r!_%%E=!_bm_t!\")");
        lines.Add(")");
        lines.Add(":_bi_ml_nm");
        lines.Add("if !_bm_nr! LEQ 0 (set \"_RET=b0\" & goto :eof)");
        lines.Add("set /a \"_bm_t=_bm_nr-1\"");
        lines.Add("for %%I in (!_bm_t!) do set /a \"_bm_tv=_BI_!_bm_r!_%%I\"");
        lines.Add("if !_bm_tv! EQU 0 (set /a \"_bm_nr-=1\" & goto :_bi_ml_nm)");
        lines.Add("set \"_BI_!_bm_r!_s=!_bm_sr!\" & set \"_BI_!_bm_r!_n=!_bm_nr!\"");
        lines.Add("set \"_RET=!_bm_r!\"");
        lines.Add("goto :eof");
      }

      if (this._usedHelpers.Contains("bi_divrem")) {
        lines.Add(":__ply_bi_divrem");
        lines.Add("set \"_bd_a=%~1\" & set \"_bd_b=%~2\"");
        lines.Add("for %%A in (!_bd_a!) do set /a \"_bd_sa=_BI_%%A_s, _bd_na=_BI_%%A_n\"");
        lines.Add("for %%B in (!_bd_b!) do set /a \"_bd_sb=_BI_%%B_s, _bd_nb=_BI_%%B_n\"");
        lines.Add($"if !_bd_sb! EQU 0 (call :__ply_trap {this._classIds[IrExceptionClass.DivideByZeroException]} \"PLY_BATCH_TRAP=DivideByZero\" & goto :eof)");
        lines.Add("if !_bd_sa! EQU 0 (set \"_RET=b0\" & set \"_REM=b0\" & goto :eof)");
        lines.Add("call :__ply_bi_ucmp \"!_bd_a!\" \"!_bd_b!\"");
        lines.Add("if !_RET! LSS 0 (call :__ply_bi_copy \"!_bd_a!\" \"!_bd_sa!\" & set \"_REM=!_RET!\" & set \"_RET=b0\" & goto :eof)");
        lines.Add("set /a \"_HID+=1\" & set \"_bd_q=b!_HID!\"");
        lines.Add("set /a \"_HID+=1\" & set \"_bd_r=b!_HID!\"");
        lines.Add("set /a \"_bd_ma=_bd_na-1\"");
        lines.Add("for /l %%I in (0,1,!_bd_ma!) do set \"_BI_!_bd_q!_%%I=0\"");
        lines.Add("set \"_BI_!_bd_r!_n=0\" & set \"_BI_!_bd_r!_s=0\"");
        lines.Add("set /a \"_bd_li=_bd_na-1\"");
        lines.Add(":_bi_dv_ol");
        lines.Add("if !_bd_li! LSS 0 goto :_bi_dv_fn");
        lines.Add("for %%A in (!_bd_a!) do for %%I in (!_bd_li!) do set /a \"_bd_lv=_BI_%%A_%%I, _bd_bi=14\"");
        lines.Add(":_bi_dv_il");
        lines.Add("if !_bd_bi! LSS 0 (set /a \"_bd_li-=1\" & goto :_bi_dv_ol)");
        lines.Add("set /a \"_bd_bit=(_bd_lv>>_bd_bi)&1, _bd_rn=_BI_!_bd_r!_n\"");
        lines.Add("if !_bd_rn! EQU 0 (");
        lines.Add("  if !_bd_bit! EQU 1 (set \"_BI_!_bd_r!_0=1\" & set \"_BI_!_bd_r!_n=1\" & set \"_BI_!_bd_r!_s=1\")");
        lines.Add(") else (");
        lines.Add("  set /a \"_bd_c=_bd_bit, _bd_rm=_bd_rn-1\"");
        lines.Add("  for /l %%K in (0,1,!_bd_rm!) do (");
        lines.Add("    set /a \"_bd_t=(_BI_!_bd_r!_%%K<<1)|_bd_c, _bd_d=_bd_t&32767, _bd_c=_bd_t>>15\"");
        lines.Add("    set \"_BI_!_bd_r!_%%K=!_bd_d!\"");
        lines.Add("  )");
        lines.Add("  if !_bd_c! GTR 0 (set \"_BI_!_bd_r!_!_bd_rn!=!_bd_c!\" & set /a \"_bd_rn+=1\" & set \"_BI_!_bd_r!_n=!_bd_rn!\")");
        lines.Add(")");
        lines.Add("call :__ply_bi_ucmp \"!_bd_r!\" \"!_bd_b!\"");
        lines.Add("if !_RET! GEQ 0 (");
        lines.Add("  set /a \"_bd_rn=_BI_!_bd_r!_n, _bd_rm=_bd_rn-1, _bd_bw=0\"");
        lines.Add("  for /l %%K in (0,1,!_bd_rm!) do (");
        lines.Add("    set /a \"_bd_vb=0\"");
        lines.Add("    if %%K LSS !_bd_nb! for %%B in (!_bd_b!) do set /a \"_bd_vb=_BI_%%B_%%K\"");
        lines.Add("    set /a \"_bd_df=_BI_!_bd_r!_%%K-_bd_vb-_bd_bw\"");
        lines.Add("    if !_bd_df! LSS 0 (set /a \"_bd_df+=32768, _bd_bw=1\") else (set /a \"_bd_bw=0\")");
        lines.Add("    set \"_BI_!_bd_r!_%%K=!_bd_df!\"");
        lines.Add("  )");
        lines.Add("  call :_bi_dv_trm");
        lines.Add("  for %%I in (!_bd_li!) do (set /a \"_bd_qv=_BI_!_bd_q!_%%I|(1<<_bd_bi)\" & set \"_BI_!_bd_q!_%%I=!_bd_qv!\")");
        lines.Add(")");
        lines.Add("set /a \"_bd_bi-=1\" & goto :_bi_dv_il");
        lines.Add(":_bi_dv_trm");
        lines.Add("set /a \"_bd_tn=_BI_!_bd_r!_n\"");
        lines.Add(":_bi_dv_tl");
        lines.Add("if !_bd_tn! LEQ 0 (set \"_BI_!_bd_r!_n=0\" & set \"_BI_!_bd_r!_s=0\" & goto :eof)");
        lines.Add("set /a \"_bd_tk=_bd_tn-1\"");
        lines.Add("for %%K in (!_bd_tk!) do set /a \"_bd_tv=_BI_!_bd_r!_%%K\"");
        lines.Add("if !_bd_tv! EQU 0 (set /a \"_bd_tn-=1\" & goto :_bi_dv_tl)");
        lines.Add("set \"_BI_!_bd_r!_n=!_bd_tn!\" & set \"_BI_!_bd_r!_s=1\" & goto :eof");
        lines.Add(":_bi_dv_fn");
        lines.Add("set /a \"_bd_qn=_bd_na\"");
        lines.Add(":_bi_dv_qn");
        lines.Add("if !_bd_qn! LEQ 0 (set \"_bd_q=b0\" & goto :_bi_dv_rn)");
        lines.Add("set /a \"_bd_qk=_bd_qn-1\"");
        lines.Add("for %%K in (!_bd_qk!) do set /a \"_bd_qv=_BI_!_bd_q!_%%K\"");
        lines.Add("if !_bd_qv! EQU 0 (set /a \"_bd_qn-=1\" & goto :_bi_dv_qn)");
        lines.Add("set /a \"_bd_qs=_bd_sa*_bd_sb\"");
        lines.Add("set \"_BI_!_bd_q!_s=!_bd_qs!\" & set \"_BI_!_bd_q!_n=!_bd_qn!\"");
        lines.Add(":_bi_dv_rn");
        lines.Add("set /a \"_bd_rn=_BI_!_bd_r!_n\"");
        lines.Add("if !_bd_rn! EQU 0 (set \"_bd_r=b0\") else (set \"_BI_!_bd_r!_s=!_bd_sa!\")");
        lines.Add("set \"_RET=!_bd_q!\" & set \"_REM=!_bd_r!\"");
        lines.Add("goto :eof");
      }

      if (this._usedHelpers.Contains("bi_bit")) {
        lines.Add(":__ply_bi_bit");
        lines.Add("set \"_bt_a=%~1\" & set \"_bt_b=%~2\" & set /a \"_bt_op=%~3\"");
        lines.Add("for %%A in (!_bt_a!) do set /a \"_bt_sa=_BI_%%A_s, _bt_na=_BI_%%A_n\"");
        lines.Add("for %%B in (!_bt_b!) do set /a \"_bt_sb=_BI_%%B_s, _bt_nb=_BI_%%B_n\"");
        lines.Add("set /a \"_bt_m=_bt_na\"");
        lines.Add("if !_bt_nb! GTR !_bt_m! set /a \"_bt_m=_bt_nb\"");
        lines.Add("set /a \"_bt_ea=0, _bt_eb=0\"");
        lines.Add("if !_bt_sa! LSS 0 set /a \"_bt_ea=32767\"");
        lines.Add("if !_bt_sb! LSS 0 set /a \"_bt_eb=32767\"");
        lines.Add("if !_bt_op! EQU 0 set /a \"_bt_er=_bt_ea&_bt_eb\"");
        lines.Add("if !_bt_op! EQU 1 set /a \"_bt_er=_bt_ea|_bt_eb\"");
        lines.Add("if !_bt_op! EQU 2 set /a \"_bt_er=_bt_ea^_bt_eb\"");
        lines.Add("set /a \"_HID+=1, _bt_ba=1, _bt_bb=1, _bt_ca=1, _bt_i=0\" & set \"_bt_r=b!_HID!\"");
        lines.Add(":_bi_bt_lp");
        lines.Add("if !_bt_i! GEQ !_bt_m! goto :_bi_bt_fn");
        lines.Add("set /a \"_bt_va=0, _bt_vb=0\"");
        lines.Add("if !_bt_i! LSS !_bt_na! for %%A in (!_bt_a!) do for %%I in (!_bt_i!) do set /a \"_bt_va=_BI_%%A_%%I\"");
        lines.Add("if !_bt_i! LSS !_bt_nb! for %%B in (!_bt_b!) do for %%I in (!_bt_i!) do set /a \"_bt_vb=_BI_%%B_%%I\"");
        lines.Add("if !_bt_sa! LSS 0 (");
        lines.Add("  set /a \"_bt_ta=_bt_va-_bt_ba\"");
        lines.Add("  if !_bt_ta! LSS 0 (set /a \"_bt_ta+=32768, _bt_ba=1\") else (set /a \"_bt_ba=0\")");
        lines.Add("  set /a \"_bt_va=32767^_bt_ta\"");
        lines.Add(")");
        lines.Add("if !_bt_sb! LSS 0 (");
        lines.Add("  set /a \"_bt_tb=_bt_vb-_bt_bb\"");
        lines.Add("  if !_bt_tb! LSS 0 (set /a \"_bt_tb+=32768, _bt_bb=1\") else (set /a \"_bt_bb=0\")");
        lines.Add("  set /a \"_bt_vb=32767^_bt_tb\"");
        lines.Add(")");
        lines.Add("if !_bt_op! EQU 0 set /a \"_bt_vr=_bt_va&_bt_vb\"");
        lines.Add("if !_bt_op! EQU 1 set /a \"_bt_vr=_bt_va|_bt_vb\"");
        lines.Add("if !_bt_op! EQU 2 set /a \"_bt_vr=_bt_va^_bt_vb\"");
        lines.Add("if !_bt_er! NEQ 0 (");
        lines.Add("  set /a \"_bt_tr=(32767^_bt_vr)+_bt_ca, _bt_vr=_bt_tr&32767, _bt_ca=_bt_tr>>15\"");
        lines.Add(")");
        lines.Add("set \"_BI_!_bt_r!_!_bt_i!=!_bt_vr!\"");
        lines.Add("set /a \"_bt_i+=1\" & goto :_bi_bt_lp");
        lines.Add(":_bi_bt_fn");
        lines.Add("set /a \"_bt_nr=_bt_m\"");
        lines.Add("if !_bt_er! NEQ 0 if !_bt_ca! GTR 0 (set \"_BI_!_bt_r!_!_bt_nr!=!_bt_ca!\" & set /a \"_bt_nr+=1\")");
        lines.Add(":_bi_bt_nm");
        lines.Add("if !_bt_nr! LEQ 0 (set \"_RET=b0\" & goto :eof)");
        lines.Add("set /a \"_bt_tk=_bt_nr-1\"");
        lines.Add("for %%K in (!_bt_tk!) do set /a \"_bt_tv=_BI_!_bt_r!_%%K\"");
        lines.Add("if !_bt_tv! EQU 0 (set /a \"_bt_nr-=1\" & goto :_bi_bt_nm)");
        lines.Add("if !_bt_er! NEQ 0 (set \"_BI_!_bt_r!_s=-1\") else (set \"_BI_!_bt_r!_s=1\")");
        lines.Add("set \"_BI_!_bt_r!_n=!_bt_nr!\" & set \"_RET=!_bt_r!\"");
        lines.Add("goto :eof");
      }

      if (this._usedHelpers.Contains("bi_shift")) {
        lines.Add(":__ply_bi_shift");
        lines.Add("set \"_bs_a=%~1\" & set /a \"_bs_k=%~2, _bs_dir=%~3\"");
        lines.Add("for %%A in (!_bs_a!) do set /a \"_bs_sa=_BI_%%A_s, _bs_na=_BI_%%A_n\"");
        lines.Add("if !_bs_sa! EQU 0 (set \"_RET=b0\" & goto :eof)");
        lines.Add("if !_bs_k! EQU 0 (set \"_RET=!_bs_a!\" & goto :eof)");
        lines.Add("set /a \"_bs_mn=-2147483647-1\"");
        lines.Add("if !_bs_k! EQU !_bs_mn! (");
        lines.Add("  if !_bs_dir! EQU 0 (");
        lines.Add("    if !_bs_sa! GTR 0 (set \"_RET=b0\" & goto :eof)");
        lines.Add("    set /a \"_HID+=1\" & set \"_bs_r=b!_HID!\"");
        lines.Add("    set \"_BI_!_bs_r!_s=-1\" & set \"_BI_!_bs_r!_n=1\" & set \"_BI_!_bs_r!_0=1\" & set \"_RET=!_bs_r!\" & goto :eof");
        lines.Add("  )");
        lines.Add(")");
        lines.Add("if !_bs_k! LSS 0 set /a \"_bs_k=-_bs_k, _bs_dir^=1\"");
        lines.Add("set /a \"_bs_w=_bs_k/15, _bs_b=_bs_k%%15\"");
        lines.Add("if !_bs_dir! EQU 1 goto :_bi_sh_r");
        // Left shift by _bs_w limbs and _bs_b bits.
        lines.Add("set /a \"_HID+=1, _bs_ib=15-_bs_b, _bs_c=0\" & set \"_bs_r=b!_HID!\"");
        lines.Add("set /a \"_bs_wm=_bs_w-1\"");
        lines.Add("if !_bs_wm! GEQ 0 for /l %%I in (0,1,!_bs_wm!) do set \"_BI_!_bs_r!_%%I=0\"");
        lines.Add("set /a \"_bs_ma=_bs_na-1\"");
        lines.Add("for /l %%I in (0,1,!_bs_ma!) do (");
        lines.Add("  set /a \"_bs_dst=%%I+_bs_w\"");
        lines.Add("  for %%A in (!_bs_a!) do set /a \"_bs_v=_BI_%%A_%%I\"");
        lines.Add("  if !_bs_b! EQU 0 (set /a \"_bs_d=_bs_v, _bs_c=0\") else (set /a \"_bs_d=((_bs_v<<_bs_b)|_bs_c)&32767, _bs_c=_bs_v>>_bs_ib\")");
        lines.Add("  for %%D in (!_bs_dst!) do set \"_BI_!_bs_r!_%%D=!_bs_d!\"");
        lines.Add(")");
        lines.Add("set /a \"_bs_nr=_bs_na+_bs_w\"");
        lines.Add("if !_bs_c! GTR 0 (set \"_BI_!_bs_r!_!_bs_nr!=!_bs_c!\" & set /a \"_bs_nr+=1\")");
        lines.Add("set \"_BI_!_bs_r!_s=!_bs_sa!\" & set \"_BI_!_bs_r!_n=!_bs_nr!\" & set \"_RET=!_bs_r!\" & goto :eof");
        // Right shift by _bs_w limbs and _bs_b bits (floor toward -infinity).
        lines.Add(":_bi_sh_r");
        lines.Add("if !_bs_w! GEQ !_bs_na! (");
        lines.Add("  if !_bs_sa! GTR 0 (set \"_RET=b0\" & goto :eof)");
        lines.Add("  set /a \"_HID+=1\" & set \"_bs_r=b!_HID!\"");
        lines.Add("  set \"_BI_!_bs_r!_s=-1\" & set \"_BI_!_bs_r!_n=1\" & set \"_BI_!_bs_r!_0=1\" & set \"_RET=!_bs_r!\" & goto :eof");
        lines.Add(")");
        lines.Add("set /a \"_bs_dr=0, _bs_wm=_bs_w-1\"");
        lines.Add("if !_bs_wm! GEQ 0 for /l %%I in (0,1,!_bs_wm!) do for %%A in (!_bs_a!) do if not \"!_BI_%%A_%%I!\"==\"0\" set \"_bs_dr=1\"");
        lines.Add("if !_bs_b! GTR 0 for %%A in (!_bs_a!) do for %%W in (!_bs_w!) do set /a \"_bs_m=(1<<_bs_b)-1, _bs_lo=_BI_%%A_%%W&_bs_m\" & if !_bs_lo! NEQ 0 set \"_bs_dr=1\"");
        lines.Add("set /a \"_HID+=1, _bs_nr=_bs_na-_bs_w, _bs_nm=_bs_nr-1, _bs_ib=15-_bs_b\" & set \"_bs_r=b!_HID!\"");
        lines.Add("for /l %%I in (0,1,!_bs_nm!) do (");
        lines.Add("  set /a \"_bs_s1=%%I+_bs_w, _bs_s2=_bs_s1+1, _bs_v2=0\"");
        lines.Add("  for %%A in (!_bs_a!) do for %%P in (!_bs_s1!) do set /a \"_bs_v1=_BI_%%A_%%P\"");
        lines.Add("  if !_bs_s2! LSS !_bs_na! for %%A in (!_bs_a!) do for %%Q in (!_bs_s2!) do set /a \"_bs_v2=_BI_%%A_%%Q\"");
        lines.Add("  if !_bs_b! EQU 0 (set /a \"_bs_d=_bs_v1\") else (set /a \"_bs_d=((_bs_v1>>_bs_b)|(_bs_v2<<_bs_ib))&32767\")");
        lines.Add("  set \"_BI_!_bs_r!_%%I=!_bs_d!\"");
        lines.Add(")");
        lines.Add("if !_bs_sa! LSS 0 if !_bs_dr! EQU 1 (");
        lines.Add("  set /a \"_bs_c=1\"");
        lines.Add("  for /l %%I in (0,1,!_bs_nm!) do (");
        lines.Add("    set /a \"_bs_t=_BI_!_bs_r!_%%I+_bs_c, _bs_d=_bs_t&32767, _bs_c=_bs_t>>15\"");
        lines.Add("    set \"_BI_!_bs_r!_%%I=!_bs_d!\"");
        lines.Add("  )");
        lines.Add("  if !_bs_c! GTR 0 (set \"_BI_!_bs_r!_!_bs_nr!=!_bs_c!\" & set /a \"_bs_nr+=1\")");
        lines.Add(")");
        lines.Add(":_bi_sh_nm");
        lines.Add("if !_bs_nr! LEQ 0 (set \"_RET=b0\" & goto :eof)");
        lines.Add("set /a \"_bs_tk=_bs_nr-1\"");
        lines.Add("for %%K in (!_bs_tk!) do set /a \"_bs_tv=_BI_!_bs_r!_%%K\"");
        lines.Add("if !_bs_tv! EQU 0 (set /a \"_bs_nr-=1\" & goto :_bi_sh_nm)");
        lines.Add("set \"_BI_!_bs_r!_s=!_bs_sa!\" & set \"_BI_!_bs_r!_n=!_bs_nr!\" & set \"_RET=!_bs_r!\"");
        lines.Add("goto :eof");
      }

      if (this._usedHelpers.Contains("bi_from_i64")) {
        lines.Add(":__ply_bi_from_i64");
        lines.Add("set \"_bfi_v=%~1\" & set /a \"_bfi_sg=%~2\"");
        lines.Add("if \"!_bfi_v!\"==\"0:0\" (set \"_RET=b0\" & goto :eof)");
        lines.Add("for /f \"tokens=1,2 delims=:\" %%A in (\"!_bfi_v!\") do (set \"_bfi_h=%%A\" & set \"_bfi_l=%%B\")");
        lines.Add("set /a \"_bfi_rs=1, _bfi_neg=(_bfi_h>>31)&1\"");
        lines.Add("if !_bfi_sg! EQU 1 if !_bfi_neg! EQU 1 (");
        lines.Add("  set /a \"_bfi_rs=-1\"");
        lines.Add("  call :__ply_neg64 \"!_bfi_v!\"");
        lines.Add("  for /f \"tokens=1,2 delims=:\" %%A in (\"!_RET!\") do (set \"_bfi_h=%%A\" & set \"_bfi_l=%%B\")");
        lines.Add(")");
        lines.Add("set /a \"_HID+=1\" & set \"_bfi_r=b!_HID!\"");
        lines.Add("set /a \"_bfi_0=_bfi_l&32767, _bfi_1=(_bfi_l>>15)&32767, _bfi_2=((_bfi_l>>30)&3)|((_bfi_h&8191)<<2), _bfi_3=(_bfi_h>>13)&32767, _bfi_4=(_bfi_h>>28)&15\"");
        lines.Add("set \"_BI_!_bfi_r!_0=!_bfi_0!\" & set \"_BI_!_bfi_r!_1=!_bfi_1!\" & set \"_BI_!_bfi_r!_2=!_bfi_2!\" & set \"_BI_!_bfi_r!_3=!_bfi_3!\" & set \"_BI_!_bfi_r!_4=!_bfi_4!\"");
        lines.Add("set /a \"_bfi_n=5\"");
        lines.Add(":_bi_fi_nm");
        lines.Add("if !_bfi_n! LEQ 0 (set \"_RET=b0\" & goto :eof)");
        lines.Add("set /a \"_bfi_k=_bfi_n-1\"");
        lines.Add("for %%K in (!_bfi_k!) do set /a \"_bfi_tv=_BI_!_bfi_r!_%%K\"");
        lines.Add("if !_bfi_tv! EQU 0 (set /a \"_bfi_n-=1\" & goto :_bi_fi_nm)");
        lines.Add("set \"_BI_!_bfi_r!_s=!_bfi_rs!\" & set \"_BI_!_bfi_r!_n=!_bfi_n!\" & set \"_RET=!_bfi_r!\"");
        lines.Add("goto :eof");
      }

      if (this._usedHelpers.Contains("bi_to_int")) {
        lines.Add(":__ply_bi_to_int");
        lines.Add("set \"_bti_a=%~1\" & set /a \"_bti_bits=%~2, _bti_sg=%~3, _bti_lng=%~4, _bti_tr=%~5\"");
        lines.Add("for %%A in (!_bti_a!) do set /a \"_bti_s=_BI_%%A_s, _bti_n=_BI_%%A_n\"");
        lines.Add("set /a \"_bti_0=0, _bti_1=0, _bti_2=0, _bti_3=0, _bti_4=0\"");
        lines.Add("for /l %%I in (0,1,4) do if %%I LSS !_bti_n! for %%A in (!_bti_a!) do set /a \"_bti_%%I=_BI_%%A_%%I\"");
        lines.Add("set /a \"_bti_l=_bti_0|(_bti_1<<15)|((_bti_2&3)<<30), _bti_h=((_bti_2>>2)&8191)|(_bti_3<<13)|((_bti_4&15)<<28)\"");
        lines.Add("if !_bti_tr! EQU 0 goto :_bi_ti_mk");
        lines.Add("set /a \"_bti_ov=0\"");
        lines.Add("if !_bti_n! GTR 5 set /a \"_bti_ov=1\"");
        lines.Add("if !_bti_4! GEQ 16 set /a \"_bti_ov=1\"");
        lines.Add("if !_bti_sg! EQU 0 (");
        lines.Add("  if !_bti_s! LSS 0 set /a \"_bti_ov=1\"");
        lines.Add("  if !_bti_bits! EQU 8 if !_bti_n! GTR 1 set /a \"_bti_ov=1\"");
        lines.Add("  if !_bti_bits! EQU 8 if !_bti_0! GTR 255 set /a \"_bti_ov=1\"");
        lines.Add("  if !_bti_bits! EQU 16 if !_bti_n! GTR 2 set /a \"_bti_ov=1\"");
        lines.Add("  if !_bti_bits! EQU 16 if !_bti_1! GTR 1 set /a \"_bti_ov=1\"");
        lines.Add("  if !_bti_bits! EQU 32 if !_bti_h! NEQ 0 set /a \"_bti_ov=1\"");
        lines.Add(") else (");
        lines.Add("  if !_bti_bits! EQU 8 (");
        lines.Add("    if !_bti_n! GTR 1 set /a \"_bti_ov=1\"");
        lines.Add("    if !_bti_s! GTR 0 if !_bti_0! GTR 127 set /a \"_bti_ov=1\"");
        lines.Add("    if !_bti_s! LSS 0 if !_bti_0! GTR 128 set /a \"_bti_ov=1\"");
        lines.Add("  ) else if !_bti_bits! EQU 16 (");
        lines.Add("    if !_bti_n! GTR 2 set /a \"_bti_ov=1\"");
        lines.Add("    if !_bti_s! GTR 0 if !_bti_1! GTR 0 set /a \"_bti_ov=1\"");
        lines.Add("    if !_bti_s! LSS 0 if !_bti_1! GTR 1 set /a \"_bti_ov=1\"");
        lines.Add("    if !_bti_s! LSS 0 if !_bti_1! EQU 1 if !_bti_0! GTR 0 set /a \"_bti_ov=1\"");
        lines.Add("  ) else if !_bti_bits! EQU 32 (");
        lines.Add("    if !_bti_h! NEQ 0 set /a \"_bti_ov=1\"");
        lines.Add("    set /a \"_bti_ls=(_bti_l>>31)&1\"");
        lines.Add("    if !_bti_s! GTR 0 if !_bti_ls! EQU 1 set /a \"_bti_ov=1\"");
        lines.Add("    if !_bti_s! LSS 0 if !_bti_ls! EQU 1 if not \"!_bti_l!\"==\"-2147483648\" set /a \"_bti_ov=1\"");
        lines.Add("  ) else (");
        lines.Add("    set /a \"_bti_hs=(_bti_h>>31)&1\"");
        lines.Add("    if !_bti_s! GTR 0 if !_bti_hs! EQU 1 set /a \"_bti_ov=1\"");
        lines.Add("    if !_bti_s! LSS 0 if !_bti_hs! EQU 1 (if not \"!_bti_h!\"==\"-2147483648\" (set /a \"_bti_ov=1\") else if !_bti_l! NEQ 0 (set /a \"_bti_ov=1\"))");
        lines.Add("  )");
        lines.Add(")");
        lines.Add($"if !_bti_ov! EQU 1 (call :__ply_trap {this._classIds[IrExceptionClass.OverflowException]} \"PLY_BATCH_TRAP=IntegerOverflow\" & goto :eof)");
        lines.Add(":_bi_ti_mk");
        lines.Add("set \"_bti_64=!_bti_h!:!_bti_l!\"");
        lines.Add("if !_bti_s! LSS 0 (call :__ply_neg64 \"!_bti_64!\" & set \"_bti_64=!_RET!\")");
        lines.Add("if !_bti_lng! EQU 1 (set \"_RET=!_bti_64!\" & goto :eof)");
        lines.Add("for /f \"tokens=2 delims=:\" %%B in (\"!_bti_64!\") do set \"_RET=%%B\"");
        lines.Add("goto :eof");
      }

      if (this._usedHelpers.Contains("bi_to_f64")) {
        lines.Add(":__ply_bi_to_f64");
        lines.Add("set \"_btf_a=%~1\"");
        lines.Add("for %%A in (!_btf_a!) do set /a \"_btf_s=_BI_%%A_s, _btf_n=_BI_%%A_n\"");
        lines.Add("if !_btf_s! EQU 0 (set \"_RET=0:0\" & goto :eof)");
        lines.Add("set /a \"_btf_tk=_btf_n-1\"");
        lines.Add("for %%A in (!_btf_a!) do for %%K in (!_btf_tk!) do set /a \"_btf_tv=_BI_%%A_%%K, _btf_tb=0\"");
        lines.Add("for /l %%B in (14,-1,0) do (if !_btf_tb! EQU 0 (set /a \"_btf_bt=(_btf_tv>>%%B)&1\" & if !_btf_bt! EQU 1 set /a \"_btf_tb=%%B+1\"))");
        lines.Add("set /a \"_btf_bl=(_btf_n-1)*15+_btf_tb\"");
        lines.Add("if !_btf_bl! GTR 1024 (");
        lines.Add("  if !_btf_s! LSS 0 (set \"_RET=-1048576:0\") else (set \"_RET=2146435072:0\")");
        lines.Add("  goto :eof");
        lines.Add(")");
        lines.Add("set /a \"_btf_cut=_btf_bl-55\"");
        lines.Add("if !_btf_cut! LSS 0 set /a \"_btf_cut=0\"");
        lines.Add("set /a \"_btf_w=_btf_cut/15, _btf_b=_btf_cut%%15, _btf_ib=15-_btf_b, _btf_stk=0\"");
        lines.Add("if !_btf_cut! GTR 0 (");
        lines.Add("  set /a \"_btf_wm=_btf_w-1\"");
        lines.Add("  if !_btf_wm! GEQ 0 for /l %%I in (0,1,!_btf_wm!) do for %%A in (!_btf_a!) do if not \"!_BI_%%A_%%I!\"==\"0\" set /a \"_btf_stk=1\"");
        lines.Add("  if !_btf_b! GTR 0 for %%A in (!_btf_a!) do for %%W in (!_btf_w!) do set /a \"_btf_m=(1<<_btf_b)-1, _btf_lo=_BI_%%A_%%W&_btf_m\" & if !_btf_lo! NEQ 0 set /a \"_btf_stk=1\"");
        lines.Add(")");
        lines.Add("for /l %%I in (0,1,3) do (");
        lines.Add("  set /a \"_btf_s1=%%I+_btf_w, _btf_s2=_btf_s1+1, _btf_v1=0, _btf_v2=0\"");
        lines.Add("  if !_btf_s1! LSS !_btf_n! for %%A in (!_btf_a!) do for %%P in (!_btf_s1!) do set /a \"_btf_v1=_BI_%%A_%%P\"");
        lines.Add("  if !_btf_s2! LSS !_btf_n! for %%A in (!_btf_a!) do for %%Q in (!_btf_s2!) do set /a \"_btf_v2=_BI_%%A_%%Q\"");
        lines.Add("  if !_btf_b! EQU 0 (set /a \"_btf_k%%I=_btf_v1\") else (set /a \"_btf_k%%I=((_btf_v1>>_btf_b)|(_btf_v2<<_btf_ib))&32767\")");
        lines.Add(")");
        lines.Add("set /a \"_btf_kl=_btf_k0|(_btf_k1<<15)|((_btf_k2&3)<<30)|_btf_stk, _btf_kh=((_btf_k2>>2)&8191)|(_btf_k3<<13)\"");
        lines.Add("call :__ply_i64_to_f64 \"!_btf_kh!:!_btf_kl!\" \"0\"");
        lines.Add("for /f \"tokens=1,2 delims=:\" %%A in (\"!_RET!\") do (set \"_btf_fh=%%A\" & set \"_btf_fl=%%B\")");
        lines.Add("set /a \"_btf_ex=((_btf_fh>>20)&2047)+_btf_cut\"");
        lines.Add("if !_btf_ex! GEQ 2047 (");
        lines.Add("  if !_btf_s! LSS 0 (set \"_RET=-1048576:0\") else (set \"_RET=2146435072:0\")");
        lines.Add("  goto :eof");
        lines.Add(")");
        lines.Add("set /a \"_btf_fh=(_btf_fh&1048575)|(_btf_ex<<20)\"");
        lines.Add("if !_btf_s! LSS 0 set /a \"_btf_fh|=(-2147483647-1)\"");
        lines.Add("set \"_RET=!_btf_fh!:!_btf_fl!\"");
        lines.Add("goto :eof");
      }

      if (this._usedHelpers.Contains("f64_to_bi")) {
        lines.Add(":__ply_f64_to_bi");
        lines.Add("for /f \"tokens=1,2 delims=:\" %%A in (\"%~1\") do (set \"_ftb_h=%%A\" & set \"_ftb_l=%%B\")");
        lines.Add("set /a \"_ftb_sg=(_ftb_h>>31)&1, _ftb_ex=(_ftb_h>>20)&2047, _ftb_mh=(_ftb_h&1048575)|1048576\"");
        lines.Add($"if !_ftb_ex! EQU 2047 (call :__ply_trap {this._classIds[IrExceptionClass.OverflowException]} \"PLY_BATCH_TRAP=IntegerOverflow\" & goto :eof)");
        lines.Add("if !_ftb_ex! LSS 1023 (set \"_RET=b0\" & goto :eof)");
        lines.Add("set /a \"_ftb_sh=_ftb_ex-1075\"");
        lines.Add("if !_ftb_sh! LSS 0 (");
        lines.Add("  set /a \"_ftb_r=-_ftb_sh\"");
        lines.Add("  call :__ply_ushr64 \"!_ftb_mh!:!_ftb_l!\" \"!_ftb_r!\"");
        lines.Add("  call :__ply_bi_from_i64 \"!_RET!\" \"0\"");
        lines.Add(") else (");
        lines.Add("  call :__ply_bi_from_i64 \"!_ftb_mh!:!_ftb_l!\" \"0\"");
        lines.Add("  if !_ftb_sh! GTR 0 call :__ply_bi_shift \"!_RET!\" \"!_ftb_sh!\" \"0\"");
        lines.Add(")");
        lines.Add("if !_ftb_sg! EQU 1 if not \"!_RET!\"==\"b0\" for %%R in (!_RET!) do set \"_BI_%%R_s=-1\"");
        lines.Add("goto :eof");
      }

      if (this._usedHelpers.Contains("bi_fmt")) {
        lines.Add(":__ply_bi_fmt");
        lines.Add("set \"_bfm_a=%~1\"");
        lines.Add("for %%A in (!_bfm_a!) do set /a \"_bfm_s=_BI_%%A_s, _bfm_n=_BI_%%A_n\"");
        lines.Add("if !_bfm_s! EQU 0 (set \"_RET=0\" & goto :eof)");
        lines.Add("set /a \"_bfm_m=_bfm_n-1\"");
        lines.Add("for /l %%I in (0,1,!_bfm_m!) do for %%A in (!_bfm_a!) do set /a \"_bfm_w_%%I=_BI_%%A_%%I\"");
        lines.Add("set \"_bfm_out=\"");
        lines.Add(":_bi_fm_lp");
        lines.Add("set /a \"_bfm_rm=0, _bfm_i=_bfm_n-1\"");
        lines.Add(":_bi_fm_dv");
        lines.Add("if !_bfm_i! LSS 0 goto :_bi_fm_ck");
        lines.Add("for %%I in (!_bfm_i!) do (set /a \"_bfm_cur=(_bfm_rm<<15)+_bfm_w_%%I, _bfm_q=_bfm_cur/10000, _bfm_rm=_bfm_cur%%10000\" & set \"_bfm_w_%%I=!_bfm_q!\")");
        lines.Add("set /a \"_bfm_i-=1\" & goto :_bi_fm_dv");
        lines.Add(":_bi_fm_ck");
        lines.Add("if !_bfm_n! LEQ 0 goto :_bi_fm_ap");
        lines.Add("set /a \"_bfm_tk=_bfm_n-1\"");
        lines.Add("for %%K in (!_bfm_tk!) do set /a \"_bfm_tv=_bfm_w_%%K\"");
        lines.Add("if !_bfm_tv! EQU 0 (set /a \"_bfm_n-=1\" & goto :_bi_fm_ck)");
        lines.Add(":_bi_fm_ap");
        lines.Add("if !_bfm_n! GTR 0 (");
        lines.Add("  set \"_bfm_p=0000!_bfm_rm!\"");
        lines.Add("  set \"_bfm_out=!_bfm_p:~-4!!_bfm_out!\"");
        lines.Add("  goto :_bi_fm_lp");
        lines.Add(")");
        lines.Add("set \"_bfm_out=!_bfm_rm!!_bfm_out!\"");
        lines.Add("if !_bfm_s! LSS 0 set \"_bfm_out=-!_bfm_out!\"");
        lines.Add("set \"_RET=!_bfm_out!\"");
        lines.Add("goto :eof");
      }

      if (this._usedHelpers.Contains("bi_parse")) {
        lines.Add(":__ply_bi_parse");
        lines.Add("set \"_bpr_in=%~1\" & set /a \"_bpr_isH=%~2\"");
        lines.Add("if !_bpr_isH! EQU 1 (");
        lines.Add($"  if \"!_bpr_in!\"==\"{_nullToken}\" (call :__ply_trap {this._classIds[IrExceptionClass.FormatException]} \"PLY_BATCH_TRAP=InvalidFormat\" & goto :eof)");
        lines.Add("  set \"_bpr_h=!_bpr_in!\"");
        lines.Add(") else (");
        lines.Add("  set /a \"_HID+=1\" & set \"_bpr_h=s!_HID!\" & set \"_S_s!_HID!=!_bpr_in!\"");
        lines.Add(")");
        lines.Add("call :__ply_strlen \"!_bpr_h!\"");
        lines.Add("set /a \"_bpr_len=_RET, _bpr_i=0, _bpr_e=_bpr_len-1\"");
        lines.Add(":_bi_pr_ts");
        lines.Add("if !_bpr_i! GTR !_bpr_e! goto :_bi_pr_bd");
        lines.Add("call :__ply_strcode \"!_bpr_h!\" \"!_bpr_i!\"");
        lines.Add("if !_RET! EQU 32 (set /a \"_bpr_i+=1\" & goto :_bi_pr_ts)");
        lines.Add("if !_RET! GEQ 9 if !_RET! LEQ 13 (set /a \"_bpr_i+=1\" & goto :_bi_pr_ts)");
        lines.Add(":_bi_pr_te");
        lines.Add("if !_bpr_e! LSS !_bpr_i! goto :_bi_pr_bd");
        lines.Add("call :__ply_strcode \"!_bpr_h!\" \"!_bpr_e!\"");
        lines.Add("if !_RET! EQU 32 (set /a \"_bpr_e-=1\" & goto :_bi_pr_te)");
        lines.Add("if !_RET! GEQ 9 if !_RET! LEQ 13 (set /a \"_bpr_e-=1\" & goto :_bi_pr_te)");
        lines.Add("set /a \"_bpr_sg=1\"");
        lines.Add("call :__ply_strcode \"!_bpr_h!\" \"!_bpr_i!\"");
        lines.Add("if !_RET! EQU 45 (set /a \"_bpr_sg=-1, _bpr_i+=1\") else if !_RET! EQU 43 (set /a \"_bpr_i+=1\")");
        lines.Add("if !_bpr_i! GTR !_bpr_e! goto :_bi_pr_bd");
        lines.Add("set /a \"_HID+=1, _bpr_n=0\" & set \"_bpr_r=b!_HID!\"");
        lines.Add(":_bi_pr_lp");
        lines.Add("if !_bpr_i! GTR !_bpr_e! goto :_bi_pr_dn");
        lines.Add("call :__ply_strcode \"!_bpr_h!\" \"!_bpr_i!\"");
        lines.Add("if !_RET! LSS 48 goto :_bi_pr_bd");
        lines.Add("if !_RET! GTR 57 goto :_bi_pr_bd");
        lines.Add("set /a \"_bpr_c=_RET-48, _bpr_m=_bpr_n-1\"");
        lines.Add("if !_bpr_m! GEQ 0 for /l %%K in (0,1,!_bpr_m!) do (");
        lines.Add("  set /a \"_bpr_t=_BI_!_bpr_r!_%%K*10+_bpr_c, _bpr_d=_bpr_t&32767, _bpr_c=_bpr_t>>15\"");
        lines.Add("  set \"_BI_!_bpr_r!_%%K=!_bpr_d!\"");
        lines.Add(")");
        lines.Add("if !_bpr_c! GTR 0 (set \"_BI_!_bpr_r!_!_bpr_n!=!_bpr_c!\" & set /a \"_bpr_n+=1\")");
        lines.Add("set /a \"_bpr_i+=1\" & goto :_bi_pr_lp");
        lines.Add(":_bi_pr_dn");
        lines.Add("if !_bpr_n! EQU 0 (set \"_RET=b0\" & goto :eof)");
        lines.Add("set \"_BI_!_bpr_r!_s=!_bpr_sg!\" & set \"_BI_!_bpr_r!_n=!_bpr_n!\" & set \"_RET=!_bpr_r!\"");
        lines.Add("goto :eof");
        lines.Add(":_bi_pr_bd");
        lines.Add($"call :__ply_trap {this._classIds[IrExceptionClass.FormatException]} \"PLY_BATCH_TRAP=InvalidFormat\"");
        lines.Add("goto :eof");
      }
    }

  }

}
