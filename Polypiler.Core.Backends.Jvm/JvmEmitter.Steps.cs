using System;
using Polypiler.Core.Backends.Jvm.Bytecode;
using Polypiler.Core.IR;

namespace Polypiler.Core.Backends.Jvm;

public static partial class JvmEmitter {

  private sealed partial class ModuleEmitter {

    private sealed partial class MethodContext {

      /// <summary>Whether a variable is a slot of the method, not a field a closure shares or an array a reference leads to.</summary>
      private bool IsSlot(IrLocal local)
        => !this._closureCaptures.ContainsKey(local) && !this._capturedCells.ContainsKey(local) && !this._addressedLocals.ContainsKey(local);

      /// <summary>
      /// What an assignment adds to its own variable (#3308): the constant of <c>x = x + c</c>, <c>x = c + x</c> and
      /// <c>x = x - c</c> where <c>iinc</c> does that; <see langword="null"/> for any other assignment.
      /// </summary>
      private short? StepOf(IrAssign assign) {
        bool IsSelf(IrExpr operand) => operand is IrLocalRef variable && ReferenceEquals(variable.Local, assign.Local);

        int? amount = assign.Value switch {
          IrBinary { Op: IrBinaryOp.Add, Right: IrConst constant } sum when IsSelf(sum.Left) => unchecked((int)constant.Value),
          IrBinary { Op: IrBinaryOp.Add, Left: IrConst constant } sum when IsSelf(sum.Right) => unchecked((int)constant.Value),
          IrBinary { Op: IrBinaryOp.Subtract, Right: IrConst constant } difference when IsSelf(difference.Left) => unchecked(-(int)constant.Value),
          _ => null
        };
        return amount is >= short.MinValue and <= short.MaxValue && assign.Local.Type.Integral.IsWord && this.IsSlot(assign.Local) ? (short)amount : null;
      }

      /// <summary>
      /// A step of a variable, a global or an element. A variable in a slot steps there (#3308), an <c>int</c> with
      /// <c>iinc</c>. A global and an element, of a view too, step on the operand stack (#3530); a variable a closure shares or a
      /// reference leads to needs its place twice and keeps the values in slots between.
      /// </summary>
      /// <param name="step">The step.</param>
      /// <param name="isRead">Whether its value is left on the stack.</param>
      private void EmitStep(IrStep step, bool isRead) {
        var type = step.Type.Integral;
        var vtype = this.VTypeOf(type);
        if (step.Target is IrLocalRef { Local: var local } && this.IsSlot(local)) {
          var slot = this._slots[local];
          if (isRead && step.Postfix)
            this.Code.EmitLoad(slot, vtype);
          if (type.IsWord && !step.Trap)
            this.Code.EmitIncrement(slot, (short)(step.Increment ? 1 : -1));
          else {
            this.Code.EmitLoad(slot, vtype);
            this.EmitStepped(type, step.Increment, step.Trap);
            this.Code.EmitStore(slot, vtype);
          }

          if (isRead && !step.Postfix)
            this.Code.EmitLoad(slot, vtype);
          return;
        }

        switch (step.Target) {
          case IrLocalRef { Local: var shared }: {
            var oldSlot = this.Code.AllocateLocal(vtype);
            var newSlot = this.Code.AllocateLocal(vtype);
            this.EmitLoadLocal(shared, copyStruct: false);
            this.Code.EmitStore(oldSlot, vtype);
            this.Code.EmitLoad(oldSlot, vtype);
            this.EmitStepped(type, step.Increment, step.Trap);
            this.Code.EmitStore(newSlot, vtype);
            this.EmitStoreLocalValue(shared, () => this.Code.EmitLoad(newSlot, vtype));
            if (isRead)
              this.Code.EmitLoad(step.Postfix ? oldSlot : newSlot, vtype);
            break;
          }
          case IrGlobalRef { Global: var global } target:
            this.EmitExpr(target);
            this.EmitStepped(step, isRead, this.Code.EmitDup);
            this.Code.EmitStaticField(JvmOpcode.Putstatic, this._owner._internalClassName, this._owner._globalFieldNames[global], this.Names.Descriptor(global.Type), vtype);
            break;
          default: {
            var load = (IrArrayLoad)step.Target;
            var view = load.Array.Type.IsView ? this._owner.ViewClassOf(load.Array.Type.Element!) : null;
            this.EmitExpr(load.Array);
            this.EmitExpr(load.Index);
            this.Code.EmitDupPair();
            if (view is not null)
              view.Load(this.Code, load.Array.Type.IsVolatile);
            else
              this.Code.EmitOp(JvmTypeMapper.ArrayLoadOpcode(type), 2, vtype);

            if (type.Representation == IrType.U8) {
              this.Code.EmitConstInt(0xFF);
              this.Code.EmitOp(JvmOpcode.Iand, 2, VType.Int);
            }

            this.EmitStepped(step, isRead, this.Code.EmitDupBelowPair);
            if (view is not null)
              view.Store(this.Code, load.Array.Type.IsVolatile);
            else
              this.Code.EmitOp(JvmTypeMapper.ArrayStoreOpcode(type), 3);
            break;
          }
        }
      }

      /// <summary>Makes the value on the stack that of the next step, and copies the one the step gives below its place.</summary>
      private void EmitStepped(IrStep step, bool isRead, Action copy) {
        if (isRead && step.Postfix)
          copy();
        this.EmitStepped(step.Type.Integral, step.Increment, step.Trap);
        if (isRead && !step.Postfix)
          copy();
      }

      /// <summary>Makes the value on the stack one more or one less; a trap leaves nothing stored.</summary>
      private void EmitStepped(IrType type, bool increment, bool trap) {
        if (type.Representation == IrType.F32) {
          this.Code.EmitConstFloatBits(BitConverter.SingleToInt32Bits(1.0f));
          this.Code.EmitOp(increment ? JvmOpcode.Fadd : JvmOpcode.Fsub, 2, VType.Float);
        } else if (type.Representation == IrType.F64) {
          this.Code.EmitConstDoubleBits(BitConverter.DoubleToInt64Bits(1.0));
          this.Code.EmitOp(increment ? JvmOpcode.Dadd : JvmOpcode.Dsub, 2, VType.Double);
        } else if (trap && type.IsWideInteger) {
          this.EmitExpr(new IrConst(type, 1));
          this.EmitCheckedOperation(increment ? IrBinaryOp.AddChecked : IrBinaryOp.SubtractChecked, type);
        } else if (type.IsLong) {
          this.Code.EmitConstLong(1L);
          this.Code.EmitOp(increment ? JvmOpcode.Ladd : JvmOpcode.Lsub, 2, VType.Long);
        } else {
          this.Code.EmitConstInt(1);
          this.Code.EmitOp(increment ? JvmOpcode.Iadd : JvmOpcode.Isub, 2, VType.Int);
          if (trap)
            this.EmitIntRangeCheck(IrType.I32, type);
          else
            this.EmitIntWrapConvert(IrType.I32, type);
        }
      }

    }

  }

}
