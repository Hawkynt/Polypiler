using System.Collections.Generic;
using System.Globalization;
using System.Linq;
using Polypiler.Core.Backends.Jvm.Bytecode;
using Polypiler.Core.Backends.Jvm.ClassFile;
using Polypiler.Core.IR;

namespace Polypiler.Core.Backends.Jvm;

/// <summary>
/// Lazy sequences (#4400). A sequence is an <c>Iterable</c> whose <c>cursor()</c> gives a cursor, an <c>Iterator</c> with the
/// methods <c>advance</c> and <c>close</c> and the value in the field <c>current</c>. An iterator function gives an object of a
/// class of its own, which is both, and whose <c>advance</c> is the body: a yield leaves it, and the next call goes on there.
/// </summary>
public static partial class JvmEmitter {

  private const string AdvanceMethod = "advance";
  private const string CloseMethod = "close";
  private const string CursorMethod = "cursor";
  private const string CurrentField = "current";
  private const string StateField = "state";
  private const string ClosingField = "closing";

  /// <summary>The state of a cursor that runs, has ended or is closed. 0 is one that has not begun, and any other number the yield it waits at.</summary>
  private const int EndedState = -1;

  private sealed partial class ModuleEmitter {

    private string EnsureSequenceInterface(IrType element) {
      var name = this._names.SequenceInterfaceName(element);
      if (this._extraClasses.ContainsKey(name + ".class"))
        return name;

      var pool = this.NewPool();
      var writer = new ClassFileWriter(pool, this._profile.MajorVersion, name,
        ClassFileWriter.AccPublic | ClassFileWriter.AccInterface | ClassFileWriter.AccAbstract, "java/lang/Object", ["java/lang/Iterable"]);
      var cursorClass = this.EnsureCursorClass(element);
      writer.AddMethod(new(ClassFileWriter.AccPublic | ClassFileWriter.AccAbstract, CursorMethod, $"()L{cursorClass};", null));

      var self = VType.Object(pool.AddClass(name));
      var iterator = new JvmCodeBuilder(pool, [self]);
      iterator.EmitLoad(0, self);
      iterator.EmitInvokeInterface(name, CursorMethod, $"()L{cursorClass};", 0, 0, VType.Object(pool.AddClass(cursorClass)));
      iterator.EmitReturn(JvmOpcode.Areturn);
      writer.AddMethod(new(ClassFileWriter.AccPublic, "iterator", "()Ljava/util/Iterator;", iterator.Build()));
      this.RegisterExtraClass(name, writer.ToBytes());
      return name;
    }

    /// <summary>The abstract class of the cursors over values of a type. Java reads it as an iterator; a loop of the module takes the value from its field, without a box.</summary>
    private string EnsureCursorClass(IrType element) {
      const string ahead = "ahead";
      var name = this._names.CursorClassName(element);
      if (this._extraClasses.ContainsKey(name + ".class"))
        return name;

      var pool = this.NewPool();
      var writer = new ClassFileWriter(pool, this._profile.MajorVersion, name,
        ClassFileWriter.AccPublic | ClassFileWriter.AccAbstract | ClassFileWriter.AccSuper, "java/lang/Object", ["java/util/Iterator"]);
      var self = VType.Object(pool.AddClass(name));
      writer.AddField(new(ClassFileWriter.AccPublic, CurrentField, this._names.Descriptor(element)));
      // What hasNext() has found, until next() takes it: 0 not asked, 1 a value, 2 the end.
      writer.AddField(new(ClassFileWriter.AccPrivate, ahead, "I"));
      writer.AddMethod(new(ClassFileWriter.AccPublic | ClassFileWriter.AccAbstract, AdvanceMethod, "()Z", null));
      writer.AddMethod(new(ClassFileWriter.AccPublic | ClassFileWriter.AccAbstract, CloseMethod, "()V", null));

      var constructor = new JvmCodeBuilder(pool, [self], isConstructor: true);
      constructor.EmitLoad(0, self);
      constructor.EmitInvoke(JvmOpcode.Invokespecial, "java/lang/Object", "<init>", "()V", 0);
      constructor.EmitReturn(JvmOpcode.Return);
      writer.AddMethod(new(ClassFileWriter.AccPublic, "<init>", "()V", constructor.Build()));

      var hasNext = new JvmCodeBuilder(pool, [self]);
      var (asked, ended, found) = (hasNext.DefineLabel(), hasNext.DefineLabel(), hasNext.DefineLabel());
      hasNext.EmitLoad(0, self);
      hasNext.EmitField(JvmOpcode.Getfield, name, ahead, "I", VType.Int);
      hasNext.EmitBranch(JvmOpcode.Ifne, asked);
      hasNext.EmitLoad(0, self);
      hasNext.EmitLoad(0, self);
      hasNext.EmitInvoke(JvmOpcode.Invokevirtual, name, AdvanceMethod, "()Z", 0, VType.Int);
      hasNext.EmitBranch(JvmOpcode.Ifeq, ended);
      hasNext.EmitConstInt(1);
      hasNext.EmitGoto(found);
      hasNext.MarkLabel(ended);
      hasNext.EmitConstInt(2);
      hasNext.MarkLabel(found);
      hasNext.EmitField(JvmOpcode.Putfield, name, ahead, "I", VType.Int);
      hasNext.MarkLabel(asked);
      hasNext.EmitLoad(0, self);
      hasNext.EmitField(JvmOpcode.Getfield, name, ahead, "I", VType.Int);
      hasNext.EmitConstInt(1);
      hasNext.EmitOp(JvmOpcode.Iand, 2, VType.Int);
      hasNext.EmitReturn(JvmOpcode.Ireturn);
      writer.AddMethod(new(ClassFileWriter.AccPublic, "hasNext", "()Z", hasNext.Build()));

      var next = new MethodContext(this, pool, [], element, receiver: (name, null));
      var given = next.Code.DefineLabel();
      next.Code.EmitLoad(0, self);
      next.Code.EmitInvoke(JvmOpcode.Invokevirtual, name, "hasNext", "()Z", 0, VType.Int);
      next.Code.EmitBranch(JvmOpcode.Ifne, given);
      next.Code.EmitNew("java/util/NoSuchElementException");
      next.Code.EmitDup();
      next.Code.EmitInvoke(JvmOpcode.Invokespecial, "java/util/NoSuchElementException", "<init>", "()V", 0);
      next.Code.EmitAthrow();
      next.Code.MarkLabel(given);
      next.Code.EmitLoad(0, self);
      next.Code.EmitConstInt(0);
      next.Code.EmitField(JvmOpcode.Putfield, name, ahead, "I", VType.Int);
      next.Code.EmitLoad(0, self);
      next.Code.EmitField(JvmOpcode.Getfield, name, CurrentField, this._names.Descriptor(element), next.VTypeOf(element));
      next.EmitBoxPublic(element);
      next.Code.EmitReturn(JvmOpcode.Areturn);
      writer.AddMethod(new(ClassFileWriter.AccPublic, "next", "()Ljava/lang/Object;", next.Code.Build()));
      this.RegisterExtraClass(name, writer.ToBytes());
      return name;
    }

    /// <summary>The body of a function or a method: that of the source, or of an iterator the making of its sequence.</summary>
    private MethodContext EmitBody(ConstantPool pool, IrFunction function, string? receiver) {
      (string, IrLocal?)? self = receiver is null ? null : (receiver, function.Parameters[0]);
      if (!IrSequences.IsIterator(function))
        return this.EmitExecutableBody(pool, function.Parameters, function.Locals, function.ReturnType, function.Body, self, isConstructor: false);

      var name = this.EmitIteratorClass(function);
      var context = new MethodContext(this, pool, function.Parameters, function.ReturnType, self);
      context.Code.EmitNew(name);
      context.Code.EmitDup();
      foreach (var parameter in function.Parameters) {
        context.Code.EmitLoad(context.SlotOf(parameter), context.VTypeOf(parameter.Type));
        if (parameter.Type.IsStruct)
          this.EmitStructCopyCall(context.Code, parameter.Type.StructType!);
      }

      context.Code.EmitInvoke(JvmOpcode.Invokespecial, name, "<init>", this.ConstructorDescriptor(function), function.Parameters.Count);
      context.Code.EmitReturn(JvmOpcode.Areturn);
      return context;
    }

    private string ConstructorDescriptor(IrFunction iterator) => this._names.MethodDescriptor([.. iterator.Parameters.Select(parameter => parameter.Type)], IrType.Void);

    /// <summary>The class of the sequences of an iterator function, which are their own cursors: a restartable one gives a new object for every enumeration.</summary>
    private string EmitIteratorClass(IrFunction function) {
      var element = function.ReturnType.Element!;
      var sequence = this.EnsureSequenceInterface(element);
      var cursor = this.EnsureCursorClass(element);
      var name = this.NextSyntheticName("Iter_" + JvmTypeMapper.SanitizeIdentifier(function.Name) + "_");
      var pool = this.NewPool();
      var writer = new ClassFileWriter(pool, this._profile.MajorVersion, name, ClassFileWriter.AccPublic | ClassFileWriter.AccFinal | ClassFileWriter.AccSuper, cursor, [sequence]);
      var self = VType.Object(pool.AddClass(name));
      var parameters = function.Parameters.Select((parameter, index) => (Local: parameter, Field: "p" + index.ToString(CultureInfo.InvariantCulture), Descriptor: this._names.Descriptor(parameter.Type), Type: this._names.VerificationType(parameter.Type, pool))).ToList();
      foreach (var parameter in parameters)
        writer.AddField(new(ClassFileWriter.AccPrivate | ClassFileWriter.AccFinal, parameter.Field, parameter.Descriptor));
      writer.AddField(new(ClassFileWriter.AccPrivate, StateField, "I"));

      var constructor = new JvmCodeBuilder(pool, [self, .. parameters.Select(parameter => parameter.Type)], isConstructor: true);
      constructor.EmitLoad(0, self);
      constructor.EmitInvoke(JvmOpcode.Invokespecial, cursor, "<init>", "()V", 0);
      var slot = 1;
      foreach (var parameter in parameters) {
        constructor.EmitLoad(0, self);
        constructor.EmitLoad((ushort)slot, parameter.Type);
        constructor.EmitField(JvmOpcode.Putfield, name, parameter.Field, parameter.Descriptor, parameter.Type);
        slot += parameter.Type.Slots;
      }

      constructor.EmitReturn(JvmOpcode.Return);
      writer.AddMethod(new(ClassFileWriter.AccPublic, "<init>", this.ConstructorDescriptor(function), constructor.Build()));

      var open = new JvmCodeBuilder(pool, [self]);
      if (function.ReturnType.Restartable) {
        open.EmitNew(name);
        open.EmitDup();
        foreach (var parameter in parameters) {
          open.EmitLoad(0, self);
          open.EmitField(JvmOpcode.Getfield, name, parameter.Field, parameter.Descriptor, parameter.Type);
        }

        open.EmitInvoke(JvmOpcode.Invokespecial, name, "<init>", this.ConstructorDescriptor(function), parameters.Count);
      } else {
        open.EmitLoad(0, self);
      }

      open.EmitReturn(JvmOpcode.Areturn);
      writer.AddMethod(new(ClassFileWriter.AccPublic, CursorMethod, $"()L{cursor};", open.Build()));

      var body = new MethodContext(this, pool, [], function.ReturnType, receiver: (name, null));
      body.PrepareBodyStorage([], [.. function.Parameters, .. function.Locals], function.Body);
      var pending = body.EmitIteratorBody(function.Body, () => {
        foreach (var parameter in parameters)
          body.EmitBegin(parameter.Local, () => {
            body.Code.EmitLoad(0, self);
            body.Code.EmitField(JvmOpcode.Getfield, name, parameter.Field, parameter.Descriptor, parameter.Type);
            if (parameter.Local.Type.Integral.Representation == IrType.U8) {
              body.Code.EmitConstInt(0xFF);
              body.Code.EmitOp(JvmOpcode.Iand, 2, VType.Int);
            } else if (parameter.Local.Type.IsStruct) {
              this.EmitStructCopyCall(body.Code, parameter.Local.Type.StructType!);
            }
          });
      }, writer.AddField);
      writer.AddMethod(new(ClassFileWriter.AccPublic, AdvanceMethod, "()Z", body.Code.Build()));
      if (pending.Contains(true))
        writer.AddField(new(ClassFileWriter.AccPrivate, ClosingField, "Z"));

      writer.AddMethod(new(ClassFileWriter.AccPublic, CloseMethod, "()V", CloseCode(pool, name, self, pending)));
      this.RegisterExtraClass(name, writer.ToBytes());
      return name;
    }

    /// <summary>The method that closes the cursor of an iterator function: where it waits inside a try with something to run, the body goes on once more and leaves.</summary>
    /// <param name="pending">For each yield, from state 1 on, whether something has to run.</param>
    private static JvmMethodCode CloseCode(ConstantPool pool, string name, VType self, IReadOnlyList<bool> pending) {
      var code = new JvmCodeBuilder(pool, [self]);
      if (pending.Contains(true)) {
        var (leaves, ends) = (code.DefineLabel(), code.DefineLabel());
        code.EmitLoad(0, self);
        code.EmitField(JvmOpcode.Getfield, name, StateField, "I", VType.Int);
        code.EmitTableSwitch(ends, 1, [.. pending.Select(runs => runs ? leaves : ends)]);
        code.MarkLabel(leaves);
        code.EmitLoad(0, self);
        code.EmitConstInt(1);
        code.EmitField(JvmOpcode.Putfield, name, ClosingField, "Z", VType.Int);
        code.EmitLoad(0, self);
        code.EmitInvoke(JvmOpcode.Invokevirtual, name, AdvanceMethod, "()Z", 0, VType.Int);
        code.EmitPop();
        code.EmitReturn(JvmOpcode.Return);
        code.MarkLabel(ends);
      }

      code.EmitLoad(0, self);
      code.EmitConstInt(EndedState);
      code.EmitField(JvmOpcode.Putfield, name, StateField, "I", VType.Int);
      code.EmitReturn(JvmOpcode.Return);
      return code.Build();
    }

    /// <summary>The class of an array as a sequence, its own cursor too: every enumeration has a new object and reads an element when it is reached.</summary>
    private string EnsureArraySequenceClass(IrType element) {
      const string array = "array";
      const string index = "index";
      var name = this._names.ArraySequenceClassName(element);
      if (this._extraClasses.ContainsKey(name + ".class"))
        return name;

      var cursor = this.EnsureCursorClass(element);
      var pool = this.NewPool();
      var writer = new ClassFileWriter(pool, this._profile.MajorVersion, name, ClassFileWriter.AccPublic | ClassFileWriter.AccFinal | ClassFileWriter.AccSuper, cursor, [this.EnsureSequenceInterface(element)]);
      var self = VType.Object(pool.AddClass(name));
      var descriptor = this._names.Descriptor(IrType.Array(element));
      var type = this._names.VerificationType(IrType.Array(element), pool);
      writer.AddField(new(ClassFileWriter.AccPrivate | ClassFileWriter.AccFinal, array, descriptor));
      writer.AddField(new(ClassFileWriter.AccPrivate, index, "I"));

      var constructor = new JvmCodeBuilder(pool, [self, type], isConstructor: true);
      constructor.EmitLoad(0, self);
      constructor.EmitInvoke(JvmOpcode.Invokespecial, cursor, "<init>", "()V", 0);
      constructor.EmitLoad(0, self);
      constructor.EmitLoad(1, type);
      constructor.EmitField(JvmOpcode.Putfield, name, array, descriptor, type);
      constructor.EmitReturn(JvmOpcode.Return);
      writer.AddMethod(new(ClassFileWriter.AccPublic, "<init>", $"({descriptor})V", constructor.Build()));

      var open = new JvmCodeBuilder(pool, [self]);
      open.EmitNew(name);
      open.EmitDup();
      open.EmitLoad(0, self);
      open.EmitField(JvmOpcode.Getfield, name, array, descriptor, type);
      open.EmitInvoke(JvmOpcode.Invokespecial, name, "<init>", $"({descriptor})V", 1);
      open.EmitReturn(JvmOpcode.Areturn);
      writer.AddMethod(new(ClassFileWriter.AccPublic, CursorMethod, $"()L{cursor};", open.Build()));

      var advance = new MethodContext(this, pool, [], IrType.Bool, receiver: (name, null));
      var ended = advance.Code.DefineLabel();
      var at = advance.Code.AllocateLocal(VType.Int);
      advance.Code.EmitLoad(0, self);
      advance.Code.EmitField(JvmOpcode.Getfield, name, index, "I", VType.Int);
      advance.Code.EmitStore(at, VType.Int);
      advance.Code.EmitLoad(at, VType.Int);
      advance.Code.EmitLoad(0, self);
      advance.Code.EmitField(JvmOpcode.Getfield, name, array, descriptor, type);
      advance.Code.EmitOp(JvmOpcode.Arraylength, 1, VType.Int);
      advance.Code.EmitBranch(JvmOpcode.IfIcmpge, ended);
      advance.Code.EmitLoad(0, self);
      advance.Code.EmitLoad(0, self);
      advance.Code.EmitField(JvmOpcode.Getfield, name, array, descriptor, type);
      advance.Code.EmitLoad(at, VType.Int);
      advance.EmitElement(element);
      advance.Code.EmitField(JvmOpcode.Putfield, cursor, CurrentField, this._names.Descriptor(element), advance.VTypeOf(element));
      advance.Code.EmitLoad(0, self);
      advance.Code.EmitLoad(at, VType.Int);
      advance.Code.EmitConstInt(1);
      advance.Code.EmitOp(JvmOpcode.Iadd, 2, VType.Int);
      advance.Code.EmitField(JvmOpcode.Putfield, name, index, "I", VType.Int);
      advance.Code.EmitConstInt(1);
      advance.Code.EmitReturn(JvmOpcode.Ireturn);
      advance.Code.MarkLabel(ended);
      advance.Code.EmitConstInt(0);
      advance.Code.EmitReturn(JvmOpcode.Ireturn);
      writer.AddMethod(new(ClassFileWriter.AccPublic, AdvanceMethod, "()Z", advance.Code.Build()));

      var close = new JvmCodeBuilder(pool, [self]);
      close.EmitLoad(0, self);
      close.EmitConstInt(int.MaxValue);
      close.EmitField(JvmOpcode.Putfield, name, index, "I", VType.Int);
      close.EmitReturn(JvmOpcode.Return);
      writer.AddMethod(new(ClassFileWriter.AccPublic, CloseMethod, "()V", close.Build()));
      this.RegisterExtraClass(name, writer.ToBytes());
      return name;
    }

    private sealed partial class MethodContext {

      /// <summary>The yields of the iterator function whose body this is, each with whether something has to run when its cursor is closed there.</summary>
      private readonly List<(JvmSuspension Place, bool IsPending)> _yields = [];

      private VType Self => VType.Object(this.Pool.AddClass(this._receiverInternalName!));

      /// <summary>Writes the method that gives the next value of an iterator function: whether there is one.</summary>
      /// <param name="body">The body of the function.</param>
      /// <param name="begin">Writes what comes before the body when it runs first.</param>
      /// <param name="addField">Adds a field that keeps a local over a yield.</param>
      /// <returns>For each yield whether something has to run when the cursor is closed there.</returns>
      public IReadOnlyList<bool> EmitIteratorBody(IrBlock body, System.Action begin, System.Action<JvmFieldDef> addField) {
        var name = this._receiverInternalName!;
        var dispatch = this.Code.DefineLabel();
        var first = this.Code.BeginSuspension();
        this.Code.EmitGoto(dispatch);
        this.Code.MarkResumption(first);
        begin();
        this.EmitStmt(body);
        this.EmitYieldBreak();

        // While the body runs the cursor counts as ended, which it stays where an exception leaves the body.
        this.Code.MarkLabel(dispatch);
        var ended = this.Code.DefineLabel();
        this.Code.EmitLoad(0, this.Self);
        this.Code.EmitField(JvmOpcode.Getfield, name, StateField, "I", VType.Int);
        this.EmitState(EndedState);
        this.Code.EmitTableSwitch(ended, 0, [first.Enter, .. this._yields.Select(yield => yield.Place.Enter)]);
        this.Code.MarkLabel(ended);
        this.EmitGiven(false);
        this.Code.EmitEntry(first);
        foreach (var (place, _) in this._yields)
          this.Code.EmitEntry(place);

        var fields = new HashSet<ushort>();
        this.Code.KeepLocals([.. this._yields.Select(yield => yield.Place)], (slot, type) => {
          var descriptor = type.Tag switch {
            VType.IntegerTag => "I",
            VType.LongTag => "J",
            VType.FloatTag => "F",
            VType.DoubleTag => "D",
            _ => this.Pool.ClassName(type.ClassIndex) is var held && held.StartsWith('[') ? held : $"L{held};"
          };
          var field = "l" + slot.ToString(CultureInfo.InvariantCulture);
          if (fields.Add(slot))
            addField(new(ClassFileWriter.AccPrivate, field, descriptor));

          return this.Pool.AddFieldref(name, field, descriptor);
        });
        return [.. this._yields.Select(yield => yield.IsPending)];
      }

      private void EmitState(int state) {
        this.Code.EmitLoad(0, this.Self);
        this.Code.EmitConstInt(state);
        this.Code.EmitField(JvmOpcode.Putfield, this._receiverInternalName!, StateField, "I", VType.Int);
      }

      private void EmitGiven(bool isGiven) {
        this.Code.EmitConstInt(isGiven ? 1 : 0);
        this.Code.EmitReturn(JvmOpcode.Ireturn);
      }

      private void EmitYield(IrYield produced) {
        var element = this._returnType.Element!;
        this.Code.EmitLoad(0, this.Self);
        this.EmitExpr(produced.Value);
        this.Code.EmitField(JvmOpcode.Putfield, this._owner.EnsureCursorClass(element), CurrentField, this.Names.Descriptor(element), this.VTypeOf(element));
        if (!this.Code.IsReachable)
          return;

        var place = this.Code.BeginSuspension();
        this._yields.Add((place, this.HasPending(0)));
        this.EmitState(this._yields.Count);
        this.EmitGiven(true);
        this.Code.MarkResumption(place);
        if (!this.HasPending(0))
          return;

        var goesOn = this.Code.DefineLabel();
        this.Code.EmitLoad(0, this.Self);
        this.Code.EmitField(JvmOpcode.Getfield, this._receiverInternalName!, ClosingField, "Z", VType.Int);
        this.Code.EmitBranch(JvmOpcode.Ifeq, goesOn);
        this.EmitYieldBreak();
        this.Code.MarkLabel(goesOn);
      }

      private void EmitYieldBreak() {
        this.EmitEnclosingFinallies(0);
        this.EmitGiven(false);
      }

      private void EmitYieldFrom(IrYieldFrom delegated) {
        var element = new IrLocal("element", delegated.Sequence.Type.Element!);
        this.BindLocal(element);
        this.EmitForEachSequence(new(element, delegated.Sequence, new IrBlock([new IrYield(new IrLocalRef(element))])));
      }

      private void EmitArraySequence(IrArraySequence sequence) {
        var name = this._owner.EnsureArraySequenceClass(sequence.Type.Element!);
        var type = this.VTypeOf(sequence.Array.Type);
        var slot = this.Code.AllocateLocal(type);
        this.EmitExpr(sequence.Array);
        this.Code.EmitStore(slot, type);
        this.Code.EmitNew(name);
        this.Code.EmitDup();
        this.Code.EmitLoad(slot, type);
        this.Code.EmitInvoke(JvmOpcode.Invokespecial, name, "<init>", $"({this.Names.Descriptor(sequence.Array.Type)})V", 1);
      }

      private void EmitForEachSequence(IrForEachSequence loop) {
        if (loop.Sequence is IrArraySequence { Array: var array })
          this.EmitForEachElement(loop, array);
        else
          this.EmitForEachValue(loop);
      }

      /// <summary>A loop over an array as a sequence: each element is read when the loop reaches it.</summary>
      private void EmitForEachElement(IrForEachSequence loop, IrExpr array) {
        var type = this.VTypeOf(array.Type);
        var (walked, index) = (this.Code.AllocateLocal(type), this.Code.AllocateLocal(VType.Int));
        this.EmitExpr(array);
        this.Code.EmitStore(walked, type);
        this.Code.EmitConstInt(0);
        this.Code.EmitStore(index, VType.Int);

        var (condition, next, end) = (this.Code.DefineLabel(), this.Code.DefineLabel(), this.Code.DefineLabel());
        this.Code.MarkLabel(condition);
        this.Code.EmitLoad(index, VType.Int);
        this.Code.EmitLoad(walked, type);
        this.Code.EmitOp(JvmOpcode.Arraylength, 1, VType.Int);
        this.Code.EmitBranch(JvmOpcode.IfIcmpge, end);
        this.EmitBegin(loop.Element, () => {
          this.Code.EmitLoad(walked, type);
          this.Code.EmitLoad(index, VType.Int);
          this.EmitElement(array.Type.Element!);
        });
        this._controls.Push((end, next, this._tries.Count));
        this.EmitStmt(loop.Body);
        this._controls.Pop();
        this.Code.MarkLabel(next);
        this.Code.EmitIncrement(index, 1);
        this.Code.EmitGoto(condition);
        this.Code.MarkLabel(end);
      }

      /// <summary>Loads the element of the array and the index on the stack.</summary>
      public void EmitElement(IrType element) {
        this.Code.EmitOp(JvmTypeMapper.ArrayLoadOpcode(element), 2, this.VTypeOf(element));
        this.EmitOwn(element);
      }

      /// <summary>Makes of a value just read from an array or a field that of the local: the bits of a byte, the copy of a struct.</summary>
      private void EmitOwn(IrType type) {
        if (type.Integral.Representation == IrType.U8) {
          this.Code.EmitConstInt(0xFF);
          this.Code.EmitOp(JvmOpcode.Iand, 2, VType.Int);
        } else if (type.IsStruct) {
          this._owner.EmitStructCopyCall(this.Code, type.StructType!);
        }
      }

      /// <summary>A loop over the cursor of a sequence, which it closes however it ends.</summary>
      private void EmitForEachValue(IrForEachSequence loop) {
        var element = loop.Sequence.Type.Element!;
        var name = this._owner.EnsureCursorClass(element);
        var type = VType.Object(this.Pool.AddClass(name));
        var cursor = this.Code.AllocateLocal(type);
        this.EmitExpr(loop.Sequence);
        this.Code.EmitInvokeInterface(this._owner.EnsureSequenceInterface(element), CursorMethod, $"()L{name};", 0, 0, type);
        this.Code.EmitStore(cursor, type);

        void Close() {
          this.Code.EmitLoad(cursor, type);
          this.Code.EmitInvoke(JvmOpcode.Invokevirtual, name, CloseMethod, "()V", 0);
        }

        var (next, covered, left, end) = (this.Code.DefineLabel(), this.Code.DefineLabel(), this.Code.DefineLabel(), this.Code.DefineLabel());
        // A cursor that throws or ends has closed itself, so the body alone is covered.
        this.Code.MarkLabel(next);
        this.Code.EmitLoad(cursor, type);
        this.Code.EmitInvoke(JvmOpcode.Invokevirtual, name, AdvanceMethod, "()Z", 0, VType.Int);
        this.Code.EmitBranch(JvmOpcode.Ifeq, end);
        this.EmitBegin(loop.Element, () => {
          this.Code.EmitLoad(cursor, type);
          this.Code.EmitField(JvmOpcode.Getfield, name, CurrentField, this.Names.Descriptor(element), this.VTypeOf(element));
          this.EmitOwn(element);
        });

        var scope = new TryScope(Close);
        this._tries.Add(scope);
        this.Code.MarkLabel(covered);
        this._controls.Push((left, next, this._tries.Count));
        this.EmitStmt(loop.Body);
        this._controls.Pop();
        this.LeaveTry();
        this.Code.EmitGoto(next);
        var coveredEnd = this.Code.DefineLabel();
        this.Code.MarkLabel(coveredEnd);

        this.Code.MarkLabel(left);
        Close();
        this.Code.EmitGoto(end);

        var handler = this.Code.DefineLabel();
        this.AddHandler(scope, covered, coveredEnd, handler, 0);
        this.Code.MarkHandler(handler, 0);
        var throwable = VType.Object(this.Pool.AddClass(ThrowableClass));
        var thrown = this.Code.AllocateLocal(throwable);
        this.Code.EmitStore(thrown, throwable);
        Close();
        this.Code.EmitLoad(thrown, throwable);
        this.Code.EmitAthrow();
        this.Code.MarkLabel(end);
      }

    }

  }

}
