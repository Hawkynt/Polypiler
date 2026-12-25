using System;
using Polypiler.Core.Backends.Jvm.Bytecode;
using Polypiler.Core.Backends.Jvm.ClassFile;
using Polypiler.Core.IR;

namespace Polypiler.Core.Backends.Jvm;

/// <summary>
/// Loops that change what they walk (#3078). A map or a set whose loops may change it is a hash index over linked entries:
/// a removed entry keeps its way to the one before it, so a loop that stands on it goes on with the one behind, and one at
/// the end finds what was added since. One in the order of .NET's slots keeps every entry where it is (#3076). A live loop
/// over a list of references goes by index.
/// </summary>
public static partial class JvmEmitter {

  private sealed partial class ModuleEmitter {

    /// <summary>Writes the classes of the linked tables where the module's classes name them, after all of them.</summary>
    private void EmitLinkedTableClasses() {
      foreach (var (order, (table, entry)) in this._names.LinkedTables) {
        var slots = order == MapOrder.SlotReuse;
        this.RegisterExtraClass(entry, slots ? LinkedTableClass.WriteSlot(this._profile, entry) : LinkedTableClass.WriteEntry(this._profile, entry));
        this.RegisterExtraClass(table, new LinkedTableClass(this._profile, table, entry, slots).Write());
      }
    }

  }

  /// <summary>Writes the class of the linked tables and that of their entries.</summary>
  private sealed partial class LinkedTableClass {

    private const string ObjectClass = "java/lang/Object";
    private const string ObjectDescriptor = "Ljava/lang/Object;";
    private const string IndexClass = "java/util/HashMap";
    private const string IndexDescriptor = "Ljava/util/HashMap;";
    private const string MissingKeyClass = "java/util/NoSuchElementException";

    private readonly ConstantPool _pool = new();
    private readonly ClassFileWriter _writer;
    private readonly string _name;
    private readonly string _entry;
    private readonly string _entryDescriptor;
    private readonly bool _slots;
    private readonly VType _this;
    private readonly VType _entryType;
    private readonly VType _object;
    private readonly VType _index;

    /// <param name="profile">The profile, which gives the version of the class file.</param>
    /// <param name="name">The internal name of the class.</param>
    /// <param name="entry">The internal name of the class of its entries.</param>
    /// <param name="slots">Whether a key takes the slot of a removed one, as in .NET; else every new key comes last.</param>
    public LinkedTableClass(JvmProfile profile, string name, string entry, bool slots) {
      this._name = name;
      this._entry = entry;
      this._slots = slots;
      this._entryDescriptor = $"L{entry};";
      this._writer = new(this._pool, profile.MajorVersion, name, ClassFileWriter.AccPublic | ClassFileWriter.AccFinal | ClassFileWriter.AccSuper);
      this._this = VType.Object(this._pool.AddClass(name));
      this._entryType = VType.Object(this._pool.AddClass(entry));
      this._object = VType.Object(this._pool.AddClass(ObjectClass));
      this._index = VType.Object(this._pool.AddClass(IndexClass));
    }

    /// <summary>The class of an entry: a key, its value, its neighbours and whether it was removed.</summary>
    /// <param name="profile">The profile, which gives the version of the class file.</param>
    /// <param name="name">The internal name of the class.</param>
    /// <returns>The class file.</returns>
    public static byte[] WriteEntry(JvmProfile profile, string name) {
      var pool = new ConstantPool();
      var writer = new ClassFileWriter(pool, profile.MajorVersion, name, ClassFileWriter.AccFinal | ClassFileWriter.AccSuper);
      var self = $"L{name};";
      var entry = VType.Object(pool.AddClass(name));
      var value = VType.Object(pool.AddClass(ObjectClass));
      foreach (var (field, descriptor) in new[] { ("key", ObjectDescriptor), ("value", ObjectDescriptor), ("previous", self), ("next", self), ("removed", "Z") })
        writer.AddField(new(0, field, descriptor));

      var make = new JvmCodeBuilder(pool, [entry, value, value, entry], isConstructor: true);
      make.EmitLoad(0, entry);
      make.EmitInvoke(JvmOpcode.Invokespecial, ObjectClass, "<init>", "()V", 0);
      foreach (var (slot, field, descriptor, type) in new[] { ((ushort)1, "key", ObjectDescriptor, value), ((ushort)2, "value", ObjectDescriptor, value), ((ushort)3, "previous", self, entry) }) {
        make.EmitLoad(0, entry);
        make.EmitLoad(slot, type);
        make.EmitField(JvmOpcode.Putfield, name, field, descriptor, type);
      }

      make.EmitReturn(JvmOpcode.Return);
      writer.AddMethod(new(0, "<init>", $"({ObjectDescriptor}{ObjectDescriptor}{self})V", make.Build()));

      // The entry a loop that stands on this one visits next: back over the removed ones, then on.
      var code = new JvmCodeBuilder(pool, [entry]);
      var at = code.AllocateLocal(entry);
      var back = code.DefineLabel();
      var present = code.DefineLabel();
      code.EmitLoad(0, entry);
      code.EmitStore(at, entry);
      code.MarkLabel(back);
      code.EmitLoad(at, entry);
      code.EmitField(JvmOpcode.Getfield, name, "removed", "Z", VType.Int);
      code.EmitBranch(JvmOpcode.Ifeq, present);
      code.EmitLoad(at, entry);
      code.EmitField(JvmOpcode.Getfield, name, "previous", self, entry);
      code.EmitStore(at, entry);
      code.EmitGoto(back);
      code.MarkLabel(present);
      code.EmitLoad(at, entry);
      code.EmitField(JvmOpcode.Getfield, name, "next", self, entry);
      code.EmitReturn(JvmOpcode.Areturn);
      writer.AddMethod(new(0, "following", "()" + self, code.Build()));
      return writer.ToBytes();
    }

    /// <summary>The class of the table: its fields and the methods of a map and of a set.</summary>
    /// <returns>The class file.</returns>
    public byte[] Write() {
      foreach (var (field, descriptor) in new[] { ("index", IndexDescriptor), ("first", this._entryDescriptor), ("last", this._entryDescriptor), ("insertions", "I") })
        this._writer.AddField(new(0, field, descriptor));
      if (this._slots)
        this._writer.AddField(new(0, "freed", this._entryDescriptor));

      this.Constructor();
      this.Reads();
      this.Insertions();
      this.Removals();
      this.Check();
      return this._writer.ToBytes();
    }

    // --------------------------------------------------------- Pieces

    private void Method(string name, string descriptor, int parameters, Action<JvmCodeBuilder> body, int access = ClassFileWriter.AccPublic) {
      VType[] all = [this._this, this._object, this._object];
      var code = new JvmCodeBuilder(this._pool, all[..(parameters + 1)], isConstructor: name == "<init>");
      body(code);
      this._writer.AddMethod(new((ushort)access, name, descriptor, code.Build()));
    }

    /// <summary>Reads a field of the table that holds an entry.</summary>
    private void End(JvmCodeBuilder code, string field) {
      code.EmitLoad(0, this._this);
      code.EmitField(JvmOpcode.Getfield, this._name, field, this._entryDescriptor, this._entryType);
    }

    private void Index(JvmCodeBuilder code) {
      code.EmitLoad(0, this._this);
      code.EmitField(JvmOpcode.Getfield, this._name, "index", IndexDescriptor, this._index);
    }

    private void Insertions(JvmCodeBuilder code) {
      code.EmitLoad(0, this._this);
      code.EmitField(JvmOpcode.Getfield, this._name, "insertions", "I", VType.Int);
    }

    private void Neighbour(JvmCodeBuilder code, ushort entry, string field) {
      code.EmitLoad(entry, this._entryType);
      code.EmitField(JvmOpcode.Getfield, this._entry, field, this._entryDescriptor, this._entryType);
    }

    /// <summary>Writes the entry on the stack into a field of the entry, or the table, below it.</summary>
    private void Link(JvmCodeBuilder code, string field, string? owner = null)
      => code.EmitField(JvmOpcode.Putfield, owner ?? this._entry, field, this._entryDescriptor, this._entryType);

    /// <summary>Marks the entry of a local as removed or present.</summary>
    private void Mark(JvmCodeBuilder code, ushort entry, bool removed) {
      code.EmitLoad(entry, this._entryType);
      code.EmitConstInt(removed ? 1 : 0);
      code.EmitField(JvmOpcode.Putfield, this._entry, "removed", "Z", VType.Int);
    }

    /// <summary>The entry the index gives for the key, by <c>get</c> or <c>remove</c>, in a new local; <c>null</c> without one.</summary>
    private ushort Lookup(JvmCodeBuilder code, string method) {
      this.Index(code);
      code.EmitLoad(1, this._object);
      code.EmitInvoke(JvmOpcode.Invokevirtual, IndexClass, method, $"({ObjectDescriptor}){ObjectDescriptor}", 1, this._object);
      code.EmitCheckCast(this._entry);
      var entry = code.AllocateLocal(this._entryType);
      code.EmitStore(entry, this._entryType);
      return entry;
    }

    private void Value(JvmCodeBuilder code, ushort entry) {
      code.EmitLoad(entry, this._entryType);
      code.EmitField(JvmOpcode.Getfield, this._entry, "value", ObjectDescriptor, this._object);
      code.EmitReturn(JvmOpcode.Areturn);
    }

    private static void Return(JvmCodeBuilder code, bool value) {
      code.EmitConstInt(value ? 1 : 0);
      code.EmitReturn(JvmOpcode.Ireturn);
    }

    private static void Throw(JvmCodeBuilder code, string exception, string? message = null) {
      code.EmitNew(exception);
      code.EmitDup();
      if (message is not null)
        code.EmitConstString(message);
      code.EmitInvoke(JvmOpcode.Invokespecial, exception, "<init>", message is null ? "()V" : "(Ljava/lang/String;)V", message is null ? 0 : 1);
      code.EmitAthrow();
    }

    // --------------------------------------------------------- Methods

    private void Constructor() => this.Method("<init>", "()V", 0, code => {
      code.EmitLoad(0, this._this);
      code.EmitInvoke(JvmOpcode.Invokespecial, ObjectClass, "<init>", "()V", 0);
      code.EmitLoad(0, this._this);
      code.EmitNew(IndexClass);
      code.EmitDup();
      code.EmitInvoke(JvmOpcode.Invokespecial, IndexClass, "<init>", "()V", 0);
      code.EmitField(JvmOpcode.Putfield, this._name, "index", IndexDescriptor, this._index);
      // An entry before the first, which is never removed: where every loop starts.
      code.EmitLoad(0, this._this);
      code.EmitNew(this._entry);
      code.EmitDup();
      if (!this._slots) {
        code.EmitNull();
        code.EmitNull();
        code.EmitNull();
      }

      this.MakeEntry(code);
      this.Link(code, "first", this._name);
      code.EmitLoad(0, this._this);
      this.End(code, "first");
      this.Link(code, "last", this._name);
      code.EmitReturn(JvmOpcode.Return);
    });

    /// <summary>Calls the constructor of an entry with the key, the value and the entry before it on the stack; that of a slot takes nothing.</summary>
    private void MakeEntry(JvmCodeBuilder code)
      => code.EmitInvoke(JvmOpcode.Invokespecial, this._entry, "<init>", this._slots ? "()V" : $"({ObjectDescriptor}{ObjectDescriptor}{this._entryDescriptor})V", this._slots ? 0 : 3);

    private void Reads() {
      this.Method("size", "()I", 0, code => {
        this.Index(code);
        code.EmitInvoke(JvmOpcode.Invokevirtual, IndexClass, "size", "()I", 0, VType.Int);
        code.EmitReturn(JvmOpcode.Ireturn);
      });
      this.Method("contains", $"({ObjectDescriptor})Z", 1, code => {
        this.Index(code);
        code.EmitLoad(1, this._object);
        code.EmitInvoke(JvmOpcode.Invokevirtual, IndexClass, "containsKey", $"({ObjectDescriptor})Z", 1, VType.Int);
        code.EmitReturn(JvmOpcode.Ireturn);
      });
      this.Method("get", $"({ObjectDescriptor}){ObjectDescriptor}", 1, code => {
        var missing = code.DefineLabel();
        var entry = this.Lookup(code, "get");
        code.EmitLoad(entry, this._entryType);
        code.EmitBranch(JvmOpcode.Ifnull, missing);
        this.Value(code, entry);
        code.MarkLabel(missing);
        code.EmitNull();
        code.EmitReturn(JvmOpcode.Areturn);
      });
      this.Method("require", $"({ObjectDescriptor}){ObjectDescriptor}", 1, code => {
        var missing = code.DefineLabel();
        var entry = this.Lookup(code, "get");
        code.EmitLoad(entry, this._entryType);
        code.EmitBranch(JvmOpcode.Ifnull, missing);
        this.Value(code, entry);
        code.MarkLabel(missing);
        Throw(code, MissingKeyClass, "The given key was not present in the dictionary.");
      });
    }

    private void Insertions() {
      this.Method("add", $"({ObjectDescriptor}{ObjectDescriptor})Z", 2, code => {
        var absent = code.DefineLabel();
        this.Index(code);
        code.EmitLoad(1, this._object);
        code.EmitInvoke(JvmOpcode.Invokevirtual, IndexClass, "containsKey", $"({ObjectDescriptor})Z", 1, VType.Int);
        code.EmitBranch(JvmOpcode.Ifeq, absent);
        Return(code, false);
        code.MarkLabel(absent);
        this.Insert(code);
        Return(code, true);
      });
      this.Method("put", $"({ObjectDescriptor}{ObjectDescriptor})V", 2, code => {
        var absent = code.DefineLabel();
        var entry = this.Lookup(code, "get");
        code.EmitLoad(entry, this._entryType);
        code.EmitBranch(JvmOpcode.Ifnull, absent);
        code.EmitLoad(entry, this._entryType);
        code.EmitLoad(2, this._object);
        code.EmitField(JvmOpcode.Putfield, this._entry, "value", ObjectDescriptor, this._object);
        code.EmitReturn(JvmOpcode.Return);
        code.MarkLabel(absent);
        this.Insert(code);
        code.EmitReturn(JvmOpcode.Return);
      });
    }

    /// <summary>Gives a new key its entry, enters it into the index and counts the insertion.</summary>
    private void Insert(JvmCodeBuilder code) {
      var entry = this._slots ? this.TakeSlot(code) : this.Append(code);
      this.Index(code);
      code.EmitLoad(1, this._object);
      code.EmitLoad(entry, this._entryType);
      code.EmitInvoke(JvmOpcode.Invokevirtual, IndexClass, "put", $"({ObjectDescriptor}{ObjectDescriptor}){ObjectDescriptor}", 2, this._object);
      code.EmitPop();
      code.EmitLoad(0, this._this);
      this.Insertions(code);
      code.EmitConstInt(1);
      code.EmitOp(JvmOpcode.Iadd, 2, VType.Int);
      code.EmitField(JvmOpcode.Putfield, this._name, "insertions", "I", VType.Int);
    }

    /// <summary>Puts a new entry behind the last one.</summary>
    /// <returns>The local that holds it.</returns>
    private ushort Append(JvmCodeBuilder code) {
      var entry = code.AllocateLocal(this._entryType);
      code.EmitNew(this._entry);
      code.EmitDup();
      code.EmitLoad(1, this._object);
      code.EmitLoad(2, this._object);
      this.End(code, "last");
      this.MakeEntry(code);
      code.EmitStore(entry, this._entryType);
      this.End(code, "last");
      code.EmitLoad(entry, this._entryType);
      this.Link(code, "next");
      code.EmitLoad(0, this._this);
      code.EmitLoad(entry, this._entryType);
      this.Link(code, "last", this._name);
      return entry;
    }

    private void Removals() {
      this.Method("remove", $"({ObjectDescriptor})Z", 1, code => {
        var present = code.DefineLabel();
        var inside = code.DefineLabel();
        var entry = this.Lookup(code, "remove");
        code.EmitLoad(entry, this._entryType);
        code.EmitBranch(JvmOpcode.Ifnonnull, present);
        Return(code, false);
        code.MarkLabel(present);
        if (this._slots) {
          this.Free(code, entry);
          Return(code, true);
          return;
        }

        this.Mark(code, entry, removed: true);
        this.Neighbour(code, entry, "previous");
        this.Neighbour(code, entry, "next");
        this.Link(code, "next");
        this.Neighbour(code, entry, "next");
        code.EmitBranch(JvmOpcode.Ifnonnull, inside);
        code.EmitLoad(0, this._this);
        this.Neighbour(code, entry, "previous");
        this.Link(code, "last", this._name);
        Return(code, true);
        code.MarkLabel(inside);
        this.Neighbour(code, entry, "next");
        this.Neighbour(code, entry, "previous");
        this.Link(code, "previous");
        Return(code, true);
      });
      // Every entry is removed, with nothing before it but the start: a loop goes on with what is added next. The slots stay
      // behind the start, empty, for the keys to come.
      this.Method("clear", "()V", 0, code => {
        var entry = code.AllocateLocal(this._entryType);
        var start = code.DefineLabel();
        var end = code.DefineLabel();
        this.End(code, "first");
        code.EmitField(JvmOpcode.Getfield, this._entry, "next", this._entryDescriptor, this._entryType);
        code.EmitStore(entry, this._entryType);
        code.MarkLabel(start);
        code.EmitLoad(entry, this._entryType);
        code.EmitBranch(JvmOpcode.Ifnull, end);
        if (this._slots)
          this.Empty(code, entry);
        else {
          this.Mark(code, entry, removed: true);
          code.EmitLoad(entry, this._entryType);
          this.End(code, "first");
          this.Link(code, "previous");
        }

        this.Neighbour(code, entry, "next");
        code.EmitStore(entry, this._entryType);
        code.EmitGoto(start);
        code.MarkLabel(end);
        if (this._slots)
          this.ForgetFreed(code);
        else {
          this.End(code, "first");
          code.EmitNull();
          this.Link(code, "next");
        }

        code.EmitLoad(0, this._this);
        this.End(code, "first");
        this.Link(code, "last", this._name);
        this.Index(code);
        code.EmitInvoke(JvmOpcode.Invokevirtual, IndexClass, "clear", "()V", 0);
        code.EmitReturn(JvmOpcode.Return);
      });
    }

    /// <summary>Throws where a key was inserted since the count a checked loop started with.</summary>
    private void Check() {
      var code = new JvmCodeBuilder(this._pool, [this._this, VType.Int]);
      var same = code.DefineLabel();
      this.Insertions(code);
      code.EmitLoad(1, VType.Int);
      code.EmitBranch(JvmOpcode.IfIcmpeq, same);
      Throw(code, "java/util/ConcurrentModificationException");
      code.MarkLabel(same);
      code.EmitReturn(JvmOpcode.Return);
      this._writer.AddMethod(new(0, "checkUnchanged", "(I)V", code.Build()));
    }

  }

  private sealed partial class ModuleEmitter {

    private sealed partial class MethodContext {

      /// <summary>Emits an operation on a map or a set held by the class <paramref name="table"/>.</summary>
      private void EmitLinkedTable(IrCollection operation, IrType type, string table) {
        const string item = "Ljava/lang/Object;";
        var args = operation.Arguments;
        var objType = VType.Object(this.Pool.AddClass("java/lang/Object"));
        if (IrCollections.Constructs(operation.Op)) {
          this.Code.EmitNew(table);
          this.Code.EmitDup();
          this.Code.EmitInvoke(JvmOpcode.Invokespecial, table, "<init>", "()V", 0);
          return;
        }

        void Call(string method, string descriptor, VType? result = null)
          => this.Code.EmitInvoke(JvmOpcode.Invokevirtual, table, method, descriptor, args.Count - 1, result);

        this.EmitExpr(args[0]);
        for (var index = 1; index < args.Count; ++index) {
          this.EmitExpr(args[index]);
          this.EmitBox(index == 1 ? type.Key ?? type.Element! : type.Element!, normalizeNegativeZero: true);
        }

        switch (operation.Op) {
          case IrCollectionOp.MapCount or IrCollectionOp.SetCount:
            Call("size", "()I", VType.Int);
            break;
          case IrCollectionOp.MapContainsKey or IrCollectionOp.SetContains:
            Call("contains", $"({item})Z", VType.Int);
            break;
          case IrCollectionOp.MapRemove or IrCollectionOp.SetRemove:
            Call("remove", $"({item})Z", VType.Int);
            break;
          case IrCollectionOp.MapClear or IrCollectionOp.SetClear:
            Call("clear", "()V");
            break;
          case IrCollectionOp.MapPut:
            Call("put", $"({item}{item})V");
            break;
          case IrCollectionOp.MapGet:
            Call("require", $"({item}){item}", objType);
            this.EmitUnboxFromObject(type.Element!);
            if (type.Element!.IsStruct)
              this._owner.EmitStructCopyCall(this.Code, type.Element!.StructType!);
            break;
          case IrCollectionOp.MapTryGet:
            Call("get", $"({item}){item}", objType);
            this.Code.EmitCheckCast(this.Names.ReferenceInternalName(operation.Type));
            break;
          case IrCollectionOp.SetAdd:
            // A set is a map without values.
            this.Code.EmitNull();
            this.Code.EmitInvoke(JvmOpcode.Invokevirtual, table, "add", $"({item}{item})Z", 2, VType.Int);
            break;
          default:
            Call("add", $"({item}{item})Z", VType.Int);
            if (operation.Op == IrCollectionOp.MapAdd) {
              var added = this.Code.DefineLabel();
              this.Code.EmitBranch(JvmOpcode.Ifne, added);
              this.EmitThrowIllegalArgument("An item with the same key has already been added.");
              this.Code.MarkLabel(added);
            }

            break;
        }
      }

      /// <summary>
      /// A loop over a linked table, from the entry before its first; a checked one first looks whether a key was inserted
      /// since it began, before the step that would end it too.
      /// </summary>
      private void EmitForEachLinked(IrForEachCollection loop) {
        var (table, entry) = this.Names.LinkedTables[loop.Collection.Type.Order];
        var entryDescriptor = $"L{entry};";
        var tableType = VType.Object(this.Pool.AddClass(table));
        var entryType = VType.Object(this.Pool.AddClass(entry));
        var objType = VType.Object(this.Pool.AddClass("java/lang/Object"));
        var tableSlot = this.Code.AllocateLocal(tableType);
        var at = this.Code.AllocateLocal(entryType);
        var insertions = loop.Mode == EnumerationMode.Checked ? this.Code.AllocateLocal(VType.Int) : (ushort?)null;
        this.EmitExpr(loop.Collection);
        this.Code.EmitStore(tableSlot, tableType);
        if (insertions is { } before) {
          this.Code.EmitLoad(tableSlot, tableType);
          this.Code.EmitField(JvmOpcode.Getfield, table, "insertions", "I", VType.Int);
          this.Code.EmitStore(before, VType.Int);
        }

        this.Code.EmitLoad(tableSlot, tableType);
        this.Code.EmitField(JvmOpcode.Getfield, table, "first", entryDescriptor, entryType);
        this.Code.EmitStore(at, entryType);
        var next = this.Code.DefineLabel();
        var end = this.Code.DefineLabel();
        this.Code.MarkLabel(next);
        if (insertions is { } expected) {
          this.Code.EmitLoad(tableSlot, tableType);
          this.Code.EmitLoad(expected, VType.Int);
          this.Code.EmitInvoke(JvmOpcode.Invokevirtual, table, "checkUnchanged", "(I)V", 1);
        }

        this.Code.EmitLoad(at, entryType);
        this.Code.EmitInvoke(JvmOpcode.Invokevirtual, entry, "following", "()" + entryDescriptor, 0, entryType);
        this.Code.EmitStore(at, entryType);
        this.Code.EmitLoad(at, entryType);
        this.Code.EmitBranch(JvmOpcode.Ifnull, end);

        void Take(IrLocal? local, string field) {
          if (local is not null)
            this.EmitStoreLocalValue(local, () => {
              this.Code.EmitLoad(at, entryType);
              this.Code.EmitField(JvmOpcode.Getfield, entry, field, "Ljava/lang/Object;", objType);
              this.EmitUnboxFromObject(local.Type);
              if (local.Type.IsStruct)
                this._owner.EmitStructCopyCall(this.Code, local.Type.StructType!);
            });
        }

        Take(loop.Element, "key");
        Take(loop.Value, "value");
        this._controls.Push((end, next, this._finallyBlocks.Count));
        this.EmitStmt(loop.Body);
        this._controls.Pop();
        this.Code.EmitGoto(next);
        this.Code.MarkLabel(end);
      }

      /// <summary>A live loop over a list of references: by index, up to the size the list has at each step, without an iterator.</summary>
      private void EmitForEachIndexed(IrForEachCollection loop) {
        const string list = "java/util/ArrayList";
        var listType = VType.Object(this.Pool.AddClass(list));
        var slot = this.Code.AllocateLocal(listType);
        var index = this.Code.AllocateLocal(VType.Int);
        this.EmitExpr(loop.Collection);
        this.Code.EmitStore(slot, listType);
        this.Code.EmitConstInt(0);
        this.Code.EmitStore(index, VType.Int);
        var start = this.Code.DefineLabel();
        var next = this.Code.DefineLabel();
        var end = this.Code.DefineLabel();
        this.Code.MarkLabel(start);
        this.Code.EmitLoad(index, VType.Int);
        this.Code.EmitLoad(slot, listType);
        this.Code.EmitInvoke(JvmOpcode.Invokevirtual, list, "size", "()I", 0, VType.Int);
        this.Code.EmitBranch(JvmOpcode.IfIcmpge, end);
        this.EmitStoreLocalValue(loop.Element!, () => {
          this.Code.EmitLoad(slot, listType);
          this.Code.EmitLoad(index, VType.Int);
          this.Code.EmitInvoke(JvmOpcode.Invokevirtual, list, "get", "(I)Ljava/lang/Object;", 1, VType.Object(this.Pool.AddClass("java/lang/Object")));
          this.EmitUnboxFromObject(loop.Element!.Type);
          if (loop.Element.Type.IsStruct)
            this._owner.EmitStructCopyCall(this.Code, loop.Element.Type.StructType!);
        });
        this._controls.Push((end, next, this._finallyBlocks.Count));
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
