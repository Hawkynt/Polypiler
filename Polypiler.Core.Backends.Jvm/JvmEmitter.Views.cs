using System;
using System.Collections.Generic;
using System.Linq;
using Polypiler.Core.Backends.Jvm.Bytecode;
using Polypiler.Core.Backends.Jvm.ClassFile;
using Polypiler.Core.IR;

namespace Polypiler.Core.Backends.Jvm;

/// <summary>
/// Views (#3279): a view is an object of a class of the translation, an array, the first element and a length, one class for
/// each number type of the JVM. What the module does with a view is a call of a short method of that class, which HotSpot
/// inlines. Written out in place, the checks made methods it no longer inlines, and from 8,000 bytes on none it compiles.
/// </summary>
public static partial class JvmEmitter {

  private sealed partial class ModuleEmitter {

    private readonly SortedDictionary<string, ViewClass> _viewClasses = new(StringComparer.Ordinal);

    /// <summary>The class of the views of an element type, which gets each method when the first call of it is written.</summary>
    private ViewClass ViewClassOf(IrType element) {
      var name = this._names.SpanClassName(element);
      if (!this._viewClasses.TryGetValue(name, out var view))
        this._viewClasses.Add(name, view = new(this, element, name));

      return view;
    }

    private string EnsureSpanClass(IrType element) => this.ViewClassOf(element).Name;

    /// <summary>Makes sure that the class of the views a type names exists, those that may be null among them; other types name none.</summary>
    private void EnsureViewClass(IrType type) {
      var held = type.IsOptional ? type.Underlying! : type;
      if (held.IsView || held.IsMemory)
        this.EnsureSpanClass(held.Element!);
    }

    /// <summary>Writes the class of every kind of view the module's classes name, after all of them.</summary>
    private void EmitViewClasses() {
      foreach (var (name, view) in this._viewClasses)
        this.RegisterExtraClass(name, view.Write());
    }

    /// <summary>
    /// The class of the views of one element type. Every operation has a method that writes its call: the operands are on the
    /// stack of the caller, the view first.
    /// </summary>
    private sealed class ViewClass {

      private const string ArrayField = "array";
      private const string OffsetField = "offset";
      private const string LengthField = "length";

      private readonly ModuleEmitter _owner;
      private readonly ConstantPool _pool;
      private readonly ClassFileWriter _writer;
      private readonly SortedDictionary<string, JvmMethodDef> _methods = new(StringComparer.Ordinal);

      private readonly IrType _element;
      private readonly IrType _array;
      private readonly IrType _view;
      private readonly string _arrayDescriptor;
      private readonly VType _this;

      public ViewClass(ModuleEmitter owner, IrType element, string name) {
        this.Name = name;
        this._owner = owner;
        this._element = element;
        this._array = IrType.Array(element);
        this._view = IrType.Span(element);
        this._arrayDescriptor = owner._names.Descriptor(this._array);
        this._pool = owner.NewPool();
        this._writer = new(this._pool, owner._profile.MajorVersion, name, ClassFileWriter.AccPublic | ClassFileWriter.AccFinal | ClassFileWriter.AccSuper);
        this._this = VType.Object(this._pool.AddClass(name));
        foreach (var (field, descriptor) in new[] { (ArrayField, this._arrayDescriptor), (OffsetField, "I"), (LengthField, "I") })
          this._writer.AddField(new(ClassFileWriter.AccPublic | ClassFileWriter.AccFinal, field, descriptor));

        this.WriteConstructor();
      }

      /// <summary>The internal name of the class.</summary>
      public string Name { get; }

      public byte[] Write() {
        foreach (var method in this._methods.Values)
          this._writer.AddMethod(method);

        return this._writer.ToBytes();
      }

      private void WriteConstructor() {
        var array = this.TypeOf(this._array);
        var code = new JvmCodeBuilder(this._pool, [this._this, array, VType.Int, VType.Int], isConstructor: true);
        code.EmitLoad(0, this._this);
        code.EmitInvoke(JvmOpcode.Invokespecial, "java/lang/Object", "<init>", "()V", 0);
        foreach (var (slot, field, descriptor, type) in new (ushort Slot, string Field, string Descriptor, VType Type)[] { (1, ArrayField, this._arrayDescriptor, array), (2, OffsetField, "I", VType.Int), (3, LengthField, "I", VType.Int) }) {
          code.EmitLoad(0, this._this);
          code.EmitLoad(slot, type);
          code.EmitField(JvmOpcode.Putfield, this.Name, field, descriptor, type);
        }

        code.EmitReturn(JvmOpcode.Return);
        this._writer.AddMethod(new(ClassFileWriter.AccPublic, "<init>", $"({this._arrayDescriptor}II)V", code.Build()));
      }

      private VType TypeOf(IrType type) => this._owner._names.VerificationType(type, this._pool);

      /// <summary>Writes the call of a method, and the method itself before its first call.</summary>
      private void Call(JvmCodeBuilder caller, string method, IrType[] parameters, IrType result, Action<JvmCodeBuilder> body, bool isStatic = false) {
        var names = this._owner._names;
        var descriptor = names.MethodDescriptor(parameters, result);
        if (!this._methods.ContainsKey(method + descriptor)) {
          VType[] types = [.. parameters.Select(this.TypeOf)];
          var code = new JvmCodeBuilder(this._pool, isStatic ? types : [this._this, .. types]);
          body(code);
          this._methods.Add(method + descriptor, new((ushort)(ClassFileWriter.AccPublic | (isStatic ? ClassFileWriter.AccStatic : 0)), method, descriptor, code.Build()));
        }

        caller.EmitInvoke(isStatic ? JvmOpcode.Invokestatic : JvmOpcode.Invokevirtual, this.Name, method, descriptor, parameters.Length,
          result == IrType.Void ? null : names.VerificationType(result, caller.Pool));
      }

      // --------------------------------------------------------- Making views

      /// <summary>The view of an array: all of it, from a start on, or a start and a length.</summary>
      public void Of(JvmCodeBuilder caller, int range) {
        IrType[] parameters = [this._array, .. Enumerable.Repeat(IrType.I32, range)];
        this.Call(caller, "of", parameters, this._view, code => {
          var array = this.TypeOf(this._array);
          if (range == 0) {
            this.New(code, () => code.EmitLoad(0, array), () => code.EmitConstInt(0), () => Length(code));
          } else if (range == 1) {
            code.EmitLoad(0, array);
            code.EmitLoad(1, VType.Int);
            Length(code);
            code.EmitLoad(1, VType.Int);
            code.EmitOp(JvmOpcode.Isub, 2, VType.Int);
            this.Of(code, 2);
          } else {
            this.CheckRange(code, 1, () => Length(code));
            this.New(code, () => code.EmitLoad(0, array), () => code.EmitLoad(1, VType.Int), () => code.EmitLoad(2, VType.Int));
          }

          code.EmitReturn(JvmOpcode.Areturn);

          void Length(JvmCodeBuilder of) {
            of.EmitLoad(0, array);
            of.EmitOp(JvmOpcode.Arraylength, 1, VType.Int);
          }
        }, isStatic: true);
      }

      /// <summary>A part of the view: from a start on, or a start and a length.</summary>
      public void Slice(JvmCodeBuilder caller, bool hasLength) {
        IrType[] parameters = hasLength ? [IrType.I32, IrType.I32] : [IrType.I32];
        this.Call(caller, "slice", parameters, this._view, code => {
          if (hasLength) {
            this.CheckRange(code, 1, () => this.Get(code, 0, LengthField));
            this.New(code, () => this.Get(code, 0, ArrayField), () => this.Index(code), () => code.EmitLoad(2, VType.Int));
          } else {
            code.EmitLoad(0, this._this);
            code.EmitLoad(1, VType.Int);
            this.Get(code, 0, LengthField);
            code.EmitLoad(1, VType.Int);
            code.EmitOp(JvmOpcode.Isub, 2, VType.Int);
            this.Slice(code, true);
          }

          code.EmitReturn(JvmOpcode.Areturn);
        });
      }

      private void New(JvmCodeBuilder code, params Action[] arguments) {
        code.EmitNew(this.Name);
        code.EmitDup();
        foreach (var argument in arguments)
          argument();

        code.EmitInvoke(JvmOpcode.Invokespecial, this.Name, "<init>", $"({this._arrayDescriptor}II)V", 3);
      }

      /// <summary>
      /// <c>if (start &gt; whole - length || (start | length) &lt; 0) throw …</c>: the difference overflows only for a negative
      /// length, which the second test refuses. The whole is read first, so that a null array fails as such.
      /// </summary>
      private void CheckRange(JvmCodeBuilder code, ushort start, Action whole) {
        var length = (ushort)(start + 1);
        var outside = code.DefineLabel();
        var inside = code.DefineLabel();
        code.EmitLoad(start, VType.Int);
        whole();
        code.EmitLoad(length, VType.Int);
        code.EmitOp(JvmOpcode.Isub, 2, VType.Int);
        code.EmitBranch(JvmOpcode.IfIcmpgt, outside);
        code.EmitLoad(start, VType.Int);
        code.EmitLoad(length, VType.Int);
        code.EmitOp(JvmOpcode.Ior, 2, VType.Int);
        code.EmitBranch(JvmOpcode.Ifge, inside);
        code.MarkLabel(outside);
        this._owner.Throw(code, IrExceptionClass.ArgumentOutOfRangeException, "Slice range is out of bounds.");
        code.MarkLabel(inside);
      }

      // --------------------------------------------------------- Elements

      public void Load(JvmCodeBuilder caller, bool isVolatile) => this.Call(caller, isVolatile ? "getVolatile" : "get", [IrType.I32], this._element, code => {
        var outside = this.CheckIndex(code);
        if (isVolatile)
          this.VolatileHandle(code);
        this.Get(code, 0, ArrayField);
        this.Index(code);
        if (isVolatile)
          code.EmitInvoke(JvmOpcode.Invokevirtual, VarHandleClass, "getVolatile", $"({this._arrayDescriptor}I){this._arrayDescriptor[1..]}", 2, this.TypeOf(this._element));
        else
          code.EmitOp(JvmTypeMapper.ArrayLoadOpcode(this._element), 2, this.TypeOf(this._element));
        code.EmitReturn(JvmTypeMapper.ReturnOpcode(this._element));
        ThrowOutside(code, outside);
      });

      public void Store(JvmCodeBuilder caller, bool isVolatile) => this.Call(caller, isVolatile ? "setVolatile" : "set", [IrType.I32, this._element], IrType.Void, code => {
        var outside = this.CheckIndex(code);
        if (isVolatile)
          this.VolatileHandle(code);
        this.Get(code, 0, ArrayField);
        this.Index(code);
        code.EmitLoad(2, this.TypeOf(this._element));
        if (isVolatile)
          code.EmitInvoke(JvmOpcode.Invokevirtual, VarHandleClass, "setVolatile", $"({this._arrayDescriptor}I{this._arrayDescriptor[1..]})V", 3);
        else
          code.EmitOp(JvmTypeMapper.ArrayStoreOpcode(this._element), 3);
        code.EmitReturn(JvmOpcode.Return);
        ThrowOutside(code, outside);
      });

      /// <summary>
      /// The <c>VarHandle</c> of the array type (#2049), the static final field the class initializer of the module made with
      /// <c>MethodHandles.arrayElementVarHandle</c>: its <c>getVolatile</c> and <c>setVolatile</c> are the volatile access to
      /// an array element (JLS §17.4, the access modes of <c>VarHandle</c>).
      /// </summary>
      private void VolatileHandle(JvmCodeBuilder code)
        => code.EmitStaticField(JvmOpcode.Getstatic, this._owner._internalClassName, this._owner._varHandleFields[this._arrayDescriptor], VarHandleDescriptor, VType.Object(this._pool.AddClass(VarHandleClass)));

      /// <summary><c>if (index &lt; 0 || index &gt;= length)</c> goes to the label returned.</summary>
      private JvmLabel CheckIndex(JvmCodeBuilder code) {
        var outside = code.DefineLabel();
        code.EmitLoad(1, VType.Int);
        code.EmitBranch(JvmOpcode.Iflt, outside);
        code.EmitLoad(1, VType.Int);
        this.Get(code, 0, LengthField);
        code.EmitBranch(JvmOpcode.IfIcmpge, outside);
        return outside;
      }

      private static void ThrowOutside(JvmCodeBuilder code, JvmLabel outside) {
        code.MarkLabel(outside);
        ThrowIndexOutOfBounds(code, "Span index out of range.");
      }

      /// <summary>The index into the array of the index in slot 1.</summary>
      private void Index(JvmCodeBuilder code) {
        this.Get(code, 0, OffsetField);
        code.EmitLoad(1, VType.Int);
        code.EmitOp(JvmOpcode.Iadd, 2, VType.Int);
      }

      /// <summary>A field of the view in a slot.</summary>
      private void Get(JvmCodeBuilder code, ushort slot, string field) {
        code.EmitLoad(slot, this._this);
        this.Field(code, field);
      }

      private void Field(JvmCodeBuilder code, string field) {
        if (field == ArrayField)
          code.EmitField(JvmOpcode.Getfield, this.Name, field, this._arrayDescriptor, this.TypeOf(this._array));
        else
          code.EmitField(JvmOpcode.Getfield, this.Name, field, "I", VType.Int);
      }

      // --------------------------------------------------------- Words of a view of bytes

      /// <summary>Reads a word of 2, 4 or 8 bytes at an index, a signed integer.</summary>
      public void LoadWord(JvmCodeBuilder caller, IrType word, bool isLittle) => this.Call(caller, WordMethod("get", word, isLittle), [IrType.I32], word, code => {
        this.CheckWord(code, word);
        var hasHandle = this._owner.HasWordHandle(word, isLittle);
        if (hasHandle)
          this._owner.EmitWordHandle(code, word, isLittle);
        this.Get(code, 0, ArrayField);
        this.Index(code);
        if (hasHandle)
          EmitWordGet(code, word);
        else
          EmitWordOfBytes(code, word, isLittle);
        code.EmitReturn(JvmTypeMapper.ReturnOpcode(word));
      });

      /// <summary>Writes a word of 2, 4 or 8 bytes at an index, all of it or nothing.</summary>
      public void StoreWord(JvmCodeBuilder caller, IrType word, bool isLittle) => this.Call(caller, WordMethod("set", word, isLittle), [IrType.I32, word], IrType.Void, code => {
        this.CheckWord(code, word);
        var hasHandle = this._owner.HasWordHandle(word, isLittle);
        if (hasHandle)
          this._owner.EmitWordHandle(code, word, isLittle);
        this.Get(code, 0, ArrayField);
        this.Index(code);
        code.EmitLoad(2, this.TypeOf(word));
        if (hasHandle)
          EmitWordSet(code, word);
        else
          EmitBytesOfWord(code, word, isLittle);
        code.EmitReturn(JvmOpcode.Return);
      });

      private static string WordMethod(string access, IrType word, bool isLittle)
        => access + (word.Size switch { 2 => "Short", 4 => "Int", _ => "Long" }) + (isLittle ? "LE" : "BE");

      private void CheckWord(JvmCodeBuilder code, IrType word) {
        var outside = code.DefineLabel();
        var inside = code.DefineLabel();
        code.EmitLoad(1, VType.Int);
        code.EmitBranch(JvmOpcode.Iflt, outside);
        code.EmitLoad(1, VType.Int);
        this.Get(code, 0, LengthField);
        code.EmitConstInt(word.Size);
        code.EmitOp(JvmOpcode.Isub, 2, VType.Int);
        code.EmitBranch(JvmOpcode.IfIcmple, inside);
        code.MarkLabel(outside);
        this._owner.Throw(code, IrExceptionClass.ArgumentOutOfRangeException, "Byte view access out of range.");
        code.MarkLabel(inside);
      }

      // --------------------------------------------------------- Whole views

      /// <summary>Copies the view into another one, which may overlap it: a shorter one is refused, by an exception or by the result.</summary>
      public void Copy(JvmCodeBuilder caller, bool isTry) => this.Call(caller, isTry ? "tryCopyTo" : "copyTo", [this._view], isTry ? IrType.Bool : IrType.Void, code => {
        var fits = code.DefineLabel();
        this.Get(code, 0, LengthField);
        this.Get(code, 1, LengthField);
        code.EmitBranch(JvmOpcode.IfIcmple, fits);
        if (isTry) {
          code.EmitConstInt(0);
          code.EmitReturn(JvmOpcode.Ireturn);
        } else
          this._owner.Throw(code, IrExceptionClass.ArgumentOutOfRangeException, "Destination span is shorter than source span.");

        code.MarkLabel(fits);
        this.CopyElements(code, () => {
          this.Get(code, 1, ArrayField);
          this.Get(code, 1, OffsetField);
        });
        if (isTry)
          code.EmitConstInt(1);
        code.EmitReturn(isTry ? JvmOpcode.Ireturn : JvmOpcode.Return);
      });

      private void CopyElements(JvmCodeBuilder code, Action target) {
        this.Get(code, 0, ArrayField);
        this.Get(code, 0, OffsetField);
        target();
        this.Get(code, 0, LengthField);
        code.EmitInvoke(JvmOpcode.Invokestatic, "java/lang/System", "arraycopy", "(Ljava/lang/Object;ILjava/lang/Object;II)V", 5);
      }

      public void ToArray(JvmCodeBuilder caller) => this.Call(caller, "toArray", [], this._array, code => {
        var array = this.TypeOf(this._array);
        var copy = code.AllocateLocal(array);
        this.Get(code, 0, LengthField);
        this._owner.EmitArrayAlloc(code, this._element, this._arrayDescriptor);
        code.EmitStore(copy, array);
        this.CopyElements(code, () => {
          code.EmitLoad(copy, array);
          code.EmitConstInt(0);
        });
        code.EmitLoad(copy, array);
        code.EmitReturn(JvmOpcode.Areturn);
      });

      public void Fill(JvmCodeBuilder caller) => this.Call(caller, "fill", [this._element], IrType.Void, code => {
        this.Get(code, 0, ArrayField);
        this.Get(code, 0, OffsetField);
        this.Get(code, 0, OffsetField);
        this.Get(code, 0, LengthField);
        code.EmitOp(JvmOpcode.Iadd, 2, VType.Int);
        code.EmitLoad(1, this.TypeOf(this._element));
        code.EmitInvoke(JvmOpcode.Invokestatic, "java/util/Arrays", "fill", $"({this._arrayDescriptor}II{this._arrayDescriptor[1..]})V", 4);
        code.EmitReturn(JvmOpcode.Return);
      });

      /// <summary>Whether two views have equal elements, by the equality .NET has for them: a NaN is equal to a NaN and both zeros are.</summary>
      public void AreEqual(JvmCodeBuilder caller) => this.Call(caller, "contentEquals", [this._view], IrType.Bool, code => {
        var at = code.AllocateLocal(VType.Int);
        var next = code.DefineLabel();
        var equal = code.DefineLabel();
        var different = code.DefineLabel();
        this.Get(code, 0, LengthField);
        this.Get(code, 1, LengthField);
        code.EmitBranch(JvmOpcode.IfIcmpne, different);
        code.EmitConstInt(0);
        code.EmitStore(at, VType.Int);
        code.MarkLabel(next);
        code.EmitLoad(at, VType.Int);
        this.Get(code, 0, LengthField);
        code.EmitBranch(JvmOpcode.IfIcmpge, equal);
        for (ushort side = 0; side < 2; ++side) {
          this.Get(code, side, ArrayField);
          this.Get(code, side, OffsetField);
          code.EmitLoad(at, VType.Int);
          code.EmitOp(JvmOpcode.Iadd, 2, VType.Int);
          code.EmitOp(JvmTypeMapper.ArrayLoadOpcode(this._element), 2, this.TypeOf(this._element));
        }

        this._owner.EmitFieldEqualityBranchOnMismatch(code, this._pool, this._element, different);
        code.EmitLoad(at, VType.Int);
        code.EmitConstInt(1);
        code.EmitOp(JvmOpcode.Iadd, 2, VType.Int);
        code.EmitStore(at, VType.Int);
        code.EmitGoto(next);
        code.MarkLabel(equal);
        code.EmitConstInt(1);
        code.EmitReturn(JvmOpcode.Ireturn);
        code.MarkLabel(different);
        code.EmitConstInt(0);
        code.EmitReturn(JvmOpcode.Ireturn);
      });

    }

    private sealed partial class MethodContext {

      /// <summary>A view of an array or of a view, or a part of one; a view of all of a view is that view.</summary>
      private void EmitViewSlice(IrIntrinsic intrinsic) {
        foreach (var argument in intrinsic.Arguments)
          this.EmitExpr(argument);

        var view = this._owner.ViewClassOf(intrinsic.Type.Element!);
        var range = intrinsic.Arguments.Count - 1;
        if (intrinsic.Arguments[0].Type.IsArray)
          view.Of(this.Code, range);
        else if (range > 0)
          view.Slice(this.Code, range == 2);
      }

      private void EmitViewLoad(IrExpr view, IrExpr index) {
        var element = view.Type.Element!;
        this.EmitExpr(view);
        this.EmitExpr(index);
        this._owner.ViewClassOf(element).Load(this.Code, view.Type.IsVolatile);
        if (element.Integral.Representation != IrType.U8)
          return;

        this.Code.EmitConstInt(0xFF);
        this.Code.EmitOp(JvmOpcode.Iand, 2, VType.Int);
      }

      private void EmitViewStore(IrExpr view, IrExpr index, IrExpr value) {
        this.EmitExpr(view);
        this.EmitExpr(index);
        this.EmitExpr(value);
        this._owner.ViewClassOf(view.Type.Element!).Store(this.Code, view.Type.IsVolatile);
      }

      private void EmitViewCopy(IrExpr source, IrExpr target, bool tryCopy) {
        this.EmitExpr(source);
        this.EmitExpr(target);
        this._owner.ViewClassOf(source.Type.Element!).Copy(this.Code, tryCopy);
      }

      private void EmitViewFill(IrExpr view, IrExpr value) {
        this.EmitExpr(view);
        this.EmitExpr(value);
        this._owner.ViewClassOf(view.Type.Element!).Fill(this.Code);
      }

      private void EmitViewEqual(IrExpr left, IrExpr right) {
        this.EmitExpr(left);
        this.EmitExpr(right);
        this._owner.ViewClassOf(left.Type.Element!).AreEqual(this.Code);
      }

      private void EmitViewToArray(IrExpr view) {
        this.EmitExpr(view);
        this._owner.ViewClassOf(view.Type.Element!).ToArray(this.Code);
      }

    }

  }

}
