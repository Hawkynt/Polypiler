using Polypiler.Core.Backends.Jvm.Bytecode;
using Polypiler.Core.Backends.Jvm.ClassFile;

namespace Polypiler.Core.Backends.Jvm;

/// <summary>
/// Maps and sets in the order of .NET's slots (#3076). The entries stay where they are: a removed one waits, the last one
/// first, for the next key, and a cleared table begins again at its first entry. A loop walks the entries and skips the
/// empty ones.
/// </summary>
public static partial class JvmEmitter {

  private sealed partial class LinkedTableClass {

    /// <summary>The class of a slot: a key, its value, the slot behind it, the one freed before it and whether it is empty.</summary>
    /// <param name="profile">The profile, which gives the version of the class file.</param>
    /// <param name="name">The internal name of the class.</param>
    /// <returns>The class file.</returns>
    public static byte[] WriteSlot(JvmProfile profile, string name) {
      var pool = new ConstantPool();
      var writer = new ClassFileWriter(pool, profile.MajorVersion, name, ClassFileWriter.AccFinal | ClassFileWriter.AccSuper);
      var self = $"L{name};";
      var entry = VType.Object(pool.AddClass(name));
      foreach (var (field, descriptor) in new[] { ("key", ObjectDescriptor), ("value", ObjectDescriptor), ("next", self), ("freed", self), ("removed", "Z") })
        writer.AddField(new(0, field, descriptor));

      var make = new JvmCodeBuilder(pool, [entry], isConstructor: true);
      make.EmitLoad(0, entry);
      make.EmitInvoke(JvmOpcode.Invokespecial, ObjectClass, "<init>", "()V", 0);
      make.EmitReturn(JvmOpcode.Return);
      writer.AddMethod(new(0, "<init>", "()V", make.Build()));

      // The slot a loop that stands on this one visits next: the next one that is not empty.
      var code = new JvmCodeBuilder(pool, [entry]);
      var at = code.AllocateLocal(entry);
      var step = code.DefineLabel();
      var end = code.DefineLabel();
      code.EmitLoad(0, entry);
      code.EmitStore(at, entry);
      code.MarkLabel(step);
      code.EmitLoad(at, entry);
      code.EmitField(JvmOpcode.Getfield, name, "next", self, entry);
      code.EmitStore(at, entry);
      code.EmitLoad(at, entry);
      code.EmitBranch(JvmOpcode.Ifnull, end);
      code.EmitLoad(at, entry);
      code.EmitField(JvmOpcode.Getfield, name, "removed", "Z", VType.Int);
      code.EmitBranch(JvmOpcode.Ifne, step);
      code.MarkLabel(end);
      code.EmitLoad(at, entry);
      code.EmitReturn(JvmOpcode.Areturn);
      writer.AddMethod(new(0, "following", "()" + self, code.Build()));
      return writer.ToBytes();
    }

    /// <summary>The slot of a new key: the one freed last, else the one behind the last, which a cleared table may still have.</summary>
    /// <returns>The local that holds it.</returns>
    private ushort TakeSlot(JvmCodeBuilder code) {
      var entry = code.AllocateLocal(this._entryType);
      var unused = code.DefineLabel();
      var behind = code.DefineLabel();
      var taken = code.DefineLabel();
      this.End(code, "freed");
      code.EmitStore(entry, this._entryType);
      code.EmitLoad(entry, this._entryType);
      code.EmitBranch(JvmOpcode.Ifnull, unused);
      code.EmitLoad(0, this._this);
      this.Neighbour(code, entry, "freed");
      this.Link(code, "freed", this._name);
      code.EmitGoto(taken);

      code.MarkLabel(unused);
      this.End(code, "last");
      code.EmitField(JvmOpcode.Getfield, this._entry, "next", this._entryDescriptor, this._entryType);
      code.EmitStore(entry, this._entryType);
      code.EmitLoad(entry, this._entryType);
      code.EmitBranch(JvmOpcode.Ifnonnull, behind);
      code.EmitNew(this._entry);
      code.EmitDup();
      this.MakeEntry(code);
      code.EmitStore(entry, this._entryType);
      this.End(code, "last");
      code.EmitLoad(entry, this._entryType);
      this.Link(code, "next");
      code.MarkLabel(behind);
      code.EmitLoad(0, this._this);
      code.EmitLoad(entry, this._entryType);
      this.Link(code, "last", this._name);

      code.MarkLabel(taken);
      foreach (var (slot, field) in new[] { ((ushort)1, "key"), ((ushort)2, "value") }) {
        code.EmitLoad(entry, this._entryType);
        code.EmitLoad(slot, this._object);
        code.EmitField(JvmOpcode.Putfield, this._entry, field, ObjectDescriptor, this._object);
      }

      this.Mark(code, entry, removed: false);
      return entry;
    }

    /// <summary>Empties the slot of a local, which then holds neither a key nor a value.</summary>
    private void Empty(JvmCodeBuilder code, ushort entry) {
      this.Mark(code, entry, removed: true);
      foreach (var field in new[] { "key", "value" }) {
        code.EmitLoad(entry, this._entryType);
        code.EmitNull();
        code.EmitField(JvmOpcode.Putfield, this._entry, field, ObjectDescriptor, this._object);
      }
    }

    /// <summary>Empties the slot of the removed key and puts it before the ones freed earlier.</summary>
    private void Free(JvmCodeBuilder code, ushort entry) {
      this.Empty(code, entry);
      code.EmitLoad(entry, this._entryType);
      this.End(code, "freed");
      this.Link(code, "freed");
      code.EmitLoad(0, this._this);
      code.EmitLoad(entry, this._entryType);
      this.Link(code, "freed", this._name);
    }

    /// <summary>Forgets the freed slots, so that the next key takes the first one again.</summary>
    private void ForgetFreed(JvmCodeBuilder code) {
      code.EmitLoad(0, this._this);
      code.EmitNull();
      this.Link(code, "freed", this._name);
    }

  }

}
