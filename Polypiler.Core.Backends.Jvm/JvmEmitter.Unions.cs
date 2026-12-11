using System.Collections.Generic;
using System.Linq;
using Polypiler.Core.Backends.Jvm.Bytecode;
using Polypiler.Core.Backends.Jvm.ClassFile;
using Polypiler.Core.IR;

namespace Polypiler.Core.Backends.Jvm;

public static partial class JvmEmitter {

  /// <summary>The first class-file version with records and sealed classes (Java 17): from it a union is a sealed interface of records.</summary>
  public const ushort SealedRecordsVersion = 61;

  /// <summary>
  /// Whether two values of a member can be compared as the IR compares a union: a number or truth value
  /// (a float as IEEE 754 does), a string by its characters, an object by its identity, an optional of a
  /// string, an object or a number other than a float. A struct is compared field by field, which every
  /// backend refuses for a union, and an optional float would be compared by <c>Double.equals</c>, for
  /// which a NaN equals a NaN.
  /// </summary>
  internal static bool IsComparableMember(IrType member) => member switch {
    { IsOptional: true, Underlying: { } held } => held.IsString || held.IsObject || (JvmTypeMapper.IsJvmPrimitive(held) && !held.Integral.IsFloat),
    { IsString: true } or { IsObject: true } => true,
    _ => JvmTypeMapper.IsJvmPrimitive(member)
  };

  private sealed partial class ModuleEmitter {

    /// <summary>
    /// The classes of every union the module uses. From class file 61 a union is a sealed interface
    /// with the abstract method <c>int tag()</c> whose <c>PermittedSubclasses</c> are one record per
    /// member; before, an abstract class with the same method and one final subclass per member. Each
    /// member holds its payload in the field <c>value</c>, read through <c>value()</c>.
    /// </summary>
    private void EmitUnionClasses() {
      foreach (var (union, internalName) in this._names.Unions) {
        var pool = new ConstantPool();
        var members = Enumerable.Range(0, union.Members.Count).Select(member => this._names.UnionMemberInternalName(union, member)).ToList();
        var sealedRecords = this._profile.MajorVersion >= SealedRecordsVersion;
        ClassFileWriter writer;
        if (sealedRecords) {
          writer = new ClassFileWriter(pool, this._profile.MajorVersion, internalName, ClassFileWriter.AccPublic | ClassFileWriter.AccInterface | ClassFileWriter.AccAbstract);
          writer.AddPermittedSubclasses(members);
        } else {
          writer = new ClassFileWriter(pool, this._profile.MajorVersion, internalName, ClassFileWriter.AccPublic | ClassFileWriter.AccAbstract | ClassFileWriter.AccSuper);
          var thisType = VType.Object(pool.AddClass(internalName));
          var constructor = new JvmCodeBuilder(pool, [thisType], isConstructor: true);
          constructor.EmitLoad(0, thisType);
          constructor.EmitInvoke(JvmOpcode.Invokespecial, "java/lang/Object", "<init>", "()V", 0);
          constructor.EmitReturn(JvmOpcode.Return);
          writer.AddMethod(new JvmMethodDef(ClassFileWriter.AccProtected, "<init>", "()V", constructor.Build()));
        }

        writer.AddMethod(new JvmMethodDef(ClassFileWriter.AccPublic | ClassFileWriter.AccAbstract, "tag", "()I", null));
        this.RegisterExtraClass(internalName, writer.ToBytes());
        for (var member = 0; member < members.Count; ++member)
          this.EmitUnionMember(internalName, members[member], union.Members[member], member, sealedRecords);
      }
    }

    /// <summary>
    /// The class of a member of a union: a final class with a private final field <c>value</c>, its
    /// constructor, <c>value()</c> and <c>tag()</c>; from class file 61 a record of the one component
    /// <c>value</c>, which also has <c>equals</c>, <c>hashCode</c> and <c>toString</c>.
    /// </summary>
    private void EmitUnionMember(string unionName, string internalName, IrType type, int tag, bool record) {
      var pool = new ConstantPool();
      var superName = record ? "java/lang/Record" : unionName;
      var writer = new ClassFileWriter(pool, this._profile.MajorVersion, internalName, ClassFileWriter.AccPublic | ClassFileWriter.AccFinal | ClassFileWriter.AccSuper,
        superName, record ? [unionName] : null);
      var descriptor = this._names.Descriptor(type);
      var valueType = this._names.VerificationType(type, pool);
      var thisType = VType.Object(pool.AddClass(internalName));
      writer.AddField(new JvmFieldDef(ClassFileWriter.AccPrivate | ClassFileWriter.AccFinal, "value", descriptor));

      var constructor = new JvmCodeBuilder(pool, [thisType, valueType], isConstructor: true);
      constructor.EmitLoad(0, thisType);
      constructor.EmitInvoke(JvmOpcode.Invokespecial, superName, "<init>", "()V", 0);
      constructor.EmitLoad(0, thisType);
      constructor.EmitLoad(1, valueType);
      constructor.EmitField(JvmOpcode.Putfield, internalName, "value", descriptor, valueType);
      constructor.EmitReturn(JvmOpcode.Return);
      writer.AddMethod(new JvmMethodDef(ClassFileWriter.AccPublic, "<init>", $"({descriptor})V", constructor.Build()));

      var read = new JvmCodeBuilder(pool, [thisType]);
      read.EmitLoad(0, thisType);
      read.EmitField(JvmOpcode.Getfield, internalName, "value", descriptor, valueType);
      read.EmitReturn(JvmTypeMapper.ReturnOpcode(type));
      writer.AddMethod(new JvmMethodDef(ClassFileWriter.AccPublic, "value", $"(){descriptor}", read.Build()));

      var tagCode = new JvmCodeBuilder(pool, [thisType]);
      tagCode.EmitConstInt(tag);
      tagCode.EmitReturn(JvmOpcode.Ireturn);
      writer.AddMethod(new JvmMethodDef(ClassFileWriter.AccPublic, "tag", "()I", tagCode.Build()));

      if (record) {
        this.EmitRecordMethods(writer, pool, internalName, type, descriptor, valueType, thisType);
        writer.AddRecordComponents([("value", descriptor)]);
      }

      this.RegisterExtraClass(internalName, writer.ToBytes());
    }

    /// <summary>
    /// The methods a record has to have, which <c>java.lang.Record</c> declares abstract: <c>equals</c>
    /// of another record of the class whose boxed values <c>Objects.equals</c> finds equal,
    /// <c>hashCode</c> of the boxed value and <c>toString</c> as <c>Name[value=v]</c>.
    /// </summary>
    private void EmitRecordMethods(ClassFileWriter writer, ConstantPool pool, string internalName, IrType type, string descriptor, VType valueType, VType thisType) {
      var objectType = VType.Object(pool.AddClass("java/lang/Object"));
      void Boxed(JvmCodeBuilder code) {
        code.EmitField(JvmOpcode.Getfield, internalName, "value", descriptor, valueType);
        if (!JvmTypeMapper.IsJvmPrimitive(type))
          return;

        var (box, _) = JvmTypeMapper.BoxInfo(type);
        code.EmitInvoke(JvmOpcode.Invokestatic, box, "valueOf", $"({descriptor})L{box};", 1, VType.Object(pool.AddClass(box)));
      }

      var equals = new JvmCodeBuilder(pool, [thisType, objectType]);
      var different = equals.DefineLabel();
      equals.EmitLoad(1, objectType);
      equals.EmitInstanceOf(internalName);
      equals.EmitBranch(JvmOpcode.Ifeq, different);
      equals.EmitLoad(0, thisType);
      Boxed(equals);
      equals.EmitLoad(1, objectType);
      equals.EmitCheckCast(internalName);
      Boxed(equals);
      equals.EmitInvoke(JvmOpcode.Invokestatic, "java/util/Objects", "equals", "(Ljava/lang/Object;Ljava/lang/Object;)Z", 2, VType.Int);
      equals.EmitReturn(JvmOpcode.Ireturn);
      equals.MarkLabel(different);
      equals.EmitConstInt(0);
      equals.EmitReturn(JvmOpcode.Ireturn);
      writer.AddMethod(new JvmMethodDef(ClassFileWriter.AccPublic | ClassFileWriter.AccFinal, "equals", "(Ljava/lang/Object;)Z", equals.Build()));

      var hash = new JvmCodeBuilder(pool, [thisType]);
      hash.EmitLoad(0, thisType);
      Boxed(hash);
      hash.EmitInvoke(JvmOpcode.Invokestatic, "java/util/Objects", "hashCode", "(Ljava/lang/Object;)I", 1, VType.Int);
      hash.EmitReturn(JvmOpcode.Ireturn);
      writer.AddMethod(new JvmMethodDef(ClassFileWriter.AccPublic | ClassFileWriter.AccFinal, "hashCode", "()I", hash.Build()));

      var stringType = VType.Object(pool.AddClass("java/lang/String"));
      var text = new JvmCodeBuilder(pool, [thisType]);
      text.EmitConstString(internalName[(internalName.LastIndexOf('$') + 1)..] + "[value=");
      text.EmitLoad(0, thisType);
      Boxed(text);
      text.EmitInvoke(JvmOpcode.Invokestatic, "java/lang/String", "valueOf", "(Ljava/lang/Object;)Ljava/lang/String;", 1, stringType);
      text.EmitInvoke(JvmOpcode.Invokevirtual, "java/lang/String", "concat", "(Ljava/lang/String;)Ljava/lang/String;", 1, stringType);
      text.EmitConstString("]");
      text.EmitInvoke(JvmOpcode.Invokevirtual, "java/lang/String", "concat", "(Ljava/lang/String;)Ljava/lang/String;", 1, stringType);
      text.EmitReturn(JvmOpcode.Areturn);
      writer.AddMethod(new JvmMethodDef(ClassFileWriter.AccPublic | ClassFileWriter.AccFinal, "toString", "()Ljava/lang/String;", text.Build()));
    }

    /// <summary>
    /// The static helper of the module class that compares two values of a union as the IR does: equal
    /// tags, then the payloads of the member the tag names as <c>==</c> compares that member's type.
    /// </summary>
    private string UnionEquality(IrUnionType union) {
      var unionName = this._names.UnionInternalName(union);
      var name = "$eq$" + unionName[(this._internalClassName.Length + 1)..];
      if (!this._helperNames.TryAdd(name, name))
        return name;

      var sealedRecords = this._profile.MajorVersion >= SealedRecordsVersion;
      var unionType = VType.Object(this._pool.AddClass(unionName));
      var code = new JvmCodeBuilder(this._pool, [unionType, unionType]);
      var different = code.DefineLabel();
      void Tag(ushort slot) {
        code.EmitLoad(slot, unionType);
        if (sealedRecords)
          code.EmitInvokeInterface(unionName, "tag", "()I", 0, 0, VType.Int);
        else
          code.EmitInvoke(JvmOpcode.Invokevirtual, unionName, "tag", "()I", 0, VType.Int);
      }

      Tag(0);
      Tag(1);
      code.EmitBranch(JvmOpcode.IfIcmpne, different);
      for (var member = 0; member < union.Members.Count; ++member) {
        var type = union.Members[member];
        var memberName = this._names.UnionMemberInternalName(union, member);
        var next = code.DefineLabel();
        Tag(0);
        code.EmitConstInt(member);
        code.EmitBranch(JvmOpcode.IfIcmpne, next);
        foreach (var slot in new ushort[] { 0, 1 }) {
          code.EmitLoad(slot, unionType);
          code.EmitCheckCast(memberName);
          code.EmitInvoke(JvmOpcode.Invokevirtual, memberName, "value", $"(){this._names.Descriptor(type)}", 0, this._names.VerificationType(type, this._pool));
        }

        BranchUnlessEqual(code, type, different);
        code.EmitConstInt(1);
        code.EmitReturn(JvmOpcode.Ireturn);
        code.MarkLabel(next);
      }

      code.MarkLabel(different);
      code.EmitConstInt(0);
      code.EmitReturn(JvmOpcode.Ireturn);
      this._moduleHelpers.Add(new JvmMethodDef(ClassFileWriter.AccStatic, name, $"(L{unionName};L{unionName};)Z", code.Build()));
      return name;
    }

    /// <summary>Compares the two payloads on the stack as the IR compares the member's type and branches when they differ.</summary>
    private static void BranchUnlessEqual(JvmCodeBuilder code, IrType type, JvmLabel different) {
      if (type.IsObject || (type.IsOptional && type.Underlying!.IsObject)) {
        code.EmitBranch(JvmOpcode.IfAcmpne, different);
        return;
      }

      if (!JvmTypeMapper.IsJvmPrimitive(type)) {
        code.EmitInvoke(JvmOpcode.Invokestatic, "java/util/Objects", "equals", "(Ljava/lang/Object;Ljava/lang/Object;)Z", 2, VType.Int);
        code.EmitBranch(JvmOpcode.Ifeq, different);
        return;
      }

      var integral = type.Integral;
      if (integral.Representation == IrType.F32 || integral.Representation == IrType.F64 || integral.IsLong) {
        // dcmpl and fcmpl give -1 for a NaN, so a NaN differs from everything, itself included.
        code.EmitOp(integral.Representation == IrType.F32 ? JvmOpcode.Fcmpl : integral.Representation == IrType.F64 ? JvmOpcode.Dcmpl : JvmOpcode.Lcmp, 2, VType.Int);
        code.EmitBranch(JvmOpcode.Ifne, different);
        return;
      }

      code.EmitBranch(JvmOpcode.IfIcmpne, different);
    }

    private sealed partial class MethodContext {

      /// <summary>
      /// The nodes of the closed unions: a value is a new object of the member's class, its tag
      /// <c>tag()</c>, its payload <c>value()</c> after a <c>checkcast</c> to the member's class, which
      /// throws <c>ClassCastException</c> for another member as the IR traps with <c>InvalidCast</c>.
      /// </summary>
      private void EmitUnion(IrExpr expression) {
        switch (expression) {
          case IrUnionOf made: {
            var union = made.Union.UnionType!;
            var memberName = this.Names.UnionMemberInternalName(union, made.Member);
            var type = union.Members[made.Member];
            var slots = this.EvaluateToTempLocals([made.Value]);
            this.Code.EmitNew(memberName);
            this.Code.EmitDup();
            this.Code.EmitLoad(slots[0].Slot, slots[0].Type);
            if (type.StructType is { } structure)
              this._owner.EmitStructCopyCall(this.Code, structure);

            this.Code.EmitInvoke(JvmOpcode.Invokespecial, memberName, "<init>", $"({this.Names.Descriptor(type)})V", 1);
            this.Code.CoerceStackTop(this.VTypeOf(made.Type));
            break;
          }
          case IrUnionTagOf tag: {
            var unionName = this.Names.UnionInternalName(tag.Value.Type.UnionType!);
            this.EmitExpr(tag.Value);
            if (this._owner._profile.MajorVersion >= SealedRecordsVersion)
              this.Code.EmitInvokeInterface(unionName, "tag", "()I", 0, 0, VType.Int);
            else
              this.Code.EmitInvoke(JvmOpcode.Invokevirtual, unionName, "tag", "()I", 0, VType.Int);
            break;
          }
          default: {
            var read = (IrUnionValue)expression;
            var union = read.Value.Type.UnionType!;
            var memberName = this.Names.UnionMemberInternalName(union, read.Member);
            var type = union.Members[read.Member];
            this.EmitExpr(read.Value);
            this.Code.EmitCheckCast(memberName);
            this.Code.EmitInvoke(JvmOpcode.Invokevirtual, memberName, "value", $"(){this.Names.Descriptor(type)}", 0, this.VTypeOf(type));
            if (type.Integral.Representation == IrType.U8) {
              this.Code.EmitConstInt(0xFF);
              this.Code.EmitOp(JvmOpcode.Iand, 2, VType.Int);
            } else if (type.StructType is { } structure) {
              this._owner.EmitStructCopyCall(this.Code, structure);
            }

            break;
          }
        }
      }

      /// <summary><c>==</c> and <c>!=</c> of two unions: the module's helper of the union, negated for <c>!=</c>.</summary>
      private void EmitUnionEquality(IrBinary binary) {
        var union = binary.Left.Type.UnionType!;
        var unionName = this.Names.UnionInternalName(union);
        var helper = this._owner.UnionEquality(union);
        this.EmitExpr(binary.Left);
        this.EmitExpr(binary.Right);
        this.Code.EmitInvoke(JvmOpcode.Invokestatic, this._owner._internalClassName, helper, $"(L{unionName};L{unionName};)Z", 2, VType.Int);
        if (binary.Op == IrBinaryOp.NotEqual) {
          this.Code.EmitConstInt(1);
          this.Code.EmitOp(JvmOpcode.Ixor, 2, VType.Int);
        }
      }

    }

  }

}
