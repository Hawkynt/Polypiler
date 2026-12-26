using System;
using System.Collections.Generic;
using System.Globalization;
using System.Linq;
using System.Text;
using Polypiler.Core.IR;

namespace Polypiler.Core.Backends.VBScript;

public static partial class VBScriptEmitter {

  private sealed partial class Writer {

    private string EmitExpr(IrExpr expression, StringBuilder pre, int indent) {
      if (!this.CheckType(expression.Type, this._currentFunction?.Name ?? this._module.Name))
        return "0";
      if (this.IsSharedArray(expression))
        return this.EmitSharedRead(expression, pre, indent);
      return this.EmitExprCore(expression, pre, indent);
    }

    /// <summary>An expression as its own form: a shared array as its <c>ply_Arr</c>.</summary>
    private string EmitExprCore(IrExpr expression, StringBuilder pre, int indent) {
      expression = this.Ordered(this.WithoutNaN(expression), pre, indent);
      return expression switch {
        IrConst c => IsNaN(c.Type, c.Value) ? $"{this.Use(VBScriptHelpers.NaN)}()" : FormatScalarLiteral(c.Type, c.Value),
        IrStrConst s => VBScriptNaming.StringLiteral(s.Value),
        IrConstRef cr => this._constNames[cr.Constant],
        IrLocalRef lr => this.EmitLocalRead(lr.Local),
        IrGlobalRef gr => this._globalNames[gr.Global],
        IrUnary u => this.EmitUnary(u, pre, indent),
        IrBinary b => this.EmitBinary(b, pre, indent),
        IrConvert conv => this.EmitConvert(conv, pre, indent),
        IrConditional cond => this.EmitConditional(cond, pre, indent),
        IrCall call => this.EmitCall(call, pre, indent),
        IrStep step => this.EmitStep(step, pre, indent),
        IrBind bind => this.EmitBind(bind, pre, indent),
        IrArrayLoad load => this.EmitArrayLoad(load, pre, indent),
        IrArrayLength len => this.EmitArrayLength(len, pre, indent),
        IrNewArray newArr => this.EmitNewArray(newArr, pre, indent),
        IrStructNew sn => this.EmitStructNew(sn, pre, indent),
        IrStructDefault sd => $"New {this._typeNames[sd.Type.StructType!]}",
        IrFieldLoad fl => this.EmitFieldLoad(fl, pre, indent),
        IrStructEquals se => this.EmitStructEquals(se, pre, indent),
        IrNew objNew => this.EmitObjectNew(objNew, pre, indent),
        IrNull n => NeedsSet(n.Type) ? "Nothing" : "Null",
        IrMethodCall mc => this.EmitMethodCallCore(mc, pre, indent, isStatement: false),
        IrReferenceEquals re => this.EmitReferenceEquals(re, pre, indent),
        IrNone none => NeedsSet(none.Type) ? "Nothing" : "Null",
        IrSome some when this.MayBeShared(some.Value)
          => this.ReportConstruct("the optional of a shared array, which VBScript would copy where the IR shares it"),
        IrSome some => this.EmitExpr(some.Value, pre, indent),
        IrIsNone isNone => this.EmitIsAbsent(isNone.Value, pre, indent),
        IrIsNull isNull => this.EmitIsAbsent(isNull.Value, pre, indent),
        IrUnwrap unwrap => this.EmitUnwrap(unwrap, pre, indent),
        IrCoalesce coalesce => this.EmitCoalesce(coalesce, pre, indent),
        IrThrowExpression te => this.EmitThrowExpr(te, pre, indent),
        IrTypeTest tt => this.EmitTypeTest(tt, pre, indent),
        IrCast cast => this.EmitCast(cast, pre, indent),
        IrAsCast asCast => this.EmitAsCast(asCast, pre, indent),
        IrGenericEquals ge => this.EmitGenericEquals(ge, pre, indent),
        IrGenericCompare gc => this.EmitGenericCompare(gc, pre, indent),
        IrLambda lambda => this.EmitLambda(lambda, pre, indent),
        IrFunctionRef fnRef => this.EmitFunctionRef(fnRef),
        IrBoundMethod bm => this.EmitBoundMethod(bm, pre, indent),
        IrInvoke invoke => this.EmitInvokeCore(invoke, pre, indent, isStatement: false),
        IrCollection col => this.EmitCollection(col, pre, indent),
        IrArraySequence arrSeq => this.EmitArraySequence(arrSeq, pre, indent),
        IrAsync asyncExpr => this.EmitAsyncExpr(asyncExpr, pre, indent),
        IrAwait awaitExpr => this.EmitAwait(awaitExpr, pre, indent),
        IrIntrinsic intrinsic => this.EmitIntrinsic(intrinsic, pre, indent),
        IrVariantOf made => this.EmitVariantOf(made, pre, indent),
        IrVariantTagOf tag => this.EmitVariantTagOf(tag, pre, indent),
        IrVariantValue value => this.EmitVariantValue(value, pre, indent),
        _ => this.ReportConstruct(expression.GetType().Name)
      };
    }

    private string CopyIfStruct(IrType type, string expr, StringBuilder pre, int indent) {
      if (!type.IsStruct || expr.StartsWith("New ", StringComparison.Ordinal))
        return expr;
      var tmp = this.NewTemp("ply_s");
      pre.Append(Indent(indent)).Append("Set ").Append(tmp).Append(" = (").Append(expr).Append(").ply_clone()\n");
      return tmp;
    }

    private string EmitUnary(IrUnary unary, StringBuilder pre, int indent) {
      var operand = this.EmitExpr(unary.Operand, pre, indent);
      var type = unary.Type.Integral;
      return unary.Op switch {
        IrUnaryOp.LogicalNot => $"(Not ({operand}))",
        IrUnaryOp.BitNot when type.Representation == IrType.I32 => $"{this.Use(VBScriptHelpers.Not32)}({operand})",
        IrUnaryOp.BitNot when type.Representation == IrType.U32 => $"{this.Use(VBScriptHelpers.U32)}({this.Use(VBScriptHelpers.Not32)}({operand}))",
        IrUnaryOp.BitNot when type.Representation == IrType.I64 => $"{this.Use(VBScriptHelpers.Not64)}({operand})",
        IrUnaryOp.BitNot => $"{this.Use(VBScriptHelpers.U64)}({this.Use(VBScriptHelpers.Not64)}({operand}))",
        IrUnaryOp.Negate when type.IsFloat => $"(-CDbl({operand}))",
        IrUnaryOp.Negate => this.WrapInteger(type, $"(-CDbl({operand}))"),
        _ => this.WrapInteger(type, $"{this.Use(VBScriptHelpers.CheckRange)}(-CDbl({operand}), {MinDouble(type)}, {MaxDouble(type)})")
      };
    }

    private string EmitBinary(IrBinary binary, StringBuilder pre, int indent) {
      if (binary.Op is IrBinaryOp.LogicalAnd or IrBinaryOp.LogicalOr)
        return this.EmitShortCircuit(binary, pre, indent);

      var left = this.EmitExpr(binary.Left, pre, indent);
      var rightPre = new StringBuilder();
      var right = this.EmitExpr(binary.Right, rightPre, indent);
      if (rightPre.Length > 0 || this.MayBeHeld(binary.Left) && this.Disturbs(binary.Right, binary.Left)) {
        var lhs = this.NewTemp("ply_l");
        pre.Append(this.Store(binary.Left.Type, lhs, left, Indent(indent)));
        this.LeaveOnRaise(pre, Indent(indent));
        pre.Append(rightPre);
        left = lhs;
      }

      if (TryComparisonOp(binary.Op, out var cmp))
        return $"(({left}) {cmp} ({right}))";

      var type = binary.Type.Integral;
      if (type.IsFloat)
        return binary.Op switch {
          IrBinaryOp.Add => $"(CDbl({left}) + CDbl({right}))",
          IrBinaryOp.Subtract => $"(CDbl({left}) - CDbl({right}))",
          IrBinaryOp.Multiply => $"(CDbl({left}) * CDbl({right}))",
          IrBinaryOp.Divide => $"(CDbl({left}) / CDbl({right}))",
          _ => $"{this.Use(VBScriptHelpers.FloatRem)}({left}, {right})"
        };

      if (type.IsWord) {
        var signed = type.IsSigned;
        return binary.Op switch {
          IrBinaryOp.Add => this.WrapInteger(type, $"CDbl({left}) + CDbl({right})"),
          IrBinaryOp.Subtract => this.WrapInteger(type, $"CDbl({left}) - CDbl({right})"),
          IrBinaryOp.Multiply => signed
            ? $"{this.Use(VBScriptHelpers.Mul32)}({left}, {right})"
            : $"{this.Use(VBScriptHelpers.U32)}({this.Use(VBScriptHelpers.Mul32)}({left}, {right}))",
          IrBinaryOp.Divide => $"{this.Use(signed ? VBScriptHelpers.Div32 : VBScriptHelpers.UDiv32)}({left}, {right})",
          IrBinaryOp.Remainder => $"{this.Use(signed ? VBScriptHelpers.Rem32 : VBScriptHelpers.URem32)}({left}, {right})",
          IrBinaryOp.And => signed ? $"{this.Use(VBScriptHelpers.And32)}({left}, {right})" : $"{this.Use(VBScriptHelpers.U32)}({this.Use(VBScriptHelpers.And32)}({left}, {right}))",
          IrBinaryOp.Or => signed ? $"{this.Use(VBScriptHelpers.Or32)}({left}, {right})" : $"{this.Use(VBScriptHelpers.U32)}({this.Use(VBScriptHelpers.Or32)}({left}, {right}))",
          IrBinaryOp.Xor => signed ? $"{this.Use(VBScriptHelpers.Xor32)}({left}, {right})" : $"{this.Use(VBScriptHelpers.U32)}({this.Use(VBScriptHelpers.Xor32)}({left}, {right}))",
          IrBinaryOp.ShiftLeft => signed ? $"{this.Use(VBScriptHelpers.Shl32)}({left}, {right})" : $"{this.Use(VBScriptHelpers.U32)}({this.Use(VBScriptHelpers.Shl32)}({left}, {right}))",
          IrBinaryOp.ShiftRight when signed => $"{this.Use(VBScriptHelpers.Shr32)}({left}, {right})",
          IrBinaryOp.ShiftRight => $"{this.Use(VBScriptHelpers.UShr32)}({left}, {right})",
          IrBinaryOp.ShiftRightLogical => signed ? $"{this.Use(VBScriptHelpers.I32)}({this.Use(VBScriptHelpers.UShr32)}({left}, {right}))" : $"{this.Use(VBScriptHelpers.UShr32)}({left}, {right})",
          _ => this.EmitCheckedBinary(binary.Op, type, left, right)
        };
      }

      // 64-bit integers via Double helpers.
      var signed64 = type.IsSigned;
      return binary.Op switch {
        IrBinaryOp.Add => this.WrapInteger(type, $"CDbl({left}) + CDbl({right})"),
        IrBinaryOp.Subtract => this.WrapInteger(type, $"CDbl({left}) - CDbl({right})"),
        IrBinaryOp.Multiply => this.WrapInteger(type, $"CDbl({left}) * CDbl({right})"),
        IrBinaryOp.Divide => $"{this.Use(VBScriptHelpers.Div64)}({left}, {right})",
        IrBinaryOp.Remainder => $"{this.Use(VBScriptHelpers.Rem64)}({left}, {right})",
        IrBinaryOp.And => signed64 ? $"{this.Use(VBScriptHelpers.And64)}({left}, {right})" : $"{this.Use(VBScriptHelpers.U64)}({this.Use(VBScriptHelpers.And64)}({left}, {right}))",
        IrBinaryOp.Or => signed64 ? $"{this.Use(VBScriptHelpers.Or64)}({left}, {right})" : $"{this.Use(VBScriptHelpers.U64)}({this.Use(VBScriptHelpers.Or64)}({left}, {right}))",
        IrBinaryOp.Xor => signed64 ? $"{this.Use(VBScriptHelpers.Xor64)}({left}, {right})" : $"{this.Use(VBScriptHelpers.U64)}({this.Use(VBScriptHelpers.Xor64)}({left}, {right}))",
        IrBinaryOp.ShiftLeft => signed64 ? $"{this.Use(VBScriptHelpers.I64)}({this.Use(VBScriptHelpers.Shl64)}({left}, {right}))" : $"{this.Use(VBScriptHelpers.Shl64)}({left}, {right})",
        IrBinaryOp.ShiftRight when signed64 => $"{this.Use(VBScriptHelpers.Shr64)}({left}, {right})",
        IrBinaryOp.ShiftRight => $"{this.Use(VBScriptHelpers.UShr64)}({left}, {right})",
        IrBinaryOp.ShiftRightLogical => signed64 ? $"{this.Use(VBScriptHelpers.I64)}({this.Use(VBScriptHelpers.UShr64)}({left}, {right}))" : $"{this.Use(VBScriptHelpers.UShr64)}({left}, {right})",
        _ => this.EmitCheckedBinary(binary.Op, type, left, right)
      };
    }

    private string EmitCheckedBinary(IrBinaryOp op, IrType type, string left, string right) {
      var tok = op == IrBinaryOp.AddChecked ? "+" : op == IrBinaryOp.SubtractChecked ? "-" : "*";
      var checkedExpr = $"{this.Use(VBScriptHelpers.CheckRange)}(CDbl({left}) {tok} CDbl({right}), {MinDouble(type)}, {MaxDouble(type)})";
      return this.WrapInteger(type, checkedExpr);
    }

    private string EmitShortCircuit(IrBinary binary, StringBuilder pre, int indent) {
      var pad = Indent(indent);
      var tmp = this.NewTemp("ply_b");
      var left = this.EmitExpr(binary.Left, pre, indent);
      pre.Append(pad).Append(tmp).Append(" = CBool(").Append(left).Append(")\n");
      pre.Append(pad).Append(binary.Op == IrBinaryOp.LogicalAnd ? "If " : "If Not ").Append(tmp).Append(" Then\n");
      var right = this.EmitExpr(binary.Right, pre, indent + 1);
      pre.Append(Indent(indent + 1)).Append(tmp).Append(" = CBool(").Append(right).Append(")\n");
      pre.Append(pad).Append("End If\n");
      return tmp;
    }

    private string EmitConditional(IrConditional cond, StringBuilder pre, int indent) {
      var pad = Indent(indent);
      var condExpr = this.EmitExpr(cond.Condition, pre, indent);
      var tmp = this.NewTemp("ply_c");
      pre.Append(pad).Append("If ").Append(condExpr).Append(" Then\n");
      var tVal = this.EmitExpr(cond.WhenTrue, pre, indent + 1);
      pre.Append(this.Store(cond.Type, tmp, tVal, Indent(indent + 1)));
      pre.Append(pad).Append("Else\n");
      var fVal = this.EmitExpr(cond.WhenFalse, pre, indent + 1);
      pre.Append(this.Store(cond.Type, tmp, fVal, Indent(indent + 1)));
      pre.Append(pad).Append("End If\n");
      return tmp;
    }

    private string EmitConvert(IrConvert convert, StringBuilder pre, int indent) {
      var operand = this.EmitExpr(convert.Operand, pre, indent);
      var target = convert.Type.Integral;
      var source = convert.Operand.Type.Integral;
      if (target == source)
        return operand;

      if (target.IsFloat)
        return $"CDbl({operand})";

      if (source.IsFloat) {
        var doTrap = convert.Contract == IrConversion.Trap ? "True" : "False";
        var conv = $"{this.Use(VBScriptHelpers.FloatToInt)}({operand}, {MinDouble(target)}, {MaxDouble(target)}, {doTrap})";
        return this.WrapInteger(target, conv);
      }

      if (convert.Contract == IrConversion.Trap)
        return this.WrapInteger(target, $"{this.Use(VBScriptHelpers.CheckRange)}({operand}, {MinDouble(target)}, {MaxDouble(target)})");

      return this.WrapInteger(target, operand);
    }

    private string WrapInteger(IrType type, string expr) => type.Kind switch {
      IrTypeKind.I8 => $"{this.Use(VBScriptHelpers.I8)}({expr})",
      IrTypeKind.U8 => $"{this.Use(VBScriptHelpers.U8)}({expr})",
      IrTypeKind.I16 => $"{this.Use(VBScriptHelpers.I16)}({expr})",
      IrTypeKind.U16 => $"{this.Use(VBScriptHelpers.U16)}({expr})",
      IrTypeKind.I32 => $"{this.Use(VBScriptHelpers.I32)}({expr})",
      IrTypeKind.U32 => $"{this.Use(VBScriptHelpers.U32)}({expr})",
      IrTypeKind.I64 => $"{this.Use(VBScriptHelpers.I64)}({expr})",
      _ => $"{this.Use(VBScriptHelpers.U64)}({expr})"
    };

    private string EmitCall(IrCall call, StringBuilder pre, int indent) {
      var args = this.EmitCallArguments(call.Arguments, this.ParameterSlots(this._functionMap.GetValueOrDefault(call.Function), call.Arguments.Count, 0), pre, indent);
      return $"{this.ResolveFunctionName(call.Function)}({args})";
    }

    /// <summary>The arguments of a call, a shared array as its holder where the parameter shares it.</summary>
    private string EmitCallArguments(IReadOnlyList<IrExpr> arguments, IReadOnlyList<object?> parameters, StringBuilder pre, int indent)
      => string.Join(", ", arguments.Select((a, index) => this.IsShared(parameters[index])
        ? this.EmitHolder(a, pre, indent)
        : this.CopyIfStruct(a.Type, this.EmitExpr(a, pre, indent), pre, indent)));

    private string ResolveFunctionName(string irName) => this._functionNames[irName];

    private string EmitStep(IrStep step, StringBuilder pre, int indent) {
      var pad = Indent(indent);
      var type = step.Type.Integral;
      var delta = step.Increment ? "+ 1" : "- 1";
      var oldTmp = this.NewTemp("ply_old");
      var newTmp = this.NewTemp("ply_new");

      string ComputeNew(string cur) {
        var raw = $"CDbl({cur}) {delta}";
        if (type.IsFloat)
          return raw;
        if (step.Trap)
          raw = $"{this.Use(VBScriptHelpers.CheckRange)}({raw}, {MinDouble(type)}, {MaxDouble(type)})";
        return this.WrapInteger(type, raw);
      }

      string place;
      if (step.Target is IrLocalRef localRef) {
        if (this._addrBoxedLocals.Contains(localRef.Local)) {
          var box = this.LocalName(localRef.Local);
          pre.Append(pad).Append(oldTmp).Append(" = ").Append(box).Append(".GetElem(0)\n");
          pre.Append(pad).Append(newTmp).Append(" = ").Append(ComputeNew(oldTmp)).Append('\n');
          pre.Append(pad).Append("Call ").Append(box).Append(".SetElem(0, ").Append(newTmp).Append(")\n");
          return step.Postfix ? oldTmp : newTmp;
        }
        place = this.EmitLocalRead(localRef.Local);
      } else if (step.Target is IrGlobalRef globalRef) {
        place = this._globalNames[globalRef.Global];
      } else {
        var load = (IrArrayLoad)step.Target;
        load = load with { Array = this.StoredInto(load.Array, pre, indent) };
        if (load.Array.Type.IsView) {
          var sp = this.EmitExpr(load.Array, pre, indent);
          var idx = this.EmitExpr(load.Index, pre, indent);
          pre.Append(pad).Append(oldTmp).Append(" = ").Append(sp).Append(".GetAt(").Append(idx).Append(")\n");
          pre.Append(pad).Append(newTmp).Append(" = ").Append(ComputeNew(oldTmp)).Append('\n');
          pre.Append(pad).Append("Call ").Append(sp).Append(".SetAt(").Append(idx).Append(", ").Append(newTmp).Append(")\n");
          return step.Postfix ? oldTmp : newTmp;
        }
        if (this.MayBeShared(load.Array)) {
          var holder = this.EmitChangedHolder(load.Array, pre, indent);
          var at = this.EmitExpr(load.Index, pre, indent);
          pre.Append(pad).Append(oldTmp).Append(" = ").Append(holder).Append(".At(").Append(at).Append(")\n");
          pre.Append(pad).Append(newTmp).Append(" = ").Append(ComputeNew(oldTmp)).Append('\n');
          pre.Append(pad).Append("Call ").Append(holder).Append(".Put(").Append(at).Append(", ").Append(newTmp).Append(")\n");
          return step.Postfix ? oldTmp : newTmp;
        }
        if (load.Array is IrLocalRef boxArr && this._arrayBoxedLocals.Contains(boxArr.Local)) {
          var buf = this.LocalName(boxArr.Local);
          var idx = this.EmitExpr(load.Index, pre, indent);
          pre.Append(pad).Append(oldTmp).Append(" = ").Append(buf).Append(".GetAtChecked(").Append(idx).Append(")\n");
          pre.Append(pad).Append(newTmp).Append(" = ").Append(ComputeNew(oldTmp)).Append('\n');
          pre.Append(pad).Append("Call ").Append(buf).Append(".SetAtChecked(").Append(idx).Append(", ").Append(newTmp).Append(")\n");
          return step.Postfix ? oldTmp : newTmp;
        }
        var arr = this.EmitExpr(load.Array, pre, indent);
        var arrIdx = this.EmitExpr(load.Index, pre, indent);
        pre.Append(pad).Append("Call ").Append(this.Use(VBScriptHelpers.CheckIdx)).Append('(').Append(arr).Append(", ").Append(arrIdx).Append(")\n");
        place = $"{arr}({arrIdx})";
      }

      pre.Append(pad).Append(oldTmp).Append(" = ").Append(place).Append('\n');
      pre.Append(pad).Append(newTmp).Append(" = ").Append(ComputeNew(oldTmp)).Append('\n');
      pre.Append(pad).Append(place).Append(" = ").Append(newTmp).Append('\n');
      return step.Postfix ? oldTmp : newTmp;
    }

    private string EmitBind(IrBind bind, StringBuilder pre, int indent) {
      this.RefuseSharedCopy(bind.Value, bind.Local.Name, bind.Local);
      if (this.IsShared(bind.Local)) {
        this.EmitLocalWrite(bind.Local, this.EmitHolder(bind.Value, pre, indent), pre, indent);
        return this.EmitLocalRead(bind.Local);
      }
      var val = this.CopyIfStruct(bind.Local.Type, this.EmitExpr(bind.Value, pre, indent), pre, indent);
      this.EmitLocalWrite(bind.Local, val, pre, indent);
      return this.EmitLocalRead(bind.Local);
    }

    private string EmitArrayLoad(IrArrayLoad load, StringBuilder pre, int indent) {
      if (load.Array.Type.IsView) {
        var sp = this.EmitExpr(load.Array, pre, indent);
        var idx = this.EmitExpr(load.Index, pre, indent);
        return $"{sp}.GetAt({idx})";
      }
      if (load.Array is IrLocalRef boxArr && this._arrayBoxedLocals.Contains(boxArr.Local)) {
        var idx = this.EmitExpr(load.Index, pre, indent);
        return $"{this.LocalName(boxArr.Local)}.GetAtChecked({idx})";
      }
      if (this.IsSharedArray(load.Array)) {
        var holder = this.EmitChangedHolder(load.Array, pre, indent);
        var at = this.EmitExpr(load.Index, pre, indent);
        return this.CopyIfStruct(load.Type, $"{holder}.At({at})", pre, indent);
      }
      var arr = this.EmitExpr(load.Array, pre, indent);
      var arrIdx = this.EmitExpr(load.Index, pre, indent);
      if (load.Array is IrLocalRef boxed && this._boxedLocals.Contains(boxed.Local)) {
        var tmpArr = this.NewTemp("ply_al");
        pre.Append(Indent(indent)).Append(tmpArr).Append(" = ").Append(arr).Append('\n');
        arr = tmpArr;
      }
      pre.Append(Indent(indent)).Append("Call ").Append(this.Use(VBScriptHelpers.CheckIdx)).Append('(').Append(arr).Append(", ").Append(arrIdx).Append(")\n");
      return this.CopyIfStruct(load.Type, $"{arr}({arrIdx})", pre, indent);
    }

    private string EmitArrayLength(IrArrayLength len, StringBuilder pre, int indent) {
      if (len.Array is IrLocalRef boxArr && this._arrayBoxedLocals.Contains(boxArr.Local))
        return $"{this.LocalName(boxArr.Local)}.Length";
      if (this.IsSharedArray(len.Array))
        return $"{this.EmitChangedHolder(len.Array, pre, indent)}.Length";
      return $"(UBound({this.EmitExpr(len.Array, pre, indent)}) + 1)";
    }

    private string EmitNewArray(IrNewArray newArr, StringBuilder pre, int indent) {
      var len = this.EmitExpr(newArr.Length, pre, indent);
      var elem = newArr.Type.Element!;
      if (!NeedsSet(elem))
        return $"{this.Use(VBScriptHelpers.NewArr)}({len}, {this.DefaultValue(elem)})";

      var pad = Indent(indent);
      var lenTmp = this.NewTemp("ply_n");
      var arrTmp = this.NewTemp("ply_a");
      var idxTmp = this.NewTemp("ply_i");
      pre.Append(pad).Append(lenTmp).Append(" = ").Append(len).Append('\n');
      pre.Append(pad).Append("If ").Append(lenTmp).Append(" < 0 Then Err.Raise vbObjectError + 1002, \"OverflowException\", \"Arithmetic operation resulted in an overflow.\"\n");
      this.LeaveOnRaise(pre, pad);
      pre.Append(pad).Append("If ").Append(lenTmp).Append(" = 0 Then\n");
      pre.Append(Indent(indent + 1)).Append(arrTmp).Append(" = Array()\n");
      pre.Append(pad).Append("Else\n");
      pre.Append(Indent(indent + 1)).Append("ReDim ").Append(arrTmp).Append('(').Append(lenTmp).Append(" - 1)\n");
      pre.Append(Indent(indent + 1)).Append("For ").Append(idxTmp).Append(" = 0 To ").Append(lenTmp).Append(" - 1\n");
      pre.Append(Indent(indent + 2)).Append("Set ").Append(arrTmp).Append('(').Append(idxTmp).Append(") = ").Append(this.DefaultValue(elem)).Append('\n');
      pre.Append(Indent(indent + 1)).Append("Next\n");
      pre.Append(pad).Append("End If\n");
      return arrTmp;
    }

    private string EmitStructNew(IrStructNew sn, StringBuilder pre, int indent) {
      var pad = Indent(indent);
      var st = sn.Type.StructType!;
      var tmp = this.NewTemp("ply_s");
      var fields = this._fieldNames[st];
      pre.Append(pad).Append("Set ").Append(tmp).Append(" = New ").Append(this._typeNames[st]).Append('\n');
      for (var i = 0; i < st.Fields.Count; ++i) {
        var field = st.Fields[i];
        var val = this.CopyIfStruct(field.Type, this.EmitExpr(sn.Arguments[i], pre, indent), pre, indent);
        pre.Append(this.Store(field.Type, tmp + "." + fields[field], val, pad, true));
      }
      return tmp;
    }

    private string EmitPlace(IrExpr target, StringBuilder pre, int indent) {
      if (target is IrArrayLoad load) {
        load = this.Order([load.Array, load.Index], _ => true, -1, pre, indent) is { } ordered ? (IrArrayLoad)IrTree.With(load, ordered) : load;
        var arr = this.EmitExpr(load.Array, pre, indent);
        var idx = this.EmitExpr(load.Index, pre, indent);
        pre.Append(Indent(indent)).Append("Call ").Append(this.Use(VBScriptHelpers.CheckIdx)).Append('(').Append(arr).Append(", ").Append(idx).Append(")\n");
        return $"{arr}({idx})";
      }
      if (target is IrFieldLoad fl) {
        var owner = this.EmitPlace(fl.Target, pre, indent);
        return $"{owner}.{this.FieldName(fl.Target.Type, fl.Field)}";
      }
      var expr = this.EmitExpr(target, pre, indent);
      if (target.Type.IsObject) {
        var tmp = this.NewTemp("ply_o");
        pre.Append(Indent(indent)).Append("Set ").Append(tmp).Append(" = ").Append(this.Use(VBScriptHelpers.CheckNull)).Append('(').Append(expr).Append(")\n");
        return tmp;
      }
      return expr;
    }

    private string EmitFieldLoad(IrFieldLoad load, StringBuilder pre, int indent) {
      var target = this.EmitPlace(load.Target, pre, indent);
      var access = $"{target}.{this.FieldName(load.Target.Type, load.Field)}";
      return this.CopyIfStruct(load.Type, access, pre, indent);
    }

    private string EmitStructEquals(IrStructEquals eq, StringBuilder pre, int indent) {
      var left = this.EmitExpr(eq.Left, pre, indent);
      var right = this.EmitExpr(eq.Right, pre, indent);
      if (eq.Left.Type.IsObject) {
        var pad = Indent(indent);
        var l = this.NewTemp("ply_l");
        var r = this.NewTemp("ply_r");
        var res = this.NewTemp("ply_eq");
        pre.Append(pad).Append("Set ").Append(l).Append(" = ").Append(left).Append('\n');
        pre.Append(pad).Append("Set ").Append(r).Append(" = ").Append(right).Append('\n');
        pre.Append(pad).Append("If ").Append(l).Append(" Is Nothing And ").Append(r).Append(" Is Nothing Then\n");
        pre.Append(Indent(indent + 1)).Append(res).Append(" = True\n");
        pre.Append(pad).Append("ElseIf ").Append(l).Append(" Is Nothing Or ").Append(r).Append(" Is Nothing Then\n");
        pre.Append(Indent(indent + 1)).Append(res).Append(" = False\n");
        pre.Append(pad).Append("Else\n");
        pre.Append(Indent(indent + 1)).Append(res).Append(" = ").Append(l).Append(".ply_equals(").Append(r).Append(")\n");
        pre.Append(pad).Append("End If\n");
        return res;
      }
      return $"({left}).ply_equals({right})";
    }

    private string EmitObjectNew(IrNew objNew, StringBuilder pre, int indent) {
      var cls = objNew.Type.ClassType!;
      if (IrExceptionClass.IsLibrary(cls)) {
        this.Use(VBScriptHelpers.ErrSupport);
        var msg = objNew.Arguments.Count > 0
          ? this.EmitExpr(objNew.Arguments[0], pre, indent)
          : VBScriptNaming.StringLiteral(IrExceptionClass.DefaultMessage(cls));
        var inner = objNew.Arguments.Count > 1
          ? this.EmitExpr(objNew.Arguments[1], pre, indent)
          : "Nothing";
        return $"ply_make_err({VBScriptNaming.StringLiteral(cls.Name)}, {msg}, {inner})";
      }

      var factory = this._ctorFactories[objNew.Constructor];
      var args = this.EmitCallArguments(objNew.Arguments, this.ParameterSlots(this._functionMap.GetValueOrDefault(objNew.Constructor.Function), objNew.Arguments.Count, 1), pre, indent);
      return $"{factory}({args})";
    }

    private string EmitMethodCallCore(IrMethodCall call, StringBuilder pre, int indent, bool isStatement) {
      var parameters = this.ParameterSlots(this.Family(call).FirstOrDefault(), call.Arguments.Count, call.Target is null ? 0 : 1);
      var evalArgs = call.Arguments.Select((a, index) => this.IsShared(parameters[index])
        ? this.EmitHolder(a, pre, indent)
        : this.CopyIfStruct(a.Type, this.EmitExpr(a, pre, indent), pre, indent)).ToList();
      if (call.Target is null)
        return $"{this.ResolveFunctionName(call.Method.Function)}({string.Join(", ", evalArgs)})";

      var recv = this.EmitExpr(call.Target, pre, indent);
      var tmp = this.NewTemp("ply_r");
      pre.Append(Indent(indent)).Append("Set ").Append(tmp).Append(" = ").Append(this.Use(VBScriptHelpers.CheckNull)).Append('(').Append(recv).Append(")\n");

      if (call.Kind == IrMethodCallKind.Base) {
        var all = string.Join(", ", evalArgs.Prepend(tmp));
        return $"{this.ResolveFunctionName(call.Method.Function)}({all})";
      }

      var slot = this._methodSlotNames[call.Method.Root];
      _ = isStatement;
      return $"{tmp}.{slot}({string.Join(", ", evalArgs)})";
    }

    private string EmitReferenceEquals(IrReferenceEquals refEq, StringBuilder pre, int indent) {
      var left = this.EmitExpr(refEq.Left, pre, indent);
      var right = this.EmitExpr(refEq.Right, pre, indent);
      if (NeedsSet(refEq.Left.Type))
        return $"(({left}) Is ({right}))";

      var pad = Indent(indent);
      var l = this.NewTemp("ply_l");
      var r = this.NewTemp("ply_r");
      var res = this.NewTemp("ply_re");
      pre.Append(pad).Append(l).Append(" = ").Append(left).Append('\n');
      pre.Append(pad).Append(r).Append(" = ").Append(right).Append('\n');
      pre.Append(pad).Append("If IsNull(").Append(l).Append(") And IsNull(").Append(r).Append(") Then\n");
      pre.Append(Indent(indent + 1)).Append(res).Append(" = True\n");
      pre.Append(pad).Append("ElseIf IsNull(").Append(l).Append(") Or IsNull(").Append(r).Append(") Then\n");
      pre.Append(Indent(indent + 1)).Append(res).Append(" = False\n");
      pre.Append(pad).Append("Else\n");
      pre.Append(Indent(indent + 1)).Append(res).Append(" = (StrComp(").Append(l).Append(", ").Append(r).Append(", 0) = 0)\n");
      pre.Append(pad).Append("End If\n");
      return res;
    }

    private string EmitIsAbsent(IrExpr value, StringBuilder pre, int indent) {
      var expr = this.EmitExpr(value, pre, indent);
      return NeedsSet(value.Type) ? $"(({expr}) Is Nothing)" : $"IsNull({expr})";
    }

    private string EmitUnwrap(IrUnwrap unwrap, StringBuilder pre, int indent) {
      var val = this.EmitExpr(unwrap.Value, pre, indent);
      if (unwrap.IsTested)
        return val;
      return NeedsSet(unwrap.Type)
        ? $"{this.Use(VBScriptHelpers.UnwrapObj)}({val})"
        : $"{this.Use(VBScriptHelpers.Unwrap)}({val})";
    }

    private string EmitCoalesce(IrCoalesce coalesce, StringBuilder pre, int indent) {
      var pad = Indent(indent);
      var tmp = this.NewTemp("ply_q");
      var isObj = NeedsSet(coalesce.Value.Type);
      var pfx = isObj ? "Set " : "";
      var val = this.EmitExpr(coalesce.Value, pre, indent);
      pre.Append(pad).Append(pfx).Append(tmp).Append(" = ").Append(val).Append('\n');
      pre.Append(pad).Append("If ").Append(isObj ? $"{tmp} Is Nothing" : $"IsNull({tmp})").Append(" Then\n");
      var fb = this.EmitExpr(coalesce.Fallback, pre, indent + 1);
      pre.Append(Indent(indent + 1)).Append(pfx).Append(tmp).Append(" = ").Append(fb).Append('\n');
      pre.Append(pad).Append("End If\n");
      return tmp;
    }

    private string EmitThrowExpr(IrThrowExpression te, StringBuilder pre, int indent) {
      this.Use(VBScriptHelpers.ErrSupport);
      var ex = this.EmitExpr(te.Exception, pre, indent);
      pre.Append(Indent(indent)).Append("Call ply_throw(").Append(ex).Append(")\n");
      return this.DefaultValue(te.Type);
    }

    private string EmitTypeTest(IrTypeTest tt, StringBuilder pre, int indent) {
      var pad = Indent(indent);
      var tmp = this.NewTemp("ply_tt");
      var res = this.NewTemp("ply_is");
      var val = this.EmitExpr(tt.Value, pre, indent);
      var targetName = tt.Target.Declaration!.Name;
      pre.Append(pad).Append("Set ").Append(tmp).Append(" = ").Append(val).Append('\n');
      pre.Append(pad).Append("If ").Append(tmp).Append(" Is Nothing Then ").Append(res).Append(" = False Else ").Append(res).Append(" = ").Append(tmp).Append(".ply_is(").Append(VBScriptNaming.StringLiteral(targetName)).Append(")\n");
      return res;
    }

    private string EmitAsCast(IrAsCast asCast, StringBuilder pre, int indent) {
      var pad = Indent(indent);
      var tmp = this.NewTemp("ply_ac");
      var val = this.EmitExpr(asCast.Value, pre, indent);
      var targetName = asCast.Type.Declaration!.Name;
      pre.Append(pad).Append("Set ").Append(tmp).Append(" = ").Append(val).Append('\n');
      pre.Append(pad).Append("If Not (").Append(tmp).Append(" Is Nothing) Then If Not ").Append(tmp).Append(".ply_is(").Append(VBScriptNaming.StringLiteral(targetName)).Append(") Then Set ").Append(tmp).Append(" = Nothing\n");
      return tmp;
    }

    /// <summary>
    /// In the body of a try, which runs under <c>On Error Resume Next</c>, the test that leaves the body
    /// after a raise of a statement's prelude: the rest of the statement would run on, and a native error
    /// it raises, such as the type mismatch of a conversion, would take the place of the one raised.
    /// </summary>
    private void LeaveOnRaise(StringBuilder pre, string pad) {
      if (this._tryBodyDepth > 0)
        pre.Append(pad).Append("If Err.Number <> 0 Then Exit Do\n");
    }

    private string EmitCast(IrCast cast, StringBuilder pre, int indent) {
      var pad = Indent(indent);
      var tmp = this.NewTemp("ply_cc");
      var val = this.EmitExpr(cast.Value, pre, indent);
      var targetName = cast.Type.Declaration!.Name;
      pre.Append(pad).Append("Set ").Append(tmp).Append(" = ").Append(val).Append('\n');
      pre.Append(pad).Append("If Not (").Append(tmp).Append(" Is Nothing) Then If Not ").Append(tmp).Append(".ply_is(").Append(VBScriptNaming.StringLiteral(targetName)).Append(") Then Err.Raise vbObjectError + 1006, \"InvalidCastException\", \"Specified cast is not valid.\"\n");
      this.LeaveOnRaise(pre, pad);
      return tmp;
    }

    private string EmitGenericEquals(IrGenericEquals eq, StringBuilder pre, int indent) {
      if (eq.Left.Type.IsStruct)
        return this.EmitStructEquals(new IrStructEquals(eq.Left, eq.Right), pre, indent);
      var l = this.EmitExpr(eq.Left, pre, indent);
      var r = this.EmitExpr(eq.Right, pre, indent);
      if (eq.Left.Type.Representation == IrType.String)
        return $"(StrComp({l}, {r}, 0) = 0)";
      return $"(({l}) = ({r}))";
    }

    private string EmitGenericCompare(IrGenericCompare cmp, StringBuilder pre, int indent) {
      var pad = Indent(indent);
      var l = this.EmitExpr(cmp.Left, pre, indent);
      var r = this.EmitExpr(cmp.Right, pre, indent);
      if (cmp.Left.Type.Representation == IrType.String)
        return $"StrComp({l}, {r}, 0)";
      var lv = this.NewTemp("ply_cl");
      var rv = this.NewTemp("ply_cr");
      var res = this.NewTemp("ply_cm");
      pre.Append(pad).Append(lv).Append(" = ").Append(l).Append('\n');
      pre.Append(pad).Append(rv).Append(" = ").Append(r).Append('\n');
      pre.Append(pad).Append("If ").Append(lv).Append(" < ").Append(rv).Append(" Then\n");
      pre.Append(Indent(indent + 1)).Append(res).Append(" = -1\n");
      pre.Append(pad).Append("ElseIf ").Append(lv).Append(" > ").Append(rv).Append(" Then\n");
      pre.Append(Indent(indent + 1)).Append(res).Append(" = 1\n");
      pre.Append(pad).Append("Else\n");
      pre.Append(Indent(indent + 1)).Append(res).Append(" = 0\n");
      pre.Append(pad).Append("End If\n");
      return res;
    }

    /// <summary>
    /// A statement intrinsic. An array it changes that VBScript would pass by value - of a shared
    /// holder (#1785), of a field, of a captured or a viewed variable (#3381) - goes through a
    /// temporary that is written back, taken after every argument has been evaluated.
    /// </summary>
    private void EmitVoidIntrinsic(IrIntrinsic intrinsic, StringBuilder pre, int indent) {
      if (FilledOnTheSpot(intrinsic) is { } view) {
        this.EmitFill(view, intrinsic.Arguments[1], pre, indent);
        return;
      }

      var changed = intrinsic.Op switch {
        IrIntrinsicOp.ArrayCopy => 2,
        IrIntrinsicOp.ArrayFill or IrIntrinsicOp.ArrayClear or IrIntrinsicOp.StoreLittle or IrIntrinsicOp.StoreBig => 0,
        _ => -1
      };
      var place = (Text: "", IsVariable: true);
      var args = new string[intrinsic.Arguments.Count];
      for (var index = 0; index < args.Length; ++index) {
        var argument = intrinsic.Arguments[index];
        if (index == changed && argument.Type.IsArray)
          args[index] = (place = this.EmitChangedPlace(argument, pre, indent)).Text;
        else
          args[index] = this.EmitExpr(argument, pre, indent);
      }

      this.WithVariable(place, pre, indent, variable => {
        if (changed >= 0)
          args[changed] = variable ?? args[changed];
        this.EmitVoidIntrinsic(intrinsic, args, pre, indent);
      });
    }

    /// <summary>The place of an array an intrinsic changes, and whether it is a variable VBScript passes <c>ByRef</c>.</summary>
    private (string Text, bool IsVariable) EmitChangedPlace(IrExpr array, StringBuilder pre, int indent) {
      if (this.MayBeShared(array))
        return (this.EmitChangedHolder(array, pre, indent) + ".a", false);
      array = this.StoredInto(array, pre, indent);
      return array switch {
        IrFieldLoad => (this.EmitPlace(array, pre, indent), false),
        IrLocalRef { Local: var local } when this._boxedLocals.Contains(local) || this._arrayBoxedLocals.Contains(local) => (this.EmitLocalRead(local), false),
        _ => (this.EmitExpr(array, pre, indent), true)
      };
    }

    /// <summary>Writes a change of a place: through a temporary written back where the place is no variable, for which the change is given <see langword="null"/>.</summary>
    private void WithVariable((string Text, bool IsVariable) place, StringBuilder pre, int indent, Action<string?> change) {
      if (place.IsVariable) {
        change(null);
        return;
      }

      var copy = this.NewTemp("ply_a");
      this.LeaveOnRaise(pre, Indent(indent));
      pre.Append(Indent(indent)).Append(copy).Append(" = ").Append(place.Text).Append('\n');
      change(copy);
      this.LeaveOnRaise(pre, Indent(indent));
      pre.Append(Indent(indent)).Append(place.Text).Append(" = ").Append(copy).Append('\n');
    }

    /// <summary>The view of an array made only to be filled, <c>ViewFill(ViewOf(a, ...), v)</c>, or <see langword="null"/>: the array is filled in place (#3381).</summary>
    private static IrIntrinsic? FilledOnTheSpot(IrExpr node)
      => node is IrIntrinsic { Op: IrIntrinsicOp.ViewFill, Arguments: [IrIntrinsic { Op: IrIntrinsicOp.ViewOf, Arguments: [{ Type.IsArray: true }, ..] } view, _] } ? view : null;

    /// <summary>
    /// Fills an array, or the part a view names. The view checks its part before the value is
    /// evaluated, so a value that may do anything comes after the check.
    /// </summary>
    private void EmitFill(IrIntrinsic view, IrExpr value, StringBuilder pre, int indent) {
      var pad = Indent(indent);
      var place = this.EmitChangedPlace(view.Arguments[0], pre, indent);
      var start = view.Arguments.Count > 1 ? this.EmitExpr(view.Arguments[1], pre, indent) : "0";
      var count = view.Arguments.Count > 2 ? this.EmitExpr(view.Arguments[2], pre, indent) : "Null";
      if (view.Arguments.Count > 1 && value is not (IrConst or IrLocalRef)) {
        var from = this.NewTemp("ply_from");
        var length = this.NewTemp("ply_n");
        pre.Append(pad).Append(from).Append(" = ").Append(start).Append('\n');
        pre.Append(pad).Append(length).Append(" = ").Append(this.Use(VBScriptHelpers.PartLength)).Append('(').Append(place.Text).Append(", ").Append(from).Append(", ").Append(count).Append(")\n");
        this.LeaveOnRaise(pre, Indent(indent));
        (start, count) = (from, length);
      }

      var filling = this.EmitExpr(value, pre, indent);
      this.WithVariable(place, pre, indent, variable => pre.Append(pad).Append("Call ").Append(this.Use(VBScriptHelpers.ArrFillPart)).Append('(')
        .Append(variable ?? place.Text).Append(", ").Append(start).Append(", ").Append(count).Append(", ").Append(filling).Append(")\n"));
    }

    private void EmitVoidIntrinsic(IrIntrinsic intrinsic, string[] args, StringBuilder pre, int indent) {
      var pad = Indent(indent);
      switch (intrinsic.Op) {
        case IrIntrinsicOp.ArrayCopy:
          pre.Append(pad).Append("Call ").Append(this.Use(VBScriptHelpers.ArrCopy)).Append('(').AppendJoin(", ", args).Append(")\n");
          break;
        case IrIntrinsicOp.ArrayFill:
          pre.Append(pad).Append("Call ").Append(this.Use(VBScriptHelpers.ArrFill)).Append('(').Append(args[0]).Append(", ").Append(args[1]).Append(")\n");
          break;
        case IrIntrinsicOp.ArrayClear:
          pre.Append(pad).Append("Call ").Append(this.Use(VBScriptHelpers.ArrFill)).Append('(').Append(args[0]).Append(", ").Append(this.DefaultValue(intrinsic.Arguments[0].Type.Element!)).Append(")\n");
          break;
        case IrIntrinsicOp.StoreLittle or IrIntrinsicOp.StoreBig: {
          var valType = intrinsic.Arguments[2].Type;
          if (!valType.IsInteger || valType.IsLong) {
            this.ReportIntrinsic(intrinsic.Op.ToString());
            return;
          }
          var little = intrinsic.Op == IrIntrinsicOp.StoreLittle ? "True" : "False";
          if (IrViews.IsEndianOnView(intrinsic)) {
            this.Use(VBScriptHelpers.SpanSupport);
            pre.Append(pad).Append("Call ply_span_store_e(")
              .Append(args[0]).Append(", ").Append(args[1]).Append(", ").Append(args[2]).Append(", ")
              .Append(valType.Size.ToString(CultureInfo.InvariantCulture)).Append(", ").Append(little).Append(")\n");
            return;
          }
          pre.Append(pad).Append("Call ").Append(this.Use(VBScriptHelpers.StoreEndian)).Append('(')
            .Append(args[0]).Append(", ").Append(args[1]).Append(", ").Append(args[2]).Append(", ")
            .Append(valType.Size.ToString(CultureInfo.InvariantCulture)).Append(", ").Append(little).Append(")\n");
          break;
        }
        case IrIntrinsicOp.ViewCopy:
          pre.Append(pad).Append("Call ").Append(args[0]).Append(".CopyTo(").Append(args[1]).Append(")\n");
          break;
        case IrIntrinsicOp.ViewFill:
          pre.Append(pad).Append("Call ").Append(args[0]).Append(".FillAll(").Append(args[1]).Append(")\n");
          break;
        case IrIntrinsicOp.PointerStore: {
          this.Use(VBScriptHelpers.PtrSupport);
          var elem = intrinsic.Arguments[1].Type;
          pre.Append(pad).Append("Call ply_ptr_store(").Append(args[0]).Append(", ").Append(args[1]).Append(", ")
            .Append(ElemKindCode(elem)).Append(", ").Append(elem.Size.ToString(CultureInfo.InvariantCulture)).Append(")\n");
          break;
        }
      }
    }

    private string EmitIntrinsic(IrIntrinsic intrinsic, StringBuilder pre, int indent) {
      if (IrPointers.IsPointerNode(intrinsic))
        return this.EmitPointerIntrinsic(intrinsic, pre, indent);
      if (IrViews.IsViewOperation(intrinsic.Op))
        return this.EmitViewIntrinsic(intrinsic, pre, indent);

      var args = intrinsic.Arguments.Select(a => this.EmitIntegerSource(intrinsic.Op, a, pre, indent) ?? this.EmitExpr(a, pre, indent)).ToArray();
      switch (intrinsic.Op) {
        case IrIntrinsicOp.ArrayOf:
          return $"Array({string.Join(", ", args)})";

        case IrIntrinsicOp.Abs: {
          var t = intrinsic.Type.Integral;
          if (t.IsFloat)
            return $"Abs(CDbl({args[0]}))";
          if (!t.IsSigned)
            return args[0];
          return this.WrapInteger(t, $"{this.Use(VBScriptHelpers.AbsSigned)}({args[0]}, {MinDouble(t)})");
        }

        case IrIntrinsicOp.Min:
          return $"{this.Use(VBScriptHelpers.Min)}({args[0]}, {args[1]})";

        case IrIntrinsicOp.Max:
          return $"{this.Use(VBScriptHelpers.Max)}({args[0]}, {args[1]})";

        case IrIntrinsicOp.Sign:
          return $"CLng(Sgn({args[0]}))";

        case IrIntrinsicOp.Sqrt:
          return $"Sqr(CDbl({args[0]}))";

        case IrIntrinsicOp.Floor:
          return $"Int(CDbl({args[0]}))";

        case IrIntrinsicOp.Ceiling:
          return $"(-Int(-CDbl({args[0]})))";

        case IrIntrinsicOp.Truncate:
          return $"Fix(CDbl({args[0]}))";

        case IrIntrinsicOp.RoundEven:
          return $"Round(CDbl({args[0]}))";

        case IrIntrinsicOp.RoundAway:
          return $"{this.Use(VBScriptHelpers.RoundAway)}({args[0]})";

        case IrIntrinsicOp.RoundHalfUp:
          return $"{this.Use(VBScriptHelpers.RoundHalfUp)}({args[0]})";

        case IrIntrinsicOp.CopySign:
          return $"{this.Use(VBScriptHelpers.CopySign)}({args[0]}, {args[1]})";

        case IrIntrinsicOp.IsNegative:
          return $"{this.Use(VBScriptHelpers.IsNegative)}({args[0]})";

        case IrIntrinsicOp.ToInt32:
          return $"{this.Use(VBScriptHelpers.I32)}(Fix(CDbl({args[0]})))";

        case IrIntrinsicOp.ToUint32:
          return $"{this.Use(VBScriptHelpers.U32)}(Fix(CDbl({args[0]})))";

        case IrIntrinsicOp.RotateLeft when intrinsic.Type.Bits == 32:
          return $"{this.Use(VBScriptHelpers.Rotl32)}({args[0]}, {args[1]}, {(intrinsic.Type.IsSigned ? "True" : "False")})";

        case IrIntrinsicOp.RotateRight when intrinsic.Type.Bits == 32:
          return $"{this.Use(VBScriptHelpers.Rotr32)}({args[0]}, {args[1]}, {(intrinsic.Type.IsSigned ? "True" : "False")})";

        case IrIntrinsicOp.PopCount when intrinsic.Arguments[0].Type.Bits <= 32: {
          var bits = intrinsic.Arguments[0].Type.Bits;
          var masked = bits < 32 ? this.WrapInteger(bits == 8 ? IrType.U8 : IrType.U16, args[0]) : args[0];
          return $"{this.Use(VBScriptHelpers.PopCnt32)}({masked})";
        }

        case IrIntrinsicOp.LeadingZeroCount when intrinsic.Arguments[0].Type.Bits <= 32:
          return $"{this.Use(VBScriptHelpers.Clz32)}({args[0]}, {intrinsic.Arguments[0].Type.Bits.ToString(CultureInfo.InvariantCulture)})";

        case IrIntrinsicOp.TrailingZeroCount when intrinsic.Arguments[0].Type.Bits <= 32:
          return $"{this.Use(VBScriptHelpers.Ctz32)}({args[0]}, {intrinsic.Arguments[0].Type.Bits.ToString(CultureInfo.InvariantCulture)})";

        case IrIntrinsicOp.ParallelBitExtract:
          return this.EmitBitPermutation(intrinsic, args, isDeposit: false);

        case IrIntrinsicOp.ParallelBitDeposit:
          return this.EmitBitPermutation(intrinsic, args, isDeposit: true);

        case IrIntrinsicOp.LoadLittle or IrIntrinsicOp.LoadBig: {
          var t = intrinsic.Type;
          if (!t.IsInteger || t.IsLong)
            return this.ReportIntrinsic(intrinsic.Op.ToString());
          var little = intrinsic.Op == IrIntrinsicOp.LoadLittle ? "True" : "False";
          var signed = t.IsSigned ? "True" : "False";
          if (IrViews.IsEndianOnView(intrinsic)) {
            this.Use(VBScriptHelpers.SpanSupport);
            return $"ply_span_load_e({args[0]}, {args[1]}, {t.Size.ToString(CultureInfo.InvariantCulture)}, {little}, {signed})";
          }
          return $"{this.Use(VBScriptHelpers.LoadEndian)}({args[0]}, {args[1]}, {t.Size.ToString(CultureInfo.InvariantCulture)}, {little}, {signed})";
        }

        case >= IrIntrinsicOp.StrLength and <= IrIntrinsicOp.StrPadEnd:
          return this.EmitStringIntrinsic(intrinsic, args);

        case >= IrIntrinsicOp.EnumToString and <= IrIntrinsicOp.EnumValues:
          return this.EmitEnumIntrinsic(intrinsic, args, pre, indent);

        // CStr follows the session locale for a float and a bool; an integer it writes without separators.
        case IrIntrinsicOp.FormatDotNet or IrIntrinsicOp.FormatEcma:
          return intrinsic.Arguments[0].Type.IsFloat ? $"{this.Use(VBScriptHelpers.FmtNum)}({args[0]})" : $"CStr({args[0]})";

        case IrIntrinsicOp.FormatBoolDotNet:
          return $"{this.Use(VBScriptHelpers.FmtBool)}({args[0]})";

        case IrIntrinsicOp.FormatBoolEcma:
          return $"LCase({this.Use(VBScriptHelpers.FmtBool)}({args[0]}))";

        case IrIntrinsicOp.ParseIntEcma:
          return this.EmitParseInt(args, "False");

        case IrIntrinsicOp.RegexTest:
          return this.EmitRegexTest(intrinsic, args[0]);

        // Visual Basic's own conversions, which VBScript's CStr, CDbl and Round are.
        case IrIntrinsicOp.FormatVisualBasic:
          return $"{this.Use(VBScriptHelpers.FmtVb)}({(intrinsic.Arguments[0].Type.Representation == IrType.F32 ? "CSng" : "CDbl")}({args[0]}), {args[1]})";

        case IrIntrinsicOp.FormatRadix when intrinsic.Arguments.Skip(1).All(argument => argument is IrConst):
          return $"{this.Use(VBScriptHelpers.FmtRadix)}({args[0]}, {args[1]}, {args[2]}, {args[3]}, {(((IrConst)intrinsic.Arguments[4]).Value == (long)RadixMode.TwoComplement ? "True" : "False")}, {intrinsic.Arguments[0].Type.Bits})";

        case IrIntrinsicOp.ParseDotNet when intrinsic.Type.IsFloat:
          return intrinsic.Type.Representation == IrType.F32 ? $"CSng({this.Use(VBScriptHelpers.ParseNum)}({args[0]}))" : $"{this.Use(VBScriptHelpers.ParseNum)}({args[0]})";

        case IrIntrinsicOp.RoundDigits when intrinsic.Arguments[2] is IrConst { Value: (long)System.MidpointRounding.ToEven }:
          return intrinsic.Type.Representation == IrType.F32 ? $"CSng(Round(CDbl({args[0]}), {args[1]}))" : $"Round(CDbl({args[0]}), {args[1]})";

        // VBScript's ^ is the C runtime's pow, within the ulp of the IR's contract.
        case IrIntrinsicOp.Pow:
          return $"(CDbl({args[0]}) ^ CDbl({args[1]}))";

        default:
          return this.ReportIntrinsic(intrinsic.Op.ToString());
      }
    }

    private string EmitStringIntrinsic(IrIntrinsic intrinsic, string[] args) {
      string Needle(int index) => intrinsic.Arguments[index].Type.Representation == IrType.String ? args[index] : $"ChrW({args[index]})";
      string Trim(int mode) => $"{this.Use(VBScriptHelpers.StrTrim)}({args[0]}, {mode}, {(StringOperations.SetOf(intrinsic) == WhitespaceSet.Ecma ? "True" : "False")})";
      return intrinsic.Op switch {
        IrIntrinsicOp.StrLength => $"Len({args[0]})",
        IrIntrinsicOp.StrCodeUnitAt => $"{this.Use(VBScriptHelpers.StrUnit)}({args[0]}, {args[1]})",
        IrIntrinsicOp.StrConcat => "(" + string.Join(" & ", args) + ")",
        IrIntrinsicOp.StrFromCodeUnit => $"ChrW({args[0]})",
        IrIntrinsicOp.StrFromCodeUnits => args.Length == 1
          ? $"{this.Use(VBScriptHelpers.StrFromUnits)}({args[0]}, 0, UBound({args[0]}) + 1)"
          : $"{this.Use(VBScriptHelpers.StrFromUnits)}({args[0]}, {args[1]}, {args[2]})",
        IrIntrinsicOp.StrToCodeUnits => $"{this.Use(VBScriptHelpers.StrToUnits)}({args[0]})",
        IrIntrinsicOp.StrRepeat => $"{this.Use(VBScriptHelpers.StrRepeat)}({Needle(0)}, {args[1]})",
        IrIntrinsicOp.StrSubstring => args.Length == 2
          ? $"{this.Use(VBScriptHelpers.StrSub)}({args[0]}, {args[1]}, Len({args[0]}) - ({args[1]}))"
          : $"{this.Use(VBScriptHelpers.StrSub)}({args[0]}, {args[1]}, {args[2]})",
        IrIntrinsicOp.StrEquals => $"(StrComp({args[0]}, {args[1]}, 0) = 0)",
        IrIntrinsicOp.StrCompareOrdinal => $"StrComp({args[0]}, {args[1]}, 0)",
        IrIntrinsicOp.StrIndexOf => $"{this.Use(VBScriptHelpers.StrIndexOf)}({args[0]}, {Needle(1)}, {(args.Length == 2 ? "0" : args[2])})",
        IrIntrinsicOp.StrLastIndexOf => $"{this.Use(VBScriptHelpers.StrLastIndexOf)}({args[0]}, {Needle(1)}, {(args.Length == 2 ? $"Len({args[0]})" : args[2])})",
        IrIntrinsicOp.StrStartsWith => $"{this.Use(VBScriptHelpers.StrStarts)}({args[0]}, {Needle(1)})",
        IrIntrinsicOp.StrEndsWith => $"{this.Use(VBScriptHelpers.StrEnds)}({args[0]}, {Needle(1)})",
        IrIntrinsicOp.StrContains => $"{this.Use(VBScriptHelpers.StrContains)}({args[0]}, {Needle(1)})",
        IrIntrinsicOp.StrReplaceAll => $"{this.Use(VBScriptHelpers.StrReplace)}({args[0]}, {Needle(1)}, {Needle(2)})",
        IrIntrinsicOp.StrReplaceFirst => $"{this.Use(VBScriptHelpers.StrReplaceFirst)}({args[0]}, {args[1]}, {args[2]})",
        IrIntrinsicOp.StrSplit => $"{this.Use(VBScriptHelpers.StrSplit)}({args[0]}, {Needle(1)}, {args[2]})",
        IrIntrinsicOp.StrJoin => $"Join({args[1]}, {args[0]})",
        IrIntrinsicOp.StrTrim => Trim(0),
        IrIntrinsicOp.StrTrimStart => Trim(1),
        IrIntrinsicOp.StrTrimEnd => Trim(2),
        IrIntrinsicOp.StrPadStart => $"{this.Use(VBScriptHelpers.StrPad)}({args[0]}, {args[1]}, {args[2]}, True)",
        _ => $"{this.Use(VBScriptHelpers.StrPad)}({args[0]}, {args[1]}, {args[2]}, False)"
      };
    }

    private string EmitEnumIntrinsic(IrIntrinsic intrinsic, string[] args, StringBuilder pre, int indent) {
      var enumType = (intrinsic.Arguments[0].Type.EnumType ?? intrinsic.Type.EnumType)!;
      var pad = Indent(indent);
      switch (intrinsic.Op) {
        case IrIntrinsicOp.EnumHasFlag:
          return $"({this.Use(VBScriptHelpers.And32)}({args[0]}, {args[1]}) = {this.Use(VBScriptHelpers.I32)}({args[1]}))";
        case IrIntrinsicOp.EnumNames:
          return $"Array({string.Join(", ", enumType.Ordered.Select(m => VBScriptNaming.StringLiteral(m.Name)))})";
        case IrIntrinsicOp.EnumValues:
          return $"Array({string.Join(", ", enumType.Ordered.Select(m => FormatIntLiteral(enumType.Underlying, m.Value)))})";
        case IrIntrinsicOp.EnumIsDefined: {
          var v = this.NewTemp("ply_ev");
          var res = this.NewTemp("ply_ed");
          pre.Append(pad).Append(v).Append(" = ").Append(args[0]).Append('\n');
          var checks = enumType.Members.Select(m => $"{v} = {FormatIntLiteral(enumType.Underlying, m.Value)}");
          pre.Append(pad).Append(res).Append(" = (").AppendJoin(" Or ", checks).Append(")\n");
          return res;
        }
        case IrIntrinsicOp.EnumToString: {
          var v = this.NewTemp("ply_ev");
          var res = this.NewTemp("ply_es");
          pre.Append(pad).Append(v).Append(" = ").Append(args[0]).Append('\n');
          pre.Append(pad).Append("Select Case ").Append(v).Append('\n');
          foreach (var m in enumType.Members)
            pre.Append(Indent(indent + 1)).Append("Case ").Append(FormatIntLiteral(enumType.Underlying, m.Value))
              .Append(" : ").Append(res).Append(" = ").Append(VBScriptNaming.StringLiteral(m.Name)).Append('\n');
          pre.Append(Indent(indent + 1)).Append("Case Else : ").Append(res).Append(" = CStr(").Append(v).Append(")\n");
          pre.Append(pad).Append("End Select\n");
          return res;
        }
        default: {
          var s = this.NewTemp("ply_ep");
          var res = this.NewTemp("ply_er");
          pre.Append(pad).Append(s).Append(" = ").Append(args[0]).Append('\n');
          pre.Append(pad).Append("Select Case ").Append(s).Append('\n');
          foreach (var m in enumType.Members)
            pre.Append(Indent(indent + 1)).Append("Case ").Append(VBScriptNaming.StringLiteral(m.Name))
              .Append(" : ").Append(res).Append(" = ").Append(FormatIntLiteral(enumType.Underlying, m.Value)).Append('\n');
          pre.Append(Indent(indent + 1)).Append("Case Else : Err.Raise vbObjectError + 1007, \"FormatException\", \"Unknown enum value.\"\n");
          pre.Append(pad).Append("End Select\n");
          return res;
        }
      }
    }

    private static bool TryComparisonOp(IrBinaryOp op, out string token) {
      token = op switch {
        IrBinaryOp.Equal => "=",
        IrBinaryOp.NotEqual => "<>",
        IrBinaryOp.Less => "<",
        IrBinaryOp.LessOrEqual => "<=",
        IrBinaryOp.Greater => ">",
        IrBinaryOp.GreaterOrEqual => ">=",
        _ => ""
      };
      return token.Length > 0;
    }

    private static string MinDouble(IrType type)
      => $"{IrOperators.Minimum(type).ToString(CultureInfo.InvariantCulture)}.0";

    private static string MaxDouble(IrType type)
      => $"{IrOperators.Maximum(type).ToString(CultureInfo.InvariantCulture)}.0";

  }

}
