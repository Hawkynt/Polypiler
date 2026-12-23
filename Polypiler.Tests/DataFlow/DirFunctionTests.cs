using System;
using System.Linq;
using NUnit.Framework;
using Polypiler.Core.DataFlow;
using Polypiler.Core.IR;

namespace Polypiler.Tests.DataFlow;

/// <summary>
/// <see cref="DirFunction"/>, the arena of ADR 0100: handles, constants interned per type and value,
/// <see cref="DirFunction.ReplaceUses"/> as an alias every read resolves, <see cref="DirFunction.RemoveParameter"/>
/// together with the arguments of every incoming edge, <see cref="DirFunction.Predecessors"/> and
/// <see cref="DirFunction.Clone"/>. The expected states are written by hand from the record.
/// </summary>
[TestFixture]
public sealed class DirFunctionTests {

  private static DirFunction Sum() => DirText.Parse(DirTextTests.Sum);

  /// <summary>The blocks of the loop: entry, loop, body, exit.</summary>
  private static (DirBlock Entry, DirBlock Loop, DirBlock Body, DirBlock Exit) Blocks(DirFunction function)
    => (function.Blocks[0], function.Blocks[1], function.Blocks[2], function.Blocks[3]);

  /// <summary>A constant is one value per type and value, usable in every block.</summary>
  [Test]
  public void Constants_AreInternedPerTypeAndValue() {
    var function = new DirFunction("f", IrType.Void);
    var one = function.Constant(IrType.I32, 1);
    Assert.Multiple(() => {
      Assert.That(function.Constant(IrType.I32, 1), Is.EqualTo(one));
      Assert.That(function.Constant(IrType.I64, 1), Is.Not.EqualTo(one));
      Assert.That(function.KindOf(one), Is.EqualTo(DirValueKind.Constant));
      Assert.That(function.ConstantBits(one), Is.EqualTo(1));
      Assert.That(function.BlockOf(one), Is.Null);
      Assert.That(function.NameOf(one), Is.Null);
      Assert.That(() => function.Constant(IrType.String, 0), Throws.ArgumentException);
      Assert.That(() => function.Constant(null!, 0), Throws.ArgumentNullException);
    });
  }

  /// <summary>Every edge is listed as a predecessor of its target, in the order the terminators were set, and a new terminator takes the old edges away.</summary>
  [Test]
  public void Predecessors_FollowTheTerminators() {
    var function = Sum();
    var (entry, loop, body, exit) = Blocks(function);
    Assert.Multiple(() => {
      Assert.That(function.Predecessors(loop), Is.EqualTo(new[] { new DirPredecessor(entry, 0), new DirPredecessor(body, 0) }));
      Assert.That(function.Predecessors(body), Is.EqualTo(new[] { new DirPredecessor(loop, 0) }));
      Assert.That(function.Predecessors(exit), Is.EqualTo(new[] { new DirPredecessor(loop, 1) }));
      Assert.That(function.Predecessors(entry), Is.Empty);
    });

    function.SetTerminator(body, new DirJump(new DirEdge(exit, [function.ParametersOf(loop)[1]])));
    Assert.Multiple(() => {
      Assert.That(function.Predecessors(loop), Is.EqualTo(new[] { new DirPredecessor(entry, 0) }));
      Assert.That(function.Predecessors(exit), Is.EqualTo(new[] { new DirPredecessor(loop, 1), new DirPredecessor(body, 0) }));
    });
  }

  /// <summary>Replacing a value changes every use, in instructions and terminators, and a chain of replacements resolves to its end.</summary>
  [Test]
  public void ReplaceUses_ChangesEveryUse() {
    var function = Sum();
    var (_, loop, body, _) = Blocks(function);
    var i = function.ParametersOf(loop)[0];
    var s2 = function.InstructionsOf(body)[0];
    var i2 = function.InstructionsOf(body)[1];
    function.ReplaceUses(i2, s2);
    function.ReplaceUses(s2, function.Parameters[0]);

    Assert.Multiple(() => {
      Assert.That(function.Resolve(i2), Is.EqualTo(function.Parameters[0]));
      Assert.That(function.Resolve(i2), Is.EqualTo(function.Parameters[0]), "a second read takes the shortened chain");
      Assert.That(function.Resolve(i), Is.EqualTo(i));
      Assert.That(((DirJump)function.TerminatorOf(body)!).Target.Arguments, Is.EqualTo(new[] { function.Parameters[0], function.Parameters[0] }));
    });

    function.ReplaceUses(i2, function.Parameters[0]);
    Assert.That(function.Resolve(i2), Is.EqualTo(function.Parameters[0]), "replacing a value by what it already reads changes nothing");
  }

  /// <summary>A replacement of another type, or of a value that is not the function's, is refused; one that already reads the value changes nothing.</summary>
  [Test]
  public void ReplaceUses_RefusesWhatCannotBe() {
    var function = Sum();
    var (_, loop, body, _) = Blocks(function);
    var c = function.InstructionsOf(loop)[0];
    var s2 = function.InstructionsOf(body)[0];
    var i2 = function.InstructionsOf(body)[1];
    function.ReplaceUses(i2, s2);
    Assert.Multiple(() => {
      Assert.That(() => function.ReplaceUses(s2, c), Throws.ArgumentException.With.Message.Contains("has type bool"));
      Assert.That(() => function.ReplaceUses(new DirValue(999), s2), Throws.ArgumentException.With.Message.Contains("is not a value of 'sum'"));
      Assert.That(() => function.ReplaceUses(s2, new DirValue(-1)), Throws.ArgumentException);
    });

    function.ReplaceUses(s2, i2);
    Assert.Multiple(() => {
      Assert.That(function.Resolve(s2), Is.EqualTo(s2), "no cycle forms");
      Assert.That(function.Resolve(i2), Is.EqualTo(s2));
    });
  }

  /// <summary>Removing an instruction takes it out of its block; the value stays, defined nowhere, and only an instruction of a block can go.</summary>
  [Test]
  public void RemoveInstruction_TakesItOutOfItsBlock() {
    var function = DirText.Parse("fn f(a: i32) -> i32 {\nentry:\n  x = add.i32 a, 1\n  y = mul.i32 a, 2\n  return y\n}");
    var x = function.InstructionsOf(function.Entry)[0];
    function.RemoveInstruction(x);
    Assert.Multiple(() => {
      Assert.That(function.BlockOf(x), Is.Null);
      Assert.That(function.KindOf(x), Is.EqualTo(DirValueKind.Instruction));
      Assert.That(DirText.Print(function), Is.EqualTo("fn f(a: i32) -> i32 {\nentry:\n  y = mul.i32 a, 2\n  return y\n}"));
      Assert.That(() => function.RemoveInstruction(x), Throws.ArgumentException.With.Message.Contains("no instruction of a block"));
      Assert.That(() => function.RemoveInstruction(function.Parameters[0]), Throws.ArgumentException);
      Assert.That(() => function.RemoveInstruction(new DirValue(99)), Throws.ArgumentException);
    });
  }

  /// <summary>Removing a parameter removes its argument from every edge into the block, of every kind of terminator.</summary>
  [Test]
  public void RemoveParameter_RemovesTheArgumentOfEveryEdge() {
    var function = DirText.Parse("""
      fn f(v: i32, c: bool, t: u64) {
      entry: branch c, sw(1, 2), sw(3, 4)
      sw(a: i32, b: i32): switch v, 1: join(a, b, 5), default: ind(a)
      ind(x: i32): indirect_jump t -> [join(x, x, 6)]
      join(p: i32, q: i32, r: i32): return
      }
      """);
    var sw = function.Blocks[1];
    var join = function.Blocks[3];
    var removed = function.ParametersOf(join)[1];
    function.RemoveParameter(join, 1);
    function.RemoveParameter(sw, 0);

    Assert.Multiple(() => {
      Assert.That(function.BlockOf(removed), Is.Null);
      Assert.That(function.ParametersOf(join).Select(function.NameOf), Is.EqualTo(new[] { "p", "r" }));
      Assert.That(DirText.Print(function), Is.EqualTo(DirTextTests.Lf("""
        fn f(v: i32, c: bool, t: u64) {
        entry: branch c, sw(2), sw(4)
        sw(b: i32): switch v, 1: join(a, 5), default: ind(a)
        ind(x: i32): indirect_jump t -> [join(x, 6)]
        join(p: i32, r: i32): return
        }
        """)));
      Assert.That(() => function.RemoveParameter(function.Entry, 0), Throws.ArgumentException.With.Message.Contains("entry block"));
      Assert.That(() => function.RemoveParameter(join, 2), Throws.InstanceOf<ArgumentOutOfRangeException>());
      Assert.That(() => function.RemoveParameter(join, -1), Throws.InstanceOf<ArgumentOutOfRangeException>());
    });
  }

  /// <summary>An edge that passes fewer arguments than the block has parameters keeps what it has when one is removed past its end.</summary>
  [Test]
  public void RemoveParameter_PastTheArgumentsOfAShortEdge() {
    var function = DirText.Parse("fn f() {\nentry: jump b(1:i32)\nb(x: i32, y: i32): return\n}");
    function.RemoveParameter(function.Blocks[1], 1);
    Assert.That(DirText.Print(function), Is.EqualTo("fn f() {\nentry: jump b(1)\nb(x: i32): return\n}"));
  }

  /// <summary>A clone changes independently of the original, and numbers its values and blocks the same.</summary>
  /// <summary>A value keeps the origins recorded for it, also in a clone; a value with none has none.</summary>
  [Test]
  public void Origins_AreKeptPerValue() {
    var function = DirText.Parse(DirTextTests.Sum);
    var value = function.InstructionsOf(function.Blocks[2])[0];
    var origins = new Origin[] { new SourceSpan(0, 1, 2, 1, 9), new Synthetic("p") };
    function.SetOrigins(value, origins);
    var clone = function.Clone();
    Assert.Multiple(() => {
      Assert.That(function.OriginsOf(value), Is.EqualTo(origins));
      Assert.That(clone.OriginsOf(value), Is.EqualTo(origins));
      Assert.That(function.OriginsOf(function.Parameters[0]), Is.Empty);
      Assert.That(() => function.SetOrigins(value, null!), Throws.ArgumentNullException);
      Assert.That(() => function.SetOrigins(new DirValue(999), []), Throws.ArgumentException);
    });
  }

  [Test]
  public void Clone_IsIndependent() {
    var function = Sum();
    var copy = function.Clone();
    var (_, loop, body, _) = Blocks(copy);
    copy.ReplaceUses(copy.InstructionsOf(body)[0], copy.ParametersOf(loop)[1]);
    copy.AddBlock("extra");
    Assert.Multiple(() => {
      Assert.That(DirText.Print(function), Is.EqualTo(DirTextTests.Lf(DirTextTests.Sum)));
      Assert.That(copy.Blocks, Has.Count.EqualTo(5));
      Assert.That(function.Blocks, Has.Count.EqualTo(4));
      Assert.That(copy.Constant(IrType.I32, 0), Is.EqualTo(function.Constant(IrType.I32, 0)));
    });
  }

  /// <summary>An instruction reads as what it computes, its type and its resolved arguments; a parameter is no instruction.</summary>
  [Test]
  public void InstructionOf_ReadsTheInstruction() {
    var function = Sum();
    var (_, loop, _, _) = Blocks(function);
    var c = function.InstructionsOf(loop)[0];
    var instruction = function.InstructionOf(c);
    Assert.Multiple(() => {
      Assert.That(instruction.Operation, Is.EqualTo(new DirBinary(IrBinaryOp.Less)));
      Assert.That(instruction.Type, Is.EqualTo(IrType.Bool));
      Assert.That(instruction.Arguments, Is.EqualTo(new[] { function.ParametersOf(loop)[0], function.Parameters[0] }));
      Assert.That(function.BlockOf(c), Is.EqualTo(loop));
      Assert.That(function.KindOf(c), Is.EqualTo(DirValueKind.Instruction));
      Assert.That(() => function.InstructionOf(function.Parameters[0]), Throws.ArgumentException.With.Message.Contains("not defined by an instruction"));
      Assert.That(() => function.ConstantBits(c), Throws.ArgumentException.With.Message.Contains("not a constant"));
    });
  }

  /// <summary>What does not belong to the function, or makes no sense in it, is refused.</summary>
  [Test]
  public void InvalidUse_IsRefused() {
    var function = new DirFunction("f", IrType.Void);
    var foreign = new DirBlock(5);
    Assert.Multiple(() => {
      Assert.That(() => new DirFunction("", IrType.Void), Throws.ArgumentException);
      Assert.That(() => new DirFunction("f", null!), Throws.ArgumentNullException);
      Assert.That(() => function.AddParameter(function.Entry, IrType.Void), Throws.ArgumentException.With.Message.Contains("other than void"));
      Assert.That(() => function.AddParameter(foreign, IrType.I32), Throws.ArgumentException.With.Message.Contains("is not a block of 'f'"));
      Assert.That(() => function.Append(function.Entry, new DirUnary(IrUnaryOp.Negate), IrType.I32, [new DirValue(3)]), Throws.ArgumentException);
      Assert.That(() => function.SetTerminator(function.Entry, new DirJump(DirEdge.To(foreign))), Throws.ArgumentException);
      Assert.That(() => function.SetTerminator(function.Entry, new DirReturn(new DirValue(0))), Throws.ArgumentException);
      Assert.That(() => function.SetTerminator(function.Entry, new DirJump(new DirEdge(function.Entry, [new DirValue(0)]))), Throws.ArgumentException);
      Assert.That(() => function.NameOf(foreign), Throws.ArgumentException);
      Assert.That(() => new DirCall(""), Throws.ArgumentException);
      Assert.That(() => new DirEdge(function.Entry, null!), Throws.ArgumentNullException);
      Assert.That(() => new DirSwitch(new DirValue(0), null!, DirEdge.To(function.Entry)), Throws.ArgumentNullException);
      Assert.That(function.TerminatorOf(function.Entry), Is.Null);
    });
  }

  /// <summary>Handles print as their numbers; the terminators list their edges and operands.</summary>
  [Test]
  public void HandlesAndTerminators_Describe() {
    var block = new DirBlock(2);
    var value = new DirValue(7);
    var edge = new DirEdge(block, [value]);
    Assert.Multiple(() => {
      Assert.That(value.ToString(), Is.EqualTo("v7"));
      Assert.That(block.ToString(), Is.EqualTo("b2"));
      Assert.That(new DirBranch(value, edge, DirEdge.To(block)).Operands, Is.EqualTo(new[] { value }));
      Assert.That(new DirSwitch(value, [new DirSwitchCase(1, edge)], DirEdge.To(block)).Edges, Has.Count.EqualTo(2));
      Assert.That(new DirIndirectJump(value, null).Edges, Is.Empty);
      Assert.That(new DirReturn(null).Operands, Is.Empty);
      Assert.That(new DirReturn(value).Edges, Is.Empty);
      Assert.That(DirTrap.Instance.Edges, Is.Empty);
      Assert.That(DirTrap.Instance.Operands, Is.Empty);
      Assert.That(new DirJump(edge).Operands, Is.Empty);
      Assert.That(new DirBinary(IrBinaryOp.ShiftLeft).IsShift, Is.True);
      Assert.That(new DirBinary(IrBinaryOp.Add).IsTruthValued, Is.False);
    });
  }

}
