using System.Linq;
using NUnit.Framework;
using Polypiler.Core.Backends.Cpp;
using Polypiler.Core.IR;
using static Polypiler.Tests.Backends.Cpp.CppTestHarness;

namespace Polypiler.Tests.Backends.Cpp;

/// <summary>A section of a <c>switch</c> has one <c>break</c>, and none where it ends itself; a block alone in it is the section (#4693).</summary>
[TestFixture]
public sealed class CppSwitchSectionTests {

  private static readonly IrLocal _n = L("n", IrType.I32);
  private static readonly IrLocal _r = L("r", IrType.I32);

  private static readonly IrStmt _set = new IrAssign(_r, I(1));
  private static readonly IrStmt _return = new IrReturn(I(2));
  private static readonly IrExpr _positive = Bin(IrBinaryOp.Greater, R(_n), I(0));

  private static IrBlock Body(string kind) => kind switch {
    "assignment" => Block(_set),
    "nothing" => Block(),
    "break" => Block(_set, new IrBreak()),
    "return" => Block(_return),
    "continue" => Block(new IrContinue()),
    "throw" => Block(new IrThrow(new IrNew(IrType.Object(IrExceptionClass.ArgumentException), IrExceptionClass.Constructor(IrExceptionClass.ArgumentException, 1), [new IrStrConst("n")]))),
    "block" => Block(Block(_set, new IrBreak())),
    "blocks" => Block(Block(Block(_set))),
    "block and more" => Block(Block(_set), _set),
    "both branches" => Block(new IrIf(_positive, Block(_return), Block(new IrBreak()))),
    "one branch" => Block(new IrIf(_positive, Block(_return), Block(_set))),
    "no other branch" => Block(new IrIf(_positive, Block(_return), null)),
    // The break leaves the loop, not the section.
    _ => Block(new IrWhile(_positive, Block(new IrBreak())))
  };

  private static string Section(string kind) {
    var module = new IrModule("M", [Function("f", IrType.I32, [_n], new IrDeclare(_r, I(0)),
      new IrWhile(Bin(IrBinaryOp.Less, R(_r), I(1)), Block(new IrSwitch(R(_n), [new([1], false, Body(kind)), new([], true, Block(_return))]), new IrAssign(_r, I(5)))),
      new IrReturn(R(_r)))]);
    Assert.That(IrVerifier.Verify(module), Is.Empty);
    var text = string.Concat(CppEmitter.Emit(module, CppProfile.Cpp20).Select(file => file.Content)).ReplaceLineEndings("\n");
    var start = text.IndexOf("case 1:\n", System.StringComparison.Ordinal);
    var lines = text[start..text.IndexOf("default:\n", System.StringComparison.Ordinal)].Split('\n', System.StringSplitOptions.RemoveEmptyEntries | System.StringSplitOptions.TrimEntries);
    return string.Join(' ', lines);
  }

  [TestCase("assignment", "case 1: { r = 1; break; }")]
  [TestCase("nothing", "case 1: { break; }")]
  [TestCase("break", "case 1: { r = 1; break; }")]
  [TestCase("return", "case 1: { return 2; }")]
  [TestCase("continue", "case 1: { continue; }")]
  [TestCase("block", "case 1: { r = 1; break; }")]
  [TestCase("blocks", "case 1: { r = 1; break; }")]
  [TestCase("block and more", "case 1: { { r = 1; } r = 1; break; }")]
  [TestCase("both branches", "case 1: { if (n > 0) { return 2; } else { break; } }")]
  [TestCase("one branch", "case 1: { if (n > 0) { return 2; } else { r = 1; } break; }")]
  [TestCase("no other branch", "case 1: { if (n > 0) { return 2; } break; }")]
  [TestCase("loop", "case 1: { while (n > 0) { break; } break; }")]
  public void ASection_EndsOnce(string kind, string expected) => Assert.That(Section(kind), Is.EqualTo(expected));

  [Test]
  public void AThrow_EndsASection() => Assert.That(Section("throw"), Does.EndWith("; }").And.Contain("throw ").And.Not.Contain("break;"));

  /// <summary>Test design of #4693: sections that break, return, throw, go on with a loop, share labels and declare the same name.</summary>
  private const string Program = """
    public static class Choices {
      public static int F(int n) {
        var sum = 0;
        for (var i = 0; i < 6; ++i) {
          switch (n + i) {
            case 0: { var t = i * 3; sum += t; break; }
            case 1: continue;
            case 2: case 3: { var t = i + 100; if (n > 1) return t; else break; }
            case 4: while (true) { sum += 7; if (sum > 20) break; } break;
            case 5: { var t = i; { sum -= t; } } break;
            case 9: try { if (i > 1) throw new System.ArgumentException("nine"); } catch (System.ArgumentException) { sum += 1000; } break;
            default: sum *= 2; break;
          }
          sum += i;
        }
        return sum;
      }
    }
    """;

  [Test, Category("Slow")]
  public void Sections_GiveTheValuesOfDotNet([Values] CppStandard standard)
    => GivesTheValuesOfDotNet(Program, "choices", DotNet, [-3, 0, 1, 2, 3, 4, 5, 9], standard);

  private const string DotNet = "F: 21 30 59 100 100 1191 2035 57";

}
