using System;
using System.Buffers.Binary;
using System.Collections.Generic;
using System.Linq;
using NUnit.Framework;
using Polypiler.Core;
using Polypiler.Core.Backends.Jvm;
using Polypiler.Core.Backends.Jvm.Bytecode;
using Polypiler.Core.Backends.Jvm.ClassFile;
using Polypiler.Core.IR;
using Polypiler.Tests.Frontends.Jvm;
using static Polypiler.Tests.Backends.Jvm.JvmTestRunner;

namespace Polypiler.Tests.Backends.Jvm;

/// <summary>
/// Jumps farther than the 16 bits of an offset reach (#2988): <c>goto_w</c>, and the opposite condition over one,
/// accepted by <c>java -Xverify:all</c> and taken as the interpreter of the IR takes them.
/// </summary>
[TestFixture]
public sealed class JvmFarJumpTests {

  /// <summary>Bytes of code no jump of 16 bits crosses.</summary>
  private const int Far = 33000;

  private const string ObjectClass = "java/lang/Object";

  /// <summary>Each conditional jump, with what Java writes for its condition on <c>a</c> and <c>b</c>.</summary>
  private static readonly (JvmOpcode Opcode, string Condition)[] _conditions = [
    (JvmOpcode.Ifeq, "a == 0"), (JvmOpcode.Ifne, "a != 0"), (JvmOpcode.Iflt, "a < 0"), (JvmOpcode.Ifge, "a >= 0"), (JvmOpcode.Ifgt, "a > 0"), (JvmOpcode.Ifle, "a <= 0"),
    (JvmOpcode.IfIcmpeq, "a == b"), (JvmOpcode.IfIcmpne, "a != b"), (JvmOpcode.IfIcmplt, "a < b"), (JvmOpcode.IfIcmpge, "a >= b"), (JvmOpcode.IfIcmpgt, "a > b"), (JvmOpcode.IfIcmple, "a <= b"),
    (JvmOpcode.IfAcmpeq, "a == b"), (JvmOpcode.IfAcmpne, "a != b"), (JvmOpcode.Ifnull, "a == null"), (JvmOpcode.Ifnonnull, "a != null")
  ];

  private static IEnumerable<TestCaseData> Profiles() => JvmProfile.Names.Select(name => new TestCaseData(JvmProfile.Parse(name)).SetArgDisplayNames(name));

  private static void Nops(JvmCodeBuilder code, int count) {
    for (var i = 0; i < count; ++i)
      code.EmitOp(JvmOpcode.Nop, 0);
  }

  private static void ReturnInt(JvmCodeBuilder code, int value) {
    code.EmitConstInt(value);
    code.EmitReturn(JvmOpcode.Ireturn);
  }

  /// <summary>The code of a method <c>int(int)</c>.</summary>
  private static byte[] Code(Action<JvmCodeBuilder> body) => Build(new ConstantPool(), body).Bytecode;

  private static JvmMethodCode Build(ConstantPool pool, Action<JvmCodeBuilder> body) {
    var code = new JvmCodeBuilder(pool, [VType.Int]);
    body(code);
    return code.Build();
  }

  private static int Short(byte[] code, int at) => BinaryPrimitives.ReadInt16BigEndian(code.AsSpan(at + 1));

  private static int Wide(byte[] code, int at) => BinaryPrimitives.ReadInt32BigEndian(code.AsSpan(at + 1));

  private static string Run(Action<ConstantPool, ClassFileWriter> methods, string harness) {
    var pool = new ConstantPool();
    var writer = new ClassFileWriter(pool, 65, "Far");
    methods(pool, writer);
    return RunHarness([new GeneratedFile("Far.class", "") { BinaryContent = writer.ToBytes() }], harness);
  }

  private static void Add(ClassFileWriter writer, string name, string descriptor, JvmMethodCode code)
    => writer.AddMethod(new(ClassFileWriter.AccPublic | ClassFileWriter.AccStatic, name, descriptor, code));

  /// <summary>Test design 2: a conditional jump forward has the short form up to 32,767 bytes.</summary>
  [Test]
  public void Condition_Forward_IsLongFrom32768() {
    static Action<JvmCodeBuilder> Over(int offset) => code => {
      var target = code.DefineLabel();
      code.EmitLoad(0, VType.Int);
      code.EmitBranch(JvmOpcode.Ifeq, target);
      Nops(code, offset - 3);
      code.MarkLabel(target);
      ReturnInt(code, 1);
    };

    var near = Code(Over(32767));
    Assert.That((near.Length, near[1], Short(near, 1)), Is.EqualTo((1 + 32767 + 2, (byte)JvmOpcode.Ifeq, 32767)));
    var far = Code(Over(32768));
    Assert.That((far.Length, far[1], Short(far, 1), far[4], Wide(far, 4)), Is.EqualTo((1 + 32768 + 5 + 2, (byte)JvmOpcode.Ifne, 8, (byte)JvmOpcode.GotoW, 32768 + 5 - 3)));
  }

  /// <summary>Test design 2: a <c>goto</c> forward has the short form up to 32,767 bytes.</summary>
  [Test]
  public void Goto_Forward_IsLongFrom32768() {
    static Action<JvmCodeBuilder> Over(int offset) => code => {
      var (between, target) = (code.DefineLabel(), code.DefineLabel());
      code.EmitLoad(0, VType.Int);
      code.EmitBranch(JvmOpcode.Ifeq, between);
      code.EmitGoto(target);
      code.MarkLabel(between);
      Nops(code, offset - 3);
      code.MarkLabel(target);
      ReturnInt(code, 1);
    };

    var near = Code(Over(32767));
    Assert.That((near[4], Short(near, 4)), Is.EqualTo(((byte)JvmOpcode.Goto, 32767)));
    var far = Code(Over(32768));
    Assert.That((far.Length, Short(far, 1), far[4], Wide(far, 4)), Is.EqualTo((4 + 32768 + 2 + 2, 8, (byte)JvmOpcode.GotoW, 32768 + 2)));
  }

  /// <summary>Test design 3: a conditional jump backward has the short form down to -32,768 bytes.</summary>
  [Test]
  public void Condition_Backward_IsLongFromMinus32769() {
    static Action<JvmCodeBuilder> Over(int offset) => code => {
      var target = code.DefineLabel();
      code.EmitOp(JvmOpcode.Nop, 0);
      code.MarkLabel(target);
      Nops(code, -offset - 1);
      code.EmitLoad(0, VType.Int);
      code.EmitBranch(JvmOpcode.Iflt, target);
      ReturnInt(code, 1);
    };

    var near = Code(Over(-32768));
    Assert.That((near[32769], Short(near, 32769), near.Length), Is.EqualTo(((byte)JvmOpcode.Iflt, -32768, 32769 + 5)));
    var far = Code(Over(-32769));
    Assert.That((far[32770], Short(far, 32770), far[32773], Wide(far, 32773), far.Length), Is.EqualTo(((byte)JvmOpcode.Ifge, 8, (byte)JvmOpcode.GotoW, -32769 - 3, 32770 + 10)));
  }

  /// <summary>Test design 3: a <c>goto</c> backward has the short form down to -32,768 bytes.</summary>
  [Test]
  public void Goto_Backward_IsLongFromMinus32769() {
    static Action<JvmCodeBuilder> Over(int offset) => code => {
      var (target, body) = (code.DefineLabel(), code.DefineLabel());
      code.EmitOp(JvmOpcode.Nop, 0);
      code.MarkLabel(target);
      code.EmitLoad(0, VType.Int);
      code.EmitBranch(JvmOpcode.Ifne, body);
      ReturnInt(code, 1);
      code.MarkLabel(body);
      Nops(code, -offset - 6);
      code.EmitGoto(target);
    };

    var near = Code(Over(-32768));
    Assert.That((near[32769], Short(near, 32769), near.Length), Is.EqualTo(((byte)JvmOpcode.Goto, -32768, 32769 + 3)));
    var far = Code(Over(-32769));
    Assert.That((far[32770], Wide(far, 32770), far.Length), Is.EqualTo(((byte)JvmOpcode.GotoW, -32769, 32770 + 5)));
  }

  /// <summary>Test design 5: a jump of 32,767 bytes stays short until the jump it crosses gets its long form.</summary>
  [TestCase(5, false)]
  [TestCase(6, true)]
  public void Condition_OverAJumpThatGrew_IsLongAsWell(int behind, bool grown) {
    Action<JvmCodeBuilder> body = code => {
      var (first, second) = (code.DefineLabel(), code.DefineLabel());
      code.EmitLoad(0, VType.Int);
      code.EmitBranch(JvmOpcode.Ifeq, first);
      code.EmitLoad(0, VType.Int);
      code.EmitBranch(JvmOpcode.Ifgt, second);
      Nops(code, 32760);
      code.MarkLabel(first);
      Nops(code, behind - 3);
      ReturnInt(code, 1);
      code.MarkLabel(second);
      ReturnInt(code, 2);
    };

    var code = Code(body);
    if (!grown) {
      Assert.That((Short(code, 1), Short(code, 5)), Is.EqualTo((32767, 32763 + behind - 1)));
      return;
    }

    Assert.That((code[1], code[4], Wide(code, 4)), Is.EqualTo(((byte)JvmOpcode.Ifne, (byte)JvmOpcode.GotoW, 32767 + 5 + 5 - 3)));
    Assert.That((code[10], code[13], Wide(code, 13)), Is.EqualTo(((byte)JvmOpcode.Ifle, (byte)JvmOpcode.GotoW, 32763 + behind - 1 + 5 - 3)));
    Assert.That(
      Run((pool, writer) => Add(writer, "Two", "(I)I", Build(pool, body)), "public class Harness { public static void main(String[] args) { System.out.println(Far.Two(0) + \" \" + Far.Two(-1) + \" \" + Far.Two(1)); } }"),
      Is.EqualTo("1 1 2"));
  }

  /// <summary>Test design 4: every conditional jump, far forward with a value left on the stack and far backward, taken and not taken.</summary>
  [Test]
  public void EveryCondition_Far_IsTakenAsWritten() {
    static bool IsOnObjects(JvmOpcode opcode) => opcode is JvmOpcode.IfAcmpeq or JvmOpcode.IfAcmpne or JvmOpcode.Ifnull or JvmOpcode.Ifnonnull;

    static JvmMethodCode Method(ConstantPool pool, JvmOpcode opcode, bool backward) {
      var operand = IsOnObjects(opcode) ? VType.Object(pool.AddClass(ObjectClass)) : VType.Int;
      var code = new JvmCodeBuilder(pool, [operand, operand]);
      void Condition(JvmLabel target) {
        code.EmitLoad(0, operand);
        if (opcode is >= JvmOpcode.IfIcmpeq and <= JvmOpcode.IfAcmpne)
          code.EmitLoad(1, operand);
        code.EmitBranch(opcode, target);
      }

      var taken = code.DefineLabel();
      if (backward) {
        var (again, body) = (code.AllocateLocal(VType.Int), code.DefineLabel());
        code.MarkLabel(taken);
        code.EmitLoad(again, VType.Int);
        code.EmitBranch(JvmOpcode.Ifeq, body);
        ReturnInt(code, 1);
        code.MarkLabel(body);
        code.EmitConstInt(1);
        code.EmitStore(again, VType.Int);
        Nops(code, Far);
        Condition(taken);
        ReturnInt(code, 0);
      } else {
        code.EmitConstLong(5);
        Condition(taken);
        Nops(code, Far);
        code.EmitPop();
        ReturnInt(code, 0);
        code.MarkLabel(taken);
        code.EmitPop();
        ReturnInt(code, 1);
      }

      return code.Build();
    }

    var calls = _conditions.Select(condition => {
      var (type, pairs) = IsOnObjects(condition.Opcode)
        ? ("Object", "{{null, null}, {\"a\", \"b\"}, {null, \"b\"}, {\"a\", null}, {\"a\", \"a\"}}")
        : ("int", "{{0, 0}, {-1, 1}, {1, -1}, {0, 1}, {2, 2}}");
      return $$"""
            for ({{type}}[] pair : new {{type}}[][] {{pairs}}) {
              {{type}} a = pair[0], b = pair[1];
              int expected = {{condition.Condition}} ? 1 : 0;
              if (Far.f{{condition.Opcode}}(a, b) != expected || Far.b{{condition.Opcode}}(a, b) != expected)
                System.out.println("{{condition.Opcode}} " + a + " " + b);
            }
        """;
    });
    var output = Run((pool, writer) => {
      foreach (var (opcode, _) in _conditions) {
        var descriptor = IsOnObjects(opcode) ? $"(L{ObjectClass};L{ObjectClass};)I" : "(II)I";
        Add(writer, "f" + opcode, descriptor, Method(pool, opcode, false));
        Add(writer, "b" + opcode, descriptor, Method(pool, opcode, true));
      }
    }, $"public class Harness {{ public static void main(String[] args) {{\n{string.Join('\n', calls)}\nSystem.out.println(\"done\"); }} }}");
    Assert.That(output, Is.EqualTo("done"));
  }

  /// <summary>Test design 4: a label right behind a far jump keeps its own frame, whose stack is wider than that of the jump.</summary>
  [Test]
  public void Condition_FarBeforeALabel_KeepsTheFrameOfTheLabel() {
    var output = Run((pool, writer) => Add(writer, "Either", $"(I)L{ObjectClass};", Build(pool, code => {
      var (text, joined, far) = (code.DefineLabel(), code.DefineLabel(), code.DefineLabel());
      code.EmitLoad(0, VType.Int);
      code.EmitBranch(JvmOpcode.Ifge, text);
      code.EmitConstClass(ObjectClass);
      code.EmitGoto(joined);
      code.MarkLabel(text);
      code.EmitConstString("text");
      code.EmitLoad(0, VType.Int);
      code.EmitBranch(JvmOpcode.Ifgt, far);
      code.MarkLabel(joined);
      Nops(code, Far);
      code.EmitReturn(JvmOpcode.Areturn);
      code.MarkLabel(far);
      code.EmitPop();
      code.EmitConstString("far");
      code.EmitReturn(JvmOpcode.Areturn);
    })), "public class Harness { public static void main(String[] args) { System.out.println(Far.Either(-1) + \" \" + Far.Either(0) + \" \" + Far.Either(1)); } }");
    Assert.That(output, Is.EqualTo("class java.lang.Object text far"));
  }

  /// <summary>Test design 4: a far jump before the call of the base constructor, where <c>this</c> is not initialized yet.</summary>
  [Test]
  public void Condition_FarBeforeTheBaseConstructor_IsVerified() {
    var output = Run((pool, writer) => {
      var self = VType.Object(pool.AddClass("Far"));
      var code = new JvmCodeBuilder(pool, [self, VType.Int], true);
      var target = code.DefineLabel();
      code.EmitLoad(1, VType.Int);
      code.EmitBranch(JvmOpcode.Ifeq, target);
      Nops(code, Far);
      code.MarkLabel(target);
      code.EmitLoad(0, self);
      code.EmitInvoke(JvmOpcode.Invokespecial, ObjectClass, "<init>", "()V", 0);
      code.EmitReturn(JvmOpcode.Return);
      writer.AddMethod(new(ClassFileWriter.AccPublic, "<init>", "(I)V", code.Build()));
    }, "public class Harness { public static void main(String[] args) { new Far(0); new Far(1); System.out.println(\"made\"); } }");
    Assert.That(output, Is.EqualTo("made"));
  }

  private static readonly IrLocal _x = L("x", IrType.I32);

  /// <summary>Assignments of four bytes each: iload_0, iconst_3, imul, istore_0. A sum would be an <c>iinc</c> of three.</summary>
  private static IEnumerable<IrStmt> Steps(int count) => Enumerable.Repeat<IrStmt>(new IrAssign(_x, Bin(IrBinaryOp.Multiply, R(_x), I(3))), count);

  /// <summary>
  /// Rounds over 40,000 bytes of code: a <c>try</c> whose handler is far from its start, a <c>switch</c> behind the
  /// lengthened jumps with near and far sections, <c>continue</c> and <c>break</c>, and a <c>do</c> loop.
  /// </summary>
  private static IrModule Loops() {
    var (round, passes) = (L("round", IrType.I32), L("passes", IrType.I32));
    static IrStmt Next(IrLocal local) => new IrAssign(local, Bin(IrBinaryOp.Add, R(local), I(1)));
    static IrStmt When(IrLocal local, int value, IrStmt then) => new IrIf(Bin(IrBinaryOp.Equal, R(local), I(value)), Block(then), null);
    static IrStmt Throw() => new IrThrow(new IrNew(IrType.Object(IrExceptionClass.InvalidOperationException), IrExceptionClass.Constructor(IrExceptionClass.InvalidOperationException, 0), []));
    return new("Far", [
      Function("Loop", IrType.I32, [_x],
        new IrDeclare(round, I(0)),
        new IrWhile(Bin(IrBinaryOp.Less, R(round), I(6)), Block(
          Next(round),
          new IrTry(
            Block([When(round, 2, Throw()), .. Steps(9000), When(round, 3, Throw())]),
            [new IrCatch(IrExceptionClass.InvalidOperationException, null, null, Block(new IrAssign(_x, Bin(IrBinaryOp.Multiply, R(_x), I(3)))))],
            null),
          When(round, 4, new IrContinue()),
          new IrSwitch(R(round), [
            new IrSwitchSection([1], false, Block(new IrAssign(_x, Bin(IrBinaryOp.Add, R(_x), I(100))), new IrBreak())),
            new IrSwitchSection([2, 3], false, Block([.. Steps(1000), new IrBreak()])),
            new IrSwitchSection([], true, Block(new IrAssign(_x, Bin(IrBinaryOp.Subtract, R(_x), I(7))), new IrBreak()))
          ]),
          When(round, 5, new IrBreak()))),
        new IrReturn(R(_x))),
      Function("Repeat", IrType.I32, [_x],
        new IrDeclare(passes, I(0)),
        new IrDoWhile(Block([Next(passes), .. Steps(10000)]), Bin(IrBinaryOp.Less, R(passes), I(3))),
        new IrReturn(R(_x))),
      Function("Choose", IrType.I32, [_x],
        new IrIf(Bin(IrBinaryOp.Less, R(_x), I(0)), Block([.. Steps(9000)]), Block([.. Steps(7000)])),
        new IrReturn(R(_x)))
    ]);
  }

  /// <summary>Test design 1, 6 and 7: long loops, a handler and a switch give what the interpreter gives, in every profile.</summary>
  [TestCaseSource(nameof(Profiles)), Category("Slow")]
  public void LongLoops_GiveWhatTheInterpreterGives(JvmProfile profile) {
    var module = Loops();
    Assert.That(JvmEmitter.Check(module, profile), Is.Empty);
    var output = RunHarness(JvmEmitter.Emit(module, profile), """
      public class Harness {
        public static void main(String[] args) {
          for (int x : new int[] { -5, 0, 7 }) System.out.println(Far.Loop(x) + " " + Far.Repeat(x) + " " + Far.Choose(x));
        }
      }
      """);
    Assert.That(output, Is.EqualTo(string.Join('\n', new[] { -5, 0, 7 }.Select(x => string.Join(' ', new[] { "Loop", "Repeat", "Choose" }.Select(name => IrInterpreter.Call(module, name, [x])))))));
  }

  /// <summary>Test design 6: the JVM frontend reads the long forms.</summary>
  [Test, Category("Slow")]
  public void LongLoop_ReadByTheFrontend_GivesTheSame() {
    var module = new IrModule("Far", [.. Loops().Functions.Where(function => function.Name != "Loop")]);
    var lifted = JvmTestHarness.ImportAndVerify("Far.class", JvmEmitter.Emit(module, null, new() { PackageFormat = JvmPackageFormat.Class }).Single().GetBytes());
    Assert.That(
      (IrInterpreter.Call(lifted, "Repeat", [7]), IrInterpreter.Call(lifted, "Choose", [-5]), IrInterpreter.Call(lifted, "Choose", [7])),
      Is.EqualTo((IrInterpreter.Call(module, "Repeat", [7]), IrInterpreter.Call(module, "Choose", [-5]), IrInterpreter.Call(module, "Choose", [7]))));
  }

  /// <summary><c>if (flag) …; return x;</c>, of <paramref name="bytes"/> bytes with a short jump; the long form takes five more.</summary>
  private static IrModule LongCondition(int bytes) {
    var flag = L("flag", IrType.Bool);
    var (steps, longer) = ((bytes - 6) / 4, (bytes - 6) % 4);
    var wider = Enumerable.Repeat<IrStmt>(new IrAssign(_x, Bin(IrBinaryOp.Multiply, R(_x), I(6))), longer);
    return new("Far", [Function("Long", IrType.I32, [_x, flag], new IrIf(R(flag), Block([.. wider, .. Steps(steps - longer)]), null), new IrReturn(R(_x)))]);
  }

  /// <summary>Test design 8: the bytes of the long form count: a method they take to 65,535 bytes runs, one they take over it is refused.</summary>
  [Test, Category("Slow")]
  public void Method_OverTheLimitThroughALongForm_IsRefused() {
    var longest = LongCondition(65530);
    Assert.That(JvmEmitter.Check(longest), Is.Empty);
    Assert.That(
      RunHarness(JvmEmitter.Emit(longest), "public class Harness { public static void main(String[] args) { System.out.println(Far.Long(1, false) + \" \" + Far.Long(1, true)); } }"),
      Is.EqualTo($"1 {IrInterpreter.Call(longest, "Long", [1, true])}"));
    Assert.That(JvmEmitter.Check(LongCondition(65531)).Select(problem => (problem.Code, problem.Message)), Is.EqualTo(new[] {
      (JvmEmitter.UnsupportedConstructCode, "the code of 'Far.Long' has 65536 bytes, a method of the JVM holds 65535")
    }));
  }

}
