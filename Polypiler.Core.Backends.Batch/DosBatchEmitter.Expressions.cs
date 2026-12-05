using System;
using System.Collections.Generic;
using System.Globalization;
using System.Linq;
using Polypiler.Core.IR;

namespace Polypiler.Core.Backends.Batch;

public static partial class DosBatchEmitter {

  private sealed partial class Writer {

    private sealed partial class FnEmitContext {

      public SlotRef EmitExpr(IrExpr expr, int slot) {
        switch (expr) {
          case IrConst c:
            return this.EmitConst(c, slot);
          case IrStrConst s: {
            var id = this._w.InternString(s.Value);
            var dst = this.GetTemp(slot, false);
            this._w.EmitLoadConst32(dst.Lo, id);
            return dst;
          }
          case IrConstRef cr:
            return this._w._constSlots[cr.Constant];
          case IrLocalRef lr:
            if (!this._captured.Contains(lr.Local) && !this._addrTaken.Contains(lr.Local))
              return this._locals[lr.Local];
            var lDst = this.GetTemp(slot, lr.Type.Integral.IsLong);
            this.EmitReadLocal(lr.Local, lDst);
            return lDst;
          case IrGlobalRef gr:
            return this._w._globalSlots[gr.Global];
          case IrNull or IrNone: {
            var dst = this.GetTemp(slot, false);
            this._w.EmitLoadConst32(dst.Lo, 0);
            return dst;
          }
          case IrSome some: {
            this._w.RequireMemory();
            var inner = this.EmitExpr(some.Value, slot);
            var innerTmp = this.GetTemp(slot, inner.Is64);
            this._w.EmitCopyValue(innerTmp, inner);
            this._w.EmitLoadConst32("R0", WordSize(some.Value.Type));
            this._w.CallL1("pmal");
            var ptr = this.GetTemp(slot + 2, false);
            this._w.EmitCopySlot32(ptr.Lo, "R0");
            this.EmitWriteCell(ptr.Lo, innerTmp);
            var dst = this.GetTemp(slot, false);
            this._w.EmitCopySlot32(dst.Lo, ptr.Lo);
            return dst;
          }
          case IrIsNone isNone:
            return this.EmitIsZeroExpr(isNone.Value, slot);
          case IrIsNull isNull:
            return this.EmitIsZeroExpr(isNull.Value, slot);
          case IrUnwrap unwrap: {
            this._w.RequireMemory();
            var opt = this.EmitExpr(unwrap.Value, slot);
            var optTmp = this.GetTemp(slot + 2, false);
            this._w.EmitCopySlot32(optTmp.Lo, opt.Lo);
            if (!unwrap.IsTested) {
              var ok = this._w.Label();
              this._w.EmitJumpIfNonZero32(optTmp.Lo, ok);
              this.EmitTrap(IrExceptionClass.InvalidOperationException, "MissingValue");
              this._w.Mark(ok);
            }

            var is64 = unwrap.Type.Integral.IsLong;
            var dst = this.GetTemp(slot, is64);
            this._w.EmitCopySlot32("R0", optTmp.Lo);
            this._w.EmitMemRead();
            if (is64) {
              this._w.EmitCopySlot32(dst.Hi!, "R0");
              this._w.EmitCopySlot32("R0", optTmp.Lo);
              this._w.EmitLoadConst32("R1", 1);
              this._w.CallL1("padd");
              this._w.EmitMemRead();
              this._w.EmitCopySlot32(dst.Lo, "R0");
            } else {
              this._w.EmitCopySlot32(dst.Lo, "R0");
            }

            return dst;
          }
          case IrCoalesce coalesce: {
            this._w.RequireMemory();
            var opt = this.EmitExpr(coalesce.Value, slot);
            var optTmp = this.GetTemp(slot + 2, false);
            this._w.EmitCopySlot32(optTmp.Lo, opt.Lo);
            var is64 = coalesce.Type.Integral.IsLong;
            var dst = this.GetTemp(slot, is64);
            var useFallback = this._w.Label();
            var done = this._w.Label();
            this._w.EmitJumpIfZero32(optTmp.Lo, useFallback);
            // Unwrap value from optTmp.
            if (coalesce.Value.Type.IsOptional) {
              this._w.EmitCopySlot32("R0", optTmp.Lo);
              this._w.EmitMemRead();
              if (is64) {
                this._w.EmitCopySlot32(dst.Hi!, "R0");
                this._w.EmitCopySlot32("R0", optTmp.Lo);
                this._w.EmitLoadConst32("R1", 1);
                this._w.CallL1("padd");
                this._w.EmitMemRead();
                this._w.EmitCopySlot32(dst.Lo, "R0");
              } else {
                this._w.EmitCopySlot32(dst.Lo, "R0");
              }
            } else {
              this._w.EmitCopySlot32(dst.Lo, optTmp.Lo);
            }

            this._w.Jump(done);
            this._w.Mark(useFallback);
            var fb = this.EmitExpr(coalesce.Fallback, slot + 3);
            this._w.EmitCopyValue(dst, fb);
            this._w.Mark(done);
            return dst;
          }
          case IrBind bind: {
            var val = this.EmitExpr(bind.Value, slot);
            this.EmitWriteLocal(bind.Local, val, copyStruct: true);
            return val;
          }
          case IrUnary unary:
            return this.EmitUnary(unary, slot);
          case IrBinary binary:
            return this.EmitBinary(binary, slot);
          case IrConvert convert:
            return this.EmitConvert(convert, slot);
          case IrConditional cond:
            return this.EmitConditional(cond, slot);
          case IrStep step:
            return this.EmitStep(step, slot);
          case IrNewArray newArr:
            return this.EmitNewArray(newArr, slot);
          case IrArrayLength arrLen:
            return this.EmitArrayLength(arrLen, slot);
          case IrArrayLoad arrLoad:
            return this.EmitArrayLoadRaw(arrLoad, slot, copyStruct: true);
          case IrStructNew sn:
            return this.EmitStructNew(sn, slot);
          case IrStructDefault sd:
            return this.EmitStructDefault(sd.Type.StructType!, slot);
          case IrFieldLoad fl:
            return this.EmitFieldLoad(fl, slot);
          case IrStructEquals se:
            return this.EmitStructEquals(se, slot);
          case IrNew creation:
            return this.EmitNewObject(creation, slot);
          case IrMethodCall mc:
            return this.EmitMethodCall(mc, slot);
          case IrReferenceEquals re:
            return this.EmitRefEquals(re.Left, re.Right, slot);
          case IrTypeTest tt:
            return this.EmitTypeTest(tt, slot);
          case IrCast cast:
            return this.EmitCast(cast, slot);
          case IrAsCast asCast:
            return this.EmitAsCast(asCast, slot);
          case IrCall call:
            return this.EmitCall(call, slot);
          case IrLambda lam:
            return this.EmitLambda(lam, slot);
          case IrFunctionRef fnRef:
            return this.EmitFunctionRef(fnRef, slot);
          case IrBoundMethod bound:
            return this.EmitBoundMethod(bound, slot);
          case IrInvoke invoke:
            return this.EmitInvoke(invoke, slot);
          case IrGenericEquals ge:
            return this.EmitGenericEquals(ge, slot);
          case IrGenericCompare gc:
            return this.EmitGenericCompare(gc, slot);
          case IrCollection col:
            return this.EmitCollection(col, slot);
          case IrArraySequence arrSeq:
            return this.EmitArraySequence(arrSeq, slot);
          case IrAsync asyncExpr:
            return this.EmitAsync(asyncExpr, slot);
          case IrAwait awaitExpr:
            return this.EmitExpr(awaitExpr.Operand, slot);
          case IrThrowExpression throwExpr:
            this.EmitThrow(throwExpr.Exception);
            return this.GetTemp(slot, throwExpr.Type.Integral.IsLong);
          case IrIntrinsic intrinsic:
            return this.EmitIntrinsic(intrinsic, slot);
          case IrForeignCall or IrLastError:
            throw new Refusal("foreign native interop call");
          default:
            throw new Refusal(expr.GetType().Name);
        }
      }

      private SlotRef EmitConst(IrConst c, int slot) {
        var integral = c.Type.Integral;
        if (integral.IsLong) {
          var dst = this.GetTemp(slot, true);
          var bits = unchecked((ulong)c.Value);
          this._w.EmitLoadConst32(dst.Hi!, unchecked((int)(bits >> 32)));
          this._w.EmitLoadConst32(dst.Lo, unchecked((int)bits));
          return dst;
        }

        var d32 = this.GetTemp(slot, false);
        var val = integral.Representation == IrType.Bool ? (c.Value == 0 ? 0 : 1) : unchecked((int)IrOperators.Wrap(integral, c.Value));
        this._w.EmitLoadConst32(d32.Lo, val);
        return d32;
      }

      private SlotRef EmitIsZeroExpr(IrExpr value, int slot) {
        var v = this.EmitExpr(value, slot);
        var dst = this.GetTemp(slot, false);
        var isZ = this._w.Label();
        var dn = this._w.Label();
        this._w.EmitJumpIfZero32(v.Lo, isZ);
        this._w.EmitLoadConst32(dst.Lo, 0);
        this._w.Jump(dn);
        this._w.Mark(isZ);
        this._w.EmitLoadConst32(dst.Lo, 1);
        this._w.Mark(dn);
        return dst;
      }

      private SlotRef EmitRefEquals(IrExpr leftExpr, IrExpr rightExpr, int slot) {
        var l = this.EmitExpr(leftExpr, slot);
        var lTmp = this.GetTemp(slot, l.Is64);
        this._w.EmitCopyValue(lTmp, l);
        var r = this.EmitExpr(rightExpr, slot + (l.Is64 ? 2 : 1));
        var dst = this.GetTemp(slot, false);
        var neq = this._w.Label();
        var dn = this._w.Label();
        for (var d = 0; d < _digitCount; ++d)
          this._w.Line($"IF NOT {Read(Digit(lTmp.Lo, d))}=={Read(Digit(r.Lo, d))} GOTO {neq}");
        if (l.Is64)
          for (var d = 0; d < _digitCount; ++d)
            this._w.Line($"IF NOT {Read(Digit(lTmp.Hi!, d))}=={Read(Digit(r.Hi!, d))} GOTO {neq}");
        this._w.EmitLoadConst32(dst.Lo, 1);
        this._w.Jump(dn);
        this._w.Mark(neq);
        this._w.EmitLoadConst32(dst.Lo, 0);
        this._w.Mark(dn);
        return dst;
      }

      private SlotRef EmitConditional(IrConditional cond, int slot) {
        var yes = this._w.Label();
        var no = this._w.Label();
        var end = this._w.Label();
        var dst = this.GetTemp(slot, cond.Type.Integral.IsLong);
        this.EmitBranch(cond.Condition, yes, no, slot);
        this._w.Mark(yes);
        var tVal = this.EmitExpr(cond.WhenTrue, slot + 2);
        this._w.EmitCopyValue(dst, tVal);
        this._w.Jump(end);
        this._w.Mark(no);
        var fVal = this.EmitExpr(cond.WhenFalse, slot + 2);
        this._w.EmitCopyValue(dst, fVal);
        this._w.Mark(end);
        return dst;
      }

      private void EmitBranch(IrExpr condition, string yes, string no, int slot) {
        if (condition is IrConst c && c.Type.Representation == IrType.Bool) {
          this._w.Jump(c.Value == 0 ? no : yes);
          return;
        }

        if (condition is IrUnary { Op: IrUnaryOp.LogicalNot } neg) {
          this.EmitBranch(neg.Operand, no, yes, slot);
          return;
        }

        if (condition is IrBinary { Op: IrBinaryOp.LogicalAnd } both) {
          var next = this._w.Label();
          this.EmitBranch(both.Left, next, no, slot);
          this._w.Mark(next);
          this.EmitBranch(both.Right, yes, no, slot);
          return;
        }

        if (condition is IrBinary { Op: IrBinaryOp.LogicalOr } either) {
          var next = this._w.Label();
          this.EmitBranch(either.Left, yes, next, slot);
          this._w.Mark(next);
          this.EmitBranch(either.Right, yes, no, slot);
          return;
        }

        // Fast zero-helper path for 32-bit Equal/NotEqual (keeps simple kernels tiny & exact!).
        if (condition is IrBinary { Op: IrBinaryOp.Equal or IrBinaryOp.NotEqual } eqBin && !eqBin.Left.Type.Integral.IsLong) {
          var (same, diff) = eqBin.Op == IrBinaryOp.Equal ? (yes, no) : (no, yes);
          var left = this.EmitExpr(eqBin.Left, slot);
          var right = this.EmitExpr(eqBin.Right, slot + 1);
          for (var d = 0; d < _digitCount; ++d)
            this._w.Line($"IF NOT {Read(Digit(left.Lo, d))}=={Read(Digit(right.Lo, d))} GOTO {diff}");
          this._w.Jump(same);
          return;
        }

        var v = this.EmitExpr(condition, slot);
        this._w.Line($"IF {Read(Digit(v.Lo, 7))}==1 GOTO {yes}");
        this._w.Jump(no);
      }

      private void EmitInlineAdd32(string dst, string left, string right) {
        this._w.RequireAdder();
        this._w.Set(_carry, "0");
        for (var d = _digitCount - 1; d >= 0; --d) {
          var resume = this._w.Label();
          this._w.Set(_continuation, resume);
          this._w.Jump($"A{Read(Digit(left, d))}{Read(Digit(right, d))}{Read(_carry)}");
          this._w.Mark(resume);
          this._w.Set(Digit(dst, d), Read(_digitResult));
        }
      }

      private SlotRef EmitUnary(IrUnary unary, int slot) {
        var operand = this.EmitExpr(unary.Operand, slot);
        var integral = unary.Type.Integral;
        if (unary.Op == IrUnaryOp.LogicalNot) {
          var dst = this.GetTemp(slot, false);
          var setOne = this._w.Label();
          var dn = this._w.Label();
          this._w.Line($"IF {Read(Digit(operand.Lo, 7))}==0 GOTO {setOne}");
          this._w.EmitLoadConst32(dst.Lo, 0);
          this._w.Jump(dn);
          this._w.Mark(setOne);
          this._w.EmitLoadConst32(dst.Lo, 1);
          this._w.Mark(dn);
          return dst;
        }

        if (integral.IsLong) {
          var dst = this.GetTemp(slot, true);
          this._w.EmitCopySlot32(this._w.Reg(0), operand.Hi!);
          this._w.EmitCopySlot32(this._w.Reg(1), operand.Lo);
          if (unary.Op == IrUnaryOp.BitNot) {
            this._w.ReserveVar("PLYX", 1);
            this._w.Set("PLYX", "N");
            this._w.CallL2("pbit64");
          } else {
            if (unary.Op == IrUnaryOp.NegateChecked) {
              var ok = this._w.Label();
              this._w.Line($"IF NOT %R00%==8 GOTO {ok}");
              for (var d = 1; d < 8; ++d)
                this._w.Line($"IF NOT {Read(Digit("R0", d))}==0 GOTO {ok}");
              for (var d = 0; d < 8; ++d)
                this._w.Line($"IF NOT {Read(Digit("R1", d))}==0 GOTO {ok}");
              this.EmitTrap(IrExceptionClass.OverflowException, "IntegerOverflow");
              this._w.Mark(ok);
            }

            this._w.CallL2("pneg64");
          }

          this._w.EmitCopySlot32(dst.Hi!, "R0");
          this._w.EmitCopySlot32(dst.Lo, "R1");
          return dst;
        }

        var d32 = this.GetTemp(slot, false);
        this._w.EmitCopySlot32(this._w.Reg(0), operand.Lo);
        if (unary.Op == IrUnaryOp.BitNot) {
          this._w.CallL1("pnot");
        } else {
          if (unary.Op == IrUnaryOp.NegateChecked) {
            var ok = this._w.Label();
            this._w.Line($"IF NOT %R00%==8 GOTO {ok}");
            for (var d = 1; d < 8; ++d)
              this._w.Line($"IF NOT {Read(Digit("R0", d))}==0 GOTO {ok}");
            this.EmitTrap(IrExceptionClass.OverflowException, "IntegerOverflow");
            this._w.Mark(ok);
          }

          this._w.CallL1("pneg");
        }

        this._w.EmitCopySlot32(d32.Lo, "R0");
        return d32;
      }

      private SlotRef EmitBinary(IrBinary binary, int slot) {
        if (binary.Op is IrBinaryOp.LogicalAnd or IrBinaryOp.LogicalOr) {
          var yes = this._w.Label();
          var no = this._w.Label();
          var end = this._w.Label();
          var dst = this.GetTemp(slot, false);
          this.EmitBranch(binary, yes, no, slot);
          this._w.Mark(yes);
          this._w.EmitLoadConst32(dst.Lo, 1);
          this._w.Jump(end);
          this._w.Mark(no);
          this._w.EmitLoadConst32(dst.Lo, 0);
          this._w.Mark(end);
          return dst;
        }

        var opType = binary.Left.Type.Integral;
        if (opType.IsLong)
          return this.EmitBinary64(binary, opType.IsSigned, slot);

        // Fast inline Add for simple 32-bit wrapping Add (zero R0/R1/PLYN1 overhead!).
        if (binary.Op == IrBinaryOp.Add) {
          var l = this.EmitExpr(binary.Left, slot);
          var r = this.EmitExpr(binary.Right, slot + 1);
          var dst = this.GetTemp(slot, false);
          this.EmitInlineAdd32(dst.Lo, l.Lo, r.Lo);
          return dst;
        }

        var lhs = this.EmitExpr(binary.Left, slot);
        var lSaved = this.GetTemp(slot, false);
        this._w.EmitCopySlot32(lSaved.Lo, lhs.Lo);
        var rhs = this.EmitExpr(binary.Right, slot + 1);
        var d32 = this.GetTemp(slot, false);

        this._w.EmitCopySlot32(this._w.Reg(0), lSaved.Lo);
        this._w.EmitCopySlot32(this._w.Reg(1), rhs.Lo);

        switch (binary.Op) {
          case IrBinaryOp.Subtract:
            this._w.CallL1("psub");
            this._w.EmitCopySlot32(d32.Lo, "R0");
            break;
          case IrBinaryOp.AddChecked:
            this.EmitCheckedAddSub32(isSub: false, opType.IsSigned, d32.Lo);
            break;
          case IrBinaryOp.SubtractChecked:
            this.EmitCheckedAddSub32(isSub: true, opType.IsSigned, d32.Lo);
            break;
          case IrBinaryOp.Multiply:
            this._w.CallL1("pmul");
            this._w.EmitCopySlot32(d32.Lo, "R0");
            break;
          case IrBinaryOp.MultiplyChecked:
            this.EmitCheckedMul32(opType.IsSigned, d32.Lo);
            break;
          case IrBinaryOp.Divide:
          case IrBinaryOp.Remainder:
            this._w.CallL1(opType.IsSigned ? "psdiv" : "pudiv");
            this.CheckUnwind();
            this._w.EmitCopySlot32(d32.Lo, binary.Op == IrBinaryOp.Remainder ? "R1" : "R0");
            break;
          case IrBinaryOp.And:
            this._w.CallL1("pand");
            this._w.EmitCopySlot32(d32.Lo, "R0");
            break;
          case IrBinaryOp.Or:
            this._w.CallL1("por");
            this._w.EmitCopySlot32(d32.Lo, "R0");
            break;
          case IrBinaryOp.Xor:
            this._w.CallL1("pxor");
            this._w.EmitCopySlot32(d32.Lo, "R0");
            break;
          case IrBinaryOp.ShiftLeft:
            this._w.CallL1("pshl");
            this._w.EmitCopySlot32(d32.Lo, "R0");
            break;
          case IrBinaryOp.ShiftRight when opType.IsSigned:
            this._w.CallL1("psar");
            this._w.EmitCopySlot32(d32.Lo, "R0");
            break;
          case IrBinaryOp.ShiftRight:
          case IrBinaryOp.ShiftRightLogical:
            this._w.CallL1("pshr");
            this._w.EmitCopySlot32(d32.Lo, "R0");
            break;
          case IrBinaryOp.Equal:
          case IrBinaryOp.NotEqual: {
            var neq = this._w.Label();
            var dn = this._w.Label();
            for (var d = 0; d < _digitCount; ++d)
              this._w.Line($"IF NOT {Read(Digit("R0", d))}=={Read(Digit("R1", d))} GOTO {neq}");
            this._w.EmitLoadConst32(d32.Lo, binary.Op == IrBinaryOp.Equal ? 1 : 0);
            this._w.Jump(dn);
            this._w.Mark(neq);
            this._w.EmitLoadConst32(d32.Lo, binary.Op == IrBinaryOp.Equal ? 0 : 1);
            this._w.Mark(dn);
            break;
          }
          default:
            this._w.CallL1(opType.IsSigned ? "pcmps" : "pcmpu");
            this.EmitCompareFlagToBool(binary.Op, d32.Lo);
            break;
        }

        return d32;
      }

      private void EmitCheckedAddSub32(bool isSub, bool isSigned, string dst) {
        if (!isSigned) {
          this._w.CallL1(isSub ? "psub" : "padd");
          var ok = this._w.Label();
          this._w.Line($"IF %PLYC%=={(isSub ? "1" : "0")} GOTO {ok}");
          this.EmitTrap(IrExceptionClass.OverflowException, "IntegerOverflow");
          this._w.Mark(ok);
          this._w.EmitCopySlot32(dst, "R0");
          return;
        }

        // Signed overflow: save sign bits of R0 (PLYX), R1 (PLYY); after op compare against sign of result (PLYK).
        this._w.ReserveVar("PLYX", 1);
        this._w.ReserveVar("PLYY", 1);
        this._w.ReserveVar("PLYK", 1);
        this._w.Set("PLYX", "0");
        this._w.Set("PLYY", "0");
        foreach (var hi in "89ABCDEF") {
          this._w.Line($"IF %R00%=={hi} SET PLYX=1");
          this._w.Line($"IF %R10%=={hi} SET PLYY=1");
        }

        this._w.CallL1(isSub ? "psub" : "padd");
        this._w.Set("PLYK", "0");
        foreach (var hi in "89ABCDEF")
          this._w.Line($"IF %R00%=={hi} SET PLYK=1");
        var okLbl = this._w.Label();
        if (isSub) {
          // Overflow iff PLYX != PLYY and PLYK != PLYX.
          this._w.Line($"IF %PLYX%==%PLYY% GOTO {okLbl}");
          this._w.Line($"IF %PLYK%==%PLYX% GOTO {okLbl}");
        } else {
          // Overflow iff PLYX == PLYY and PLYK != PLYX.
          this._w.Line($"IF NOT %PLYX%==%PLYY% GOTO {okLbl}");
          this._w.Line($"IF %PLYK%==%PLYX% GOTO {okLbl}");
        }

        this.EmitTrap(IrExceptionClass.OverflowException, "IntegerOverflow");
        this._w.Mark(okLbl);
        this._w.EmitCopySlot32(dst, "R0");
      }

      private void EmitCheckedMul32(bool isSigned, string dst) {
        if (!isSigned) {
          this._w.CallL1("pmulw");
          var ok = this._w.Label();
          this._w.EmitJumpIfZero32("R2", ok);
          this.EmitTrap(IrExceptionClass.OverflowException, "IntegerOverflow");
          this._w.Mark(ok);
          this._w.EmitCopySlot32(dst, "R0");
          return;
        }

        // Signed 32x32 checked: compute |a|*|b| into (R2, R0), check range.
        this._w.ReserveVar("PLYX", 1);
        this._w.ReserveVar("PLYY", 1);
        this._w.Set("PLYX", "0");
        this._w.Set("PLYY", "0");
        foreach (var hi in "89ABCDEF") {
          this._w.Line($"IF %R00%=={hi} SET PLYX=1");
          this._w.Line($"IF %R10%=={hi} SET PLYY=1");
        }

        var p1 = this._w.Label();
        this._w.Line($"IF %PLYX%==0 GOTO {p1}");
        this._w.CallL1("pneg");
        this._w.Mark(p1);
        var p2 = this._w.Label();
        this._w.Line($"IF %PLYY%==0 GOTO {p2}");
        var sv = this._w.Reg(6);
        this._w.EmitCopySlot32(sv, "R0");
        this._w.EmitCopySlot32("R0", "R1");
        this._w.CallL1("pneg");
        this._w.EmitCopySlot32("R1", "R0");
        this._w.EmitCopySlot32("R0", sv);
        this._w.Mark(p2);

        this._w.CallL1("pmulw");
        var hiOk = this._w.Label();
        this._w.EmitJumpIfZero32("R2", hiOk);
        this.EmitTrap(IrExceptionClass.OverflowException, "IntegerOverflow");
        this._w.Mark(hiOk);

        // Result is positive if PLYX == PLYY (must be <= 7FFFFFFF), negative if PLYX != PLYY (must be <= 80000000).
        var negRes = this._w.Label();
        var done = this._w.Label();
        this._w.Line($"IF NOT %PLYX%==%PLYY% GOTO {negRes}");
        // Positive: R00 must be 0..7.
        var posBad = this._w.Label();
        foreach (var hi in "89ABCDEF")
          this._w.Line($"IF %R00%=={hi} GOTO {posBad}");
        this._w.Jump(done);
        this._w.Mark(posBad);
        this.EmitTrap(IrExceptionClass.OverflowException, "IntegerOverflow");

        this._w.Mark(negRes);
        // Negative: R0 <= 0x80000000 (unsigned).
        this._w.EmitLoadConst32("R1", unchecked((int)0x80000000u));
        this._w.CallL1("pcmpu");
        var negOk = this._w.Label();
        this._w.Line($"IF NOT %PLYF%==G GOTO {negOk}");
        this.EmitTrap(IrExceptionClass.OverflowException, "IntegerOverflow");
        this._w.Mark(negOk);
        this._w.CallL1("pneg");
        this._w.Mark(done);
        this._w.EmitCopySlot32(dst, "R0");
      }

      private void EmitCompareFlagToBool(IrBinaryOp op, string dst) {
        var yes = this._w.Label();
        var dn = this._w.Label();
        switch (op) {
          case IrBinaryOp.Less: this._w.Line($"IF %PLYF%==L GOTO {yes}"); break;
          case IrBinaryOp.LessOrEqual: this._w.Line($"IF NOT %PLYF%==G GOTO {yes}"); break;
          case IrBinaryOp.Greater: this._w.Line($"IF %PLYF%==G GOTO {yes}"); break;
          case IrBinaryOp.GreaterOrEqual: this._w.Line($"IF NOT %PLYF%==L GOTO {yes}"); break;
        }

        this._w.EmitLoadConst32(dst, 0);
        this._w.Jump(dn);
        this._w.Mark(yes);
        this._w.EmitLoadConst32(dst, 1);
        this._w.Mark(dn);
      }

      private SlotRef EmitBinary64(IrBinary binary, bool isSigned, int slot) {
        var lhs = this.EmitExpr(binary.Left, slot);
        var lSaved = this.GetTemp(slot, true);
        this._w.EmitCopyValue(lSaved, lhs);
        var rhs = this.EmitExpr(binary.Right, slot + 2);
        var rIs64 = binary.Right.Type.Integral.IsLong;
        this._w.EmitCopySlot32(this._w.Reg(0), lSaved.Hi!);
        this._w.EmitCopySlot32(this._w.Reg(1), lSaved.Lo);
        if (rIs64) {
          this._w.EmitCopySlot32(this._w.Reg(2), rhs.Hi!);
          this._w.EmitCopySlot32(this._w.Reg(3), rhs.Lo);
        } else {
          this._w.EmitCopySlot32(this._w.Reg(2), rhs.Lo);
        }

        if (binary.Op >= IrBinaryOp.Equal) {
          var bDst = this.GetTemp(slot, false);
          if (binary.Op is IrBinaryOp.Equal or IrBinaryOp.NotEqual) {
            var neq = this._w.Label();
            var dn = this._w.Label();
            for (var d = 0; d < _digitCount; ++d) {
              this._w.Line($"IF NOT {Read(Digit("R0", d))}=={Read(Digit("R2", d))} GOTO {neq}");
              this._w.Line($"IF NOT {Read(Digit("R1", d))}=={Read(Digit("R3", d))} GOTO {neq}");
            }

            this._w.EmitLoadConst32(bDst.Lo, binary.Op == IrBinaryOp.Equal ? 1 : 0);
            this._w.Jump(dn);
            this._w.Mark(neq);
            this._w.EmitLoadConst32(bDst.Lo, binary.Op == IrBinaryOp.Equal ? 0 : 1);
            this._w.Mark(dn);
            return bDst;
          }

          this._w.CallL2(isSigned ? "pc64s" : "pc64u");
          this.EmitCompareFlagToBool(binary.Op, bDst.Lo);
          return bDst;
        }

        var d64 = this.GetTemp(slot, true);
        switch (binary.Op) {
          case IrBinaryOp.Add:
            this._w.CallL2("pa64");
            break;
          case IrBinaryOp.Subtract:
            this._w.CallL2("ps64");
            break;
          case IrBinaryOp.AddChecked:
          case IrBinaryOp.SubtractChecked: {
            var isSub = binary.Op == IrBinaryOp.SubtractChecked;
            if (!isSigned) {
              this._w.CallL2(isSub ? "ps64" : "pa64");
              var ok = this._w.Label();
              this._w.Line($"IF %PLYC%=={(isSub ? "1" : "0")} GOTO {ok}");
              this.EmitTrap(IrExceptionClass.OverflowException, "IntegerOverflow");
              this._w.Mark(ok);
            } else {
              this._w.ReserveVar("PLYX", 1);
              this._w.ReserveVar("PLYY", 1);
              this._w.ReserveVar("PLYK", 1);
              this._w.Set("PLYX", "0");
              this._w.Set("PLYY", "0");
              foreach (var hi in "89ABCDEF") {
                this._w.Line($"IF %R00%=={hi} SET PLYX=1");
                this._w.Line($"IF %R20%=={hi} SET PLYY=1");
              }

              this._w.CallL2(isSub ? "ps64" : "pa64");
              this._w.Set("PLYK", "0");
              foreach (var hi in "89ABCDEF")
                this._w.Line($"IF %R00%=={hi} SET PLYK=1");
              var ok = this._w.Label();
              if (isSub) {
                this._w.Line($"IF %PLYX%==%PLYY% GOTO {ok}");
                this._w.Line($"IF %PLYK%==%PLYX% GOTO {ok}");
              } else {
                this._w.Line($"IF NOT %PLYX%==%PLYY% GOTO {ok}");
                this._w.Line($"IF %PLYK%==%PLYX% GOTO {ok}");
              }

              this.EmitTrap(IrExceptionClass.OverflowException, "IntegerOverflow");
              this._w.Mark(ok);
            }

            break;
          }
          case IrBinaryOp.Multiply:
            this._w.CallL2("pm64");
            break;
          case IrBinaryOp.MultiplyChecked: {
            var rSaved = this.GetTemp(slot + 2, true);
            var prod = this.GetTemp(slot + 4, true);
            this._w.EmitCopySlot32(rSaved.Hi!, "R2");
            this._w.EmitCopySlot32(rSaved.Lo, "R3");
            this._w.CallL2("pm64");
            this._w.EmitCopySlot32(prod.Hi!, "R0");
            this._w.EmitCopySlot32(prod.Lo, "R1");
            var ok = this._w.Label();
            var lNz = this._w.Label();
            this._w.EmitJumpIfNonZero32(lSaved.Hi!, lNz);
            this._w.EmitJumpIfZero32(lSaved.Lo, ok);
            this._w.Mark(lNz);
            var rNz = this._w.Label();
            this._w.EmitJumpIfNonZero32(rSaved.Hi!, rNz);
            this._w.EmitJumpIfZero32(rSaved.Lo, ok);
            this._w.Mark(rNz);
            this._w.EmitCopySlot32("R0", prod.Hi!);
            this._w.EmitCopySlot32("R1", prod.Lo);
            this._w.EmitCopySlot32("R2", lSaved.Hi!);
            this._w.EmitCopySlot32("R3", lSaved.Lo);
            this._w.CallL2(isSigned ? "pd64s" : "pd64u");
            this.CheckUnwind();
            var bad = this._w.Label();
            for (var d = 0; d < _digitCount; ++d) {
              this._w.Line($"IF NOT {Read(Digit("R0", d))}=={Read(Digit(rSaved.Hi!, d))} GOTO {bad}");
              this._w.Line($"IF NOT {Read(Digit("R1", d))}=={Read(Digit(rSaved.Lo, d))} GOTO {bad}");
            }

            this._w.Jump(ok);
            this._w.Mark(bad);
            this.EmitTrap(IrExceptionClass.OverflowException, "IntegerOverflow");
            this._w.Mark(ok);
            this._w.EmitCopyValue(d64, prod);
            return d64;
          }
          case IrBinaryOp.Divide:
          case IrBinaryOp.Remainder:
            this._w.CallL2(isSigned ? "pd64s" : "pd64u");
            this.CheckUnwind();
            if (binary.Op == IrBinaryOp.Remainder) {
              this._w.EmitCopySlot32(d64.Hi!, "R2");
              this._w.EmitCopySlot32(d64.Lo, "R3");
              return d64;
            }

            break;
          case IrBinaryOp.And:
          case IrBinaryOp.Or:
          case IrBinaryOp.Xor:
            this._w.ReserveVar("PLYX", 1);
            this._w.Set("PLYX", binary.Op == IrBinaryOp.And ? "B" : binary.Op == IrBinaryOp.Or ? "O" : "X");
            this._w.CallL2("pbit64");
            break;
          case IrBinaryOp.ShiftLeft:
            this._w.CallL2("pshl64");
            break;
          case IrBinaryOp.ShiftRight when isSigned:
            this._w.CallL2("psar64");
            break;
          case IrBinaryOp.ShiftRight:
          case IrBinaryOp.ShiftRightLogical:
            this._w.CallL2("pshr64");
            break;
        }

        this._w.EmitCopySlot32(d64.Hi!, "R0");
        this._w.EmitCopySlot32(d64.Lo, "R1");
        return d64;
      }

      private SlotRef EmitConvert(IrConvert convert, int slot) {
        var operand = this.EmitExpr(convert.Operand, slot);
        var src = convert.Operand.Type.Integral;
        var dst = convert.Type.Integral;
        if (src == dst)
          return operand;

        var trap = convert.Contract == IrConversion.Trap;
        if (!src.IsLong && dst.IsLong) {
          var d64 = this.GetTemp(slot, true);
          this._w.EmitCopySlot32(d64.Lo, operand.Lo);
          if (src.IsSigned) {
            if (trap && !dst.IsSigned) {
              var ok = this._w.Label();
              foreach (var hi in "89ABCDEF")
                this._w.Line($"IF {Read(Digit(d64.Lo, 0))}=={hi} GOTO {this.EmitInlineOverflowJump()}");
              this._w.Mark(ok);
            }

            var isNeg = this._w.Label();
            var done = this._w.Label();
            foreach (var hi in "89ABCDEF")
              this._w.Line($"IF {Read(Digit(d64.Lo, 0))}=={hi} GOTO {isNeg}");
            this._w.EmitLoadConst32(d64.Hi!, 0);
            this._w.Jump(done);
            this._w.Mark(isNeg);
            this._w.EmitLoadConst32(d64.Hi!, -1);
            this._w.Mark(done);
          } else {
            this._w.EmitLoadConst32(d64.Hi!, 0);
          }

          return d64;
        }

        if (src.IsLong && !dst.IsLong) {
          var s64 = this.GetTemp(slot, true);
          this._w.EmitCopyValue(s64, operand);
          if (trap) {
            var max = (long)IrOperators.Maximum(dst);
            var cmp = src.IsSigned ? "pc64s" : "pc64u";
            this._w.EmitCopySlot32(this._w.Reg(0), s64.Hi!);
            this._w.EmitCopySlot32(this._w.Reg(1), s64.Lo);
            if (src.IsSigned) {
              var min = (long)IrOperators.Minimum(dst);
              this._w.EmitLoadConst32(this._w.Reg(2), unchecked((int)((ulong)min >> 32)));
              this._w.EmitLoadConst32(this._w.Reg(3), unchecked((int)(ulong)min));
              this._w.CallL2(cmp);
              var ok1 = this._w.Label();
              this._w.Line($"IF NOT %PLYF%==L GOTO {ok1}");
              this.EmitTrap(IrExceptionClass.OverflowException, "IntegerOverflow");
              this._w.Mark(ok1);
            }

            this._w.EmitLoadConst32(this._w.Reg(2), unchecked((int)((ulong)max >> 32)));
            this._w.EmitLoadConst32(this._w.Reg(3), unchecked((int)(ulong)max));
            this._w.CallL2(cmp);
            var ok2 = this._w.Label();
            this._w.Line($"IF NOT %PLYF%==G GOTO {ok2}");
            this.EmitTrap(IrExceptionClass.OverflowException, "IntegerOverflow");
            this._w.Mark(ok2);
          }

          var d32 = this.GetTemp(slot, false);
          this._w.EmitCopySlot32(d32.Lo, s64.Lo);
          this.EmitNarrowMask(dst, d32.Lo);
          return d32;
        }

        if (src.IsLong && dst.IsLong) {
          var d64 = this.GetTemp(slot, true);
          this._w.EmitCopyValue(d64, operand);
          if (trap && src.IsSigned != dst.IsSigned) {
            var bad = this._w.Label();
            var ok = this._w.Label();
            foreach (var hi in "89ABCDEF")
              this._w.Line($"IF {Read(Digit(d64.Hi!, 0))}=={hi} GOTO {bad}");
            this._w.Jump(ok);
            this._w.Mark(bad);
            this.EmitTrap(IrExceptionClass.OverflowException, "IntegerOverflow");
            this._w.Mark(ok);
          }

          return d64;
        }

        // 32-bit or narrower -> 32-bit or narrower.
        var res32 = this.GetTemp(slot, false);
        this._w.EmitCopySlot32(res32.Lo, operand.Lo);
        if (trap && !IrOperators.Contains(dst, src)) {
          this._w.EmitCopySlot32(this._w.Reg(0), res32.Lo);
          if (src == IrType.U32) {
            this._w.EmitLoadConst32(this._w.Reg(1), unchecked((int)(long)IrOperators.Maximum(dst)));
            this._w.CallL1("pcmpu");
            var ok = this._w.Label();
            this._w.Line($"IF NOT %PLYF%==G GOTO {ok}");
            this.EmitTrap(IrExceptionClass.OverflowException, "IntegerOverflow");
            this._w.Mark(ok);
          } else {
            var min = (int)IrOperators.Minimum(dst);
            var max = dst == IrType.U32 ? int.MaxValue : (int)IrOperators.Maximum(dst);
            this._w.EmitLoadConst32(this._w.Reg(1), min);
            this._w.CallL1("pcmps");
            var ok1 = this._w.Label();
            this._w.Line($"IF NOT %PLYF%==L GOTO {ok1}");
            this.EmitTrap(IrExceptionClass.OverflowException, "IntegerOverflow");
            this._w.Mark(ok1);
            this._w.EmitLoadConst32("R1", max);
            this._w.CallL1("pcmps");
            var ok2 = this._w.Label();
            this._w.Line($"IF NOT %PLYF%==G GOTO {ok2}");
            this.EmitTrap(IrExceptionClass.OverflowException, "IntegerOverflow");
            this._w.Mark(ok2);
          }
        }

        this.EmitNarrowMask(dst, res32.Lo);
        return res32;
      }

      private string EmitInlineOverflowJump() {
        var trapHere = this._w.Label();
        var skip = this._w.Label();
        this._w.Jump(skip);
        this._w.Mark(trapHere);
        this.EmitTrap(IrExceptionClass.OverflowException, "IntegerOverflow");
        this._w.Mark(skip);
        return trapHere;
      }

      private void EmitNarrowMask(IrType integral, string slot) {
        switch (integral.Kind) {
          case IrTypeKind.U8:
            for (var d = 0; d < 6; ++d)
              this._w.Set(Digit(slot, d), "0");
            break;
          case IrTypeKind.I8: {
            var neg = this._w.Label();
            var dn = this._w.Label();
            foreach (var hi in "89ABCDEF")
              this._w.Line($"IF {Read(Digit(slot, 6))}=={hi} GOTO {neg}");
            for (var d = 0; d < 6; ++d) this._w.Set(Digit(slot, d), "0");
            this._w.Jump(dn);
            this._w.Mark(neg);
            for (var d = 0; d < 6; ++d) this._w.Set(Digit(slot, d), "F");
            this._w.Mark(dn);
            break;
          }
          case IrTypeKind.U16:
            for (var d = 0; d < 4; ++d)
              this._w.Set(Digit(slot, d), "0");
            break;
          case IrTypeKind.I16: {
            var neg = this._w.Label();
            var dn = this._w.Label();
            foreach (var hi in "89ABCDEF")
              this._w.Line($"IF {Read(Digit(slot, 4))}=={hi} GOTO {neg}");
            for (var d = 0; d < 4; ++d) this._w.Set(Digit(slot, d), "0");
            this._w.Jump(dn);
            this._w.Mark(neg);
            for (var d = 0; d < 4; ++d) this._w.Set(Digit(slot, d), "F");
            this._w.Mark(dn);
            break;
          }
        }
      }

      private SlotRef EmitStep(IrStep step, int slot) {
        var integral = step.Type.Integral;
        var isLong = integral.IsLong;
        var oldSlot = this.GetTemp(slot, isLong);
        var newSlot = this.GetTemp(slot + 2, isLong);

        if (step.Target is IrLocalRef lr) {
          this.EmitReadLocal(lr.Local, oldSlot);
          this.EmitComputeStep(oldSlot, newSlot, integral, step.Increment, step.Trap);
          this.EmitWriteLocal(lr.Local, newSlot, copyStruct: false);
        } else if (step.Target is IrArrayLoad load) {
          var arr = this.EmitExpr(load.Array, slot + 4);
          var arrTmp = this.GetTemp(slot + 4, false);
          this._w.EmitCopySlot32(arrTmp.Lo, arr.Lo);
          var idx = this.EmitExpr(load.Index, slot + 5);
          var idxTmp = this.GetTemp(slot + 5, false);
          this._w.EmitCopySlot32(idxTmp.Lo, idx.Lo);
          this.EmitNullCheck(arrTmp.Lo);
          this._w.EmitCopySlot32("R0", arrTmp.Lo);
          this._w.EmitMemRead();
          var lenTmp = this.GetTemp(slot + 6, false);
          this._w.EmitCopySlot32(lenTmp.Lo, "R0");
          this.EmitBoundsCheck(idxTmp.Lo, lenTmp.Lo, IrExceptionClass.IndexOutOfRangeException, "IndexOutOfRange");
          var elemWords = WordSize(step.Type);
          this.EmitReadArrayElement(arrTmp.Lo, idxTmp.Lo, elemWords, oldSlot);
          this.EmitComputeStep(oldSlot, newSlot, integral, step.Increment, step.Trap);
          this.EmitWriteArrayElement(arrTmp.Lo, idxTmp.Lo, elemWords, newSlot);
        }

        return step.Postfix ? oldSlot : newSlot;
      }

      private void EmitComputeStep(SlotRef oldSlot, SlotRef newSlot, IrType integral, bool inc, bool trap) {
        if (integral.IsLong) {
          if (trap) {
            var limit = inc ? (ulong)IrOperators.Maximum(integral) : (ulong)IrOperators.Minimum(integral);
            var hi = unchecked((uint)(limit >> 32)).ToString("X8", CultureInfo.InvariantCulture);
            var lo = unchecked((uint)limit).ToString("X8", CultureInfo.InvariantCulture);
            var ok = this._w.Label();
            for (var d = 0; d < _digitCount; ++d) {
              this._w.Line($"IF NOT {Read(Digit(oldSlot.Hi!, d))}=={hi[d]} GOTO {ok}");
              this._w.Line($"IF NOT {Read(Digit(oldSlot.Lo, d))}=={lo[d]} GOTO {ok}");
            }

            this.EmitTrap(IrExceptionClass.OverflowException, "IntegerOverflow");
            this._w.Mark(ok);
          }

          this._w.EmitCopySlot32(this._w.Reg(0), oldSlot.Hi!);
          this._w.EmitCopySlot32(this._w.Reg(1), oldSlot.Lo);
          this._w.EmitLoadConst32(this._w.Reg(2), 0);
          this._w.EmitLoadConst32(this._w.Reg(3), 1);
          this._w.CallL2(inc ? "pa64" : "ps64");
          this._w.EmitCopySlot32(newSlot.Hi!, "R0");
          this._w.EmitCopySlot32(newSlot.Lo, "R1");
          return;
        }

        if (trap) {
          var limit = unchecked((uint)(inc ? (int)IrOperators.Maximum(integral) : (int)IrOperators.Minimum(integral)))
            .ToString("X8", CultureInfo.InvariantCulture);
          var ok = this._w.Label();
          for (var d = 0; d < _digitCount; ++d)
            this._w.Line($"IF NOT {Read(Digit(oldSlot.Lo, d))}=={limit[d]} GOTO {ok}");
          this.EmitTrap(IrExceptionClass.OverflowException, "IntegerOverflow");
          this._w.Mark(ok);
        }

        this._w.EmitCopySlot32(this._w.Reg(0), oldSlot.Lo);
        this._w.EmitLoadConst32(this._w.Reg(1), 1);
        this._w.CallL1(inc ? "padd" : "psub");
        this._w.EmitCopySlot32(newSlot.Lo, "R0");
        this.EmitNarrowMask(integral, newSlot.Lo);
      }

      private SlotRef EmitNewArray(IrNewArray newArr, int slot) {
        this._w.RequireMemory();
        var len = this.EmitExpr(newArr.Length, slot);
        var lenTmp = this.GetTemp(slot, false);
        this._w.EmitCopySlot32(lenTmp.Lo, len.Lo);
        // Negative length traps OverflowException.
        var ok = this._w.Label();
        var bad = this._w.Label();
        foreach (var hi in "89ABCDEF")
          this._w.Line($"IF {Read(Digit(lenTmp.Lo, 0))}=={hi} GOTO {bad}");
        this._w.Jump(ok);
        this._w.Mark(bad);
        this.EmitTrap(IrExceptionClass.OverflowException, "IntegerOverflow");
        this._w.Mark(ok);

        var elemType = newArr.Type.Element!;
        var elemWords = WordSize(elemType);
        this._w.EmitCopySlot32("R0", lenTmp.Lo);
        if (elemWords == 2) {
          this._w.EmitCopySlot32("R1", lenTmp.Lo);
          this._w.CallL1("padd");
        }

        this._w.EmitLoadConst32("R1", 1);
        this._w.CallL1("padd");
        this._w.CallL1("pmal");
        this.CheckUnwind();
        var arrSlot = this.GetTemp(slot + 1, false);
        this._w.EmitCopySlot32(arrSlot.Lo, "R0");
        // Write length at arr + 0 (elements are already zero-initialized by PMAL!).
        this._w.EmitCopySlot32("R1", arrSlot.Lo);
        this._w.EmitCopySlot32("R0", lenTmp.Lo);
        this._w.EmitMemWrite();

        if (elemType.IsStruct) {
          var idx = this.GetTemp(slot + 2, false);
          this._w.EmitLoadConst32(idx.Lo, 0);
          var lp = this._w.Label();
          var dn = this._w.Label();
          this._w.Mark(lp);
          this._w.EmitCopySlot32("R0", idx.Lo);
          this._w.EmitCopySlot32("R1", lenTmp.Lo);
          this._w.CallL1("pcmpu");
          this._w.Line($"IF NOT %PLYF%==L GOTO {dn}");
          var def = this.EmitStructDefault(elemType.StructType!, slot + 3);
          this.EmitWriteArrayElement(arrSlot.Lo, idx.Lo, 1, def);
          this._w.EmitCopySlot32("R0", idx.Lo);
          this._w.EmitLoadConst32("R1", 1);
          this._w.CallL1("padd");
          this._w.EmitCopySlot32(idx.Lo, "R0");
          this._w.Jump(lp);
          this._w.Mark(dn);
        }

        var dst = this.GetTemp(slot, false);
        this._w.EmitCopySlot32(dst.Lo, arrSlot.Lo);
        return dst;
      }

      private SlotRef EmitArrayLength(IrArrayLength arrLen, int slot) {
        this._w.RequireMemory();
        var arr = this.EmitExpr(arrLen.Array, slot);
        this.EmitNullCheck(arr.Lo);
        this._w.EmitCopySlot32("R0", arr.Lo);
        this._w.EmitMemRead();
        var dst = this.GetTemp(slot, false);
        this._w.EmitCopySlot32(dst.Lo, "R0");
        return dst;
      }

      private void EmitReadArrayElement(string arrPtrSlot, string idxSlot, int elemWords, SlotRef dst) {
        this._w.EmitCopySlot32("R0", idxSlot);
        if (elemWords == 2) {
          this._w.EmitCopySlot32("R1", idxSlot);
          this._w.CallL1("padd");
        }

        this._w.EmitLoadConst32("R1", 1);
        this._w.CallL1("padd");
        this._w.EmitCopySlot32("R1", arrPtrSlot);
        this._w.CallL1("padd");
        if (elemWords == 2) {
          var addrTmp = this._w.Reg(7);
          this._w.EmitCopySlot32(addrTmp, "R0");
          this._w.EmitMemRead();
          this._w.EmitCopySlot32(dst.Hi!, "R0");
          this._w.EmitCopySlot32("R0", addrTmp);
          this._w.EmitLoadConst32("R1", 1);
          this._w.CallL1("padd");
          this._w.EmitMemRead();
          this._w.EmitCopySlot32(dst.Lo, "R0");
        } else {
          this._w.EmitMemRead();
          this._w.EmitCopySlot32(dst.Lo, "R0");
        }
      }

      private SlotRef EmitArrayLoadRaw(IrArrayLoad load, int slot, bool copyStruct) {
        this._w.RequireMemory();
        var arr = this.EmitExpr(load.Array, slot);
        var arrTmp = this.GetTemp(slot + 2, false);
        this._w.EmitCopySlot32(arrTmp.Lo, arr.Lo);
        var idx = this.EmitExpr(load.Index, slot + 3);
        var idxTmp = this.GetTemp(slot + 3, false);
        this._w.EmitCopySlot32(idxTmp.Lo, idx.Lo);
        var elemWords = WordSize(load.Type);
        var dst = this.GetTemp(slot, elemWords == 2);

        if (load.Array.Type.IsView) {
          var baseArr = this.GetTemp(slot + 4, false);
          var viewOff = this.GetTemp(slot + 5, false);
          var viewLen = this.GetTemp(slot + 6, false);
          this._w.EmitCopySlot32("R0", arrTmp.Lo);
          this._w.EmitMemRead();
          this._w.EmitCopySlot32(baseArr.Lo, "R0");
          this._w.EmitCopySlot32("R0", arrTmp.Lo);
          this._w.EmitLoadConst32("R1", 1);
          this._w.CallL1("padd");
          this._w.EmitMemRead();
          this._w.EmitCopySlot32(viewOff.Lo, "R0");
          this._w.EmitCopySlot32("R0", arrTmp.Lo);
          this._w.EmitLoadConst32("R1", 2);
          this._w.CallL1("padd");
          this._w.EmitMemRead();
          this._w.EmitCopySlot32(viewLen.Lo, "R0");
          this.EmitBoundsCheck(idxTmp.Lo, viewLen.Lo, IrExceptionClass.IndexOutOfRangeException, "IndexOutOfRange");
          this._w.EmitCopySlot32("R0", viewOff.Lo);
          this._w.EmitCopySlot32("R1", idxTmp.Lo);
          this._w.CallL1("padd");
          this.EmitReadArrayElement(baseArr.Lo, "R0", elemWords, dst);
        } else {
          this.EmitNullCheck(arrTmp.Lo);
          this._w.EmitCopySlot32("R0", arrTmp.Lo);
          this._w.EmitMemRead();
          var lenTmp = this.GetTemp(slot + 4, false);
          this._w.EmitCopySlot32(lenTmp.Lo, "R0");
          this.EmitBoundsCheck(idxTmp.Lo, lenTmp.Lo, IrExceptionClass.IndexOutOfRangeException, "IndexOutOfRange");
          this.EmitReadArrayElement(arrTmp.Lo, idxTmp.Lo, elemWords, dst);
        }

        if (copyStruct && load.Type.IsStruct) {
          var copied = this.EmitStructCopyValue(load.Type.StructType!, dst.Lo);
          this._w.EmitCopySlot32(dst.Lo, copied);
        }

        return dst;
      }

      private string EmitStructCopyValue(IrStructType st, string srcSlot) {
        this._w._neededStructCopies.Add(st);
        this._w.EmitCopySlot32(this._w.ArgReg(0), srcSlot);
        var res = this._w.Label();
        this._w.Set(_retAddr, res);
        this._w.Jump($"RC{this._w._structIds[st]:X3}");
        this._w.Mark(res);
        return "R0";
      }

      private SlotRef EmitStructNew(IrStructNew sn, int slot) {
        this._w.RequireMemory();
        var st = sn.Type.StructType!;
        var argSlots = new SlotRef[sn.Arguments.Count];
        var nextSlot = slot + 1;
        for (var i = 0; i < sn.Arguments.Count; ++i) {
          var v = this.EmitExpr(sn.Arguments[i], nextSlot);
          var saved = this.GetTemp(nextSlot, v.Is64);
          this._w.EmitCopyValue(saved, v);
          argSlots[i] = saved;
          nextSlot += v.Is64 ? 2 : 1;
        }

        this._w.EmitLoadConst32("R0", this._w._structSizes[st]);
        this._w.CallL1("pmal");
        var dst = this.GetTemp(slot, false);
        this._w.EmitCopySlot32(dst.Lo, "R0");
        for (var i = 0; i < st.Fields.Count; ++i) {
          var field = st.Fields[i];
          var val = argSlots[i];
          if (field.Type.IsStruct) {
            var copied = this.EmitStructCopyValue(field.Type.StructType!, val.Lo);
            var copyTmp = this.GetTemp(nextSlot, false);
            this._w.EmitCopySlot32(copyTmp.Lo, copied);
            val = copyTmp;
          }
          this.EmitWriteCellOffset(dst.Lo, this._w._fieldOffsets[field], val);
        }

        return dst;
      }

      private SlotRef EmitStructDefault(IrStructType st, int slot) {
        this._w.RequireMemory();
        this._w.EmitLoadConst32("R0", this._w._structSizes[st]);
        this._w.CallL1("pmal");
        var dst = this.GetTemp(slot, false);
        this._w.EmitCopySlot32(dst.Lo, "R0");
        foreach (var field in st.Fields) {
          if (field.Type.IsStruct) {
            var nested = this.EmitStructDefault(field.Type.StructType!, slot + 1);
            this.EmitWriteCellOffset(dst.Lo, this._w._fieldOffsets[field], nested);
          }
        }

        return dst;
      }

      private SlotRef EmitFieldLoad(IrFieldLoad fl, int slot) {
        this._w.RequireMemory();
        var target = fl.Target.Type.IsObject ? this.EmitExpr(fl.Target, slot) : this.EmitPlaceAddress(fl.Target, slot);
        var tgtTmp = this.GetTemp(slot + 2, false);
        this._w.EmitCopySlot32(tgtTmp.Lo, target.Lo);
        if (fl.Target.Type.IsObject)
          this.EmitNullCheck(tgtTmp.Lo);
        var off = (fl.Target.Type.IsObject ? 1 : 0) + this._w._fieldOffsets[fl.Field];
        var is64 = fl.Type.Integral.IsLong;
        var dst = this.GetTemp(slot, is64);
        this._w.EmitCopySlot32("R0", tgtTmp.Lo);
        this._w.EmitLoadConst32("R1", off);
        this._w.CallL1("padd");
        this._w.EmitMemRead();
        if (is64) {
          this._w.EmitCopySlot32(dst.Hi!, "R0");
          this._w.EmitCopySlot32("R0", tgtTmp.Lo);
          this._w.EmitLoadConst32("R1", off + 1);
          this._w.CallL1("padd");
          this._w.EmitMemRead();
          this._w.EmitCopySlot32(dst.Lo, "R0");
        } else {
          this._w.EmitCopySlot32(dst.Lo, "R0");
          if (fl.Type.IsStruct) {
            var copied = this.EmitStructCopyValue(fl.Type.StructType!, dst.Lo);
            this._w.EmitCopySlot32(dst.Lo, copied);
          }
        }

        return dst;
      }

      private SlotRef EmitStructEquals(IrStructEquals eq, int slot) {
        var l = this.EmitExpr(eq.Left, slot);
        var lTmp = this.GetTemp(slot, false);
        this._w.EmitCopySlot32(lTmp.Lo, l.Lo);
        var r = this.EmitExpr(eq.Right, slot + 1);
        this._w.EmitCopySlot32(this._w.ArgReg(0), lTmp.Lo);
        this._w.EmitCopySlot32(this._w.ArgReg(1), r.Lo);
        var res = this._w.Label();
        this._w.Set(_retAddr, res);
        if (eq.Left.Type.StructType is { } st) {
          this._w._neededStructEqs.Add(st);
          this._w.Jump($"RE{this._w._structIds[st]:X3}");
        } else {
          var cl = eq.Left.Type.ClassType!;
          this._w._neededRecordEqs.Add(cl);
          this._w.Jump($"RQ{this._w._classIds[cl]:X3}");
        }

        this._w.Mark(res);
        var dst = this.GetTemp(slot, false);
        this._w.EmitCopySlot32(dst.Lo, "R0");
        return dst;
      }

      private SlotRef EmitNewObject(IrNew creation, int slot) {
        this._w.RequireMemory();
        var cl = creation.Type.ClassType!;
        var argSlots = new SlotRef[creation.Arguments.Count];
        var nextSlot = slot + 1;
        for (var i = 0; i < creation.Arguments.Count; ++i) {
          var v = this.EmitExpr(creation.Arguments[i], nextSlot);
          var saved = this.GetTemp(nextSlot, v.Is64);
          this._w.EmitCopyValue(saved, v);
          argSlots[i] = saved;
          nextSlot += v.Is64 ? 2 : 1;
        }

        this._w.EmitLoadConst32("R0", this._w._classSizes[cl]);
        this._w.CallL1("pmal");
        var objSlot = this.GetTemp(slot, false);
        this._w.EmitCopySlot32(objSlot.Lo, "R0");
        // Write classId at offset 0.
        this._w.EmitCopySlot32("R1", objSlot.Lo);
        this._w.EmitLoadConst32("R0", this._w._classIds[cl]);
        this._w.EmitMemWrite();
        // Default-initialize struct fields.
        foreach (var field in cl.AllFields) {
          if (field.Type.IsStruct) {
            var nested = this.EmitStructDefault(field.Type.StructType!, nextSlot);
            this.EmitWriteCellOffset(objSlot.Lo, 1 + this._w._fieldOffsets[field], nested);
          }
        }

        if (IrExceptionClass.IsLibrary(creation.Constructor)) {
          this.EmitLibraryExceptionCtor(cl, objSlot.Lo, argSlots);
          return objSlot;
        }

        this._w.EmitCopySlot32(this._w.ArgReg(0), objSlot.Lo);
        var argWord = 1;
        foreach (var a in argSlots) {
          if (a.Is64) {
            this._w.EmitCopySlot32(this._w.ArgReg(argWord++), a.Hi!);
            this._w.EmitCopySlot32(this._w.ArgReg(argWord++), a.Lo);
          } else {
            this._w.EmitCopySlot32(this._w.ArgReg(argWord++), a.Lo);
          }
        }

        var res = this._w.Label();
        this._w.Set(_retAddr, res);
        this._w.Jump(FnLabel(this._w._functionIds[creation.Constructor.Function]));
        this._w.Mark(res);
        this.CheckUnwind();
        return objSlot;
      }

      private void EmitLibraryExceptionCtor(IrClassType ownerClass, string objSlot, SlotRef[] args) {
        if (args.Length >= 1) {
          this.EmitWriteCellOffset(objSlot, 1, args[0]);
        } else {
          var sid = this._w.InternString(IrExceptionClass.DefaultMessage(ownerClass));
          var tmp = this.GetTemp(8, false);
          this._w.EmitLoadConst32(tmp.Lo, sid);
          this.EmitWriteCellOffset(objSlot, 1, tmp);
        }

        if (args.Length >= 2)
          this.EmitWriteCellOffset(objSlot, 2, args[1]);
      }

      private SlotRef EmitMethodCall(IrMethodCall call, int slot) {
        var argSlots = new List<SlotRef>(call.Arguments.Count + 1);
        var nextSlot = slot;
        if (call.Target is { } target) {
          var t = this.EmitExpr(target, nextSlot);
          var tSaved = this.GetTemp(nextSlot, false);
          this._w.EmitCopySlot32(tSaved.Lo, t.Lo);
          this.EmitNullCheck(tSaved.Lo);
          argSlots.Add(tSaved);
          ++nextSlot;
        }

        foreach (var arg in call.Arguments) {
          var a = this.EmitExpr(arg, nextSlot);
          var aSaved = this.GetTemp(nextSlot, a.Is64);
          this._w.EmitCopyValue(aSaved, a);
          argSlots.Add(aSaved);
          nextSlot += a.Is64 ? 2 : 1;
        }

        var argWord = 0;
        foreach (var a in argSlots) {
          if (a.Is64) {
            this._w.EmitCopySlot32(this._w.ArgReg(argWord++), a.Hi!);
            this._w.EmitCopySlot32(this._w.ArgReg(argWord++), a.Lo);
          } else {
            this._w.EmitCopySlot32(this._w.ArgReg(argWord++), a.Lo);
          }
        }

        string targetLabel;
        if (call.Kind == IrMethodCallKind.Virtual) {
          var root = call.Method.Root;
          this._w._neededVirtualDispatch.Add(root);
          targetLabel = $"VD{this._w._virtualSlotIds[root]:X3}";
        } else if (call.Kind == IrMethodCallKind.Interface) {
          this._w._neededInterfaceDispatch.Add(call.Method);
          targetLabel = $"ID{this._w._interfaceMethodIds[call.Method]:X3}";
        } else {
          targetLabel = FnLabel(this._w._functionIds[call.Method.Function]);
        }

        var res = this._w.Label();
        this._w.Set(_retAddr, res);
        this._w.Jump(targetLabel);
        this._w.Mark(res);
        this.CheckUnwind();
        if (call.Type.Representation == IrType.Void)
          return new("R0");
        var dst = this.GetTemp(slot, call.Type.Integral.IsLong);
        if (dst.Is64) {
          this._w.EmitCopySlot32(dst.Hi!, "R0");
          this._w.EmitCopySlot32(dst.Lo, "R1");
        } else {
          this._w.EmitCopySlot32(dst.Lo, "R0");
        }

        return dst;
      }

      private SlotRef EmitTypeTest(IrTypeTest test, int slot) {
        this._w._needsIsa = true;
        this._w.RequireMemory();
        var obj = this.EmitExpr(test.Value, slot);
        var objTmp = this.GetTemp(slot, false);
        this._w.EmitCopySlot32(objTmp.Lo, obj.Lo);
        var tid = test.Target.ClassType is { } cl ? this._w._classIds[cl] : this._w._interfaceIds[test.Target.InterfaceType!];
        var dst = this.GetTemp(slot, false);
        var isNull = this._w.Label();
        var dn = this._w.Label();
        this._w.EmitJumpIfZero32(objTmp.Lo, isNull);
        this._w.EmitCopySlot32("R0", objTmp.Lo);
        this._w.EmitMemRead();
        this._w.EmitLoadConst32("R1", tid);
        this._w.CallL2("tisa");
        this._w.EmitLoadConst32(dst.Lo, 0);
        this._w.Line($"IF %PLYF%==1 SET {Digit(dst.Lo, 7)}=1");
        this._w.Jump(dn);
        this._w.Mark(isNull);
        this._w.EmitLoadConst32(dst.Lo, 0);
        this._w.Mark(dn);
        return dst;
      }

      private SlotRef EmitCast(IrCast cast, int slot) {
        this._w._needsIsa = true;
        this._w.RequireMemory();
        var obj = this.EmitExpr(cast.Value, slot);
        var objTmp = this.GetTemp(slot, false);
        this._w.EmitCopySlot32(objTmp.Lo, obj.Lo);
        var tid = cast.Type.ClassType is { } cl ? this._w._classIds[cl] : this._w._interfaceIds[cast.Type.InterfaceType!];
        var ok = this._w.Label();
        this._w.EmitJumpIfZero32(objTmp.Lo, ok);
        this._w.EmitCopySlot32("R0", objTmp.Lo);
        this._w.EmitMemRead();
        this._w.EmitLoadConst32("R1", tid);
        this._w.CallL2("tisa");
        this._w.Line($"IF %PLYF%==1 GOTO {ok}");
        this.EmitTrap(IrExceptionClass.InvalidCastException, "InvalidCast");
        this._w.Mark(ok);
        return objTmp;
      }

      private SlotRef EmitAsCast(IrAsCast cast, int slot) {
        this._w._needsIsa = true;
        this._w.RequireMemory();
        var obj = this.EmitExpr(cast.Value, slot);
        var objTmp = this.GetTemp(slot, false);
        this._w.EmitCopySlot32(objTmp.Lo, obj.Lo);
        var tid = cast.Type.ClassType is { } cl ? this._w._classIds[cl] : this._w._interfaceIds[cast.Type.InterfaceType!];
        var dn = this._w.Label();
        this._w.EmitJumpIfZero32(objTmp.Lo, dn);
        this._w.EmitCopySlot32("R0", objTmp.Lo);
        this._w.EmitMemRead();
        this._w.EmitLoadConst32("R1", tid);
        this._w.CallL2("tisa");
        this._w.Line($"IF %PLYF%==1 GOTO {dn}");
        this._w.EmitLoadConst32(objTmp.Lo, 0);
        this._w.Mark(dn);
        return objTmp;
      }

      private SlotRef EmitCall(IrCall call, int slot) {
        var argSlots = new SlotRef[call.Arguments.Count];
        var nextSlot = slot;
        for (var i = 0; i < call.Arguments.Count; ++i) {
          var a = this.EmitExpr(call.Arguments[i], nextSlot);
          var saved = this.GetTemp(nextSlot, a.Is64);
          this._w.EmitCopyValue(saved, a);
          argSlots[i] = saved;
          nextSlot += a.Is64 ? 2 : 1;
        }

        if (IrExceptionClass.ConstructorOf(call.Function) is { } libCtor) {
          var owner = IrExceptionClass.All.First(t => t.Constructors.Contains(libCtor));
          this.EmitLibraryExceptionCtor(owner, argSlots[0].Lo, argSlots[1..]);
          return new("R0");
        }

        // Iterator call: allocate restartable sequence descriptor [seqId, arg0, arg1, ...].
        if (this._w._functionsByName.TryGetValue(call.Function, out var callee) && IrSequences.IsIterator(callee)) {
          this._w.RequireMemory();
          var totalWords = 1 + argSlots.Sum(a => a.Is64 ? 2 : 1);
          this._w.EmitLoadConst32("R0", totalWords);
          this._w.CallL1("pmal");
          var seqSlot = this.GetTemp(nextSlot, false);
          this._w.EmitCopySlot32(seqSlot.Lo, "R0");
          var seqId = this._w.RegisterSequenceTarget(FnLabel(this._w._functionIds[call.Function]));
          this._w.EmitCopySlot32("R1", seqSlot.Lo);
          this._w.EmitLoadConst32("R0", seqId);
          this._w.EmitMemWrite();
          var off = 1;
          foreach (var a in argSlots) {
            this.EmitWriteCellOffset(seqSlot.Lo, off, a);
            off += a.Is64 ? 2 : 1;
          }

          var seqOut = this.GetTemp(slot, false);
          this._w.EmitCopySlot32(seqOut.Lo, seqSlot.Lo);
          return seqOut;
        }

        var argWord = 0;
        foreach (var a in argSlots) {
          if (a.Is64) {
            this._w.EmitCopySlot32(this._w.ArgReg(argWord++), a.Hi!);
            this._w.EmitCopySlot32(this._w.ArgReg(argWord++), a.Lo);
          } else {
            this._w.EmitCopySlot32(this._w.ArgReg(argWord++), a.Lo);
          }
        }

        var res = this._w.Label();
        this._w.Set(_retAddr, res);
        this._w.Jump(FnLabel(this._w._functionIds[call.Function]));
        this._w.Mark(res);
        this.CheckUnwind();
        var retType = call.Type.IsAsync ? call.Type.Element! : call.Type;
        if (retType.Representation == IrType.Void)
          return new("R0");
        var dst = this.GetTemp(slot, retType.Integral.IsLong);
        if (dst.Is64) {
          this._w.EmitCopySlot32(dst.Hi!, "R0");
          this._w.EmitCopySlot32(dst.Lo, "R1");
        } else {
          this._w.EmitCopySlot32(dst.Lo, "R0");
        }

        return dst;
      }

      private SlotRef EmitLambda(IrLambda lam, int slot) {
        this._w.RequireMemory();
        var lamFnId = this._w._nextFunctionId++;
        var lamFn = new IrFunction($"__lam{lamFnId}", false, lam.ReturnType, lam.Parameters, lam.Locals, lam.Body);
        this._w._pendingLambdas.Enqueue((lamFn, lamFnId, lam.Captures));

        var arity = lam.Parameters.Sum(p => WordSize(p.Type));
        var delId = this._w.RegisterDelegateTarget(FnLabel(lamFnId), kind: 1, arity);
        this._w.EmitLoadConst32("R0", 2 + lam.Captures.Count);
        this._w.CallL1("pmal");
        var dst = this.GetTemp(slot, false);
        this._w.EmitCopySlot32(dst.Lo, "R0");
        this._w.EmitCopySlot32("R1", dst.Lo);
        this._w.EmitLoadConst32("R0", delId);
        this._w.EmitMemWrite();
        for (var i = 0; i < lam.Captures.Count; ++i) {
          // Capture the cell pointer directly (NOT the cell's value)!
          this.EmitWriteCellOffset(dst.Lo, 2 + i, this._locals[lam.Captures[i]]);
        }

        return dst;
      }

      private SlotRef EmitFunctionRef(IrFunctionRef fnRef, int slot) {
        this._w.RequireMemory();
        var targetFn = this._w._functionsByName[fnRef.Function];
        var arity = targetFn.Parameters.Sum(p => WordSize(p.Type));
        var delId = this._w.RegisterDelegateTarget(FnLabel(this._w._functionIds[fnRef.Function]), kind: 0, arity);
        this._w.EmitLoadConst32("R0", 2);
        this._w.CallL1("pmal");
        var dst = this.GetTemp(slot, false);
        this._w.EmitCopySlot32(dst.Lo, "R0");
        this._w.EmitCopySlot32("R1", dst.Lo);
        this._w.EmitLoadConst32("R0", delId);
        this._w.EmitMemWrite();
        return dst;
      }

      private SlotRef EmitBoundMethod(IrBoundMethod bound, int slot) {
        this._w.RequireMemory();
        string label;
        if (bound.Kind == IrMethodCallKind.Virtual) {
          var root = bound.Method.Root;
          this._w._neededVirtualDispatch.Add(root);
          label = $"VD{this._w._virtualSlotIds[root]:X3}";
        } else if (bound.Kind == IrMethodCallKind.Interface) {
          this._w._neededInterfaceDispatch.Add(bound.Method);
          label = $"ID{this._w._interfaceMethodIds[bound.Method]:X3}";
        } else {
          label = FnLabel(this._w._functionIds[bound.Method.Function]);
        }

        var sigArity = bound.Type.Signature!.Parameters.Sum(WordSize);
        if (bound.Receiver is { } recv) {
          var rVal = this.EmitExpr(recv, slot);
          var rTmp = this.GetTemp(slot, false);
          this._w.EmitCopySlot32(rTmp.Lo, rVal.Lo);
          this.EmitNullCheck(rTmp.Lo);
          var delId = this._w.RegisterDelegateTarget(label, kind: 2, sigArity);
          this._w.EmitLoadConst32("R0", 3);
          this._w.CallL1("pmal");
          var dst = this.GetTemp(slot + 1, false);
          this._w.EmitCopySlot32(dst.Lo, "R0");
          this._w.EmitCopySlot32("R1", dst.Lo);
          this._w.EmitLoadConst32("R0", delId);
          this._w.EmitMemWrite();
          this.EmitWriteCellOffset(dst.Lo, 2, rTmp);
          var outSlot = this.GetTemp(slot, false);
          this._w.EmitCopySlot32(outSlot.Lo, dst.Lo);
          return outSlot;
        }

        var staticId = this._w.RegisterDelegateTarget(label, kind: 0, sigArity);
        this._w.EmitLoadConst32("R0", 2);
        this._w.CallL1("pmal");
        var d = this.GetTemp(slot, false);
        this._w.EmitCopySlot32(d.Lo, "R0");
        this._w.EmitCopySlot32("R1", d.Lo);
        this._w.EmitLoadConst32("R0", staticId);
        this._w.EmitMemWrite();
        return d;
      }

      private SlotRef EmitInvoke(IrInvoke invoke, int slot) {
        this._w.RequireMemory();
        var callee = this.EmitExpr(invoke.Callee, slot);
        var calleeTmp = this.GetTemp(slot, false);
        this._w.EmitCopySlot32(calleeTmp.Lo, callee.Lo);
        var argSlots = new SlotRef[invoke.Arguments.Count];
        var nextSlot = slot + 1;
        for (var i = 0; i < invoke.Arguments.Count; ++i) {
          var a = this.EmitExpr(invoke.Arguments[i], nextSlot);
          var saved = this.GetTemp(nextSlot, a.Is64);
          this._w.EmitCopyValue(saved, a);
          argSlots[i] = saved;
          nextSlot += a.Is64 ? 2 : 1;
        }

        this.EmitNullCheck(calleeTmp.Lo);
        // Put callee in P0, arguments in P1..Pk; PDDIS shifts/loads receiver based on target kind!
        this._w.EmitCopySlot32(this._w.ArgReg(0), calleeTmp.Lo);
        var argWord = 1;
        foreach (var a in argSlots) {
          if (a.Is64) {
            this._w.EmitCopySlot32(this._w.ArgReg(argWord++), a.Hi!);
            this._w.EmitCopySlot32(this._w.ArgReg(argWord++), a.Lo);
          } else {
            this._w.EmitCopySlot32(this._w.ArgReg(argWord++), a.Lo);
          }
        }

        var res = this._w.Label();
        this._w.Set(_retAddr, res);
        this._w.Jump("PDDIS");
        this._w.Mark(res);
        this.CheckUnwind();
        if (invoke.Type.Representation == IrType.Void)
          return new("R0");
        var dst = this.GetTemp(slot, invoke.Type.Integral.IsLong);
        if (dst.Is64) {
          this._w.EmitCopySlot32(dst.Hi!, "R0");
          this._w.EmitCopySlot32(dst.Lo, "R1");
        } else {
          this._w.EmitCopySlot32(dst.Lo, "R0");
        }

        return dst;
      }

      private SlotRef EmitGenericEquals(IrGenericEquals eq, int slot) {
        if (eq.Left.Type.ClassType is { IsRecord: true })
          return this.EmitStructEquals(new IrStructEquals(eq.Left, eq.Right), slot);
        if (eq.Left.Type.IsString) {
          var l = this.EmitExpr(eq.Left, slot);
          var lTmp = this.GetTemp(slot, false);
          this._w.EmitCopySlot32(lTmp.Lo, l.Lo);
          var r = this.EmitExpr(eq.Right, slot + 1);
          this._w.EmitCopySlot32("R0", lTmp.Lo);
          this._w.EmitCopySlot32("R1", r.Lo);
          this._w.CallL2("pstq");
          var dst = this.GetTemp(slot, false);
          this._w.EmitLoadConst32(dst.Lo, 0);
          this._w.Line($"IF %PLYF%==1 SET {Digit(dst.Lo, 7)}=1");
          return dst;
        }

        return this.EmitRefEquals(eq.Left, eq.Right, slot);
      }

      private SlotRef EmitGenericCompare(IrGenericCompare cmp, int slot) {
        var type = cmp.Left.Type.Integral;
        var l = this.EmitExpr(cmp.Left, slot);
        var lTmp = this.GetTemp(slot, l.Is64);
        this._w.EmitCopyValue(lTmp, l);
        var r = this.EmitExpr(cmp.Right, slot + (l.Is64 ? 2 : 1));
        var dst = this.GetTemp(slot, false);

        if (type.IsLong) {
          this._w.EmitCopySlot32(this._w.Reg(0), lTmp.Hi!);
          this._w.EmitCopySlot32(this._w.Reg(1), lTmp.Lo);
          this._w.EmitCopySlot32(this._w.Reg(2), r.Hi!);
          this._w.EmitCopySlot32(this._w.Reg(3), r.Lo);
          this._w.CallL2(type.IsSigned ? "pc64s" : "pc64u");
        } else {
          this._w.EmitCopySlot32(this._w.Reg(0), lTmp.Lo);
          this._w.EmitCopySlot32(this._w.Reg(1), r.Lo);
          this._w.CallL1(type.IsSigned ? "pcmps" : "pcmpu");
        }

        var isL = this._w.Label();
        var isG = this._w.Label();
        var dn = this._w.Label();
        this._w.Line($"IF %PLYF%==L GOTO {isL}");
        this._w.Line($"IF %PLYF%==G GOTO {isG}");
        this._w.EmitLoadConst32(dst.Lo, 0);
        this._w.Jump(dn);
        this._w.Mark(isL);
        this._w.EmitLoadConst32(dst.Lo, -1);
        this._w.Jump(dn);
        this._w.Mark(isG);
        this._w.EmitLoadConst32(dst.Lo, 1);
        this._w.Mark(dn);
        return dst;
      }

      private SlotRef EmitCollection(IrCollection col, int slot) {
        this._w.RequireMemory();
        var argSlots = new SlotRef[col.Arguments.Count];
        var nextSlot = slot + 1;
        for (var i = 0; i < col.Arguments.Count; ++i) {
          var a = this.EmitExpr(col.Arguments[i], nextSlot);
          var saved = this.GetTemp(nextSlot, a.Is64);
          this._w.EmitCopyValue(saved, a);
          argSlots[i] = saved;
          nextSlot += a.Is64 ? 2 : 1;
        }

        var colType = IrCollections.Constructs(col.Op) ? col.Type : col.Arguments[0].Type;
        var isStrKey = colType.Kind == IrTypeKind.Map ? colType.Key!.IsString : colType.Element!.IsString;
        var dst = this.GetTemp(slot, false);

        switch (col.Op) {
          case IrCollectionOp.ListNew:
            // Header (3 words): [0]=len, [1]=head, [2]=ver.
            this._w.EmitLoadConst32("R0", 3);
            this._w.CallL1("pmal");
            this._w.EmitCopySlot32(dst.Lo, "R0");
            break;
          case IrCollectionOp.ListOf: {
            this._w.EmitLoadConst32("R0", 3);
            this._w.CallL1("pmal");
            var lst = this.GetTemp(nextSlot, false);
            this._w.EmitCopySlot32(lst.Lo, "R0");
            for (var i = 0; i < argSlots.Length; ++i)
              this.EmitListAppend(lst.Lo, argSlots[i].Lo, nextSlot + 1);
            this._w.EmitCopySlot32(dst.Lo, lst.Lo);
            break;
          }
          case IrCollectionOp.ListFromArray: {
            this.EmitNullCheck(argSlots[0].Lo);
            this._w.EmitLoadConst32("R0", 3);
            this._w.CallL1("pmal");
            var lst = this.GetTemp(nextSlot, false);
            this._w.EmitCopySlot32(lst.Lo, "R0");
            this._w.EmitCopySlot32("R0", argSlots[0].Lo);
            this._w.EmitMemRead();
            var len = this.GetTemp(nextSlot + 1, false);
            var idx = this.GetTemp(nextSlot + 2, false);
            var el = this.GetTemp(nextSlot + 3, false);
            this._w.EmitCopySlot32(len.Lo, "R0");
            this._w.EmitLoadConst32(idx.Lo, 0);
            var lp = this._w.Label();
            var dn = this._w.Label();
            this._w.Mark(lp);
            this._w.EmitCopySlot32("R0", idx.Lo);
            this._w.EmitCopySlot32("R1", len.Lo);
            this._w.CallL1("pcmpu");
            this._w.Line($"IF NOT %PLYF%==L GOTO {dn}");
            this.EmitReadArrayElement(argSlots[0].Lo, idx.Lo, 1, el);
            this.EmitListAppend(lst.Lo, el.Lo, nextSlot + 4);
            this._w.EmitCopySlot32("R0", idx.Lo);
            this._w.EmitLoadConst32("R1", 1);
            this._w.CallL1("padd");
            this._w.EmitCopySlot32(idx.Lo, "R0");
            this._w.Jump(lp);
            this._w.Mark(dn);
            this._w.EmitCopySlot32(dst.Lo, lst.Lo);
            break;
          }
          case IrCollectionOp.ListCount:
          case IrCollectionOp.MapCount:
          case IrCollectionOp.SetCount:
            this._w.EmitCopySlot32("R0", argSlots[0].Lo);
            this._w.EmitMemRead();
            this._w.EmitCopySlot32(dst.Lo, "R0");
            break;
          case IrCollectionOp.ListAdd:
            this.EmitListAppend(argSlots[0].Lo, argSlots[1].Lo, nextSlot);
            break;
          case IrCollectionOp.ListGet: {
            var node = this.EmitListSeekNode(argSlots[0].Lo, argSlots[1].Lo, nextSlot);
            this._w.EmitCopySlot32("R0", node.Lo);
            this._w.EmitLoadConst32("R1", 1);
            this._w.CallL1("padd");
            this._w.EmitMemRead();
            this._w.EmitCopySlot32(dst.Lo, "R0");
            break;
          }
          case IrCollectionOp.ListSet: {
            var node = this.EmitListSeekNode(argSlots[0].Lo, argSlots[1].Lo, nextSlot);
            this.EmitWriteCellOffset(node.Lo, 1, argSlots[2]);
            this.EmitIncMemWord(argSlots[0].Lo, 2);
            break;
          }
          case IrCollectionOp.ListClear:
            this.EmitWriteCellOffset(argSlots[0].Lo, 0, this.ConstZeroTemp(nextSlot));
            this.EmitWriteCellOffset(argSlots[0].Lo, 1, this.ConstZeroTemp(nextSlot));
            this.EmitIncMemWord(argSlots[0].Lo, 2);
            break;
          case IrCollectionOp.ListContains:
          case IrCollectionOp.ListIncludesSameValueZero:
          case IrCollectionOp.ListIndexOfEquals:
          case IrCollectionOp.ListIndexOfStrict: {
            this._w.ReserveVar("PLYX", 1);
            this._w.Set("PLYX", isStrKey ? "1" : "0");
            this._w.EmitCopySlot32("R0", argSlots[0].Lo);
            this._w.EmitCopySlot32("R1", argSlots[1].Lo);
            this._w.CallL2("plfnd");
            if (col.Op is IrCollectionOp.ListContains or IrCollectionOp.ListIncludesSameValueZero) {
              var nf = this._w.Label();
              var dn = this._w.Label();
              this._w.Line($"IF %R00%==F GOTO {nf}");
              this._w.EmitLoadConst32(dst.Lo, 1);
              this._w.Jump(dn);
              this._w.Mark(nf);
              this._w.EmitLoadConst32(dst.Lo, 0);
              this._w.Mark(dn);
            } else {
              this._w.EmitCopySlot32(dst.Lo, "R0");
            }

            break;
          }
          case IrCollectionOp.ListCopyToArray: {
            this._w.EmitCopySlot32("R0", argSlots[0].Lo);
            this._w.EmitMemRead();
            var len = this.GetTemp(nextSlot, false);
            this._w.EmitCopySlot32(len.Lo, "R0");
            this._w.EmitLoadConst32("R1", 1);
            this._w.CallL1("padd");
            this._w.CallL1("pmal");
            var arr = this.GetTemp(nextSlot + 1, false);
            this._w.EmitCopySlot32(arr.Lo, "R0");
            this._w.EmitCopySlot32("R1", arr.Lo);
            this._w.EmitCopySlot32("R0", len.Lo);
            this._w.EmitMemWrite();
            var node = this.GetTemp(nextSlot + 2, false);
            var idx = this.GetTemp(nextSlot + 3, false);
            var val = this.GetTemp(nextSlot + 4, false);
            this._w.EmitCopySlot32("R0", argSlots[0].Lo);
            this._w.EmitLoadConst32("R1", 1);
            this._w.CallL1("padd");
            this._w.EmitMemRead();
            this._w.EmitCopySlot32(node.Lo, "R0");
            this._w.EmitLoadConst32(idx.Lo, 0);
            var lp = this._w.Label();
            var dn = this._w.Label();
            this._w.Mark(lp);
            this._w.EmitJumpIfZero32(node.Lo, dn);
            this._w.EmitCopySlot32("R0", node.Lo);
            this._w.EmitLoadConst32("R1", 1);
            this._w.CallL1("padd");
            this._w.EmitMemRead();
            this._w.EmitCopySlot32(val.Lo, "R0");
            this.EmitWriteArrayElement(arr.Lo, idx.Lo, 1, val);
            this._w.EmitCopySlot32("R0", node.Lo);
            this._w.EmitMemRead();
            this._w.EmitCopySlot32(node.Lo, "R0");
            this._w.EmitCopySlot32("R0", idx.Lo);
            this._w.EmitLoadConst32("R1", 1);
            this._w.CallL1("padd");
            this._w.EmitCopySlot32(idx.Lo, "R0");
            this._w.Jump(lp);
            this._w.Mark(dn);
            this._w.EmitCopySlot32(dst.Lo, arr.Lo);
            break;
          }
          case IrCollectionOp.ListInsert: {
            var newNode = this.GetTemp(nextSlot, false);
            this._w.EmitCopySlot32("R0", argSlots[0].Lo);
            this._w.EmitMemRead();
            this._w.EmitLoadConst32("R1", 1);
            this._w.CallL1("padd");
            var hi = this.GetTemp(nextSlot + 1, false);
            this._w.EmitCopySlot32(hi.Lo, "R0");
            this.EmitBoundsCheck(argSlots[1].Lo, hi.Lo, IrExceptionClass.ArgumentOutOfRangeException, "ArgumentOutOfRange");
            this._w.EmitLoadConst32("R0", 2);
            this._w.CallL1("pmal");
            this._w.EmitCopySlot32(newNode.Lo, "R0");
            this.EmitWriteCellOffset(newNode.Lo, 1, argSlots[2]);
            // Walk link pointer (starting at &head = list + 1) idx times.
            var linkPtr = this.GetTemp(nextSlot + 2, false);
            var cnt = this.GetTemp(nextSlot + 3, false);
            this._w.EmitCopySlot32("R0", argSlots[0].Lo);
            this._w.EmitLoadConst32("R1", 1);
            this._w.CallL1("padd");
            this._w.EmitCopySlot32(linkPtr.Lo, "R0");
            this._w.EmitCopySlot32(cnt.Lo, argSlots[1].Lo);
            var lp = this._w.Label();
            var ins = this._w.Label();
            this._w.Mark(lp);
            this._w.EmitJumpIfZero32(cnt.Lo, ins);
            this._w.EmitCopySlot32("R0", linkPtr.Lo);
            this._w.EmitMemRead();
            this._w.EmitCopySlot32(linkPtr.Lo, "R0");
            this._w.EmitCopySlot32("R0", cnt.Lo);
            this._w.EmitLoadConst32("R1", 1);
            this._w.CallL1("psub");
            this._w.EmitCopySlot32(cnt.Lo, "R0");
            this._w.Jump(lp);
            this._w.Mark(ins);
            // newNode.next = *linkPtr; *linkPtr = newNode.
            this._w.EmitCopySlot32("R0", linkPtr.Lo);
            this._w.EmitMemRead();
            this._w.EmitCopySlot32("R1", newNode.Lo);
            this._w.EmitMemWrite();
            this._w.EmitCopySlot32("R1", linkPtr.Lo);
            this._w.EmitCopySlot32("R0", newNode.Lo);
            this._w.EmitMemWrite();
            this.EmitIncMemWord(argSlots[0].Lo, 0);
            this.EmitIncMemWord(argSlots[0].Lo, 2);
            break;
          }
          case IrCollectionOp.ListRemoveAt: {
            this._w.EmitCopySlot32("R0", argSlots[0].Lo);
            this._w.EmitMemRead();
            var len = this.GetTemp(nextSlot, false);
            this._w.EmitCopySlot32(len.Lo, "R0");
            this.EmitBoundsCheck(argSlots[1].Lo, len.Lo, IrExceptionClass.ArgumentOutOfRangeException, "ArgumentOutOfRange");
            var linkPtr = this.GetTemp(nextSlot + 1, false);
            var cnt = this.GetTemp(nextSlot + 2, false);
            this._w.EmitCopySlot32("R0", argSlots[0].Lo);
            this._w.EmitLoadConst32("R1", 1);
            this._w.CallL1("padd");
            this._w.EmitCopySlot32(linkPtr.Lo, "R0");
            this._w.EmitCopySlot32(cnt.Lo, argSlots[1].Lo);
            var lp = this._w.Label();
            var rem = this._w.Label();
            this._w.Mark(lp);
            this._w.EmitJumpIfZero32(cnt.Lo, rem);
            this._w.EmitCopySlot32("R0", linkPtr.Lo);
            this._w.EmitMemRead();
            this._w.EmitCopySlot32(linkPtr.Lo, "R0");
            this._w.EmitCopySlot32("R0", cnt.Lo);
            this._w.EmitLoadConst32("R1", 1);
            this._w.CallL1("psub");
            this._w.EmitCopySlot32(cnt.Lo, "R0");
            this._w.Jump(lp);
            this._w.Mark(rem);
            // target = *linkPtr; *linkPtr = target.next.
            this._w.EmitCopySlot32("R0", linkPtr.Lo);
            this._w.EmitMemRead();
            this._w.EmitMemRead();
            this._w.EmitCopySlot32("R1", linkPtr.Lo);
            this._w.EmitMemWrite();
            // Decrement len, increment ver.
            this._w.EmitCopySlot32("R0", argSlots[0].Lo);
            this._w.EmitMemRead();
            this._w.EmitLoadConst32("R1", 1);
            this._w.CallL1("psub");
            this._w.EmitCopySlot32("R1", argSlots[0].Lo);
            this._w.EmitMemWrite();
            this.EmitIncMemWord(argSlots[0].Lo, 2);
            break;
          }
          case IrCollectionOp.ListRemoveLast: {
            this._w.EmitCopySlot32("R0", argSlots[0].Lo);
            this._w.EmitMemRead();
            var empty = this._w.Label();
            var dn = this._w.Label();
            this._w.EmitJumpIfZero32("R0", empty);
            var lastIdx = this.GetTemp(nextSlot, false);
            this._w.EmitLoadConst32("R1", 1);
            this._w.CallL1("psub");
            this._w.EmitCopySlot32(lastIdx.Lo, "R0");
            var linkPtr = this.GetTemp(nextSlot + 1, false);
            var cnt = this.GetTemp(nextSlot + 2, false);
            this._w.EmitCopySlot32("R0", argSlots[0].Lo);
            this._w.EmitLoadConst32("R1", 1);
            this._w.CallL1("padd");
            this._w.EmitCopySlot32(linkPtr.Lo, "R0");
            this._w.EmitCopySlot32(cnt.Lo, lastIdx.Lo);
            var lp = this._w.Label();
            var pop = this._w.Label();
            this._w.Mark(lp);
            this._w.EmitJumpIfZero32(cnt.Lo, pop);
            this._w.EmitCopySlot32("R0", linkPtr.Lo);
            this._w.EmitMemRead();
            this._w.EmitCopySlot32(linkPtr.Lo, "R0");
            this._w.EmitCopySlot32("R0", cnt.Lo);
            this._w.EmitLoadConst32("R1", 1);
            this._w.CallL1("psub");
            this._w.EmitCopySlot32(cnt.Lo, "R0");
            this._w.Jump(lp);
            this._w.Mark(pop);
            this._w.EmitCopySlot32("R0", linkPtr.Lo);
            this._w.EmitMemRead();
            this._w.EmitLoadConst32("R1", 1);
            this._w.CallL1("padd");
            this._w.EmitMemRead();
            var rawVal = this.GetTemp(nextSlot + 3, false);
            this._w.EmitCopySlot32(rawVal.Lo, "R0");
            // Unlink last node (*linkPtr = 0), len = lastIdx, ver++.
            this._w.EmitCopySlot32("R1", linkPtr.Lo);
            this._w.EmitLoadConst32("R0", 0);
            this._w.EmitMemWrite();
            this._w.EmitCopySlot32("R1", argSlots[0].Lo);
            this._w.EmitCopySlot32("R0", lastIdx.Lo);
            this._w.EmitMemWrite();
            this.EmitIncMemWord(argSlots[0].Lo, 2);
            if (col.Type.IsOptional) {
              this._w.EmitLoadConst32("R0", 1);
              this._w.CallL1("pmal");
              this._w.EmitCopySlot32(dst.Lo, "R0");
              this.EmitWriteCell(dst.Lo, rawVal);
            } else {
              this._w.EmitCopySlot32(dst.Lo, rawVal.Lo);
            }

            this._w.Jump(dn);
            this._w.Mark(empty);
            this._w.EmitLoadConst32(dst.Lo, 0);
            this._w.Mark(dn);
            break;
          }
          case IrCollectionOp.MapNew:
          case IrCollectionOp.SetNew: {
            // Header (4 words): [0]=cnt, [1]=head, [2]=ver, [3]=order(1=SlotReuse, 0=Insertion).
            this._w.EmitLoadConst32("R0", 4);
            this._w.CallL1("pmal");
            this._w.EmitCopySlot32(dst.Lo, "R0");
            if (colType.Order == MapOrder.SlotReuse) {
              var one = this.GetTemp(nextSlot, false);
              this._w.EmitLoadConst32(one.Lo, 1);
              this.EmitWriteCellOffset(dst.Lo, 3, one);
            }

            break;
          }
          case IrCollectionOp.MapGet: {
            this._w.ReserveVar("PLYX", 1);
            this._w.Set("PLYX", isStrKey ? "1" : "0");
            this._w.EmitCopySlot32("R0", argSlots[0].Lo);
            this._w.EmitCopySlot32("R1", argSlots[1].Lo);
            this._w.CallL2("pmfnd");
            var ok = this._w.Label();
            this._w.EmitJumpIfNonZero32("R0", ok);
            this.EmitTrap(IrExceptionClass.KeyNotFoundException, "KeyNotFound");
            this._w.Mark(ok);
            this._w.EmitLoadConst32("R1", 3);
            this._w.CallL1("padd");
            this._w.EmitMemRead();
            this._w.EmitCopySlot32(dst.Lo, "R0");
            break;
          }
          case IrCollectionOp.MapTryGet: {
            this._w.ReserveVar("PLYX", 1);
            this._w.Set("PLYX", isStrKey ? "1" : "0");
            this._w.EmitCopySlot32("R0", argSlots[0].Lo);
            this._w.EmitCopySlot32("R1", argSlots[1].Lo);
            this._w.CallL2("pmfnd");
            var nf = this._w.Label();
            var dn = this._w.Label();
            this._w.EmitJumpIfZero32("R0", nf);
            this._w.EmitLoadConst32("R1", 3);
            this._w.CallL1("padd");
            this._w.EmitMemRead();
            var rawVal = this.GetTemp(nextSlot, false);
            this._w.EmitCopySlot32(rawVal.Lo, "R0");
            if (col.Type.IsOptional) {
              this._w.EmitLoadConst32("R0", 1);
              this._w.CallL1("pmal");
              this._w.EmitCopySlot32(dst.Lo, "R0");
              this.EmitWriteCell(dst.Lo, rawVal);
            } else {
              this._w.EmitCopySlot32(dst.Lo, rawVal.Lo);
            }

            this._w.Jump(dn);
            this._w.Mark(nf);
            this._w.EmitLoadConst32(dst.Lo, 0);
            this._w.Mark(dn);
            break;
          }
          case IrCollectionOp.MapContainsKey:
          case IrCollectionOp.SetContains: {
            this._w.ReserveVar("PLYX", 1);
            this._w.Set("PLYX", isStrKey ? "1" : "0");
            this._w.EmitCopySlot32("R0", argSlots[0].Lo);
            this._w.EmitCopySlot32("R1", argSlots[1].Lo);
            this._w.CallL2("pmfnd");
            var nf = this._w.Label();
            var dn = this._w.Label();
            this._w.EmitJumpIfZero32("R0", nf);
            this._w.EmitLoadConst32(dst.Lo, 1);
            this._w.Jump(dn);
            this._w.Mark(nf);
            this._w.EmitLoadConst32(dst.Lo, 0);
            this._w.Mark(dn);
            break;
          }
          case IrCollectionOp.MapPut: {
            this._w.ReserveVar("PLYX", 1);
            this._w.Set("PLYX", isStrKey ? "1" : "0");
            this._w.EmitCopySlot32("R0", argSlots[0].Lo);
            this._w.EmitCopySlot32("R1", argSlots[1].Lo);
            this._w.CallL2("pmfnd");
            var isNew = this._w.Label();
            var dn = this._w.Label();
            this._w.EmitJumpIfZero32("R0", isNew);
            var existing = this.GetTemp(nextSlot, false);
            this._w.EmitCopySlot32(existing.Lo, "R0");
            this.EmitWriteCellOffset(existing.Lo, 3, argSlots[2]);
            this._w.Jump(dn);
            this._w.Mark(isNew);
            this._w.EmitCopySlot32("R0", argSlots[0].Lo);
            this._w.EmitLoadConst32("R1", 4);
            this._w.CallL2("pmalc");
            var created = this.GetTemp(nextSlot, false);
            this._w.EmitCopySlot32(created.Lo, "R0");
            this.EmitWriteCellOffset(created.Lo, 2, argSlots[1]);
            this.EmitWriteCellOffset(created.Lo, 3, argSlots[2]);
            this._w.Mark(dn);
            break;
          }
          case IrCollectionOp.MapAdd: {
            this._w.ReserveVar("PLYX", 1);
            this._w.Set("PLYX", isStrKey ? "1" : "0");
            this._w.EmitCopySlot32("R0", argSlots[0].Lo);
            this._w.EmitCopySlot32("R1", argSlots[1].Lo);
            this._w.CallL2("pmfnd");
            var ok = this._w.Label();
            this._w.EmitJumpIfZero32("R0", ok);
            this.EmitTrap(IrExceptionClass.ArgumentException, "DuplicateKey");
            this._w.Mark(ok);
            this._w.EmitCopySlot32("R0", argSlots[0].Lo);
            this._w.EmitLoadConst32("R1", 4);
            this._w.CallL2("pmalc");
            var created = this.GetTemp(nextSlot, false);
            this._w.EmitCopySlot32(created.Lo, "R0");
            this.EmitWriteCellOffset(created.Lo, 2, argSlots[1]);
            this.EmitWriteCellOffset(created.Lo, 3, argSlots[2]);
            break;
          }
          case IrCollectionOp.MapTryAdd:
          case IrCollectionOp.SetAdd: {
            this._w.ReserveVar("PLYX", 1);
            this._w.Set("PLYX", isStrKey ? "1" : "0");
            this._w.EmitCopySlot32("R0", argSlots[0].Lo);
            this._w.EmitCopySlot32("R1", argSlots[1].Lo);
            this._w.CallL2("pmfnd");
            var doAdd = this._w.Label();
            var dn = this._w.Label();
            this._w.EmitJumpIfZero32("R0", doAdd);
            this._w.EmitLoadConst32(dst.Lo, 0);
            this._w.Jump(dn);
            this._w.Mark(doAdd);
            this._w.EmitCopySlot32("R0", argSlots[0].Lo);
            this._w.EmitLoadConst32("R1", col.Op == IrCollectionOp.SetAdd ? 3 : 4);
            this._w.CallL2("pmalc");
            var created = this.GetTemp(nextSlot, false);
            this._w.EmitCopySlot32(created.Lo, "R0");
            this.EmitWriteCellOffset(created.Lo, 2, argSlots[1]);
            if (col.Op == IrCollectionOp.MapTryAdd)
              this.EmitWriteCellOffset(created.Lo, 3, argSlots[2]);
            this._w.EmitLoadConst32(dst.Lo, 1);
            this._w.Mark(dn);
            break;
          }
          case IrCollectionOp.MapRemove:
          case IrCollectionOp.SetRemove:
            this._w.ReserveVar("PLYX", 1);
            this._w.Set("PLYX", isStrKey ? "1" : "0");
            this._w.EmitCopySlot32("R0", argSlots[0].Lo);
            this._w.EmitCopySlot32("R1", argSlots[1].Lo);
            this._w.CallL2("pmrem");
            this._w.EmitCopySlot32(dst.Lo, "R0");
            break;
          case IrCollectionOp.MapClear:
          case IrCollectionOp.SetClear:
            this.EmitWriteCellOffset(argSlots[0].Lo, 0, this.ConstZeroTemp(nextSlot));
            this.EmitWriteCellOffset(argSlots[0].Lo, 1, this.ConstZeroTemp(nextSlot));
            this.EmitIncMemWord(argSlots[0].Lo, 2);
            break;
        }

        return dst;
      }

      private SlotRef ConstZeroTemp(int slot) {
        var t = this.GetTemp(slot, false);
        this._w.EmitLoadConst32(t.Lo, 0);
        return t;
      }

      private void EmitIncMemWord(string basePtr, int offset) {
        this._w.EmitCopySlot32("R0", basePtr);
        this._w.EmitLoadConst32("R1", offset);
        this._w.CallL1("padd");
        var addr = this._w.Reg(7);
        this._w.EmitCopySlot32(addr, "R0");
        this._w.EmitMemRead();
        this._w.EmitLoadConst32("R1", 1);
        this._w.CallL1("padd");
        this._w.EmitCopySlot32("R1", addr);
        this._w.EmitMemWrite();
      }

      private void EmitListAppend(string listPtr, string valSlot, int tmpBase) {
        var node = this.GetTemp(tmpBase, false);
        var link = this.GetTemp(tmpBase + 1, false);
        this._w.EmitLoadConst32("R0", 2);
        this._w.CallL1("pmal");
        this._w.EmitCopySlot32(node.Lo, "R0");
        this.EmitWriteCellOffset(node.Lo, 1, new(valSlot));
        this._w.EmitCopySlot32("R0", listPtr);
        this._w.EmitLoadConst32("R1", 1);
        this._w.CallL1("padd");
        this._w.EmitCopySlot32(link.Lo, "R0");
        this._w.EmitMemRead();
        var setLink = this._w.Label();
        var lp = this._w.Label();
        this._w.EmitJumpIfZero32("R0", setLink);
        this._w.Mark(lp);
        this._w.EmitCopySlot32(link.Lo, "R0");
        this._w.EmitMemRead();
        this._w.EmitJumpIfNonZero32("R0", lp);
        this._w.Mark(setLink);
        this._w.EmitCopySlot32("R1", link.Lo);
        this._w.EmitCopySlot32("R0", node.Lo);
        this._w.EmitMemWrite();
        this.EmitIncMemWord(listPtr, 0);
        this.EmitIncMemWord(listPtr, 2);
      }

      private SlotRef EmitListSeekNode(string listPtr, string idxSlot, int tmpBase) {
        this._w.EmitCopySlot32("R0", listPtr);
        this._w.EmitMemRead();
        var len = this.GetTemp(tmpBase, false);
        this._w.EmitCopySlot32(len.Lo, "R0");
        this.EmitBoundsCheck(idxSlot, len.Lo, IrExceptionClass.ArgumentOutOfRangeException, "ArgumentOutOfRange");
        var node = this.GetTemp(tmpBase + 1, false);
        var cnt = this.GetTemp(tmpBase + 2, false);
        this._w.EmitCopySlot32("R0", listPtr);
        this._w.EmitLoadConst32("R1", 1);
        this._w.CallL1("padd");
        this._w.EmitMemRead();
        this._w.EmitCopySlot32(node.Lo, "R0");
        this._w.EmitCopySlot32(cnt.Lo, idxSlot);
        var lp = this._w.Label();
        var dn = this._w.Label();
        this._w.Mark(lp);
        this._w.EmitJumpIfZero32(cnt.Lo, dn);
        this._w.EmitCopySlot32("R0", node.Lo);
        this._w.EmitMemRead();
        this._w.EmitCopySlot32(node.Lo, "R0");
        this._w.EmitCopySlot32("R0", cnt.Lo);
        this._w.EmitLoadConst32("R1", 1);
        this._w.CallL1("psub");
        this._w.EmitCopySlot32(cnt.Lo, "R0");
        this._w.Jump(lp);
        this._w.Mark(dn);
        return node;
      }

      private SlotRef EmitArraySequence(IrArraySequence arrSeq, int slot) {
        this._w.RequireMemory();
        var arr = this.EmitExpr(arrSeq.Array, slot);
        var arrTmp = this.GetTemp(slot, false);
        this._w.EmitCopySlot32(arrTmp.Lo, arr.Lo);
        var seqId = this._w.RegisterSequenceTarget("PARRSQ");
        this._w._usedHelpers.Add("parrsq");
        this._w.EmitLoadConst32("R0", 2);
        this._w.CallL1("pmal");
        var dst = this.GetTemp(slot + 1, false);
        this._w.EmitCopySlot32(dst.Lo, "R0");
        this._w.EmitCopySlot32("R1", dst.Lo);
        this._w.EmitLoadConst32("R0", seqId);
        this._w.EmitMemWrite();
        this.EmitWriteCellOffset(dst.Lo, 1, arrTmp);
        var outSlot = this.GetTemp(slot, false);
        this._w.EmitCopySlot32(outSlot.Lo, dst.Lo);
        return outSlot;
      }

      private SlotRef EmitAsync(IrAsync asyncExpr, int slot) {
        switch (asyncExpr.Op) {
          case IrAsyncOp.Completed: {
            var dst = this.GetTemp(slot, false);
            this._w.EmitLoadConst32(dst.Lo, 0);
            return dst;
          }
          case IrAsyncOp.FromResult:
            return this.EmitExpr(asyncExpr.Arguments[0], slot);
          case IrAsyncOp.WhenAll: {
            var count = asyncExpr.Arguments.Count;
            var isVoid = asyncExpr.Type.Element?.Representation == IrType.Void;
            var results = new SlotRef[count];
            var nextSlot = slot;
            for (var i = 0; i < count; ++i) {
              var r = this.EmitExpr(asyncExpr.Arguments[i], nextSlot);
              if (!isVoid) {
                var saved = this.GetTemp(nextSlot, r.Is64);
                this._w.EmitCopyValue(saved, r);
                results[i] = saved;
                nextSlot += r.Is64 ? 2 : 1;
              }
            }

            if (isVoid)
              return this.GetTemp(slot, false);
            this._w.RequireMemory();
            var elemType = asyncExpr.Type.Element!.Element!;
            var elemWords = WordSize(elemType);
            this._w.EmitLoadConst32("R0", 1 + count * elemWords);
            this._w.CallL1("pmal");
            var arr = this.GetTemp(nextSlot, false);
            this._w.EmitCopySlot32(arr.Lo, "R0");
            this._w.EmitCopySlot32("R1", arr.Lo);
            this._w.EmitLoadConst32("R0", count);
            this._w.EmitMemWrite();
            for (var i = 0; i < count; ++i)
              this.EmitWriteCellOffset(arr.Lo, 1 + i * elemWords, results[i]);
            var arrOut = this.GetTemp(slot, false);
            this._w.EmitCopySlot32(arrOut.Lo, arr.Lo);
            return arrOut;
          }
          default:
            throw new Refusal(asyncExpr.Op.ToString());
        }
      }

      private SlotRef EmitIntrinsic(IrIntrinsic intrinsic, int slot) {
        if (intrinsic.Op == IrIntrinsicOp.AddressOf) {
          this._w.RequireMemory();
          var target = ((IrLocalRef)intrinsic.Arguments[0]).Local;
          var esz = target.Type.Size;
          this._w.EmitLoadConst32("R0", 5);
          this._w.CallL1("pmal");
          var dst = this.GetTemp(slot, false);
          this._w.EmitCopySlot32(dst.Lo, "R0");
          // Pointer: [0]=arrPtr (address-taken 1-elem array), [1]=base(0), [2]=boff(0), [3]=rb(esz), [4]=esz.
          this.EmitWriteCellOffset(dst.Lo, 0, this._locals[target]);
          var sz = this.GetTemp(slot + 1, false);
          this._w.EmitLoadConst32(sz.Lo, esz);
          this.EmitWriteCellOffset(dst.Lo, 3, sz);
          this.EmitWriteCellOffset(dst.Lo, 4, sz);
          return dst;
        }

        var args = new SlotRef[intrinsic.Arguments.Count];
        var nextSlot = slot + 1;
        for (var i = 0; i < intrinsic.Arguments.Count; ++i) {
          var a = this.EmitExpr(intrinsic.Arguments[i], nextSlot);
          var saved = this.GetTemp(nextSlot, a.Is64);
          this._w.EmitCopyValue(saved, a);
          args[i] = saved;
          nextSlot += a.Is64 ? 2 : 1;
        }

        var is64 = intrinsic.Type.Integral.IsLong;
        var dst32 = this.GetTemp(slot, is64);

        switch (intrinsic.Op) {
          case IrIntrinsicOp.ArrayOf: {
            this._w.RequireMemory();
            var elemWords = WordSize(intrinsic.Type.Element!);
            this._w.EmitLoadConst32("R0", 1 + args.Length * elemWords);
            this._w.CallL1("pmal");
            this._w.EmitCopySlot32(dst32.Lo, "R0");
            this._w.EmitCopySlot32("R1", dst32.Lo);
            this._w.EmitLoadConst32("R0", args.Length);
            this._w.EmitMemWrite();
            for (var i = 0; i < args.Length; ++i)
              this.EmitWriteCellOffset(dst32.Lo, 1 + i * elemWords, args[i]);
            return dst32;
          }
          case IrIntrinsicOp.ArrayFill: {
            this._w.RequireMemory();
            this.EmitNullCheck(args[0].Lo);
            this._w.EmitCopySlot32("R0", args[0].Lo);
            this._w.EmitMemRead();
            var len = this.GetTemp(nextSlot, false);
            var idx = this.GetTemp(nextSlot + 1, false);
            this._w.EmitCopySlot32(len.Lo, "R0");
            this._w.EmitLoadConst32(idx.Lo, 0);
            var elemWords = WordSize(intrinsic.Arguments[1].Type);
            var lp = this._w.Label();
            var dn = this._w.Label();
            this._w.Mark(lp);
            this._w.EmitCopySlot32("R0", idx.Lo);
            this._w.EmitCopySlot32("R1", len.Lo);
            this._w.CallL1("pcmpu");
            this._w.Line($"IF NOT %PLYF%==L GOTO {dn}");
            this.EmitWriteArrayElement(args[0].Lo, idx.Lo, elemWords, args[1]);
            this._w.EmitCopySlot32("R0", idx.Lo);
            this._w.EmitLoadConst32("R1", 1);
            this._w.CallL1("padd");
            this._w.EmitCopySlot32(idx.Lo, "R0");
            this._w.Jump(lp);
            this._w.Mark(dn);
            return dst32;
          }
          case IrIntrinsicOp.ArrayClear: {
            this._w.RequireMemory();
            this.EmitNullCheck(args[0].Lo);
            this._w.EmitCopySlot32("R0", args[0].Lo);
            this._w.EmitMemRead();
            var len = this.GetTemp(nextSlot, false);
            var idx = this.GetTemp(nextSlot + 1, false);
            var elemType = intrinsic.Arguments[0].Type.Element!;
            var elemWords = WordSize(elemType);
            var zero = this.GetTemp(nextSlot + 2, elemWords == 2);
            this.EmitDefaultValue(elemType, zero);
            this._w.EmitCopySlot32(len.Lo, "R0");
            this._w.EmitLoadConst32(idx.Lo, 0);
            var lp = this._w.Label();
            var dn = this._w.Label();
            this._w.Mark(lp);
            this._w.EmitCopySlot32("R0", idx.Lo);
            this._w.EmitCopySlot32("R1", len.Lo);
            this._w.CallL1("pcmpu");
            this._w.Line($"IF NOT %PLYF%==L GOTO {dn}");
            this.EmitWriteArrayElement(args[0].Lo, idx.Lo, elemWords, zero);
            this._w.EmitCopySlot32("R0", idx.Lo);
            this._w.EmitLoadConst32("R1", 1);
            this._w.CallL1("padd");
            this._w.EmitCopySlot32(idx.Lo, "R0");
            this._w.Jump(lp);
            this._w.Mark(dn);
            return dst32;
          }
          case IrIntrinsicOp.ArrayCopy: {
            this._w.RequireMemory();
            this.EmitNullCheck(args[0].Lo);
            this.EmitNullCheck(args[2].Lo);
            var elemWords = WordSize(intrinsic.Arguments[0].Type.Element!);
            var idx = this.GetTemp(nextSlot, false);
            var val = this.GetTemp(nextSlot + 1, elemWords == 2);
            var sIdx = this.GetTemp(nextSlot + 3, false);
            var dIdx = this.GetTemp(nextSlot + 4, false);
            this._w.EmitLoadConst32(idx.Lo, 0);
            var lp = this._w.Label();
            var dn = this._w.Label();
            this._w.Mark(lp);
            this._w.EmitCopySlot32("R0", idx.Lo);
            this._w.EmitCopySlot32("R1", args[4].Lo);
            this._w.CallL1("pcmpu");
            this._w.Line($"IF NOT %PLYF%==L GOTO {dn}");
            this._w.EmitCopySlot32("R0", args[1].Lo);
            this._w.EmitCopySlot32("R1", idx.Lo);
            this._w.CallL1("padd");
            this._w.EmitCopySlot32(sIdx.Lo, "R0");
            this.EmitReadArrayElement(args[0].Lo, sIdx.Lo, elemWords, val);
            this._w.EmitCopySlot32("R0", args[3].Lo);
            this._w.EmitCopySlot32("R1", idx.Lo);
            this._w.CallL1("padd");
            this._w.EmitCopySlot32(dIdx.Lo, "R0");
            this.EmitWriteArrayElement(args[2].Lo, dIdx.Lo, elemWords, val);
            this._w.EmitCopySlot32("R0", idx.Lo);
            this._w.EmitLoadConst32("R1", 1);
            this._w.CallL1("padd");
            this._w.EmitCopySlot32(idx.Lo, "R0");
            this._w.Jump(lp);
            this._w.Mark(dn);
            return dst32;
          }
          case IrIntrinsicOp.RotateLeft:
          case IrIntrinsicOp.RotateRight: {
            var isLeft = intrinsic.Op == IrIntrinsicOp.RotateLeft;
            if (is64) {
              // rot64(v, c) = (v << c) | (v >>> (64 - c))
              this._w.EmitCopySlot32(this._w.Reg(0), args[0].Hi!);
              this._w.EmitCopySlot32(this._w.Reg(1), args[0].Lo);
              this._w.EmitCopySlot32(this._w.Reg(2), args[1].Lo);
              this._w.CallL2(isLeft ? "pshl64" : "pshr64");
              var p1 = this.GetTemp(nextSlot, true);
              this._w.EmitCopySlot32(p1.Hi!, "R0");
              this._w.EmitCopySlot32(p1.Lo, "R1");
              // ic = (64 - (c & 63)) & 63
              this._w.EmitLoadConst32("R0", 64);
              this._w.EmitCopySlot32("R1", args[1].Lo);
              this._w.CallL1("psub");
              var ic = this.GetTemp(nextSlot + 2, false);
              this._w.EmitCopySlot32(ic.Lo, "R0");
              this._w.EmitCopySlot32("R0", args[0].Hi!);
              this._w.EmitCopySlot32("R1", args[0].Lo);
              this._w.EmitCopySlot32("R2", ic.Lo);
              this._w.CallL2(isLeft ? "pshr64" : "pshl64");
              this._w.EmitCopySlot32("R2", p1.Hi!);
              this._w.EmitCopySlot32("R3", p1.Lo);
              this._w.ReserveVar("PLYX", 1);
              this._w.Set("PLYX", "O");
              this._w.CallL2("pbit64");
              this._w.EmitCopySlot32(dst32.Hi!, "R0");
              this._w.EmitCopySlot32(dst32.Lo, "R1");
              return dst32;
            }

            this._w.EmitCopySlot32(this._w.Reg(0), args[0].Lo);
            this._w.EmitCopySlot32(this._w.Reg(1), args[1].Lo);
            this._w.CallL1(isLeft ? "prol" : "pror");
            this._w.EmitCopySlot32(dst32.Lo, "R0");
            return dst32;
          }
          case IrIntrinsicOp.ParallelBitExtract:
          case IrIntrinsicOp.ParallelBitDeposit:
            this._w.EmitCopySlot32(this._w.Reg(0), args[0].Lo);
            this._w.EmitCopySlot32(this._w.Reg(1), args[1].Lo);
            this._w.CallL1(intrinsic.Op == IrIntrinsicOp.ParallelBitExtract ? "ppex" : "ppdp");
            this._w.EmitCopySlot32(dst32.Lo, "R0");
            this.EmitNarrowMask(intrinsic.Type.Integral, dst32.Lo);
            return dst32;
          case IrIntrinsicOp.PopCount:
            this._w.EmitCopySlot32(this._w.Reg(0), args[0].Lo);
            this._w.CallL1("ppcn");
            this._w.EmitCopySlot32(dst32.Lo, "R0");
            return dst32;
          case IrIntrinsicOp.LeadingZeroCount:
            this._w.EmitCopySlot32(this._w.Reg(0), args[0].Lo);
            this._w.CallL1("pclz");
            this._w.EmitCopySlot32(dst32.Lo, "R0");
            return dst32;
          case IrIntrinsicOp.TrailingZeroCount:
            this._w.EmitCopySlot32(this._w.Reg(0), args[0].Lo);
            this._w.CallL1("pctz");
            this._w.EmitCopySlot32(dst32.Lo, "R0");
            return dst32;
          case IrIntrinsicOp.Abs:
          case IrIntrinsicOp.AbsWrap: {
            var trap = intrinsic.Op == IrIntrinsicOp.Abs;
            this._w.EmitCopyValue(dst32, args[0]);
            if (!intrinsic.Type.Integral.IsSigned) return dst32;
            if (is64) {
              var pos = this._w.Label();
              var neg = this._w.Label();
              foreach (var hi in "89ABCDEF")
                this._w.Line($"IF {Read(Digit(dst32.Hi!, 0))}=={hi} GOTO {neg}");
              this._w.Jump(pos);
              this._w.Mark(neg);
              if (trap) {
                var ok = this._w.Label();
                this._w.Line($"IF NOT {Read(Digit(dst32.Hi!, 0))}==8 GOTO {ok}");
                for (var d = 1; d < 8; ++d) this._w.Line($"IF NOT {Read(Digit(dst32.Hi!, d))}==0 GOTO {ok}");
                for (var d = 0; d < 8; ++d) this._w.Line($"IF NOT {Read(Digit(dst32.Lo, d))}==0 GOTO {ok}");
                this.EmitTrap(IrExceptionClass.OverflowException, "IntegerOverflow");
                this._w.Mark(ok);
              }

              this._w.EmitCopySlot32("R0", dst32.Hi!);
              this._w.EmitCopySlot32("R1", dst32.Lo);
              this._w.CallL2("pneg64");
              this._w.EmitCopySlot32(dst32.Hi!, "R0");
              this._w.EmitCopySlot32(dst32.Lo, "R1");
              this._w.Mark(pos);
            } else {
              var pos = this._w.Label();
              var neg = this._w.Label();
              foreach (var hi in "89ABCDEF")
                this._w.Line($"IF {Read(Digit(dst32.Lo, 0))}=={hi} GOTO {neg}");
              this._w.Jump(pos);
              this._w.Mark(neg);
              if (trap) {
                var ok = this._w.Label();
                var minBits = unchecked((uint)(int)IrOperators.Minimum(intrinsic.Type.Integral)).ToString("X8", CultureInfo.InvariantCulture);
                for (var d = 0; d < 8; ++d) this._w.Line($"IF NOT {Read(Digit(dst32.Lo, d))}=={minBits[d]} GOTO {ok}");
                this.EmitTrap(IrExceptionClass.OverflowException, "IntegerOverflow");
                this._w.Mark(ok);
              }

              this._w.EmitCopySlot32(this._w.Reg(0), dst32.Lo);
              this._w.CallL1("pneg");
              this._w.EmitCopySlot32(dst32.Lo, "R0");
              this._w.Mark(pos);
            }

            return dst32;
          }
          case IrIntrinsicOp.Min:
          case IrIntrinsicOp.Max: {
            var isMin = intrinsic.Op == IrIntrinsicOp.Min;
            var isSigned = intrinsic.Type.Integral.IsSigned;
            this._w.EmitCopyValue(dst32, args[0]);
            if (is64) {
              this._w.EmitCopySlot32(this._w.Reg(0), args[0].Hi!);
              this._w.EmitCopySlot32(this._w.Reg(1), args[0].Lo);
              this._w.EmitCopySlot32(this._w.Reg(2), args[1].Hi!);
              this._w.EmitCopySlot32(this._w.Reg(3), args[1].Lo);
              this._w.CallL2(isSigned ? "pc64s" : "pc64u");
            } else {
              this._w.EmitCopySlot32(this._w.Reg(0), args[0].Lo);
              this._w.EmitCopySlot32(this._w.Reg(1), args[1].Lo);
              this._w.CallL1(isSigned ? "pcmps" : "pcmpu");
            }

            var keep = this._w.Label();
            this._w.Line($"IF NOT %PLYF%=={(isMin ? "G" : "L")} GOTO {keep}");
            this._w.EmitCopyValue(dst32, args[1]);
            this._w.Mark(keep);
            return dst32;
          }
          case IrIntrinsicOp.Sign: {
            var argType = intrinsic.Arguments[0].Type.Integral;
            if (argType.IsLong) {
              this._w.EmitCopySlot32(this._w.Reg(0), args[0].Hi!);
              this._w.EmitCopySlot32(this._w.Reg(1), args[0].Lo);
              this._w.EmitLoadConst32(this._w.Reg(2), 0);
              this._w.EmitLoadConst32(this._w.Reg(3), 0);
              this._w.CallL2(argType.IsSigned ? "pc64s" : "pc64u");
            } else {
              this._w.EmitCopySlot32(this._w.Reg(0), args[0].Lo);
              this._w.EmitLoadConst32(this._w.Reg(1), 0);
              this._w.CallL1(argType.IsSigned ? "pcmps" : "pcmpu");
            }

            var isL = this._w.Label();
            var isG = this._w.Label();
            var dn = this._w.Label();
            this._w.Line($"IF %PLYF%==L GOTO {isL}");
            this._w.Line($"IF %PLYF%==G GOTO {isG}");
            this._w.EmitLoadConst32(dst32.Lo, 0);
            this._w.Jump(dn);
            this._w.Mark(isL);
            this._w.EmitLoadConst32(dst32.Lo, -1);
            this._w.Jump(dn);
            this._w.Mark(isG);
            this._w.EmitLoadConst32(dst32.Lo, 1);
            this._w.Mark(dn);
            return dst32;
          }
          case IrIntrinsicOp.Clamp: {
            var isSigned = intrinsic.Type.Integral.IsSigned;
            if (is64) {
              this._w.EmitCopySlot32(this._w.Reg(0), args[1].Hi!);
              this._w.EmitCopySlot32(this._w.Reg(1), args[1].Lo);
              this._w.EmitCopySlot32(this._w.Reg(2), args[2].Hi!);
              this._w.EmitCopySlot32(this._w.Reg(3), args[2].Lo);
              this._w.CallL2(isSigned ? "pc64s" : "pc64u");
            } else {
              this._w.EmitCopySlot32(this._w.Reg(0), args[1].Lo);
              this._w.EmitCopySlot32(this._w.Reg(1), args[2].Lo);
              this._w.CallL1(isSigned ? "pcmps" : "pcmpu");
            }

            var ok = this._w.Label();
            this._w.Line($"IF NOT %PLYF%==G GOTO {ok}");
            this.EmitTrap(IrExceptionClass.ArithmeticException, "InvalidOperation");
            this._w.Mark(ok);
            this._w.EmitCopyValue(dst32, args[0]);
            if (is64) {
              this._w.EmitCopySlot32("R0", dst32.Hi!);
              this._w.EmitCopySlot32("R1", dst32.Lo);
              this._w.EmitCopySlot32("R2", args[1].Hi!);
              this._w.EmitCopySlot32("R3", args[1].Lo);
              this._w.CallL2(isSigned ? "pc64s" : "pc64u");
            } else {
              this._w.EmitCopySlot32("R0", dst32.Lo);
              this._w.EmitCopySlot32("R1", args[1].Lo);
              this._w.CallL1(isSigned ? "pcmps" : "pcmpu");
            }

            var gLo = this._w.Label();
            this._w.Line($"IF NOT %PLYF%==L GOTO {gLo}");
            this._w.EmitCopyValue(dst32, args[1]);
            this._w.Mark(gLo);
            if (is64) {
              this._w.EmitCopySlot32("R0", dst32.Hi!);
              this._w.EmitCopySlot32("R1", dst32.Lo);
              this._w.EmitCopySlot32("R2", args[2].Hi!);
              this._w.EmitCopySlot32("R3", args[2].Lo);
              this._w.CallL2(isSigned ? "pc64s" : "pc64u");
            } else {
              this._w.EmitCopySlot32("R0", dst32.Lo);
              this._w.EmitCopySlot32("R1", args[2].Lo);
              this._w.CallL1(isSigned ? "pcmps" : "pcmpu");
            }

            var lHi = this._w.Label();
            this._w.Line($"IF NOT %PLYF%==G GOTO {lHi}");
            this._w.EmitCopyValue(dst32, args[2]);
            this._w.Mark(lHi);
            return dst32;
          }
          case IrIntrinsicOp.StrLength:
            this._w.RequireStrings();
            this.EmitNullCheck(args[0].Lo);
            this._w.EmitStrReadToPlys(args[0].Lo);
            this._w.EmitCopySlot32(dst32.Lo, "R0");
            return dst32;
          case IrIntrinsicOp.StrEquals:
            this._w.EmitCopySlot32(this._w.Reg(0), args[0].Lo);
            this._w.EmitCopySlot32(this._w.Reg(1), args[1].Lo);
            this._w.CallL2("pstq");
            this._w.EmitLoadConst32(dst32.Lo, 0);
            this._w.Line($"IF %PLYF%==1 SET {Digit(dst32.Lo, 7)}=1");
            return dst32;
          case IrIntrinsicOp.StrConcat: {
            this._w.RequireStrings();
            if (args.Length == 0) {
              this._w.EmitLoadConst32(dst32.Lo, this._w.InternString(""));
              return dst32;
            }

            this._w.EmitCopySlot32(dst32.Lo, args[0].Lo);
            for (var i = 1; i < args.Length; ++i) {
              this._w.EmitCopySlot32("R0", dst32.Lo);
              this._w.EmitCopySlot32("R1", args[i].Lo);
              this._w.CallL2("pstc");
              this._w.EmitCopySlot32(dst32.Lo, "R0");
            }

            return dst32;
          }
          case IrIntrinsicOp.FormatDotNet:
          case IrIntrinsicOp.FormatEcma: {
            this._w.RequireStrings();
            var t = intrinsic.Arguments[0].Type.Integral;
            if (t.IsLong) {
              this._w.EmitCopySlot32("R0", args[0].Hi!);
              this._w.EmitCopySlot32("R1", args[0].Lo);
              this._w.CallL2(t.IsSigned ? "pdec6" : "pdec6u");
            } else {
              this._w.EmitCopySlot32("R0", args[0].Lo);
              this._w.CallL2(t.IsSigned ? "pdec" : "pdecu");
            }

            this._w.CallL1("pstrw");
            this._w.EmitCopySlot32(dst32.Lo, "R0");
            return dst32;
          }
          case IrIntrinsicOp.FormatBoolDotNet:
          case IrIntrinsicOp.FormatBoolEcma: {
            var tId = this._w.InternString(intrinsic.Op == IrIntrinsicOp.FormatBoolDotNet ? "True" : "true");
            var fId = this._w.InternString(intrinsic.Op == IrIntrinsicOp.FormatBoolDotNet ? "False" : "false");
            var isT = this._w.Label();
            var dn = this._w.Label();
            this._w.Line($"IF {Read(Digit(args[0].Lo, 7))}==1 GOTO {isT}");
            this._w.EmitLoadConst32(dst32.Lo, fId);
            this._w.Jump(dn);
            this._w.Mark(isT);
            this._w.EmitLoadConst32(dst32.Lo, tId);
            this._w.Mark(dn);
            return dst32;
          }
          case IrIntrinsicOp.EnumHasFlag: {
            if (intrinsic.Arguments[0].Type.Integral.IsLong) {
              this._w.EmitCopySlot32(this._w.Reg(0), args[0].Hi!);
              this._w.EmitCopySlot32(this._w.Reg(1), args[0].Lo);
              this._w.EmitCopySlot32(this._w.Reg(2), args[1].Hi!);
              this._w.EmitCopySlot32(this._w.Reg(3), args[1].Lo);
              this._w.ReserveVar("PLYX", 1);
              this._w.Set("PLYX", "B");
              this._w.CallL2("pbit64");
              var neq = this._w.Label();
              var dn = this._w.Label();
              for (var d = 0; d < _digitCount; ++d) {
                this._w.Line($"IF NOT {Read(Digit("R0", d))}=={Read(Digit(args[1].Hi!, d))} GOTO {neq}");
                this._w.Line($"IF NOT {Read(Digit("R1", d))}=={Read(Digit(args[1].Lo, d))} GOTO {neq}");
              }

              this._w.EmitLoadConst32(dst32.Lo, 1);
              this._w.Jump(dn);
              this._w.Mark(neq);
              this._w.EmitLoadConst32(dst32.Lo, 0);
              this._w.Mark(dn);
            } else {
              this._w.EmitCopySlot32(this._w.Reg(0), args[0].Lo);
              this._w.EmitCopySlot32(this._w.Reg(1), args[1].Lo);
              this._w.CallL1("pand");
              var neq = this._w.Label();
              var dn = this._w.Label();
              for (var d = 0; d < _digitCount; ++d)
                this._w.Line($"IF NOT {Read(Digit("R0", d))}=={Read(Digit(args[1].Lo, d))} GOTO {neq}");
              this._w.EmitLoadConst32(dst32.Lo, 1);
              this._w.Jump(dn);
              this._w.Mark(neq);
              this._w.EmitLoadConst32(dst32.Lo, 0);
              this._w.Mark(dn);
            }

            return dst32;
          }
          case IrIntrinsicOp.EnumToString: {
            var en = intrinsic.Arguments[0].Type.EnumType!;
            this._w._neededEnumToString.Add(en);
            var idx = this._w._neededEnumToString.ToList().IndexOf(en);
            this._w.EmitCopySlot32(this._w.ArgReg(0), args[0].Lo);
            var res = this._w.Label();
            this._w.Set(_retAddr, res);
            this._w.Jump($"ES{idx:X3}");
            this._w.Mark(res);
            this._w.EmitCopySlot32(dst32.Lo, "R0");
            return dst32;
          }
          case IrIntrinsicOp.EnumIsDefined: {
            var en = intrinsic.Arguments[0].Type.EnumType!;
            this._w._neededEnumIsDefined.Add(en);
            var idx = this._w._neededEnumIsDefined.ToList().IndexOf(en);
            this._w.EmitCopySlot32(this._w.ArgReg(0), args[0].Lo);
            var res = this._w.Label();
            this._w.Set(_retAddr, res);
            this._w.Jump($"ED{idx:X3}");
            this._w.Mark(res);
            this._w.EmitCopySlot32(dst32.Lo, "R0");
            return dst32;
          }
          case IrIntrinsicOp.ViewOf:
          case IrIntrinsicOp.Slice:
            return this.EmitViewCreate(intrinsic, args, slot, nextSlot);
          case IrIntrinsicOp.ViewLength:
            this._w.RequireMemory();
            this._w.EmitCopySlot32("R0", args[0].Lo);
            this._w.EmitLoadConst32("R1", 2);
            this._w.CallL1("padd");
            this._w.EmitMemRead();
            this._w.EmitCopySlot32(dst32.Lo, "R0");
            return dst32;
          case IrIntrinsicOp.StackAlloc:
            return this.EmitStackAlloc(intrinsic, args[0], slot, nextSlot);
          case IrIntrinsicOp.ViewFill: {
            this._w.RequireMemory();
            var arr = this.GetTemp(nextSlot, false);
            var off = this.GetTemp(nextSlot + 1, false);
            var len = this.GetTemp(nextSlot + 2, false);
            var idx = this.GetTemp(nextSlot + 3, false);
            var elemWords = WordSize(intrinsic.Arguments[1].Type);
            this.EmitLoadViewFields(args[0].Lo, arr.Lo, off.Lo, len.Lo);
            this._w.EmitLoadConst32(idx.Lo, 0);
            var lp = this._w.Label();
            var dn = this._w.Label();
            this._w.Mark(lp);
            this._w.EmitCopySlot32("R0", idx.Lo);
            this._w.EmitCopySlot32("R1", len.Lo);
            this._w.CallL1("pcmpu");
            this._w.Line($"IF NOT %PLYF%==L GOTO {dn}");
            this._w.EmitCopySlot32("R0", off.Lo);
            this._w.EmitCopySlot32("R1", idx.Lo);
            this._w.CallL1("padd");
            this.EmitWriteArrayElement(arr.Lo, "R0", elemWords, args[1]);
            this._w.EmitCopySlot32("R0", idx.Lo);
            this._w.EmitLoadConst32("R1", 1);
            this._w.CallL1("padd");
            this._w.EmitCopySlot32(idx.Lo, "R0");
            this._w.Jump(lp);
            this._w.Mark(dn);
            return dst32;
          }
          case IrIntrinsicOp.ViewToArray: {
            this._w.RequireMemory();
            var arr = this.GetTemp(nextSlot, false);
            var off = this.GetTemp(nextSlot + 1, false);
            var len = this.GetTemp(nextSlot + 2, false);
            var idx = this.GetTemp(nextSlot + 3, false);
            var elemWords = WordSize(intrinsic.Type.Element!);
            var val = this.GetTemp(nextSlot + 4, elemWords == 2);
            this.EmitLoadViewFields(args[0].Lo, arr.Lo, off.Lo, len.Lo);
            this._w.EmitCopySlot32("R0", len.Lo);
            if (elemWords == 2) {
              this._w.EmitCopySlot32("R1", len.Lo);
              this._w.CallL1("padd");
            }

            this._w.EmitLoadConst32("R1", 1);
            this._w.CallL1("padd");
            this._w.CallL1("pmal");
            this._w.EmitCopySlot32(dst32.Lo, "R0");
            this._w.EmitCopySlot32("R1", dst32.Lo);
            this._w.EmitCopySlot32("R0", len.Lo);
            this._w.EmitMemWrite();
            this._w.EmitLoadConst32(idx.Lo, 0);
            var lp = this._w.Label();
            var dn = this._w.Label();
            this._w.Mark(lp);
            this._w.EmitCopySlot32("R0", idx.Lo);
            this._w.EmitCopySlot32("R1", len.Lo);
            this._w.CallL1("pcmpu");
            this._w.Line($"IF NOT %PLYF%==L GOTO {dn}");
            this._w.EmitCopySlot32("R0", off.Lo);
            this._w.EmitCopySlot32("R1", idx.Lo);
            this._w.CallL1("padd");
            this.EmitReadArrayElement(arr.Lo, "R0", elemWords, val);
            this.EmitWriteArrayElement(dst32.Lo, idx.Lo, elemWords, val);
            this._w.EmitCopySlot32("R0", idx.Lo);
            this._w.EmitLoadConst32("R1", 1);
            this._w.CallL1("padd");
            this._w.EmitCopySlot32(idx.Lo, "R0");
            this._w.Jump(lp);
            this._w.Mark(dn);
            return dst32;
          }
          case IrIntrinsicOp.ViewCopy:
          case IrIntrinsicOp.ViewTryCopy: {
            this._w.RequireMemory();
            var isTry = intrinsic.Op == IrIntrinsicOp.ViewTryCopy;
            var sArr = this.GetTemp(nextSlot, false);
            var sOff = this.GetTemp(nextSlot + 1, false);
            var sLen = this.GetTemp(nextSlot + 2, false);
            var dArr = this.GetTemp(nextSlot + 3, false);
            var dOff = this.GetTemp(nextSlot + 4, false);
            var dLen = this.GetTemp(nextSlot + 5, false);
            this.EmitLoadViewFields(args[0].Lo, sArr.Lo, sOff.Lo, sLen.Lo);
            this.EmitLoadViewFields(args[1].Lo, dArr.Lo, dOff.Lo, dLen.Lo);
            this._w.EmitCopySlot32("R0", sLen.Lo);
            this._w.EmitCopySlot32("R1", dLen.Lo);
            this._w.CallL1("pcmpu");
            var ok = this._w.Label();
            var dn = this._w.Label();
            this._w.Line($"IF NOT %PLYF%==G GOTO {ok}");
            if (isTry) {
              this._w.EmitLoadConst32(dst32.Lo, 0);
              this._w.Jump(dn);
            } else {
              this.EmitTrap(IrExceptionClass.ArgumentOutOfRangeException, "ArgumentOutOfRange");
            }

            this._w.Mark(ok);
            var idx = this.GetTemp(nextSlot + 6, false);
            var val = this.GetTemp(nextSlot + 7, false);
            this._w.EmitLoadConst32(idx.Lo, 0);
            var lp = this._w.Label();
            var cpDn = this._w.Label();
            this._w.Mark(lp);
            this._w.EmitCopySlot32("R0", idx.Lo);
            this._w.EmitCopySlot32("R1", sLen.Lo);
            this._w.CallL1("pcmpu");
            this._w.Line($"IF NOT %PLYF%==L GOTO {cpDn}");
            this._w.EmitCopySlot32("R0", sOff.Lo);
            this._w.EmitCopySlot32("R1", idx.Lo);
            this._w.CallL1("padd");
            this.EmitReadArrayElement(sArr.Lo, "R0", 1, val);
            this._w.EmitCopySlot32("R0", dOff.Lo);
            this._w.EmitCopySlot32("R1", idx.Lo);
            this._w.CallL1("padd");
            this.EmitWriteArrayElement(dArr.Lo, "R0", 1, val);
            this._w.EmitCopySlot32("R0", idx.Lo);
            this._w.EmitLoadConst32("R1", 1);
            this._w.CallL1("padd");
            this._w.EmitCopySlot32(idx.Lo, "R0");
            this._w.Jump(lp);
            this._w.Mark(cpDn);
            if (isTry) this._w.EmitLoadConst32(dst32.Lo, 1);
            this._w.Mark(dn);
            return dst32;
          }
          case IrIntrinsicOp.ViewEqual: {
            this._w.RequireMemory();
            var aArr = this.GetTemp(nextSlot, false);
            var aOff = this.GetTemp(nextSlot + 1, false);
            var aLen = this.GetTemp(nextSlot + 2, false);
            var bArr = this.GetTemp(nextSlot + 3, false);
            var bOff = this.GetTemp(nextSlot + 4, false);
            var bLen = this.GetTemp(nextSlot + 5, false);
            this.EmitLoadViewFields(args[0].Lo, aArr.Lo, aOff.Lo, aLen.Lo);
            this.EmitLoadViewFields(args[1].Lo, bArr.Lo, bOff.Lo, bLen.Lo);
            var no = this._w.Label();
            var dn = this._w.Label();
            for (var d = 0; d < _digitCount; ++d)
              this._w.Line($"IF NOT {Read(Digit(aLen.Lo, d))}=={Read(Digit(bLen.Lo, d))} GOTO {no}");
            var idx = this.GetTemp(nextSlot + 6, false);
            var va = this.GetTemp(nextSlot + 7, false);
            var vb = this.GetTemp(nextSlot + 8, false);
            this._w.EmitLoadConst32(idx.Lo, 0);
            var lp = this._w.Label();
            var yes = this._w.Label();
            this._w.Mark(lp);
            this._w.EmitCopySlot32("R0", idx.Lo);
            this._w.EmitCopySlot32("R1", aLen.Lo);
            this._w.CallL1("pcmpu");
            this._w.Line($"IF NOT %PLYF%==L GOTO {yes}");
            this._w.EmitCopySlot32("R0", aOff.Lo);
            this._w.EmitCopySlot32("R1", idx.Lo);
            this._w.CallL1("padd");
            this.EmitReadArrayElement(aArr.Lo, "R0", 1, va);
            this._w.EmitCopySlot32("R0", bOff.Lo);
            this._w.EmitCopySlot32("R1", idx.Lo);
            this._w.CallL1("padd");
            this.EmitReadArrayElement(bArr.Lo, "R0", 1, vb);
            for (var d = 0; d < _digitCount; ++d)
              this._w.Line($"IF NOT {Read(Digit(va.Lo, d))}=={Read(Digit(vb.Lo, d))} GOTO {no}");
            this._w.EmitCopySlot32("R0", idx.Lo);
            this._w.EmitLoadConst32("R1", 1);
            this._w.CallL1("padd");
            this._w.EmitCopySlot32(idx.Lo, "R0");
            this._w.Jump(lp);
            this._w.Mark(yes);
            this._w.EmitLoadConst32(dst32.Lo, 1);
            this._w.Jump(dn);
            this._w.Mark(no);
            this._w.EmitLoadConst32(dst32.Lo, 0);
            this._w.Mark(dn);
            return dst32;
          }
          case IrIntrinsicOp.Pin:
            return this.EmitPin(intrinsic, args, slot, nextSlot);
          case IrIntrinsicOp.PointerAdd:
            return this.EmitPointerAdd(intrinsic.Type.Element!, args[0], args[1], slot, nextSlot);
          case IrIntrinsicOp.PointerCast:
            this._w.EmitCopySlot32(dst32.Lo, args[0].Lo);
            return dst32;
          case IrIntrinsicOp.PointerLoad: {
            var (arrPtr, elemIdx) = this.EmitPointerResolve(args[0].Lo, intrinsic.Type.Size, nextSlot);
            this.EmitReadArrayElement(arrPtr, elemIdx, WordSize(intrinsic.Type), dst32);
            return dst32;
          }
          case IrIntrinsicOp.PointerStore: {
            var elemType = intrinsic.Arguments[1].Type;
            var (arrPtr, elemIdx) = this.EmitPointerResolve(args[0].Lo, elemType.Size, nextSlot);
            this.EmitWriteArrayElement(arrPtr, elemIdx, WordSize(elemType), args[1]);
            return dst32;
          }
          case IrIntrinsicOp.PointerDifference:
            return this.EmitPointerDifference(intrinsic.Arguments[0].Type.Element!, args[0], args[1], slot, nextSlot);
          case IrIntrinsicOp.PointerEqual:
          case IrIntrinsicOp.PointerNotEqual:
          case IrIntrinsicOp.PointerLess:
          case IrIntrinsicOp.PointerLessOrEqual:
          case IrIntrinsicOp.PointerGreater:
          case IrIntrinsicOp.PointerGreaterOrEqual:
            return this.EmitPointerCompare(intrinsic.Op, args[0], args[1], slot, nextSlot);
          case IrIntrinsicOp.RangeCount: {
            // Validate count >= 0 and start + count - 1 <= int.MaxValue.
            var bad = this._w.Label();
            var ok = this._w.Label();
            foreach (var hi in "89ABCDEF")
              this._w.Line($"IF {Read(Digit(args[1].Lo, 0))}=={hi} GOTO {bad}");
            this._w.EmitJumpIfZero32(args[1].Lo, ok);
            this._w.EmitLoadConst32("R0", int.MaxValue);
            this._w.EmitCopySlot32("R1", args[1].Lo);
            this._w.CallL1("psub");
            this._w.EmitLoadConst32("R1", 1);
            this._w.CallL1("padd");
            this._w.EmitCopySlot32("R1", "R0");
            this._w.EmitCopySlot32("R0", args[0].Lo);
            this._w.CallL1("pcmps");
            this._w.Line($"IF NOT %PLYF%==G GOTO {ok}");
            this._w.Mark(bad);
            this.EmitTrap(IrExceptionClass.ArgumentOutOfRangeException, "ArgumentOutOfRange");
            this._w.Mark(ok);
            this._w.EmitCopySlot32(dst32.Lo, args[1].Lo);
            return dst32;
          }
          case IrIntrinsicOp.HighWord:
            this._w.EmitCopySlot32(dst32.Lo, args[0].Hi!);
            return dst32;
          case IrIntrinsicOp.JoinWords:
            this._w.EmitCopySlot32(dst32.Hi!, args[0].Lo);
            this._w.EmitCopySlot32(dst32.Lo, args[1].Lo);
            return dst32;
          default:
            throw new Refusal($"intrinsic {intrinsic.Op}");
        }
      }

      private void EmitLoadViewFields(string viewPtr, string arrDst, string offDst, string lenDst) {
        this._w.EmitCopySlot32("R0", viewPtr);
        this._w.EmitMemRead();
        this._w.EmitCopySlot32(arrDst, "R0");
        this._w.EmitCopySlot32("R0", viewPtr);
        this._w.EmitLoadConst32("R1", 1);
        this._w.CallL1("padd");
        this._w.EmitMemRead();
        this._w.EmitCopySlot32(offDst, "R0");
        this._w.EmitCopySlot32("R0", viewPtr);
        this._w.EmitLoadConst32("R1", 2);
        this._w.CallL1("padd");
        this._w.EmitMemRead();
        this._w.EmitCopySlot32(lenDst, "R0");
      }

      private SlotRef EmitViewCreate(IrIntrinsic intrinsic, SlotRef[] args, int slot, int nextSlot) {
        this._w.RequireMemory();
        var srcType = intrinsic.Arguments[0].Type;
        var esz = intrinsic.Type.Element!.Size;
        var baseArr = this.GetTemp(nextSlot, false);
        var baseOff = this.GetTemp(nextSlot + 1, false);
        var srcLen = this.GetTemp(nextSlot + 2, false);
        var dst = this.GetTemp(slot, false);
        var dn = this._w.Label();

        if (srcType.IsArray) {
          var notNull = this._w.Label();
          this._w.EmitJumpIfNonZero32(args[0].Lo, notNull);
          if (args.Length == 1) {
            this._w.EmitLoadConst32("R0", 4);
            this._w.CallL1("pmal");
            this._w.EmitCopySlot32(dst.Lo, "R0");
            this._w.Jump(dn);
          } else {
            this.EmitTrap(IrExceptionClass.ArgumentOutOfRangeException, "ArgumentOutOfRange");
          }

          this._w.Mark(notNull);
          this._w.EmitCopySlot32(baseArr.Lo, args[0].Lo);
          this._w.EmitLoadConst32(baseOff.Lo, 0);
          this._w.EmitCopySlot32("R0", baseArr.Lo);
          this._w.EmitMemRead();
          this._w.EmitCopySlot32(srcLen.Lo, "R0");
        } else {
          this.EmitLoadViewFields(args[0].Lo, baseArr.Lo, baseOff.Lo, srcLen.Lo);
        }

        var st = this.GetTemp(nextSlot + 3, false);
        var ln = this.GetTemp(nextSlot + 4, false);
        if (args.Length == 1) {
          this._w.EmitLoadConst32(st.Lo, 0);
          this._w.EmitCopySlot32(ln.Lo, srcLen.Lo);
        } else if (args.Length == 2) {
          this._w.EmitCopySlot32(st.Lo, args[1].Lo);
          this._w.EmitCopySlot32("R0", srcLen.Lo);
          this._w.EmitCopySlot32("R1", st.Lo);
          this._w.CallL1("psub");
          this._w.EmitCopySlot32(ln.Lo, "R0");
        } else {
          this._w.EmitCopySlot32(st.Lo, args[1].Lo);
          this._w.EmitCopySlot32(ln.Lo, args[2].Lo);
        }

        // Check st >= 0, ln >= 0, st + ln <= srcLen (unsigned).
        var bad = this._w.Label();
        var ok = this._w.Label();
        foreach (var hi in "89ABCDEF") {
          this._w.Line($"IF {Read(Digit(st.Lo, 0))}=={hi} GOTO {bad}");
          this._w.Line($"IF {Read(Digit(ln.Lo, 0))}=={hi} GOTO {bad}");
        }

        this._w.EmitCopySlot32("R0", st.Lo);
        this._w.EmitCopySlot32("R1", ln.Lo);
        this._w.CallL1("padd");
        this._w.EmitCopySlot32("R1", srcLen.Lo);
        this._w.CallL1("pcmpu");
        this._w.Line($"IF NOT %PLYF%==G GOTO {ok}");
        this._w.Mark(bad);
        this.EmitTrap(IrExceptionClass.ArgumentOutOfRangeException, "ArgumentOutOfRange");
        this._w.Mark(ok);

        this._w.EmitLoadConst32("R0", 4);
        this._w.CallL1("pmal");
        this._w.EmitCopySlot32(dst.Lo, "R0");
        this.EmitWriteCellOffset(dst.Lo, 0, baseArr);
        this._w.EmitCopySlot32("R0", baseOff.Lo);
        this._w.EmitCopySlot32("R1", st.Lo);
        this._w.CallL1("padd");
        var newOff = this.GetTemp(nextSlot + 5, false);
        this._w.EmitCopySlot32(newOff.Lo, "R0");
        this.EmitWriteCellOffset(dst.Lo, 1, newOff);
        this.EmitWriteCellOffset(dst.Lo, 2, ln);
        var eszSlot = this.GetTemp(nextSlot + 6, false);
        this._w.EmitLoadConst32(eszSlot.Lo, esz);
        this.EmitWriteCellOffset(dst.Lo, 3, eszSlot);
        this._w.Mark(dn);
        return dst;
      }

      private SlotRef EmitStackAlloc(IrIntrinsic intrinsic, SlotRef lenArg, int slot, int nextSlot) {
        this._w.RequireMemory();
        var elem = intrinsic.Type.Element!;
        var elemWords = WordSize(elem);
        var ok = this._w.Label();
        var bad = this._w.Label();
        foreach (var hi in "89ABCDEF")
          this._w.Line($"IF {Read(Digit(lenArg.Lo, 0))}=={hi} GOTO {bad}");
        this._w.Jump(ok);
        this._w.Mark(bad);
        this.EmitTrap(IrExceptionClass.OverflowException, "IntegerOverflow");
        this._w.Mark(ok);

        this._w.EmitCopySlot32("R0", lenArg.Lo);
        if (elemWords == 2) {
          this._w.EmitCopySlot32("R1", lenArg.Lo);
          this._w.CallL1("padd");
        }

        this._w.EmitLoadConst32("R1", 1);
        this._w.CallL1("padd");
        this._w.CallL1("pmal");
        var arr = this.GetTemp(nextSlot, false);
        this._w.EmitCopySlot32(arr.Lo, "R0");
        this._w.EmitCopySlot32("R1", arr.Lo);
        this._w.EmitCopySlot32("R0", lenArg.Lo);
        this._w.EmitMemWrite();

        var dst = this.GetTemp(slot, false);
        var esz = this.GetTemp(nextSlot + 1, false);
        this._w.EmitLoadConst32(esz.Lo, elem.Size);
        if (intrinsic.Type.IsPointer) {
          this._w.EmitLoadConst32("R0", 5);
          this._w.CallL1("pmal");
          this._w.EmitCopySlot32(dst.Lo, "R0");
          this.EmitWriteCellOffset(dst.Lo, 0, arr);
          this._w.EmitCopySlot32("R0", lenArg.Lo);
          this._w.EmitCopySlot32("R1", esz.Lo);
          this._w.CallL1("pmul");
          var rb = this.GetTemp(nextSlot + 2, false);
          this._w.EmitCopySlot32(rb.Lo, "R0");
          this.EmitWriteCellOffset(dst.Lo, 3, rb);
          this.EmitWriteCellOffset(dst.Lo, 4, esz);
        } else {
          this._w.EmitLoadConst32("R0", 4);
          this._w.CallL1("pmal");
          this._w.EmitCopySlot32(dst.Lo, "R0");
          this.EmitWriteCellOffset(dst.Lo, 0, arr);
          this.EmitWriteCellOffset(dst.Lo, 2, lenArg);
          this.EmitWriteCellOffset(dst.Lo, 3, esz);
        }

        return dst;
      }

      private SlotRef EmitPin(IrIntrinsic pin, SlotRef[] args, int slot, int nextSlot) {
        this._w.RequireMemory();
        var srcType = pin.Arguments[0].Type;
        var esz = pin.Type.Element!.Size;
        var baseArr = this.GetTemp(nextSlot, false);
        var baseOff = this.GetTemp(nextSlot + 1, false);
        var len = this.GetTemp(nextSlot + 2, false);
        var dst = this.GetTemp(slot, false);
        var dn = this._w.Label();

        if (srcType.IsArray) {
          var notNull = this._w.Label();
          this._w.EmitJumpIfNonZero32(args[0].Lo, notNull);
          if (args.Length == 1) {
            this._w.EmitLoadConst32(dst.Lo, 0);
            this._w.Jump(dn);
          } else {
            this.EmitTrap(IrExceptionClass.NullReferenceException, "NullReference");
          }

          this._w.Mark(notNull);
          this._w.EmitCopySlot32(baseArr.Lo, args[0].Lo);
          this._w.EmitLoadConst32(baseOff.Lo, 0);
          this._w.EmitCopySlot32("R0", baseArr.Lo);
          this._w.EmitMemRead();
          this._w.EmitCopySlot32(len.Lo, "R0");
        } else {
          this.EmitLoadViewFields(args[0].Lo, baseArr.Lo, baseOff.Lo, len.Lo);
        }

        var boff = this.GetTemp(nextSlot + 3, false);
        if (args.Length == 1) {
          var nonEmpty = this._w.Label();
          this._w.EmitJumpIfNonZero32(len.Lo, nonEmpty);
          this._w.EmitLoadConst32(dst.Lo, 0);
          this._w.Jump(dn);
          this._w.Mark(nonEmpty);
          this._w.EmitLoadConst32(boff.Lo, 0);
        } else {
          this.EmitBoundsCheck(args[1].Lo, len.Lo, IrExceptionClass.IndexOutOfRangeException, "IndexOutOfRange");
          this._w.EmitCopySlot32("R0", args[1].Lo);
          this._w.EmitLoadConst32("R1", esz);
          this._w.CallL1("pmul");
          this._w.EmitCopySlot32(boff.Lo, "R0");
        }

        this._w.EmitLoadConst32("R0", 5);
        this._w.CallL1("pmal");
        this._w.EmitCopySlot32(dst.Lo, "R0");
        this.EmitWriteCellOffset(dst.Lo, 0, baseArr);
        this.EmitWriteCellOffset(dst.Lo, 1, baseOff);
        this.EmitWriteCellOffset(dst.Lo, 2, boff);
        this._w.EmitCopySlot32("R0", len.Lo);
        this._w.EmitLoadConst32("R1", esz);
        this._w.CallL1("pmul");
        var rb = this.GetTemp(nextSlot + 4, false);
        this._w.EmitCopySlot32(rb.Lo, "R0");
        this.EmitWriteCellOffset(dst.Lo, 3, rb);
        var eszSlot = this.GetTemp(nextSlot + 5, false);
        this._w.EmitLoadConst32(eszSlot.Lo, esz);
        this.EmitWriteCellOffset(dst.Lo, 4, eszSlot);
        this._w.Mark(dn);
        return dst;
      }

      private SlotRef EmitPointerAdd(IrType elemType, SlotRef ptrArg, SlotRef nArg, int slot, int nextSlot) {
        this._w.RequireMemory();
        var esz = elemType.Size;
        var arr = this.GetTemp(nextSlot, false);
        var bOff = this.GetTemp(nextSlot + 1, false);
        var boff = this.GetTemp(nextSlot + 2, false);
        var rb = this.GetTemp(nextSlot + 3, false);
        var isNull = this._w.Label();
        var loaded = this._w.Label();
        this._w.EmitJumpIfZero32(ptrArg.Lo, isNull);
        this.EmitLoadPtrFields(ptrArg.Lo, arr.Lo, bOff.Lo, boff.Lo, rb.Lo);
        this._w.Jump(loaded);
        this._w.Mark(isNull);
        this._w.EmitLoadConst32(arr.Lo, 0);
        this._w.EmitLoadConst32(bOff.Lo, 0);
        this._w.EmitLoadConst32(boff.Lo, 0);
        this._w.EmitLoadConst32(rb.Lo, 0);
        this._w.Mark(loaded);

        this._w.EmitCopySlot32("R0", nArg.Lo);
        this._w.EmitLoadConst32("R1", esz);
        this._w.CallL1("pmul");
        this._w.EmitCopySlot32("R1", boff.Lo);
        this._w.CallL1("padd");
        this._w.EmitCopySlot32(boff.Lo, "R0");

        this._w.EmitLoadConst32("R0", 5);
        this._w.CallL1("pmal");
        var dst = this.GetTemp(slot, false);
        this._w.EmitCopySlot32(dst.Lo, "R0");
        this.EmitWriteCellOffset(dst.Lo, 0, arr);
        this.EmitWriteCellOffset(dst.Lo, 1, bOff);
        this.EmitWriteCellOffset(dst.Lo, 2, boff);
        this.EmitWriteCellOffset(dst.Lo, 3, rb);
        var eszSlot = this.GetTemp(nextSlot + 4, false);
        this._w.EmitLoadConst32(eszSlot.Lo, esz);
        this.EmitWriteCellOffset(dst.Lo, 4, eszSlot);
        return dst;
      }

      private void EmitLoadPtrFields(string ptrSlot, string arrDst, string baseDst, string boffDst, string rbDst) {
        this._w.EmitCopySlot32("R0", ptrSlot);
        this._w.EmitMemRead();
        this._w.EmitCopySlot32(arrDst, "R0");
        this._w.EmitCopySlot32("R0", ptrSlot);
        this._w.EmitLoadConst32("R1", 1);
        this._w.CallL1("padd");
        this._w.EmitMemRead();
        this._w.EmitCopySlot32(baseDst, "R0");
        this._w.EmitCopySlot32("R0", ptrSlot);
        this._w.EmitLoadConst32("R1", 2);
        this._w.CallL1("padd");
        this._w.EmitMemRead();
        this._w.EmitCopySlot32(boffDst, "R0");
        this._w.EmitCopySlot32("R0", ptrSlot);
        this._w.EmitLoadConst32("R1", 3);
        this._w.CallL1("padd");
        this._w.EmitMemRead();
        this._w.EmitCopySlot32(rbDst, "R0");
      }

      private (string ArrPtr, string ElemIdx) EmitPointerResolve(string ptrSlot, int elemSize, int nextSlot) {
        this._w.RequireMemory();
        this.EmitNullCheck(ptrSlot);
        var arr = this.GetTemp(nextSlot, false);
        var bOff = this.GetTemp(nextSlot + 1, false);
        var boff = this.GetTemp(nextSlot + 2, false);
        var rb = this.GetTemp(nextSlot + 3, false);
        this.EmitLoadPtrFields(ptrSlot, arr.Lo, bOff.Lo, boff.Lo, rb.Lo);
        this.EmitNullCheck(arr.Lo);
        // Check 0 <= boff <= rb - elemSize.
        var bad = this._w.Label();
        var ok = this._w.Label();
        foreach (var hi in "89ABCDEF")
          this._w.Line($"IF {Read(Digit(boff.Lo, 0))}=={hi} GOTO {bad}");
        this._w.EmitCopySlot32("R0", rb.Lo);
        this._w.EmitLoadConst32("R1", elemSize);
        this._w.CallL1("psub");
        this._w.EmitCopySlot32("R1", "R0");
        this._w.EmitCopySlot32("R0", boff.Lo);
        this._w.CallL1("pcmps");
        this._w.Line($"IF NOT %PLYF%==G GOTO {ok}");
        this._w.Mark(bad);
        this.EmitTrap(IrExceptionClass.IndexOutOfRangeException, "IndexOutOfRange");
        this._w.Mark(ok);

        // elemIdx = bOff + boff / elemSize
        this._w.EmitCopySlot32("R0", boff.Lo);
        if (elemSize > 1) {
          this._w.EmitLoadConst32("R1", elemSize);
          this._w.CallL1("pudiv");
        }

        this._w.EmitCopySlot32("R1", bOff.Lo);
        this._w.CallL1("padd");
        var elemIdx = this.GetTemp(nextSlot + 4, false);
        this._w.EmitCopySlot32(elemIdx.Lo, "R0");
        return (arr.Lo, elemIdx.Lo);
      }

      private SlotRef EmitPointerDifference(IrType elemType, SlotRef aArg, SlotRef bArg, int slot, int nextSlot) {
        this._w.RequireMemory();
        var esz = elemType.Size;
        var aArr = this.GetTemp(nextSlot, false);
        var aPos = this.GetTemp(nextSlot + 1, false);
        var bArr = this.GetTemp(nextSlot + 2, false);
        var bPos = this.GetTemp(nextSlot + 3, false);
        this.EmitPtrBytePos(aArg.Lo, esz, aArr.Lo, aPos.Lo, nextSlot + 4);
        this.EmitPtrBytePos(bArg.Lo, esz, bArr.Lo, bPos.Lo, nextSlot + 4);
        var ok = this._w.Label();
        var bad = this._w.Label();
        for (var d = 0; d < _digitCount; ++d)
          this._w.Line($"IF NOT {Read(Digit(aArr.Lo, d))}=={Read(Digit(bArr.Lo, d))} GOTO {bad}");
        this._w.Jump(ok);
        this._w.Mark(bad);
        this.EmitTrap(IrExceptionClass.ArithmeticException, "InvalidOperation");
        this._w.Mark(ok);

        this._w.EmitCopySlot32("R0", aPos.Lo);
        this._w.EmitCopySlot32("R1", bPos.Lo);
        this._w.CallL1("psub");
        if (esz > 1) {
          this._w.EmitLoadConst32("R1", esz);
          this._w.CallL1("psdiv");
        }

        var dst = this.GetTemp(slot, true);
        this._w.EmitCopySlot32(dst.Lo, "R0");
        var neg = this._w.Label();
        var dn = this._w.Label();
        foreach (var hi in "89ABCDEF")
          this._w.Line($"IF %R00%=={hi} GOTO {neg}");
        this._w.EmitLoadConst32(dst.Hi!, 0);
        this._w.Jump(dn);
        this._w.Mark(neg);
        this._w.EmitLoadConst32(dst.Hi!, -1);
        this._w.Mark(dn);
        return dst;
      }

      private void EmitPtrBytePos(string ptrSlot, int esz, string arrOut, string posOut, int tmpBase) {
        var isNull = this._w.Label();
        var dn = this._w.Label();
        this._w.EmitJumpIfZero32(ptrSlot, isNull);
        var bOff = this.GetTemp(tmpBase, false);
        var boff = this.GetTemp(tmpBase + 1, false);
        var rb = this.GetTemp(tmpBase + 2, false);
        this.EmitLoadPtrFields(ptrSlot, arrOut, bOff.Lo, boff.Lo, rb.Lo);
        this._w.EmitCopySlot32("R0", bOff.Lo);
        this._w.EmitLoadConst32("R1", esz);
        this._w.CallL1("pmul");
        this._w.EmitCopySlot32("R1", boff.Lo);
        this._w.CallL1("padd");
        this._w.EmitCopySlot32(posOut, "R0");
        this._w.Jump(dn);
        this._w.Mark(isNull);
        this._w.EmitLoadConst32(arrOut, 0);
        this._w.EmitLoadConst32(posOut, 0);
        this._w.Mark(dn);
      }

      private SlotRef EmitPointerCompare(IrIntrinsicOp op, SlotRef aArg, SlotRef bArg, int slot, int nextSlot) {
        this._w.RequireMemory();
        var aArr = this.GetTemp(nextSlot, false);
        var aPos = this.GetTemp(nextSlot + 1, false);
        var bArr = this.GetTemp(nextSlot + 2, false);
        var bPos = this.GetTemp(nextSlot + 3, false);
        this.EmitPtrBytePos(aArg.Lo, 4, aArr.Lo, aPos.Lo, nextSlot + 4);
        this.EmitPtrBytePos(bArg.Lo, 4, bArr.Lo, bPos.Lo, nextSlot + 4);
        var dst = this.GetTemp(slot, false);
        if (op is IrIntrinsicOp.PointerEqual or IrIntrinsicOp.PointerNotEqual) {
          var diff = this._w.Label();
          var dn = this._w.Label();
          for (var d = 0; d < _digitCount; ++d) {
            this._w.Line($"IF NOT {Read(Digit(aArr.Lo, d))}=={Read(Digit(bArr.Lo, d))} GOTO {diff}");
            this._w.Line($"IF NOT {Read(Digit(aPos.Lo, d))}=={Read(Digit(bPos.Lo, d))} GOTO {diff}");
          }

          this._w.EmitLoadConst32(dst.Lo, op == IrIntrinsicOp.PointerEqual ? 1 : 0);
          this._w.Jump(dn);
          this._w.Mark(diff);
          this._w.EmitLoadConst32(dst.Lo, op == IrIntrinsicOp.PointerEqual ? 0 : 1);
          this._w.Mark(dn);
          return dst;
        }

        var ok = this._w.Label();
        var bad = this._w.Label();
        for (var d = 0; d < _digitCount; ++d)
          this._w.Line($"IF NOT {Read(Digit(aArr.Lo, d))}=={Read(Digit(bArr.Lo, d))} GOTO {bad}");
        this._w.Jump(ok);
        this._w.Mark(bad);
        this.EmitTrap(IrExceptionClass.ArithmeticException, "InvalidOperation");
        this._w.Mark(ok);
        this._w.EmitCopySlot32("R0", aPos.Lo);
        this._w.EmitCopySlot32("R1", bPos.Lo);
        this._w.CallL1("pcmps");
        var binOp = op switch {
          IrIntrinsicOp.PointerLess => IrBinaryOp.Less,
          IrIntrinsicOp.PointerLessOrEqual => IrBinaryOp.LessOrEqual,
          IrIntrinsicOp.PointerGreater => IrBinaryOp.Greater,
          _ => IrBinaryOp.GreaterOrEqual
        };
        this.EmitCompareFlagToBool(binOp, dst.Lo);
        return dst;
      }

    }

  }

}
