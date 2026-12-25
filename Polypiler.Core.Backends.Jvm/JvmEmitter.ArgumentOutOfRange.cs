using Polypiler.Core.Backends.Jvm.Bytecode;
using Polypiler.Core.Backends.Jvm.ClassFile;
using Polypiler.Core.IR;

namespace Polypiler.Core.Backends.Jvm;

/// <summary>
/// The exception of an index outside a list in a module that selects it (#3086): a class of the module that extends
/// <c>IllegalArgumentException</c>, which the lists of the JDK do not throw.
/// </summary>
public static partial class JvmEmitter {

  private sealed partial class ModuleEmitter {

    /// <summary>Writes the module's own <c>ArgumentOutOfRangeException</c> where a class of the module names it, after all of them.</summary>
    private void EmitArgumentOutOfRangeClass() {
      if (this._names.ArgumentOutOfRange is not { } name)
        return;

      var parent = JvmTypeMapper.ExceptionInternalName(IrExceptionClass.ArgumentException);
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
      Constructor("(Ljava/lang/String;)V", message);
      Constructor("(Ljava/lang/String;Ljava/lang/Throwable;)V", message, VType.Object(pool.AddClass("java/lang/Throwable")));
      this.RegisterExtraClass(name, writer.ToBytes());
    }

    /// <summary>
    /// A static method that calls a method of <c>ArrayList</c> and throws the module's exception, with the message of the JDK, for
    /// an index outside. The call itself checks the index, so a good one costs nothing more.
    /// </summary>
    private string EnsureListAccessHelper(string method, string descriptor, bool takesItem, bool givesItem) {
      var name = "$list" + char.ToUpperInvariant(method[0]) + method[1..];
      if (!this._helperNames.TryAdd(name, name))
        return name;

      const string outside = "java/lang/IndexOutOfBoundsException";
      var failure = this._names.ListFailureName;
      var list = VType.Object(this._pool.AddClass(ArrayListClass));
      var item = VType.Object(this._pool.AddClass("java/lang/Object"));
      VType[] parameters = takesItem ? [VType.Int, item] : [VType.Int];
      var code = new JvmCodeBuilder(this._pool, [list, .. parameters]);
      var start = code.DefineLabel();
      var end = code.DefineLabel();
      var handler = code.DefineLabel();
      code.MarkLabel(start);
      code.EmitLoad(0, list);
      for (var index = 0; index < parameters.Length; ++index)
        code.EmitLoad((ushort)(index + 1), parameters[index]);

      code.EmitInvoke(JvmOpcode.Invokevirtual, ArrayListClass, method, descriptor, parameters.Length, givesItem ? item : null);
      code.MarkLabel(end);
      code.EmitReturn(givesItem ? JvmOpcode.Areturn : JvmOpcode.Return);

      var caught = this._pool.AddClass(outside);
      var problem = code.AllocateLocal(VType.Object(caught));
      code.AddExceptionRange(start, end, handler, caught);
      code.MarkHandler(handler, caught);
      code.EmitStore(problem, VType.Object(caught));
      code.EmitNew(failure);
      code.EmitDup();
      code.EmitLoad(problem, VType.Object(caught));
      code.EmitInvoke(JvmOpcode.Invokevirtual, "java/lang/Throwable", "getMessage", "()Ljava/lang/String;", 0, VType.Object(this._pool.AddClass("java/lang/String")));
      code.EmitInvoke(JvmOpcode.Invokespecial, failure, "<init>", "(Ljava/lang/String;)V", 1);
      code.EmitAthrow();
      this._moduleHelpers.Add(new(ClassFileWriter.AccStatic, name, ListAccessDescriptor(descriptor), code.Build()));
      return name;
    }

    private static string ListAccessDescriptor(string descriptor) => $"(L{ArrayListClass};{descriptor[1..]}";

    private sealed partial class MethodContext {

      /// <summary>Calls a method of a list of references that takes an index; its failure is of the class the module's handlers select.</summary>
      /// <param name="method">The method of <c>ArrayList</c>.</param>
      /// <param name="descriptor">Its descriptor.</param>
      /// <param name="takesItem">Whether it takes an element behind the index.</param>
      /// <param name="givesItem">Whether it gives an element.</param>
      private void EmitListAccess(string method, string descriptor, bool takesItem, bool givesItem) {
        var operands = takesItem ? 2 : 1;
        VType? result = givesItem ? VType.Object(this.Pool.AddClass("java/lang/Object")) : null;
        if (this.Names.TranslatesListFailures)
          this.Code.EmitInvoke(JvmOpcode.Invokestatic, this.Names.ModuleInternalName, this._owner.EnsureListAccessHelper(method, descriptor, takesItem, givesItem),
            ListAccessDescriptor(descriptor), operands + 1, result);
        else
          this.Code.EmitInvoke(JvmOpcode.Invokevirtual, ArrayListClass, method, descriptor, operands, result);
      }

    }

  }

}
