using Polypiler.Core.Backends.Jvm.Bytecode;
using Polypiler.Core.Backends.Jvm.ClassFile;
using Polypiler.Core.IR;

namespace Polypiler.Core.Backends.Jvm;

/// <content>
/// The operations that build text by count, from code units and in a radix (#2927): members of the class library
/// of Java 8 where it has them, else a static helper of the module's class, written only where it is called.
/// </content>
public static partial class JvmEmitter {

  /// <summary>The class file version of Java 11, whose <c>String</c> has <c>repeat</c>.</summary>
  private const ushort StringRepeatMajorVersion = 55;

  private const string TextClass = "java/lang/String";

  private const string TextBuilderClass = "java/lang/StringBuilder";

  private const string RepeatDescriptor = "(Ljava/lang/String;I)Ljava/lang/String;";

  private const string PadDescriptor = "(Ljava/lang/String;ILjava/lang/String;Z)Ljava/lang/String;";

  private const string PadDigitsDescriptor = "(Ljava/lang/String;I)Ljava/lang/String;";

  private sealed partial class ModuleEmitter {

    private bool HasStringRepeat => this._profile.MajorVersion >= StringRepeatMajorVersion;

    /// <summary><c>new StringBuilder(capacity)</c>, the capacity on the stack, into a local.</summary>
    private static void StoreNewBuilder(JvmCodeBuilder code, ushort capacity, ushort builder, VType builderType) {
      code.EmitNew(TextBuilderClass);
      code.EmitDup();
      code.EmitLoad(capacity, VType.Int);
      code.EmitInvoke(JvmOpcode.Invokespecial, TextBuilderClass, "<init>", "(I)V", 1);
      code.EmitStore(builder, builderType);
    }

    /// <summary><c>builder.append(text)</c> of two locals.</summary>
    private static void AppendText(JvmCodeBuilder code, ushort builder, VType builderType, ushort text, VType textType) {
      code.EmitLoad(builder, builderType);
      code.EmitLoad(text, textType);
      code.EmitInvoke(JvmOpcode.Invokevirtual, TextBuilderClass, "append", "(Ljava/lang/String;)Ljava/lang/StringBuilder;", 1, builderType);
      code.EmitPop();
    }

    private static void ReturnBuilt(JvmCodeBuilder code, ushort builder, VType builderType, VType textType) {
      code.EmitLoad(builder, builderType);
      code.EmitInvoke(JvmOpcode.Invokevirtual, TextBuilderClass, "toString", "()Ljava/lang/String;", 0, textType);
      code.EmitReturn(JvmOpcode.Areturn);
    }

    private static void PushLength(JvmCodeBuilder code, ushort text, VType textType) {
      code.EmitLoad(text, textType);
      code.EmitInvoke(JvmOpcode.Invokevirtual, TextClass, "length", "()I", 0, VType.Int);
    }

    /// <summary>
    /// A text a number of times. A negative count is the integer overflow of the IR, for which <c>repeat</c> throws
    /// an <c>IllegalArgumentException</c>; before Java 11 a builder of the final length takes the copies.
    /// </summary>
    private string EnsureStrRepeatHelper() {
      const string name = "$strRepeat";
      if (!this._helperNames.TryAdd(name, name))
        return name;

      var (text, builder) = (VType.Object(this._pool.AddClass(TextClass)), VType.Object(this._pool.AddClass(TextBuilderClass)));
      var code = new JvmCodeBuilder(this._pool, [text, VType.Int]);
      var counted = code.DefineLabel();
      code.EmitLoad(1, VType.Int);
      code.EmitBranch(JvmOpcode.Ifge, counted);
      code.EmitNew("java/lang/ArithmeticException");
      code.EmitDup();
      code.EmitConstString("The count of a repetition is negative.");
      code.EmitInvoke(JvmOpcode.Invokespecial, "java/lang/ArithmeticException", "<init>", "(Ljava/lang/String;)V", 1);
      code.EmitAthrow();
      code.MarkLabel(counted);
      if (this.HasStringRepeat) {
        code.EmitLoad(0, text);
        code.EmitLoad(1, VType.Int);
        code.EmitInvoke(JvmOpcode.Invokevirtual, TextClass, "repeat", "(I)Ljava/lang/String;", 1, text);
        code.EmitReturn(JvmOpcode.Areturn);
      } else {
        var (length, built) = (code.AllocateLocal(VType.Int), code.AllocateLocal(builder));
        PushLength(code, 0, text);
        code.EmitLoad(1, VType.Int);
        code.EmitInvoke(JvmOpcode.Invokestatic, "java/lang/Math", "multiplyExact", "(II)I", 2, VType.Int);
        code.EmitStore(length, VType.Int);
        StoreNewBuilder(code, length, built, builder);
        var (next, done) = (code.DefineLabel(), code.DefineLabel());
        code.MarkLabel(next);
        code.EmitLoad(1, VType.Int);
        code.EmitBranch(JvmOpcode.Ifle, done);
        AppendText(code, built, builder, 0, text);
        AddTo(code, 1, -1);
        code.EmitGoto(next);
        code.MarkLabel(done);
        ReturnBuilt(code, built, builder, text);
      }

      this._moduleHelpers.Add(new JvmMethodDef(ClassFileWriter.AccStatic, name, RepeatDescriptor, code.Build()));
      return name;
    }

    /// <summary><c>slot += value</c>.</summary>
    private static void AddTo(JvmCodeBuilder code, ushort slot, int value) {
      code.EmitLoad(slot, VType.Int);
      code.EmitConstInt(value);
      code.EmitOp(JvmOpcode.Iadd, 2, VType.Int);
      code.EmitStore(slot, VType.Int);
    }

    /// <summary>
    /// ECMA-262's <c>padStart</c> and <c>padEnd</c>: the parameters are the text, the length, the filler and whether
    /// the filler goes in front.
    /// </summary>
    private string EnsureStrPadHelper() {
      const string name = "$strPad";
      if (!this._helperNames.TryAdd(name, name))
        return name;

      var (text, builder) = (VType.Object(this._pool.AddClass(TextClass)), VType.Object(this._pool.AddClass(TextBuilderClass)));
      var code = new JvmCodeBuilder(this._pool, [text, VType.Int, text, VType.Int]);
      var (missing, built) = (code.AllocateLocal(VType.Int), code.AllocateLocal(builder));
      var (pad, unchanged) = (code.DefineLabel(), code.DefineLabel());
      code.EmitLoad(1, VType.Int);
      PushLength(code, 0, text);
      code.EmitBranch(JvmOpcode.IfIcmple, unchanged);
      PushLength(code, 2, text);
      code.EmitBranch(JvmOpcode.Ifne, pad);
      code.MarkLabel(unchanged);
      code.EmitLoad(0, text);
      code.EmitReturn(JvmOpcode.Areturn);

      code.MarkLabel(pad);
      code.EmitLoad(1, VType.Int);
      PushLength(code, 0, text);
      code.EmitOp(JvmOpcode.Isub, 2, VType.Int);
      code.EmitStore(missing, VType.Int);
      StoreNewBuilder(code, 1, built, builder);
      var (next, rest, behind, done) = (code.DefineLabel(), code.DefineLabel(), code.DefineLabel(), code.DefineLabel());
      code.EmitLoad(3, VType.Int);
      code.EmitBranch(JvmOpcode.Ifne, next);
      AppendText(code, built, builder, 0, text);

      code.MarkLabel(next);
      code.EmitLoad(missing, VType.Int);
      PushLength(code, 2, text);
      code.EmitBranch(JvmOpcode.IfIcmplt, rest);
      AppendText(code, built, builder, 2, text);
      code.EmitLoad(missing, VType.Int);
      PushLength(code, 2, text);
      code.EmitOp(JvmOpcode.Isub, 2, VType.Int);
      code.EmitStore(missing, VType.Int);
      code.EmitGoto(next);

      code.MarkLabel(rest);
      code.EmitLoad(built, builder);
      code.EmitLoad(2, text);
      code.EmitConstInt(0);
      code.EmitLoad(missing, VType.Int);
      code.EmitInvoke(JvmOpcode.Invokevirtual, TextBuilderClass, "append", "(Ljava/lang/CharSequence;II)Ljava/lang/StringBuilder;", 3, builder);
      code.EmitPop();
      code.EmitLoad(3, VType.Int);
      code.EmitBranch(JvmOpcode.Ifeq, done);
      AppendText(code, built, builder, 0, text);
      code.MarkLabel(done);
      ReturnBuilt(code, built, builder, text);
      this._moduleHelpers.Add(new JvmMethodDef(ClassFileWriter.AccStatic, name, PadDescriptor, code.Build()));
      return name;
    }

    /// <summary>The digits of a number, perhaps behind a minus sign, with zeros in front of them up to a number of digits.</summary>
    private string EnsurePadDigitsHelper() {
      const string name = "$padDigits";
      if (!this._helperNames.TryAdd(name, name))
        return name;

      var (text, builder) = (VType.Object(this._pool.AddClass(TextClass)), VType.Object(this._pool.AddClass(TextBuilderClass)));
      var code = new JvmCodeBuilder(this._pool, [text, VType.Int]);
      var (sign, built) = (code.AllocateLocal(VType.Int), code.AllocateLocal(builder));
      var (unsigned, signed, pad, next) = (code.DefineLabel(), code.DefineLabel(), code.DefineLabel(), code.DefineLabel());

      // sign: the code units in front of the digits, 0 or 1; the second parameter becomes the length of the result.
      code.EmitLoad(0, text);
      code.EmitConstInt(0);
      code.EmitInvoke(JvmOpcode.Invokevirtual, TextClass, "charAt", "(I)C", 1, VType.Int);
      code.EmitConstInt('-');
      code.EmitBranch(JvmOpcode.IfIcmpne, unsigned);
      code.EmitConstInt(1);
      code.EmitStore(sign, VType.Int);
      AddTo(code, 1, 1);
      code.EmitGoto(signed);
      code.MarkLabel(unsigned);
      code.EmitConstInt(0);
      code.EmitStore(sign, VType.Int);
      code.MarkLabel(signed);
      PushLength(code, 0, text);
      code.EmitLoad(1, VType.Int);
      code.EmitBranch(JvmOpcode.IfIcmplt, pad);
      code.EmitLoad(0, text);
      code.EmitReturn(JvmOpcode.Areturn);

      // The whole text first, then a zero at the place of its first digit as long as one is missing.
      code.MarkLabel(pad);
      StoreNewBuilder(code, 1, built, builder);
      AppendText(code, built, builder, 0, text);
      code.MarkLabel(next);
      code.EmitLoad(built, builder);
      code.EmitLoad(sign, VType.Int);
      code.EmitConstInt('0');
      code.EmitInvoke(JvmOpcode.Invokevirtual, TextBuilderClass, "insert", "(IC)Ljava/lang/StringBuilder;", 2, builder);
      code.EmitInvoke(JvmOpcode.Invokevirtual, TextBuilderClass, "length", "()I", 0, VType.Int);
      code.EmitLoad(1, VType.Int);
      code.EmitBranch(JvmOpcode.IfIcmplt, next);
      ReturnBuilt(code, built, builder, text);
      this._moduleHelpers.Add(new JvmMethodDef(ClassFileWriter.AccStatic, name, PadDigitsDescriptor, code.Build()));
      return name;
    }

    private sealed partial class MethodContext {

      private void EmitHelperText(string helper, string descriptor, int arguments)
        => this.Code.EmitInvoke(JvmOpcode.Invokestatic, this._owner._internalClassName, helper, descriptor, arguments, this.TextType);

      private VType TextType => VType.Object(this.Pool.AddClass(TextClass));

      /// <summary>Emits an operation that builds text, or answers <see langword="false"/> for any other.</summary>
      private bool TryEmitTextBuilding(IrIntrinsic intrinsic) {
        var args = intrinsic.Arguments;
        if (intrinsic.Op == IrIntrinsicOp.FormatRadix) {
          this.EmitFormatRadix(intrinsic);
          return true;
        }

        if (intrinsic.Op is not (IrIntrinsicOp.StrRepeat or IrIntrinsicOp.StrFromCodeUnits or IrIntrinsicOp.StrToCodeUnits
          or IrIntrinsicOp.StrPadStart or IrIntrinsicOp.StrPadEnd or IrIntrinsicOp.StrCodePointAt or IrIntrinsicOp.StrNextCodePoint))
          return false;

        this.EmitExpr(args[0]);
        if (intrinsic.Op == IrIntrinsicOp.StrRepeat && args[0].Type.Representation == IrType.U16)
          this.Code.EmitInvoke(JvmOpcode.Invokestatic, TextClass, "valueOf", "(C)Ljava/lang/String;", 1, this.TextType);

        for (var index = 1; index < args.Count; ++index)
          this.EmitExpr(args[index]);

        switch (intrinsic.Op) {
          case IrIntrinsicOp.StrRepeat:
            if (args[1] is IrConst { Value: >= 0 } && this._owner.HasStringRepeat)
              this.Code.EmitInvoke(JvmOpcode.Invokevirtual, TextClass, "repeat", "(I)Ljava/lang/String;", 1, this.TextType);
            else
              this.EmitHelperText(this._owner.EnsureStrRepeatHelper(), RepeatDescriptor, 2);
            break;
          case IrIntrinsicOp.StrFromCodeUnits:
            this.Code.EmitInvoke(JvmOpcode.Invokestatic, TextClass, "valueOf", args.Count == 1 ? "([C)Ljava/lang/String;" : "([CII)Ljava/lang/String;", args.Count, this.TextType);
            break;
          case IrIntrinsicOp.StrToCodeUnits:
            this.Code.EmitInvoke(JvmOpcode.Invokevirtual, TextClass, "toCharArray", "()[C", 0, VType.Object(this.Pool.AddClass("[C")));
            break;
          case IrIntrinsicOp.StrPadStart or IrIntrinsicOp.StrPadEnd:
            this.Code.EmitConstInt(intrinsic.Op == IrIntrinsicOp.StrPadStart ? 1 : 0);
            this.EmitHelperText(this._owner.EnsureStrPadHelper(), PadDescriptor, 4);
            break;
          default:
            this.Code.EmitInvoke(JvmOpcode.Invokevirtual, TextClass, "codePointAt", "(I)I", 1, VType.Int);
            if (intrinsic.Op == IrIntrinsicOp.StrNextCodePoint)
              this.Code.EmitInvoke(JvmOpcode.Invokestatic, "java/lang/Character", "charCount", "(I)I", 1, VType.Int);
            break;
        }

        return true;
      }

      /// <summary>
      /// The digits of a radix by the members of <c>Integer</c> and <c>Long</c>, which give lower case; the upper
      /// case names its locale, since the default one may be Turkish.
      /// </summary>
      private void EmitFormatRadix(IrIntrinsic intrinsic) {
        var value = intrinsic.Arguments[0];
        var type = value.Type.Integral;
        var (radix, digits, upper, mode) = NumberTextOperations.RadixOf(intrinsic)!.Value;
        var (owner, number) = type.IsLong ? ("java/lang/Long", "J") : ("java/lang/Integer", "I");
        this.EmitExpr(value);
        if (mode == RadixMode.TwoComplement) {
          if (type.Bits < 32 && type.IsSigned) {
            this.Code.EmitConstInt((1 << type.Bits) - 1);
            this.Code.EmitOp(JvmOpcode.Iand, 2, VType.Int);
          }

          var member = radix == 16 ? "toHexString" : radix == 8 ? "toOctalString" : "toBinaryString";
          this.Code.EmitInvoke(JvmOpcode.Invokestatic, owner, member, $"({number})Ljava/lang/String;", 1, this.TextType);
        } else {
          this.Code.EmitConstInt(radix);
          this.Code.EmitInvoke(JvmOpcode.Invokestatic, owner, type.IsSigned ? "toString" : "toUnsignedString", $"({number}I)Ljava/lang/String;", 2, this.TextType);
        }

        if (upper && radix > 10) {
          this.Code.EmitStaticField(JvmOpcode.Getstatic, "java/util/Locale", "ROOT", "Ljava/util/Locale;", VType.Object(this.Pool.AddClass("java/util/Locale")));
          this.Code.EmitInvoke(JvmOpcode.Invokevirtual, TextClass, "toUpperCase", "(Ljava/util/Locale;)Ljava/lang/String;", 1, this.TextType);
        }

        if (digits > 1) {
          this.Code.EmitConstInt(digits);
          this.EmitHelperText(this._owner.EnsurePadDigitsHelper(), PadDigitsDescriptor, 2);
        }
      }

    }

  }

}
