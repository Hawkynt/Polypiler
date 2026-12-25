using Polypiler.Core.Backends.Jvm.Bytecode;
using Polypiler.Core.IR;

namespace Polypiler.Core.Backends.Jvm;

public static partial class JvmEmitter {

  private sealed partial class ModuleEmitter {

    private sealed partial class MethodContext {

      /// <summary>
      /// Jumps to <paramref name="target"/> where the condition is <paramref name="when"/> and runs on where it is not
      /// (#3027). A comparison, a test for null, <c>!</c>, <c>&amp;&amp;</c> and <c>||</c> are jumps themselves; any
      /// other condition is computed as a boolean and tested.
      /// </summary>
      private void EmitJump(IrExpr condition, bool when, JvmLabel target) {
        switch (condition) {
          case IrUnary { Op: IrUnaryOp.LogicalNot } negated:
            this.EmitJump(negated.Operand, !when, target);
            break;
          case IrBinary { Op: IrBinaryOp.LogicalAnd or IrBinaryOp.LogicalOr } logic: {
            // The value of the left side that decides without the right one: false of an and, true of an or.
            var decides = logic.Op == IrBinaryOp.LogicalOr;
            if (when == decides) {
              this.EmitJump(logic.Left, when, target);
              this.EmitJump(logic.Right, when, target);
            } else {
              var past = this.Code.DefineLabel();
              this.EmitJump(logic.Left, decides, past);
              this.EmitJump(logic.Right, when, target);
              this.Code.MarkLabel(past);
            }

            break;
          }
          case IrBinary { Op: >= IrBinaryOp.Equal, Left.Type.IsUnion: false } comparison:
            this.EmitComparisonJump(comparison, when, target);
            break;
          case IrIsNull isNull:
            this.EmitNullJump(isNull.Value, when, target);
            break;
          case IrIsNone isNone:
            this.EmitNullJump(isNone.Value, when, target);
            break;
          case IrReferenceEquals same:
            this.EmitExpr(same.Left);
            this.EmitExpr(same.Right);
            this.Code.EmitBranch(when ? JvmOpcode.IfAcmpeq : JvmOpcode.IfAcmpne, target);
            break;
          default:
            this.EmitExpr(condition);
            this.Code.EmitBranch(when ? JvmOpcode.Ifne : JvmOpcode.Ifeq, target);
            break;
        }
      }

      private void EmitNullJump(IrExpr value, bool when, JvmLabel target) {
        this.EmitExpr(value);
        this.Code.EmitBranch(when ? JvmOpcode.Ifnull : JvmOpcode.Ifnonnull, target);
      }

      /// <summary>The boolean of a condition that <see cref="EmitJump"/> writes as a jump, for where its value is kept.</summary>
      private void EmitJumpValue(IrExpr condition) {
        var holds = this.Code.DefineLabel();
        var end = this.Code.DefineLabel();
        this.EmitJump(condition, true, holds);
        this.Code.EmitConstInt(0);
        this.Code.EmitGoto(end);
        this.Code.MarkLabel(holds);
        this.Code.EmitConstInt(1);
        this.Code.MarkLabel(end);
      }

      private void EmitComparisonJump(IrBinary comparison, bool when, JvmLabel target) {
        // The jump may ask for the opposite; how NaN compares is decided by the operator itself, so that it stays false (JVMS §3.5).
        var jump = when ? comparison.Op : Opposite(comparison.Op);
        var isEquality = comparison.Op is IrBinaryOp.Equal or IrBinaryOp.NotEqual;
        var type = comparison.Left.Type.Integral;
        var isSigned = type.IsSigned || isEquality || (this._bounds.IsNeverNegative(comparison.Left) && this._bounds.IsNeverNegative(comparison.Right));
        this.EmitExpr(comparison.Left);
        if (type.IsBigInt) {
          this.EmitBigComparisonJump(comparison, jump, target);
          return;
        }

        if (!type.IsFloat && !type.IsLong && comparison.Right is IrConst { Value: 0 } && isSigned) {
          this.Code.EmitBranch(ZeroBranchOpcode(jump), target);
          return;
        }

        this.EmitExpr(comparison.Right);
        if (type.IsFloat) {
          var nanIsGreater = comparison.Op is IrBinaryOp.Less or IrBinaryOp.LessOrEqual;
          this.Code.EmitOp(type.Representation == IrType.F32
            ? (nanIsGreater ? JvmOpcode.Fcmpg : JvmOpcode.Fcmpl)
            : (nanIsGreater ? JvmOpcode.Dcmpg : JvmOpcode.Dcmpl), 2, VType.Int);
        } else if (type.IsLong) {
          if (isSigned)
            this.Code.EmitOp(JvmOpcode.Lcmp, 2, VType.Int);
          else
            this.Code.EmitInvoke(JvmOpcode.Invokestatic, "java/lang/Long", "compareUnsigned", "(JJ)I", 2, VType.Int);
        } else if (!isSigned) {
          this.Code.EmitInvoke(JvmOpcode.Invokestatic, "java/lang/Integer", "compareUnsigned", "(II)I", 2, VType.Int);
        } else {
          this.Code.EmitBranch(IntCmpBranchOpcode(jump), target);
          return;
        }

        this.Code.EmitBranch(ZeroBranchOpcode(jump), target);
      }

      private static IrBinaryOp Opposite(IrBinaryOp comparison) => comparison switch {
        IrBinaryOp.Equal => IrBinaryOp.NotEqual,
        IrBinaryOp.NotEqual => IrBinaryOp.Equal,
        IrBinaryOp.Less => IrBinaryOp.GreaterOrEqual,
        IrBinaryOp.LessOrEqual => IrBinaryOp.Greater,
        IrBinaryOp.Greater => IrBinaryOp.LessOrEqual,
        _ => IrBinaryOp.Less
      };

      private static JvmOpcode ZeroBranchOpcode(IrBinaryOp op) => op switch {
        IrBinaryOp.Equal => JvmOpcode.Ifeq,
        IrBinaryOp.NotEqual => JvmOpcode.Ifne,
        IrBinaryOp.Less => JvmOpcode.Iflt,
        IrBinaryOp.LessOrEqual => JvmOpcode.Ifle,
        IrBinaryOp.Greater => JvmOpcode.Ifgt,
        _ => JvmOpcode.Ifge
      };

      private static JvmOpcode IntCmpBranchOpcode(IrBinaryOp op) => op switch {
        IrBinaryOp.Equal => JvmOpcode.IfIcmpeq,
        IrBinaryOp.NotEqual => JvmOpcode.IfIcmpne,
        IrBinaryOp.Less => JvmOpcode.IfIcmplt,
        IrBinaryOp.LessOrEqual => JvmOpcode.IfIcmple,
        IrBinaryOp.Greater => JvmOpcode.IfIcmpgt,
        _ => JvmOpcode.IfIcmpge
      };

    }

  }

}
