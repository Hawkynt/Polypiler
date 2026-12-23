using System;
using System.Collections.Generic;
using System.Globalization;
using System.Linq;
using Polypiler.Core.IR;

namespace Polypiler.Core.Backends.Batch;

public static partial class DosBatchEmitter {

  private sealed partial class Writer {

    private void DrainPendingSubroutines() {
      var prevOut = this._activeOut;
      this._activeOut = this._extraSubroutines;
      while (this._pendingLambdas.Count > 0 || this._pendingCallbacks.Count > 0) {
        while (this._pendingLambdas.Count > 0) {
          var (lamFn, lamFnId, captures) = this._pendingLambdas.Dequeue();
          this.EmitFunctionBody(lamFn, lamFnId, false, false, captures);
        }

        while (this._pendingCallbacks.Count > 0) {
          var (ownerFn, cbFnId, cbLabel, element, body, locals, captured, addrTaken) = this._pendingCallbacks.Dequeue();
          var cbExit = ExitLabel(cbFnId);
          var cbRet = RetReg(cbFnId);
          this.ReserveVar(cbRet, 8);
          var cbCtx = new FnEmitContext(this, ownerFn, cbFnId, false, true, null, locals, this._nextTempSlot, captured, addrTaken);
          this.Mark(cbLabel);
          this.Set(cbRet, Read(_retAddr));
          var yVal = element.Type.Integral.IsLong ? new SlotRef("R1", "R0") : new SlotRef("R0");
          cbCtx.EmitWriteLocal(element, yVal, copyStruct: true);
          cbCtx.EmitBlock(body, new(null, null, 0));
          this.Mark(cbExit);
          if (this._needsExceptions)
            this.Line("IF \"%PLYEX%\"==\"1\" SET PLYFC=3");
          this.Jump(Read(cbRet));
          this._nextTempSlot = Math.Max(this._nextTempSlot, cbCtx.MaxTempUsed);
        }
      }

      this._activeOut = prevOut;
    }

    private void EmitUserFunction(IrFunction function) {
      var fnId = this._functionIds[function.Name];
      var isRecursive = this._recursiveFunctions.Contains(function.Name);
      var isIterator = IrSequences.IsIterator(function);
      this.EmitFunctionBody(function, fnId, isRecursive, isIterator, null);
    }

    private void EmitFunctionBody(
      IrFunction function,
      int fnId,
      bool isRecursive,
      bool isIterator,
      IReadOnlyList<IrLocal>? captures) {
      var localMap = new Dictionary<IrLocal, SlotRef>(ReferenceEqualityComparer.Instance);
      var capturedSet = new HashSet<IrLocal>(ReferenceEqualityComparer.Instance);
      var addrTakenSet = new HashSet<IrLocal>(ReferenceEqualityComparer.Instance);

      if (captures is not null)
        capturedSet.UnionWith(captures);
      CollectCapturedAndAddressTaken(function.Body, capturedSet, addrTakenSet);

      var allLocals = new List<IrLocal>();
      void RegLocal(IrLocal l) {
        if (!localMap.ContainsKey(l)) {
          allLocals.Add(l);
          // Captured or address-taken locals hold a 32-bit linear-memory pointer to their cell.
          localMap[l] = capturedSet.Contains(l) || addrTakenSet.Contains(l)
            ? new SlotRef(this.AllocateLocalWord())
            : this.AllocateLocalSlot(l.Type);
        }
      }

      if (captures is not null)
        foreach (var c in captures)
          RegLocal(c);
      foreach (var p in function.Parameters)
        RegLocal(p);
      if (this._frame is not null && Scoped(function.Body)) {
        var declared = new HashSet<IrLocal>(ReferenceEqualityComparer.Instance);
        CollectDeclaredLocals(function.Body, local => declared.Add(local));
        foreach (var l in function.Locals)
          if (!declared.Contains(l))
            RegLocal(l);
        this.AllocateScoped(function.Body, RegLocal);
      } else {
        foreach (var l in function.Locals)
          RegLocal(l);
        CollectDeclaredLocals(function.Body, RegLocal);
      }

      var baseTemp = this._frame is null ? this._nextTempSlot : this.FrameTempBase;
      var bodyLines = new List<string>();
      var prevOut = this._activeOut;
      this._activeOut = bodyLines;

      var ctx = new FnEmitContext(this, function, fnId, isRecursive, false, captures, localMap, baseTemp, capturedSet, addrTakenSet);
      ctx.EmitBlock(function.Body, new(null, null, 0));

      var tempEnd = Math.Max(baseTemp, ctx.MaxTempUsed);
      if (this._frame is null)
        this._nextTempSlot = tempEnd;
      else
        this.EndFrameTemps(tempEnd);

      // Now assemble prologue + body + epilogue into prevOut.
      this._activeOut = prevOut;
      var retReg = this._frameReturn ?? RetReg(fnId);
      this.ReserveVar(retReg, 8);

      // Determine all 32-bit slots owned by this function (for recursive save/restore).
      var frameSlots = new List<string>();
      if (isRecursive) {
        foreach (var l in allLocals) {
          var s = localMap[l];
          frameSlots.Add(s.Lo);
          if (s.Hi is not null)
            frameSlots.Add(s.Hi);
        }

        for (var t = baseTemp; t < tempEnd; ++t)
          frameSlots.Add(Slot('T', t));
      }

      this.Mark(FnLabel(fnId));
      if (isRecursive) {
        this.RequireInc();
        this.RequireDec();
        var spVar = "SP" + fnId.ToString("X1", CultureInfo.InvariantCulture);
        this.ReserveVar(spVar, 1);
        var afterSave = this.Label();
        this.Set(_continuation, afterSave);
        this.Jump($"QS{fnId:X2}");
        this.Mark(afterSave);
        var afterInc = this.Label();
        this.Set(_continuation, afterInc);
        this.Jump($"IN{Read(spVar)}");
        this.Mark(afterInc);
        this.Set(spVar, Read(_digitResult));
      }

      this.Set(retReg, Read(_retAddr));

      // Bind incoming arguments from P0..Pk.
      if (isIterator) {
        // P0 = seqDescriptorPtr. Read args from mem[P0 + 1..].
        this.RequireMemory();
        var seqPtrSlot = this.Reg(7);
        this.EmitCopySlot32(seqPtrSlot, this.ArgReg(0));
        var off = 1;
        foreach (var p in function.Parameters) {
          var w = WordSize(p.Type);
          var tmp = w == 2 ? new SlotRef(this.Reg(6), this.Reg(5)) : new SlotRef(this.Reg(5));
          this.EmitCopySlot32("R0", seqPtrSlot);
          this.EmitLoadConst32("R1", off++);
          this.CallL1("padd");
          this.EmitMemRead();
          this.EmitCopySlot32(w == 2 ? tmp.Hi! : tmp.Lo, "R0");
          if (w == 2) {
            this.EmitCopySlot32("R0", seqPtrSlot);
            this.EmitLoadConst32("R1", off++);
            this.CallL1("padd");
            this.EmitMemRead();
            this.EmitCopySlot32(tmp.Lo, "R0");
          }

          ctx.EmitInitParam(p, tmp);
        }
      } else if (captures is not null) {
        // P0 = closurePtr; captures at mem[P0 + 2..]; real params start at P1.
        this.RequireMemory();
        var closSlot = this.Reg(7);
        this.EmitCopySlot32(closSlot, this.ArgReg(0));
        for (var i = 0; i < captures.Count; ++i) {
          this.EmitCopySlot32("R0", closSlot);
          this.EmitLoadConst32("R1", 2 + i);
          this.CallL1("padd");
          this.EmitMemRead();
          this.EmitCopySlot32(localMap[captures[i]].Lo, "R0");
        }

        var argIdx = 1;
        foreach (var p in function.Parameters) {
          var w = WordSize(p.Type);
          var incoming = w == 2 ? new SlotRef(this.ArgReg(argIdx + 1), this.ArgReg(argIdx)) : new SlotRef(this.ArgReg(argIdx));
          argIdx += w;
          ctx.EmitInitParam(p, incoming);
        }
      } else {
        var argIdx = 0;
        foreach (var p in function.Parameters) {
          var w = WordSize(p.Type);
          var incoming = w == 2 ? new SlotRef(this.ArgReg(argIdx + 1), this.ArgReg(argIdx)) : new SlotRef(this.ArgReg(argIdx));
          argIdx += w;
          ctx.EmitInitParam(p, incoming);
        }
      }

      this._activeOut.AddRange(bodyLines);

      this.Mark(ExitLabel(fnId));
      if (isRecursive) {
        var spVar = "SP" + fnId.ToString("X1", CultureInfo.InvariantCulture);
        this.Set(_retAddr, Read(retReg));
        var afterDec = this.Label();
        this.Set(_continuation, afterDec);
        this.Jump($"DN{Read(spVar)}");
        this.Mark(afterDec);
        this.Set(spVar, Read(_digitResult));
        var afterRestore = this.Label();
        this.Set(_continuation, afterRestore);
        this.Jump($"QR{fnId:X2}");
        this.Mark(afterRestore);
        this.Jump(Read(_retAddr));

        // Emit frame save/restore helpers into _extraSubroutines (depth 16: frames 0..F).
        this.EmitRecursiveFrameTables(fnId, spVar, retReg, frameSlots);
      } else {
        this.Jump(Read(retReg));
      }
    }

    private void EmitRecursiveFrameTables(int fnId, string spVar, string retReg, List<string> frameSlots) {
      this._usesTempBatch = true;
      var prev = this._activeOut;
      this._activeOut = this._extraSubroutines;
      // Reserve env space for up to 16 nested frames (0..F).
      const int maxFrames = 16;
      for (var f = 0; f < maxFrames; ++f) {
        var fHex = _hex[f];
        this.ReserveVar($"Q{fnId:X1}{fHex}R", 8);
        for (var s = 0; s < frameSlots.Count; ++s)
          this.ReserveSlotVars($"Q{fnId:X1}{fHex}{_hex[s]}");
      }

      var spRead = Read(spVar);
      this.Mark($"QS{fnId:X2}");
      this.Set($"Q{fnId:X1}{spRead}R", Read(retReg));
      for (var s = 0; s < frameSlots.Count; ++s)
        for (var d = 0; d < _digitCount; ++d)
          this.Set($"Q{fnId:X1}{spRead}{_hex[s]}{d}", Read(Digit(frameSlots[s], d)));
      this.Jump(Read(_continuation));

      this.Mark($"QR{fnId:X2}");
      this.Line($"ECHO @SET {retReg}=%%Q{fnId:X1}{spRead}R%%>_PLY.BAT");
      for (var s = 0; s < frameSlots.Count; ++s)
        for (var d = 0; d < _digitCount; ++d)
          this.Line($"ECHO @SET {Digit(frameSlots[s], d)}=%%Q{fnId:X1}{spRead}{_hex[s]}{d}%%>>_PLY.BAT");
      this.Line("CALL _PLY.BAT");
      this.Jump(Read(_continuation));

      this._activeOut = prev;
    }

    private static void CollectDeclaredLocals(IrBlock block, Action<IrLocal> register) {
      foreach (var stmt in IrSequences.Statements(block)) {
        switch (stmt) {
          case IrDeclare decl:
            register(decl.Local);
            break;
          case IrUsing use:
            register(use.Resource);
            break;
          case IrTry attempt:
            foreach (var c in attempt.Catches)
              if (c.Local is { } cl)
                register(cl);
            break;
          case IrForEachCollection fe:
            if (fe.Element is { } el) register(el);
            if (fe.Value is { } val) register(val);
            break;
          case IrForEachSequence fes:
            register(fes.Element);
            break;
        }
      }
    }

    private static void CollectCapturedAndAddressTaken(IrBlock block, HashSet<IrLocal> captured, HashSet<IrLocal> addrTaken) {
      var inline = InlineLambdas(block);
      foreach (var node in IrTree.Nodes(block)) {
        if (node is IrLambda direct && inline.Contains(direct)) {
          CollectCapturedAndAddressTaken(direct.Body, captured, addrTaken);
        } else if (node is IrLambda lambda) {
          captured.UnionWith(lambda.Captures);
          CollectCapturedAndAddressTaken(lambda.Body, captured, addrTaken);
        } else if (node is IrIntrinsic { Op: IrIntrinsicOp.AddressOf, Arguments: [IrLocalRef lr] }) {
          addrTaken.Add(lr.Local);
        }
      }
    }

    private sealed partial class FnEmitContext {

      private readonly Writer _w;
      private readonly IrFunction _fn;
      private readonly int _fnId;
      private readonly bool _isRecursive;
      private readonly bool _inForEachCallback;
      private readonly IReadOnlyList<IrLocal>? _captures;
      private readonly Dictionary<IrLocal, SlotRef> _locals;
      private readonly HashSet<IrLocal> _captured;
      private readonly HashSet<IrLocal> _addrTaken;
      private readonly int _baseTemp;
      private readonly Stack<TryContext> _tryStack = new();
      private int _nextFin;

      public int MaxTempUsed { get; private set; }

      public FnEmitContext(
        Writer writer,
        IrFunction function,
        int fnId,
        bool isRecursive,
        bool inForEachCallback,
        IReadOnlyList<IrLocal>? captures,
        Dictionary<IrLocal, SlotRef> locals,
        int baseTemp,
        HashSet<IrLocal>? captured = null,
        HashSet<IrLocal>? addrTaken = null) {
        this._w = writer;
        this._fn = function;
        this._fnId = fnId;
        this._isRecursive = isRecursive;
        this._inForEachCallback = inForEachCallback;
        this._captures = captures;
        this._locals = locals;
        this._baseTemp = baseTemp;
        this.MaxTempUsed = baseTemp;
        this._captured = captured ?? new(ReferenceEqualityComparer.Instance);
        this._addrTaken = addrTaken ?? new(ReferenceEqualityComparer.Instance);
      }

      private string ExitTarget => this._fnId < 0 ? _trapLabel : ExitLabel(this._fnId);

      private string CurrentUnwindLabel()
        => this._tryStack.Count > 0 ? this._tryStack.Peek().UnwindLabel : this.ExitTarget;

      private void CheckUnwind() {
        if (this._w._needsExceptions)
          this._w.Line($"IF \"%PLYEX%\"==\"1\" GOTO {this.CurrentUnwindLabel()}");
      }

      private void EmitTrap(IrClassType exClass, string trapName) {
        this._w.EmitSetTrapState(exClass, trapName);
        this._w.Jump(this.CurrentUnwindLabel());
      }

      private SlotRef GetTemp(int slotIndex, bool is64) {
        var idx = this._baseTemp + slotIndex;
        if (is64) {
          var hi = this._w.TempSlot(idx);
          var lo = this._w.TempSlot(idx + 1);
          if (idx + 2 > this.MaxTempUsed) this.MaxTempUsed = idx + 2;
          return new(lo, hi);
        }

        var s = this._w.TempSlot(idx);
        if (idx + 1 > this.MaxTempUsed) this.MaxTempUsed = idx + 1;
        return new(s);
      }

      public void EmitInitParam(IrLocal param, SlotRef incoming) {
        var src = incoming;
        if (param.Type.IsStruct)
          src = new(this.EmitStructCopyValue(param.Type.StructType!, src.Lo));

        if (this._captured.Contains(param)) {
          this._w.RequireMemory();
          var words = WordSize(param.Type);
          this._w.EmitLoadConst32("R0", words);
          this._w.CallL1("pmal");
          this._w.EmitCopySlot32(this._locals[param].Lo, "R0");
          this.EmitWriteCell(this._locals[param].Lo, src);
        } else if (this._addrTaken.Contains(param)) {
          this._w.RequireMemory();
          var words = WordSize(param.Type);
          this._w.EmitLoadConst32("R0", 1 + words);
          this._w.CallL1("pmal");
          this._w.EmitCopySlot32(this._locals[param].Lo, "R0");
          this._w.EmitCopySlot32("R1", this._locals[param].Lo);
          this._w.EmitLoadConst32("R0", 1);
          this._w.EmitMemWrite();
          this.EmitWriteCellOffset(this._locals[param].Lo, 1, src);
        } else {
          this._w.EmitCopyValue(this._locals[param], src);
        }
      }

      private void EmitWriteCell(string cellPtr, SlotRef val) {
        this._w.EmitCopySlot32("R1", cellPtr);
        this._w.EmitCopySlot32("R0", val.Is64 ? val.Hi! : val.Lo);
        this._w.EmitMemWrite();
        if (val.Is64) {
          this._w.EmitCopySlot32("R0", cellPtr);
          this._w.EmitLoadConst32("R1", 1);
          this._w.CallL1("padd");
          this._w.EmitCopySlot32("R1", "R0");
          this._w.EmitCopySlot32("R0", val.Lo);
          this._w.EmitMemWrite();
        }
      }

      private void EmitWriteCellOffset(string basePtr, int offset, SlotRef val) {
        this._w.EmitCopySlot32("R0", basePtr);
        this._w.EmitLoadConst32("R1", offset);
        this._w.CallL1("padd");
        this._w.EmitCopySlot32("R1", "R0");
        this._w.EmitCopySlot32("R0", val.Is64 ? val.Hi! : val.Lo);
        this._w.EmitMemWrite();
        if (val.Is64) {
          this._w.EmitCopySlot32("R0", basePtr);
          this._w.EmitLoadConst32("R1", offset + 1);
          this._w.CallL1("padd");
          this._w.EmitCopySlot32("R1", "R0");
          this._w.EmitCopySlot32("R0", val.Lo);
          this._w.EmitMemWrite();
        }
      }

      private void EmitReadLocal(IrLocal local, SlotRef dst) {
        if (this._captured.Contains(local)) {
          this._w.EmitCopySlot32("R0", this._locals[local].Lo);
          this._w.EmitMemRead();
          if (dst.Is64) {
            this._w.EmitCopySlot32(dst.Hi!, "R0");
            this._w.EmitCopySlot32("R0", this._locals[local].Lo);
            this._w.EmitLoadConst32("R1", 1);
            this._w.CallL1("padd");
            this._w.EmitMemRead();
            this._w.EmitCopySlot32(dst.Lo, "R0");
          } else {
            this._w.EmitCopySlot32(dst.Lo, "R0");
          }
        } else if (this._addrTaken.Contains(local)) {
          this._w.EmitCopySlot32("R0", this._locals[local].Lo);
          this._w.EmitLoadConst32("R1", 1);
          this._w.CallL1("padd");
          this._w.EmitMemRead();
          if (dst.Is64) {
            this._w.EmitCopySlot32(dst.Hi!, "R0");
            this._w.EmitCopySlot32("R0", this._locals[local].Lo);
            this._w.EmitLoadConst32("R1", 2);
            this._w.CallL1("padd");
            this._w.EmitMemRead();
            this._w.EmitCopySlot32(dst.Lo, "R0");
          } else {
            this._w.EmitCopySlot32(dst.Lo, "R0");
          }
        } else {
          this._w.EmitCopyValue(dst, this._locals[local]);
        }
      }

      public void EmitWriteLocal(IrLocal local, SlotRef src, bool copyStruct = true) {
        var val = src;
        if (copyStruct && local.Type.IsStruct)
          val = new(this.EmitStructCopyValue(local.Type.StructType!, src.Lo));

        if (this._captured.Contains(local))
          this.EmitWriteCell(this._locals[local].Lo, val);
        else if (this._addrTaken.Contains(local))
          this.EmitWriteCellOffset(this._locals[local].Lo, 1, val);
        else
          this._w.EmitCopyValue(this._locals[local], val);
      }

      public void EmitDefaultValue(IrType type, SlotRef dst) {
        if (type.IsStruct) {
          var ptr = this.EmitStructDefault(type.StructType!, 0);
          this._w.EmitCopySlot32(dst.Lo, ptr.Lo);
        } else if (type.Integral.IsLong) {
          this._w.EmitLoadConst32(dst.Hi!, 0);
          this._w.EmitLoadConst32(dst.Lo, 0);
        } else {
          this._w.EmitLoadConst32(dst.Lo, 0);
        }
      }

      public void EmitBlock(IrBlock block, LoopTargets targets) {
        foreach (var stmt in block.Statements)
          this.EmitStatement(stmt, targets);
      }

      private void EmitStatement(IrStmt stmt, LoopTargets targets) {
        switch (stmt) {
          case IrBlock nested:
            this.EmitBlock(nested, targets);
            break;
          case IrDeclare decl:
            this.EmitDeclare(decl);
            break;
          case IrAssign assign:
            this.EmitAssign(assign);
            break;
          case IrGlobalAssign gAssign: {
            var val = this.EmitExpr(gAssign.Value, 0);
            this._w.EmitCopyValue(this._w._globalSlots[gAssign.Global], val);
            break;
          }
          case IrStore store:
            this.EmitStore(store);
            break;
          case IrFieldStore fStore:
            this.EmitFieldStore(fStore);
            break;
          case IrExprStmt exprStmt:
            this.EmitExpr(exprStmt.Expression, 0);
            break;
          case IrWriteLine write:
            this.EmitWriteLine(write);
            break;
          case IrIf conditional:
            this.EmitIf(conditional, targets);
            break;
          case IrSwitch switching:
            this.EmitSwitch(switching, targets);
            break;
          case IrWhile whileLoop:
            this.EmitLoop(whileLoop.Body, whileLoop.Condition, null, [], false);
            break;
          case IrDoWhile doLoop:
            this.EmitLoop(doLoop.Body, doLoop.Condition, null, [], true);
            break;
          case IrFor forLoop:
            this.EmitLoop(forLoop.Body, forLoop.Condition, forLoop.Step, forLoop.PerIteration, false);
            break;
          case IrBreak:
            this.EmitBreak(targets);
            break;
          case IrContinue:
            this.EmitContinue(targets);
            break;
          case IrReturn ret:
            this.EmitReturn(ret);
            break;
          case IrUsing use:
            this.EmitBlock(use.Lowered(), targets);
            break;
          case IrTry attempt:
            this.EmitTry(attempt, targets);
            break;
          case IrThrow thrown:
            this.EmitThrow(thrown.Exception);
            break;
          case IrRethrow:
            this.EmitRethrow();
            break;
          case IrForEachCollection feCol:
            this.EmitForEachCollection(feCol);
            break;
          case IrForEachSequence feSeq:
            this.EmitForEachSequence(feSeq);
            break;
          case IrYield yieldStmt:
            this.EmitYield(yieldStmt);
            break;
          case IrYieldBreak:
            this.EmitYieldBreak();
            break;
          case IrYieldFrom yieldFrom:
            this.EmitYieldFrom(yieldFrom);
            break;
          default:
            throw new Refusal(stmt.GetType().Name);
        }
      }

      private void EmitDeclare(IrDeclare decl) {
        var local = decl.Local;
        if (this._captured.Contains(local)) {
          this._w.RequireMemory();
          var val = decl.Initializer is not null
            ? this.EmitExpr(decl.Initializer, 0)
            : this.EmitDefaultToTemp(local.Type, 0);
          if (decl.Initializer is not null && local.Type.IsStruct) {
            var copied = this.EmitStructCopyValue(local.Type.StructType!, val.Lo);
            var copyTmp = this.GetTemp(0, false);
            this._w.EmitCopySlot32(copyTmp.Lo, copied);
            val = copyTmp;
          }
          this._w.EmitLoadConst32("R0", WordSize(local.Type));
          this._w.CallL1("pmal");
          this._w.EmitCopySlot32(this._locals[local].Lo, "R0");
          this.EmitWriteCell(this._locals[local].Lo, val);
          return;
        }

        if (this._addrTaken.Contains(local)) {
          this._w.RequireMemory();
          var val = decl.Initializer is not null
            ? this.EmitExpr(decl.Initializer, 0)
            : this.EmitDefaultToTemp(local.Type, 0);
          this._w.EmitLoadConst32("R0", 1 + WordSize(local.Type));
          this._w.CallL1("pmal");
          this._w.EmitCopySlot32(this._locals[local].Lo, "R0");
          this._w.EmitCopySlot32("R1", this._locals[local].Lo);
          this._w.EmitLoadConst32("R0", 1);
          this._w.EmitMemWrite();
          this.EmitWriteCellOffset(this._locals[local].Lo, 1, val);
          return;
        }

        if (decl.Initializer is { } init) {
          this.EmitAssignDirect(local, init);
        } else if (local.Type.IsStruct && local.Type.StructType!.HasDefault) {
          this.EmitDefaultValue(local.Type, this._locals[local]);
        } else {
          this.EmitDefaultValue(local.Type, this._locals[local]);
        }
      }

      private SlotRef EmitDefaultToTemp(IrType type, int slot) {
        var tmp = this.GetTemp(slot, type.Integral.IsLong);
        this.EmitDefaultValue(type, tmp);
        return tmp;
      }

      private void EmitAssign(IrAssign assign) => this.EmitAssignDirect(assign.Local, assign.Value);

      private void EmitAssignDirect(IrLocal local, IrExpr value) {
        // Fast zero-extra-temp path for simple I32 local assignment (keeps 495-local budget exact!).
        if (!this._captured.Contains(local) && !this._addrTaken.Contains(local) && local.Type.Representation == IrType.I32) {
          var dst = this._locals[local].Lo;
          if (value is IrConst { Type: var t } c && t.Representation == IrType.I32) {
            this._w.EmitLoadConst32(dst, unchecked((int)c.Value));
            return;
          }

          if (value is IrLocalRef lr && !this._captured.Contains(lr.Local) && !this._addrTaken.Contains(lr.Local)) {
            this._w.EmitCopySlot32(dst, this._locals[lr.Local].Lo);
            return;
          }
        }

        var evaluated = this.EmitExpr(value, 0);
        this.EmitWriteLocal(local, evaluated, copyStruct: true);
      }

      private void EmitIf(IrIf conditional, LoopTargets targets) {
        var yes = this._w.Label();
        var end = this._w.Label();
        var no = conditional.Else is null ? end : this._w.Label();
        this.EmitBranch(conditional.Condition, yes, no, 0);
        this._w.Mark(yes);
        this.EmitBlock(conditional.Then, targets);
        if (conditional.Else is { } alt) {
          this._w.Jump(end);
          this._w.Mark(no);
          this.EmitBlock(alt, targets);
        }

        this._w.Mark(end);
      }

      private void EmitSwitch(IrSwitch switching, LoopTargets targets) {
        var val = this.EmitExpr(switching.Value, 0);
        var valSlot = this.GetTemp(0, val.Is64);
        this._w.EmitCopyValue(valSlot, val);
        var end = this._w.Label();
        var armLabels = new string[switching.Sections.Count];
        string? defaultLabel = null;
        for (var i = 0; i < switching.Sections.Count; ++i) {
          var sec = switching.Sections[i];
          var lbl = this._w.Label();
          armLabels[i] = lbl;
          if (sec.IsDefault) defaultLabel = lbl;
          foreach (var raw in sec.Labels) {
            var next = this._w.Label();
            if (val.Is64) {
              var bits = unchecked((ulong)raw);
              var hi = unchecked((uint)(bits >> 32)).ToString("X8", CultureInfo.InvariantCulture);
              var lo = unchecked((uint)bits).ToString("X8", CultureInfo.InvariantCulture);
              for (var d = 0; d < _digitCount; ++d)
                this._w.Line($"IF NOT {Read(Digit(valSlot.Hi!, d))}=={hi[d]} GOTO {next}");
              for (var d = 0; d < _digitCount; ++d)
                this._w.Line($"IF NOT {Read(Digit(valSlot.Lo, d))}=={lo[d]} GOTO {next}");
            } else {
              var bits = unchecked((uint)IrOperators.Wrap(switching.Value.Type.Integral, raw)).ToString("X8", CultureInfo.InvariantCulture);
              for (var d = 0; d < _digitCount; ++d)
                this._w.Line($"IF NOT {Read(Digit(valSlot.Lo, d))}=={bits[d]} GOTO {next}");
            }

            this._w.Jump(lbl);
            this._w.Mark(next);
          }
        }

        this._w.Jump(defaultLabel ?? end);
        var secTargets = new LoopTargets(end, targets.Continue, this._tryStack.Count);
        for (var i = 0; i < switching.Sections.Count; ++i) {
          this._w.Mark(armLabels[i]);
          this.EmitBlock(switching.Sections[i].Body, secTargets);
          this._w.Jump(end);
        }

        this._w.Mark(end);
      }

      private void EmitLoop(IrBlock body, IrExpr condition, IrBlock? step, IReadOnlyList<IrLocal> perIteration, bool postTest) {
        var start = this._w.Label();
        var test = this._w.Label();
        var end = this._w.Label();
        var advance = step is null && perIteration.Count == 0 ? test : this._w.Label();

        if (perIteration.Count > 0)
          this.EmitClonePerIteration(perIteration);

        if (!postTest)
          this._w.Jump(test);
        this._w.Mark(start);
        var loopTargets = new LoopTargets(end, advance, this._tryStack.Count);
        this.EmitBlock(body, loopTargets);
        if (step is not null || perIteration.Count > 0) {
          this._w.Mark(advance);
          if (perIteration.Count > 0)
            this.EmitClonePerIteration(perIteration);
          if (step is not null)
            this.EmitBlock(step, loopTargets);
        }

        this._w.Mark(test);
        this.EmitBranch(condition, start, end, 0);
        this._w.Mark(end);
      }

      private void EmitClonePerIteration(IReadOnlyList<IrLocal> perIteration) {
        foreach (var local in perIteration) {
          if (!this._captured.Contains(local))
            continue;
          var tmp = this.GetTemp(0, local.Type.Integral.IsLong);
          this.EmitReadLocal(local, tmp);
          this._w.EmitLoadConst32("R0", WordSize(local.Type));
          this._w.CallL1("pmal");
          this._w.EmitCopySlot32(this._locals[local].Lo, "R0");
          this.EmitWriteCell(this._locals[local].Lo, tmp);
        }
      }

      private TryContext? FindEnclosingFinally(int stopDepth) {
        var depth = this._tryStack.Count;
        foreach (var ctx in this._tryStack) {
          if (depth <= stopDepth) break;
          if (ctx.FinallyLabel is not null) return ctx;
          --depth;
        }

        return null;
      }

      private string FinModeVar(int idx) {
        var v = $"FM{this._fnId & 0xFF:X2}{idx:X1}";
        this._w.ReserveVar(v, 1);
        return v;
      }

      private string FinRetHiVar(int idx) {
        var v = $"FH{this._fnId & 0xFF:X2}{idx:X1}";
        this._w.ReserveSlotVars(v);
        return v;
      }

      private string FinRetLoVar(int idx) {
        var v = $"FL{this._fnId & 0xFF:X2}{idx:X1}";
        this._w.ReserveSlotVars(v);
        return v;
      }

      private void EmitBreak(LoopTargets targets) {
        var fin = this.FindEnclosingFinally(targets.TryDepth);
        if (fin is not null) {
          this._w.Set(this.FinModeVar(fin.FinIndex), "2");
          this._w.Jump(fin.FinallyLabel!);
          return;
        }

        if (this._inForEachCallback && targets.Break is null) {
          this._w.Set("PLYFC", "1");
          this._w.Jump(this.ExitTarget);
          return;
        }

        this._w.Jump(targets.Break!);
      }

      private void EmitContinue(LoopTargets targets) {
        var fin = this.FindEnclosingFinally(targets.TryDepth);
        if (fin is not null) {
          this._w.Set(this.FinModeVar(fin.FinIndex), "3");
          this._w.Jump(fin.FinallyLabel!);
          return;
        }

        if (this._inForEachCallback && targets.Continue is null) {
          this._w.Jump(this.ExitTarget);
          return;
        }

        this._w.Jump(targets.Continue!);
      }

      private void EmitReturn(IrReturn ret) {
        // Simple parameterless Int32 kernel: preserve exact PLYOUT reservation & output!
        if (this._w._simpleKernel is not null && this._fnId < 0) {
          var val = this.EmitExpr(ret.Value!, 0);
          var fin = this.FindEnclosingFinally(0);
          if (fin is not null) {
            this._w.Set(this.FinModeVar(fin.FinIndex), "1");
            this._w.EmitCopySlot32(this.FinRetLoVar(fin.FinIndex), val.Lo);
            this._w.Jump(fin.FinallyLabel!);
            return;
          }

          if (!this._w._hasKernelReturn) {
            this._w.Reserve(_output.Length, _digitCount);
            this._w._hasKernelReturn = true;
          }

          this._w.Set(_output, PackSlot(val.Lo));
          this._w.Jump(_print);
          return;
        }

        if (ret.Value is { } expr) {
          var val = this.EmitExpr(expr, 0);
          if (expr.Type.IsStruct)
            val = new(this.EmitStructCopyValue(expr.Type.StructType!, val.Lo));
          if (val.Is64) {
            this._w.EmitCopySlot32(this._w.Reg(0), val.Hi!);
            this._w.EmitCopySlot32(this._w.Reg(1), val.Lo);
          } else {
            this._w.EmitCopySlot32(this._w.Reg(0), val.Lo);
          }
        }

        var outerFin = this.FindEnclosingFinally(0);
        if (outerFin is not null) {
          this._w.Set(this.FinModeVar(outerFin.FinIndex), "1");
          if (ret.Value is not null) {
            if (ret.Value.Type.Integral.IsLong) {
              this._w.EmitCopySlot32(this.FinRetHiVar(outerFin.FinIndex), "R0");
              this._w.EmitCopySlot32(this.FinRetLoVar(outerFin.FinIndex), "R1");
            } else {
              this._w.EmitCopySlot32(this.FinRetLoVar(outerFin.FinIndex), "R0");
            }
          }

          this._w.Jump(outerFin.FinallyLabel!);
          return;
        }

        if (this._inForEachCallback) {
          this._w.Set("PLYFC", "2");
          if (ret.Value is not null) {
            this._w.ReserveSlotVars("FR0");
            this._w.EmitCopySlot32("FR0", "R0");
            if (ret.Value.Type.Integral.IsLong) {
              this._w.ReserveSlotVars("FR1");
              this._w.EmitCopySlot32("FR1", "R1");
            }
          }

          this._w.Jump(this.ExitTarget);
          return;
        }

        this._w.Jump(this.ExitTarget);
      }

      private void EmitTry(IrTry attempt, LoopTargets targets) {
        this._w.RequireExceptions();
        var hasCatch = attempt.Catches.Count > 0;
        var hasFinally = attempt.Finally is not null;
        var catchLabel = hasCatch ? this._w.Label() : null;
        var finallyLabel = hasFinally ? this._w.Label() : null;
        var endLabel = this._w.Label();
        var finIdx = hasFinally ? this._nextFin++ : -1;

        if (hasFinally)
          this._w.Set(this.FinModeVar(finIdx), "0");

        var bodyUnwind = catchLabel ?? finallyLabel ?? this.CurrentUnwindLabel();
        this._tryStack.Push(new(bodyUnwind, finallyLabel, finIdx));
        this.EmitBlock(attempt.Body, targets);
        this._tryStack.Pop();
        this._w.Jump(finallyLabel ?? endLabel);

        if (hasCatch) {
          this._w._needsIsa = true;
          this._w.RequireL2();
          this._w.Mark(catchLabel!);
          var catchUnwind = finallyLabel ?? this.CurrentUnwindLabel();
          this._tryStack.Push(new(catchUnwind, finallyLabel, finIdx));

          foreach (var clause in attempt.Catches) {
            var nextClause = this._w.Label();
            var classId = this._w._classIds[clause.Class];
            this._w.EmitLoadConst32(this._w.Reg(0), 0);
            this._w.EmitLoadConst32(this._w.Reg(1), classId);
            this._w.Set("R06", "%ET0%");
            this._w.Set("R07", "%ET1%");
            this._w.CallL2("tisa");
            this._w.Line($"IF NOT %PLYF%==1 GOTO {nextClause}");

            if (clause.Local is { } cl)
              this.EmitWriteLocal(cl, new("EO"), copyStruct: false);

            if (clause.Filter is { } filter) {
              this._w.ReserveSlotVars("FXO");
              this._w.ReserveVar("FXT0", 1);
              this._w.ReserveVar("FXT1", 1);
              this._w.ReserveVar("FXM", 24);
              this._w.EmitCopySlot32("FXO", "EO");
              this._w.Set("FXT0", "%ET0%");
              this._w.Set("FXT1", "%ET1%");
              this._w.Set("FXM", "%PLYTR%");
              this._w.Set("PLYEX", "0");
              var filterOk = this._w.Label();
              var filterFail = this._w.Label();
              this._tryStack.Push(new(filterFail, null, -1));
              this.EmitBranch(filter, filterOk, filterFail, 0);
              this._tryStack.Pop();

              this._w.Mark(filterFail);
              this._w.Set("PLYEX", "1");
              this._w.EmitCopySlot32("EO", "FXO");
              this._w.Set("ET0", "%FXT0%");
              this._w.Set("ET1", "%FXT1%");
              this._w.Set("PLYTR", "%FXM%");
              this._w.Jump(nextClause);

              this._w.Mark(filterOk);
              this._w.EmitCopySlot32("EO", "FXO");
              this._w.Set("ET0", "%FXT0%");
              this._w.Set("ET1", "%FXT1%");
              this._w.Set("PLYTR", "%FXM%");
            }

            if (this._w._needsRethrow || ContainsRethrow(clause.Body)) {
              this._w._needsRethrow = true;
              this._w.ReserveSlotVars("ERO");
              this._w.ReserveVar("ERT0", 1);
              this._w.ReserveVar("ERT1", 1);
              this._w.ReserveVar("ERM", 24);
              this._w.EmitCopySlot32("ERO", "EO");
              this._w.Set("ERT0", "%ET0%");
              this._w.Set("ERT1", "%ET1%");
              this._w.Set("ERM", "%PLYTR%");
            }

            this._w.Set("PLYEX", "0");
            this.EmitBlock(clause.Body, targets);
            this._w.Jump(finallyLabel ?? endLabel);
            this._w.Mark(nextClause);
          }

          this._tryStack.Pop();
          if (hasFinally) {
            this._w.Set(this.FinModeVar(finIdx), "4");
            this._w.Jump(finallyLabel!);
          } else {
            this._w.Jump(this.CurrentUnwindLabel());
          }
        }

        if (hasFinally) {
          this._w.Mark(finallyLabel!);
          var fm = this.FinModeVar(finIdx);
          var feo = $"FE{this._fnId & 0xFF:X2}{finIdx:X1}";
          var ft0 = $"F0{this._fnId & 0xFF:X2}{finIdx:X1}";
          var ft1 = $"F1{this._fnId & 0xFF:X2}{finIdx:X1}";
          var ftr = $"FT{this._fnId & 0xFF:X2}{finIdx:X1}";
          this._w.ReserveSlotVars(feo);
          this._w.ReserveVar(ft0, 1);
          this._w.ReserveVar(ft1, 1);
          this._w.ReserveVar(ftr, 24);
          this._w.Line($"IF \"%PLYEX%\"==\"1\" SET {fm}=4");
          this._w.EmitCopySlot32(feo, "EO");
          this._w.Set(ft0, "%ET0%");
          this._w.Set(ft1, "%ET1%");
          this._w.Set(ftr, "%PLYTR%");
          this._w.Set("PLYEX", "0");

          this.EmitBlock(attempt.Finally!, targets);

          var outerFin = this.FindEnclosingFinally(0);
          var chkRet = this._w.Label();
          var chkBrk = this._w.Label();
          var chkCnt = this._w.Label();
          this._w.Line($"IF \"%{fm}%\"==\"0\" GOTO {endLabel}");
          this._w.Line($"IF NOT \"%{fm}%\"==\"4\" GOTO {chkRet}");
          this._w.EmitCopySlot32("EO", feo);
          this._w.Set("ET0", Read(ft0));
          this._w.Set("ET1", Read(ft1));
          this._w.Set("PLYTR", Read(ftr));
          this._w.Set("PLYEX", "1");
          this._w.Jump(this.CurrentUnwindLabel());

          this._w.Mark(chkRet);
          this._w.Line($"IF NOT \"%{fm}%\"==\"1\" GOTO {chkBrk}");
          if (this._w._simpleKernel is not null && this._fnId < 0) {
            if (!this._w._hasKernelReturn) {
              this._w.Reserve(_output.Length, _digitCount);
              this._w._hasKernelReturn = true;
            }

            this._w.Set(_output, PackSlot(this.FinRetLoVar(finIdx)));
            this._w.Jump(_print);
          } else {
            if (this._fn.ReturnType.Representation != IrType.Void) {
              if (this._fn.ReturnType.Integral.IsLong) {
                this._w.EmitCopySlot32(this._w.Reg(0), this.FinRetHiVar(finIdx));
                this._w.EmitCopySlot32(this._w.Reg(1), this.FinRetLoVar(finIdx));
              } else {
                this._w.EmitCopySlot32(this._w.Reg(0), this.FinRetLoVar(finIdx));
              }
            }

            if (outerFin is not null) {
              this._w.Set(this.FinModeVar(outerFin.FinIndex), "1");
              if (this._fn.ReturnType.Representation != IrType.Void) {
                if (this._fn.ReturnType.Integral.IsLong) {
                  this._w.EmitCopySlot32(this.FinRetHiVar(outerFin.FinIndex), "R0");
                  this._w.EmitCopySlot32(this.FinRetLoVar(outerFin.FinIndex), "R1");
                } else {
                  this._w.EmitCopySlot32(this.FinRetLoVar(outerFin.FinIndex), "R0");
                }
              }

              this._w.Jump(outerFin.FinallyLabel!);
            } else {
              this._w.Jump(this.ExitTarget);
            }
          }

          this._w.Mark(chkBrk);
          this._w.Line($"IF NOT \"%{fm}%\"==\"2\" GOTO {chkCnt}");
          this._w.Jump(targets.Break ?? endLabel);

          this._w.Mark(chkCnt);
          this._w.Jump(targets.Continue ?? endLabel);
        }

        this._w.Mark(endLabel);
      }

      private static bool ContainsRethrow(IrBlock block)
        => IrSequences.Statements(block).Any(s => s is IrRethrow);

      private void EmitThrow(IrExpr exception) {
        // A helper of the library raises the trap of its exception as the program's own operations
        // raise it, without an object: what it throws is one of the classes of the IR's traps.
        if (this._w.IsCopied(this._fn.Name) && exception is IrNew { Type.ClassType: { } thrown } && TrapName(thrown) is { } trap) {
          this.EmitTrap(thrown, trap);
          return;
        }

        this._w.RequireExceptions();
        this._w.RequireMemory();
        var obj = this.EmitExpr(exception, 0);
        var notNull = this._w.Label();
        this._w.EmitJumpIfNonZero32(obj.Lo, notNull);
        this.EmitTrap(IrExceptionClass.NullReferenceException, "NullReference");
        this._w.Mark(notNull);
        this._w.EmitCopySlot32("EO", obj.Lo);
        this._w.EmitCopySlot32("R0", obj.Lo);
        this._w.EmitMemRead();
        this._w.Set("ET0", "%R06%");
        this._w.Set("ET1", "%R07%");
        this._w.Set("PLYTR", "Exception");
        this._w.Set("PLYEX", "1");
        this._w.Jump(this.CurrentUnwindLabel());
      }

      private void EmitRethrow() {
        this._w.RequireExceptions();
        this._w._needsRethrow = true;
        this._w.EmitCopySlot32("EO", "ERO");
        this._w.Set("ET0", "%ERT0%");
        this._w.Set("ET1", "%ERT1%");
        this._w.Set("PLYTR", "%ERM%");
        this._w.Set("PLYEX", "1");
        this._w.Jump(this.CurrentUnwindLabel());
      }

      private void EmitStore(IrStore store) {
        this._w.RequireMemory();
        var arr = this.EmitExpr(store.Array, 0);
        var idx = this.EmitExpr(store.Index, 1);
        var val = this.EmitExpr(store.Value, 2);
        var arrTmp = this.GetTemp(0, false);
        var idxTmp = this.GetTemp(1, false);
        var valTmp = this.GetTemp(2, val.Is64);
        this._w.EmitCopySlot32(arrTmp.Lo, arr.Lo);
        this._w.EmitCopySlot32(idxTmp.Lo, idx.Lo);
        if (store.Value.Type.IsStruct)
          val = new(this.EmitStructCopyValue(store.Value.Type.StructType!, val.Lo));
        this._w.EmitCopyValue(valTmp, val);

        var elemWords = WordSize(store.Value.Type);
        if (store.Array.Type.IsView) {
          // View: [0]=arrPtr, [1]=offset, [2]=len.
          var baseArr = this.GetTemp(4, false);
          var viewOff = this.GetTemp(5, false);
          var viewLen = this.GetTemp(6, false);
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
          this.EmitWriteArrayElement(baseArr.Lo, "R0", elemWords, valTmp);
        } else {
          this.EmitNullCheck(arrTmp.Lo);
          this._w.EmitCopySlot32("R0", arrTmp.Lo);
          this._w.EmitMemRead();
          var lenTmp = this.GetTemp(4, false);
          this._w.EmitCopySlot32(lenTmp.Lo, "R0");
          this.EmitBoundsCheck(idxTmp.Lo, lenTmp.Lo, IrExceptionClass.IndexOutOfRangeException, "IndexOutOfRange");
          this.EmitWriteArrayElement(arrTmp.Lo, idxTmp.Lo, elemWords, valTmp);
        }
      }

      private void EmitWriteArrayElement(string arrPtrSlot, string idxSlot, int elemWords, SlotRef val) {
        // addr = arrPtr + 1 + idx * elemWords
        this._w.EmitCopySlot32("R0", idxSlot);
        if (elemWords == 2) {
          this._w.EmitCopySlot32("R1", idxSlot);
          this._w.CallL1("padd");
        }

        this._w.EmitLoadConst32("R1", 1);
        this._w.CallL1("padd");
        this._w.EmitCopySlot32("R1", arrPtrSlot);
        this._w.CallL1("padd");
        this._w.EmitCopySlot32("R1", "R0");
        if (elemWords == 2) {
          var addrTmp = this._w.Reg(7);
          this._w.EmitCopySlot32(addrTmp, "R0");
          this._w.EmitCopySlot32("R0", val.Hi!);
          this._w.EmitMemWrite();
          this._w.EmitCopySlot32("R0", addrTmp);
          this._w.EmitLoadConst32("R1", 1);
          this._w.CallL1("padd");
          this._w.EmitCopySlot32("R1", "R0");
          this._w.EmitCopySlot32("R0", val.Lo);
          this._w.EmitMemWrite();
        } else {
          this._w.EmitCopySlot32("R0", val.Lo);
          this._w.EmitMemWrite();
        }
      }

      private void EmitFieldStore(IrFieldStore store) {
        this._w.RequireMemory();
        SlotRef target;
        int fieldOffset;
        if (store.Target.Type.IsObject) {
          target = this.EmitExpr(store.Target, 0);
          fieldOffset = 1 + this._w._fieldOffsets[store.Field];
        } else {
          target = this.EmitPlaceAddress(store.Target, 0);
          fieldOffset = this._w._fieldOffsets[store.Field];
        }

        var tgtTmp = this.GetTemp(0, false);
        this._w.EmitCopySlot32(tgtTmp.Lo, target.Lo);
        var val = this.EmitExpr(store.Value, 1);
        var valTmp = this.GetTemp(1, val.Is64);
        if (store.Value.Type.IsStruct)
          val = new(this.EmitStructCopyValue(store.Value.Type.StructType!, val.Lo));
        this._w.EmitCopyValue(valTmp, val);
        if (store.Target.Type.IsObject)
          this.EmitNullCheck(tgtTmp.Lo);
        this.EmitWriteCellOffset(tgtTmp.Lo, fieldOffset, valTmp);
      }

      private SlotRef EmitPlaceAddress(IrExpr place, int slot) {
        switch (place) {
          case IrLocalRef lr: {
            var dst = this.GetTemp(slot, false);
            this.EmitReadLocal(lr.Local, dst);
            return dst;
          }
          case IrArrayLoad load:
            return this.EmitArrayLoadRaw(load, slot, copyStruct: false);
          case IrFieldLoad fl: {
            var basePtr = fl.Target.Type.IsObject ? this.EmitExpr(fl.Target, slot) : this.EmitPlaceAddress(fl.Target, slot);
            if (fl.Target.Type.IsObject)
              this.EmitNullCheck(basePtr.Lo);
            var off = (fl.Target.Type.IsObject ? 1 : 0) + this._w._fieldOffsets[fl.Field];
            this._w.EmitCopySlot32("R0", basePtr.Lo);
            this._w.EmitLoadConst32("R1", off);
            this._w.CallL1("padd");
            this._w.EmitMemRead();
            var dst = this.GetTemp(slot, false);
            this._w.EmitCopySlot32(dst.Lo, "R0");
            return dst;
          }
          default:
            return this.EmitExpr(place, slot);
        }
      }

      private void EmitWriteLine(IrWriteLine write) {
        this._w.RequireStrings();
        var staticLen = EstimateStaticWriteLineLength(write.Value);
        if (staticLen > _lineLimit)
          throw new Refusal($"an expanded ECHO command longer than {_lineLimit} bytes");
        var strHandle = this.EmitExpr(write.Value, 0);
        var isNull = this._w.Label();
        var done = this._w.Label();
        this._w.EmitJumpIfZero32(strHandle.Lo, isNull);
        this._w.EmitStrReadToPlys(strHandle.Lo);
        this._w.Line($"IF \"%PLYS%\"==\"\" GOTO {isNull}");
        this._w.Line("ECHO %PLYS%");
        this._w.Jump(done);
        this._w.Mark(isNull);
        this._w.Line("ECHO.");
        this._w.Mark(done);
      }

      private static int EstimateStaticWriteLineLength(IrExpr expr) {
        var total = 5; // "ECHO "
        void Walk(IrExpr e) {
          switch (e) {
            case IrStrConst s: total += s.Value.Length; break;
            case IrIntrinsic { Op: IrIntrinsicOp.StrConcat, Arguments: var parts }:
              foreach (var p in parts) Walk(p);
              break;
            case IrIntrinsic { Op: IrIntrinsicOp.FormatDotNet or IrIntrinsicOp.FormatEcma, Arguments: [var v] } when v.Type.IsInteger:
              total += v.Type.IsLong ? 20 : 11;
              break;
            case IrIntrinsic { Op: IrIntrinsicOp.FormatBoolDotNet or IrIntrinsicOp.FormatBoolEcma }:
              total += 5;
              break;
          }
        }

        Walk(expr);
        return total;
      }

      private void EmitForEachCollection(IrForEachCollection fe) {
        this._w.RequireMemory();
        var col = this.EmitExpr(fe.Collection, 0);
        var colSlot = this.GetTemp(10, false);
        var nodeSlot = this.GetTemp(11, false);
        var verSlot = this.GetTemp(12, false);
        this._w.EmitCopySlot32(colSlot.Lo, col.Lo);
        var isList = fe.Collection.Type.IsList;
        var isChecked = fe.Mode == EnumerationMode.Checked;
        if (isChecked) {
          this._w.EmitCopySlot32("R0", colSlot.Lo);
          this._w.EmitLoadConst32("R1", 2);
          this._w.CallL1("padd");
          this._w.EmitMemRead();
          this._w.EmitCopySlot32(verSlot.Lo, "R0");
        }

        // node = mem[col + 1] (headPtr).
        this._w.EmitCopySlot32("R0", colSlot.Lo);
        this._w.EmitLoadConst32("R1", 1);
        this._w.CallL1("padd");
        this._w.EmitMemRead();
        this._w.EmitCopySlot32(nodeSlot.Lo, "R0");

        var lpStart = this._w.Label();
        var lpNext = this._w.Label();
        var lpEnd = this._w.Label();
        this._w.Mark(lpStart);
        if (isChecked) {
          this._w.EmitCopySlot32("R0", colSlot.Lo);
          this._w.EmitLoadConst32("R1", 2);
          this._w.CallL1("padd");
          this._w.EmitMemRead();
          var verOk = this._w.Label();
          var verBad = this._w.Label();
          for (var d = 0; d < _digitCount; ++d)
            this._w.Line($"IF NOT {Read(Digit("R0", d))}=={Read(Digit(verSlot.Lo, d))} GOTO {verBad}");
          this._w.Jump(verOk);
          this._w.Mark(verBad);
          this.EmitTrap(IrExceptionClass.InvalidOperationException, "CollectionModified");
          this._w.Mark(verOk);
        }

        this._w.EmitJumpIfZero32(nodeSlot.Lo, lpEnd);
        if (isList) {
          if (fe.Element is { } el) {
            this._w.EmitCopySlot32("R0", nodeSlot.Lo);
            this._w.EmitLoadConst32("R1", 1);
            this._w.CallL1("padd");
            this._w.EmitMemRead();
            var elTmp = this.GetTemp(0, false);
            this._w.EmitCopySlot32(elTmp.Lo, "R0");
            this.EmitWriteLocal(el, elTmp, copyStruct: true);
          }
        } else {
          // Map/Set: check used == 1 at node + 1.
          this._w.EmitCopySlot32("R0", nodeSlot.Lo);
          this._w.EmitLoadConst32("R1", 1);
          this._w.CallL1("padd");
          this._w.EmitMemRead();
          this._w.EmitJumpIfZero32("R0", lpNext);
          if (fe.Element is { } keyLocal) {
            this._w.EmitCopySlot32("R0", nodeSlot.Lo);
            this._w.EmitLoadConst32("R1", 2);
            this._w.CallL1("padd");
            this._w.EmitMemRead();
            var kTmp = this.GetTemp(0, false);
            this._w.EmitCopySlot32(kTmp.Lo, "R0");
            this.EmitWriteLocal(keyLocal, kTmp, copyStruct: true);
          }

          if (fe.Value is { } valLocal) {
            this._w.EmitCopySlot32("R0", nodeSlot.Lo);
            this._w.EmitLoadConst32("R1", 3);
            this._w.CallL1("padd");
            this._w.EmitMemRead();
            var vTmp = this.GetTemp(0, false);
            this._w.EmitCopySlot32(vTmp.Lo, "R0");
            this.EmitWriteLocal(valLocal, vTmp, copyStruct: true);
          }
        }

        this.EmitBlock(fe.Body, new(lpEnd, lpNext, this._tryStack.Count));
        this._w.Mark(lpNext);
        this._w.EmitCopySlot32("R0", nodeSlot.Lo);
        this._w.EmitMemRead();
        this._w.EmitCopySlot32(nodeSlot.Lo, "R0");
        this._w.Jump(lpStart);
        this._w.Mark(lpEnd);
      }

      private void EmitForEachSequence(IrForEachSequence fe) {
        this._w.RequireMemory();
        this._w.ReserveVar("PLYCB", 8);
        this._w.ReserveVar("PLYFC", 1);

        var seqObj = this.EmitExpr(fe.Sequence, 0);
        var seqSlot = this.GetTemp(0, false);
        this._w.EmitCopySlot32(seqSlot.Lo, seqObj.Lo);

        var cbId = this._w._nextForEachId++;
        var cbFnId = this._w._nextFunctionId++;
        var cbLabel = $"SC{cbId:X3}";
        this._w._pendingCallbacks.Enqueue((this._fn, cbFnId, cbLabel, fe.Element, fe.Body, this._locals, this._captured, this._addrTaken));

        // Invoke sequence producer (dispatch on mem[seqObj + 0] = seqId).
        var saveCb = $"CB{cbId:X2}";
        this._w.ReserveVar(saveCb, 8);
        this._w.Set(saveCb, "%PLYCB%");
        this._w.Set("PLYCB", cbLabel);
        this._w.Set("PLYFC", "0");
        this._w.EmitCopySlot32(this._w.ArgReg(0), seqSlot.Lo);
        var afterSeq = this._w.Label();
        this._w.Set(_retAddr, afterSeq);
        this._w.Jump("PSDIS");
        this._w.Mark(afterSeq);
        this._w.Set("PLYCB", Read(saveCb));
        this.CheckUnwind();
        var notRet = this._w.Label();
        this._w.Line($"IF NOT \"%PLYFC%\"==\"2\" GOTO {notRet}");
        this._w.Set("PLYFC", "0");
        if (this._fn.ReturnType.Representation != IrType.Void) {
          this._w.ReserveSlotVars("FR0");
          this._w.EmitCopySlot32(this._w.Reg(0), "FR0");
          if (this._fn.ReturnType.Integral.IsLong) {
            this._w.ReserveSlotVars("FR1");
            this._w.EmitCopySlot32(this._w.Reg(1), "FR1");
          }
        }

        var fin = this.FindEnclosingFinally(0);
        if (fin is not null) {
          this._w.Set(this.FinModeVar(fin.FinIndex), "1");
          if (this._fn.ReturnType.Representation != IrType.Void)
            this._w.EmitCopySlot32(this.FinRetLoVar(fin.FinIndex), "R0");
          this._w.Jump(fin.FinallyLabel!);
        } else {
          this._w.Jump(this.ExitTarget);
        }

        this._w.Mark(notRet);
      }

      private void EmitYield(IrYield yieldStmt) {
        var val = this.EmitExpr(yieldStmt.Value, 0);
        if (val.Is64) {
          this._w.EmitCopySlot32(this._w.Reg(0), val.Hi!);
          this._w.EmitCopySlot32(this._w.Reg(1), val.Lo);
        } else {
          this._w.EmitCopySlot32(this._w.Reg(0), val.Lo);
        }

        var resume = this._w.Label();
        this._w.Set(_retAddr, resume);
        this._w.Jump("%PLYCB%");
        this._w.Mark(resume);
        var cont = this._w.Label();
        this._w.Line($"IF \"%PLYFC%\"==\"0\" GOTO {cont}");
        this.EmitYieldBreak();
        this._w.Mark(cont);
      }

      private void EmitYieldBreak() {
        var fin = this.FindEnclosingFinally(0);
        if (fin is not null) {
          this._w.Set(this.FinModeVar(fin.FinIndex), "1");
          this._w.Jump(fin.FinallyLabel!);
        } else {
          this._w.Jump(this.ExitTarget);
        }
      }

      private void EmitYieldFrom(IrYieldFrom yieldFrom) {
        var seq = this.EmitExpr(yieldFrom.Sequence, 0);
        this._w.EmitCopySlot32(this._w.ArgReg(0), seq.Lo);
        var resume = this._w.Label();
        this._w.Set(_retAddr, resume);
        this._w.Jump("PSDIS");
        this._w.Mark(resume);
        this.CheckUnwind();
        var cont = this._w.Label();
        this._w.Line($"IF \"%PLYFC%\"==\"0\" GOTO {cont}");
        this.EmitYieldBreak();
        this._w.Mark(cont);
      }

      private void EmitNullCheck(string ptrSlot) {
        var ok = this._w.Label();
        this._w.EmitJumpIfNonZero32(ptrSlot, ok);
        this.EmitTrap(IrExceptionClass.NullReferenceException, "NullReference");
        this._w.Mark(ok);
      }

      private void EmitBoundsCheck(string idxSlot, string lenSlot, IrClassType exClass, string trapName) {
        // Unsigned compare idx < len catches both idx < 0 (high bit set) and idx >= len in ONE compare!
        this._w.EmitCopySlot32(this._w.Reg(0), idxSlot);
        this._w.EmitCopySlot32(this._w.Reg(1), lenSlot);
        this._w.CallL1("pcmpu");
        var ok = this._w.Label();
        this._w.Line($"IF %PLYF%==L GOTO {ok}");
        this.EmitTrap(exClass, trapName);
        this._w.Mark(ok);
      }

    }

  }

}
