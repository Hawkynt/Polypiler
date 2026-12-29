using System;
using System.Collections.Generic;
using System.Linq;
using NUnit.Framework;
using Polypiler.Cli;
using Polypiler.Core.Backends.Cpp;
using Polypiler.Core.IR;
using Polypiler.Core.IR.Interpreter;
using Polypiler.Core.Optimize.Target;
using static Polypiler.Tests.Backends.Cpp.CppTestHarness;

namespace Polypiler.Tests.Backends.Cpp;

/// <summary>
/// Elements that may be missing, <c>inside ? a[i] : NaN</c>, where they are read as words (#3869). Every module is run by
/// the interpreter before and after. The C++ is compiled and run in <c>tests/features/lang/cpp/be-cpp-whole-numbers.feature</c>.
/// </summary>
[TestFixture]
public sealed class CppMissingWordTests {

  private static readonly IrType _words = IrType.Array(IrType.U32);
  private static readonly IrLocal _s = L("s", IrType.U32);
  private static readonly IrLocal _i = L("i", IrType.I32);
  private static readonly IrLocal _x = L("x", IrType.F64);
  private static readonly IrLocal _a = L("a", _words);
  private static readonly IrLocal _b = L("b", _words);
  private static readonly IrLocal _none = L("none", _words);
  private static readonly IrLocal _d = L("d", IrType.Array(IrType.F64));
  private static readonly IrLocal _text = L("text", IrType.String);
  private static readonly IrLocal _t = L("t", IrType.I32);
  private static readonly IrLocal _v = L("v", IrType.F64);

  private static readonly IrBinaryOp[] _operators = [IrBinaryOp.Add, IrBinaryOp.Subtract, IrBinaryOp.Multiply, IrBinaryOp.Divide, IrBinaryOp.Remainder];

  private static readonly IrConst _nan = F64(double.NaN);

  private static IrConvert Float(IrExpr value) => new(IrType.F64, value);

  private static IrConvert Unsigned(IrExpr value) => new(IrType.U32, value);

  private static IrIntrinsic Word(IrExpr value) => new(IrIntrinsicOp.ToInt32, IrType.I32, [value]);

  private static IrBinary Add(IrExpr left, IrExpr right) => Bin(IrBinaryOp.Add, left, right);

  private static IrBinary And(IrExpr left, IrExpr right) => Bin(IrBinaryOp.LogicalAnd, left, right);

  /// <summary><c>u32(a.length) &gt; u32(index)</c>.</summary>
  private static IrBinary Inside(IrLocal array, IrExpr index) => Bin(IrBinaryOp.Greater, Unsigned(new IrArrayLength(R(array))), Unsigned(index));

  private static IrConditional Or(IrExpr condition, IrExpr element, double other = double.NaN) => new(condition, element, F64(other));

  /// <summary>The element at an index as a number, a NaN outside.</summary>
  private static IrConditional Element(IrLocal array, IrExpr index) => Or(Inside(array, index), Float(new IrArrayLoad(R(array), index)));

  private static IrFunction Converting(IrExpr value) => Function("conv", value.Type, [_v], new IrReturn(value)) with { IsPublic = false };

  /// <summary><c>f(s, i, x)</c> with arrays of three words, <c>d</c> of three floats and a text of three characters; <c>none</c> is no array.</summary>
  private static IrModule Module(IrExpr value, params IrFunction[] others) {
    static IrStmt[] Filled(IrLocal array, params IrExpr[] values) => [new IrDeclare(array, new IrNewArray(array.Type, I(values.Length))), .. values.Select((item, at) => new IrStore(R(array), I(at), item))];
    var function = Function("f", value.Type, [_s, _i, _x], [
      .. Filled(_a, C(IrType.U32, 0xFFFFFFFF), C(IrType.U32, 7), C(IrType.U32, 0x80000000)), .. Filled(_b, C(IrType.U32, 5), C(IrType.U32, 0xDEADBEEF), C(IrType.U32, 1)),
      .. Filled(_d, F64(1.5), F64(-3), F64(4294967301)), new IrDeclare(_text, new IrStrConst("abc")), new IrDeclare(_none, new IrNull(_words)), new IrDeclare(_t, I(0)), new IrReturn(value)
    ]);
    return new("M", [function, .. others]);
  }

  private static string Ran(IrModule module, long s, int i) {
    var ran = IrInterpreter.Run(module, "f", [IrValue.Of(IrType.U32, s), IrValue.Of(IrType.I32, i), IrValue.Of(2.5)]);
    return $"{ran.Outcome} {ran.Value} {ran.Trap}";
  }

  private static IrModule Legal(IrModule module, TargetPassOptions? passes = null)
    => CppEmitter.Legalize(module, () => PrecomputedImplementations.Module, passes: passes);

  private static int Missing(IrModule module)
    => module.Functions.Sum(function => IrTree.Nodes(function.Body).Count(node => node is IrConst { Type.Kind: IrTypeKind.F64 } constant && double.IsNaN(BitConverter.Int64BitsToDouble(constant.Value))));

  /// <summary>The NaN left in a module once it is legalized, which is well typed and does what it did.</summary>
  private static int Left(IrModule module) {
    Assert.That(IrVerifier.Verify(module), Is.Empty);
    var legal = Legal(module);
    Assert.That(IrVerifier.Verify(legal), Is.Empty);
    foreach (var s in new long[] { 0, 1, 0x7FFFFFFF, 0xFFFFFFFF })
      foreach (var i in new[] { int.MinValue, -1, 0, 1, 2, 3, int.MaxValue })
        Assert.That(Ran(legal, s, i), Is.EqualTo(Ran(module, s, i)), $"f({s}, {i})");
    return Missing(legal);
  }

  private static int Left(IrExpr value, params IrFunction[] others) => Left(Module(value, others));

  private static bool HasFloat(IrExpr value, params IrFunction[] others)
    => IrTree.Nodes(((IrReturn)Legal(Module(value, others)).Functions[0].Body.Statements[^1]).Value!).Any(node => node.Type == IrType.F64);

  [Test]
  public void AnElementReadAsAWord_IsZeroWhereItIsMissing() => Assert.Multiple(() => {
    Assert.That(Left(Word(Element(_a, R(_i)))), Is.Zero);
    Assert.That(HasFloat(Word(Element(_a, R(_i)))), Is.False);
    Assert.That(Left(new IrIntrinsic(IrIntrinsicOp.ToUint32, IrType.U32, [Element(_a, R(_i))])), Is.Zero, "ToUint32");
    Assert.That(Left(Word(Or(Inside(_d, R(_i)), new IrArrayLoad(R(_d), R(_i))))), Is.Zero, "a float");
  });

  [Test]
  public void ASumWithAMissingElement_IsASumOfIntegers() => Assert.Multiple(() => {
    foreach (var value in new IrExpr[] { Word(Add(Float(R(_s)), Element(_a, R(_i)))), Word(Add(Element(_a, R(_i)), Float(R(_s)))) }) {
      Assert.That(Left(value), Is.Zero);
      Assert.That(HasFloat(value), Is.False);
    }

    var call = new IrCall("conv", IrType.U32, [Add(Float(R(_s)), Element(_a, R(_i)))]);
    Assert.That(Left(call, Converting(Unsigned(Word(R(_v))))), Is.Zero, "in a function that converts it");
    Assert.That(HasFloat(call, Converting(Unsigned(Word(R(_v))))), Is.False);
    Assert.That(Left(new IrCall("conv", IrType.I32, [Or(Inside(_d, R(_i)), new IrArrayLoad(R(_d), R(_i)))]), Converting(Bin(IrBinaryOp.And, Word(R(_v)), I(255)))), Is.Zero, "a float, and a byte of it");
  });

  [Test]
  public void EveryOperatorANaNGoesThrough_IsLookedInto() => Assert.Multiple(() => {
    foreach (var op in _operators)
      foreach (var other in new IrExpr[] { Float(R(_s)), R(_x), F64(0) }) {
        Assert.That(Left(Word(Bin(op, Element(_a, R(_i)), other))), Is.Zero, $"{op}");
        Assert.That(Left(Word(Bin(op, other, Element(_a, R(_i))))), Is.Zero, $"{op}, turned");
      }

    Assert.That(Left(Word(new IrUnary(IrUnaryOp.Negate, Element(_a, R(_i))))), Is.Zero, "a negation");
    foreach (var op in new[] { IrIntrinsicOp.Floor, IrIntrinsicOp.Truncate })
      Assert.That(Left(Word(new IrIntrinsic(op, IrType.F64, [Bin(IrBinaryOp.Divide, Element(_a, R(_i)), F64(3))]))), Is.Zero, $"{op}");
  });

  [Test]
  public void TwoMissingElements_AreOneTest() => Assert.Multiple(() => {
    var next = Bin(IrBinaryOp.Xor, R(_i), I(1));
    Assert.That(Left(Word(Add(Element(_a, R(_i)), Element(_a, next)))), Is.Zero);
    Assert.That(Left(Word(Add(Add(Element(_a, R(_i)), Float(R(_s))), Element(_a, next)))), Is.Zero, "an operand between them");
    Assert.That(Left(Word(Add(Element(_a, R(_i)), Element(_b, R(_i))))), Is.EqualTo(2), "the length of another array may trap");
    Assert.That(Left(Word(Add(Element(_a, R(_i)), Element(_none, R(_i))))), Is.EqualTo(2), "and does");
    Assert.That(Left(Word(Add(Or(Inside(_a, R(_i)), Float(new IrArrayLoad(R(_a), next))), Element(_a, R(_i))))), Is.EqualTo(2), "an element read elsewhere may trap");
    Assert.That(Left(Word(Add(Or(Inside(_a, R(_i)), Float(new IrArrayLoad(R(_b), R(_i)))), Element(_a, R(_i))))), Is.EqualTo(2), "one of another array");
    Assert.That(Left(Word(Add(Or(Inside(_a, R(_i)), Float(R(_s))), Element(_a, R(_i))))), Is.EqualTo(2), "no element");
    Assert.That(Left(Word(Add(Element(_a, next), Or(Inside(_a, R(_i)), Float(new IrArrayLoad(R(_a), Bin(IrBinaryOp.Add, R(_i), I(1)))))))), Is.EqualTo(2), "the last one runs although the first is missing");
    Assert.That(Left(Word(Add(Or(Inside(_a, R(_i)), Float(new IrArrayLoad(R(_a), new IrIntrinsic(IrIntrinsicOp.Min, IrType.I32, [R(_i), I(1)])))), Element(_a, R(_i))))), Is.EqualTo(2), "one at another index");
  });

  /// <summary>An array in a field is read again behind its test, one behind a test of its own is not.</summary>
  [Test]
  public void AnArrayInAField_IsReadAgain() {
    var held = new IrField("K", _words, false);
    var type = new IrClassType("C");
    type.Define([held]);
    type.DefineMembers([new IrConstructor("C..ctor")], [], [], []);
    var self = L("self", IrType.Object(type));
    IrFieldLoad Field() => new(R(self), held);
    IrConditional From(IrExpr index) => Or(Bin(IrBinaryOp.Greater, Unsigned(new IrArrayLength(Field())), Unsigned(index)), Float(new IrArrayLoad(Field(), index)));
    int In(IrExpr value) => Missing(Legal(new("M", [Function("f", IrType.I32, [self, _i], new IrReturn(value)), Function("C..ctor", IrType.Void, [self])]) { Types = [type] }));
    Assert.That(In(Word(From(R(_i)))), Is.Zero);
    Assert.That(In(Word(Add(From(I(0)), From(R(_i))))), Is.Zero, "two of them");
  }

  /// <summary>A read of volatile memory happens or does not: the second element is read although the first is missing.</summary>
  [Test]
  public void AVolatileView_IsReadAsOftenAsBefore() {
    foreach (var isVolatile in new[] { false, true }) {
      var type = IrType.Span(IrType.U32);
      var view = L("p", isVolatile ? type.Volatile() : type);
      IrConditional From(IrExpr index) => Or(Bin(IrBinaryOp.Greater, Unsigned(new IrIntrinsic(IrIntrinsicOp.ViewLength, IrType.I32, [R(view)])), Unsigned(index)), Float(new IrArrayLoad(R(view), index)));
      int In(IrExpr value) => Missing(Legal(new("M", [Function("f", IrType.I32, [view, _i], new IrReturn(value))])));
      Assert.That(In(Word(From(R(_i)))), Is.Zero);
      Assert.That(In(Word(Add(From(I(0)), From(R(_i))))), Is.EqualTo(isVolatile ? 2 : 0));
    }
  }

  /// <summary>The index of a float, and the character of a string, the tests of which have two sides.</summary>
  [Test]
  public void AFloatIndexAndACharacter_AreFoundInside() => Assert.Multiple(() => {
    var number = Add(R(_x), Float(R(_i)));
    var index = new IrConvert(IrType.I32, number, IrConversion.Saturate);
    var exact = Or(And(Inside(_a, index), Bin(IrBinaryOp.Equal, Float(index), number)), Float(new IrArrayLoad(R(_a), index)));
    Assert.That(Left(Word(Add(exact, Element(_a, R(_i))))), Is.Zero, "a float");

    IrIntrinsic Length() => new(IrIntrinsicOp.StrLength, IrType.I32, [R(_text)]);
    IrExpr Unit(IrExpr at) => Float(new IrIntrinsic(IrIntrinsicOp.StrCodeUnitAt, IrType.U16, [R(_text), at]));
    IrConditional Character(IrExpr low) => Or(And(Bin(IrBinaryOp.GreaterOrEqual, R(_i), low), Bin(IrBinaryOp.Less, R(_i), Length())), Unit(R(_i)));
    Assert.That(Left(Word(Add(Character(I(0)), Character(I(0))))), Is.Zero, "a character");
    Assert.That(Left(Word(Add(Character(I(-5)), Character(I(0))))), Is.EqualTo(2), "one that may be in front of the first");
    Assert.That(Left(Word(Add(Or(Bin(IrBinaryOp.Less, R(_i), Length()), Unit(R(_i))), Character(I(0))))), Is.EqualTo(2), "one nothing keeps from being so");
  });

  [Test]
  public void AnIndexHeldInAVariable_IsWrittenOnce() => Assert.Multiple(() => {
    var held = Or(Inside(_a, new IrBind(_t, Add(R(_i), I(1)))), Float(new IrArrayLoad(R(_a), R(_t))));
    Assert.That(Left(Word(held)), Is.Zero);
    Assert.That(Left(Word(Add(held, Float(R(_t))))), Is.Zero, "read behind it");
    Assert.That(Left(Word(Add(Float(R(_s)), held))), Is.Zero, "another variable in front of it");
    Assert.That(Left(Word(Add(Float(R(_t)), held))), Is.EqualTo(1), "read in front of it");
    Assert.That(Left(Word(Add(held, Element(_a, R(_i))))), Is.Zero, "the first of two");
    Assert.That(Left(Word(Add(Element(_a, R(_i)), held))), Is.EqualTo(2), "the second of two may not be written");
  });

  [Test]
  public void AnOperandThatHasToRun_Runs() => Assert.Multiple(() => {
    Assert.That(Left(Word(Add(Element(_a, R(_i)), Float(new IrArrayLoad(R(_b), R(_i)))))), Is.EqualTo(1), "a load");
    Assert.That(Left(Word(Add(Float(Bin(IrBinaryOp.Divide, R(_s), R(_s))), Element(_a, R(_i))))), Is.EqualTo(1), "a division");
    var called = Function("g", IrType.F64, [_i], new IrReturn(Float(Bin(IrBinaryOp.Divide, I(6), R(_i)))));
    Assert.That(Left(Word(Add(new IrCall("g", IrType.F64, [R(_i)]), Element(_a, R(_i)))), called), Is.EqualTo(1), "a call");
    var asked = Function("g", IrType.Bool, [_i], new IrReturn(Bin(IrBinaryOp.Less, Bin(IrBinaryOp.Divide, I(6), R(_i)), I(2))));
    Assert.That(Left(Word(Or(new IrCall("g", IrType.Bool, [R(_i)]), R(_x))), asked), Is.EqualTo(1), "a call in the condition");
  });

  /// <summary>An operator written as a function does nothing beside its value: it may run in front of the test, or not at all.</summary>
  [Test]
  public void AFunctionThatOnlyComputes_IsAnOperator() => Assert.Multiple(() => {
    IrFunction Own(params IrStmt[] body) => Function("g", IrType.I32, [_i], body) with { IsPublic = false };
    int Beside(IrFunction function) => Left(Word(Add(Float(Call("g")), Element(_a, R(_i)))), function);
    static IrCall Call(string name) => new(name, IrType.I32, [R(_i)]);

    var masked = Own(new IrReturn(Bin(IrBinaryOp.And, R(_i), I(1))));
    Assert.That(Beside(masked), Is.Zero);
    Assert.That(Left(Word(Element(_a, Call("g"))), masked), Is.Zero, "in the condition");
    Assert.That(Left(Word(Add(Element(_a, Call("g")), Element(_a, Call("g")))), masked), Is.Zero, "in both");
    Assert.That(Beside(Own(new IrDeclare(_t, I(1)), new IrBlock([new IrIf(Bin(IrBinaryOp.Less, R(_i), I(1)), Block(new IrAssign(_t, I(2))), null)]), new IrReturn(R(_t)))), Is.Zero, "with a variable and a branch");
    Assert.That(Beside(Own(new IrReturn(Bin(IrBinaryOp.Divide, I(6), R(_i))))), Is.EqualTo(1), "one that traps");
    var place = L("place", IrType.I32) with { Mode = IrLocalMode.Ref };
    var through = Function("g", IrType.I32, [place], new IrReturn(I(1))) with { IsPublic = false };
    Assert.That(Left(Word(Add(Float(new IrCall("g", IrType.I32, [new IrRef(R(_t))])), Element(_a, R(_i)))), through), Is.EqualTo(1), "one that is handed a place");
    Assert.That(Beside(Own(new IrIf(Bin(IrBinaryOp.Less, R(_i), I(9)), Block(new IrReturn(Bin(IrBinaryOp.Divide, I(6), R(_i)))), null), new IrReturn(I(1)))), Is.EqualTo(1), "one that traps in a branch");
    Assert.That(Beside(Own(new IrIf(Bin(IrBinaryOp.Less, R(_i), I(9)), Block(new IrReturn(I(3))), null), new IrReturn(Call("g")))), Is.EqualTo(1), "one that calls itself");
    Assert.That(Beside(Own(new IrDeclare(_t, I(3)), new IrWhile(Bin(IrBinaryOp.Less, I(0), R(_t)), Block(new IrAssign(_t, Bin(IrBinaryOp.Subtract, R(_t), I(1))))), new IrReturn(R(_t)))), Is.EqualTo(1), "one with a loop");
  });

  [Test]
  public void ANaNThatIsNoWord_Stays() => Assert.Multiple(() => {
    Assert.That(Left(Element(_a, R(_i))), Is.EqualTo(1), "read as a float");
    Assert.That(Left(new IrConvert(IrType.I32, Element(_a, R(_i)), IrConversion.Trap)), Is.EqualTo(1), "a checked conversion");
    Assert.That(Left(Word(new IrConditional(Inside(_a, R(_i)), _nan, R(_x)))), Is.EqualTo(1), "a NaN in front");
    Assert.That(Left(Word(new IrIntrinsic(IrIntrinsicOp.Max, IrType.F64, [Element(_a, R(_i)), R(_x)]))), Is.EqualTo(1), "a maximum");
    Assert.That(Left(Word(Add(R(_x), F64(1)))), Is.Zero, "none at all");

    var other = Legal(Module(Word(Or(Inside(_a, R(_i)), Float(new IrArrayLoad(R(_a), R(_i))), 0.5))));
    Assert.That(IrTree.Nodes(other.Functions[0].Body).Any(node => node.Equals(F64(0.5))), Is.True, "another number");
  });

  /// <summary>Random trees of elements, tested or not, and of operands that trap, bind and compute.</summary>
  [Test]
  public void RandomTrees_DoWhatTheyDid() {
    var random = new Random(3579);
    var rewritten = 0;
    for (var round = 0; round < 40; ++round) {
      var module = Module(Word(Tree(3)));
      if (Missing(module) > Left(module))
        ++rewritten;
    }

    Assert.That(rewritten, Is.InRange(8, 38), "some are rewritten and some are not");

    IrExpr Tree(int depth) => (depth == 0 ? 0 : random.Next(8)) switch {
      0 or 1 => Leaf(),
      2 => new IrUnary(IrUnaryOp.Negate, Tree(depth - 1)),
      3 => new IrIntrinsic(IrIntrinsicOp.Floor, IrType.F64, [Tree(depth - 1)]),
      _ => Bin(_operators[random.Next(_operators.Length)], Tree(depth - 1), Tree(depth - 1))
    };

    IrExpr Leaf() => random.Next(12) switch {
      0 => R(_x),
      1 => Float(R(_s)),
      2 => F64(random.Next(-2, 3)),
      3 => Float(R(_t)),
      4 => Float(new IrArrayLoad(R(_a), Index())),
      5 => Or(Inside(_a, new IrBind(_t, Index())), Float(new IrArrayLoad(R(_a), R(_t)))),
      6 => Or(Inside(_a, Index()), Float(new IrArrayLoad(R(_a), Index()))),
      7 => Element(random.Next(2) == 0 ? _none : _b, Index()),
      _ => Element(_a, Index())
    };

    IrExpr Index() => random.Next(4) switch { 0 => I(random.Next(-1, 4)), 1 => Bin(IrBinaryOp.And, R(_i), I(1)), _ => R(_i) };
  }

  [Test]
  public void TheOptions_SwitchItOff() {
    var module = Module(Word(Element(_a, R(_i))));
    Assert.That(Missing(Legal(module, TargetPassOptions.Default)), Is.Zero);
    Assert.That(Missing(Legal(module, TargetPassOptions.None)), Is.EqualTo(1));
    Assert.That(Missing(Legal(module, new TargetPassOptions { Disabled = new HashSet<string> { "O0030" } })), Is.EqualTo(1));
  }

  [Test]
  public void TheCpp_AddsWords() {
    var text = CppEmitter.Emit(Legal(Module(Unsigned(Word(Add(Float(R(_s)), Element(_a, R(_i)))))))).Single(file => file.Path.EndsWith(".cpp", StringComparison.Ordinal)).Content;
    Assert.That(text, Does.Not.Contain("static_cast<double>").And.Not.Contain("quiet_NaN").And.Contain("(s + ply_at(a, i)) : 0u"));
  }

}
