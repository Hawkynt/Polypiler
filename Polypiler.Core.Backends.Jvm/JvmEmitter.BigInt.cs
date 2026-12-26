using System;
using System.Collections.Generic;
using System.Globalization;
using System.Linq;
using System.Numerics;
using Polypiler.Core.Backends.Jvm.Bytecode;
using Polypiler.Core.Backends.Jvm.ClassFile;
using Polypiler.Core.IR;

namespace Polypiler.Core.Backends.Jvm;

/// <summary>
/// The arbitrary-precision integer (#2919): <c>java.math.BigInteger</c>, whose operators are those of
/// <see cref="IrBigInts"/> - exact, truncating, on the infinite two's complement, shifts by a count of any
/// sign. A constant is made once, in the class initializer. Three static methods of the module's class,
/// written only where they are called, cover what Java 8 has no method for: the conversions from and to an
/// unsigned 64-bit integer and the one from a double, which traps for a NaN and an infinity.
/// </summary>
public static partial class JvmEmitter {

  private const string BigIntegerClass = JvmTypeMapper.BigIntegerClass;

  private const string BigIntegerDescriptor = "L" + BigIntegerClass + ";";

  private sealed partial class ModuleEmitter {

    /// <summary>The field of each constant <c>BigInteger</c> has no field of its own for.</summary>
    private readonly Dictionary<BigInteger, string> _bigConstants;

    /// <summary>The fields of arbitrary-precision integers that are a <c>long</c>.</summary>
    private readonly JvmWordFields _wordFields;

    /// <summary>The field of <c>BigInteger</c> itself that holds a constant, or <see langword="null"/>.</summary>
    private static string? BigIntegerField(BigInteger value) => value.IsZero ? "ZERO" : value.IsOne ? "ONE" : value == 10 ? "TEN" : null;

    /// <summary>Names one static final field per distinct constant of the module, in the order of first use.</summary>
    private static Dictionary<BigInteger, string> BigConstants(IrModule module) {
      var names = new Dictionary<BigInteger, string>();
      foreach (var node in module.Globals.Select(global => global.Initializer).OfType<IrExpr>().SelectMany(IrTree.Nodes)
        .Concat(module.Functions.SelectMany(function => IrTree.Nodes(function.Body)))) {
        var value = node is IrBigConst constant ? constant.Value : BigInteger.Zero;
        if (BigIntegerField(value) is null)
          names.TryAdd(value, "$big_" + (names.Count + 1).ToString(CultureInfo.InvariantCulture));
      }

      return names;
    }

    /// <summary>Sets the arbitrary-precision fields of a new object to zero, which is no null on the JVM.</summary>
    private void EmitBigFieldDefaults(JvmCodeBuilder code, IrClassType cls, string internalName, VType thisType) {
      foreach (var field in cls.Fields.Where(field => field.Type.IsBigInt && !this._wordFields.IsHeld(field))) {
        code.EmitLoad(0, thisType);
        this.EmitBigConstant(code, BigInteger.Zero);
        code.EmitField(JvmOpcode.Putfield, internalName, JvmTypeMapper.SanitizeIdentifier(field.Name), BigIntegerDescriptor, VType.Object(code.Pool.AddClass(BigIntegerClass)));
      }
    }

    /// <summary>Makes the constants in the class initializer: from a <c>long</c> where one holds the value, otherwise from its digits.</summary>
    private void EmitBigConstants(JvmCodeBuilder code) {
      var type = VType.Object(this._pool.AddClass(BigIntegerClass));
      foreach (var (value, name) in this._bigConstants) {
        if (value >= long.MinValue && value <= long.MaxValue) {
          code.EmitConstLong((long)value);
          code.EmitInvoke(JvmOpcode.Invokestatic, BigIntegerClass, "valueOf", "(J)" + BigIntegerDescriptor, 1, type);
        } else {
          code.EmitNew(BigIntegerClass);
          code.EmitDup();
          code.EmitConstString(value.ToString(CultureInfo.InvariantCulture));
          code.EmitInvoke(JvmOpcode.Invokespecial, BigIntegerClass, "<init>", "(Ljava/lang/String;)V", 1);
        }

        code.EmitStaticField(JvmOpcode.Putstatic, this._internalClassName, name, BigIntegerDescriptor, type);
      }
    }

    /// <summary>Loads a constant from its field.</summary>
    private void EmitBigConstant(JvmCodeBuilder code, BigInteger value) {
      var type = VType.Object(code.Pool.AddClass(BigIntegerClass));
      if (BigIntegerField(value) is { } field)
        code.EmitStaticField(JvmOpcode.Getstatic, BigIntegerClass, field, BigIntegerDescriptor, type);
      else
        code.EmitStaticField(JvmOpcode.Getstatic, this._internalClassName, this._bigConstants[value], BigIntegerDescriptor, type);
    }

    /// <summary>
    /// The unsigned 64-bit integer in a <c>long</c>: <c>valueOf</c> below 2^63, from there on the number of its eight
    /// bytes, highest first (#3485). A sum of 2^64 and the negative <c>long</c> would make a number to throw away.
    /// </summary>
    private string EnsureBigOfU64Helper() {
      const string name = "$bigOfU64";
      if (!this._helperNames.TryAdd(name, name))
        return name;

      var type = VType.Object(this._pool.AddClass(BigIntegerClass));
      var code = new JvmCodeBuilder(this._pool, [VType.Long]);
      var large = code.DefineLabel();
      code.EmitLoad(0, VType.Long);
      code.EmitConstLong(0);
      code.EmitOp(JvmOpcode.Lcmp, 2, VType.Int);
      code.EmitBranch(JvmOpcode.Iflt, large);
      code.EmitLoad(0, VType.Long);
      code.EmitInvoke(JvmOpcode.Invokestatic, BigIntegerClass, "valueOf", "(J)" + BigIntegerDescriptor, 1, type);
      code.EmitReturn(JvmOpcode.Areturn);
      code.MarkLabel(large);
      code.EmitNew(BigIntegerClass);
      code.EmitDup();
      code.EmitConstInt(1);
      code.EmitConstInt(sizeof(ulong));
      code.EmitNewPrimitiveArray(JvmArrayType.Byte, "[B");
      for (var index = 0; index < sizeof(ulong); ++index) {
        code.EmitDup();
        code.EmitConstInt(index);
        code.EmitLoad(0, VType.Long);
        if (8 * (sizeof(ulong) - 1 - index) is > 0 and var count) {
          code.EmitConstInt(count);
          code.EmitOp(JvmOpcode.Lushr, 2, VType.Long);
        }

        // bastore keeps the low byte alone.
        code.EmitOp(JvmOpcode.L2i, 1, VType.Int);
        code.EmitOp(JvmOpcode.Bastore, 3);
      }

      code.EmitInvoke(JvmOpcode.Invokespecial, BigIntegerClass, "<init>", "(I[B)V", 2);
      code.EmitReturn(JvmOpcode.Areturn);
      this._moduleHelpers.Add(new JvmMethodDef(ClassFileWriter.AccStatic, name, "(J)" + BigIntegerDescriptor, code.Build()));
      return name;
    }

    /// <summary>The unsigned 64-bit integer of the same value, in a <c>long</c>; an <c>ArithmeticException</c> for a negative one and one of more than 64 bits.</summary>
    private string EnsureBigToU64Helper() {
      const string name = "$bigToU64";
      if (!this._helperNames.TryAdd(name, name))
        return name;

      var type = VType.Object(this._pool.AddClass(BigIntegerClass));
      var code = new JvmCodeBuilder(this._pool, [type]);
      var trap = code.DefineLabel();
      code.EmitLoad(0, type);
      code.EmitInvoke(JvmOpcode.Invokevirtual, BigIntegerClass, "signum", "()I", 0, VType.Int);
      code.EmitBranch(JvmOpcode.Iflt, trap);
      code.EmitLoad(0, type);
      code.EmitInvoke(JvmOpcode.Invokevirtual, BigIntegerClass, "bitLength", "()I", 0, VType.Int);
      code.EmitConstInt(64);
      code.EmitBranch(JvmOpcode.IfIcmpgt, trap);
      code.EmitLoad(0, type);
      code.EmitInvoke(JvmOpcode.Invokevirtual, BigIntegerClass, "longValue", "()J", 0, VType.Long);
      code.EmitReturn(JvmOpcode.Lreturn);
      code.MarkLabel(trap);
      this.Throw(code, IrExceptionClass.OverflowException, "Integer conversion from 'bigint' to 'u64' overflowed.");
      this._moduleHelpers.Add(new JvmMethodDef(ClassFileWriter.AccStatic, name, $"({BigIntegerDescriptor})J", code.Build()));
      return name;
    }

    /// <summary>
    /// A double truncated towards zero: through <c>long</c> below 2^63, through <c>BigDecimal</c>, which holds
    /// every finite double exactly, from there on; an <c>ArithmeticException</c> for a NaN and an infinity.
    /// </summary>
    private string EnsureBigOfDoubleHelper() {
      const string name = "$bigOfDouble";
      const string bigDecimal = "java/math/BigDecimal";
      if (!this._helperNames.TryAdd(name, name))
        return name;

      var type = VType.Object(this._pool.AddClass(BigIntegerClass));
      var code = new JvmCodeBuilder(this._pool, [VType.Double]);
      var trap = code.DefineLabel();
      var large = code.DefineLabel();
      void Magnitude(double limit) {
        code.EmitLoad(0, VType.Double);
        code.EmitInvoke(JvmOpcode.Invokestatic, "java/lang/Math", "abs", "(D)D", 1, VType.Double);
        code.EmitConstDoubleBits(BitConverter.DoubleToInt64Bits(limit));
        // dcmpg gives 1 for a NaN.
        code.EmitOp(JvmOpcode.Dcmpg, 2, VType.Int);
      }

      Magnitude(9223372036854775808.0);
      code.EmitBranch(JvmOpcode.Ifge, large);
      code.EmitLoad(0, VType.Double);
      code.EmitOp(JvmOpcode.D2l, 1, VType.Long);
      code.EmitInvoke(JvmOpcode.Invokestatic, BigIntegerClass, "valueOf", "(J)" + BigIntegerDescriptor, 1, type);
      code.EmitReturn(JvmOpcode.Areturn);
      code.MarkLabel(large);
      Magnitude(double.MaxValue);
      code.EmitBranch(JvmOpcode.Ifgt, trap);
      code.EmitNew(bigDecimal);
      code.EmitDup();
      code.EmitLoad(0, VType.Double);
      code.EmitInvoke(JvmOpcode.Invokespecial, bigDecimal, "<init>", "(D)V", 1);
      code.EmitInvoke(JvmOpcode.Invokevirtual, bigDecimal, "toBigInteger", "()" + BigIntegerDescriptor, 0, type);
      code.EmitReturn(JvmOpcode.Areturn);
      code.MarkLabel(trap);
      this.Throw(code, IrExceptionClass.OverflowException, "Conversion of a NaN or an infinity to 'bigint' overflowed.");
      this._moduleHelpers.Add(new JvmMethodDef(ClassFileWriter.AccStatic, name, "(D)" + BigIntegerDescriptor, code.Build()));
      return name;
    }

    private sealed partial class MethodContext {

      private VType BigIntegerType => VType.Object(this.Pool.AddClass(BigIntegerClass));

      private void EmitBigCall(string method, string parameters, int count)
        => this.Code.EmitInvoke(JvmOpcode.Invokevirtual, BigIntegerClass, method, $"({parameters}){BigIntegerDescriptor}", count, this.BigIntegerType);

      private void EmitBigUnary(IrUnary unary) {
        this.EmitExpr(unary.Operand);
        this.EmitBigCall(unary.Op == IrUnaryOp.Negate ? "negate" : "not", "", 0);
      }

      /// <summary>An operator with an arbitrary-precision left operand: the method of <c>BigInteger</c>, a comparison as a truth value.</summary>
      private void EmitBigBinary(IrBinary binary) {
        this.EmitExpr(binary.Left);
        if (binary.Op is IrBinaryOp.ShiftLeft or IrBinaryOp.ShiftRight) {
          this.EmitExpr(binary.Right);
          this.EmitBigCall(binary.Op == IrBinaryOp.ShiftLeft ? "shiftLeft" : "shiftRight", "I", 1);
          return;
        }

        if (binary.Op is IrBinaryOp.Divide or IrBinaryOp.Remainder)
          this.EmitDivisor(binary.Right);
        else
          this.EmitExpr(binary.Right);

        this.EmitBigCall(binary.Op switch {
          IrBinaryOp.Add => "add",
          IrBinaryOp.Subtract => "subtract",
          IrBinaryOp.Multiply => "multiply",
          IrBinaryOp.Divide => "divide",
          IrBinaryOp.Remainder => "remainder",
          IrBinaryOp.And => "and",
          IrBinaryOp.Or => "or",
          _ => "xor"
        }, BigIntegerDescriptor, 1);
      }

      /// <summary>Compares the integer on the stack with the right operand: <c>equals</c>, <c>compareTo</c>, or the sign alone against zero.</summary>
      private void EmitBigComparisonJump(IrBinary comparison, IrBinaryOp jump, JvmLabel target) {
        if (comparison.Right is IrBigConst { Value.IsZero: true }) {
          this.Code.EmitInvoke(JvmOpcode.Invokevirtual, BigIntegerClass, "signum", "()I", 0, VType.Int);
        } else {
          this.EmitExpr(comparison.Right);
          if (jump is IrBinaryOp.Equal or IrBinaryOp.NotEqual) {
            this.Code.EmitInvoke(JvmOpcode.Invokevirtual, BigIntegerClass, "equals", "(Ljava/lang/Object;)Z", 1, VType.Int);
            this.Code.EmitBranch(jump == IrBinaryOp.Equal ? JvmOpcode.Ifne : JvmOpcode.Ifeq, target);
            return;
          }

          this.Code.EmitInvoke(JvmOpcode.Invokevirtual, BigIntegerClass, "compareTo", $"({BigIntegerDescriptor})I", 1, VType.Int);
        }

        this.Code.EmitBranch(ZeroBranchOpcode(jump), target);
      }

      private void EmitBigHelper(string name, string descriptor, VType result)
        => this.Code.EmitInvoke(JvmOpcode.Invokestatic, this._owner._internalClassName, name, descriptor, 1, result);

      /// <summary>Turns the number on the stack into an arbitrary-precision integer.</summary>
      private void EmitToBig(IrType from) {
        if (from.IsFloat) {
          if (from == IrType.F32)
            this.Code.EmitOp(JvmOpcode.F2d, 1, VType.Double);
          this.EmitBigHelper(this._owner.EnsureBigOfDoubleHelper(), "(D)" + BigIntegerDescriptor, this.BigIntegerType);
        } else if (from.Representation == IrType.U64) {
          this.EmitBigHelper(this._owner.EnsureBigOfU64Helper(), "(J)" + BigIntegerDescriptor, this.BigIntegerType);
        } else {
          if (!from.IsLong)
            this.EmitIntWrapConvert(from, IrType.I64);
          this.Code.EmitInvoke(JvmOpcode.Invokestatic, BigIntegerClass, "valueOf", "(J)" + BigIntegerDescriptor, 1, this.BigIntegerType);
        }
      }

      /// <summary>Turns the arbitrary-precision integer on the stack into a number: its low bits, or the overflow trap outside the type.</summary>
      private void EmitFromBig(IrType to, IrConversion contract) {
        void Exact(string method, string result) => this.EmitExact(new(JvmOpcode.Invokevirtual, BigIntegerClass, method, "()" + result));
        void Get(string method, string result, VType type) => this.Code.EmitInvoke(JvmOpcode.Invokevirtual, BigIntegerClass, method, "()" + result, 0, type);
        if (to.IsFloat) {
          Get("doubleValue", "D", VType.Double);
        } else if (contract == IrConversion.Wrap) {
          if (to.IsLong) {
            Get("longValue", "J", VType.Long);
          } else {
            Get("intValue", "I", VType.Int);
            this.EmitIntWrapConvert(IrType.I32, to);
          }
        } else {
          switch (to.Kind) {
            case IrTypeKind.I8:
              Exact("byteValueExact", "B");
              break;
            case IrTypeKind.I16:
              Exact("shortValueExact", "S");
              break;
            case IrTypeKind.I32:
              Exact("intValueExact", "I");
              break;
            case IrTypeKind.I64:
              Exact("longValueExact", "J");
              break;
            case IrTypeKind.U64:
              this.EmitBigHelper(this._owner.EnsureBigToU64Helper(), $"({BigIntegerDescriptor})J", VType.Long);
              break;
            default:
              Exact("longValueExact", "J");
              this.EmitIntRangeCheck(IrType.I64, to);
              this.EmitIntWrapConvert(IrType.I64, to);
              break;
          }
        }
      }

    }

  }

}
