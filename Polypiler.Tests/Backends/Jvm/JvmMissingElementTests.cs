using System;
using System.Collections.Generic;
using System.Linq;
using NUnit.Framework;
using Polypiler.Cli;
using Polypiler.Core.Backends.Jvm;
using Polypiler.Core.IR;
using Polypiler.Core.IR.Interpreter;
using Polypiler.Core.Optimize.Target;
using static Polypiler.Tests.Backends.Jvm.JvmTestRunner;

namespace Polypiler.Tests.Backends.Jvm;

/// <summary>
/// Conversions of sums with an element that may be missing (#3463). Every module is run by the interpreter before and
/// after, and one by java, whose values are written out as ECMA-262 gives them.
/// </summary>
[TestFixture]
public sealed class JvmMissingElementTests {

  private static readonly IrLocal _k = L("k", IrType.Array(IrType.U32));
  private static readonly IrLocal _d = L("d", IrType.Array(IrType.F64));
  private static readonly IrLocal _i = L("i", IrType.I32);
  private static readonly IrLocal _j = L("j", IrType.I32);
  private static readonly IrLocal _a = L("a", IrType.U32);
  private static readonly IrLocal _t = L("t", IrType.I32);
  private static readonly IrLocal _v = L("v", IrType.F64);

  private static readonly IrLocal[] _parameters = [_i, _j, _a];

  private static readonly long[] _words = [0, int.MaxValue, 1L << 31, uint.MaxValue];
  private static readonly double[] _floats = [0.5, -1.25, 1e300, 4294967296.0 * 3 + 7];

  private static IrExpr Float(IrExpr value) => new IrConvert(IrType.F64, value);

  private static IrExpr ToInt32(IrExpr value) => new IrIntrinsic(IrIntrinsicOp.ToInt32, IrType.I32, [value]);

  private static IrExpr ToUint32(IrExpr value) => new IrIntrinsic(IrIntrinsicOp.ToUint32, IrType.U32, [value]);

  private static IrExpr Inside(IrExpr index) => Bin(IrBinaryOp.Greater, new IrConvert(IrType.U32, new IrArrayLength(R(_k))), new IrConvert(IrType.U32, index));

  /// <summary><c>k[index]</c> as the JavaScript frontend gives it.</summary>
  private static IrConditional Element(IrExpr index) => new(Inside(index), Float(new IrArrayLoad(R(_k), index)), F64(double.NaN));

  private static IrExpr Add(IrExpr left, IrExpr right) => Bin(IrBinaryOp.Add, left, right);

  private static IrModule Module(IrExpr result) => Module(new IrReturn(result));

  /// <summary>A function <c>(i, j, a)</c> with the arrays <c>k</c> and <c>d</c>.</summary>
  private static IrFunction Of(string name, IrLocal[] parameters, params IrStmt[] body) => Function(name, ((IrReturn)body[^1]).Value!.Type, parameters, [
    new IrDeclare(_k, new IrNewArray(_k.Type, I(_words.Length))),
    .. _words.Select((word, index) => new IrStore(R(_k), I(index), C(IrType.U32, word))),
    new IrDeclare(_d, new IrNewArray(_d.Type, I(_floats.Length))),
    .. _floats.Select((number, index) => new IrStore(R(_d), I(index), F64(number))),
    .. body
  ]);

  private static IrModule Module(params IrStmt[] body) => new("M", [Of("f", _parameters, body)]);

  private static IrModule Legal(IrModule module, TargetPassOptions? passes = null)
    => JvmEmitter.Legalize(module, () => PrecomputedImplementations.Module, passes: passes);

  private static IEnumerable<IrExpr> Nodes(IrModule module) => IrTree.Nodes(module.Functions[0].Body);

  /// <summary>Whether the function computes with a float: the elements stored in <c>d</c> are constants.</summary>
  private static bool HasFloats(IrModule module) => Nodes(module).Any(node => node.Type == IrType.F64 && !_floats.Any(number => node == F64(number)));

  private static bool HasNaN(IrModule module) => Nodes(module).Any(JvmMissingElements.IsNaN);

  private static string Ran(IrModule module, int i, int j, long a) {
    var ran = IrInterpreter.Run(module, "f", [IrValue.Of(IrType.I32, i), IrValue.Of(IrType.I32, j), IrValue.Of(IrType.U32, a)]);
    return $"{ran.Outcome} {ran.Value} {ran.Trap}";
  }

  /// <summary>The legalized module, well typed and with the results of the one before, for elements inside and outside.</summary>
  private static IrModule Checked(IrModule module) {
    var legal = Legal(module);
    Assert.That(IrVerifier.Verify(module), Is.Empty);
    Assert.That(IrVerifier.Verify(legal), Is.Empty);
    foreach (var i in new[] { -1, 0, 1, 2, 3, 4, int.MinValue })
      foreach (var j in new[] { -1, 0, 3, 4 })
        foreach (var a in _words)
          Assert.That(Ran(legal, i, j, a), Is.EqualTo(Ran(module, i, j, a)), $"f({i}, {j}, {a})");
    return legal;
  }

  private static void IsOnIntegers(IrExpr result, string what) => Assert.That(HasFloats(Checked(Module(result))), Is.False, what);

  private static void Stays(IrExpr result, string what) => Assert.That(HasNaN(Checked(Module(result))), Is.True, what);

  /// <summary>Test design 1 and 2.</summary>
  [Test, Category("Slow")]
  public void ASumWithAMissingElement_IsComputedWithIntegers() => Assert.Multiple(() => {
    var (element, other, word) = (Element(R(_i)), Element(R(_j)), Float(R(_a)));
    foreach (var convert in new Func<IrExpr, IrExpr>[] { ToInt32, ToUint32 }) {
      IsOnIntegers(convert(Add(word, element)), "on the right");
      IsOnIntegers(convert(Add(element, word)), "on the left");
      IsOnIntegers(convert(Add(element, other)), "on both sides");
      IsOnIntegers(convert(Add(Add(word, element), Add(other, F64(1)))), "two among others");
      IsOnIntegers(convert(Bin(IrBinaryOp.Subtract, word, element)), "in a difference");
      IsOnIntegers(convert(Bin(IrBinaryOp.Multiply, element, F64(3))), "in a product");
      IsOnIntegers(convert(new IrUnary(IrUnaryOp.Negate, element)), "in a negation");
      IsOnIntegers(convert(Bin(IrBinaryOp.Remainder, element, F64(17))), "in a remainder");
    }
  });

  /// <summary>Test design 3.</summary>
  [Test]
  public void AProductADoubleRounds_StaysOne() => Assert.Multiple(() => {
    IsOnIntegers(ToInt32(Bin(IrBinaryOp.Multiply, Element(R(_i)), F64(1 << 20))), "below 2^53");
    Stays(ToInt32(Bin(IrBinaryOp.Multiply, Element(R(_i)), F64(1 << 21))), "at 2^53");
  });

  /// <summary>Test design 4.</summary>
  [Test]
  public void AChoiceAlone_IsOneOfIntegers() => Assert.Multiple(() => {
    var (element, less) = (Element(R(_i)), Bin(IrBinaryOp.Less, R(_i), R(_j)));
    IsOnIntegers(ToUint32(element), "of the same type");
    IsOnIntegers(ToInt32(element), "of another type");
    IsOnIntegers(ToInt32(new IrConditional(less, F64(double.NaN), Float(R(_a)))), "missing where the test holds");
    IsOnIntegers(ToInt32(new IrConditional(less, F64(double.NaN), F64(double.NaN))), "missing always");
    IsOnIntegers(ToInt32(new IrConditional(less, element, Float(R(_a)))), "in a choice");
    IsOnIntegers(ToInt32(new IrConditional(less, Float(R(_a)), Add(element, F64(1)))), "in a sum in a choice");
    IsOnIntegers(ToInt32(Add(F64(1), new IrConditional(less, element, Float(R(_a))))), "in a choice in a sum");
    IsOnIntegers(ToInt32(Add(F64(1), new IrConditional(less, F64(double.NaN), F64(double.NaN)))), "missing always, in a sum");

    // An element of floats is converted where it is read, and nothing where there is none.
    var inside = Bin(IrBinaryOp.Greater, new IrConvert(IrType.U32, new IrArrayLength(R(_d))), new IrConvert(IrType.U32, R(_i)));
    Assert.That(HasNaN(Checked(Module(ToInt32(new IrConditional(inside, new IrArrayLoad(R(_d), R(_i)), F64(double.NaN)))))), Is.False);
  });

  /// <summary>Test design 5: the operands are evaluated once, in their order, whether the element is there or not.</summary>
  [Test]
  public void TheOrderOfEffects_Stays() => Assert.Multiple(() => {
    // t is written in front of the test that reads it, behind it, and read at the end.
    var first = Float(new IrBind(_t, R(_j)));
    var last = Float(new IrStep(R(_t), true, false, false));
    foreach (var sum in new[] { Add(first, Element(R(_t))), Add(Add(first, Element(R(_i))), last), Add(Add(first, Element(R(_t))), Add(last, Element(R(_t)))) }) {
      var module = new IrModule("M", [Of("f", [_i, _j, L("b", IrType.U32)], new IrDeclare(_t, I(9)), new IrDeclare(_a, ToUint32(sum)),
        new IrReturn(Add(Bin(IrBinaryOp.Multiply, R(_a), U32(16)), new IrConvert(IrType.U32, R(_t)))))]);
      Assert.That(HasFloats(Checked(module)), Is.False);
    }

    // An operand that traps does so with an element missing in front of it and behind it.
    var trapping = Float(new IrArrayLoad(R(_k), R(_j)));
    foreach (var sum in new[] { Add(trapping, Element(R(_i))), Add(Element(R(_i)), trapping) }) {
      IsOnIntegers(ToInt32(sum), "a trap");
      Assert.That(Ran(Legal(Module(ToInt32(sum))), -1, 4, 0), Does.Contain("Index"));
    }
  });

  /// <summary>Test design 6.</summary>
  [Test]
  public void WhatIsNoWholeNumber_Stays() => Assert.Multiple(() => {
    var element = Element(R(_i));
    Stays(new IrConvert(IrType.I32, Add(element, F64(1)), IrConversion.Trap), "a conversion that traps");
    Stays(new IrConvert(IrType.I32, Add(element, F64(1)), IrConversion.Saturate), "a conversion that saturates");
    Stays(ToInt32(Add(Float(R(_a)), F64(double.NaN))), "no side of a choice");
    Stays(ToInt32(Add(element, F64(0.5))), "a fraction");
    Stays(ToInt32(Bin(IrBinaryOp.Remainder, Float(R(_a)), element)), "a divisor");
    Stays(ToInt32(new IrIntrinsic(IrIntrinsicOp.Floor, IrType.F64, [element])), "another function's argument");
  });

  /// <summary>A function that converts is seen through where the missing element gives 0, and called where it traps.</summary>
  [Test]
  public void ACallThatConverts_IsSeenThrough() => Assert.Multiple(() => {
    IrModule Calling(IrExpr conversion) {
      var function = Function("conv", conversion.Type, [_v], new IrReturn(conversion)) with { IsPublic = false };
      var module = Module(new IrCall("conv", conversion.Type, [Add(Float(R(_a)), Element(R(_i)))]));
      return module with { Functions = [.. module.Functions, function] };
    }

    Assert.That(HasFloats(Checked(Calling(ToUint32(R(_v))))), Is.False);
    Assert.That(HasFloats(Checked(Calling(new IrConvert(IrType.U32, ToInt32(R(_v)))))), Is.False);
    foreach (var contract in new[] { IrConversion.Trap, IrConversion.Saturate })
      Assert.That(Nodes(Checked(Calling(new IrConvert(IrType.I32, R(_v), contract)))).OfType<IrCall>().Any(call => call.Function == "conv"), Is.True, $"{contract}");
  });

  /// <summary>Test design 7: each expression has a variable of its own; a lambda, in which O0030 computes nothing, keeps its floats.</summary>
  [Test]
  public void EveryPlaceOfAConversion_IsRewritten() => Assert.Multiple(() => {
    var sum = ToInt32(Add(Float(R(_a)), Element(R(_i))));
    IsOnIntegers(Bin(IrBinaryOp.Xor, sum, ToInt32(Add(Element(R(_j)), Float(sum)))), "one in another");
    var value = Module(new IrDeclare(_t, I(0)), new IrReturn(Add(new IrBlockValue(Block(new IrAssign(_t, sum)), Add(R(_t), sum)), I(1))));
    Assert.That(HasFloats(Checked(value)), Is.False, "a block value");

    var nested = Module(new IrDeclare(_t, I(0)), Block(new IrAssign(_t, sum), Block(new IrAssign(_t, Add(R(_t), sum)))), new IrReturn(R(_t)));
    Assert.That(HasFloats(Checked(nested)), Is.False, "blocks");
    foreach (var (body, result) in new (IrExpr, IrExpr)[] { (I(3), R(_t)), (sum, R(_t)), (I(3), sum) }) {
      var one = Module(new IrDeclare(_t, I(0)), new IrReturn(Add(new IrBlockValue(Block(new IrAssign(_t, body)), result), I(1))));
      Assert.That(HasFloats(Checked(one)), Is.False, "a block value with one place or none");
      Assert.That(ReferenceEquals(JvmMissingElements.Run(one), one), Is.EqualTo(body != sum && result != sum));
    }

    var lambda = new IrLambda(IrType.Function(IrType.I32), [_k, _i, _a], [], [_t], Block(new IrDeclare(_t, sum), new IrReturn(R(_t))));
    Stays(Bin(IrBinaryOp.Xor, new IrInvoke(IrType.I32, lambda, []), sum), "a lambda");

    // while (t < 5 && ToInt32(k[t] + 1) != 0) t++
    var condition = Bin(IrBinaryOp.LogicalAnd, Bin(IrBinaryOp.Less, R(_t), I(9)), Bin(IrBinaryOp.NotEqual, ToInt32(Add(Element(R(_t)), F64(1))), I(0)));
    var loop = Module(new IrDeclare(_t, R(_i)), new IrWhile(condition, Block(new IrAssign(_t, Add(R(_t), I(1))))), new IrReturn(R(_t)));
    Assert.That(HasFloats(Checked(loop)), Is.False, "a condition");
  });

  /// <summary>
  /// A constructor begins with the call of its base's: no variable is declared in front of it, so a sum in it keeps its
  /// double. An element alone needs none, nor does a statement behind the call.
  /// </summary>
  [Test]
  public void TheCallOfABaseConstructor_StaysTheFirstStatement() {
    static IrClassType Class(string name, IrClassType? above, IrField[] fields, IrConstructor constructor) {
      var type = new IrClassType(name);
      type.Define(fields);
      type.Inherit(above, []);
      type.DefineMembers([constructor], [], [], []);
      return type;
    }

    var held = new IrField("held", IrType.I32, false);
    var (rootCtor, leafCtor) = (new IrConstructor("Root..ctor"), new IrConstructor("Leaf..ctor"));
    var root = Class("Root", null, [held], rootCtor);
    var leaf = Class("Leaf", root, [], leafCtor);
    var (rootThis, leafThis) = (L("this", IrType.Object(root)), L("this", IrType.Object(leaf)));
    var (x, y) = (L("x", IrType.I32), L("y", IrType.I32));
    var (sum, alone) = (ToInt32(Add(Float(R(_a)), Element(R(_i)))), ToInt32(Element(R(_i))));
    var module = new IrModule("M", [
      Function("Root..ctor", IrType.Void, [rootThis, x, y], new IrFieldStore(R(rootThis), held, Add(R(x), R(y)))),
      Function("Leaf..ctor", IrType.Void, [leafThis, _k, _i, _a],
        new IrExprStmt(new IrCall("Root..ctor", IrType.Void, [R(leafThis), sum, alone])),
        new IrFieldStore(R(leafThis), held, Bin(IrBinaryOp.Xor, new IrFieldLoad(R(leafThis), held), sum))),
      Of("f", _parameters, new IrReturn(new IrFieldLoad(new IrNew(IrType.Object(leaf), leafCtor, [R(_k), R(_i), R(_a)]), held)))
    ]) { Types = [root, leaf] };
    var legal = Checked(module);
    var body = legal.Functions.Single(function => function.Name == "Leaf..ctor").Body.Statements;
    Assert.That(body[0], Is.InstanceOf<IrExprStmt>());
    Assert.That(IrTree.Nodes(body[0]).Count(JvmMissingElements.IsNaN), Is.EqualTo(1));
    Assert.That(body.Skip(1).SelectMany(IrTree.Nodes).Any(node => node.Type == IrType.F64), Is.False);
  }

  /// <summary>A name the function has already is not taken again.</summary>
  [Test]
  public void ItsVariable_HasANameOfItsOwn() {
    var taken = L("$whole", IrType.I32);
    var module = Module(new IrDeclare(taken, I(5)), new IrReturn(Add(ToInt32(Add(Float(R(_a)), Element(R(_i)))), R(taken))));
    Assert.That(Checked(module).Functions[0].Locals.Select(local => local.Name), Is.SupersetOf(new[] { "$whole", "$whole2" }));
  }

  /// <summary>Test design 8.</summary>
  [Test]
  public void TheOptions_SwitchItOff() {
    var module = Module(ToInt32(Add(Float(R(_a)), Element(R(_i)))));
    Assert.That(HasNaN(Legal(module, TargetPassOptions.None)), Is.True);
    Assert.That(HasNaN(Legal(module, new TargetPassOptions { Disabled = new HashSet<string> { "O0030" } })), Is.True);
    var once = Legal(module);
    Assert.That(HasNaN(once), Is.False);
    Assert.That(Nodes(Legal(once)).Count(), Is.EqualTo(Nodes(once).Count()));

    var without = Module(Add(R(_i), R(_j)));
    Assert.That(JvmMissingElements.Run(without), Is.SameAs(without));
  }

  /// <summary>Test design 2 on java: the low 32 bits of the sum with an element there, 0 without one; no float in the class.</summary>
  [Test]
  public void TheClass_GivesWhatEcmaScriptGives() {
    var module = new IrModule("M", [
      Of("add", _parameters, new IrReturn(ToInt32(Add(Float(R(_a)), Element(R(_i)))))),
      Of("both", _parameters, new IrReturn(ToInt32(Add(Element(R(_i)), Element(R(_j)))))),
      Of("alone", _parameters, new IrReturn(ToInt32(Element(R(_i))))),
      Of("minus", _parameters, new IrReturn(ToInt32(Bin(IrBinaryOp.Subtract, Element(R(_i)), Float(R(_a))))))
    ]);
    var output = RunHarness(JvmEmitter.Emit(Legal(module)), """
      public class Harness {
        public static void main(String[] args) {
          for (int i = -1; i < 5; i++)
            for (int j = 3; j < 5; j++)
              System.out.println(M.add(i, j, -2) + " " + M.both(i, j, 0) + " " + M.alone(i, j, 0) + " " + M.minus(i, j, 1));
        }
      }
      """);
    Assert.That(output.Split('\n'), Is.EqualTo(new[] {
      "0 0 0 0", "0 0 0 0",
      "-2 -1 0 -1", "-2 0 0 -1",
      "2147483645 2147483646 2147483647 2147483646", "2147483645 0 2147483647 2147483646",
      "2147483646 2147483647 -2147483648 2147483647", "2147483646 0 -2147483648 2147483647",
      "-3 -2 -1 -2", "-3 0 -1 -2",
      "0 0 0 0", "0 0 0 0"
    }));
  }

}
