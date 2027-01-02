using System;
using Polypiler.Core.Backends.Jvm.Bytecode;
using Polypiler.Core.Backends.Jvm.ClassFile;
using Polypiler.Core.IR;

namespace Polypiler.Core.Backends.Jvm;

/// <summary>
/// Loops over lists of references by index. A checked one notices every change (#3077): its list is an <c>ArrayList</c>
/// that counts the writes of its elements too and tells the count, which <c>ArrayList</c> keeps to itself.
/// </summary>
public static partial class JvmEmitter {

  private sealed partial class ModuleEmitter {

    private const string ArrayListClass = "java/util/ArrayList";

    /// <summary>Writes the class of the lists that count their changes where the module's classes name it, after all of them.</summary>
    private void EmitCountedListClass() {
      if (this._names.CountedList is not { } name)
        return;

      var pool = new ConstantPool();
      var writer = new ClassFileWriter(pool, this._profile.MajorVersion, name, ClassFileWriter.AccPublic | ClassFileWriter.AccFinal | ClassFileWriter.AccSuper, ArrayListClass);
      var self = VType.Object(pool.AddClass(name));
      var item = VType.Object(pool.AddClass("java/lang/Object"));

      void Method(string method, string descriptor, VType[] parameters, Action<JvmCodeBuilder> body) {
        var code = new JvmCodeBuilder(pool, [self, .. parameters], isConstructor: method == "<init>");
        body(code);
        writer.AddMethod(new(ClassFileWriter.AccPublic, method, descriptor, code.Build()));
      }

      void Changes(JvmCodeBuilder code) {
        code.EmitLoad(0, self);
        code.EmitField(JvmOpcode.Getfield, name, "modCount", "I", VType.Int);
      }

      Method("<init>", "()V", [], code => {
        code.EmitLoad(0, self);
        code.EmitInvoke(JvmOpcode.Invokespecial, ArrayListClass, "<init>", "()V", 0);
        code.EmitReturn(JvmOpcode.Return);
      });

      if (this._sizedLists.Contains(name))
        Method("<init>", "(I)V", [VType.Int], code => {
          code.EmitLoad(0, self);
          code.EmitLoad(1, VType.Int);
          code.EmitInvoke(JvmOpcode.Invokespecial, ArrayListClass, "<init>", "(I)V", 1);
          code.EmitReturn(JvmOpcode.Return);
        });

      // The write comes first, so that one outside the list, which throws, is no change.
      Method("set", "(ILjava/lang/Object;)Ljava/lang/Object;", [VType.Int, item], code => {
        code.EmitLoad(0, self);
        code.EmitLoad(1, VType.Int);
        code.EmitLoad(2, item);
        code.EmitInvoke(JvmOpcode.Invokespecial, ArrayListClass, "set", "(ILjava/lang/Object;)Ljava/lang/Object;", 2, item);
        code.EmitLoad(0, self);
        Changes(code);
        code.EmitConstInt(1);
        code.EmitOp(JvmOpcode.Iadd, 2, VType.Int);
        code.EmitField(JvmOpcode.Putfield, name, "modCount", "I", VType.Int);
        code.EmitReturn(JvmOpcode.Areturn);
      });

      Method("changes", "()I", [], code => {
        Changes(code);
        code.EmitReturn(JvmOpcode.Ireturn);
      });

      Method("checkUnchanged", "(I)V", [VType.Int], code => {
        var modified = this._names.ChangedCollectionName;
        var same = code.DefineLabel();
        Changes(code);
        code.EmitLoad(1, VType.Int);
        code.EmitBranch(JvmOpcode.IfIcmpeq, same);
        code.EmitNew(modified);
        code.EmitDup();
        code.EmitInvoke(JvmOpcode.Invokespecial, modified, "<init>", "()V", 0);
        code.EmitAthrow();
        code.MarkLabel(same);
        code.EmitReturn(JvmOpcode.Return);
      });

      this.RegisterExtraClass(name, writer.ToBytes());
    }

    private sealed partial class MethodContext {

      /// <summary>
      /// A loop over a list of references by index, up to the size the list has at each step, without an iterator; a checked one
      /// first looks whether the list has changed since it began, before the step that would end it too.
      /// </summary>
      private void EmitForEachIndexed(IrForEachCollection loop) {
        var list = this.Names.ReferenceInternalName(loop.Collection.Type);
        var listType = this.VTypeOf(loop.Collection.Type);
        var slot = this.Code.AllocateLocal(listType);
        var index = this.Code.AllocateLocal(VType.Int);
        var changes = loop.Mode == EnumerationMode.Checked ? this.Code.AllocateLocal(VType.Int) : (ushort?)null;
        this.EmitExpr(loop.Collection);
        this.Code.EmitStore(slot, listType);
        if (changes is { } before) {
          this.Code.EmitLoad(slot, listType);
          this.Code.EmitInvoke(JvmOpcode.Invokevirtual, list, "changes", "()I", 0, VType.Int);
          this.Code.EmitStore(before, VType.Int);
        }

        this.Code.EmitConstInt(0);
        this.Code.EmitStore(index, VType.Int);
        var start = this.Code.DefineLabel();
        var next = this.Code.DefineLabel();
        var end = this.Code.DefineLabel();
        this.Code.MarkLabel(start);
        if (changes is { } expected) {
          this.Code.EmitLoad(slot, listType);
          this.Code.EmitLoad(expected, VType.Int);
          this.Code.EmitInvoke(JvmOpcode.Invokevirtual, list, "checkUnchanged", "(I)V", 1);
        }

        this.Code.EmitLoad(index, VType.Int);
        this.Code.EmitLoad(slot, listType);
        this.Code.EmitInvoke(JvmOpcode.Invokevirtual, ArrayListClass, "size", "()I", 0, VType.Int);
        this.Code.EmitBranch(JvmOpcode.IfIcmpge, end);
        this.EmitBegin(loop.Element!, () => {
          this.Code.EmitLoad(slot, listType);
          this.Code.EmitLoad(index, VType.Int);
          this.Code.EmitInvoke(JvmOpcode.Invokevirtual, ArrayListClass, "get", "(I)Ljava/lang/Object;", 1, VType.Object(this.Pool.AddClass("java/lang/Object")));
          this.EmitUnboxFromObject(loop.Element!.Type);
          if (loop.Element.Type.IsStruct)
            this._owner.EmitStructCopyCall(this.Code, loop.Element.Type.StructType!);
        });
        this._controls.Push((end, next, this._tries.Count));
        this.EmitStmt(loop.Body);
        this._controls.Pop();
        this.Code.MarkLabel(next);
        this.Code.EmitLoad(index, VType.Int);
        this.Code.EmitConstInt(1);
        this.Code.EmitOp(JvmOpcode.Iadd, 2, VType.Int);
        this.Code.EmitStore(index, VType.Int);
        this.Code.EmitGoto(start);
        this.Code.MarkLabel(end);
      }

    }

  }

}
