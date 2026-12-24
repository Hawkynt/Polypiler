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

    /// <summary>2^64, which turns a negative <c>long</c> into the unsigned number of the same bits.</summary>
    private static readonly BigInteger _twoTo64 = BigInteger.One << 64;

    /// <summary>The field of each constant <c>BigInteger</c> has no field of its own for.</summary>
    private readonly Dictionary<BigInteger, string> _bigConstants;

    /// <summary>The field of <c>BigInteger</c> itself that holds a constant, or <see langword="null"/>.</summary>
    private static string? BigIntegerField(BigInteger value) => value.IsZero ? "ZERO" : value.IsOne ? "ONE" : value == 10 ? "TEN" : null;

    /// <summary>Names one static final field per distinct constant of the module, in the order of first use.</summary>
    private static Dictionary<BigInteger, string> BigConstants(IrModule module) {
      var names = new Dictionary<BigInteger, string>();
      foreach (var node in module.Globals.Select(global => global.Initializer).OfType<IrExpr>().SelectMany(IrTree.Nodes)
        .Concat(module.Functions.SelectMany(function => IrTree.Nodes(function.Body)))) {
        var value = node switch {
          IrBigConst constant => constant.Value,
          IrConvert { Type.IsBigInt: true } conversion when conversion.Operand.Type.Representation == IrType.U64 => _twoTo64,
          _ => BigInteger.Zero
        };
        if (BigIntegerField(value) is null)
          names.TryAdd(value, "$big_" + (names.Count + 1).ToString(CultureInfo.InvariantCulture));
      }

      return names;
    }

    /// <summary>Sets the arbitrary-precision fields of a new object to zero, which is no null on the JVM.</summary>
    private void EmitBigFieldDefaults(JvmCodeBuilder code, IrClassType cls, string internalName, VType thisType) {
      foreach (var field in cls.Fields.Where(field => field.Type.IsBigInt)) {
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

    /// <summary>The unsigned 64-bit integer in a <c>long</c>: 2^64 more than a negative one.</summary>
    private string EnsureBigOfU64Helper() {
      const string name = "$bigOfU64";
      if (!this._helperNames.TryAdd(name, name))
        return name;

      var type = VType.Object(this._pool.AddClass(BigIntegerClass));
      var code = new JvmCodeBuilder(this._pool, [VType.Long]);
      var small = code.DefineLabel();
      code.EmitLoad(0, VType.Long);
      code.EmitInvoke(JvmOpcode.Invokestatic, BigIntegerClass, "valueOf", "(J)" + BigIntegerDescriptor, 1, type);
      code.EmitLoad(0, VType.Long);
      code.EmitConstLong(0);
      code.EmitOp(JvmOpcode.Lcmp, 2, VType.Int);
      code.EmitBranch(JvmOpcode.Ifge, small);
      this.EmitBigConstant(code, _twoTo64);
      code.EmitInvoke(JvmOpcode.Invokevirtual, BigIntegerClass, "add", $"({BigIntegerDescriptor}){BigIntegerDescriptor}", 1, type);
      code.MarkLabel(small);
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
      ThrowArithmetic(code, "Integer conversion from 'bigint' to 'u64' overflowed.");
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
      ThrowArithmetic(code, "Conversion of a NaN or an infinity to 'bigint' overflowed.");
      this._moduleHelpers.Add(new JvmMethodDef(ClassFileWriter.AccStatic, name, "(D)" + BigIntegerDescriptor, code.Build()));
      return name;
    }

    private static void ThrowArithmetic(JvmCodeBuilder code, string message) {
      code.EmitNew("java/lang/ArithmeticException");
      code.EmitDup();
      code.EmitConstString(message);
      code.EmitInvoke(JvmOpcode.Invokespecial, "java/lang/ArithmeticException", "<init>", "(Ljava/lang/String;)V", 1);
      code.EmitAthrow();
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

        if (binary.Op >= IrBinaryOp.Equal) {
          this.EmitBigComparison(binary);
          return;
        }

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
      private void EmitBigComparison(IrBinary binary) {
        if (binary.Right is IrBigConst { Value.IsZero: true }) {
          this.Code.EmitInvoke(JvmOpcode.Invokevirtual, BigIntegerClass, "signum", "()I", 0, VType.Int);
        } else if (binary.Op is IrBinaryOp.Equal or IrBinaryOp.NotEqual) {
          this.EmitExpr(binary.Right);
          this.Code.EmitInvoke(JvmOpcode.Invokevirtual, BigIntegerClass, "equals", "(Ljava/lang/Object;)Z", 1, VType.Int);
          if (binary.Op == IrBinaryOp.NotEqual) {
            this.Code.EmitConstInt(1);
            this.Code.EmitOp(JvmOpcode.Ixor, 2, VType.Int);
          }

          return;
        } else {
          this.EmitExpr(binary.Right);
          this.Code.EmitInvoke(JvmOpcode.Invokevirtual, BigIntegerClass, "compareTo", $"({BigIntegerDescriptor})I", 1, VType.Int);
        }

        var holds = this.Code.DefineLabel();
        var end = this.Code.DefineLabel();
        this.Code.EmitBranch(ZeroBranchOpcode(binary.Op), holds);
        this.Code.EmitConstInt(0);
        this.Code.EmitGoto(end);
        this.Code.MarkLabel(holds);
        this.Code.EmitConstInt(1);
        this.Code.MarkLabel(end);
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
              Get("byteValueExact", "B", VType.Int);
              break;
            case IrTypeKind.I16:
              Get("shortValueExact", "S", VType.Int);
              break;
            case IrTypeKind.I32:
              Get("intValueExact", "I", VType.Int);
              break;
            case IrTypeKind.I64:
              Get("longValueExact", "J", VType.Long);
              break;
            case IrTypeKind.U64:
              this.EmitBigHelper(this._owner.EnsureBigToU64Helper(), $"({BigIntegerDescriptor})J", VType.Long);
              break;
            default:
              Get("longValueExact", "J", VType.Long);
              this.EmitIntRangeCheck(IrType.I64, to);
              this.EmitIntWrapConvert(IrType.I64, to);
              break;
          }
        }
      }

    }

  }

}
