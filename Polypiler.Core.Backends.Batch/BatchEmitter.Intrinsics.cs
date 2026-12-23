using System;
using System.Collections.Generic;
using System.Globalization;
using Polypiler.Core.IR;

namespace Polypiler.Core.Backends.Batch;

public static partial class BatchEmitter {

  private sealed partial class UnifiedEmitter {

    private sealed partial class FunctionWriter {

      private bool TryEmitExtendedIntrinsic(IrIntrinsic intrinsic, int slot) {
        switch (intrinsic.Op) {
          case IrIntrinsicOp.CarryOut:
            this.EmitCarryOrBorrowOut(true, intrinsic.Arguments[0].Type, slot);
            return true;
          case IrIntrinsicOp.BorrowOut:
            this.EmitCarryOrBorrowOut(false, intrinsic.Arguments[0].Type, slot);
            return true;
          case IrIntrinsicOp.LoadLittle:
          case IrIntrinsicOp.LoadBig:
            this.EmitViewEndianLoad(intrinsic.Op == IrIntrinsicOp.LoadLittle, intrinsic.Type, slot);
            return true;
          case IrIntrinsicOp.StoreLittle:
          case IrIntrinsicOp.StoreBig:
            this.EmitViewEndianStore(intrinsic.Op == IrIntrinsicOp.StoreLittle, intrinsic.Arguments[2].Type, slot);
            return true;
          case IrIntrinsicOp.Reinterpret:
            this.EmitViewReinterpret(intrinsic, slot);
            return true;
          case IrIntrinsicOp.EnumNames:
            this.EmitEnumNames(intrinsic.Arguments[0].Type.EnumType!, slot);
            return true;
          case IrIntrinsicOp.EnumValues:
            this.EmitEnumValues(intrinsic.Arguments[0].Type.EnumType!, slot);
            return true;
          case IrIntrinsicOp.StrFromCodeUnit:
            this._owner.RequireHelper("fromcode");
            this.EmitSlotToVar(slot + 1, "_fc_u");
            this.Line("call :__ply_fromcode \"!_fc_u!\"");
            this.EmitVarToSlot("_RET", slot);
            return true;
          case IrIntrinsicOp.StrFromCodeUnits:
            this._owner.RequireHelper("fromcodes");
            this.EmitSlotToVar(slot + 1, "_fcu_a");
            if (intrinsic.Arguments.Count == 3) {
              this.EmitSlotToVar(slot + 2, "_fcu_s");
              this.EmitSlotToVar(slot + 3, "_fcu_n");
              this.Line("call :__ply_fromcodes \"!_fcu_a!\" \"!_fcu_s!\" \"!_fcu_n!\"");
            } else {
              this.Line("call :__ply_fromcodes \"!_fcu_a!\" \"0\" \"-1\"");
            }
            this.EmitCheckUnwind();
            this.EmitVarToSlot("_RET", slot);
            return true;
          case IrIntrinsicOp.StrToCodeUnits:
            this._owner.RequireHelper("tocodes");
            this.EmitSlotToVar(slot + 1, "_tcu_s");
            this.Line("call :__ply_tocodes \"!_tcu_s!\"");
            this.EmitCheckUnwind();
            this.EmitVarToSlot("_RET", slot);
            return true;
          case IrIntrinsicOp.StrRepeat:
            this._owner.RequireHelper("strrepeat");
            this.EmitStringOrUnitArg(intrinsic.Arguments[0].Type, slot + 1, "_sr_s");
            this.EmitSlotToVar(slot + 2, "_sr_n");
            this.Line("call :__ply_strrepeat \"!_sr_s!\" \"!_sr_n!\"");
            this.EmitCheckUnwind();
            this.EmitVarToSlot("_RET", slot);
            return true;
          case IrIntrinsicOp.StrCompareOrdinal:
            this._owner.RequireHelper("strcmp");
            this.EmitSlotToVar(slot + 1, "_sc_a");
            this.EmitSlotToVar(slot + 2, "_sc_b");
            this.Line("call :__ply_strcmp \"!_sc_a!\" \"!_sc_b!\"");
            this.EmitVarToSlot("_RET", slot);
            return true;
          case IrIntrinsicOp.StrLastIndexOf:
            this._owner.RequireHelper("strridx");
            this.EmitSlotToVar(slot + 1, "_sri_h");
            this.EmitStringOrUnitArg(intrinsic.Arguments[1].Type, slot + 2, "_sri_n");
            if (intrinsic.Arguments.Count == 3)
              this.EmitSlotToVar(slot + 3, "_sri_f");
            else
              this.Line("set \"_sri_f=-1\"");
            this.Line("call :__ply_strridx \"!_sri_h!\" \"!_sri_n!\" \"!_sri_f!\"");
            this.EmitCheckUnwind();
            this.EmitVarToSlot("_RET", slot);
            return true;
          case IrIntrinsicOp.StrEndsWith:
            this._owner.RequireHelper("strendswith");
            this.EmitSlotToVar(slot + 1, "_sew_h");
            this.EmitStringOrUnitArg(intrinsic.Arguments[1].Type, slot + 2, "_sew_n");
            this.Line("call :__ply_strendswith \"!_sew_h!\" \"!_sew_n!\"");
            this.EmitVarToSlot("_RET", slot);
            return true;
          case IrIntrinsicOp.StrReplaceAll:
            this._owner.RequireHelper("strreplace");
            this.EmitSlotToVar(slot + 1, "_srp_h");
            this.EmitStringOrUnitArg(intrinsic.Arguments[1].Type, slot + 2, "_srp_old");
            this.EmitStringOrUnitArg(intrinsic.Arguments[2].Type, slot + 3, "_srp_new");
            this.Line("call :__ply_strreplace \"!_srp_h!\" \"!_srp_old!\" \"!_srp_new!\" \"1\"");
            this.EmitCheckUnwind();
            this.EmitVarToSlot("_RET", slot);
            return true;
          case IrIntrinsicOp.StrReplaceFirst:
            this._owner.RequireHelper("strreplace");
            this.EmitSlotToVar(slot + 1, "_srp_h");
            this.EmitSlotToVar(slot + 2, "_srp_old");
            this.EmitSlotToVar(slot + 3, "_srp_new");
            this.Line("call :__ply_strreplace \"!_srp_h!\" \"!_srp_old!\" \"!_srp_new!\" \"0\"");
            this.EmitCheckUnwind();
            this.EmitVarToSlot("_RET", slot);
            return true;
          case IrIntrinsicOp.StrSplit:
            this._owner.RequireHelper("strsplit");
            this.EmitSlotToVar(slot + 1, "_ssp_h");
            this.EmitStringOrUnitArg(intrinsic.Arguments[1].Type, slot + 2, "_ssp_sep");
            this.EmitSlotToVar(slot + 3, "_ssp_lim");
            this.Line("call :__ply_strsplit \"!_ssp_h!\" \"!_ssp_sep!\" \"!_ssp_lim!\"");
            this.EmitVarToSlot("_RET", slot);
            return true;
          case IrIntrinsicOp.StrJoin:
            this._owner.RequireHelper("strjoin");
            this.EmitSlotToVar(slot + 1, "_sj_sep");
            this.EmitSlotToVar(slot + 2, "_sj_arr");
            this.Line("call :__ply_strjoin \"!_sj_sep!\" \"!_sj_arr!\"");
            this.EmitCheckUnwind();
            this.EmitVarToSlot("_RET", slot);
            return true;
          case IrIntrinsicOp.StrTrim:
          case IrIntrinsicOp.StrTrimStart:
          case IrIntrinsicOp.StrTrimEnd:
            this._owner.RequireHelper("strtrim");
            var trimMode = intrinsic.Op == IrIntrinsicOp.StrTrim ? "0"
              : intrinsic.Op == IrIntrinsicOp.StrTrimStart ? "1" : "2";
            this.EmitSlotToVar(slot + 1, "_st_h");
            this.Line($"call :__ply_strtrim \"!_st_h!\" \"{trimMode}\"");
            this.EmitVarToSlot("_RET", slot);
            return true;
          case IrIntrinsicOp.StrPadStart:
          case IrIntrinsicOp.StrPadEnd:
            this._owner.RequireHelper("strpad");
            var atStart = intrinsic.Op == IrIntrinsicOp.StrPadStart ? "1" : "0";
            this.EmitSlotToVar(slot + 1, "_sp_h");
            this.EmitSlotToVar(slot + 2, "_sp_len");
            this.EmitSlotToVar(slot + 3, "_sp_fill");
            this.Line($"call :__ply_strpad \"!_sp_h!\" \"!_sp_len!\" \"!_sp_fill!\" \"{atStart}\"");
            this.EmitVarToSlot("_RET", slot);
            return true;
          case IrIntrinsicOp.StrCodePointAt:
            this._owner.RequireHelper("strcode");
            this.EmitSlotToVar(slot + 1, "_sc_h");
            this.EmitSlotToVar(slot + 2, "_sc_i");
            this.Line("call :__ply_strcode \"!_sc_h!\" \"!_sc_i!\"");
            this.EmitCheckUnwind();
            this.EmitVarToSlot("_RET", slot);
            return true;
          case IrIntrinsicOp.StrNextCodePoint:
            this._owner.RequireHelper("strlen");
            this.EmitSlotToVar(slot + 1, "_nc_h");
            this.EmitSlotToVar(slot + 2, "_nc_i");
            this.Line("call :__ply_strlen \"!_nc_h!\"");
            this.EmitBoundsTrap("_nc_i", "_RET");
            this.EmitSetSlotLiteral(slot, "1");
            return true;
          case IrIntrinsicOp.FormatRadix:
            this.EmitFormatRadix(intrinsic, slot);
            return true;
          case IrIntrinsicOp.ParseDotNet when intrinsic.Type.IsInteger:
            this.EmitParseDotNetInt(intrinsic.Type, slot);
            return true;
          default:
            return false;
        }
      }

      private void EmitStringOrUnitArg(IrType argType, int argSlot, string dstVar) {
        if (argType.Representation == IrType.U16) {
          this._owner.RequireHelper("fromcode");
          this.EmitSlotToVar(argSlot, "_uc_v");
          this.Line("call :__ply_fromcode \"!_uc_v!\"");
          this.Line($"set \"{dstVar}=!_RET!\"");
        } else {
          this.EmitSlotToVar(argSlot, dstVar);
        }
      }

      private void EmitCarryOrBorrowOut(bool isCarry, IrType type, int slot) {
        var bits = type.Integral.Bits;
        if (bits < 32) {
          var a = this.SlotVar(slot + 1);
          var b = this.SlotVar(slot + 2);
          var c = this.SlotVar(slot + 3);
          var dst = this.SlotVar(slot);
          if (isCarry)
            this.EmitFrame($"set /a \"_co=({a}+{b}+{c})>>{bits}\" & if !_co! NEQ 0 (set \"{dst}=1\") else (set \"{dst}=0\")");
          else
            this.EmitFrame($"set /a \"{dst}=(({a}-{b}-{c})>>31)&1\"");
          return;
        }

        // 32-bit unsigned CarryOut / BorrowOut using 64-bit add64/sub64 on zero-extended operands.
        this._owner.RequireHelper(isCarry ? "add64" : "sub64");
        var opHelper = isCarry ? "add64" : "sub64";
        this.EmitSlotToVar(slot + 1, "_cb_a");
        this.EmitSlotToVar(slot + 2, "_cb_b");
        this.EmitSlotToVar(slot + 3, "_cb_c");
        this.Line($"call :__ply_{opHelper} \"0:!_cb_a!\" \"0:!_cb_b!\"");
        this.Line($"if \"!_cb_c!\"==\"1\" call :__ply_{opHelper} \"!_RET!\" \"0:1\"");
        this.Line("for /f \"tokens=1 delims=:\" %%A in (\"!_RET!\") do set \"_cb_h=%%A\"");
        this.EmitFrame($"if \"!_cb_h!\"==\"0\" (set \"{this.SlotVar(slot)}=0\") else (set \"{this.SlotVar(slot)}=1\")");
      }

      private void EmitViewEndianLoad(bool isLittle, IrType resultType, int slot) {
        var width = resultType.Size;
        this._owner.RequireHelper("view_endian");
        this.EmitSlotToVar(slot + 1, "_el_v");
        this.EmitSlotToVar(slot + 2, "_el_i");
        var le = isLittle ? "1" : "0";
        this.Line($"call :__ply_vload \"!_el_v!\" \"!_el_i!\" \"{width}\" \"{le}\"");
        this.EmitCheckUnwind();
        this.EmitVarToSlot("_RET", slot);
        if (width < 4)
          this.EmitNarrowMaskSlot(resultType.Integral, slot);
      }

      private void EmitViewEndianStore(bool isLittle, IrType valueType, int slot) {
        var width = valueType.Size;
        this._owner.RequireHelper("view_endian");
        this.EmitSlotToVar(slot + 1, "_es_v");
        this.EmitSlotToVar(slot + 2, "_es_i");
        this.EmitSlotToVar(slot + 3, "_es_val");
        var le = isLittle ? "1" : "0";
        this.Line($"call :__ply_vstore \"!_es_v!\" \"!_es_i!\" \"!_es_val!\" \"{width}\" \"{le}\"");
        this.EmitCheckUnwind();
      }

      private void EmitViewReinterpret(IrIntrinsic intrinsic, int slot) {
        var srcElem = intrinsic.Arguments[0].Type.Element!;
        var dstElem = intrinsic.Type.Element!;
        var srcEsz = srcElem.Size;
        var dstEsz = dstElem.Size;
        this.EmitSlotToVar(slot + 1, "_ri_v");
        if (srcEsz == dstEsz) {
          this.Line("for %%V in (!_ri_v!) do (set \"_ri_a=!_V_%%V_arr!\" & set \"_ri_o=!_V_%%V_off!\" & set \"_ri_l=!_V_%%V_len!\")");
          this.Line("set /a \"_HID+=1\"");
          this.Line($"set \"_V_!_HID!_arr=!_ri_a!\" & set \"_V_!_HID!_off=!_ri_o!\" & set \"_V_!_HID!_len=!_ri_l!\" & set \"_V_!_HID!_esz={dstEsz}\"");
          this.EmitFrame($"set \"{this.SlotVar(slot)}=!_HID!\"");
          return;
        }

        // Cross-width reinterpret: unpack source elements into little-endian bytes, then pack into destination elements.
        this._owner.RequireHelper("view_reint");
        this.Line($"call :__ply_vreint \"!_ri_v!\" \"{srcEsz}\" \"{dstEsz}\" \"{(dstElem.Integral.IsSigned ? "1" : "0")}\"");
        this.EmitVarToSlot("_RET", slot);
      }

      private void EmitEnumNames(IrEnumType en, int slot) {
        this._owner.ReserveCollectionSlots(en.Members.Count);
        this.Line("set /a \"_HID+=1\"");
        this.Line("set \"_en_arr=!_HID!\"");
        this.Line($"set \"_AL_!_en_arr!={en.Members.Count.ToString(CultureInfo.InvariantCulture)}\"");
        for (var i = 0; i < en.Members.Count; ++i) {
          var escaped = this._owner.EscapeStringLiteral(en.Members[i].Name);
          this.Line("set /a \"_HID+=1\"");
          this.Line($"set \"_S_s!_HID!={escaped}\"");
          this.Line($"set \"_A_!_en_arr!_{i.ToString(CultureInfo.InvariantCulture)}=s!_HID!\"");
        }
        this.EmitVarToSlot("_en_arr", slot);
      }

      private void EmitEnumValues(IrEnumType en, int slot) {
        this._owner.ReserveCollectionSlots(en.Members.Count);
        this.Line("set /a \"_HID+=1\"");
        this.Line("set \"_ev_arr=!_HID!\"");
        this.Line($"set \"_AL_!_ev_arr!={en.Members.Count.ToString(CultureInfo.InvariantCulture)}\"");
        for (var i = 0; i < en.Members.Count; ++i) {
          var val = FormatConstValue(en.Underlying, en.Members[i].Value);
          this.Line($"set \"_A_!_ev_arr!_{i.ToString(CultureInfo.InvariantCulture)}={val}\"");
        }
        this.EmitVarToSlot("_ev_arr", slot);
      }

      private void EmitFormatRadix(IrIntrinsic intrinsic, int slot) {
        var (radix, minDigits, upper, mode) = NumberTextOperations.RadixOf(intrinsic)!.Value;
        var srcType = intrinsic.Arguments[0].Type.Integral;
        this._owner.RequireHelper("fmtradix");
        this.EmitSlotToVar(slot + 1, "_fr_v");
        var isLong = srcType.IsLong ? "1" : "0";
        var isSigned = srcType.IsSigned ? "1" : "0";
        var isSignMag = mode == RadixMode.SignMagnitude ? "1" : "0";
        var isUpper = upper ? "1" : "0";
        this.Line($"call :__ply_fmtradix \"!_fr_v!\" \"{srcType.Bits}\" \"{isSigned}\" \"{isLong}\" \"{radix}\" \"{minDigits}\" \"{isUpper}\" \"{isSignMag}\"");
        this.EmitVarToSlot("_RET", slot);
      }

      private void EmitParseDotNetInt(IrType targetType, int slot) {
        var integral = targetType.Integral;
        this._owner.RequireHelper("parse_dn_int");
        this.EmitSlotToVar(slot + 1, "_pi_h");
        var isLong = integral.IsLong ? "1" : "0";
        var isSigned = integral.IsSigned ? "1" : "0";
        this.Line($"call :__ply_parse_dn_int \"!_pi_h!\" \"{integral.Bits}\" \"{isSigned}\" \"{isLong}\"");
        this.EmitCheckUnwind();
        this.EmitVarToSlot("_RET", slot);
      }

    }

    private void ExpandExtendedHelperDependencies(Action<string, string[]> dep) {
      dep("fromcodes", ["fromcode", "trap"]);
      dep("tocodes", ["strlen", "strcode", "trap"]);
      dep("strrepeat", ["trap"]);
      dep("strendswith", ["strlen", "streq"]);
      dep("strreplace", ["strlen", "stridx", "substr", "trap"]);
      dep("strsplit", ["strlen", "stridx", "substr"]);
      dep("strjoin", ["trap"]);
      dep("strtrim", ["strlen", "strcode", "substr"]);
      dep("strpad", ["strlen", "substr"]);
      dep("fmtradix", ["udiv32", "udiv64", "neg64", "bit64"]);
      dep("parse_dn_int", ["strlen", "strcode", "mul64", "add64", "neg64", "cmp_u64", "trap"]);
      dep("view_endian", ["trap"]);
      dep("view_reint", ["view_endian"]);
    }

    private void EmitExtendedHelpers(List<string> lines) {
      if (this._usedHelpers.Contains("fromcode")) {
        lines.Add(":__ply_fromcode");
        lines.Add("set /a \"_fc_n=%~1\"");
        lines.Add("set \"_asc= !_BANG!!_QUOT!#$%%&'()*+,-./0123456789:;<=>?@ABCDEFGHIJKLMNOPQRSTUVWXYZ[\\]!_CARET!_`abcdefghijklmnopqrstuvwxyz{|}~\"");
        lines.Add("set /a \"_fc_o=_fc_n-32\"");
        lines.Add("set /a \"_HID+=1\"");
        lines.Add("set \"_S_s!_HID!=\"");
        lines.Add("if !_fc_o! GEQ 0 if !_fc_o! LEQ 94 for %%K in (!_fc_o!) do set \"_S_s!_HID!=!_asc:~%%K,1!\"");
        lines.Add("set \"_RET=s!_HID!\"");
        lines.Add("goto :eof");
      }

      if (this._usedHelpers.Contains("fromcodes")) {
        lines.Add(":__ply_fromcodes");
        lines.Add("set \"_fa=%~1\"");
        lines.Add("set /a \"_fs=%~2, _fl=%~3\"");
        lines.Add($"if \"!_fa!\"==\"{_nullToken}\" (call :__ply_trap {this._classIds[IrExceptionClass.NullReferenceException]} \"PLY_BATCH_TRAP=NullReference\" & goto :eof)");
        lines.Add("for %%A in (!_fa!) do set /a \"_ftot=_AL_%%A\"");
        lines.Add("if !_fl! EQU -1 set /a \"_fl=_ftot\"");
        lines.Add("set /a \"_fend=_fs+_fl\"");
        lines.Add($"if !_fs! LSS 0 (call :__ply_trap {this._classIds[IrExceptionClass.IndexOutOfRangeException]} \"PLY_BATCH_TRAP=IndexOutOfRange\" & goto :eof)");
        lines.Add($"if !_fl! LSS 0 (call :__ply_trap {this._classIds[IrExceptionClass.IndexOutOfRangeException]} \"PLY_BATCH_TRAP=IndexOutOfRange\" & goto :eof)");
        lines.Add($"if !_fend! GTR !_ftot! (call :__ply_trap {this._classIds[IrExceptionClass.IndexOutOfRangeException]} \"PLY_BATCH_TRAP=IndexOutOfRange\" & goto :eof)");
        lines.Add("set \"_fout=\"");
        lines.Add("set /a \"_flim=_fend-1\"");
        lines.Add("if !_fl! GTR 0 for /l %%I in (!_fs!,1,!_flim!) do (");
        lines.Add("  for %%A in (!_fa!) do set \"_fu=!_A_%%A_%%I!\"");
        lines.Add("  call :__ply_fromcode \"!_fu!\"");
        lines.Add("  for %%H in (!_RET!) do set \"_fout=!_fout!!_S_%%H!\"");
        lines.Add(")");
        lines.Add("set /a \"_HID+=1\"");
        lines.Add("set \"_S_s!_HID!=!_fout!\"");
        lines.Add("set \"_RET=s!_HID!\"");
        lines.Add("goto :eof");
      }

      if (this._usedHelpers.Contains("tocodes")) {
        lines.Add(":__ply_tocodes");
        lines.Add("set \"_tc_h=%~1\"");
        lines.Add($"if \"!_tc_h!\"==\"{_nullToken}\" (call :__ply_trap {this._classIds[IrExceptionClass.NullReferenceException]} \"PLY_BATCH_TRAP=NullReference\" & goto :eof)");
        lines.Add("call :__ply_strlen \"!_tc_h!\"");
        lines.Add("set /a \"_tc_n=_RET, _HID+=1\"");
        lines.Add("set \"_tc_a=!_HID!\"");
        lines.Add("set \"_AL_!_tc_a!=!_tc_n!\"");
        lines.Add("set /a \"_tc_lim=_tc_n-1\"");
        lines.Add("if !_tc_lim! GEQ 0 for /l %%I in (0,1,!_tc_lim!) do (");
        lines.Add("  call :__ply_strcode \"!_tc_h!\" \"%%I\"");
        lines.Add("  set \"_A_!_tc_a!_%%I=!_RET!\"");
        lines.Add(")");
        lines.Add("set \"_RET=!_tc_a!\"");
        lines.Add("goto :eof");
      }

      if (this._usedHelpers.Contains("strrepeat")) {
        lines.Add(":__ply_strrepeat");
        lines.Add("set \"_rp_h=%~1\"");
        lines.Add("set /a \"_rp_n=%~2\"");
        lines.Add($"if !_rp_n! LSS 0 (call :__ply_trap {this._classIds[IrExceptionClass.OverflowException]} \"PLY_BATCH_TRAP=IntegerOverflow\" & goto :eof)");
        lines.Add("for %%H in (!_rp_h!) do set \"_rp_s=!_S_%%H!\"");
        lines.Add("set \"_rp_out=\"");
        lines.Add("if !_rp_n! GTR 0 for /l %%I in (1,1,!_rp_n!) do set \"_rp_out=!_rp_out!!_rp_s!\"");
        lines.Add("set /a \"_HID+=1\"");
        lines.Add("set \"_S_s!_HID!=!_rp_out!\"");
        lines.Add("set \"_RET=s!_HID!\"");
        lines.Add("goto :eof");
      }

      if (this._usedHelpers.Contains("strcmp")) {
        lines.Add(":__ply_strcmp");
        lines.Add("set \"_cm_a=%~1\"");
        lines.Add("set \"_cm_b=%~2\"");
        lines.Add("call :__ply_strlen \"!_cm_a!\"");
        lines.Add("set /a \"_cm_la=_RET\"");
        lines.Add("call :__ply_strlen \"!_cm_b!\"");
        lines.Add("set /a \"_cm_lb=_RET, _cm_m=_cm_la\"");
        lines.Add("if !_cm_lb! LSS !_cm_m! set /a \"_cm_m=_cm_lb\"");
        lines.Add("set /a \"_cm_lim=_cm_m-1\"");
        lines.Add("if !_cm_lim! GEQ 0 for /l %%I in (0,1,!_cm_lim!) do (");
        lines.Add("  call :__ply_strcode \"!_cm_a!\" \"%%I\"");
        lines.Add("  set /a \"_cm_ca=_RET\"");
        lines.Add("  call :__ply_strcode \"!_cm_b!\" \"%%I\"");
        lines.Add("  set /a \"_cm_cb=_RET\"");
        lines.Add("  if !_cm_ca! LSS !_cm_cb! (set \"_RET=-1\" & exit /b 0)");
        lines.Add("  if !_cm_ca! GTR !_cm_cb! (set \"_RET=1\" & exit /b 0)");
        lines.Add(")");
        lines.Add("if !_cm_la! LSS !_cm_lb! (set \"_RET=-1\" & goto :eof)");
        lines.Add("if !_cm_la! GTR !_cm_lb! (set \"_RET=1\" & goto :eof)");
        lines.Add("set \"_RET=0\"");
        lines.Add("goto :eof");
      }

      if (this._usedHelpers.Contains("strridx")) {
        lines.Add(":__ply_strridx");
        lines.Add("set \"_ri_h=%~1\"");
        lines.Add("set \"_ri_n=%~2\"");
        lines.Add("set /a \"_ri_f=%~3\"");
        lines.Add("call :__ply_strlen \"!_ri_h!\"");
        lines.Add("set /a \"_ri_hl=_RET\"");
        lines.Add("if !_ri_f! EQU -1 set /a \"_ri_f=_ri_hl\"");
        lines.Add($"if !_ri_f! LSS 0 (call :__ply_trap {this._classIds[IrExceptionClass.IndexOutOfRangeException]} \"PLY_BATCH_TRAP=IndexOutOfRange\" & goto :eof)");
        lines.Add($"if !_ri_f! GTR !_ri_hl! (call :__ply_trap {this._classIds[IrExceptionClass.IndexOutOfRangeException]} \"PLY_BATCH_TRAP=IndexOutOfRange\" & goto :eof)");
        lines.Add("call :__ply_strlen \"!_ri_n!\"");
        lines.Add("set /a \"_ri_nl=_RET\"");
        lines.Add("if !_ri_nl! EQU 0 (set \"_RET=!_ri_f!\" & goto :eof)");
        lines.Add("set /a \"_ri_st=_ri_hl-_ri_nl\"");
        lines.Add("if !_ri_f! LSS !_ri_st! set /a \"_ri_st=_ri_f\"");
        lines.Add("if !_ri_st! LSS 0 (set \"_RET=-1\" & goto :eof)");
        lines.Add("for %%A in (!_ri_h!) do set \"_ri_hs=!_S_%%A!\"");
        lines.Add("for %%B in (!_ri_n!) do set \"_ri_ns=!_S_%%B!\"");
        lines.Add("for /l %%I in (!_ri_st!,-1,0) do (");
        lines.Add("  for %%L in (!_ri_nl!) do set \"_ri_sub=!_ri_hs:~%%I,%%L!\"");
        lines.Add("  if \"!_ri_sub!\"==\"!_ri_ns!\" (set \"_RET=%%I\" & exit /b 0)");
        lines.Add(")");
        lines.Add("set \"_RET=-1\"");
        lines.Add("goto :eof");
      }

      if (this._usedHelpers.Contains("strendswith")) {
        lines.Add(":__ply_strendswith");
        lines.Add("set \"_ew_h=%~1\"");
        lines.Add("set \"_ew_n=%~2\"");
        lines.Add("call :__ply_strlen \"!_ew_h!\"");
        lines.Add("set /a \"_ew_hl=_RET\"");
        lines.Add("call :__ply_strlen \"!_ew_n!\"");
        lines.Add("set /a \"_ew_nl=_RET\"");
        lines.Add("if !_ew_nl! EQU 0 (set \"_RET=1\" & goto :eof)");
        lines.Add("if !_ew_nl! GTR !_ew_hl! (set \"_RET=0\" & goto :eof)");
        lines.Add("set /a \"_ew_st=_ew_hl-_ew_nl\"");
        lines.Add("for %%A in (!_ew_h!) do for %%S in (!_ew_st!) do for %%L in (!_ew_nl!) do set \"_ew_sub=!_S_%%A:~%%S,%%L!\"");
        lines.Add("for %%B in (!_ew_n!) do if \"!_ew_sub!\"==\"!_S_%%B!\" (set \"_RET=1\") else (set \"_RET=0\")");
        lines.Add("goto :eof");
      }

      if (this._usedHelpers.Contains("strreplace")) {
        lines.Add(":__ply_strreplace");
        lines.Add("set \"_rp_h=%~1\"");
        lines.Add("set \"_rp_o=%~2\"");
        lines.Add("set \"_rp_r=%~3\"");
        lines.Add("set \"_rp_all=%~4\"");
        lines.Add("call :__ply_strlen \"!_rp_o!\"");
        lines.Add("set /a \"_rp_ol=_RET\"");
        lines.Add($"if \"!_rp_all!\"==\"1\" if !_rp_ol! EQU 0 (call :__ply_trap {this._classIds[IrExceptionClass.InvalidOperationException]} \"PLY_BATCH_TRAP=InvalidOperation\" & goto :eof)");
        lines.Add("if !_rp_ol! EQU 0 (");
        lines.Add("  set /a \"_HID+=1\"");
        lines.Add("  for %%R in (!_rp_r!) do for %%H in (!_rp_h!) do set \"_S_s!_HID!=!_S_%%R!!_S_%%H!\"");
        lines.Add("  set \"_RET=s!_HID!\" & goto :eof");
        lines.Add(")");
        lines.Add("call :__ply_strlen \"!_rp_h!\"");
        lines.Add("set /a \"_rp_hl=_RET, _rp_pos=0\"");
        lines.Add("for %%R in (!_rp_r!) do set \"_rp_rs=!_S_%%R!\"");
        lines.Add("for %%H in (!_rp_h!) do set \"_rp_hs=!_S_%%H!\"");
        lines.Add("set \"_rp_out=\"");
        lines.Add(":_rp_lp");
        lines.Add("call :__ply_stridx \"!_rp_h!\" \"!_rp_o!\" \"!_rp_pos!\"");
        lines.Add("set /a \"_rp_at=_RET\"");
        lines.Add("if !_rp_at! LSS 0 goto :_rp_tail");
        lines.Add("set /a \"_rp_seg=_rp_at-_rp_pos\"");
        lines.Add("if !_rp_seg! GTR 0 for %%P in (!_rp_pos!) do for %%L in (!_rp_seg!) do set \"_rp_out=!_rp_out!!_rp_hs:~%%P,%%L!\"");
        lines.Add("set \"_rp_out=!_rp_out!!_rp_rs!\"");
        lines.Add("set /a \"_rp_pos=_rp_at+_rp_ol\"");
        lines.Add("if \"!_rp_all!\"==\"1\" goto :_rp_lp");
        lines.Add(":_rp_tail");
        lines.Add("if !_rp_pos! LSS !_rp_hl! for %%P in (!_rp_pos!) do set \"_rp_out=!_rp_out!!_rp_hs:~%%P!\"");
        lines.Add("set /a \"_HID+=1\"");
        lines.Add("set \"_S_s!_HID!=!_rp_out!\"");
        lines.Add("set \"_RET=s!_HID!\"");
        lines.Add("goto :eof");
      }

      if (this._usedHelpers.Contains("strsplit")) {
        lines.Add(":__ply_strsplit");
        lines.Add("set \"_sp_h=%~1\"");
        lines.Add("set \"_sp_s=%~2\"");
        lines.Add("set /a \"_sp_lim=%~3\"");
        lines.Add("set /a \"_HID+=1\"");
        lines.Add("set \"_sp_arr=!_HID!\"");
        lines.Add("set \"_sp_cnt=0\"");
        lines.Add("if !_sp_lim! EQU 0 (set \"_AL_!_sp_arr!=0\" & set \"_RET=!_sp_arr!\" & goto :eof)");
        lines.Add("call :__ply_strlen \"!_sp_h!\"");
        lines.Add("set /a \"_sp_hl=_RET\"");
        lines.Add("call :__ply_strlen \"!_sp_s!\"");
        lines.Add("set /a \"_sp_sl=_RET\"");
        lines.Add("for %%H in (!_sp_h!) do set \"_sp_hs=!_S_%%H!\"");
        lines.Add("if !_sp_sl! EQU 0 (");
        lines.Add("  set /a \"_sp_end=_sp_hl-1\"");
        lines.Add("  if !_sp_end! GEQ 0 for /l %%I in (0,1,!_sp_end!) do (");
        lines.Add("    if !_sp_lim! LSS 0 (set \"_sp_ok=1\") else if !_sp_cnt! LSS !_sp_lim! (set \"_sp_ok=1\") else (set \"_sp_ok=0\")");
        lines.Add("    if \"!_sp_ok!\"==\"1\" (set /a \"_HID+=1\" & set \"_S_s!_HID!=!_sp_hs:~%%I,1!\" & set \"_A_!_sp_arr!_!_sp_cnt!=s!_HID!\" & set /a \"_sp_cnt+=1\")");
        lines.Add("  )");
        lines.Add("  set \"_AL_!_sp_arr!=!_sp_cnt!\" & set \"_RET=!_sp_arr!\" & goto :eof");
        lines.Add(")");
        lines.Add("set /a \"_sp_pos=0\"");
        lines.Add(":_sp_lp");
        lines.Add("if !_sp_lim! GEQ 0 if !_sp_cnt! GEQ !_sp_lim! goto :_sp_dn");
        lines.Add("call :__ply_stridx \"!_sp_h!\" \"!_sp_s!\" \"!_sp_pos!\"");
        lines.Add("set /a \"_sp_at=_RET\"");
        lines.Add("if !_sp_at! LSS 0 goto :_sp_last");
        lines.Add("set /a \"_sp_seg=_sp_at-_sp_pos, _HID+=1\"");
        lines.Add("if !_sp_seg! EQU 0 (set \"_S_s!_HID!=\") else (for %%P in (!_sp_pos!) do for %%L in (!_sp_seg!) do set \"_S_s!_HID!=!_sp_hs:~%%P,%%L!\")");
        lines.Add("set \"_A_!_sp_arr!_!_sp_cnt!=s!_HID!\"");
        lines.Add("set /a \"_sp_cnt+=1, _sp_pos=_sp_at+_sp_sl\"");
        lines.Add("goto :_sp_lp");
        lines.Add(":_sp_last");
        lines.Add("set /a \"_HID+=1\"");
        lines.Add("if !_sp_pos! GEQ !_sp_hl! (set \"_S_s!_HID!=\") else (for %%P in (!_sp_pos!) do set \"_S_s!_HID!=!_sp_hs:~%%P!\")");
        lines.Add("set \"_A_!_sp_arr!_!_sp_cnt!=s!_HID!\"");
        lines.Add("set /a \"_sp_cnt+=1\"");
        lines.Add(":_sp_dn");
        lines.Add("set \"_AL_!_sp_arr!=!_sp_cnt!\"");
        lines.Add("set \"_RET=!_sp_arr!\"");
        lines.Add("goto :eof");
      }

      if (this._usedHelpers.Contains("strjoin")) {
        lines.Add(":__ply_strjoin");
        lines.Add("set \"_sj_sh=%~1\"");
        lines.Add("set \"_sj_a=%~2\"");
        lines.Add($"if \"!_sj_a!\"==\"{_nullToken}\" (call :__ply_trap {this._classIds[IrExceptionClass.NullReferenceException]} \"PLY_BATCH_TRAP=NullReference\" & goto :eof)");
        lines.Add("for %%S in (!_sj_sh!) do set \"_sj_sep=!_S_%%S!\"");
        lines.Add("for %%A in (!_sj_a!) do set /a \"_sj_n=_AL_%%A-1\"");
        lines.Add("set \"_sj_out=\"");
        lines.Add("if !_sj_n! GEQ 0 for /l %%I in (0,1,!_sj_n!) do (");
        lines.Add("  if %%I GTR 0 set \"_sj_out=!_sj_out!!_sj_sep!\"");
        lines.Add("  for %%A in (!_sj_a!) do set \"_sj_eh=!_A_%%A_%%I!\"");
        lines.Add($"  if not \"!_sj_eh!\"==\"{_nullToken}\" for %%E in (!_sj_eh!) do set \"_sj_out=!_sj_out!!_S_%%E!\"");
        lines.Add(")");
        lines.Add("set /a \"_HID+=1\"");
        lines.Add("set \"_S_s!_HID!=!_sj_out!\"");
        lines.Add("set \"_RET=s!_HID!\"");
        lines.Add("goto :eof");
      }

      if (this._usedHelpers.Contains("strtrim")) {
        lines.Add(":__ply_strtrim");
        lines.Add("set \"_tr_h=%~1\"");
        lines.Add("set \"_tr_m=%~2\"");
        lines.Add("call :__ply_strlen \"!_tr_h!\"");
        lines.Add("set /a \"_tr_st=0, _tr_en=_RET\"");
        lines.Add("if \"!_tr_m!\"==\"2\" goto :_tr_r");
        lines.Add(":_tr_l");
        lines.Add("if !_tr_st! GEQ !_tr_en! goto :_tr_r");
        lines.Add("call :__ply_strcode \"!_tr_h!\" \"!_tr_st!\"");
        lines.Add("if !_RET! EQU 32 (set /a \"_tr_st+=1\" & goto :_tr_l)");
        lines.Add("if !_RET! GEQ 9 if !_RET! LEQ 13 (set /a \"_tr_st+=1\" & goto :_tr_l)");
        lines.Add(":_tr_r");
        lines.Add("if \"!_tr_m!\"==\"1\" goto :_tr_cut");
        lines.Add("if !_tr_en! LEQ !_tr_st! goto :_tr_cut");
        lines.Add("set /a \"_tr_p=_tr_en-1\"");
        lines.Add("call :__ply_strcode \"!_tr_h!\" \"!_tr_p!\"");
        lines.Add("if !_RET! EQU 32 (set /a \"_tr_en-=1\" & goto :_tr_r)");
        lines.Add("if !_RET! GEQ 9 if !_RET! LEQ 13 (set /a \"_tr_en-=1\" & goto :_tr_r)");
        lines.Add(":_tr_cut");
        lines.Add("set /a \"_tr_ln=_tr_en-_tr_st\"");
        lines.Add("call :__ply_substr \"!_tr_h!\" \"!_tr_st!\" \"!_tr_ln!\"");
        lines.Add("goto :eof");
      }

      if (this._usedHelpers.Contains("strpad")) {
        lines.Add(":__ply_strpad");
        lines.Add("set \"_pd_h=%~1\"");
        lines.Add("set /a \"_pd_t=%~2\"");
        lines.Add("set \"_pd_fh=%~3\"");
        lines.Add("set \"_pd_st=%~4\"");
        lines.Add("call :__ply_strlen \"!_pd_h!\"");
        lines.Add("set /a \"_pd_hl=_RET\"");
        lines.Add("call :__ply_strlen \"!_pd_fh!\"");
        lines.Add("set /a \"_pd_fl=_RET, _pd_need=_pd_t-_pd_hl\"");
        lines.Add("if !_pd_need! LEQ 0 (set \"_RET=!_pd_h!\" & goto :eof)");
        lines.Add("if !_pd_fl! EQU 0 (set \"_RET=!_pd_h!\" & goto :eof)");
        lines.Add("for %%F in (!_pd_fh!) do set \"_pd_fs=!_S_%%F!\"");
        lines.Add("set \"_pd_buf=\"");
        lines.Add("set /a \"_pd_bl=0\"");
        lines.Add(":_pd_lp");
        lines.Add("if !_pd_bl! GEQ !_pd_need! goto :_pd_cut");
        lines.Add("set \"_pd_buf=!_pd_buf!!_pd_fs!\"");
        lines.Add("set /a \"_pd_bl+=_pd_fl\"");
        lines.Add("goto :_pd_lp");
        lines.Add(":_pd_cut");
        lines.Add("for %%N in (!_pd_need!) do set \"_pd_pad=!_pd_buf:~0,%%N!\"");
        lines.Add("set /a \"_HID+=1\"");
        lines.Add("if \"!_pd_st!\"==\"1\" (for %%H in (!_pd_h!) do set \"_S_s!_HID!=!_pd_pad!!_S_%%H!\") else (for %%H in (!_pd_h!) do set \"_S_s!_HID!=!_S_%%H!!_pd_pad!\")");
        lines.Add("set \"_RET=s!_HID!\"");
        lines.Add("goto :eof");
      }

      if (this._usedHelpers.Contains("fmtradix")) {
        lines.Add(":__ply_fmtradix");
        lines.Add("set \"_rx_v=%~1\"");
        lines.Add("set /a \"_rx_bits=%~2, _rx_sgn=%~3, _rx_lng=%~4, _rx_rad=%~5, _rx_min=%~6, _rx_up=%~7, _rx_sm=%~8\"");
        lines.Add("if !_rx_up! EQU 1 (set \"_rx_dig=0123456789ABCDEFGHIJKLMNOPQRSTUVWXYZ\") else (set \"_rx_dig=0123456789abcdefghijklmnopqrstuvwxyz\")");
        lines.Add("set \"_rx_neg=0\"");
        lines.Add("set \"_rx_out=\"");
        lines.Add("set /a \"_rx_len=0\"");
        lines.Add("if !_rx_lng! EQU 1 goto :_rx_64");
        lines.Add("set /a \"_rx_iv=_rx_v, _rx_s=(_rx_iv>>31)&1\"");
        lines.Add("if !_rx_sm! EQU 1 if !_rx_sgn! EQU 1 if !_rx_s! EQU 1 (");
        lines.Add("  set \"_rx_neg=1\"");
        lines.Add("  if not \"!_rx_iv!\"==\"-2147483648\" set /a \"_rx_iv=-_rx_iv\"");
        lines.Add("  goto :_rx_32lp");
        lines.Add(")");
        lines.Add("if !_rx_bits! EQU 8 set /a \"_rx_iv&=255\"");
        lines.Add("if !_rx_bits! EQU 16 set /a \"_rx_iv&=65535\"");
        lines.Add(":_rx_32lp");
        lines.Add("set /a \"_rx_s=(_rx_iv>>31)&1\"");
        lines.Add("if !_rx_s! EQU 0 (");
        lines.Add("  set /a \"_rx_d=_rx_iv%%_rx_rad, _rx_iv/=_rx_rad\"");
        lines.Add(") else (");
        lines.Add("  call :__ply_udiv32 \"!_rx_iv!\" \"!_rx_rad!\"");
        lines.Add("  set /a \"_rx_iv=_RET, _rx_d=_REM\"");
        lines.Add(")");
        lines.Add("for %%D in (!_rx_d!) do set \"_rx_out=!_rx_dig:~%%D,1!!_rx_out!\"");
        lines.Add("set /a \"_rx_len+=1\"");
        lines.Add("if !_rx_iv! NEQ 0 goto :_rx_32lp");
        lines.Add("goto :_rx_pad");
        lines.Add(":_rx_64");
        lines.Add("set \"_rx_cur=!_rx_v!\"");
        lines.Add("for /f \"tokens=1 delims=:\" %%A in (\"!_rx_cur!\") do set /a \"_rx_s=(%%A>>31)&1\"");
        lines.Add("if !_rx_sm! EQU 1 if !_rx_sgn! EQU 1 if !_rx_s! EQU 1 (set \"_rx_neg=1\" & call :__ply_neg64 \"!_rx_cur!\" & set \"_rx_cur=!_RET!\")");
        lines.Add(":_rx_lp");
        lines.Add("call :__ply_udiv64 \"!_rx_cur!\" \"0:!_rx_rad!\"");
        lines.Add("set \"_rx_cur=!_RET!\"");
        lines.Add("for /f \"tokens=2 delims=:\" %%D in (\"!_REM!\") do set \"_rx_out=!_rx_dig:~%%D,1!!_rx_out!\"");
        lines.Add("set /a \"_rx_len+=1\"");
        lines.Add("if not \"!_rx_cur!\"==\"0:0\" goto :_rx_lp");
        lines.Add(":_rx_pad");
        lines.Add("if !_rx_len! GEQ !_rx_min! goto :_rx_sign");
        lines.Add("set \"_rx_out=0!_rx_out!\"");
        lines.Add("set /a \"_rx_len+=1\"");
        lines.Add("goto :_rx_pad");
        lines.Add(":_rx_sign");
        lines.Add("if \"!_rx_neg!\"==\"1\" set \"_rx_out=-!_rx_out!\"");
        lines.Add("set /a \"_HID+=1\"");
        lines.Add("set \"_S_s!_HID!=!_rx_out!\"");
        lines.Add("set \"_RET=s!_HID!\"");
        lines.Add("goto :eof");
      }

      if (this._usedHelpers.Contains("parse_dn_int")) {
        lines.Add(":__ply_parse_dn_int");
        lines.Add("set \"_pi_h=%~1\"");
        lines.Add("set /a \"_pi_bits=%~2, _pi_sgn=%~3, _pi_lng=%~4\"");
        lines.Add($"if \"!_pi_h!\"==\"{_nullToken}\" (call :__ply_trap {this._classIds[IrExceptionClass.FormatException]} \"PLY_BATCH_TRAP=InvalidFormat\" & goto :eof)");
        lines.Add("call :__ply_strlen \"!_pi_h!\"");
        lines.Add("set /a \"_pi_st=0, _pi_en=_RET\"");
        lines.Add(":_pi_tl");
        lines.Add("if !_pi_st! GEQ !_pi_en! goto :_pi_bad");
        lines.Add("call :__ply_strcode \"!_pi_h!\" \"!_pi_st!\"");
        lines.Add("if !_RET! EQU 32 (set /a \"_pi_st+=1\" & goto :_pi_tl)");
        lines.Add("if !_RET! GEQ 9 if !_RET! LEQ 13 (set /a \"_pi_st+=1\" & goto :_pi_tl)");
        lines.Add(":_pi_tr");
        lines.Add("set /a \"_pi_p=_pi_en-1\"");
        lines.Add("call :__ply_strcode \"!_pi_h!\" \"!_pi_p!\"");
        lines.Add("if !_RET! EQU 32 (set /a \"_pi_en-=1\" & goto :_pi_tr)");
        lines.Add("if !_RET! GEQ 9 if !_RET! LEQ 13 (set /a \"_pi_en-=1\" & goto :_pi_tr)");
        lines.Add("set \"_pi_neg=0\"");
        lines.Add("call :__ply_strcode \"!_pi_h!\" \"!_pi_st!\"");
        lines.Add("if !_RET! EQU 45 (set \"_pi_neg=1\" & set /a \"_pi_st+=1\") else if !_RET! EQU 43 (set /a \"_pi_st+=1\")");
        lines.Add("if !_pi_st! GEQ !_pi_en! goto :_pi_bad");
        lines.Add("set \"_pi_acc=0:0\"");
        lines.Add("set /a \"_pi_lim=_pi_en-1\"");
        lines.Add("for /l %%I in (!_pi_st!,1,!_pi_lim!) do (");
        lines.Add("  call :__ply_strcode \"!_pi_h!\" \"%%I\"");
        lines.Add("  set /a \"_pi_d=_RET-48\"");
        lines.Add("  if !_pi_d! LSS 0 goto :_pi_bad");
        lines.Add("  if !_pi_d! GTR 9 goto :_pi_bad");
        lines.Add("  call :__ply_cmp_u64 \"!_pi_acc!\" \"429496729:-1717986919\"");
        lines.Add("  if !_RET! GTR 0 goto :_pi_ov");
        lines.Add("  if !_RET! EQU 0 if !_pi_d! GTR 5 goto :_pi_ov");
        lines.Add("  call :__ply_mul64 \"!_pi_acc!\" \"0:10\"");
        lines.Add("  call :__ply_add64 \"!_RET!\" \"0:!_pi_d!\"");
        lines.Add("  set \"_pi_acc=!_RET!\"");
        lines.Add(")");
        lines.Add("if \"!_pi_neg!\"==\"1\" if \"!_pi_acc!\"==\"0:0\" set \"_pi_neg=0\"");
        lines.Add("if \"!_pi_neg!\"==\"1\" if !_pi_sgn! EQU 0 goto :_pi_ov");
        lines.Add("if !_pi_lng! EQU 1 (");
        lines.Add("  if !_pi_sgn! EQU 1 (");
        lines.Add("    if \"!_pi_neg!\"==\"1\" (call :__ply_cmp_u64 \"!_pi_acc!\" \"-2147483648:0\" & if !_RET! GTR 0 goto :_pi_ov)");
        lines.Add("    if \"!_pi_neg!\"==\"0\" (call :__ply_cmp_u64 \"!_pi_acc!\" \"2147483647:-1\" & if !_RET! GTR 0 goto :_pi_ov)");
        lines.Add("    if \"!_pi_neg!\"==\"1\" (call :__ply_neg64 \"!_pi_acc!\" & set \"_pi_acc=!_RET!\")");
        lines.Add("  )");
        lines.Add("  set \"_RET=!_pi_acc!\" & goto :eof");
        lines.Add(")");
        lines.Add("for /f \"tokens=1,2 delims=:\" %%A in (\"!_pi_acc!\") do set /a \"_pi_hi=%%A, _pi_lo=%%B\"");
        lines.Add("if !_pi_hi! NEQ 0 goto :_pi_ov");
        lines.Add("if !_pi_bits! EQU 32 if !_pi_sgn! EQU 0 (set \"_RET=!_pi_lo!\" & goto :eof)");
        lines.Add("if !_pi_bits! EQU 32 (");
        lines.Add("  if \"!_pi_neg!\"==\"1\" (if \"!_pi_lo!\"==\"-2147483648\" (set \"_RET=-2147483648\" & goto :eof))");
        lines.Add("  set /a \"_pi_s=(_pi_lo>>31)&1\"");
        lines.Add("  if !_pi_s! NEQ 0 goto :_pi_ov");
        lines.Add("  if \"!_pi_neg!\"==\"1\" set /a \"_pi_lo=-_pi_lo\"");
        lines.Add("  set \"_RET=!_pi_lo!\" & goto :eof");
        lines.Add(")");
        lines.Add("set /a \"_pi_s=(_pi_lo>>31)&1\"");
        lines.Add("if !_pi_s! NEQ 0 goto :_pi_ov");
        lines.Add("if !_pi_bits! EQU 8 if !_pi_sgn! EQU 0 (if !_pi_lo! GTR 255 goto :_pi_ov)");
        lines.Add("if !_pi_bits! EQU 8 if !_pi_sgn! EQU 1 (if \"!_pi_neg!\"==\"1\" (if !_pi_lo! GTR 128 goto :_pi_ov) else (if !_pi_lo! GTR 127 goto :_pi_ov))");
        lines.Add("if !_pi_bits! EQU 16 if !_pi_sgn! EQU 0 (if !_pi_lo! GTR 65535 goto :_pi_ov)");
        lines.Add("if !_pi_bits! EQU 16 if !_pi_sgn! EQU 1 (if \"!_pi_neg!\"==\"1\" (if !_pi_lo! GTR 32768 goto :_pi_ov) else (if !_pi_lo! GTR 32767 goto :_pi_ov))");
        lines.Add("if \"!_pi_neg!\"==\"1\" set /a \"_pi_lo=-_pi_lo\"");
        lines.Add("set \"_RET=!_pi_lo!\" & goto :eof");
        lines.Add(":_pi_bad");
        lines.Add($"call :__ply_trap {this._classIds[IrExceptionClass.FormatException]} \"PLY_BATCH_TRAP=InvalidFormat\"");
        lines.Add("goto :eof");
        lines.Add(":_pi_ov");
        lines.Add($"call :__ply_trap {this._classIds[IrExceptionClass.OverflowException]} \"PLY_BATCH_TRAP=IntegerOverflow\"");
        lines.Add("goto :eof");
      }

      if (this._usedHelpers.Contains("view_endian")) {
        lines.Add(":__ply_vload");
        lines.Add("set \"_vl_v=%~1\"");
        lines.Add("set /a \"_vl_i=%~2, _vl_w=%~3, _vl_le=%~4\"");
        lines.Add("for %%V in (!_vl_v!) do (set \"_vl_a=!_V_%%V_arr!\" & set /a \"_vl_o=_V_%%V_off, _vl_n=_V_%%V_len\")");
        lines.Add("set /a \"_vl_end=_vl_i+_vl_w\"");
        lines.Add($"if !_vl_i! LSS 0 (call :__ply_trap {this._classIds[IrExceptionClass.IndexOutOfRangeException]} \"PLY_BATCH_TRAP=IndexOutOfRange\" & goto :eof)");
        lines.Add($"if !_vl_end! GTR !_vl_n! (call :__ply_trap {this._classIds[IrExceptionClass.IndexOutOfRangeException]} \"PLY_BATCH_TRAP=IndexOutOfRange\" & goto :eof)");
        lines.Add("set /a \"_vl_lo=0, _vl_hi=0, _vl_lim=_vl_w-1\"");
        lines.Add("for /l %%K in (0,1,!_vl_lim!) do (");
        lines.Add("  if !_vl_le! EQU 1 (set /a \"_vl_p=_vl_o+_vl_i+%%K\") else (set /a \"_vl_p=_vl_o+_vl_i+_vl_lim-%%K\")");
        lines.Add("  for %%A in (!_vl_a!) do for %%P in (!_vl_p!) do set /a \"_vl_b=(_A_%%A_%%P)&255\"");
        lines.Add("  if %%K LSS 4 (set /a \"_vl_lo|=(_vl_b<<(%%K*8))\") else (set /a \"_vl_hi|=(_vl_b<<((%%K-4)*8))\")");
        lines.Add(")");
        lines.Add("if !_vl_w! EQU 8 (set \"_RET=!_vl_hi!:!_vl_lo!\") else (set \"_RET=!_vl_lo!\")");
        lines.Add("goto :eof");

        lines.Add(":__ply_vstore");
        lines.Add("set \"_vs_v=%~1\"");
        lines.Add("set /a \"_vs_i=%~2, _vs_w=%~4, _vs_le=%~5\"");
        lines.Add("set \"_vs_val=%~3\"");
        lines.Add("for %%V in (!_vs_v!) do (set \"_vs_a=!_V_%%V_arr!\" & set /a \"_vs_o=_V_%%V_off, _vs_n=_V_%%V_len\")");
        lines.Add("set /a \"_vs_end=_vs_i+_vs_w\"");
        lines.Add($"if !_vs_i! LSS 0 (call :__ply_trap {this._classIds[IrExceptionClass.IndexOutOfRangeException]} \"PLY_BATCH_TRAP=IndexOutOfRange\" & goto :eof)");
        lines.Add($"if !_vs_end! GTR !_vs_n! (call :__ply_trap {this._classIds[IrExceptionClass.IndexOutOfRangeException]} \"PLY_BATCH_TRAP=IndexOutOfRange\" & goto :eof)");
        lines.Add("if !_vs_w! EQU 8 (for /f \"tokens=1,2 delims=:\" %%A in (\"!_vs_val!\") do set /a \"_vs_hi=%%A, _vs_lo=%%B\") else (set /a \"_vs_lo=_vs_val, _vs_hi=0\")");
        lines.Add("set /a \"_vs_lim=_vs_w-1\"");
        lines.Add("for /l %%K in (0,1,!_vs_lim!) do (");
        lines.Add("  if %%K LSS 4 (set /a \"_vs_b=(_vs_lo>>(%%K*8))&255\") else (set /a \"_vs_b=(_vs_hi>>((%%K-4)*8))&255\")");
        lines.Add("  if !_vs_le! EQU 1 (set /a \"_vs_p=_vs_o+_vs_i+%%K\") else (set /a \"_vs_p=_vs_o+_vs_i+_vs_lim-%%K\")");
        lines.Add("  for %%A in (!_vs_a!) do for %%P in (!_vs_p!) do set \"_A_%%A_%%P=!_vs_b!\"");
        lines.Add(")");
        lines.Add("goto :eof");
      }

      if (this._usedHelpers.Contains("view_reint")) {
        lines.Add(":__ply_vreint");
        lines.Add("set \"_vr_v=%~1\"");
        lines.Add("set /a \"_vr_se=%~2, _vr_de=%~3, _vr_sg=%~4\"");
        lines.Add("for %%V in (!_vr_v!) do (set \"_vr_sa=!_V_%%V_arr!\" & set /a \"_vr_so=_V_%%V_off, _vr_sn=_V_%%V_len\")");
        lines.Add("set /a \"_vr_bytes=_vr_sn*_vr_se, _vr_dn=_vr_bytes/_vr_de, _HID+=1\"");
        lines.Add("set \"_vr_ba=!_HID!\"");
        lines.Add("set \"_AL_!_vr_ba!=!_vr_bytes!\"");
        lines.Add("set /a \"_vr_slim=_vr_sn-1, _vr_selim=_vr_se-1\"");
        lines.Add("if !_vr_slim! GEQ 0 for /l %%I in (0,1,!_vr_slim!) do (");
        lines.Add("  set /a \"_vr_si=_vr_so+%%I\"");
        lines.Add("  for %%A in (!_vr_sa!) do for %%P in (!_vr_si!) do set \"_vr_ev=!_A_%%A_%%P!\"");
        lines.Add("  if !_vr_se! EQU 8 (for /f \"tokens=1,2 delims=:\" %%A in (\"!_vr_ev!\") do set /a \"_vr_eh=%%A, _vr_el=%%B\") else (set /a \"_vr_el=_vr_ev, _vr_eh=0\")");
        lines.Add("  for /l %%K in (0,1,!_vr_selim!) do (");
        lines.Add("    if %%K LSS 4 (set /a \"_vr_b=(_vr_el>>(%%K*8))&255\") else (set /a \"_vr_b=(_vr_eh>>((%%K-4)*8))&255\")");
        lines.Add("    set /a \"_vr_bp=%%I*_vr_se+%%K\"");
        lines.Add("    for %%B in (!_vr_bp!) do set \"_A_!_vr_ba!_%%B=!_vr_b!\"");
        lines.Add("  )");
        lines.Add(")");
        lines.Add("set /a \"_HID+=1\"");
        lines.Add("set \"_vr_bv=!_HID!\"");
        lines.Add("set \"_V_!_vr_bv!_arr=!_vr_ba!\" & set \"_V_!_vr_bv!_off=0\" & set \"_V_!_vr_bv!_len=!_vr_bytes!\" & set \"_V_!_vr_bv!_esz=1\"");
        lines.Add("if !_vr_de! EQU 1 (");
        lines.Add("  if !_vr_sg! EQU 1 if !_vr_bytes! GTR 0 (set /a \"_vr_blim=_vr_bytes-1\" & for /l %%I in (0,1,!_vr_blim!) do set /a \"_A_!_vr_ba!_%%I=(((_A_!_vr_ba!_%%I)&255)^128)-128\")");
        lines.Add("  set \"_RET=!_vr_bv!\" & goto :eof");
        lines.Add(")");
        lines.Add("set /a \"_HID+=1\"");
        lines.Add("set \"_vr_da=!_HID!\"");
        lines.Add("set \"_AL_!_vr_da!=!_vr_dn!\"");
        lines.Add("set /a \"_vr_dlim=_vr_dn-1\"");
        lines.Add("if !_vr_dlim! GEQ 0 for /l %%I in (0,1,!_vr_dlim!) do (");
        lines.Add("  set /a \"_vr_off=%%I*_vr_de\"");
        lines.Add("  call :__ply_vload \"!_vr_bv!\" \"!_vr_off!\" \"!_vr_de!\" \"1\"");
        lines.Add("  if !_vr_de! EQU 2 if !_vr_sg! EQU 1 set /a \"_RET=(((_RET)&65535)^32768)-32768\"");
        lines.Add("  set \"_A_!_vr_da!_%%I=!_RET!\"");
        lines.Add(")");
        lines.Add("set /a \"_HID+=1\"");
        lines.Add("set \"_V_!_HID!_arr=!_vr_da!\" & set \"_V_!_HID!_off=0\" & set \"_V_!_HID!_len=!_vr_dn!\" & set \"_V_!_HID!_esz=!_vr_de!\"");
        lines.Add("set \"_RET=!_HID!\"");
        lines.Add("goto :eof");
      }
    }

  }

}
