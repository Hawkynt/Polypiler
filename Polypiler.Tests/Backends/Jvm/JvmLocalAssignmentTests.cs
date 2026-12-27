using System;
using System.Collections.Generic;
using System.Linq;
using NUnit.Framework;
using Polypiler.Core;
using Polypiler.Core.Backends.Jvm;
using Polypiler.Core.Backends.Jvm.Bytecode;
using Polypiler.Core.Backends.Jvm.ClassFile;
using Polypiler.Core.IR;
using static Polypiler.Tests.Backends.Jvm.JvmTestRunner;

namespace Polypiler.Tests.Backends.Jvm;

/// <summary>
/// A local is written where it gets its value (#3119): the zeros a method starts with are those of the locals some
/// path reads first, and a frame names only what every path wrote. The oracles are the verifier of java and the value
/// the interpreter gives.
/// </summary>
[TestFixture]
public sealed class JvmLocalAssignmentTests {

  private const string ObjectClass = "java/lang/Object";

  private static readonly VType _null = VType.Null;

  /// <summary>The code of a method <c>int(int)</c>.</summary>
  private static JvmMethodCode Build(Action<JvmCodeBuilder> body) {
    var code = new JvmCodeBuilder(new ConstantPool(), [VType.Int]);
    body(code);
    return code.Build();
  }

  private static void Set(JvmCodeBuilder code, ushort slot, int value) {
    code.EmitConstInt(value);
    code.EmitStore(slot, VType.Int);
  }

  private static void Return(JvmCodeBuilder code, ushort slot) {
    code.EmitLoad(slot, VType.Int);
    code.EmitReturn(JvmOpcode.Ireturn);
  }

  private static byte[] Bytes(params JvmOpcode[] opcodes) => [.. opcodes.Select(opcode => (byte)opcode)];

  private static IEnumerable<TestCaseData> Types() {
    yield return new TestCaseData(VType.Int, JvmOpcode.Iconst0, JvmOpcode.Istore0, JvmOpcode.Iload0, JvmOpcode.Pop).SetArgDisplayNames("int");
    yield return new TestCaseData(VType.Long, JvmOpcode.Lconst0, JvmOpcode.Lstore0, JvmOpcode.Lload0, JvmOpcode.Pop2).SetArgDisplayNames("long");
    yield return new TestCaseData(VType.Float, JvmOpcode.Fconst0, JvmOpcode.Fstore0, JvmOpcode.Fload0, JvmOpcode.Pop).SetArgDisplayNames("float");
    yield return new TestCaseData(VType.Double, JvmOpcode.Dconst0, JvmOpcode.Dstore0, JvmOpcode.Dload0, JvmOpcode.Pop2).SetArgDisplayNames("double");
    yield return new TestCaseData(_null, JvmOpcode.AconstNull, JvmOpcode.Astore0, JvmOpcode.Aload0, JvmOpcode.Pop).SetArgDisplayNames("reference");
  }

  /// <summary>Test design 1 and 2: a local written before it is read has no zero, one read first has the zero of its type.</summary>
  [TestCaseSource(nameof(Types))]
  public void Local_OfEachType_HasAZeroOnlyWhenItIsReadFirst(object type, object zero, object store, object load, object pop) {
    var (local, first) = ((VType)type, (JvmOpcode)((int)(JvmOpcode)store + 1));
    var second = (JvmOpcode)((int)(JvmOpcode)load + 1);
    void Read(JvmCodeBuilder code, ushort slot) {
      code.EmitLoad(slot, local);
      code.EmitPop();
      code.EmitReturn(JvmOpcode.Return);
    }

    var written = Build(code => {
      var slot = code.AllocateLocal(local);
      code.EmitOp((JvmOpcode)zero, 0, local);
      code.EmitStore(slot, local);
      Read(code, slot);
    });
    var read = Build(code => Read(code, code.AllocateLocal(local)));
    var expected = Bytes((JvmOpcode)zero, first, second, (JvmOpcode)pop, JvmOpcode.Return);
    Assert.Multiple(() => {
      Assert.That(written.Bytecode, Is.EqualTo(expected));
      Assert.That(read.Bytecode, Is.EqualTo(expected));
      Assert.That((read.MaxStack, read.MaxLocals), Is.EqualTo((written.MaxStack, written.MaxLocals)));
    });
  }

  /// <summary>Test design 12: a local nobody reads or writes leaves nothing, and a method without locals is as it was.</summary>
  [TestCase(0)]
  [TestCase(1)]
  public void Local_Unused_LeavesNothing(int locals) {
    var built = Build(code => {
      for (var i = 0; i < locals; ++i)
        code.AllocateLocal(VType.Int);
      Return(code, 0);
    });
    Assert.That((built.Bytecode, (int)built.MaxLocals), Is.EqualTo((Bytes(JvmOpcode.Iload0, JvmOpcode.Ireturn), 1 + locals)));
  }

  /// <summary>Test design 3: written on both sides of a branch a local is assigned behind it, on one side it is not.</summary>
  [TestCase(true, 0)]
  [TestCase(false, 1)]
  public void Local_WrittenInABranch_IsAssignedWhenBothSidesWriteIt(bool both, int zeros) {
    var built = Build(code => {
      var (slot, otherwise, end) = (code.AllocateLocal(VType.Int), code.DefineLabel(), code.DefineLabel());
      code.EmitLoad(0, VType.Int);
      code.EmitBranch(JvmOpcode.Ifeq, otherwise);
      Set(code, slot, 5);
      code.EmitGoto(end);
      code.MarkLabel(otherwise);
      if (both)
        Set(code, slot, 4);
      else
        code.EmitOp(JvmOpcode.Nop, 0);
      code.MarkLabel(end);
      Return(code, slot);
    });
    VType[] unwritten = zeros == 0 ? [VType.Int] : [VType.Int, VType.Int];
    Assert.Multiple(() => {
      Assert.That(built.Bytecode[0], Is.EqualTo((byte)(zeros == 0 ? JvmOpcode.Iload0 : JvmOpcode.Iconst0)));
      Assert.That(built.StackMapFrames.Select(frame => frame.Locals), Is.EqualTo(new[] { unwritten, [VType.Int, VType.Int] }));
    });
  }

  /// <summary>Test design 5: all cases of a switch have to write the local, and its default.</summary>
  [Test]
  public void Local_WrittenInASwitch_IsAssignedWhenEveryCaseWritesIt([Values] bool table, [Values] bool all) {
    var built = Build(code => {
      var slot = code.AllocateLocal(VType.Int);
      JvmLabel[] cases = [code.DefineLabel(), code.DefineLabel(), code.DefineLabel()];
      var end = code.DefineLabel();
      code.EmitLoad(0, VType.Int);
      if (table)
        code.EmitTableSwitch(cases[0], 1, cases[1..]);
      else
        code.EmitLookupSwitch(cases[0], [(1, cases[1]), (9, cases[2])]);
      for (var i = 0; i < cases.Length; ++i) {
        code.MarkLabel(cases[i]);
        if (all || i < 2)
          Set(code, slot, i);
        code.EmitGoto(end);
      }

      code.MarkLabel(end);
      Return(code, slot);
    });
    Assert.That(built.Bytecode[0], Is.EqualTo((byte)(all ? JvmOpcode.Iload0 : JvmOpcode.Iconst0)));
  }

  /// <summary>Test design 7: a wide local that is not assigned is two <c>top</c>, and what follows the last assigned one is left out.</summary>
  [Test]
  public void Frame_OfLocalsNotAssigned_HasTopForEachSlotAndEndsWithTheLastType() {
    var built = Build(code => {
      var (wide, narrow, kept, last, end) = (code.AllocateLocal(VType.Long), code.AllocateLocal(VType.Int), code.AllocateLocal(VType.Double), code.AllocateLocal(VType.Int), code.DefineLabel());
      code.EmitConstDoubleBits(0);
      code.EmitStore(kept, VType.Double);
      code.EmitLoad(0, VType.Int);
      code.EmitBranch(JvmOpcode.Ifeq, end);
      code.EmitConstLong(1);
      code.EmitStore(wide, VType.Long);
      Set(code, narrow, 1);
      Set(code, last, 1);
      code.MarkLabel(end);
      Return(code, 0);
    });
    Assert.That(built.StackMapFrames.Single().Locals, Is.EqualTo(new[] { VType.Int, VType.Top, VType.Top, VType.Top, VType.Double }));
  }

  /// <summary>Test design 8: the short and the wide form of an access, and more locals than one word has bits.</summary>
  [TestCase(1)]
  [TestCase(3)]
  [TestCase(4)]
  [TestCase(63)]
  [TestCase(64)]
  [TestCase(65)]
  [TestCase(255)]
  [TestCase(256)]
  public void Local_InAnySlot_IsSeenAsReadAndWritten(int slot) {
    byte[] Of(bool isWritten) => Build(code => {
      for (var i = 1; i <= slot + 1; ++i)
        code.AllocateLocal(VType.Int);
      if (isWritten)
        Set(code, (ushort)slot, 0);
      Return(code, (ushort)slot);
    }).Bytecode;

    Assert.That(Of(false), Is.EqualTo(Of(true)));
    Assert.That(Of(true).Count(value => value == (byte)JvmOpcode.Iconst0), Is.EqualTo(1));
  }

  /// <summary>Test design 6: the handler of a range sees what was written before the range, not what is written in it.</summary>
  [TestCase(true)]
  [TestCase(false)]
  public void Handler_SeesWhatWasWrittenBeforeItsRange(bool before) {
    var built = Build(code => {
      var (slot, start, end, handler) = (code.AllocateLocal(VType.Int), code.DefineLabel(), code.DefineLabel(), code.DefineLabel());
      if (before)
        Set(code, slot, 3);
      code.MarkLabel(start);
      Set(code, slot, 4);
      code.EmitLoad(0, VType.Int);
      code.EmitReturn(JvmOpcode.Ireturn);
      code.MarkLabel(end);
      code.MarkHandler(handler, 0);
      code.EmitPop();
      Return(code, slot);
      code.AddExceptionRange(start, end, handler, 0);
    });
    Assert.Multiple(() => {
      Assert.That(built.Bytecode[0], Is.EqualTo((byte)(before ? JvmOpcode.Iconst3 : JvmOpcode.Iconst0)));
      Assert.That(built.StackMapFrames.Single().Locals, Is.EqualTo(new[] { VType.Int, VType.Int }));
    });
  }

  /// <summary>Test design 6, 9, 10, 11 and 12: what only the verifier can judge, in one class.</summary>
  [Test]
  public void Methods_WithUnassignedLocals_AreVerified() {
    var pool = new ConstantPool();
    var writer = new ClassFileWriter(pool, 65, "Locals");
    void Add(string name, Action<JvmCodeBuilder> body) {
      var code = new JvmCodeBuilder(pool, [VType.Int]);
      body(code);
      writer.AddMethod(new(ClassFileWriter.AccPublic | ClassFileWriter.AccStatic, name, "(I)I", code.Build()));
    }

    // A condition in its long form has a frame behind it: one local is assigned there, the other is not.
    Add("Far", code => {
      var (kept, late, target) = (code.AllocateLocal(VType.Int), code.AllocateLocal(VType.Long), code.DefineLabel());
      Set(code, kept, 5);
      code.EmitLoad(0, VType.Int);
      code.EmitBranch(JvmOpcode.Ifeq, target);
      for (var i = 0; i < 33_000; ++i)
        code.EmitOp(JvmOpcode.Nop, 0);
      code.EmitConstLong(1);
      code.EmitStore(late, VType.Long);
      code.EmitLoad(late, VType.Long);
      code.EmitOp(JvmOpcode.L2i, 1, VType.Int);
      code.EmitStore(kept, VType.Int);
      code.MarkLabel(target);
      Return(code, kept);
    });
    // The handler of an empty range: no instruction reaches it, yet it reads a local and goes on to living code.
    Add("Dead", code => {
      var (slot, empty, handler, end) = (code.AllocateLocal(VType.Int), code.DefineLabel(), code.DefineLabel(), code.DefineLabel());
      code.EmitOp(JvmOpcode.Nop, 0);
      code.MarkLabel(empty);
      code.EmitGoto(end);
      code.MarkHandler(handler, 0);
      code.EmitPop();
      code.EmitLoad(slot, VType.Int);
      code.EmitStore(0, VType.Int);
      code.MarkLabel(end);
      Return(code, 0);
      code.AddExceptionRange(empty, empty, handler, 0);
    });
    // A loop whose head is the first instruction, and a local that lives in one pass.
    Add("AtZero", code => {
      var (pass, head) = (code.AllocateLocal(VType.Int), code.DefineLabel());
      code.MarkLabel(head);
      code.EmitLoad(0, VType.Int);
      code.EmitConstInt(-1);
      code.EmitOp(JvmOpcode.Iadd, 2, VType.Int);
      code.EmitStore(pass, VType.Int);
      code.EmitLoad(pass, VType.Int);
      code.EmitStore(0, VType.Int);
      code.EmitLoad(0, VType.Int);
      code.EmitBranch(JvmOpcode.Ifgt, head);
      Return(code, 0);
    });
    // The arguments of the base constructor jump while the object is not initialized.
    var self = VType.Object(pool.AddClass("Locals"));
    var made = new JvmCodeBuilder(pool, [self, VType.Int], true);
    var (chosen, unset, skip) = (made.AllocateLocal(VType.Int), made.AllocateLocal(VType.Double), made.DefineLabel());
    made.EmitConstInt(1);
    made.EmitStore(chosen, VType.Int);
    made.EmitLoad(1, VType.Int);
    made.EmitBranch(JvmOpcode.Ifeq, skip);
    made.EmitConstDoubleBits(0);
    made.EmitStore(unset, VType.Double);
    made.MarkLabel(skip);
    made.EmitLoad(0, self);
    made.EmitInvoke(JvmOpcode.Invokespecial, ObjectClass, "<init>", "()V", 0);
    made.EmitReturn(JvmOpcode.Return);
    writer.AddMethod(new(ClassFileWriter.AccPublic, "<init>", "(I)V", made.Build()));

    var printed = RunHarness([new GeneratedFile("Locals.class", "") { BinaryContent = writer.ToBytes() }], """
      public class Harness {
        public static void main(String[] args) {
          new Locals(0);
          new Locals(1);
          System.out.println(Locals.Far(0) + " " + Locals.Far(1) + " " + Locals.Dead(7) + " " + Locals.AtZero(3));
        }
      }
      """);
    Assert.That(printed, Is.EqualTo("5 1 7 0"));
  }

  private static readonly IrType[] _types = [IrType.I32, IrType.I64, IrType.F32, IrType.F64, IrType.Array(IrType.I32)];

  /// <summary>
  /// Random programs over locals of five types. A flag beside each local says whether it was written, and only then it
  /// is read: the program is defined, but the verifier sees a path that reads the local before its first write.
  /// </summary>
  private sealed class RandomProgram(int seed) {

    private readonly Random _random = new(seed);
    private readonly IrLocal _n = L("n", IrType.I32);
    private readonly IrLocal _sum = L("sum", IrType.I32);
    private readonly List<IrStmt> _start = [];
    private readonly IrLocal[] _values = [.. _types.Select((type, i) => L($"v{i}", type))];
    private readonly IrLocal[] _written = [.. _types.Select((_, i) => L($"w{i}", IrType.Bool))];
    private int _made;

    public IrFunction Make() {
      this._start.Add(new IrDeclare(this._sum, I(1)));
      foreach (var local in this._values)
        this._start.Add(new IrDeclare(local, null));
      foreach (var local in this._written)
        this._start.Add(new IrDeclare(local, B(false)));
      var body = this.Body(3);
      return Function($"P{seed}", IrType.I32, [this._n], [.. this._start, .. body, new IrReturn(R(this._sum))]);
    }

    private List<IrStmt> Body(int depth) => [.. Enumerable.Range(0, this._random.Next(1, 5)).SelectMany(_ => this.Statement(depth))];

    private IrBlock Nested(int depth) => Block([.. this.Body(depth - 1)]);

    private IrStmt Mix(IrExpr value) => new IrAssign(this._sum, Bin(IrBinaryOp.Add, Bin(IrBinaryOp.Multiply, R(this._sum), I(31)), value));

    private IrBinary Chance() => Bin(IrBinaryOp.Equal, Bin(IrBinaryOp.And, Bin(IrBinaryOp.Add, R(this._n), R(this._sum)), I(1 << this._random.Next(3))), I(0));

    private IrStmt Throw() => new IrIf(this.Chance(), Block(new IrThrow(new IrNew(IrType.Object(IrExceptionClass.InvalidOperationException), IrExceptionClass.Constructor(IrExceptionClass.InvalidOperationException, 0), []))), null);

    private IEnumerable<IrStmt> Statement(int depth) {
      var which = this._random.Next(_types.Length);
      switch (depth == 0 ? this._random.Next(5) : this._random.Next(11)) {
        case 0 or 1: {
          var number = this._random.Next(1, 100);
          return [
            new IrAssign(this._values[which], which switch {
              0 => I(number),
              1 => I64(number),
              2 => F32(number),
              3 => F64(number),
              _ => new IrNewArray(_types[which], I(number))
            }),
            new IrAssign(this._written[which], B(true))
          ];
        }
        case 2 or 3 or 4: {
          IrExpr read = R(this._values[which]);
          read = which switch { 0 => read, 1 => new IrConvert(IrType.I32, read), 4 => new IrArrayLength(read), _ => new IrConvert(IrType.I32, read, IrConversion.Saturate) };
          return [new IrIf(R(this._written[which]), Block(this.Mix(read)), null)];
        }
        case 5:
          return [new IrIf(this.Chance(), this.Nested(depth), this.Nested(depth))];
        case 6:
          return [new IrIf(this.Chance(), this.Nested(depth), null)];
        case 7: {
          var turn = L($"t{this._made++}", IrType.I32);
          return [
            new IrDeclare(turn, I(0)),
            new IrFor(Bin(IrBinaryOp.Less, R(turn), I(this._random.Next(4))),
              Block([.. this.Body(depth - 1), new IrIf(this.Chance(), Block(this._random.Next(2) == 0 ? new IrBreak() : new IrContinue()), null), .. this.Body(depth - 1)]),
              Block(new IrAssign(turn, Bin(IrBinaryOp.Add, R(turn), I(1)))))
          ];
        }
        case 8: {
          var labels = this._random.Next(2) == 0 ? new long[] { 0, 1 } : [0, 1000];
          var sections = labels.Select(label => new IrSwitchSection([label], false, Block([.. this.Body(depth - 1), new IrBreak()]))).ToList();
          if (this._random.Next(2) == 0)
            sections.Add(new([], true, Block([.. this.Body(depth - 1), new IrBreak()])));
          return [new IrSwitch(R(this._n), sections)];
        }
        default: {
          var catches = new IrCatch(IrExceptionClass.InvalidOperationException, null, null, this.Nested(depth));
          return [new IrTry(Block([.. this.Body(depth - 1), this.Throw(), .. this.Body(depth - 1)]), [catches], this._random.Next(2) == 0 ? this.Nested(depth) : null)];
        }
      }
    }

  }

  /// <summary>Test design 4, 6 and 13: the programs give what the interpreter gives, and the verifier takes every frame.</summary>
  [Test, Category("Slow")]
  public void RandomPrograms_GiveWhatTheInterpreterGives([ValueSource(nameof(Profiles))] string profile) {
    int[] arguments = [0, 1, 2, 7, 1000];
    var module = new IrModule("Locals", [.. Enumerable.Range(0, 60).Select(seed => new RandomProgram(seed).Make())]);
    var target = JvmProfile.Parse(profile);
    Assert.That(JvmEmitter.Check(module, target), Is.Empty);
    var printed = RunHarness(JvmEmitter.Emit(module, target), $$"""
      public class Harness {
        public static void main(String[] args) {
          for (int n : new int[] { {{string.Join(", ", arguments)}} }) {
            {{string.Join("\n      ", module.Functions.Select(function => $"System.out.println(\"{function.Name} \" + n + \" \" + Locals.{function.Name}(n));"))}}
          }
        }
      }
      """);
    var expected = arguments.SelectMany(n => module.Functions.Select(function => $"{function.Name} {n} {IrInterpreter.Call(module, function.Name, [n])}"));
    Assert.That(printed, Is.EqualTo(string.Join('\n', expected)));
  }

  private static IEnumerable<string> Profiles() => JvmProfile.Names;

}
