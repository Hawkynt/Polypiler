using System;
using System.Collections.Generic;
using System.Globalization;
using Polypiler.Core.IR;

namespace Polypiler.Core.Backends.Batch;

public static partial class BatchEmitter {

  private sealed partial class UnifiedEmitter {

    private sealed partial class FunctionWriter {

      private void EmitFloatUnary(IrUnary unary, int slot) {
        this.EmitExpr(unary.Operand, slot);
        if (unary.Type == IrType.F32) {
          this.EmitFrame($"set /a \"{this.SlotVar(slot)}={this.SlotVar(slot)}^(-2147483647-1)\"");
          return;
        }

        this.EmitSlotToVar(slot, "_fn_v");
        this.Line("for /f \"tokens=1,2 delims=:\" %%A in (\"!_fn_v!\") do (set \"_fn_h=%%A\" & set /a \"_fn_h^=(-2147483647-1)\" & set \"_fn_r=!_fn_h!:%%B\")");
        this.EmitVarToSlot("_fn_r", slot);
      }

      private void EmitFloatBinary(IrBinary binary, int slot) {
        this.EmitExpr(binary.Left, slot);
        this.EmitExpr(binary.Right, slot + 1);
        var isSingle = binary.Left.Type == IrType.F32;
        this.EmitSlotToVar(slot, "_fl_a");
        this.EmitSlotToVar(slot + 1, "_fl_b");

        if (isSingle) {
          this._owner.RequireHelper("f32_conv");
          this.Line("call :__ply_f32_to_f64 \"!_fl_a!\"");
          this.Line("set \"_fl_a=!_RET!\"");
          this.Line("call :__ply_f32_to_f64 \"!_fl_b!\"");
          this.Line("set \"_fl_b=!_RET!\"");
        }

        switch (binary.Op) {
          case IrBinaryOp.Add:
          case IrBinaryOp.Subtract:
            this._owner.RequireHelper("f64_add");
            if (binary.Op == IrBinaryOp.Subtract)
              this.Line("for /f \"tokens=1,2 delims=:\" %%A in (\"!_fl_b!\") do (set \"_fb_h=%%A\" & set /a \"_fb_h^=(-2147483647-1)\" & set \"_fl_b=!_fb_h!:%%B\")");
            this.Line("call :__ply_f64_add \"!_fl_a!\" \"!_fl_b!\"");
            this.EmitFloatResultFromF64(isSingle, slot);
            break;
          case IrBinaryOp.Multiply:
            this._owner.RequireHelper("f64_mul");
            this.Line("call :__ply_f64_mul \"!_fl_a!\" \"!_fl_b!\"");
            this.EmitFloatResultFromF64(isSingle, slot);
            break;
          case IrBinaryOp.Divide:
            this._owner.RequireHelper("f64_div");
            this.Line("call :__ply_f64_div \"!_fl_a!\" \"!_fl_b!\"");
            this.EmitFloatResultFromF64(isSingle, slot);
            break;
          case IrBinaryOp.Remainder:
            this._owner.RequireHelper("f64_rem");
            this.Line("call :__ply_f64_rem \"!_fl_a!\" \"!_fl_b!\"");
            this.EmitFloatResultFromF64(isSingle, slot);
            break;
          default:
            this._owner.RequireHelper("f64_cmp");
            this.Line("call :__ply_f64_cmp \"!_fl_a!\" \"!_fl_b!\"");
            var dst = this.SlotVar(slot);
            switch (binary.Op) {
              case IrBinaryOp.Equal:
                this.EmitFrame($"if \"!_RET!\"==\"0\" (set \"{dst}=1\") else (set \"{dst}=0\")");
                break;
              case IrBinaryOp.NotEqual:
                this.EmitFrame($"if \"!_RET!\"==\"0\" (set \"{dst}=0\") else (set \"{dst}=1\")");
                break;
              case IrBinaryOp.Less:
                this.EmitFrame($"if \"!_RET!\"==\"-1\" (set \"{dst}=1\") else (set \"{dst}=0\")");
                break;
              case IrBinaryOp.LessOrEqual:
                this.EmitFrame($"if \"!_RET!\"==\"-1\" (set \"{dst}=1\") else if \"!_RET!\"==\"0\" (set \"{dst}=1\") else (set \"{dst}=0\")");
                break;
              case IrBinaryOp.Greater:
                this.EmitFrame($"if \"!_RET!\"==\"1\" (set \"{dst}=1\") else (set \"{dst}=0\")");
                break;
              default:
                this.EmitFrame($"if \"!_RET!\"==\"1\" (set \"{dst}=1\") else if \"!_RET!\"==\"0\" (set \"{dst}=1\") else (set \"{dst}=0\")");
                break;
            }
            break;
        }
      }

      private void EmitFloatResultFromF64(bool toSingle, int slot) {
        if (toSingle) {
          this._owner.RequireHelper("f32_conv");
          this.Line("call :__ply_f64_to_f32 \"!_RET!\"");
        }
        this.EmitVarToSlot("_RET", slot);
      }

      private void EmitFloatConvert(IrConvert convert, int slot) {
        var src = convert.Operand.Type.Integral;
        var dst = convert.Type.Integral;
        this.EmitExpr(convert.Operand, slot);
        if (src == dst)
          return;

        this.EmitSlotToVar(slot, "_fc_v");
        if (src.IsFloat && dst.IsFloat) {
          this._owner.RequireHelper("f32_conv");
          this.Line(src == IrType.F32 ? "call :__ply_f32_to_f64 \"!_fc_v!\"" : "call :__ply_f64_to_f32 \"!_fc_v!\"");
          this.EmitVarToSlot("_RET", slot);
          return;
        }

        if (dst.IsFloat) {
          // Integer -> f32/f64
          this._owner.RequireHelper("int_to_f64");
          if (src.IsLong) {
            this.Line($"call :__ply_i64_to_f64 \"!_fc_v!\" \"{(src.IsSigned ? "1" : "0")}\"");
          } else {
            if (!src.IsSigned)
              this.Line("call :__ply_i64_to_f64 \"0:!_fc_v!\" \"0\"");
            else
              this.Line("set /a \"_fc_h=-((_fc_v>>31)&1)\" & call :__ply_i64_to_f64 \"!_fc_h!:!_fc_v!\" \"1\"");
          }
          this.EmitFloatResultFromF64(dst == IrType.F32, slot);
          return;
        }

        // Float -> integer (Wrap / Trap / Saturate / Exact)
        if (src == IrType.F32) {
          this._owner.RequireHelper("f32_conv");
          this.Line("call :__ply_f32_to_f64 \"!_fc_v!\"");
          this.Line("set \"_fc_v=!_RET!\"");
        }

        this._owner.RequireHelper("f64_to_int");
        var mode = convert.Contract switch {
          IrConversion.Trap => "1",
          IrConversion.Saturate => "2",
          _ => "0"
        };
        this.Line($"call :__ply_f64_to_int \"!_fc_v!\" \"{dst.Bits}\" \"{(dst.IsSigned ? "1" : "0")}\" \"{(dst.IsLong ? "1" : "0")}\" \"{mode}\"");
        this.EmitCheckUnwind();
        this.EmitVarToSlot("_RET", slot);
        if (!dst.IsLong)
          this.EmitNarrowMaskSlot(dst, slot);
      }

      private bool TryEmitFloatIntrinsic(IrIntrinsic intrinsic, int slot) {
        switch (intrinsic.Op) {
          case IrIntrinsicOp.FloatBits:
          case IrIntrinsicOp.BitsFloat:
            this.EmitCopySlot(slot, slot + 1);
            return true;
          case IrIntrinsicOp.Abs when intrinsic.Type.IsFloat:
            if (intrinsic.Type == IrType.F32) {
              this.EmitFrame($"set /a \"{this.SlotVar(slot)}={this.SlotVar(slot + 1)}&2147483647\"");
            } else {
              this.EmitSlotToVar(slot + 1, "_fa_v");
              this.Line("for /f \"tokens=1,2 delims=:\" %%A in (\"!_fa_v!\") do (set \"_fa_h=%%A\" & set /a \"_fa_h&=2147483647\" & set \"_fa_r=!_fa_h!:%%B\")");
              this.EmitVarToSlot("_fa_r", slot);
            }
            return true;
          case IrIntrinsicOp.CopySign when intrinsic.Type.IsFloat:
            if (intrinsic.Type == IrType.F32) {
              this.EmitFrame($"set /a \"{this.SlotVar(slot)}=({this.SlotVar(slot + 1)}&2147483647)|({this.SlotVar(slot + 2)}&(-2147483647-1))\"");
            } else {
              this.EmitSlotToVar(slot + 1, "_cs_a");
              this.EmitSlotToVar(slot + 2, "_cs_b");
              this.Line("for /f \"tokens=1,2 delims=:\" %%A in (\"!_cs_a!\") do (set \"_cs_ah=%%A\" & set \"_cs_al=%%B\" & set /a \"_cs_ah&=2147483647\")");
              this.Line("for /f \"tokens=1 delims=:\" %%A in (\"!_cs_b!\") do (set \"_cs_bh=%%A\" & set /a \"_cs_bh&=(-2147483647-1), _cs_rh=_cs_ah|_cs_bh\")");
              this.EmitFrame($"set \"{this.SlotVar(slot)}=!_cs_rh!:!_cs_al!\"");
            }
            return true;
          case IrIntrinsicOp.IsNaN:
          case IrIntrinsicOp.IsInfinity:
          case IrIntrinsicOp.IsFinite:
          case IrIntrinsicOp.IsNegative:
          case IrIntrinsicOp.IsNormal:
          case IrIntrinsicOp.IsSubnormal:
          case IrIntrinsicOp.IsInteger:
            this.EmitFloatClassify(intrinsic.Op, intrinsic.Arguments[0].Type == IrType.F32, slot);
            return true;
          case IrIntrinsicOp.Min when intrinsic.Type.IsFloat:
          case IrIntrinsicOp.Max when intrinsic.Type.IsFloat:
            this.EmitFloatMinMax(intrinsic.Op == IrIntrinsicOp.Min, intrinsic.Type == IrType.F32, slot);
            return true;
          case IrIntrinsicOp.Sign when intrinsic.Arguments[0].Type.IsFloat:
            this.EmitFloatSign(intrinsic.Arguments[0].Type == IrType.F32, slot);
            return true;
          case IrIntrinsicOp.Clamp when intrinsic.Type.IsFloat:
            this.EmitFloatClamp(intrinsic.Type == IrType.F32, slot);
            return true;
          case IrIntrinsicOp.Sqrt:
            this._owner.RequireHelper("f64_sqrt");
            this.EmitFloatArgAsF64(intrinsic.Type == IrType.F32, slot + 1, "_sq_v");
            this.Line("call :__ply_f64_sqrt \"!_sq_v!\"");
            this.EmitFloatResultFromF64(intrinsic.Type == IrType.F32, slot);
            return true;
          case IrIntrinsicOp.Truncate:
          case IrIntrinsicOp.Floor:
          case IrIntrinsicOp.Ceiling:
          case IrIntrinsicOp.RoundEven:
          case IrIntrinsicOp.RoundAway:
          case IrIntrinsicOp.RoundHalfUp:
            this._owner.RequireHelper("f64_round");
            var rMode = intrinsic.Op switch {
              IrIntrinsicOp.Truncate => "0",
              IrIntrinsicOp.Floor => "1",
              IrIntrinsicOp.Ceiling => "2",
              IrIntrinsicOp.RoundEven => "3",
              IrIntrinsicOp.RoundAway => "4",
              _ => "5"
            };
            this.EmitFloatArgAsF64(intrinsic.Type == IrType.F32, slot + 1, "_rd_v");
            this.Line($"call :__ply_f64_round \"!_rd_v!\" \"{rMode}\"");
            this.EmitFloatResultFromF64(intrinsic.Type == IrType.F32, slot);
            return true;
          case IrIntrinsicOp.RoundDigits:
            this._owner.RequireHelper("f64_rdig");
            var isF32 = intrinsic.Type == IrType.F32;
            this.EmitFloatArgAsF64(isF32, slot + 1, "_dg_v");
            this.EmitSlotToVar(slot + 2, "_dg_d");
            this.EmitSlotToVar(slot + 3, "_dg_m");
            this.Line($"call :__ply_f64_rdig \"!_dg_v!\" \"!_dg_d!\" \"!_dg_m!\" \"{(isF32 ? "6" : "15")}\"");
            this.EmitCheckUnwind();
            this.EmitFloatResultFromF64(isF32, slot);
            return true;
          case IrIntrinsicOp.ToInt32:
          case IrIntrinsicOp.ToUint32:
            this._owner.RequireHelper("f64_to_ecma32");
            this.EmitSlotToVar(slot + 1, "_e32_v");
            this.Line("call :__ply_f64_to_ecma32 \"!_e32_v!\"");
            this.EmitVarToSlot("_RET", slot);
            return true;
          case IrIntrinsicOp.FormatDotNet when intrinsic.Arguments[0].Type.IsFloat:
          case IrIntrinsicOp.FormatEcma when intrinsic.Arguments[0].Type.IsFloat:
            this._owner.RequireHelper("f64_fmt");
            this.EmitFloatArgAsF64(intrinsic.Arguments[0].Type == IrType.F32, slot + 1, "_ff_v");
            var fmtKind = intrinsic.Op == IrIntrinsicOp.FormatEcma ? "1" : "0";
            this.Line($"call :__ply_f64_fmt \"!_ff_v!\" \"{fmtKind}\" \"-1\" \"46\"");
            this.EmitVarToSlot("_RET", slot);
            return true;
          case IrIntrinsicOp.FixedDotNet:
          case IrIntrinsicOp.FixedEcma:
            this._owner.RequireHelper("f64_fmt");
            this.EmitSlotToVar(slot + 1, "_ff_v");
            this.EmitSlotToVar(slot + 2, "_ff_d");
            var fixKind = intrinsic.Op == IrIntrinsicOp.FixedEcma ? "3" : "2";
            this.Line($"call :__ply_f64_fmt \"!_ff_v!\" \"{fixKind}\" \"!_ff_d!\" \"46\"");
            this.EmitVarToSlot("_RET", slot);
            return true;
          case IrIntrinsicOp.FormatVisualBasic:
            this._owner.RequireHelper("f64_fmt");
            this.EmitFloatArgAsF64(intrinsic.Arguments[0].Type == IrType.F32, slot + 1, "_ff_v");
            this.EmitSlotToVar(slot + 2, "_ff_sep");
            this.Line("call :__ply_f64_fmt \"!_ff_v!\" \"4\" \"-1\" \"!_ff_sep!\"");
            this.EmitVarToSlot("_RET", slot);
            return true;
          case IrIntrinsicOp.ParseDotNet when intrinsic.Type.IsFloat:
            this._owner.RequireHelper("f64_parse");
            this.EmitSlotToVar(slot + 1, "_fp_h");
            this.Line("call :__ply_f64_parse \"!_fp_h!\" \"0\"");
            this.EmitCheckUnwind();
            this.EmitFloatResultFromF64(intrinsic.Type == IrType.F32, slot);
            return true;
          case IrIntrinsicOp.ParseNumberEcma:
          case IrIntrinsicOp.ParseFloatEcma:
            this._owner.RequireHelper("f64_parse");
            this.EmitSlotToVar(slot + 1, "_fp_h");
            var pMode = intrinsic.Op == IrIntrinsicOp.ParseNumberEcma ? "1" : "2";
            this.Line($"call :__ply_f64_parse \"!_fp_h!\" \"{pMode}\"");
            this.EmitVarToSlot("_RET", slot);
            return true;
          case IrIntrinsicOp.ParseIntEcma:
            this._owner.RequireHelper("parse_int_ecma");
            this.EmitSlotToVar(slot + 1, "_pie_h");
            if (intrinsic.Arguments.Count == 2)
              this.EmitSlotToVar(slot + 2, "_pie_r");
            else
              this.Line("set \"_pie_r=0\"");
            this.Line("call :__ply_parse_int_ecma \"!_pie_h!\" \"!_pie_r!\"");
            this.EmitVarToSlot("_RET", slot);
            return true;
          default:
            return false;
        }
      }

      private void EmitFloatArgAsF64(bool isSingle, int argSlot, string dstVar) {
        this.EmitSlotToVar(argSlot, dstVar);
        if (isSingle) {
          this._owner.RequireHelper("f32_conv");
          this.Line($"call :__ply_f32_to_f64 \"!{dstVar}!\"");
          this.Line($"set \"{dstVar}=!_RET!\"");
        }
      }

      private void EmitFloatClassify(IrIntrinsicOp op, bool isSingle, int slot) {
        this._owner.RequireHelper("f64_class");
        this.EmitFloatArgAsF64(isSingle, slot + 1, "_cl_v");
        var kind = op switch {
          IrIntrinsicOp.IsNaN => "0",
          IrIntrinsicOp.IsInfinity => "1",
          IrIntrinsicOp.IsFinite => "2",
          IrIntrinsicOp.IsNegative => "3",
          IrIntrinsicOp.IsNormal => "4",
          IrIntrinsicOp.IsSubnormal => "5",
          _ => "6"
        };
        this.Line($"call :__ply_f64_class \"!_cl_v!\" \"{kind}\"");
        this.EmitVarToSlot("_RET", slot);
      }

      private void EmitFloatMinMax(bool isMin, bool isSingle, int slot) {
        this._owner.RequireHelper("f64_minmax");
        this.EmitFloatArgAsF64(isSingle, slot + 1, "_fm_a");
        this.EmitFloatArgAsF64(isSingle, slot + 2, "_fm_b");
        this.Line($"call :__ply_f64_minmax \"!_fm_a!\" \"!_fm_b!\" \"{(isMin ? "0" : "1")}\"");
        this.EmitFloatResultFromF64(isSingle, slot);
      }

      private void EmitFloatSign(bool isSingle, int slot) {
        this._owner.RequireHelper("f64_cmp");
        this.EmitFloatArgAsF64(isSingle, slot + 1, "_fs_v");
        this.Line("call :__ply_f64_cmp \"!_fs_v!\" \"0:0\"");
        var ok = this._owner.NewLabel("_fsg_ok");
        this.Line($"if not \"!_RET!\"==\"2\" goto :{ok}");
        this.EmitTrap(IrExceptionClass.ArithmeticException, "InvalidOperation");
        this.Mark(ok);
        this.EmitVarToSlot("_RET", slot);
      }

      private void EmitFloatClamp(bool isSingle, int slot) {
        this._owner.RequireHelper("f64_cmp");
        this.EmitFloatArgAsF64(isSingle, slot + 1, "_fc_v");
        this.EmitFloatArgAsF64(isSingle, slot + 2, "_fc_lo");
        this.EmitFloatArgAsF64(isSingle, slot + 3, "_fc_hi");
        this.Line("call :__ply_f64_cmp \"!_fc_lo!\" \"!_fc_hi!\"");
        var ok = this._owner.NewLabel("_fcl_ok");
        this.Line($"if not \"!_RET!\"==\"1\" goto :{ok}");
        this.EmitTrap(IrExceptionClass.ArithmeticException, "InvalidOperation");
        this.Mark(ok);
        this.Line("call :__ply_f64_cmp \"!_fc_v!\" \"!_fc_lo!\"");
        this.Line("if \"!_RET!\"==\"-1\" set \"_fc_v=!_fc_lo!\"");
        this.Line("call :__ply_f64_cmp \"!_fc_v!\" \"!_fc_hi!\"");
        this.Line("if \"!_RET!\"==\"1\" set \"_fc_v=!_fc_hi!\"");
        this.Line("set \"_RET=!_fc_v!\"");
        this.EmitFloatResultFromF64(isSingle, slot);
      }

    }

    private void ExpandFloatHelperDependencies(Action<string, string[]> dep) {
      dep("f32_conv", ["shl64", "ushr64"]);
      dep("f64_add", ["add64", "sub64", "shl64", "ushr64", "cmp_u64"]);
      dep("f64_mul", ["add64", "mul64", "shl64", "ushr64"]);
      dep("f64_div", ["add64", "sub64", "shl64", "ushr64", "cmp_u64"]);
      dep("f64_rem", ["f64_div", "f64_round", "f64_mul", "f64_add"]);
      dep("f64_sqrt", ["add64", "sub64", "shl64", "ushr64", "cmp_u64"]);
      dep("f64_round", ["add64", "sub64", "shl64", "ushr64", "bit64"]);
      dep("f64_rdig", ["f64_mul", "f64_div", "f64_round", "trap"]);
      dep("f64_cmp", ["cmp_u32"]);
      dep("f64_class", ["f64_round", "f64_cmp"]);
      dep("f64_minmax", ["f64_cmp"]);
      dep("int_to_f64", ["neg64", "shl64", "ushr64", "add64"]);
      dep("f64_to_int", ["f64_round", "shl64", "ushr64", "neg64", "cmp_u64", "trap"]);
      dep("f64_to_ecma32", ["f64_round", "shl64", "ushr64"]);
      dep("f64_fmt", ["f64_round", "f64_mul", "f64_div", "f64_add", "f64_cmp", "f64_to_int", "fmt_u64", "fromcode"]);
      dep("f64_parse", ["strlen", "strcode", "f64_mul", "f64_div", "f64_add", "int_to_f64", "trap"]);
      dep("parse_int_ecma", ["strlen", "strcode", "f64_mul", "f64_add", "int_to_f64"]);
    }

    private void EmitFloatHelpers(List<string> lines) {
      if (this._usedHelpers.Contains("parse_int_ecma")) {
        lines.Add(":__ply_parse_int_ecma");
        lines.Add("set \"_pe_h=%~1\" & set /a \"_pe_rad=%~2\"");
        lines.Add("call :__ply_strlen \"!_pe_h!\" & set /a \"_pe_st=0, _pe_en=_RET\"");
        lines.Add(":_pe_tl");
        lines.Add("if !_pe_st! GEQ !_pe_en! (set \"_RET=2146959360:0\" & goto :eof)");
        lines.Add("call :__ply_strcode \"!_pe_h!\" \"!_pe_st!\"");
        lines.Add("if !_RET! EQU 32 (set /a \"_pe_st+=1\" & goto :_pe_tl)");
        lines.Add("if !_RET! GEQ 9 if !_RET! LEQ 13 (set /a \"_pe_st+=1\" & goto :_pe_tl)");
        lines.Add("set \"_pe_neg=0\"");
        lines.Add("if !_RET! EQU 45 (set \"_pe_neg=1\" & set /a \"_pe_st+=1\") else if !_RET! EQU 43 (set /a \"_pe_st+=1\")");
        lines.Add("if !_pe_rad! EQU 0 set /a \"_pe_rad=10\"");
        lines.Add("if !_pe_rad! LSS 2 (set \"_RET=2146959360:0\" & goto :eof)");
        lines.Add("if !_pe_rad! GTR 36 (set \"_RET=2146959360:0\" & goto :eof)");
        lines.Add("call :__ply_i64_to_f64 \"0:!_pe_rad!\" \"0\" & set \"_pe_rf=!_RET!\"");
        lines.Add("set \"_pe_acc=0:0\" & set /a \"_pe_any=0, _pe_i=_pe_st\"");
        lines.Add(":_pe_lp");
        lines.Add("if !_pe_i! GEQ !_pe_en! goto :_pe_dn");
        lines.Add("call :__ply_strcode \"!_pe_h!\" \"!_pe_i!\" & set /a \"_pe_c=_RET, _pe_d=-1\"");
        lines.Add("if !_pe_c! GEQ 48 if !_pe_c! LEQ 57 set /a \"_pe_d=_pe_c-48\"");
        lines.Add("if !_pe_c! GEQ 65 if !_pe_c! LEQ 90 set /a \"_pe_d=_pe_c-55\"");
        lines.Add("if !_pe_c! GEQ 97 if !_pe_c! LEQ 122 set /a \"_pe_d=_pe_c-87\"");
        lines.Add("if !_pe_d! LSS 0 goto :_pe_dn");
        lines.Add("if !_pe_d! GEQ !_pe_rad! goto :_pe_dn");
        lines.Add("set /a \"_pe_any=1, _pe_i+=1\"");
        lines.Add("call :__ply_f64_mul \"!_pe_acc!\" \"!_pe_rf!\" & set \"_pe_acc=!_RET!\"");
        lines.Add("call :__ply_i64_to_f64 \"0:!_pe_d!\" \"0\"");
        lines.Add("call :__ply_f64_add \"!_pe_acc!\" \"!_RET!\" & set \"_pe_acc=!_RET!\"");
        lines.Add("goto :_pe_lp");
        lines.Add(":_pe_dn");
        lines.Add("if !_pe_any! EQU 0 (set \"_RET=2146959360:0\" & goto :eof)");
        lines.Add("if \"!_pe_neg!\"==\"1\" for /f \"tokens=1,2 delims=:\" %%A in (\"!_pe_acc!\") do (set \"_nh=%%A\" & set /a \"_nh^=(-2147483647-1)\" & set \"_pe_acc=!_nh!:%%B\")");
        lines.Add("set \"_RET=!_pe_acc!\" & goto :eof");
      }

      if (this._usedHelpers.Contains("f64_parse")) {
        lines.Add(":__ply_f64_parse");
        lines.Add("set \"_fp_h=%~1\" & set /a \"_fp_m=%~2\"");
        lines.Add($"if \"!_fp_h!\"==\"{_nullToken}\" (if !_fp_m! EQU 0 (call :__ply_trap {this._classIds[IrExceptionClass.FormatException]} \"PLY_BATCH_TRAP=InvalidFormat\" & goto :eof) else (set \"_RET=2146959360:0\" & goto :eof))");
        lines.Add("call :__ply_strlen \"!_fp_h!\" & set /a \"_fp_st=0, _fp_en=_RET\"");
        lines.Add(":_fp_tl");
        lines.Add("if !_fp_st! GEQ !_fp_en! goto :_fp_empty");
        lines.Add("call :__ply_strcode \"!_fp_h!\" \"!_fp_st!\"");
        lines.Add("if !_RET! EQU 32 (set /a \"_fp_st+=1\" & goto :_fp_tl)");
        lines.Add("if !_RET! GEQ 9 if !_RET! LEQ 13 (set /a \"_fp_st+=1\" & goto :_fp_tl)");
        lines.Add(":_fp_tr");
        lines.Add("set /a \"_fp_p=_fp_en-1\" & call :__ply_strcode \"!_fp_h!\" \"!_fp_p!\"");
        lines.Add("if !_RET! EQU 32 (set /a \"_fp_en-=1\" & goto :_fp_tr)");
        lines.Add("if !_RET! GEQ 9 if !_RET! LEQ 13 (set /a \"_fp_en-=1\" & goto :_fp_tr)");
        lines.Add("set \"_fp_neg=0\"");
        lines.Add("call :__ply_strcode \"!_fp_h!\" \"!_fp_st!\"");
        lines.Add("if !_RET! EQU 45 (set \"_fp_neg=1\" & set /a \"_fp_st+=1\") else if !_RET! EQU 43 (set /a \"_fp_st+=1\")");
        lines.Add("if !_fp_st! GEQ !_fp_en! goto :_fp_bad");
        lines.Add("set \"_fp_acc=0:0\" & set /a \"_fp_any=0, _fp_dot=0, _fp_frac=0, _fp_i=_fp_st\"");
        lines.Add(":_fp_lp");
        lines.Add("if !_fp_i! GEQ !_fp_en! goto :_fp_exp");
        lines.Add("call :__ply_strcode \"!_fp_h!\" \"!_fp_i!\"");
        lines.Add("if !_RET! EQU 46 (if !_fp_dot! EQU 1 (goto :_fp_stop) else (set /a \"_fp_dot=1, _fp_i+=1\" & goto :_fp_lp))");
        lines.Add("if !_RET! EQU 101 goto :_fp_expp");
        lines.Add("if !_RET! EQU 69 goto :_fp_expp");
        lines.Add("set /a \"_fp_d=_RET-48\"");
        lines.Add("if !_fp_d! LSS 0 goto :_fp_stop");
        lines.Add("if !_fp_d! GTR 9 goto :_fp_stop");
        lines.Add("set /a \"_fp_any=1, _fp_i+=1\"");
        lines.Add("if !_fp_dot! EQU 1 set /a \"_fp_frac+=1\"");
        lines.Add("call :__ply_f64_mul \"!_fp_acc!\" \"1076101120:0\" & set \"_fp_acc=!_RET!\"");
        lines.Add("call :__ply_i64_to_f64 \"0:!_fp_d!\" \"0\"");
        lines.Add("call :__ply_f64_add \"!_fp_acc!\" \"!_RET!\" & set \"_fp_acc=!_RET!\"");
        lines.Add("goto :_fp_lp");
        lines.Add(":_fp_expp");
        lines.Add("if !_fp_any! EQU 0 goto :_fp_bad");
        lines.Add("set /a \"_fp_i+=1, _fp_eneg=0, _fp_ev=0, _fp_eany=0\"");
        lines.Add("if !_fp_i! LSS !_fp_en! (call :__ply_strcode \"!_fp_h!\" \"!_fp_i!\" & if !_RET! EQU 45 (set /a \"_fp_eneg=1, _fp_i+=1\") else if !_RET! EQU 43 (set /a \"_fp_i+=1\"))");
        lines.Add(":_fp_elp");
        lines.Add("if !_fp_i! GEQ !_fp_en! goto :_fp_edone");
        lines.Add("call :__ply_strcode \"!_fp_h!\" \"!_fp_i!\" & set /a \"_fp_d=_RET-48\"");
        lines.Add("if !_fp_d! LSS 0 goto :_fp_edone");
        lines.Add("if !_fp_d! GTR 9 goto :_fp_edone");
        lines.Add("set /a \"_fp_ev=_fp_ev*10+_fp_d, _fp_eany=1, _fp_i+=1\" & goto :_fp_elp");
        lines.Add(":_fp_edone");
        lines.Add("if !_fp_eany! EQU 0 goto :_fp_bad");
        lines.Add("if !_fp_eneg! EQU 1 set /a \"_fp_ev=-_fp_ev\"");
        lines.Add("set /a \"_fp_frac-=_fp_ev\"");
        lines.Add(":_fp_stop");
        lines.Add("if !_fp_i! LSS !_fp_en! if !_fp_m! LSS 2 goto :_fp_bad");
        lines.Add(":_fp_exp");
        lines.Add("if !_fp_any! EQU 0 goto :_fp_bad");
        lines.Add("if !_fp_frac! GTR 0 for /l %%K in (1,1,!_fp_frac!) do (call :__ply_f64_div \"!_fp_acc!\" \"1076101120:0\" & set \"_fp_acc=!_RET!\")");
        lines.Add("if !_fp_frac! LSS 0 (set /a \"_fp_pos=-_fp_frac\" & for /l %%K in (1,1,!_fp_pos!) do (call :__ply_f64_mul \"!_fp_acc!\" \"1076101120:0\" & set \"_fp_acc=!_RET!\"))");
        lines.Add("if \"!_fp_neg!\"==\"1\" for /f \"tokens=1,2 delims=:\" %%A in (\"!_fp_acc!\") do (set \"_nh=%%A\" & set /a \"_nh^=(-2147483647-1)\" & set \"_fp_acc=!_nh!:%%B\")");
        lines.Add("set \"_RET=!_fp_acc!\" & goto :eof");
        lines.Add(":_fp_empty");
        lines.Add("if !_fp_m! EQU 1 (set \"_RET=0:0\" & goto :eof)");
        lines.Add(":_fp_bad");
        lines.Add($"if !_fp_m! EQU 0 (call :__ply_trap {this._classIds[IrExceptionClass.FormatException]} \"PLY_BATCH_TRAP=InvalidFormat\" & goto :eof)");
        lines.Add("set \"_RET=2146959360:0\" & goto :eof");
      }

      if (this._usedHelpers.Contains("f64_fmt")) {
        lines.Add(":__ply_f64_fmt");
        lines.Add("set \"_ff_v=%~1\" & set /a \"_ff_k=%~2, _ff_d=%~3, _ff_sep=%~4\"");
        lines.Add("for /f \"tokens=1,2 delims=:\" %%A in (\"!_ff_v!\") do (set \"_ff_h=%%A\" & set \"_ff_l=%%B\" & set /a \"_ff_s=(_ff_h>>31)&1, _ff_e=(_ff_h>>20)&2047, _ff_mh=_ff_h&1048575\")");
        lines.Add("if !_ff_e! EQU 2047 (");
        lines.Add("  set /a \"_HID+=1\"");
        lines.Add("  if !_ff_mh! NEQ 0 (set \"_S_s!_HID!=NaN\") else if !_ff_l! NEQ 0 (set \"_S_s!_HID!=NaN\") else if !_ff_s! EQU 1 (set \"_S_s!_HID!=-Infinity\") else (set \"_S_s!_HID!=Infinity\")");
        lines.Add("  set \"_RET=s!_HID!\" & goto :eof");
        lines.Add(")");
        lines.Add("call :__ply_fromcode \"!_ff_sep!\" & for %%H in (!_RET!) do set \"_ff_pt=!_S_%%H!\"");
        lines.Add("set \"_ff_neg=\"");
        lines.Add("set /a \"_ff_ah=_ff_h&2147483647\"");
        lines.Add("if !_ff_ah! EQU 0 if !_ff_l! EQU 0 (");
        lines.Add("  if !_ff_s! EQU 1 if !_ff_k! EQU 0 set \"_ff_neg=-\"");
        lines.Add("  if !_ff_s! EQU 1 if !_ff_k! EQU 2 set \"_ff_neg=-\"");
        lines.Add("  set \"_ff_out=!_ff_neg!0\"");
        lines.Add("  if !_ff_k! GEQ 2 if !_ff_k! LEQ 3 if !_ff_d! GTR 0 (set \"_ff_out=!_ff_neg!0!_ff_pt!\" & for /l %%I in (1,1,!_ff_d!) do set \"_ff_out=!_ff_out!0\")");
        lines.Add("  set /a \"_HID+=1\" & set \"_S_s!_HID!=!_ff_out!\" & set \"_RET=s!_HID!\" & goto :eof");
        lines.Add(")");
        lines.Add("if !_ff_s! EQU 1 set \"_ff_neg=-\"");
        lines.Add("set \"_ff_abs=!_ff_ah!:!_ff_l!\"");
        lines.Add("set /a \"_ff_nd=6\"");
        lines.Add("if !_ff_k! GEQ 2 if !_ff_k! LEQ 3 set /a \"_ff_nd=_ff_d\"");
        lines.Add("call :__ply_f64_round \"!_ff_abs!\" \"0\" & set \"_ff_int=!_RET!\"");
        lines.Add("call :__ply_f64_to_int \"!_ff_int!\" \"64\" \"0\" \"1\" \"0\" & call :__ply_fmt_u64 \"!_RET!\" & set \"_ff_is=!_RET!\"");
        lines.Add("for /f \"tokens=1,2 delims=:\" %%A in (\"!_ff_int!\") do (set \"_nh=%%A\" & set /a \"_nh^=(-2147483647-1)\" & set \"_ff_ni=!_nh!:%%B\")");
        lines.Add("call :__ply_f64_add \"!_ff_abs!\" \"!_ff_ni!\" & set \"_ff_fr=!_RET!\"");
        lines.Add("set \"_ff_fs=\"");
        lines.Add("if !_ff_nd! GTR 0 for /l %%I in (1,1,!_ff_nd!) do (");
        lines.Add("  call :__ply_f64_mul \"!_ff_fr!\" \"1076101120:0\" & set \"_ff_fr=!_RET!\"");
        lines.Add("  call :__ply_f64_round \"!_ff_fr!\" \"0\" & set \"_ff_df=!_RET!\"");
        lines.Add("  call :__ply_f64_to_int \"!_ff_df!\" \"32\" \"1\" \"0\" \"0\" & set \"_ff_fs=!_ff_fs!!_RET!\"");
        lines.Add("  for /f \"tokens=1,2 delims=:\" %%A in (\"!_ff_df!\") do (set \"_nh=%%A\" & set /a \"_nh^=(-2147483647-1)\" & set \"_ff_ndf=!_nh!:%%B\")");
        lines.Add("  call :__ply_f64_add \"!_ff_fr!\" \"!_ff_ndf!\" & set \"_ff_fr=!_RET!\"");
        lines.Add(")");
        lines.Add("if !_ff_k! GEQ 2 if !_ff_k! LEQ 3 goto :_ff_nz");
        lines.Add(":_ff_tz");
        lines.Add("if defined _ff_fs if \"!_ff_fs:~-1!\"==\"0\" (set \"_ff_fs=!_ff_fs:~0,-1!\" & goto :_ff_tz)");
        lines.Add(":_ff_nz");
        lines.Add("if defined _ff_fs (set \"_ff_out=!_ff_neg!!_ff_is!!_ff_pt!!_ff_fs!\") else (set \"_ff_out=!_ff_neg!!_ff_is!\")");
        lines.Add("set /a \"_HID+=1\" & set \"_S_s!_HID!=!_ff_out!\" & set \"_RET=s!_HID!\"");
        lines.Add("goto :eof");
      }

      if (this._usedHelpers.Contains("f64_rdig")) {
        lines.Add(":__ply_f64_rdig");
        lines.Add("set \"_dg_v=%~1\" & set /a \"_dg_n=%~2, _dg_m=%~3, _dg_max=%~4\"");
        lines.Add($"if !_dg_n! LSS 0 (call :__ply_trap {this._classIds[IrExceptionClass.ArgumentOutOfRangeException]} \"PLY_BATCH_TRAP=ArgumentOutOfRange\" & goto :eof)");
        lines.Add($"if !_dg_n! GTR !_dg_max! (call :__ply_trap {this._classIds[IrExceptionClass.ArgumentOutOfRangeException]} \"PLY_BATCH_TRAP=ArgumentOutOfRange\" & goto :eof)");
        lines.Add("set \"_dg_p=1072693248:0\"");
        lines.Add("if !_dg_n! GTR 0 for /l %%I in (1,1,!_dg_n!) do (call :__ply_f64_mul \"!_dg_p!\" \"1076101120:0\" & set \"_dg_p=!_RET!\")");
        lines.Add("call :__ply_f64_mul \"!_dg_v!\" \"!_dg_p!\"");
        lines.Add("set \"_rm=3\"");
        lines.Add("if !_dg_m! EQU 1 set \"_rm=4\"");
        lines.Add("if !_dg_m! EQU 2 set \"_rm=0\"");
        lines.Add("if !_dg_m! EQU 3 set \"_rm=1\"");
        lines.Add("if !_dg_m! EQU 4 set \"_rm=2\"");
        lines.Add("call :__ply_f64_round \"!_RET!\" \"!_rm!\"");
        lines.Add("call :__ply_f64_div \"!_RET!\" \"!_dg_p!\"");
        lines.Add("goto :eof");
      }

      if (this._usedHelpers.Contains("f64_to_ecma32")) {
        lines.Add(":__ply_f64_to_ecma32");
        lines.Add("setlocal EnableExtensions EnableDelayedExpansion");
        lines.Add("for /f \"tokens=1,2 delims=:\" %%A in (\"%~1\") do (set \"_h=%%A\" & set \"_l=%%B\" & set /a \"_s=(_h>>31)&1, _e=(_h>>20)&2047, _mh=_h&1048575\")");
        lines.Add("if !_e! EQU 2047 (set \"_RET=0\" & goto :_e32_out)");
        lines.Add("set /a \"_ue=_e-1023\"");
        lines.Add("if !_ue! LSS 0 (set \"_RET=0\" & goto :_e32_out)");
        lines.Add("if !_ue! GEQ 84 (set \"_RET=0\" & goto :_e32_out)");
        lines.Add("set /a \"_mh|=1048576\"");
        lines.Add("if !_ue! LEQ 52 (set /a \"_shf=52-_ue\" & call :__ply_ushr64 \"!_mh!:!_l!\" \"!_shf!\") else (set /a \"_shf=_ue-52\" & call :__ply_shl64 \"!_mh!:!_l!\" \"!_shf!\")");
        lines.Add("for /f \"tokens=2 delims=:\" %%B in (\"!_RET!\") do set \"_r=%%B\"");
        lines.Add("if !_s! EQU 1 set /a \"_r=-_r\"");
        lines.Add("set \"_RET=!_r!\"");
        lines.Add(":_e32_out");
        lines.Add("(endlocal & set \"_RET=%_RET%\")");
        lines.Add("goto :eof");
      }

      if (this._usedHelpers.Contains("f64_to_int")) {
        lines.Add(":__ply_f64_to_int");
        lines.Add("set \"_fi_v=%~1\" & set /a \"_fi_bits=%~2, _fi_sg=%~3, _fi_lng=%~4, _fi_m=%~5\"");
        lines.Add("for /f \"tokens=1,2 delims=:\" %%A in (\"!_fi_v!\") do (set \"_fi_h=%%A\" & set \"_fi_l=%%B\" & set /a \"_fi_s=(_fi_h>>31)&1, _fi_e=(_fi_h>>20)&2047, _fi_mh=_fi_h&1048575\")");
        lines.Add("if !_fi_e! EQU 2047 (");
        lines.Add($"  if !_fi_m! EQU 1 (call :__ply_trap {this._classIds[IrExceptionClass.OverflowException]} \"PLY_BATCH_TRAP=IntegerOverflow\" & goto :eof)");
        lines.Add("  if !_fi_mh! NEQ 0 (if !_fi_lng! EQU 1 (set \"_RET=0:0\" & goto :eof) else (set \"_RET=0\" & goto :eof))");
        lines.Add("  if !_fi_l! NEQ 0 (if !_fi_lng! EQU 1 (set \"_RET=0:0\" & goto :eof) else (set \"_RET=0\" & goto :eof))");
        lines.Add("  goto :_f2i_sat");
        lines.Add(")");
        lines.Add("set /a \"_fi_ue=_fi_e-1023\"");
        lines.Add("if !_fi_ue! LSS 0 (if !_fi_lng! EQU 1 (set \"_RET=0:0\" & goto :eof) else (set \"_RET=0\" & goto :eof))");
        lines.Add("if !_fi_ue! GEQ 64 goto :_f2i_ov");
        lines.Add("set /a \"_fi_mh|=1048576\"");
        lines.Add("if !_fi_ue! LEQ 52 (set /a \"_shf=52-_fi_ue\" & call :__ply_ushr64 \"!_fi_mh!:!_fi_l!\" \"!_shf!\" & set \"_fi_u=!_RET!\") else (set /a \"_shf=_fi_ue-52\" & call :__ply_shl64 \"!_fi_mh!:!_fi_l!\" \"!_shf!\" & set \"_fi_u=!_RET!\")");
        lines.Add("if !_fi_sg! EQU 0 if !_fi_s! EQU 1 if not \"!_fi_u!\"==\"0:0\" goto :_f2i_ov");
        lines.Add("if !_fi_lng! EQU 1 (");
        lines.Add("  if !_fi_sg! EQU 1 (");
        lines.Add("    if !_fi_s! EQU 1 (");
        lines.Add("      call :__ply_cmp_u64 \"!_fi_u!\" \"-2147483648:0\"");
        lines.Add("      if !_RET! GTR 0 goto :_f2i_ov");
        lines.Add("      call :__ply_neg64 \"!_fi_u!\"");
        lines.Add("      set \"_fi_u=!_RET!\"");
        lines.Add("    ) else (");
        lines.Add("      call :__ply_cmp_u64 \"!_fi_u!\" \"2147483647:-1\"");
        lines.Add("      if !_RET! GTR 0 goto :_f2i_ov");
        lines.Add("    )");
        lines.Add("  )");
        lines.Add("  set \"_RET=!_fi_u!\" & goto :eof");
        lines.Add(")");
        lines.Add("for /f \"tokens=1,2 delims=:\" %%A in (\"!_fi_u!\") do (set \"_fi_uh=%%A\" & set \"_fi_ul=%%B\")");
        lines.Add("if !_fi_uh! NEQ 0 goto :_f2i_ov");
        lines.Add("if !_fi_bits! EQU 32 if !_fi_sg! EQU 0 (set \"_RET=!_fi_ul!\" & goto :eof)");
        lines.Add("if !_fi_bits! EQU 32 (");
        lines.Add("  if !_fi_s! EQU 1 if \"!_fi_ul!\"==\"-2147483648\" (set \"_RET=-2147483648\" & goto :eof)");
        lines.Add("  set /a \"_bs=(_fi_ul>>31)&1\"");
        lines.Add("  if !_bs! NEQ 0 goto :_f2i_ov");
        lines.Add("  if !_fi_s! EQU 1 set /a \"_fi_ul=-_fi_ul\"");
        lines.Add("  set \"_RET=!_fi_ul!\" & goto :eof");
        lines.Add(")");
        lines.Add("set /a \"_bs=(_fi_ul>>31)&1\" & if !_bs! NEQ 0 goto :_f2i_ov");
        lines.Add("if !_fi_bits! EQU 8 if !_fi_sg! EQU 0 if !_fi_ul! GTR 255 goto :_f2i_ov");
        lines.Add("if !_fi_bits! EQU 8 if !_fi_sg! EQU 1 (if !_fi_s! EQU 1 (if !_fi_ul! GTR 128 goto :_f2i_ov) else if !_fi_ul! GTR 127 goto :_f2i_ov)");
        lines.Add("if !_fi_bits! EQU 16 if !_fi_sg! EQU 0 if !_fi_ul! GTR 65535 goto :_f2i_ov");
        lines.Add("if !_fi_bits! EQU 16 if !_fi_sg! EQU 1 (if !_fi_s! EQU 1 (if !_fi_ul! GTR 32768 goto :_f2i_ov) else if !_fi_ul! GTR 32767 goto :_f2i_ov)");
        lines.Add("if !_fi_s! EQU 1 set /a \"_fi_ul=-_fi_ul\"");
        lines.Add("set \"_RET=!_fi_ul!\" & goto :eof");
        lines.Add(":_f2i_ov");
        lines.Add($"if !_fi_m! EQU 1 (call :__ply_trap {this._classIds[IrExceptionClass.OverflowException]} \"PLY_BATCH_TRAP=IntegerOverflow\" & goto :eof)");
        lines.Add(":_f2i_sat");
        lines.Add("if !_fi_lng! EQU 1 (");
        lines.Add("  if !_fi_sg! EQU 0 (if !_fi_s! EQU 1 (set \"_RET=0:0\") else (set \"_RET=-1:-1\")) else (if !_fi_s! EQU 1 (set \"_RET=-2147483648:0\") else (set \"_RET=2147483647:-1\"))");
        lines.Add("  goto :eof");
        lines.Add(")");
        lines.Add("if !_fi_sg! EQU 0 (");
        lines.Add("  if !_fi_s! EQU 1 (set \"_RET=0\") else if !_fi_bits! EQU 8 (set \"_RET=255\") else if !_fi_bits! EQU 16 (set \"_RET=65535\") else (set \"_RET=-1\")");
        lines.Add("  goto :eof");
        lines.Add(")");
        lines.Add("if !_fi_bits! EQU 8 (if !_fi_s! EQU 1 (set \"_RET=-128\") else (set \"_RET=127\")) else if !_fi_bits! EQU 16 (if !_fi_s! EQU 1 (set \"_RET=-32768\") else (set \"_RET=32767\")) else (if !_fi_s! EQU 1 (set \"_RET=-2147483648\") else (set \"_RET=2147483647\"))");
        lines.Add("goto :eof");
      }

      if (this._usedHelpers.Contains("f64_rem")) {
        lines.Add(":__ply_f64_rem");
        lines.Add("set \"_frem_a=%~1\" & set \"_frem_b=%~2\"");
        lines.Add("call :__ply_f64_div \"!_frem_a!\" \"!_frem_b!\"");
        lines.Add("call :__ply_f64_round \"!_RET!\" \"0\"");
        lines.Add("call :__ply_f64_mul \"!_RET!\" \"!_frem_b!\"");
        lines.Add("for /f \"tokens=1,2 delims=:\" %%A in (\"!_RET!\") do (set \"_frem_nh=%%A\" & set /a \"_frem_nh^=(-2147483647-1)\" & set \"_frem_neg=!_frem_nh!:%%B\")");
        lines.Add("call :__ply_f64_add \"!_frem_a!\" \"!_frem_neg!\"");
        lines.Add("goto :eof");
      }

      if (this._usedHelpers.Contains("f64_class")) {
        lines.Add(":__ply_f64_class");
        lines.Add("setlocal EnableExtensions EnableDelayedExpansion");
        lines.Add("for /f \"tokens=1,2 delims=:\" %%A in (\"%~1\") do (set \"_h=%%A\" & set \"_l=%%B\")");
        lines.Add("set /a \"_k=%~2, _s=(_h>>31)&1, _e=(_h>>20)&2047, _m=_h&1048575\"");
        lines.Add("set \"_nz=0\" & if !_m! NEQ 0 (set \"_nz=1\") else if !_l! NEQ 0 (set \"_nz=1\")");
        lines.Add("if !_k! EQU 0 (");
        lines.Add("  if !_e! EQU 2047 (set \"_RET=!_nz!\") else (set \"_RET=0\")");
        lines.Add("  goto :_fcl_out");
        lines.Add(")");
        lines.Add("if !_k! EQU 1 (");
        lines.Add("  set \"_RET=0\"");
        lines.Add("  if !_e! EQU 2047 if \"!_nz!\"==\"0\" set \"_RET=1\"");
        lines.Add("  goto :_fcl_out");
        lines.Add(")");
        lines.Add("if !_k! EQU 2 (");
        lines.Add("  if !_e! LSS 2047 (set \"_RET=1\") else (set \"_RET=0\")");
        lines.Add("  goto :_fcl_out");
        lines.Add(")");
        lines.Add("if !_k! EQU 3 (set \"_RET=!_s!\" & goto :_fcl_out)");
        lines.Add("if !_k! EQU 4 (");
        lines.Add("  set \"_RET=0\"");
        lines.Add("  if !_e! GTR 0 if !_e! LSS 2047 set \"_RET=1\"");
        lines.Add("  goto :_fcl_out");
        lines.Add(")");
        lines.Add("if !_k! EQU 5 (");
        lines.Add("  if !_e! EQU 0 (set \"_RET=!_nz!\") else (set \"_RET=0\")");
        lines.Add("  goto :_fcl_out");
        lines.Add(")");
        lines.Add("if !_e! EQU 2047 (set \"_RET=0\" & goto :_fcl_out)");
        lines.Add("call :__ply_f64_round \"%~1\" \"0\"");
        lines.Add("call :__ply_f64_cmp \"%~1\" \"!_RET!\"");
        lines.Add("if \"!_RET!\"==\"0\" (set \"_RET=1\") else (set \"_RET=0\")");
        lines.Add(":_fcl_out");
        lines.Add("(endlocal & set \"_RET=%_RET%\")");
        lines.Add("goto :eof");
      }

      if (this._usedHelpers.Contains("f64_minmax")) {
        lines.Add(":__ply_f64_minmax");
        lines.Add("setlocal EnableExtensions EnableDelayedExpansion");
        lines.Add("set \"_a=%~1\" & set \"_b=%~2\" & set /a \"_m=%~3\"");
        lines.Add("call :__ply_f64_cmp \"!_a!\" \"!_b!\"");
        lines.Add("if \"!_RET!\"==\"2\" (set \"_RET=2146959360:0\" & goto :_fmm_out)");
        lines.Add("if \"!_RET!\"==\"0\" (");
        lines.Add("  if \"!_a!\"==\"-2147483648:0\" (if !_m! EQU 0 (set \"_RET=!_a!\" & goto :_fmm_out) else (set \"_RET=!_b!\" & goto :_fmm_out))");
        lines.Add("  if \"!_b!\"==\"-2147483648:0\" (if !_m! EQU 0 (set \"_RET=!_b!\" & goto :_fmm_out) else (set \"_RET=!_a!\" & goto :_fmm_out))");
        lines.Add("  set \"_RET=!_a!\" & goto :_fmm_out");
        lines.Add(")");
        lines.Add("if !_m! EQU 0 (if \"!_RET!\"==\"-1\" (set \"_RET=!_a!\") else (set \"_RET=!_b!\")) else (if \"!_RET!\"==\"1\" (set \"_RET=!_a!\") else (set \"_RET=!_b!\"))");
        lines.Add(":_fmm_out");
        lines.Add("(endlocal & set \"_RET=%_RET%\")");
        lines.Add("goto :eof");
      }

      if (this._usedHelpers.Contains("f64_round")) {
        lines.Add(":__ply_f64_round");
        lines.Add("for /f \"tokens=1,2 delims=:\" %%A in (\"%~1\") do (set \"_frd_h=%%A\" & set \"_frd_l=%%B\")");
        lines.Add("set /a \"_frd_mode=%~2, _frd_s=(_frd_h>>31)&1, _frd_e=(_frd_h>>20)&2047, _frd_ue=_frd_e-1023, _frd_sh=_frd_s*(-2147483647-1)\"");
        lines.Add("if !_frd_e! EQU 2047 (set \"_RET=%~1\" & goto :eof)");
        lines.Add("if !_frd_ue! GEQ 52 (set \"_RET=%~1\" & goto :eof)");
        lines.Add("if !_frd_ue! LSS 0 (");
        lines.Add("  set \"_frd_nz=0\" & if !_frd_e! GTR 0 (set \"_frd_nz=1\") else if !_frd_h! NEQ !_frd_sh! (set \"_frd_nz=1\") else if !_frd_l! NEQ 0 (set \"_frd_nz=1\")");
        lines.Add("  if \"!_frd_nz!\"==\"0\" (set \"_RET=!_frd_sh!:0\" & goto :eof)");
        lines.Add("  if !_frd_mode! EQU 0 (set \"_RET=!_frd_sh!:0\" & goto :eof)");
        lines.Add("  if !_frd_mode! EQU 1 (if !_frd_s! EQU 1 (set \"_RET=-1074790400:0\" & goto :eof) else (set \"_RET=0:0\" & goto :eof))");
        lines.Add("  if !_frd_mode! EQU 2 (if !_frd_s! EQU 0 (set \"_RET=1072693248:0\" & goto :eof) else (set \"_RET=-2147483648:0\" & goto :eof))");
        lines.Add("  if !_frd_mode! EQU 3 (");
        lines.Add("    if !_frd_ue! EQU -1 (set /a \"_frd_mh=_frd_h&1048575\" & if !_frd_mh! NEQ 0 (set /a \"_frd_oh=_frd_sh|1072693248\" & set \"_RET=!_frd_oh!:0\") else if !_frd_l! NEQ 0 (set /a \"_frd_oh=_frd_sh|1072693248\" & set \"_RET=!_frd_oh!:0\") else (set \"_RET=!_frd_sh!:0\")) else (set \"_RET=!_frd_sh!:0\")");
        lines.Add("    goto :eof");
        lines.Add("  )");
        lines.Add("  if !_frd_mode! EQU 4 (");
        lines.Add("    if !_frd_ue! EQU -1 (set /a \"_frd_oh=_frd_sh|1072693248\" & set \"_RET=!_frd_oh!:0\") else (set \"_RET=!_frd_sh!:0\")");
        lines.Add("    goto :eof");
        lines.Add("  )");
        lines.Add("  if !_frd_ue! EQU -1 (if !_frd_s! EQU 0 (set \"_RET=1072693248:0\") else (set /a \"_frd_mh=_frd_h&1048575\" & if !_frd_mh! NEQ 0 (set \"_RET=-1074790400:0\") else if !_frd_l! NEQ 0 (set \"_RET=-1074790400:0\") else (set \"_RET=-2147483648:0\"))) else (set \"_RET=!_frd_sh!:0\")");
        lines.Add("  goto :eof");
        lines.Add(")");
        lines.Add("set /a \"_frd_fb=52-_frd_ue\"");
        lines.Add("call :__ply_shl64 \"0:1\" \"!_frd_fb!\" & set \"_frd_unit=!_RET!\"");
        lines.Add("call :__ply_sub64 \"!_frd_unit!\" \"0:1\" & set \"_frd_fmask=!_RET!\"");
        lines.Add("call :__ply_bit64 and \"%~1\" \"!_frd_fmask!\" & set \"_frd_frac=!_RET!\"");
        lines.Add("if \"!_frd_frac!\"==\"0:0\" (set \"_RET=%~1\" & goto :eof)");
        lines.Add("call :__ply_bit64 not \"!_frd_fmask!\" \"0:0\" & call :__ply_bit64 and \"%~1\" \"!_RET!\" & set \"_frd_tr=!_RET!\"");
        lines.Add("set \"_frd_inc=0\"");
        lines.Add("if !_frd_mode! EQU 1 if !_frd_s! EQU 1 set \"_frd_inc=1\"");
        lines.Add("if !_frd_mode! EQU 2 if !_frd_s! EQU 0 set \"_frd_inc=1\"");
        lines.Add("if !_frd_mode! GEQ 3 (");
        lines.Add("  set /a \"_frd_hb=_frd_fb-1\"");
        lines.Add("  call :__ply_shl64 \"0:1\" \"!_frd_hb!\" & set \"_frd_half=!_RET!\"");
        lines.Add("  call :__ply_bit64 and \"!_frd_frac!\" \"!_frd_half!\"");
        lines.Add("  if not \"!_RET!\"==\"0:0\" (");
        lines.Add("    if !_frd_mode! EQU 4 (set \"_frd_inc=1\") else if \"!_frd_frac!\"==\"!_frd_half!\" (");
        lines.Add("      if !_frd_mode! EQU 3 (call :__ply_bit64 and \"!_frd_tr!\" \"!_frd_unit!\" & if not \"!_RET!\"==\"0:0\" set \"_frd_inc=1\")");
        lines.Add("      if !_frd_mode! EQU 5 if !_frd_s! EQU 0 set \"_frd_inc=1\"");
        lines.Add("    ) else (set \"_frd_inc=1\")");
        lines.Add("  )");
        lines.Add(")");
        lines.Add("if \"!_frd_inc!\"==\"1\" (call :__ply_add64 \"!_frd_tr!\" \"!_frd_unit!\" & set \"_RET=!_RET!\") else (set \"_RET=!_frd_tr!\")");
        lines.Add("goto :eof");
      }

      if (this._usedHelpers.Contains("f64_sqrt")) {
        lines.Add(":__ply_f64_sqrt");
        lines.Add("for /f \"tokens=1,2 delims=:\" %%A in (\"%~1\") do (set \"_fsq_h=%%A\" & set \"_fsq_l=%%B\")");
        lines.Add("set /a \"_fsq_s=(_fsq_h>>31)&1, _fsq_e=(_fsq_h>>20)&2047, _fsq_m=_fsq_h&1048575\"");
        lines.Add("if !_fsq_e! EQU 2047 (");
        lines.Add("  if !_fsq_m! NEQ 0 (set \"_RET=2146959360:0\") else if !_fsq_l! NEQ 0 (set \"_RET=2146959360:0\") else if !_fsq_s! EQU 1 (set \"_RET=2146959360:0\") else (set \"_RET=%~1\")");
        lines.Add("  goto :eof");
        lines.Add(")");
        lines.Add("if !_fsq_e! EQU 0 if !_fsq_m! EQU 0 if !_fsq_l! EQU 0 (set \"_RET=%~1\" & goto :eof)");
        lines.Add("if !_fsq_s! EQU 1 (set \"_RET=2146959360:0\" & goto :eof)");
        lines.Add("if !_fsq_e! GTR 0 (set /a \"_fsq_m|=1048576\") else (set /a \"_fsq_e=1\")");
        lines.Add("set /a \"_fsq_mh=_fsq_m, _fsq_ml=_fsq_l\"");
        lines.Add(":_fsq_n");
        lines.Add("set /a \"_fsq_hb=(_fsq_mh>>20)&1\"");
        lines.Add("if !_fsq_hb! EQU 0 (set /a \"_fsq_mh=(_fsq_mh<<1)|((_fsq_ml>>31)&1), _fsq_ml=_fsq_ml<<1, _fsq_e-=1\" & goto :_fsq_n)");
        lines.Add("set /a \"_fsq_ue=_fsq_e-1023, _fsq_odd=_fsq_ue&1\"");
        lines.Add("if !_fsq_odd! NEQ 0 set /a \"_fsq_mh=(_fsq_mh<<1)|((_fsq_ml>>31)&1), _fsq_ml=_fsq_ml<<1, _fsq_ue-=1\"");
        lines.Add("set /a \"_fsq_re=(_fsq_ue/2)+1023, _fsq_qh=0, _fsq_ql=0, _fsq_rh=0, _fsq_rl=0\"");
        lines.Add("for /l %%I in (53,-1,0) do (");
        lines.Add("  set /a \"_fsq_ch=(_fsq_qh<<2)|((_fsq_ql>>30)&3), _fsq_cl=(_fsq_ql<<2)|1, _fsq_q2h=(_fsq_qh<<1)|((_fsq_ql>>31)&1), _fsq_q2l=_fsq_ql<<1\"");
        lines.Add("  set /a \"_fsq_top=(_fsq_mh>>20)&3, _fsq_rh=(_fsq_rh<<2)|((_fsq_rl>>30)&3), _fsq_rl=(_fsq_rl<<2)|_fsq_top, _fsq_mh=((_fsq_mh<<2)|((_fsq_ml>>30)&3))&4194303, _fsq_ml=_fsq_ml<<2, _fsq_ge=0\"");
        lines.Add("  if !_fsq_rh! GTR !_fsq_ch! (set \"_fsq_ge=1\") else if !_fsq_rh! EQU !_fsq_ch! (");
        lines.Add("    set /a \"_fsq_s1=(_fsq_rl>>31)&1, _fsq_s2=(_fsq_cl>>31)&1\"");
        lines.Add("    if !_fsq_s1! GTR !_fsq_s2! (set \"_fsq_ge=1\") else if !_fsq_s1! EQU !_fsq_s2! (set /a \"_fsq_u1=_fsq_rl&2147483647, _fsq_u2=_fsq_cl&2147483647\" & if !_fsq_u1! GEQ !_fsq_u2! set \"_fsq_ge=1\")");
        lines.Add("  )");
        lines.Add("  if \"!_fsq_ge!\"==\"1\" (set /a \"_fsq_nl=_fsq_rl-_fsq_cl, _fsq_s1=(_fsq_rl>>31)&1, _fsq_s2=(_fsq_cl>>31)&1, _fsq_sd=(_fsq_nl>>31)&1, _fsq_bw=((_fsq_s1^1)&_fsq_s2)|(((_fsq_s1^_fsq_s2)^1)&_fsq_sd), _fsq_rh=_fsq_rh-_fsq_ch-_fsq_bw, _fsq_rl=_fsq_nl, _fsq_qh=_fsq_q2h, _fsq_ql=_fsq_q2l|1\") else (set /a \"_fsq_qh=_fsq_q2h, _fsq_ql=_fsq_q2l\")");
        lines.Add(")");
        lines.Add("set /a \"_fsq_g=_fsq_ql&1, _fsq_lsb=(_fsq_ql>>1)&1, _fsq_ql=((_fsq_ql>>1)&2147483647)|(_fsq_qh<<31), _fsq_qh=(_fsq_qh>>1)&2147483647\"");
        lines.Add("set \"_fsq_q=!_fsq_qh!:!_fsq_ql!\"");
        lines.Add("if !_fsq_g! EQU 1 (if !_fsq_rh! NEQ 0 (call :__ply_add64 \"!_fsq_q!\" \"0:1\" & set \"_fsq_q=!_RET!\") else if !_fsq_rl! NEQ 0 (call :__ply_add64 \"!_fsq_q!\" \"0:1\" & set \"_fsq_q=!_RET!\") else if !_fsq_lsb! EQU 1 (call :__ply_add64 \"!_fsq_q!\" \"0:1\" & set \"_fsq_q=!_RET!\"))");
        lines.Add("for /f \"tokens=1,2 delims=:\" %%A in (\"!_fsq_q!\") do (set \"_fsq_fh=%%A\" & set \"_fsq_fl=%%B\" & set /a \"_fsq_fh=(_fsq_re<<20)|(_fsq_fh&1048575)\")");
        lines.Add("set \"_RET=!_fsq_fh!:!_fsq_fl!\"");
        lines.Add("goto :eof");
      }

      if (this._usedHelpers.Contains("f64_div")) {
        lines.Add(":__ply_f64_div");
        lines.Add("for /f \"tokens=1,2 delims=:\" %%A in (\"%~1\") do (set \"_fd_ah=%%A\" & set \"_fd_al=%%B\")");
        lines.Add("for /f \"tokens=1,2 delims=:\" %%A in (\"%~2\") do (set \"_fd_bh=%%A\" & set \"_fd_bl=%%B\")");
        lines.Add("set /a \"_fd_sa=(_fd_ah>>31)&1, _fd_ea=(_fd_ah>>20)&2047, _fd_mah=_fd_ah&1048575, _fd_sb=(_fd_bh>>31)&1, _fd_eb=(_fd_bh>>20)&2047, _fd_mbh=_fd_bh&1048575, _fd_sr=_fd_sa^_fd_sb, _fd_sh=_fd_sr*(-2147483647-1)\"");
        lines.Add("if !_fd_ea! EQU 2047 (if !_fd_mah! NEQ 0 (set \"_RET=2146959360:0\" & goto :eof) else if !_fd_al! NEQ 0 (set \"_RET=2146959360:0\" & goto :eof))");
        lines.Add("if !_fd_eb! EQU 2047 (if !_fd_mbh! NEQ 0 (set \"_RET=2146959360:0\" & goto :eof) else if !_fd_bl! NEQ 0 (set \"_RET=2146959360:0\" & goto :eof))");
        lines.Add("set \"_fd_az=0\" & if !_fd_ea! EQU 0 if !_fd_mah! EQU 0 if !_fd_al! EQU 0 set \"_fd_az=1\"");
        lines.Add("set \"_fd_bz=0\" & if !_fd_eb! EQU 0 if !_fd_mbh! EQU 0 if !_fd_bl! EQU 0 set \"_fd_bz=1\"");
        lines.Add("if !_fd_ea! EQU 2047 (");
        lines.Add("  if !_fd_eb! EQU 2047 (set \"_RET=2146959360:0\") else (set /a \"_fd_fh=_fd_sh|2146435072\" & set \"_RET=!_fd_fh!:0\")");
        lines.Add("  goto :eof");
        lines.Add(")");
        lines.Add("if !_fd_eb! EQU 2047 (set \"_RET=!_fd_sh!:0\" & goto :eof)");
        lines.Add("if \"!_fd_bz!\"==\"1\" (");
        lines.Add("  if \"!_fd_az!\"==\"1\" (set \"_RET=2146959360:0\") else (set /a \"_fd_fh=_fd_sh|2146435072\" & set \"_RET=!_fd_fh!:0\")");
        lines.Add("  goto :eof");
        lines.Add(")");
        lines.Add("if \"!_fd_az!\"==\"1\" (set \"_RET=!_fd_sh!:0\" & goto :eof)");
        lines.Add("if !_fd_ea! GTR 0 (set /a \"_fd_mah|=1048576\") else (set /a \"_fd_ea=1\")");
        lines.Add("if !_fd_eb! GTR 0 (set /a \"_fd_mbh|=1048576\") else (set /a \"_fd_eb=1\")");
        lines.Add("set /a \"_fd_mh=_fd_mah, _fd_ml=_fd_al, _fd_dh=_fd_mbh, _fd_dl=_fd_bl\"");
        lines.Add(":_fd_na");
        lines.Add("set /a \"_fd_hb=(_fd_mh>>20)&1\"");
        lines.Add("if !_fd_hb! EQU 0 (set /a \"_fd_mh=(_fd_mh<<1)|((_fd_ml>>31)&1), _fd_ml=_fd_ml<<1, _fd_ea-=1\" & goto :_fd_na)");
        lines.Add(":_fd_nb");
        lines.Add("set /a \"_fd_hb=(_fd_dh>>20)&1\"");
        lines.Add("if !_fd_hb! EQU 0 (set /a \"_fd_dh=(_fd_dh<<1)|((_fd_dl>>31)&1), _fd_dl=_fd_dl<<1, _fd_eb-=1\" & goto :_fd_nb)");
        lines.Add("set /a \"_fd_re=_fd_ea-_fd_eb+1023\"");
        lines.Add("call :__ply_cmp_u64 \"!_fd_mh!:!_fd_ml!\" \"!_fd_dh!:!_fd_dl!\"");
        lines.Add("if !_RET! LSS 0 set /a \"_fd_mh=(_fd_mh<<1)|((_fd_ml>>31)&1), _fd_ml=_fd_ml<<1, _fd_re-=1\"");
        lines.Add("set /a \"_fd_qh=0, _fd_ql=0\"");
        lines.Add("for /l %%I in (53,-1,0) do (");
        lines.Add("  set /a \"_fd_qh=(_fd_qh<<1)|((_fd_ql>>31)&1), _fd_ql=_fd_ql<<1, _fd_ge=0\"");
        lines.Add("  if !_fd_mh! GTR !_fd_dh! (set \"_fd_ge=1\") else if !_fd_mh! EQU !_fd_dh! (");
        lines.Add("    set /a \"_fd_s1=(_fd_ml>>31)&1, _fd_s2=(_fd_dl>>31)&1\"");
        lines.Add("    if !_fd_s1! GTR !_fd_s2! (set \"_fd_ge=1\") else if !_fd_s1! EQU !_fd_s2! (set /a \"_fd_u1=_fd_ml&2147483647, _fd_u2=_fd_dl&2147483647\" & if !_fd_u1! GEQ !_fd_u2! set \"_fd_ge=1\")");
        lines.Add("  )");
        lines.Add("  if \"!_fd_ge!\"==\"1\" set /a \"_fd_nl=_fd_ml-_fd_dl, _fd_s1=(_fd_ml>>31)&1, _fd_s2=(_fd_dl>>31)&1, _fd_sd=(_fd_nl>>31)&1, _fd_bw=((_fd_s1^1)&_fd_s2)|(((_fd_s1^_fd_s2)^1)&_fd_sd), _fd_mh=_fd_mh-_fd_dh-_fd_bw, _fd_ml=_fd_nl, _fd_ql|=1\"");
        lines.Add("  set /a \"_fd_mh=(_fd_mh<<1)|((_fd_ml>>31)&1), _fd_ml=_fd_ml<<1\"");
        lines.Add(")");
        lines.Add("set /a \"_fd_g=_fd_ql&1, _fd_lsb=(_fd_ql>>1)&1, _fd_ql=((_fd_ql>>1)&2147483647)|(_fd_qh<<31), _fd_qh=(_fd_qh>>1)&2147483647\"");
        lines.Add("set \"_fd_q=!_fd_qh!:!_fd_ql!\"");
        lines.Add("if !_fd_g! EQU 1 (if !_fd_mh! NEQ 0 (call :__ply_add64 \"!_fd_q!\" \"0:1\" & set \"_fd_q=!_RET!\") else if !_fd_ml! NEQ 0 (call :__ply_add64 \"!_fd_q!\" \"0:1\" & set \"_fd_q=!_RET!\") else if !_fd_lsb! EQU 1 (call :__ply_add64 \"!_fd_q!\" \"0:1\" & set \"_fd_q=!_RET!\"))");
        lines.Add("for /f \"tokens=1 delims=:\" %%A in (\"!_fd_q!\") do (set \"_fd_ov=%%A\" & set /a \"_fd_ov=(_fd_ov>>21)&1\")");
        lines.Add("if !_fd_ov! EQU 1 (call :__ply_ushr64 \"!_fd_q!\" \"1\" & set \"_fd_q=!_RET!\" & set /a \"_fd_re+=1\")");
        lines.Add("if !_fd_re! GEQ 2047 (set /a \"_fd_fh=_fd_sh|2146435072\" & set \"_RET=!_fd_fh!:0\" & goto :eof)");
        lines.Add("if !_fd_re! LEQ 0 (set /a \"_fd_shf=1-_fd_re\" & if !_fd_shf! GTR 53 (set \"_RET=!_fd_sh!:0\" & goto :eof) else (call :__ply_ushr64 \"!_fd_q!\" \"!_fd_shf!\" & set \"_fd_q=!_RET!\" & set \"_fd_re=0\"))");
        lines.Add("for /f \"tokens=1,2 delims=:\" %%A in (\"!_fd_q!\") do (set \"_fd_fh=%%A\" & set \"_fd_fl=%%B\" & set /a \"_fd_fh=_fd_sh|(_fd_re<<20)|(_fd_fh&1048575)\")");
        lines.Add("set \"_RET=!_fd_fh!:!_fd_fl!\"");
        lines.Add("goto :eof");
      }

      if (this._usedHelpers.Contains("f64_mul")) {
        lines.Add(":__ply_f64_mul");
        lines.Add("for /f \"tokens=1,2 delims=:\" %%A in (\"%~1\") do (set \"_fm_ah=%%A\" & set \"_fm_al=%%B\")");
        lines.Add("for /f \"tokens=1,2 delims=:\" %%A in (\"%~2\") do (set \"_fm_bh=%%A\" & set \"_fm_bl=%%B\")");
        lines.Add("set /a \"_fm_sa=(_fm_ah>>31)&1, _fm_ea=(_fm_ah>>20)&2047, _fm_mah=_fm_ah&1048575, _fm_sb=(_fm_bh>>31)&1, _fm_eb=(_fm_bh>>20)&2047, _fm_mbh=_fm_bh&1048575, _fm_sr=_fm_sa^_fm_sb, _fm_sh=_fm_sr*(-2147483647-1)\"");
        lines.Add("if !_fm_ea! EQU 2047 (if !_fm_mah! NEQ 0 (set \"_RET=2146959360:0\" & goto :eof) else if !_fm_al! NEQ 0 (set \"_RET=2146959360:0\" & goto :eof))");
        lines.Add("if !_fm_eb! EQU 2047 (if !_fm_mbh! NEQ 0 (set \"_RET=2146959360:0\" & goto :eof) else if !_fm_bl! NEQ 0 (set \"_RET=2146959360:0\" & goto :eof))");
        lines.Add("set \"_fm_az=0\" & if !_fm_ea! EQU 0 if !_fm_mah! EQU 0 if !_fm_al! EQU 0 set \"_fm_az=1\"");
        lines.Add("set \"_fm_bz=0\" & if !_fm_eb! EQU 0 if !_fm_mbh! EQU 0 if !_fm_bl! EQU 0 set \"_fm_bz=1\"");
        lines.Add("if !_fm_ea! EQU 2047 (");
        lines.Add("  if \"!_fm_bz!\"==\"1\" (set \"_RET=2146959360:0\") else (set /a \"_fm_fh=_fm_sh|2146435072\" & set \"_RET=!_fm_fh!:0\")");
        lines.Add("  goto :eof");
        lines.Add(")");
        lines.Add("if !_fm_eb! EQU 2047 (");
        lines.Add("  if \"!_fm_az!\"==\"1\" (set \"_RET=2146959360:0\") else (set /a \"_fm_fh=_fm_sh|2146435072\" & set \"_RET=!_fm_fh!:0\")");
        lines.Add("  goto :eof");
        lines.Add(")");
        lines.Add("if \"!_fm_az!\"==\"1\" (set \"_RET=!_fm_sh!:0\" & goto :eof)");
        lines.Add("if \"!_fm_bz!\"==\"1\" (set \"_RET=!_fm_sh!:0\" & goto :eof)");
        lines.Add("if !_fm_ea! GTR 0 (set /a \"_fm_mah|=1048576\") else (set /a \"_fm_ea=1\")");
        lines.Add("if !_fm_eb! GTR 0 (set /a \"_fm_mbh|=1048576\") else (set /a \"_fm_eb=1\")");
        lines.Add("set \"_fm_ma=!_fm_mah!:!_fm_al!\" & set \"_fm_mb=!_fm_mbh!:!_fm_bl!\"");
        lines.Add(":_fm_na");
        lines.Add("for /f \"tokens=1 delims=:\" %%A in (\"!_fm_ma!\") do (set \"_fm_hb=%%A\" & set /a \"_fm_hb=(_fm_hb>>20)&1\")");
        lines.Add("if !_fm_hb! EQU 0 (call :__ply_shl64 \"!_fm_ma!\" \"1\" & set \"_fm_ma=!_RET!\" & set /a \"_fm_ea-=1\" & goto :_fm_na)");
        lines.Add(":_fm_nb");
        lines.Add("for /f \"tokens=1 delims=:\" %%A in (\"!_fm_mb!\") do (set \"_fm_hb=%%A\" & set /a \"_fm_hb=(_fm_hb>>20)&1\")");
        lines.Add("if !_fm_hb! EQU 0 (call :__ply_shl64 \"!_fm_mb!\" \"1\" & set \"_fm_mb=!_RET!\" & set /a \"_fm_eb-=1\" & goto :_fm_nb)");
        lines.Add("for /f \"tokens=1,2 delims=:\" %%A in (\"!_fm_ma!\") do (set \"_fm_a1=%%A\" & set \"_fm_a0=%%B\" & set /a \"_fm_a1=(_fm_a1<<5)|((_fm_a0>>27)&31), _fm_a0&=134217727\")");
        lines.Add("for /f \"tokens=1,2 delims=:\" %%A in (\"!_fm_mb!\") do (set \"_fm_b1=%%A\" & set \"_fm_b0=%%B\" & set /a \"_fm_b1=(_fm_b1<<5)|((_fm_b0>>27)&31), _fm_b0&=134217727\")");
        lines.Add("call :__ply_mul64 \"0:!_fm_a0!\" \"0:!_fm_b0!\" & set \"_fm_p00=!_RET!\"");
        lines.Add("call :__ply_mul64 \"0:!_fm_a1!\" \"0:!_fm_b0!\" & set \"_fm_p10=!_RET!\"");
        lines.Add("call :__ply_mul64 \"0:!_fm_a0!\" \"0:!_fm_b1!\" & set \"_fm_p01=!_RET!\"");
        lines.Add("call :__ply_mul64 \"0:!_fm_a1!\" \"0:!_fm_b1!\" & set \"_fm_p11=!_RET!\"");
        lines.Add("call :__ply_ushr64 \"!_fm_p00!\" \"27\" & set \"_fm_c0=!_RET!\"");
        lines.Add("for /f \"tokens=2 delims=:\" %%B in (\"!_fm_p00!\") do (set \"_fm_st0=%%B\" & set /a \"_fm_st0&=134217727\")");
        lines.Add("call :__ply_add64 \"!_fm_p10!\" \"!_fm_p01!\" & call :__ply_add64 \"!_RET!\" \"!_fm_c0!\" & set \"_fm_mid=!_RET!\"");
        lines.Add("call :__ply_ushr64 \"!_fm_mid!\" \"27\" & call :__ply_add64 \"!_fm_p11!\" \"!_RET!\" & set \"_fm_hi=!_RET!\"");
        lines.Add("for /f \"tokens=2 delims=:\" %%B in (\"!_fm_mid!\") do (set \"_fm_midlo=%%B\" & set /a \"_fm_midlo&=134217727\")");
        lines.Add("call :__ply_shl64 \"!_fm_hi!\" \"2\" & set \"_fm_mr=!_RET!\"");
        lines.Add("set /a \"_fm_top2=(_fm_midlo>>25)&3, _fm_st=(_fm_midlo&33554431)|_fm_st0\"");
        lines.Add("call :__ply_add64 \"!_fm_mr!\" \"0:!_fm_top2!\" & set \"_fm_mr=!_RET!\"");
        lines.Add("set /a \"_fm_re=_fm_ea+_fm_eb-1023\"");
        lines.Add("for /f \"tokens=1,2 delims=:\" %%A in (\"!_fm_mr!\") do (set \"_fm_hb=%%A\" & set \"_fm_rl=%%B\" & set /a \"_fm_hb=(_fm_hb>>21)&1\")");
        lines.Add("if !_fm_hb! EQU 1 (set /a \"_fm_g=_fm_rl&1\" & call :__ply_ushr64 \"!_fm_mr!\" \"1\" & set \"_fm_mr=!_RET!\" & set /a \"_fm_re+=1\") else (set /a \"_fm_g=(_fm_midlo>>24)&1, _fm_st=(_fm_midlo&16777215)|_fm_st0\")");
        lines.Add("if !_fm_g! EQU 1 (for /f \"tokens=2 delims=:\" %%B in (\"!_fm_mr!\") do (set \"_fm_lsb=%%B\" & set /a \"_fm_lsb&=1\") & if !_fm_st! NEQ 0 (call :__ply_add64 \"!_fm_mr!\" \"0:1\" & set \"_fm_mr=!_RET!\") else if !_fm_lsb! EQU 1 (call :__ply_add64 \"!_fm_mr!\" \"0:1\" & set \"_fm_mr=!_RET!\"))");
        lines.Add("for /f \"tokens=1,2 delims=:\" %%A in (\"!_fm_mr!\") do (set \"_fm_rh=%%A\" & set \"_fm_rl=%%B\" & set /a \"_fm_ov=(_fm_rh>>21)&1\")");
        lines.Add("if !_fm_ov! EQU 1 (call :__ply_ushr64 \"!_fm_mr!\" \"1\" & set \"_fm_mr=!_RET!\" & set /a \"_fm_re+=1\")");
        lines.Add("if !_fm_re! GEQ 2047 (set /a \"_fm_fh=_fm_sh|2146435072\" & set \"_RET=!_fm_fh!:0\" & goto :eof)");
        lines.Add("if !_fm_re! LEQ 0 (set /a \"_fm_shf=1-_fm_re\" & if !_fm_shf! GTR 53 (set \"_RET=!_fm_sh!:0\" & goto :eof) else (call :__ply_ushr64 \"!_fm_mr!\" \"!_fm_shf!\" & set \"_fm_mr=!_RET!\" & set \"_fm_re=0\"))");
        lines.Add("for /f \"tokens=1,2 delims=:\" %%A in (\"!_fm_mr!\") do (set \"_fm_fh=%%A\" & set \"_fm_fl=%%B\" & set /a \"_fm_fh=_fm_sh|(_fm_re<<20)|(_fm_fh&1048575)\")");
        lines.Add("set \"_RET=!_fm_fh!:!_fm_fl!\"");
        lines.Add("goto :eof");
      }

      if (this._usedHelpers.Contains("f64_add")) {
        lines.Add(":__ply_f64_add");
        lines.Add("for /f \"tokens=1,2 delims=:\" %%A in (\"%~1\") do (set \"_fad_ah=%%A\" & set \"_fad_al=%%B\")");
        lines.Add("for /f \"tokens=1,2 delims=:\" %%A in (\"%~2\") do (set \"_fad_bh=%%A\" & set \"_fad_bl=%%B\")");
        lines.Add("set /a \"_fad_sa=(_fad_ah>>31)&1, _fad_ea=(_fad_ah>>20)&2047, _fad_mah=_fad_ah&1048575\"");
        lines.Add("set /a \"_fad_sb=(_fad_bh>>31)&1, _fad_eb=(_fad_bh>>20)&2047, _fad_mbh=_fad_bh&1048575\"");
        lines.Add("if !_fad_ea! EQU 2047 (if !_fad_mah! NEQ 0 (set \"_RET=2146959360:0\" & goto :eof) else if !_fad_al! NEQ 0 (set \"_RET=2146959360:0\" & goto :eof))");
        lines.Add("if !_fad_eb! EQU 2047 (if !_fad_mbh! NEQ 0 (set \"_RET=2146959360:0\" & goto :eof) else if !_fad_bl! NEQ 0 (set \"_RET=2146959360:0\" & goto :eof))");
        lines.Add("if !_fad_ea! EQU 2047 if !_fad_eb! EQU 2047 (");
        lines.Add("  if !_fad_sa! NEQ !_fad_sb! (set \"_RET=2146959360:0\") else (set \"_RET=%~1\")");
        lines.Add("  goto :eof");
        lines.Add(")");
        lines.Add("if !_fad_ea! EQU 2047 (set \"_RET=%~1\" & goto :eof)");
        lines.Add("if !_fad_eb! EQU 2047 (set \"_RET=%~2\" & goto :eof)");
        lines.Add("set \"_fad_az=0\" & if !_fad_ea! EQU 0 if !_fad_mah! EQU 0 if !_fad_al! EQU 0 set \"_fad_az=1\"");
        lines.Add("set \"_fad_bz=0\" & if !_fad_eb! EQU 0 if !_fad_mbh! EQU 0 if !_fad_bl! EQU 0 set \"_fad_bz=1\"");
        lines.Add("if \"!_fad_az!\"==\"1\" if \"!_fad_bz!\"==\"1\" (");
        lines.Add("  set \"_RET=0:0\"");
        lines.Add("  if !_fad_sa! EQU 1 if !_fad_sb! EQU 1 set \"_RET=-2147483648:0\"");
        lines.Add("  goto :eof");
        lines.Add(")");
        lines.Add("if \"!_fad_az!\"==\"1\" (set \"_RET=%~2\" & goto :eof)");
        lines.Add("if \"!_fad_bz!\"==\"1\" (set \"_RET=%~1\" & goto :eof)");
        lines.Add("if !_fad_ea! GTR 0 (set /a \"_fad_mah|=1048576\") else (set /a \"_fad_ea=1\")");
        lines.Add("if !_fad_eb! GTR 0 (set /a \"_fad_mbh|=1048576\") else (set /a \"_fad_eb=1\")");
        lines.Add("call :__ply_shl64 \"!_fad_mah!:!_fad_al!\" \"3\" & set \"_fad_ma=!_RET!\"");
        lines.Add("call :__ply_shl64 \"!_fad_mbh!:!_fad_bl!\" \"3\" & set \"_fad_mb=!_RET!\"");
        lines.Add("set /a \"_fad_swap=0\"");
        lines.Add("if !_fad_ea! LSS !_fad_eb! (set \"_fad_swap=1\") else if !_fad_ea! EQU !_fad_eb! (call :__ply_cmp_u64 \"!_fad_ma!\" \"!_fad_mb!\" & if !_RET! LSS 0 set \"_fad_swap=1\")");
        lines.Add("if \"!_fad_swap!\"==\"1\" (set \"_fad_t=!_fad_ma!\" & set \"_fad_ma=!_fad_mb!\" & set \"_fad_mb=!_fad_t!\" & set /a \"_fad_te=_fad_ea, _fad_ea=_fad_eb, _fad_eb=_fad_te, _fad_ts=_fad_sa, _fad_sa=_fad_sb, _fad_sb=_fad_ts\")");
        lines.Add("set /a \"_fad_diff=_fad_ea-_fad_eb\"");
        lines.Add("if !_fad_diff! GTR 56 (set \"_fad_mb=0:1\") else if !_fad_diff! GTR 0 (");
        lines.Add("  call :__ply_ushr64 \"!_fad_mb!\" \"!_fad_diff!\" & set \"_fad_mb2=!_RET!\"");
        lines.Add("  call :__ply_shl64 \"!_fad_mb2!\" \"!_fad_diff!\"");
        lines.Add("  if not \"!_RET!\"==\"!_fad_mb!\" (for /f \"tokens=1,2 delims=:\" %%A in (\"!_fad_mb2!\") do (set \"_fad_sl=%%B\" & set /a \"_fad_sl|=1\" & set \"_fad_mb2=%%A:!_fad_sl!\"))");
        lines.Add("  set \"_fad_mb=!_fad_mb2!\"");
        lines.Add(")");
        lines.Add("if !_fad_sa! EQU !_fad_sb! (call :__ply_add64 \"!_fad_ma!\" \"!_fad_mb!\" & set \"_fad_mr=!_RET!\") else (call :__ply_sub64 \"!_fad_ma!\" \"!_fad_mb!\" & set \"_fad_mr=!_RET!\")");
        lines.Add("if \"!_fad_mr!\"==\"0:0\" (set \"_RET=0:0\" & goto :eof)");
        lines.Add("set /a \"_fad_re=_fad_ea\"");
        lines.Add(":_fa_norm_hi");
        lines.Add("for /f \"tokens=1,2 delims=:\" %%A in (\"!_fad_mr!\") do (set \"_fad_rh=%%A\" & set \"_fad_rl=%%B\" & set /a \"_fad_ov=(_fad_rh>>24)&255\")");
        lines.Add("if !_fad_ov! NEQ 0 (");
        lines.Add("  set /a \"_fad_st=_fad_rl&1\"");
        lines.Add("  call :__ply_ushr64 \"!_fad_mr!\" \"1\" & set \"_fad_mr=!_RET!\"");
        lines.Add("  if !_fad_st! EQU 1 for /f \"tokens=1,2 delims=:\" %%A in (\"!_fad_mr!\") do (set \"_fad_nl=%%B\" & set /a \"_fad_nl|=1\" & set \"_fad_mr=%%A:!_fad_nl!\")");
        lines.Add("  set /a \"_fad_re+=1\" & goto :_fa_norm_hi");
        lines.Add(")");
        lines.Add(":_fa_norm_lo");
        lines.Add("for /f \"tokens=1 delims=:\" %%A in (\"!_fad_mr!\") do (set \"_fad_hb=%%A\" & set /a \"_fad_hb=(_fad_hb>>23)&1\")");
        lines.Add("if !_fad_hb! EQU 0 if !_fad_re! GTR 1 (call :__ply_shl64 \"!_fad_mr!\" \"1\" & set \"_fad_mr=!_RET!\" & set /a \"_fad_re-=1\" & goto :_fa_norm_lo)");
        lines.Add("for /f \"tokens=2 delims=:\" %%B in (\"!_fad_mr!\") do (set \"_fad_ml=%%B\" & set /a \"_fad_grs=_fad_ml&7, _fad_lsb=(_fad_ml>>3)&1\")");
        lines.Add("call :__ply_ushr64 \"!_fad_mr!\" \"3\" & set \"_fad_mr=!_RET!\"");
        lines.Add("if !_fad_grs! GTR 4 (call :__ply_add64 \"!_fad_mr!\" \"0:1\" & set \"_fad_mr=!_RET!\") else if !_fad_grs! EQU 4 if !_fad_lsb! EQU 1 (call :__ply_add64 \"!_fad_mr!\" \"0:1\" & set \"_fad_mr=!_RET!\")");
        lines.Add("for /f \"tokens=1,2 delims=:\" %%A in (\"!_fad_mr!\") do (set \"_fad_rh=%%A\" & set \"_fad_rl=%%B\" & set /a \"_fad_ov=(_fad_rh>>21)&1\")");
        lines.Add("if !_fad_ov! EQU 1 (call :__ply_ushr64 \"!_fad_mr!\" \"1\" & set \"_fad_mr=!_RET!\" & set /a \"_fad_re+=1\")");
        lines.Add("for /f \"tokens=1,2 delims=:\" %%A in (\"!_fad_mr!\") do (set \"_fad_rh=%%A\" & set \"_fad_rl=%%B\")");
        lines.Add("set /a \"_fad_sh=_fad_sa*(-2147483647-1)\"");
        lines.Add("if !_fad_re! GEQ 2047 (set /a \"_fad_fh=_fad_sh|2146435072\" & set \"_RET=!_fad_fh!:0\" & goto :eof)");
        lines.Add("set /a \"_fad_hb=(_fad_rh>>20)&1\"");
        lines.Add("if !_fad_re! EQU 1 if !_fad_hb! EQU 0 set /a \"_fad_re=0\"");
        lines.Add("set /a \"_fad_fh=_fad_sh|(_fad_re<<20)|(_fad_rh&1048575)\"");
        lines.Add("set \"_RET=!_fad_fh!:!_fad_rl!\"");
        lines.Add("goto :eof");
      }

      if (this._usedHelpers.Contains("f64_cmp")) {
        lines.Add(":__ply_f64_cmp");
        lines.Add("for /f \"tokens=1,2 delims=:\" %%A in (\"%~1\") do (set \"_fcm_ah=%%A\" & set \"_fcm_al=%%B\")");
        lines.Add("for /f \"tokens=1,2 delims=:\" %%A in (\"%~2\") do (set \"_fcm_bh=%%A\" & set \"_fcm_bl=%%B\")");
        lines.Add("set /a \"_fcm_ae=(_fcm_ah>>20)&2047, _fcm_am=_fcm_ah&1048575, _fcm_be=(_fcm_bh>>20)&2047, _fcm_bm=_fcm_bh&1048575\"");
        lines.Add("if !_fcm_ae! EQU 2047 (if !_fcm_am! NEQ 0 (set \"_RET=2\" & goto :eof) else if !_fcm_al! NEQ 0 (set \"_RET=2\" & goto :eof))");
        lines.Add("if !_fcm_be! EQU 2047 (if !_fcm_bm! NEQ 0 (set \"_RET=2\" & goto :eof) else if !_fcm_bl! NEQ 0 (set \"_RET=2\" & goto :eof))");
        lines.Add("set /a \"_fcm_az=_fcm_ah&2147483647, _fcm_bz=_fcm_bh&2147483647\"");
        lines.Add("if !_fcm_az! EQU 0 if !_fcm_al! EQU 0 if !_fcm_bz! EQU 0 if !_fcm_bl! EQU 0 (set \"_RET=0\" & goto :eof)");
        lines.Add("set /a \"_fcm_sa=(_fcm_ah>>31)&1, _fcm_sb=(_fcm_bh>>31)&1\"");
        lines.Add("if !_fcm_sa! NEQ !_fcm_sb! (");
        lines.Add("  if !_fcm_sa! EQU 1 (set \"_RET=-1\") else (set \"_RET=1\")");
        lines.Add("  goto :eof");
        lines.Add(")");
        lines.Add("call :__ply_cmp_u32 \"!_fcm_az!\" \"!_fcm_bz!\"");
        lines.Add("if \"!_RET!\"==\"0\" call :__ply_cmp_u32 \"!_fcm_al!\" \"!_fcm_bl!\"");
        lines.Add("if !_fcm_sa! EQU 1 set /a \"_RET=-_RET\"");
        lines.Add("goto :eof");
      }

      if (this._usedHelpers.Contains("int_to_f64")) {
        lines.Add(":__ply_i64_to_f64");
        lines.Add("set \"_i2f_v=%~1\" & set /a \"_i2f_sg=%~2\"");
        lines.Add("if \"!_i2f_v!\"==\"0:0\" (set \"_RET=0:0\" & goto :eof)");
        lines.Add("set \"_i2f_neg=0\"");
        lines.Add("for /f \"tokens=1 delims=:\" %%A in (\"!_i2f_v!\") do (set \"_i2f_s=%%A\" & set /a \"_i2f_s=(_i2f_s>>31)&1\")");
        lines.Add("if !_i2f_sg! EQU 1 if !_i2f_s! EQU 1 (set \"_i2f_neg=1\" & call :__ply_neg64 \"!_i2f_v!\" & set \"_i2f_v=!_RET!\")");
        lines.Add("for /f \"tokens=1,2 delims=:\" %%A in (\"!_i2f_v!\") do (set \"_i2f_hi=%%A\" & set \"_i2f_lo=%%B\" & set /a \"_i2f_msb=0\")");
        lines.Add("if !_i2f_hi! NEQ 0 (set /a \"_i2f_msb=32, _i2f_w=_i2f_hi\") else (set /a \"_i2f_w=_i2f_lo\")");
        lines.Add("set /a \"_i2f_t=(_i2f_w>>16)&65535\" & if !_i2f_t! NEQ 0 set /a \"_i2f_msb+=16, _i2f_w=_i2f_t\"");
        lines.Add("set /a \"_i2f_t=(_i2f_w>>8)&255\" & if !_i2f_t! NEQ 0 set /a \"_i2f_msb+=8, _i2f_w=_i2f_t\"");
        lines.Add("set /a \"_i2f_t=(_i2f_w>>4)&15\" & if !_i2f_t! NEQ 0 set /a \"_i2f_msb+=4, _i2f_w=_i2f_t\"");
        lines.Add("set /a \"_i2f_t=(_i2f_w>>2)&3\" & if !_i2f_t! NEQ 0 set /a \"_i2f_msb+=2, _i2f_w=_i2f_t\"");
        lines.Add("set /a \"_i2f_t=(_i2f_w>>1)&1\" & if !_i2f_t! NEQ 0 set /a \"_i2f_msb+=1\"");
        lines.Add("set /a \"_i2f_exp=_i2f_msb+1023\"");
        lines.Add("if !_i2f_msb! LEQ 52 (set /a \"_i2f_shf=52-_i2f_msb\" & call :__ply_shl64 \"!_i2f_v!\" \"!_i2f_shf!\" & set \"_i2f_m=!_RET!\") else (");
        lines.Add("  set /a \"_i2f_shf=_i2f_msb-52\"");
        lines.Add("  call :__ply_ushr64 \"!_i2f_v!\" \"!_i2f_shf!\" & set \"_i2f_m=!_RET!\"");
        lines.Add("  set /a \"_i2f_gpos=_i2f_shf-1\"");
        lines.Add("  for /f \"tokens=2 delims=:\" %%B in (\"!_i2f_v!\") do (set \"_i2f_vl=%%B\" & set /a \"_i2f_g=(_i2f_vl>>_i2f_gpos)&1, _i2f_st=_i2f_vl&((1<<_i2f_gpos)-1)\")");
        lines.Add("  for /f \"tokens=2 delims=:\" %%B in (\"!_i2f_m!\") do (set \"_i2f_lsb=%%B\" & set /a \"_i2f_lsb&=1\")");
        lines.Add("  if !_i2f_g! EQU 1 (if !_i2f_st! NEQ 0 (call :__ply_add64 \"!_i2f_m!\" \"0:1\" & set \"_i2f_m=!_RET!\") else if !_i2f_lsb! EQU 1 (call :__ply_add64 \"!_i2f_m!\" \"0:1\" & set \"_i2f_m=!_RET!\"))");
        lines.Add("  for /f \"tokens=1 delims=:\" %%A in (\"!_i2f_m!\") do (set \"_i2f_ov=%%A\" & set /a \"_i2f_ov=(_i2f_ov>>21)&1\")");
        lines.Add("  if !_i2f_ov! EQU 1 (call :__ply_ushr64 \"!_i2f_m!\" \"1\" & set \"_i2f_m=!_RET!\" & set /a \"_i2f_exp+=1\")");
        lines.Add(")");
        lines.Add("set /a \"_i2f_sh=_i2f_neg*(-2147483647-1)\"");
        lines.Add("for /f \"tokens=1,2 delims=:\" %%A in (\"!_i2f_m!\") do (set \"_i2f_fh=%%A\" & set \"_i2f_fl=%%B\" & set /a \"_i2f_fh=_i2f_sh|(_i2f_exp<<20)|(_i2f_fh&1048575)\")");
        lines.Add("set \"_RET=!_i2f_fh!:!_i2f_fl!\"");
        lines.Add("goto :eof");
      }

      if (this._usedHelpers.Contains("f32_conv")) {
        lines.Add(":__ply_f32_to_f64");
        lines.Add("set \"_f32d_x=%~1\" & set /a \"_f32d_s=(_f32d_x>>31)&1, _f32d_e=(_f32d_x>>23)&255, _f32d_m=_f32d_x&8388607\"");
        lines.Add("set /a \"_f32d_sh=_f32d_s*(-2147483647-1)\"");
        lines.Add("if !_f32d_e! EQU 255 (");
        lines.Add("  if !_f32d_m! EQU 0 (set /a \"_f32d_dh=_f32d_sh|2146435072\" & set \"_RET=!_f32d_dh!:0\") else (set \"_RET=2146959360:0\")");
        lines.Add("  goto :eof");
        lines.Add(")");
        lines.Add("if !_f32d_e! EQU 0 (");
        lines.Add("  if !_f32d_m! EQU 0 (set \"_RET=!_f32d_sh!:0\" & goto :eof)");
        lines.Add("  set /a \"_f32d_de=897\" & goto :_f32d_sub");
        lines.Add(")");
        lines.Add("set /a \"_f32d_de=_f32d_e+896, _f32d_dh=_f32d_sh|(_f32d_de<<20)|(_f32d_m>>3), _f32d_dl=(_f32d_m&7)<<29\"");
        lines.Add("set \"_RET=!_f32d_dh!:!_f32d_dl!\" & goto :eof");
        lines.Add(":_f32d_sub");
        lines.Add("set /a \"_f32d_tb=_f32d_m&8388608\"");
        lines.Add("if !_f32d_tb! EQU 0 (set /a \"_f32d_m<<=1, _f32d_de-=1\" & goto :_f32d_sub)");
        lines.Add("set /a \"_f32d_m&=8388607, _f32d_dh=_f32d_sh|(_f32d_de<<20)|(_f32d_m>>3), _f32d_dl=(_f32d_m&7)<<29\"");
        lines.Add("set \"_RET=!_f32d_dh!:!_f32d_dl!\"");
        lines.Add("goto :eof");

        lines.Add(":__ply_f64_to_f32");
        lines.Add("for /f \"tokens=1,2 delims=:\" %%A in (\"%~1\") do (set \"_f64s_h=%%A\" & set \"_f64s_l=%%B\")");
        lines.Add("set /a \"_f64s_s=(_f64s_h>>31)&1, _f64s_e=(_f64s_h>>20)&2047, _f64s_mh=_f64s_h&1048575, _f64s_sh=_f64s_s*(-2147483647-1)\"");
        lines.Add("if !_f64s_e! EQU 2047 (");
        lines.Add("  set \"_RET=2143289344\"");
        lines.Add("  if !_f64s_mh! EQU 0 if !_f64s_l! EQU 0 set /a \"_RET=_f64s_sh|2139095040\"");
        lines.Add("  goto :eof");
        lines.Add(")");
        lines.Add("if !_f64s_e! EQU 0 if !_f64s_mh! EQU 0 if !_f64s_l! EQU 0 (set \"_RET=!_f64s_sh!\" & goto :eof)");
        lines.Add("set /a \"_f64s_fe=_f64s_e-896\"");
        lines.Add("if !_f64s_fe! GEQ 255 (set /a \"_RET=_f64s_sh|2139095040\" & goto :eof)");
        lines.Add("if !_f64s_fe! LEQ -24 (set \"_RET=!_f64s_sh!\" & goto :eof)");
        lines.Add("if !_f64s_fe! GTR 0 (");
        lines.Add("  set /a \"_f64s_m=(_f64s_mh<<3)|((_f64s_l>>29)&7), _f64s_g=(_f64s_l>>28)&1, _f64s_st=_f64s_l&268435455\"");
        lines.Add("  if !_f64s_g! EQU 1 (if !_f64s_st! NEQ 0 (set /a \"_f64s_m+=1\") else if !_f64s_m! NEQ 0 (set /a \"_f64s_tb=_f64s_m&1\" & if !_f64s_tb! EQU 1 set /a \"_f64s_m+=1\"))");
        lines.Add("  if !_f64s_m! GEQ 8388608 (set /a \"_f64s_m=0, _f64s_fe+=1\")");
        lines.Add("  if !_f64s_fe! GEQ 255 (set /a \"_RET=_f64s_sh|2139095040\") else (set /a \"_RET=_f64s_sh|(_f64s_fe<<23)|_f64s_m\")");
        lines.Add("  goto :eof");
        lines.Add(")");
        lines.Add("set /a \"_f64s_shf=1-_f64s_fe, _f64s_fm=8388608|(_f64s_mh<<3)|((_f64s_l>>29)&7), _f64s_st=_f64s_l&536870911\"");
        lines.Add("set /a \"_f64s_lo=_f64s_fm&((1<<_f64s_shf)-1), _f64s_m=_f64s_fm>>_f64s_shf, _f64s_g=(_f64s_lo>>(_f64s_shf-1))&1, _f64s_rem=_f64s_lo&((1<<(_f64s_shf-1))-1)\"");
        lines.Add("if !_f64s_g! EQU 1 (if !_f64s_rem! NEQ 0 (set /a \"_f64s_m+=1\") else if !_f64s_st! NEQ 0 (set /a \"_f64s_m+=1\") else (set /a \"_f64s_tb=_f64s_m&1\" & if !_f64s_tb! EQU 1 set /a \"_f64s_m+=1\"))");
        lines.Add("set /a \"_RET=_f64s_sh|_f64s_m\"");
        lines.Add("goto :eof");
      }
    }

  }

}
