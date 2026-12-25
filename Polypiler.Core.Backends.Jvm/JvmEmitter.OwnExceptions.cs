using System.Collections.Generic;
using Polypiler.Core.Backends.Jvm.Bytecode;
using Polypiler.Core.Backends.Jvm.ClassFile;
using Polypiler.Core.IR;

namespace Polypiler.Core.Backends.Jvm;

/// <summary>
/// The exceptions of a module that tells apart what the JDK does not (#3086, #3094): classes of its own, and the static methods
/// that throw them where the JVM or a method of the JDK would throw another one.
/// </summary>
public static partial class JvmEmitter {

  private sealed partial class ModuleEmitter {

    private const string ThrowableClass = "java/lang/Throwable";

    /// <summary>Writes every exception of the module's own that one of its classes names, after all of them.</summary>
    private void EmitOwnExceptionClasses() {
      foreach (var (name, parent) in this._names.OwnExceptions) {
        var pool = new ConstantPool();
        var writer = new ClassFileWriter(pool, this._profile.MajorVersion, name, ClassFileWriter.AccPublic | ClassFileWriter.AccSuper, parent);
        var self = VType.Object(pool.AddClass(name));

        void Constructor(string descriptor, params VType[] parameters) {
          var code = new JvmCodeBuilder(pool, [self, .. parameters], isConstructor: true);
          code.EmitLoad(0, self);
          for (var index = 0; index < parameters.Length; ++index)
            code.EmitLoad((ushort)(index + 1), parameters[index]);

          code.EmitInvoke(JvmOpcode.Invokespecial, parent, "<init>", descriptor, parameters.Length);
          code.EmitReturn(JvmOpcode.Return);
          writer.AddMethod(new(ClassFileWriter.AccPublic, "<init>", descriptor, code.Build()));
        }

        var message = VType.Object(pool.AddClass("java/lang/String"));
        // An ArithmeticException takes no cause, so that initCause gives it one.
        Constructor("(Ljava/lang/String;)V", message);
        if (JvmTypeMapper.HasMessageAndCauseCtor(parent))
          Constructor("(Ljava/lang/String;Ljava/lang/Throwable;)V", message, VType.Object(pool.AddClass(ThrowableClass)));

        this.RegisterExtraClass(name, writer.ToBytes());
      }
    }

    /// <summary>Throws a library exception with a message, as the class this module has for it.</summary>
    private void Throw(JvmCodeBuilder code, IrClassType type, string message) {
      var name = this._names.DeclarationInternalName(type);
      code.EmitNew(name);
      code.EmitDup();
      code.EmitConstString(message);
      code.EmitInvoke(JvmOpcode.Invokespecial, name, "<init>", "(Ljava/lang/String;)V", 1);
      code.EmitAthrow();
    }

    /// <summary>Throws the exception of an index outside an array, which is that of the JDK in every module.</summary>
    private static void ThrowIndexOutOfBounds(JvmCodeBuilder code, string message) {
      const string name = "java/lang/ArrayIndexOutOfBoundsException";
      code.EmitNew(name);
      code.EmitDup();
      code.EmitConstString(message);
      code.EmitInvoke(JvmOpcode.Invokespecial, name, "<init>", "(Ljava/lang/String;)V", 1);
      code.EmitAthrow();
    }

    /// <summary>
    /// A static method that calls a method of the JDK and throws the module's exception, with the message of the JDK, where that
    /// throws its own. The call itself makes the check, so a good one costs nothing more.
    /// </summary>
    /// <param name="name">The name of the static method.</param>
    /// <param name="called">The method of the JDK.</param>
    /// <param name="caught">The class the JDK throws.</param>
    /// <param name="failure">The library exception to throw for it.</param>
    private void EnsureTranslated(string name, JdkCall called, string caught, IrClassType failure) {
      if (!this._helperNames.TryAdd(name + called.StaticDescriptor, name))
        return;

      var operands = called.Operands(this._pool);
      var code = new JvmCodeBuilder(this._pool, operands);
      var start = code.DefineLabel();
      var end = code.DefineLabel();
      var handler = code.DefineLabel();
      code.MarkLabel(start);
      ushort slot = 0;
      foreach (var operand in operands) {
        code.EmitLoad(slot, operand);
        slot += (ushort)operand.Slots;
      }

      called.Emit(code, this._pool);
      code.MarkLabel(end);
      code.EmitReturn(called.Result(this._pool) is { } result ? ReturnOf(result) : JvmOpcode.Return);

      var caughtClass = this._pool.AddClass(caught);
      var problem = code.AllocateLocal(VType.Object(caughtClass));
      var thrown = this._names.DeclarationInternalName(failure);
      code.AddExceptionRange(start, end, handler, caughtClass);
      code.MarkHandler(handler, caughtClass);
      code.EmitStore(problem, VType.Object(caughtClass));
      code.EmitNew(thrown);
      code.EmitDup();
      code.EmitLoad(problem, VType.Object(caughtClass));
      code.EmitInvoke(JvmOpcode.Invokevirtual, ThrowableClass, "getMessage", "()Ljava/lang/String;", 0, VType.Object(this._pool.AddClass("java/lang/String")));
      code.EmitInvoke(JvmOpcode.Invokespecial, thrown, "<init>", "(Ljava/lang/String;)V", 1);
      code.EmitAthrow();
      this._moduleHelpers.Add(new(ClassFileWriter.AccStatic, name, called.StaticDescriptor, code.Build()));
    }

    /// <summary>A static method that gives its argument, the divisor of an integer division, or throws the module's exception for a zero.</summary>
    /// <param name="descriptor">The descriptor of the divisor: <c>I</c>, <c>J</c> or that of <c>BigInteger</c>.</param>
    /// <param name="type">Its type.</param>
    private void EnsureDivisorHelper(string descriptor, VType type) {
      if (!this._helperNames.TryAdd(DivisorHelper + descriptor, DivisorHelper))
        return;

      var code = new JvmCodeBuilder(this._pool, [type]);
      var good = code.DefineLabel();
      code.EmitLoad(0, type);
      if (type == VType.Long) {
        code.EmitConstLong(0);
        code.EmitOp(JvmOpcode.Lcmp, 2, VType.Int);
      } else if (type != VType.Int)
        code.EmitInvoke(JvmOpcode.Invokevirtual, BigIntegerClass, "signum", "()I", 0, VType.Int);

      code.EmitBranch(JvmOpcode.Ifne, good);
      this.Throw(code, IrExceptionClass.DivideByZeroException, "/ by zero");
      code.MarkLabel(good);
      code.EmitLoad(0, type);
      code.EmitReturn(ReturnOf(type));
      this._moduleHelpers.Add(new(ClassFileWriter.AccStatic, DivisorHelper, $"({descriptor}){descriptor}", code.Build()));
    }

    private const string DivisorHelper = "$divisor";

    private static JvmOpcode ReturnOf(VType type) => type == VType.Long ? JvmOpcode.Lreturn : type == VType.Int ? JvmOpcode.Ireturn : JvmOpcode.Areturn;

    /// <summary>A call of a method of the JDK that may throw, over integers and references.</summary>
    /// <param name="Opcode"><c>invokestatic</c> or <c>invokevirtual</c>.</param>
    /// <param name="Owner">The class of the method.</param>
    /// <param name="Method">Its name.</param>
    /// <param name="Descriptor">Its descriptor.</param>
    private sealed record JdkCall(JvmOpcode Opcode, string Owner, string Method, string Descriptor) {

      /// <summary>The descriptor of a static method that takes the same operands, the object of a virtual one first.</summary>
      public string StaticDescriptor => this.Opcode == JvmOpcode.Invokestatic ? this.Descriptor : $"(L{this.Owner};{this.Descriptor[1..]}";

      /// <summary>The types the call takes from the stack, those of classes in a constant pool: a declared class and a lambda have their own.</summary>
      public VType[] Operands(ConstantPool pool) {
        var types = new List<VType>();
        var text = this.StaticDescriptor;
        for (var start = 1; text[start] != ')';) {
          var end = text[start] == 'L' ? text.IndexOf(';', start) + 1 : start + 1;
          types.Add(TypeOf(pool, text[start..end]));
          start = end;
        }

        return [.. types];
      }

      /// <summary>The type the call leaves on the stack, or <see langword="null"/>.</summary>
      public VType? Result(ConstantPool pool) => this.Descriptor[(this.Descriptor.IndexOf(')') + 1)..] is var result && result == "V" ? null : TypeOf(pool, result);

      public void Emit(JvmCodeBuilder code, ConstantPool pool)
        => code.EmitInvoke(this.Opcode, this.Owner, this.Method, this.Descriptor, this.Operands(pool).Length - (this.Opcode == JvmOpcode.Invokestatic ? 0 : 1), this.Result(pool));

      private static VType TypeOf(ConstantPool pool, string descriptor) => descriptor[0] switch {
        'L' => VType.Object(pool.AddClass(descriptor[1..^1])),
        'J' => VType.Long,
        _ => VType.Int
      };

    }

    /// <summary>Calls a method of the JDK whose failure is of the class the module's handlers tell apart.</summary>
    private void EmitTranslated(JvmCodeBuilder code, ConstantPool pool, string name, JdkCall called, string caught, IrClassType failure) {
      if (!this._names.HasOwn(failure)) {
        called.Emit(code, pool);
        return;
      }

      this.EnsureTranslated(name, called, caught, failure);
      code.EmitInvoke(JvmOpcode.Invokestatic, this._internalClassName, name, called.StaticDescriptor, called.Operands(pool).Length, called.Result(pool));
    }

    /// <summary>Calls a method of the JDK that throws an <c>ArithmeticException</c> where its result is no value of its type.</summary>
    private void EmitExact(JvmCodeBuilder code, ConstantPool pool, JdkCall called)
      => this.EmitTranslated(code, pool, "$" + called.Method, called, JvmTypeMapper.ExceptionInternalName(IrExceptionClass.ArithmeticException), IrExceptionClass.OverflowException);

    private sealed partial class MethodContext {

      /// <summary>Calls a method of a list of references that takes an index.</summary>
      /// <param name="method">The method of <c>ArrayList</c>.</param>
      /// <param name="descriptor">Its descriptor.</param>
      private void EmitListAccess(string method, string descriptor)
        => this._owner.EmitTranslated(this.Code, this.Pool, "$list" + char.ToUpperInvariant(method[0]) + method[1..], new(JvmOpcode.Invokevirtual, ArrayListClass, method, descriptor),
          "java/lang/IndexOutOfBoundsException", IrExceptionClass.ArgumentOutOfRangeException);

      /// <summary>Calls a method of <c>Math</c> that throws where its result is no value of its type.</summary>
      private void EmitExactMath(string method, string descriptor) => this.EmitExact(new(JvmOpcode.Invokestatic, "java/lang/Math", method, descriptor));

      private void EmitExact(JdkCall called) => this._owner.EmitExact(this.Code, this.Pool, called);

      /// <summary>
      /// Puts the divisor of an integer division on the stack, checked where a handler tells a division by zero from another
      /// failure: the exception of <c>idiv</c> does not say which it is. A constant other than zero needs no check.
      /// </summary>
      private void EmitDivisor(IrExpr divisor) {
        this.EmitExpr(divisor);
        if (divisor is IrConst { Value: not 0 } or IrBigConst { Value.IsZero: false } || !this.Names.HasOwn(IrExceptionClass.DivideByZeroException))
          return;

        var type = divisor.Type.IsBigInt ? this.BigIntegerType : divisor.Type.Integral.IsLong ? VType.Long : VType.Int;
        var descriptor = divisor.Type.IsBigInt ? BigIntegerDescriptor : type == VType.Long ? "J" : "I";
        this._owner.EnsureDivisorHelper(descriptor, divisor.Type.IsBigInt ? VType.Object(this._owner._pool.AddClass(BigIntegerClass)) : type);
        this.Code.EmitInvoke(JvmOpcode.Invokestatic, this.Names.ModuleInternalName, DivisorHelper, $"({descriptor}){descriptor}", 1, type);
      }

      private void EmitThrow(IrClassType type, string message) => this._owner.Throw(this.Code, type, message);

    }

  }

}
