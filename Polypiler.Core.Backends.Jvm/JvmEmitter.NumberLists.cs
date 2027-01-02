using System;
using System.Collections.Generic;
using Polypiler.Core.Backends.Jvm.Bytecode;
using Polypiler.Core.Backends.Jvm.ClassFile;
using Polypiler.Core.IR;

namespace Polypiler.Core.Backends.Jvm;

/// <summary>
/// Lists of numbers (#3054): a list whose elements are primitives of the JVM is an object of a class of the
/// translation that holds a growing primitive array, one class for each element type of the JVM. The methods
/// follow the contract of <c>java.util.ArrayList</c>, without its boxes.
/// </summary>
public static partial class JvmEmitter {

  private sealed partial class ModuleEmitter {

    /// <summary>The list classes a checked loop runs over: only there does a write of an element count as a change.</summary>
    private readonly HashSet<string> _checkedNumberLists = new(StringComparer.Ordinal);

    /// <summary>The list classes a list is made of with its size (O0648, #4941): only those have a constructor that takes one.</summary>
    private readonly HashSet<string> _sizedLists = new(StringComparer.Ordinal);

    /// <summary>The arrays a list may keep (#3699), looked for when the first list is made of an array.</summary>
    private readonly Lazy<JvmOwnArrays> _ownArrays;

    /// <summary>Writes the class of every kind of list of numbers the module's classes name, after all of them.</summary>
    private void EmitNumberListClasses() {
      foreach (var (element, name) in this._names.NumberLists)
        this.RegisterExtraClass(name, new NumberListClass(this._names, this._profile, element, name).Write(this._checkedNumberLists.Contains(name), this._sizedLists.Contains(name)));
    }

  }

  /// <summary>Writes the class of the lists of one element type.</summary>
  private sealed class NumberListClass {

    /// <summary>How many elements the array of a new list has room for.</summary>
    private const int FirstCapacity = 8;

    /// <summary>The class of the exception an index outside the list throws.</summary>
    private readonly string _outOfBounds;

    /// <summary>The class of the exception a changed list throws in a checked loop.</summary>
    private readonly string _changed;

    private readonly ConstantPool _pool = new();
    private readonly ClassFileWriter _writer;
    private readonly IrType _type;
    private readonly string _name;

    /// <summary>The descriptor of the element, and of the array of them.</summary>
    private readonly string _element;
    private readonly string _array;

    private readonly VType _this;
    private readonly VType _elementType;
    private readonly VType _arrayType;

    public NumberListClass(JvmModuleNames names, JvmProfile profile, IrType element, string name) {
      this._type = element;
      this._name = name;
      this._outOfBounds = names.ListFailureName;
      this._changed = names.ChangedCollectionName;
      this._writer = new(this._pool, profile.MajorVersion, name, ClassFileWriter.AccPublic | ClassFileWriter.AccFinal | ClassFileWriter.AccSuper);
      this._element = names.Descriptor(element);
      this._array = "[" + this._element;
      this._this = VType.Object(this._pool.AddClass(name));
      this._elementType = names.VerificationType(element, this._pool);
      this._arrayType = VType.Object(this._pool.AddClass(this._array));
    }

    private bool IsFloat => this._type.Integral.Kind is IrTypeKind.F32 or IrTypeKind.F64;

    /// <summary>The class: its fields, its factories and the methods of a list.</summary>
    /// <param name="countsWrites">Whether <c>set</c> counts as a change of the list.</param>
    /// <param name="takesSize">Whether a list is made with room for a number of elements.</param>
    /// <returns>The class file.</returns>
    public byte[] Write(bool countsWrites, bool takesSize) {
      this._writer.AddField(new(0, "items", this._array));
      this._writer.AddField(new(0, "size", "I"));
      this._writer.AddField(new(0, "modCount", "I"));

      this.Constructors(takesSize);
      this.Static("of", $"({this._array})L{this._name};", ClassFileWriter.AccPublic | ClassFileWriter.AccVarargs, [this._arrayType], code => {
        code.EmitNew(this._name);
        code.EmitDup();
        code.EmitLoad(0, this._arrayType);
        code.EmitInvoke(JvmOpcode.Invokespecial, this._name, "<init>", $"({this._array})V", 1);
        code.EmitReturn(JvmOpcode.Areturn);
      });
      this.Static("copyOf", $"({this._array})L{this._name};", ClassFileWriter.AccPublic, [this._arrayType], code => {
        code.EmitLoad(0, this._arrayType);
        code.EmitLoad(0, this._arrayType);
        code.EmitOp(JvmOpcode.Arraylength, 1, VType.Int);
        this.CopyOf(code);
        code.EmitInvoke(JvmOpcode.Invokestatic, this._name, "of", $"({this._array})L{this._name};", 1, this._this);
        code.EmitReturn(JvmOpcode.Areturn);
      });

      this.Access(countsWrites);
      this.Changes();
      this.Searches();
      this.Checks();
      return this._writer.ToBytes();
    }

    // --------------------------------------------------------- Pieces

    private void Static(string name, string descriptor, int access, VType[] parameters, Action<JvmCodeBuilder> body)
      => this.Method(name, descriptor, access | ClassFileWriter.AccStatic, parameters, body);

    private void Instance(string name, string descriptor, VType[] parameters, Action<JvmCodeBuilder> body)
      => this.Method(name, descriptor, ClassFileWriter.AccPublic, [this._this, .. parameters], body);

    private void Method(string name, string descriptor, int access, VType[] parameters, Action<JvmCodeBuilder> body) {
      var code = new JvmCodeBuilder(this._pool, parameters, isConstructor: name == "<init>");
      body(code);
      this._writer.AddMethod(new((ushort)access, name, descriptor, code.Build()));
    }

    private void Items(JvmCodeBuilder code) {
      code.EmitLoad(0, this._this);
      code.EmitField(JvmOpcode.Getfield, this._name, "items", this._array, this._arrayType);
    }

    private void Size(JvmCodeBuilder code) => this.Number(code, "size");

    private void Number(JvmCodeBuilder code, string field) {
      code.EmitLoad(0, this._this);
      code.EmitField(JvmOpcode.Getfield, this._name, field, "I", VType.Int);
    }

    /// <summary>Adds to a number of the list, in its field.</summary>
    private void Add(JvmCodeBuilder code, string field, int amount) {
      code.EmitLoad(0, this._this);
      this.Number(code, field);
      Plus(code, amount);
      code.EmitField(JvmOpcode.Putfield, this._name, field, "I", VType.Int);
    }

    private static void Plus(JvmCodeBuilder code, int amount) {
      code.EmitConstInt(Math.Abs(amount));
      code.EmitOp(amount < 0 ? JvmOpcode.Isub : JvmOpcode.Iadd, 2, VType.Int);
    }

    private void Changed(JvmCodeBuilder code) => this.Add(code, "modCount", 1);

    private void CopyOf(JvmCodeBuilder code) => code.EmitInvoke(JvmOpcode.Invokestatic, "java/util/Arrays", "copyOf", $"({this._array}I){this._array}", 2, this._arrayType);

    /// <summary>Throws unless the index on the stack is from 0 to the length above it, exclusive.</summary>
    private void Check(JvmCodeBuilder code) => code.EmitInvoke(JvmOpcode.Invokestatic, this._name, "check", "(II)V", 2);

    /// <summary>Loads the element the index on the stack names from the array below it.</summary>
    private void Load(JvmCodeBuilder code) => code.EmitOp(JvmTypeMapper.ArrayLoadOpcode(this._type), 2, this._elementType);

    private void Store(JvmCodeBuilder code) => code.EmitOp(JvmTypeMapper.ArrayStoreOpcode(this._type), 3);

    /// <summary>Makes room for one element more where the array is full.</summary>
    private void Room(JvmCodeBuilder code) {
      var free = code.DefineLabel();
      this.Size(code);
      this.Items(code);
      code.EmitOp(JvmOpcode.Arraylength, 1, VType.Int);
      code.EmitBranch(JvmOpcode.IfIcmplt, free);
      code.EmitLoad(0, this._this);
      code.EmitInvoke(JvmOpcode.Invokevirtual, this._name, "grow", "()V", 0);
      code.MarkLabel(free);
    }

    /// <summary>Moves the elements from an index on by one place, up or down.</summary>
    private void Move(JvmCodeBuilder code, bool up) {
      void At(int offset) {
        code.EmitLoad(1, VType.Int);
        if (offset != 0)
          Plus(code, offset);
      }

      this.Items(code);
      At(up ? 0 : 1);
      this.Items(code);
      At(up ? 1 : 0);
      this.Size(code);
      code.EmitLoad(1, VType.Int);
      code.EmitOp(JvmOpcode.Isub, 2, VType.Int);
      if (!up)
        Plus(code, -1);
      code.EmitInvoke(JvmOpcode.Invokestatic, "java/lang/System", "arraycopy", "(Ljava/lang/Object;ILjava/lang/Object;II)V", 5);
    }

    // --------------------------------------------------------- Methods

    private void Constructors(bool takesSize) {
      void Fields(JvmCodeBuilder code, Action items) {
        code.EmitLoad(0, this._this);
        code.EmitInvoke(JvmOpcode.Invokespecial, "java/lang/Object", "<init>", "()V", 0);
        code.EmitLoad(0, this._this);
        items();
        code.EmitField(JvmOpcode.Putfield, this._name, "items", this._array, this._arrayType);
      }

      void Empty(string descriptor, VType[] parameters, Action<JvmCodeBuilder> room) => this.Method("<init>", descriptor, ClassFileWriter.AccPublic, parameters, code => {
        Fields(code, () => {
          room(code);
          code.EmitNewPrimitiveArray(JvmTypeMapper.PrimitiveArrayType(this._type), this._array);
        });
        code.EmitReturn(JvmOpcode.Return);
      });

      Empty("()V", [this._this], code => code.EmitConstInt(FirstCapacity));
      if (takesSize)
        Empty("(I)V", [this._this, VType.Int], code => code.EmitLoad(1, VType.Int));
      this.Method("<init>", $"({this._array})V", ClassFileWriter.AccPrivate, [this._this, this._arrayType], code => {
        Fields(code, () => code.EmitLoad(1, this._arrayType));
        code.EmitLoad(0, this._this);
        code.EmitLoad(1, this._arrayType);
        code.EmitOp(JvmOpcode.Arraylength, 1, VType.Int);
        code.EmitField(JvmOpcode.Putfield, this._name, "size", "I", VType.Int);
        code.EmitReturn(JvmOpcode.Return);
      });
    }

    private void Access(bool countsWrites) {
      this.Instance("size", "()I", [], code => {
        this.Size(code);
        code.EmitReturn(JvmOpcode.Ireturn);
      });
      this.Instance("get", $"(I){this._element}", [VType.Int], code => {
        code.EmitLoad(1, VType.Int);
        this.Size(code);
        this.Check(code);
        this.Items(code);
        code.EmitLoad(1, VType.Int);
        this.Load(code);
        code.EmitReturn(JvmTypeMapper.ReturnOpcode(this._type));
      });
      this.Instance("set", $"(I{this._element})V", [VType.Int, this._elementType], code => {
        code.EmitLoad(1, VType.Int);
        this.Size(code);
        this.Check(code);
        this.Items(code);
        code.EmitLoad(1, VType.Int);
        code.EmitLoad(2, this._elementType);
        this.Store(code);
        if (countsWrites)
          this.Changed(code);
        code.EmitReturn(JvmOpcode.Return);
      });
      this.Instance("toArray", "()" + this._array, [], code => {
        this.Items(code);
        this.Size(code);
        this.CopyOf(code);
        code.EmitReturn(JvmOpcode.Areturn);
      });
    }

    private void Changes() {
      this.Instance("add", $"({this._element})V", [this._elementType], code => {
        this.Room(code);
        this.Items(code);
        this.Size(code);
        code.EmitLoad(1, this._elementType);
        this.Store(code);
        this.Add(code, "size", 1);
        this.Changed(code);
        code.EmitReturn(JvmOpcode.Return);
      });
      this.Instance("insert", $"(I{this._element})V", [VType.Int, this._elementType], code => {
        code.EmitLoad(1, VType.Int);
        this.Size(code);
        Plus(code, 1);
        this.Check(code);
        this.Room(code);
        this.Move(code, up: true);
        this.Items(code);
        code.EmitLoad(1, VType.Int);
        code.EmitLoad(2, this._elementType);
        this.Store(code);
        this.Add(code, "size", 1);
        this.Changed(code);
        code.EmitReturn(JvmOpcode.Return);
      });
      this.Instance("removeAt", "(I)V", [VType.Int], code => {
        code.EmitLoad(1, VType.Int);
        this.Size(code);
        this.Check(code);
        this.Move(code, up: false);
        this.Add(code, "size", -1);
        this.Changed(code);
        code.EmitReturn(JvmOpcode.Return);
      });
      this.Instance("removeLast", "()" + this._element, [], code => {
        this.Size(code);
        Plus(code, -1);
        this.Size(code);
        this.Check(code);
        this.Add(code, "size", -1);
        this.Changed(code);
        this.Items(code);
        this.Size(code);
        this.Load(code);
        code.EmitReturn(JvmTypeMapper.ReturnOpcode(this._type));
      });
      this.Instance("clear", "()V", [], code => {
        code.EmitLoad(0, this._this);
        code.EmitConstInt(0);
        code.EmitField(JvmOpcode.Putfield, this._name, "size", "I", VType.Int);
        this.Changed(code);
        code.EmitReturn(JvmOpcode.Return);
      });

      // Twice the size overflows from 2^30 elements on; the array then grows by the first capacity.
      this.Method("grow", "()V", ClassFileWriter.AccPrivate | ClassFileWriter.AccFinal, [this._this], code => {
        code.EmitLoad(0, this._this);
        this.Items(code);
        this.Size(code);
        Plus(code, FirstCapacity);
        this.Size(code);
        code.EmitConstInt(1);
        code.EmitOp(JvmOpcode.Ishl, 2, VType.Int);
        code.EmitInvoke(JvmOpcode.Invokestatic, "java/lang/Math", "max", "(II)I", 2, VType.Int);
        this.CopyOf(code);
        code.EmitField(JvmOpcode.Putfield, this._name, "items", this._array, this._arrayType);
        code.EmitReturn(JvmOpcode.Return);
      });
    }

    private void Searches() {
      this.Search("indexOf", nan: false);
      if (this.IsFloat)
        this.Search("indexOfSame", nan: true);

      this.Instance("contains", $"({this._element})Z", [this._elementType], code => {
        var absent = code.DefineLabel();
        code.EmitLoad(0, this._this);
        code.EmitLoad(1, this._elementType);
        code.EmitInvoke(JvmOpcode.Invokevirtual, this._name, this.IsFloat ? "indexOfSame" : "indexOf", $"({this._element})I", 1, VType.Int);
        code.EmitBranch(JvmOpcode.Iflt, absent);
        code.EmitConstInt(1);
        code.EmitReturn(JvmOpcode.Ireturn);
        code.MarkLabel(absent);
        code.EmitConstInt(0);
        code.EmitReturn(JvmOpcode.Ireturn);
      });
    }

    /// <summary>
    /// The first index of an element <c>==</c> to the one given, or -1. The search for a NaN finds the first element that
    /// is not equal to itself, and leaves every other number to <c>indexOf</c>.
    /// </summary>
    private void Search(string name, bool nan) => this.Instance(name, $"({this._element})I", [this._elementType], code => {
      var index = code.AllocateLocal(VType.Int);
      if (nan) {
        var isNaN = code.DefineLabel();
        code.EmitLoad(1, this._elementType);
        code.EmitLoad(1, this._elementType);
        this.Branch(code, equal: false, isNaN);
        code.EmitLoad(0, this._this);
        code.EmitLoad(1, this._elementType);
        code.EmitInvoke(JvmOpcode.Invokevirtual, this._name, "indexOf", $"({this._element})I", 1, VType.Int);
        code.EmitReturn(JvmOpcode.Ireturn);
        code.MarkLabel(isNaN);
      }

      var next = code.DefineLabel();
      var found = code.DefineLabel();
      var absent = code.DefineLabel();
      code.EmitConstInt(0);
      code.EmitStore(index, VType.Int);
      code.MarkLabel(next);
      code.EmitLoad(index, VType.Int);
      this.Size(code);
      code.EmitBranch(JvmOpcode.IfIcmpge, absent);
      this.Items(code);
      code.EmitLoad(index, VType.Int);
      this.Load(code);
      if (nan)
        code.EmitDup();
      else
        code.EmitLoad(1, this._elementType);
      this.Branch(code, equal: !nan, found);
      code.EmitLoad(index, VType.Int);
      Plus(code, 1);
      code.EmitStore(index, VType.Int);
      code.EmitGoto(next);
      code.MarkLabel(found);
      code.EmitLoad(index, VType.Int);
      code.EmitReturn(JvmOpcode.Ireturn);
      code.MarkLabel(absent);
      code.EmitConstInt(-1);
      code.EmitReturn(JvmOpcode.Ireturn);
    });

    /// <summary>Jumps where the two elements on the stack are equal, or where they are not; a NaN is equal to nothing.</summary>
    private void Branch(JvmCodeBuilder code, bool equal, JvmLabel target) {
      JvmOpcode? compare = this._elementType.Tag switch {
        VType.LongTag => JvmOpcode.Lcmp,
        VType.FloatTag => JvmOpcode.Fcmpl,
        VType.DoubleTag => JvmOpcode.Dcmpl,
        _ => null
      };
      if (compare is { } opcode) {
        code.EmitOp(opcode, 2, VType.Int);
        code.EmitBranch(equal ? JvmOpcode.Ifeq : JvmOpcode.Ifne, target);
      } else {
        code.EmitBranch(JvmOpcode.IfIcmpeq, target);
      }
    }

    private void Checks() {
      this.Static("check", "(II)V", ClassFileWriter.AccPrivate, [VType.Int, VType.Int], code => {
        var outside = code.DefineLabel();
        code.EmitLoad(0, VType.Int);
        code.EmitBranch(JvmOpcode.Iflt, outside);
        code.EmitLoad(0, VType.Int);
        code.EmitLoad(1, VType.Int);
        code.EmitBranch(JvmOpcode.IfIcmpge, outside);
        code.EmitReturn(JvmOpcode.Return);
        code.MarkLabel(outside);
        code.EmitLoad(0, VType.Int);
        code.EmitLoad(1, VType.Int);
        code.EmitInvoke(JvmOpcode.Invokestatic, this._name, "outOfBounds", $"(II)L{this._outOfBounds};", 2, VType.Object(this._pool.AddClass(this._outOfBounds)));
        code.EmitAthrow();
      });

      // Apart from the check, which stays small enough to be inlined everywhere.
      this.Static("outOfBounds", $"(II)L{this._outOfBounds};", ClassFileWriter.AccPrivate, [VType.Int, VType.Int], code => {
        const string builder = "java/lang/StringBuilder";
        var builderType = VType.Object(this._pool.AddClass(builder));
        void Text(string text) {
          code.EmitConstString(text);
          code.EmitInvoke(JvmOpcode.Invokevirtual, builder, "append", $"(Ljava/lang/String;)L{builder};", 1, builderType);
        }

        void Value(ushort slot) {
          code.EmitLoad(slot, VType.Int);
          code.EmitInvoke(JvmOpcode.Invokevirtual, builder, "append", $"(I)L{builder};", 1, builderType);
        }

        code.EmitNew(this._outOfBounds);
        code.EmitDup();
        code.EmitNew(builder);
        code.EmitDup();
        code.EmitInvoke(JvmOpcode.Invokespecial, builder, "<init>", "()V", 0);
        Text("Index ");
        Value(0);
        Text(" out of bounds for length ");
        Value(1);
        code.EmitInvoke(JvmOpcode.Invokevirtual, builder, "toString", "()Ljava/lang/String;", 0, VType.Object(this._pool.AddClass("java/lang/String")));
        code.EmitInvoke(JvmOpcode.Invokespecial, this._outOfBounds, "<init>", "(Ljava/lang/String;)V", 1);
        code.EmitReturn(JvmOpcode.Areturn);
      });

      this.Instance("checkUnchanged", "(I)V", [VType.Int], code => {
        var same = code.DefineLabel();
        this.Number(code, "modCount");
        code.EmitLoad(1, VType.Int);
        code.EmitBranch(JvmOpcode.IfIcmpeq, same);
        code.EmitNew(this._changed);
        code.EmitDup();
        code.EmitInvoke(JvmOpcode.Invokespecial, this._changed, "<init>", "()V", 0);
        code.EmitAthrow();
        code.MarkLabel(same);
        code.EmitReturn(JvmOpcode.Return);
      });
    }

  }

  private sealed partial class ModuleEmitter {

    private sealed partial class MethodContext {

      /// <summary>Calls a method of a list of numbers; the bytes of a <c>u8</c> come back as 0 to 255.</summary>
      private void CallNumberList(string list, string method, string descriptor, int arguments, IrType? result = null) {
        this.Code.EmitInvoke(JvmOpcode.Invokevirtual, list, method, descriptor, arguments, result is null ? null : this.VTypeOf(result));
        if (result?.Integral.Representation == IrType.U8) {
          this.Code.EmitConstInt(0xFF);
          this.Code.EmitOp(JvmOpcode.Iand, 2, VType.Int);
        }
      }

      /// <summary>Emits a new empty list, with room for the number of elements its operand gives (O0648, #4941).</summary>
      private void EmitNewList(IrCollection operation, string list) {
        var size = this.EvaluateBeforeConstruction(operation.Arguments);
        this.Code.EmitNew(list);
        this.Code.EmitDup();
        foreach (var load in size)
          load();
        if (size.Count > 0)
          this._owner._sizedLists.Add(list);
        this.Code.EmitInvoke(JvmOpcode.Invokespecial, list, "<init>", size.Count > 0 ? "(I)V" : "()V", size.Count);
      }

      /// <summary>Emits an operation on a list of numbers, held by the class <paramref name="list"/>.</summary>
      private void EmitNumberList(IrCollection operation, IrType type, string list) {
        var args = operation.Arguments;
        var element = type.Element!;
        var item = this.Names.Descriptor(element);
        var array = IrType.Array(element);
        var arrayDescriptor = this.Names.Descriptor(array);
        var factory = $"({arrayDescriptor})L{list};";
        if (operation.Op == IrCollectionOp.ListNew) {
          this.EmitNewList(operation, list);
          return;
        }

        if (operation.Op == IrCollectionOp.ListOf) {
          this.Code.EmitConstInt(args.Count);
          this._owner.EmitArrayAlloc(this.Code, element, arrayDescriptor);
          for (var index = 0; index < args.Count; ++index) {
            this.Code.EmitDup();
            this.Code.EmitConstInt(index);
            this.EmitExpr(args[index]);
            this.Code.EmitOp(JvmTypeMapper.ArrayStoreOpcode(element), 3);
          }

          this.Code.EmitInvoke(JvmOpcode.Invokestatic, list, "of", factory, 1, this.VTypeOf(type));
          return;
        }

        foreach (var argument in args)
          this.EmitExpr(argument);
        switch (operation.Op) {
          case IrCollectionOp.ListFromArray:
            this.Code.EmitInvoke(JvmOpcode.Invokestatic, list, this._owner._ownArrays.Value.Keeps(operation) ? "of" : "copyOf", factory, 1, this.VTypeOf(type));
            break;
          case IrCollectionOp.ListCount:
            this.CallNumberList(list, "size", "()I", 0, IrType.I32);
            break;
          case IrCollectionOp.ListGet:
            this.CallNumberList(list, "get", $"(I){item}", 1, element);
            break;
          case IrCollectionOp.ListSet:
            this.CallNumberList(list, "set", $"(I{item})V", 2);
            break;
          case IrCollectionOp.ListAdd:
            this.CallNumberList(list, "add", $"({item})V", 1);
            break;
          case IrCollectionOp.ListInsert:
            this.CallNumberList(list, "insert", $"(I{item})V", 2);
            break;
          case IrCollectionOp.ListRemoveAt:
            this.CallNumberList(list, "removeAt", "(I)V", 1);
            break;
          case IrCollectionOp.ListRemoveLast:
            this.EmitRemoveLastNumber(operation.Type, type, list);
            break;
          case IrCollectionOp.ListClear:
            this.CallNumberList(list, "clear", "()V", 0);
            break;
          case IrCollectionOp.ListCopyToArray:
            this.CallNumberList(list, "toArray", "()" + arrayDescriptor, 0, array);
            break;
          default:
            // The element of the array is a signed byte: so is the one sought.
            if (element.Integral.Representation == IrType.U8)
              this.Code.EmitOp(JvmOpcode.I2b, 1, VType.Int);
            var isFloat = element.Integral.Kind is IrTypeKind.F32 or IrTypeKind.F64;
            if (operation.Op is IrCollectionOp.ListContains or IrCollectionOp.ListIncludesSameValueZero)
              this.CallNumberList(list, "contains", $"({item})Z", 1, IrType.Bool);
            else
              this.CallNumberList(list, isFloat && operation.Op == IrCollectionOp.ListIndexOfEquals ? "indexOfSame" : "indexOf", $"({item})I", 1, IrType.I32);
            break;
        }
      }

      /// <summary>Removes the last number of the list on the stack and leaves its box, or <c>null</c> for an empty list.</summary>
      private void EmitRemoveLastNumber(IrType result, IrType type, string list) {
        var listType = this.VTypeOf(type);
        var slot = this.Code.AllocateLocal(listType);
        var empty = this.Code.DefineLabel();
        var end = this.Code.DefineLabel();
        this.Code.EmitStore(slot, listType);
        this.Code.EmitLoad(slot, listType);
        this.CallNumberList(list, "size", "()I", 0, IrType.I32);
        this.Code.EmitBranch(JvmOpcode.Ifeq, empty);
        this.Code.EmitLoad(slot, listType);
        this.Code.EmitInvoke(JvmOpcode.Invokevirtual, list, "removeLast", "()" + this.Names.Descriptor(type.Element!), 0, this.VTypeOf(type.Element!));
        this.EmitBox(type.Element!);
        this.Code.EmitGoto(end);
        this.Code.MarkLabel(empty);
        this.Code.EmitNull();
        this.Code.CoerceStackTop(this.VTypeOf(result));
        this.Code.MarkLabel(end);
      }

      /// <summary>
      /// A loop over a list of numbers by index, up to the size the list has at each step; a checked one first looks whether
      /// the list has changed since it began, before the step that would end it too.
      /// </summary>
      private void EmitForEachNumber(IrForEachCollection loop, string list) {
        var type = loop.Collection.Type;
        var listType = this.VTypeOf(type);
        var slot = this.Code.AllocateLocal(listType);
        var index = this.Code.AllocateLocal(VType.Int);
        var changes = loop.Mode == EnumerationMode.Checked ? this.Code.AllocateLocal(VType.Int) : (ushort?)null;
        this.EmitExpr(loop.Collection);
        this.Code.EmitStore(slot, listType);
        if (changes is { } before) {
          this._owner._checkedNumberLists.Add(list);
          this.Code.EmitLoad(slot, listType);
          this.Code.EmitField(JvmOpcode.Getfield, list, "modCount", "I", VType.Int);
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
          this.CallNumberList(list, "checkUnchanged", "(I)V", 1);
        }

        this.Code.EmitLoad(index, VType.Int);
        this.Code.EmitLoad(slot, listType);
        this.CallNumberList(list, "size", "()I", 0, IrType.I32);
        this.Code.EmitBranch(JvmOpcode.IfIcmpge, end);
        this.EmitBegin(loop.Element!, () => {
          this.Code.EmitLoad(slot, listType);
          this.Code.EmitLoad(index, VType.Int);
          this.CallNumberList(list, "get", $"(I){this.Names.Descriptor(type.Element!)}", 1, type.Element!);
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
