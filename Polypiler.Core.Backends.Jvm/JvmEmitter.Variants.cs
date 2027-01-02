using System.Collections.Generic;
using Polypiler.Core.Backends.Jvm.Bytecode;
using Polypiler.Core.Backends.Jvm.ClassFile;
using Polypiler.Core.IR;

namespace Polypiler.Core.Backends.Jvm;

public static partial class JvmEmitter {

  // The dynamic type of the IR (#4881) is java.lang.Object: a value is the box of its number, its text, array, map, function or
  // object itself, and null where nothing was given to it. The class <Module>$Variant holds the kinds Java has no class of its
  // own for - a value known to be missing, JavaScript's undefined, an unsigned long, a currency, a date, a decimal - and a
  // reference that names nothing, which keeps its kind; its static methods tell the kind of a value and take its payload out.
  private sealed partial class ModuleEmitter {

    private const string VariantTagField = "tag";
    private const string VariantValueField = "value";
    private const string VariantObjectDescriptor = "L" + JvmTypeMapper.ObjectClass + ";";

    /// <summary>The kinds with a payload whose values are boxes of Java's, which hold a value in any case.</summary>
    private static bool IsJavaBox(IrVariantTag tag)
      => tag is IrVariantTag.I16 or IrVariantTag.I32 or IrVariantTag.I64 or IrVariantTag.F32 or IrVariantTag.F64 or IrVariantTag.Bool or IrVariantTag.U8;

    /// <summary>The kinds Java has no class of its own for, which an object of the module's class holds.</summary>
    private static bool IsHeld(IrVariantTag tag)
      => tag is IrVariantTag.U64 or IrVariantTag.Currency or IrVariantTag.Date or IrVariantTag.Decimal;

    /// <summary>The name of the constant of the module's class for a missing value: <c>NULL</c>, <c>UNDEFINED</c>.</summary>
    private static string MissingName(IrVariantTag tag) => tag.ToString().ToUpperInvariant();

    /// <summary>The kinds a class of Java or of the module tells, the frequent ones first. An interface of functions that no function has is not written, so it is not asked for.</summary>
    private IEnumerable<(string Class, IrVariantTag Tag)> VariantClasses() {
      yield return ("java/lang/String", IrVariantTag.String);
      foreach (var tag in new[] { IrVariantTag.F64, IrVariantTag.I32, IrVariantTag.Bool, IrVariantTag.I64, IrVariantTag.I16, IrVariantTag.U8, IrVariantTag.F32 })
        yield return (JvmTypeMapper.BoxInfo(IrVariants.PayloadType(tag)!).BoxInternalName, tag);
      foreach (var tag in new[] { IrVariantTag.Sequence, IrVariantTag.Map, IrVariantTag.BigInt })
        yield return (this._names.ReferenceInternalName(IrVariants.PayloadType(tag)!), tag);

      var function = this._names.ReferenceInternalName(IrVariants.PayloadType(IrVariantTag.Function)!);
      if (this._extraClasses.ContainsKey(function + ".class"))
        yield return (function, IrVariantTag.Function);
    }

    /// <summary>
    /// The class of the values Java has no class for, where the module uses it: the fields <c>tag</c> and <c>value</c>, the two
    /// missing values, and the static methods <c>of</c>, <c>orNone</c>, <c>tagOf</c>, <c>payload</c> and <c>payloadOf</c>.
    /// </summary>
    private void EmitVariantClass() {
      if (this._names.Variant is not { } name)
        return;

      const ushort publicStatic = ClassFileWriter.AccPublic | ClassFileWriter.AccStatic;
      var pool = this.NewPool();
      var writer = new ClassFileWriter(pool, this._profile.MajorVersion, name, ClassFileWriter.AccPublic | ClassFileWriter.AccFinal | ClassFileWriter.AccSuper);
      var self = VType.Object(pool.AddClass(name));
      var any = VType.Object(pool.AddClass(JvmTypeMapper.ObjectClass));
      var descriptor = $"L{name};";
      writer.AddField(new JvmFieldDef(ClassFileWriter.AccPublic | ClassFileWriter.AccFinal, VariantTagField, "I"));
      writer.AddField(new JvmFieldDef(ClassFileWriter.AccPublic | ClassFileWriter.AccFinal, VariantValueField, VariantObjectDescriptor));
      IrVariantTag[] missing = [IrVariantTag.Null, IrVariantTag.Undefined];
      foreach (var tag in missing)
        writer.AddField(new JvmFieldDef(publicStatic | ClassFileWriter.AccFinal, MissingName(tag), descriptor));

      var constructor = new JvmCodeBuilder(pool, [self, any, VType.Int], isConstructor: true);
      constructor.EmitLoad(0, self);
      constructor.EmitInvoke(JvmOpcode.Invokespecial, JvmTypeMapper.ObjectClass, "<init>", "()V", 0);
      constructor.EmitLoad(0, self);
      constructor.EmitLoad(1, any);
      constructor.EmitField(JvmOpcode.Putfield, name, VariantValueField, VariantObjectDescriptor, any);
      constructor.EmitLoad(0, self);
      constructor.EmitLoad(2, VType.Int);
      constructor.EmitField(JvmOpcode.Putfield, name, VariantTagField, "I", VType.Int);
      constructor.EmitReturn(JvmOpcode.Return);
      writer.AddMethod(new JvmMethodDef(ClassFileWriter.AccPrivate, "<init>", $"({VariantObjectDescriptor}I)V", constructor.Build()));

      var constants = new JvmCodeBuilder(pool, []);
      foreach (var tag in missing) {
        constants.EmitNew(name);
        constants.EmitDup();
        constants.EmitNull();
        constants.EmitConstInt((int)tag);
        constants.EmitInvoke(JvmOpcode.Invokespecial, name, "<init>", $"({VariantObjectDescriptor}I)V", 2);
        constants.EmitStaticField(JvmOpcode.Putstatic, name, MissingName(tag), descriptor, self);
      }

      constants.EmitReturn(JvmOpcode.Return);
      writer.AddMethod(new JvmMethodDef(ClassFileWriter.AccStatic, "<clinit>", "()V", constants.Build()));

      // static Object of(Object value, int tag) { return new Variant(value, tag); }
      var of = new JvmCodeBuilder(pool, [any, VType.Int]);
      of.EmitNew(name);
      of.EmitDup();
      of.EmitLoad(0, any);
      of.EmitLoad(1, VType.Int);
      of.EmitInvoke(JvmOpcode.Invokespecial, name, "<init>", $"({VariantObjectDescriptor}I)V", 2);
      of.EmitReturn(JvmOpcode.Areturn);
      writer.AddMethod(new JvmMethodDef(publicStatic, "of", $"({VariantObjectDescriptor}I){VariantObjectDescriptor}", of.Build()));

      // static Object orNone(Object value, int tag) { return value != null ? value : of(value, tag); }
      var orNone = new JvmCodeBuilder(pool, [any, VType.Int]);
      var none = orNone.DefineLabel();
      orNone.EmitLoad(0, any);
      orNone.EmitBranch(JvmOpcode.Ifnull, none);
      orNone.EmitLoad(0, any);
      orNone.EmitReturn(JvmOpcode.Areturn);
      orNone.MarkLabel(none);
      orNone.EmitLoad(0, any);
      orNone.EmitLoad(1, VType.Int);
      orNone.EmitInvoke(JvmOpcode.Invokestatic, name, "of", $"({VariantObjectDescriptor}I){VariantObjectDescriptor}", 2, any);
      orNone.EmitReturn(JvmOpcode.Areturn);
      writer.AddMethod(new JvmMethodDef(publicStatic, "orNone", $"({VariantObjectDescriptor}I){VariantObjectDescriptor}", orNone.Build()));

      writer.AddMethod(new JvmMethodDef(publicStatic, "tagOf", $"({VariantObjectDescriptor})I", this.VariantTagCode(pool, name, self, any)));

      // static Object payload(Object held) { return held instanceof Variant ? ((Variant)held).value : held; }
      var payload = new JvmCodeBuilder(pool, [any]);
      var itself = payload.DefineLabel();
      payload.EmitLoad(0, any);
      payload.EmitInstanceOf(name);
      payload.EmitBranch(JvmOpcode.Ifeq, itself);
      payload.EmitLoad(0, any);
      payload.EmitCheckCast(name);
      payload.EmitField(JvmOpcode.Getfield, name, VariantValueField, VariantObjectDescriptor, any);
      payload.EmitReturn(JvmOpcode.Areturn);
      payload.MarkLabel(itself);
      payload.EmitLoad(0, any);
      payload.EmitReturn(JvmOpcode.Areturn);
      writer.AddMethod(new JvmMethodDef(publicStatic, "payload", $"({VariantObjectDescriptor}){VariantObjectDescriptor}", payload.Build()));

      // static Object payloadOf(Object held, int tag) { if (tagOf(held) != tag) throw new ClassCastException(…); return payload(held); }
      var checkedPayload = new JvmCodeBuilder(pool, [any, VType.Int]);
      var other = checkedPayload.DefineLabel();
      checkedPayload.EmitLoad(0, any);
      checkedPayload.EmitInvoke(JvmOpcode.Invokestatic, name, "tagOf", $"({VariantObjectDescriptor})I", 1, VType.Int);
      checkedPayload.EmitLoad(1, VType.Int);
      checkedPayload.EmitBranch(JvmOpcode.IfIcmpne, other);
      checkedPayload.EmitLoad(0, any);
      checkedPayload.EmitInvoke(JvmOpcode.Invokestatic, name, "payload", $"({VariantObjectDescriptor}){VariantObjectDescriptor}", 1, any);
      checkedPayload.EmitReturn(JvmOpcode.Areturn);
      checkedPayload.MarkLabel(other);
      var failure = this._names.DeclarationInternalName(IrExceptionClass.InvalidCastException);
      checkedPayload.EmitNew(failure);
      checkedPayload.EmitDup();
      checkedPayload.EmitConstString(IrExceptionClass.DefaultMessage(IrExceptionClass.InvalidCastException));
      checkedPayload.EmitInvoke(JvmOpcode.Invokespecial, failure, "<init>", "(Ljava/lang/String;)V", 1);
      checkedPayload.EmitAthrow();
      writer.AddMethod(new JvmMethodDef(publicStatic, "payloadOf", $"({VariantObjectDescriptor}I){VariantObjectDescriptor}", checkedPayload.Build()));
      this.RegisterExtraClass(name, writer.ToBytes());
    }

    /// <summary>The code of <c>static int tagOf(Object)</c>: nothing, one class after the other, the kind an object of the module's class carries, else an object.</summary>
    private JvmMethodCode VariantTagCode(ConstantPool pool, string name, VType self, VType any) {
      var code = new JvmCodeBuilder(pool, [any]);
      void Unless(JvmOpcode differs, JvmLabel next, IrVariantTag tag) {
        code.EmitBranch(differs, next);
        code.EmitConstInt((int)tag);
        code.EmitReturn(JvmOpcode.Ireturn);
        code.MarkLabel(next);
      }

      code.EmitLoad(0, any);
      Unless(JvmOpcode.Ifnonnull, code.DefineLabel(), IrVariantTag.Empty);
      foreach (var (type, tag) in this.VariantClasses()) {
        code.EmitLoad(0, any);
        code.EmitInstanceOf(type);
        Unless(JvmOpcode.Ifeq, code.DefineLabel(), tag);
      }

      var isObject = code.DefineLabel();
      code.EmitLoad(0, any);
      code.EmitInstanceOf(name);
      code.EmitBranch(JvmOpcode.Ifeq, isObject);
      code.EmitLoad(0, any);
      code.EmitCheckCast(name);
      code.EmitField(JvmOpcode.Getfield, name, VariantTagField, "I", VType.Int);
      code.EmitReturn(JvmOpcode.Ireturn);
      code.MarkLabel(isObject);
      code.EmitConstInt((int)IrVariantTag.Object);
      code.EmitReturn(JvmOpcode.Ireturn);
      return code.Build();
    }

    private sealed partial class MethodContext {

      /// <summary>The nodes of the dynamic type: a value of it, its kind, its payload.</summary>
      private void EmitVariant(IrExpr expression) {
        var any = this.VTypeOf(IrType.Variant);
        switch (expression) {
          case IrVariantOf { Value: { } payload } made:
            this.EmitExpr(payload);
            this.EmitBox(payload.Type);
            if (IsHeld(made.Tag))
              this.EmitVariantCall("of", made.Tag, any);
            else if (!IsJavaBox(made.Tag) && !IsNeverNull(payload))
              this.EmitVariantCall("orNone", made.Tag, any);
            this.Code.CoerceStackTop(any);
            break;
          case IrVariantOf { Tag: IrVariantTag.Empty }:
            this.Code.EmitNull();
            this.Code.CoerceStackTop(any);
            break;
          case IrVariantOf missing: {
            var name = this.Names.VariantClass();
            this.Code.EmitStaticField(JvmOpcode.Getstatic, name, MissingName(missing.Tag), $"L{name};", any);
            break;
          }
          case IrVariantTagOf tag:
            this.EmitExpr(tag.Value);
            this.Code.EmitInvoke(JvmOpcode.Invokestatic, this.Names.VariantClass(), "tagOf", $"({VariantObjectDescriptor})I", 1, VType.Int);
            break;
          default: {
            var read = (IrVariantValue)expression;
            this.EmitExpr(read.Value);
            if (!read.IsTested)
              this.EmitVariantCall("payloadOf", read.Tag, any);
            else if (!IsJavaBox(read.Tag))
              this.Code.EmitInvoke(JvmOpcode.Invokestatic, this.Names.VariantClass(), "payload", $"({VariantObjectDescriptor}){VariantObjectDescriptor}", 1, any);
            this.EmitUnboxFromObject(read.Type);
            break;
          }
        }
      }

      /// <summary>Calls a method of the module's class with the value on the stack and a kind.</summary>
      private void EmitVariantCall(string method, IrVariantTag tag, VType any) {
        this.Code.EmitConstInt((int)tag);
        this.Code.EmitInvoke(JvmOpcode.Invokestatic, this.Names.VariantClass(), method, $"({VariantObjectDescriptor}I){VariantObjectDescriptor}", 2, any);
      }

      /// <summary>Whether a payload is a reference that names something, whatever the program does: a constant, or what is made in place.</summary>
      private static bool IsNeverNull(IrExpr payload)
        => payload.Type.IsBigInt || payload is IrStrConst or IrNew or IrNewArray or IrLambda or IrFunctionRef or IrIntrinsic { Op: IrIntrinsicOp.ArrayOf } or IrCollection { Op: IrCollectionOp.MapNew };

    }

  }

}
