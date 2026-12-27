using Polypiler.Core.Backends.Jvm.Bytecode;
using Polypiler.Core.Backends.Jvm.ClassFile;

namespace Polypiler.Core.Backends.Jvm;

/// <content>
/// The texts no constant of a class file holds (#3029): the class <see cref="JvmLongTexts"/> names has a
/// <c>static final</c> field for each, which its initializer joins. The JVM runs that once, at the first use, so the
/// initializer of the module may use the texts and a loop joins nothing.
/// </content>
public static partial class JvmEmitter {

  private sealed partial class ModuleEmitter {

    /// <summary>The constant pool of a further class of the module.</summary>
    private ConstantPool NewPool() => new(this._longTexts);

    /// <summary>Writes the class of the long texts, after every body that may use one.</summary>
    private void EmitLongTextsIfNeeded() {
      if (this._longTexts.Fields.Count == 0)
        return;

      var owner = this._longTexts.Owner;
      var pool = this.NewPool();
      var writer = new ClassFileWriter(pool, this._profile.MajorVersion, owner, ClassFileWriter.AccFinal | ClassFileWriter.AccSuper | ClassFileWriter.AccSynthetic);
      var code = new JvmCodeBuilder(pool, []);
      var builderType = VType.Object(pool.AddClass(TextBuilderClass));
      var textType = VType.Object(pool.AddClass(StringClass));
      foreach (var (text, field) in this._longTexts.Fields) {
        writer.AddField(new JvmFieldDef(ClassFileWriter.AccStatic | ClassFileWriter.AccFinal, field, JvmLongTexts.Descriptor));
        code.EmitNew(TextBuilderClass);
        code.EmitDup();
        code.EmitConstInt(text.Length);
        code.EmitInvoke(JvmOpcode.Invokespecial, TextBuilderClass, "<init>", "(I)V", 1);
        foreach (var part in JvmLongTexts.Parts(text)) {
          code.EmitConstString(part);
          code.EmitInvoke(JvmOpcode.Invokevirtual, TextBuilderClass, "append", $"({JvmLongTexts.Descriptor})L{TextBuilderClass};", 1, builderType);
        }

        code.EmitInvoke(JvmOpcode.Invokevirtual, TextBuilderClass, "toString", $"(){JvmLongTexts.Descriptor}", 0, textType);
        code.EmitStaticField(JvmOpcode.Putstatic, owner, field, JvmLongTexts.Descriptor, textType);
      }

      code.EmitReturn(JvmOpcode.Return);
      writer.AddMethod(new JvmMethodDef(ClassFileWriter.AccStatic, "<clinit>", "()V", code.Build()));
      this.RegisterExtraClass(owner, writer.ToBytes());
    }

  }

}
