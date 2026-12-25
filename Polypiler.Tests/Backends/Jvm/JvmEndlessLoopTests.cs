using System;
using System.Collections.Generic;
using System.Linq;
using NUnit.Framework;
using Polypiler.Core.Backends.Jvm;
using Polypiler.Core.IR;
using static Polypiler.Tests.Backends.Jvm.JvmTestRunner;

namespace Polypiler.Tests.Backends.Jvm;

/// <summary>
/// Loops whose condition is the constant true (#3005). The oracles are the verifier of java and the value the interpreter gives.
/// </summary>
[TestFixture]
public sealed class JvmEndlessLoopTests {

  private static readonly IrLocal _n = L("n", IrType.I32);
  private static readonly IrLocal _s = L("s", IrType.I32);
  private static readonly IrLocal _i = L("i", IrType.I32);

  private static IrStmt Add(IrLocal local, IrExpr value) => new IrAssign(local, Bin(IrBinaryOp.Add, R(local), value));

  private static IrStmt When(IrBinaryOp op, IrLocal local, int value, params IrStmt[] then) => new IrIf(Bin(op, R(local), I(value)), Block(then), null);

  private static IrStmt Throw() => new IrThrow(new IrNew(IrType.Object(IrExceptionClass.InvalidOperationException), IrExceptionClass.Constructor(IrExceptionClass.InvalidOperationException, 0), []));

  /// <summary>The three loops of the IR over one body; each counts <c>i</c> itself, so that a <c>continue</c> cannot stay in place.</summary>
  private static IrStmt Loop(string kind, IrExpr condition, params IrStmt[] body) => kind switch {
    "While" => new IrWhile(condition, Block([Add(_i, I(1)), .. body])),
    "DoWhile" => new IrDoWhile(Block([Add(_i, I(1)), .. body]), condition),
    _ => new IrFor(condition, Block(body), Block(Add(_i, I(1))))
  };

  private static IrModule Loops(string kind) {
    IrStmt[] start = [new IrDeclare(_s, I(0)), new IrDeclare(_i, I(0))];
    IrFunction Of(string name, params IrStmt[] rest) => Function(name, IrType.I32, [_n], [.. start, .. rest]);
    return new("Endless", [
      Of("Returns", Loop(kind, B(true), Add(_s, R(_n)), When(IrBinaryOp.Greater, _s, 100, new IrReturn(R(_s))), Add(_n, I(1)))),
      Of("Breaks", Loop(kind, B(true), Add(_s, R(_n)), When(IrBinaryOp.Greater, _s, 100, new IrBreak())), new IrReturn(Bin(IrBinaryOp.Add, R(_s), R(_i)))),
      Of("Continues", Loop(kind, B(true), When(IrBinaryOp.Less, _i, 4, new IrContinue()), Add(_s, R(_i)), When(IrBinaryOp.Greater, _s, 100, new IrReturn(R(_s))))),
      Of("Throws", Loop(kind, B(true), Add(_s, R(_n)), When(IrBinaryOp.Greater, _s, 100, Throw()))),
      Of("Nested", Loop(kind, B(true), new IrWhile(B(true), Block(Add(_s, I(7)), When(IrBinaryOp.Greater, _i, 6, new IrReturn(R(_s))), When(IrBinaryOp.Greater, _s, 20, new IrBreak()), Add(_i, I(1)))))),
      Of("Tests", Loop(kind, Bin(IrBinaryOp.LessOrEqual, R(_s), I(100)), Add(_s, R(_n)), Add(_n, I(1))), new IrReturn(R(_s)))
    ]);
  }

  private static IEnumerable<TestCaseData> Runs()
    => from kind in new[] { "While", "DoWhile", "For" }
       from profile in new[] { JvmProfile.Java8, JvmProfile.Java17, JvmProfile.Java21 }
       select new TestCaseData(kind, profile).SetArgDisplayNames(kind, profile.Name);

  /// <summary>Test design 1 to 4 and 6: every way out of the loop, in every profile.</summary>
  [TestCaseSource(nameof(Runs)), Category("Slow")]
  public void Loop_WithoutACondition_IsVerified_AndGivesWhatTheInterpreterGives(string kind, JvmProfile profile) {
    var module = Loops(kind);
    Assert.That(JvmEmitter.Check(module, profile), Is.Empty);
    string[] names = ["Returns", "Breaks", "Continues", "Nested", "Tests"];
    var printed = RunHarness(JvmEmitter.Emit(module, profile), $$"""
      public class Harness {
        public static void main(String[] args) {
          {{string.Concat(names.Select(name => $"System.out.println(Endless.{name}(5)); "))}}
          try { Endless.Throws(5); } catch (IllegalStateException e) { System.out.println("thrown"); }
        }
      }
      """);
    Assert.That(printed, Is.EqualTo(string.Join('\n', names.Select(name => $"{IrInterpreter.Call(module, name, [5])}").Append("thrown"))));
    Assert.That(() => IrInterpreter.Call(module, "Throws", [5]), Throws.InstanceOf<IrException>());
  }

  /// <summary>Test design 5: the loop is all there is of the method: its body and a jump back, behind the <c>nop</c> that keeps the target from offset 0.</summary>
  [TestCase("While"), TestCase("DoWhile"), TestCase("For")]
  public void Loop_NothingLeaves_IsItsBodyAndAJumpBack(string kind) {
    var function = Function("Spin", IrType.I32, [_n, _i], Loop(kind, B(true)));
    var bytes = JvmEmitter.Emit(new("Endless", [function]), null, new() { PackageFormat = JvmPackageFormat.Class }).Single().GetBytes();
    // The length of the code, then nop, iload_1, iconst_1, iadd, istore_1, goto -4.
    byte[] code = [0, 0, 0, 8, 0x00, 0x1B, 0x04, 0x60, 0x3C, 0xA7, 0xFF, 0xFC];
    Assert.That(bytes.AsSpan().IndexOf(code), Is.Positive);
  }

}
