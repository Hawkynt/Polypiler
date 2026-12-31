using System;
using System.Collections.Generic;
using System.Globalization;
using System.Linq;
using NUnit.Framework;
using Polypiler.Cli;
using Polypiler.Core.Backends.Jvm;
using Polypiler.Core.IR;
using Polypiler.Core.Optimize;
using static Polypiler.Tests.Backends.Jvm.JvmTestRunner;

namespace Polypiler.Tests.Backends.Jvm;

/// <summary>
/// Spans passed by reference on the JVM (#4476). The C# frontend refuses them so far, so each function is written as IR beside
/// the C# it stands for, whose value or exception is the expected one.
/// </summary>
[TestFixture]
public sealed class JvmSpanReferenceTests {

  private static readonly IrType _span = IrType.Span(IrType.I32);
  private static readonly IrType _readOnly = IrType.ReadOnlySpan(IrType.I32);
  private static readonly IrType _array = IrType.Array(IrType.I32);
  private static readonly IrLocal _i = L("i", IrType.I32);
  private static readonly IrLocal _n = L("n", IrType.I32);
  private static readonly IrLocal _sum = L("sum", IrType.I32);
  private static readonly IrLocal _a = L("a", _readOnly);
  private static readonly IrLocal _twin = L("a", _readOnly);
  private static readonly IrLocal _b = L("b", _readOnly);
  private static readonly IrLocal _t = L("t", _span);
  private static readonly IrLocal _u = L("u", _span);
  private static readonly IrLocal _refA = L("a", _readOnly) with { Mode = IrLocalMode.Ref };
  private static readonly IrLocal _refB = L("b", _readOnly) with { Mode = IrLocalMode.Ref };
  private static readonly IrLocal _inA = L("a", _readOnly) with { Mode = IrLocalMode.In };
  private static readonly IrLocal _out = L("o", _span) with { Mode = IrLocalMode.Out };
  private static readonly IrLocal _place = L("x", IrType.I32) with { Mode = IrLocalMode.Ref };
  private static readonly int[] _inputs = [int.MinValue, -1, 0, 1, 2, 3, 4, int.MaxValue];

  private static IrIntrinsic Do(IrIntrinsicOp op, IrType type, params IrExpr[] arguments) => new(op, type, arguments);

  private static IrIntrinsic Of(IrType type, params int[] values) => Do(IrIntrinsicOp.ViewOf, type, Do(IrIntrinsicOp.ArrayOf, _array, [.. values.Select(I)]));

  private static IrIntrinsic From(IrExpr view, IrExpr start) => Do(IrIntrinsicOp.Slice, view.Type, view, start);

  private static IrIntrinsic Length(IrExpr view) => Do(IrIntrinsicOp.ViewLength, IrType.I32, view);

  private static IrArrayLoad At(IrExpr view, IrExpr index) => new(view, index);

  private static IrBinary Add(IrExpr left, IrExpr right) => Bin(IrBinaryOp.Add, left, right);

  private static IrRef Ref(IrLocal local) => new(local.IsReference ? new IrRefLoad(local) : R(local));

  private static IrRefLoad Load(IrLocal reference) => new(reference);

  private static IrReturn Return(IrExpr? value = null) => new(value);

  private static IrCall Ask(string function, params IrExpr[] arguments) => new(function, IrType.I32, arguments);

  private static IrExprStmt Run(string function, params IrExpr[] arguments) => new(new IrCall(function, IrType.Void, arguments));

  private static IrFunction Private(string name, IrType result, IrLocal[] parameters, params IrStmt[] body) => Function(name, result, parameters, body) with { IsPublic = false };

  // The functions that take the references, as C# and as IR.
  private static int Next(ref ReadOnlySpan<int> a) {
    var n = a[0];
    a = a[1..];
    return n;
  }

  private static int Two(ref ReadOnlySpan<int> a) => Next(ref a) * 10 + Next(ref a);

  private static void Skip(ref ReadOnlySpan<int> a, int n) => a = a[n..];

  private static void Swap(ref ReadOnlySpan<int> a, ref ReadOnlySpan<int> b) {
    var t = a;
    a = b;
    b = t;
  }

  private static void Make(out Span<int> o, int n) => o = new int[n];

  private static int Peek(in ReadOnlySpan<int> a, int i) => a[i];

  private static int PeekTwice(in ReadOnlySpan<int> a, int i) => Peek(in a, i) + Peek(a, 0);

  private static int After(in ReadOnlySpan<int> a, ref ReadOnlySpan<int> b) {
    Skip(ref b, 1);
    return a[0];
  }

  private static int Second(in ReadOnlySpan<int> a, int n) => a[0] * 10 + n;

  private static ReadOnlySpan<int> Behind(ReadOnlySpan<int> a, int n) => n < 1 ? a : Behind(a[1..], n - 1);

  private static ReadOnlySpan<int> Rest(ReadOnlySpan<int> a, int n) => n > 2 ? a : a[n..];

  private static int Parse(ReadOnlySpan<int> a, int n) {
    Skip(ref a, n);
    return a[0] + a.Length;
  }

  private static void Raise(ref int x) => x += 5;

  private static readonly IrFunction[] _taking = [
    Private("Next", IrType.I32, [_refA], new IrDeclare(_n, At(Load(_refA), I(0))), new IrRefStore(_refA, From(Load(_refA), I(1))), Return(R(_n))),
    Private("Two", IrType.I32, [_refA], Return(Add(Bin(IrBinaryOp.Multiply, Ask("Next", Ref(_refA)), I(10)), Ask("Next", Ref(_refA))))),
    Private("Skip", IrType.Void, [_refA, _n], new IrRefStore(_refA, From(Load(_refA), R(_n))), Return()),
    Private("Swap", IrType.Void, [_refA, _refB], new IrDeclare(L("t", _readOnly), Load(_refA)), new IrRefStore(_refA, Load(_refB)), new IrRefStore(_refB, R(L("t", _readOnly))), Return()),
    Private("Make", IrType.Void, [_out, _n], new IrRefStore(_out, Do(IrIntrinsicOp.ViewOf, _span, new IrNewArray(_array, R(_n)))), Return()),
    Private("Peek", IrType.I32, [_inA, _i], Return(At(Load(_inA), R(_i)))),
    Private("PeekTwice", IrType.I32, [_inA, _i], Return(Add(Ask("Peek", Ref(_inA), R(_i)), Ask("Peek", Load(_inA), I(0))))),
    Private("After", IrType.I32, [_inA, _refB], Run("Skip", Ref(_refB), I(1)), Return(At(Load(_inA), I(0)))),
    Private("Second", IrType.I32, [_inA, _n], Return(Add(Bin(IrBinaryOp.Multiply, At(Load(_inA), I(0)), I(10)), R(_n)))),
    Private("Behind", _readOnly, [_a, _n], Return(new IrConditional(Bin(IrBinaryOp.Less, R(_n), I(1)), R(_a), new IrCall("Behind", _readOnly, [From(R(_a), I(1)), Bin(IrBinaryOp.Subtract, R(_n), I(1))])))),
    Private("Rest", _readOnly, [_a, _n], Return(new IrConditional(Bin(IrBinaryOp.Greater, R(_n), I(2)), R(_a), From(R(_a), R(_n))))),
    Private("Parse", IrType.I32, [_a, _n], Run("Skip", Ref(_a), R(_n)), Return(Add(At(R(_a), I(0)), Length(R(_a))))),
    Private("Raise", IrType.Void, [_place], new IrRefStore(_place, Add(Load(_place), I(5))), Return())
  ];

  /// <summary>The callers, each with the C# it stands for.</summary>
  private static readonly (string Name, IrStmt[] Body, Func<int, int> Expected)[] _callers = [
    ("Reads", [new IrDeclare(_a, Of(_readOnly, 3, 5, 8)), new IrDeclare(_sum, Ask("Next", Ref(_a))), Return(Add(R(_sum), At(R(_a), R(_i))))], i => {
      ReadOnlySpan<int> a = [3, 5, 8];
      var sum = Next(ref a);
      return sum + a[i];
    }),
    ("ReadsAll", [new IrDeclare(_a, From(Of(_readOnly, 1, 2, 3, 4), R(_i))), new IrDeclare(_sum, I(0)), new IrFor(Bin(IrBinaryOp.Less, I(0), Length(R(_a))), Block(new IrAssign(_sum, Add(Bin(IrBinaryOp.Multiply, R(_sum), I(10)), Ask("Next", Ref(_a))))), Block()), Return(R(_sum))], i => {
      var a = new ReadOnlySpan<int>([1, 2, 3, 4])[i..];
      var sum = 0;
      while (0 < a.Length)
        sum = sum * 10 + Next(ref a);
      return sum;
    }),
    ("PastTheEnd", [new IrDeclare(_a, Of(_readOnly, 7)), new IrDeclare(_sum, Ask("Next", Ref(_a))), Return(Add(R(_sum), Ask("Next", Ref(_a))))], _ => {
      ReadOnlySpan<int> a = [7];
      var sum = Next(ref a);
      return sum + Next(ref a);
    }),
    ("PassedOn", [new IrDeclare(_a, Of(_readOnly, 3, 5, 8)), Return(Add(Ask("Two", Ref(_a)), At(R(_a), R(_i))))], i => {
      ReadOnlySpan<int> a = [3, 5, 8];
      return Two(ref a) + a[i];
    }),
    ("Swapped", [new IrDeclare(_a, Of(_readOnly, 3, 5)), new IrDeclare(_b, Of(_readOnly, 8)), Run("Swap", Ref(_a), Ref(_b)), Return(Add(Bin(IrBinaryOp.Multiply, At(R(_a), I(0)), I(10)), At(R(_b), R(_i))))], i => {
      ReadOnlySpan<int> a = [3, 5], b = [8];
      Swap(ref a, ref b);
      return a[0] * 10 + b[i];
    }),
    ("SwappedWithItself", [new IrDeclare(_a, Of(_readOnly, 3, 5)), Run("Swap", Ref(_a), Ref(_a)), Return(At(R(_a), R(_i)))], i => {
      ReadOnlySpan<int> a = [3, 5];
      Swap(ref a, ref a);
      return a[i];
    }),
    ("Made", [new IrDeclare(_t, null), Run("Make", Ref(_t), I(3)), new IrStore(R(_t), R(_i), I(4)), Return(Add(At(R(_t), I(1)), Length(R(_t))))], i => {
      Make(out var t, 3);
      t[i] = 4;
      return t[1] + t.Length;
    }),
    ("SharedElements", [new IrDeclare(_t, Do(IrIntrinsicOp.StackAlloc, _span, I(3))), new IrDeclare(_a, Do(IrIntrinsicOp.ViewOf, _readOnly, R(_t))), Run("Skip", Ref(_a), I(1)), new IrStore(R(_t), I(1), I(9)), Return(At(R(_a), R(_i)))], i => {
      Span<int> t = stackalloc int[3];
      ReadOnlySpan<int> a = t;
      Skip(ref a, 1);
      t[1] = 9;
      return a[i];
    }),
    ("StackOfAnySize", [new IrDeclare(_t, Do(IrIntrinsicOp.StackAlloc, _span, Bin(IrBinaryOp.And, R(_i), I(unchecked((int)0x80000003))))), new IrDeclare(_a, Do(IrIntrinsicOp.ViewOf, _readOnly, R(_t))), Run("Skip", Ref(_a), I(1)), Return(Length(R(_a)))],
      i => (i & unchecked((int)0x80000003)) is var n && n < 0 ? throw new OverflowException() : new ReadOnlySpan<int>(new int[n])[1..].Length),
    ("ReadOnlyReference", [new IrDeclare(_a, Of(_readOnly, 3, 5, 8)), Return(Add(Ask("PeekTwice", Ref(_a), R(_i)), Ask("Peek", Of(_readOnly, 1, 2), I(1))))], i => {
      ReadOnlySpan<int> a = [3, 5, 8];
      return PeekTwice(in a, i) + Peek([1, 2], 1);
    }),
    ("ReadOnlyBesideWritten", [new IrDeclare(_a, Of(_readOnly, 3, 5)), Return(Add(Ask("After", Ref(_a), Ref(_a)), Ask("After", From(R(_a), I(0)), Ref(_a))))], _ => {
      ReadOnlySpan<int> a = [3, 5];
      return After(in a, ref a) + After(a[0..], ref a);
    }),
    ("FromAResult", [new IrDeclare(_a, new IrCall("Rest", _readOnly, [Of(_readOnly, 3, 5, 8, 9), R(_i)])), new IrDeclare(_sum, Ask("Next", Ref(_a))), new IrAssign(_a, new IrCall("Rest", _readOnly, [R(_a), I(1)])), Return(Add(R(_sum), Length(R(_a))))], i => {
      var a = Rest([3, 5, 8, 9], i);
      var sum = Next(ref a);
      a = Rest(a, 1);
      return sum + a.Length;
    }),
    ("OfAParameter", [new IrDeclare(_a, Of(_readOnly, 3, 5, 8)), new IrDeclare(_sum, Ask("Parse", R(_a), R(_i))), Return(Add(R(_sum), Length(R(_a))))], i => {
      ReadOnlySpan<int> a = [3, 5, 8];
      var sum = Parse(a, i);
      return sum + a.Length;
    }),
    ("AnElementOfIt", [new IrDeclare(_t, null), Run("Make", Ref(_t), I(3)), Run("Raise", new IrRef(At(R(_t), R(_i)))), Return(Add(At(R(_t), I(0)), At(R(_t), I(2))))], i => {
      Make(out var t, 3);
      Raise(ref t[i]);
      return t[0] + t[2];
    }),
    ("AssignedInAValue", [new IrDeclare(_a, Of(_readOnly, 3, 5)), new IrDeclare(_b, new IrBind(_a, From(new IrBind(_a, Of(_readOnly, 4, 6, 7)), I(1)))), Run("Skip", Ref(_a), I(1)), Return(Add(At(R(_a), I(0)), At(R(_b), R(_i))))], i => {
      ReadOnlySpan<int> a, b = a = (a = [4, 6, 7])[1..];
      Skip(ref a, 1);
      return a[0] + b[i];
    }),
    ("BoundInAValue", [new IrDeclare(_b, null), new IrDeclare(_a, new IrBlockValue(Block(new IrDeclare(_sum, I(1))), From(new IrBind(_b, Of(_readOnly, 3, 5, 8)), R(_sum)))), Run("Skip", Ref(_a), I(1)), Return(Add(At(R(_a), I(0)), At(R(_b), R(_i))))], i => {
      ReadOnlySpan<int> b = [3, 5, 8];
      var a = b[1..];
      Skip(ref a, 1);
      return a[0] + b[i];
    }),
    ("NewInEveryPass", [new IrDeclare(_sum, I(0)), new IrDeclare(_n, I(0)), new IrFor(Bin(IrBinaryOp.Less, R(_n), I(3)), Block(new IrDeclare(_a, Of(_readOnly, 1, 2)), Run("Skip", Ref(_a), I(1)), new IrAssign(_sum, Add(R(_sum), At(R(_a), I(0))))), Block(new IrAssign(_n, Add(R(_n), I(1))))), Return(Add(R(_sum), R(_i)))], i => unchecked(6 + i)),
    ("InAClosure", [Return(new IrInvoke(IrType.I32, new IrLambda(IrType.Function(IrType.I32), [_i], [], [_a], Block(new IrDeclare(_a, Of(_readOnly, 3, 5, 8)), Run("Skip", Ref(_a), I(1)), Return(At(R(_a), R(_i))))), []))], i => {
      int Closure() {
        ReadOnlySpan<int> a = [3, 5, 8];
        Skip(ref a, 1);
        return a[i];
      }

      return Closure();
    }),
    ("MovedByAnArgument", [new IrDeclare(_a, Of(_readOnly, 3, 5, 8)), Return(Add(Ask("Second", Ref(_a), Ask("Next", Ref(_a))), At(R(_a), R(_i))))], i => {
      ReadOnlySpan<int> a = [3, 5, 8];
      return Second(in a, Next(ref a)) + a[i];
    }),
    ("NotMovedByAnArgument", [new IrDeclare(_a, Of(_readOnly, 3, 5, 8)), Return(Ask("Second", Ref(_a), Ask("Peek", Ref(_a), R(_i))))], i => {
      ReadOnlySpan<int> a = [3, 5, 8];
      return Second(in a, Peek(in a, i));
    }),
    ("FromItsOwnResult", [new IrDeclare(_a, new IrCall("Behind", _readOnly, [Of(_readOnly, 3, 5, 8), R(_i)])), Return(Ask("Next", Ref(_a)))], i => {
      var a = Behind([3, 5, 8], i);
      return Next(ref a);
    }),
    ("ByAnotherVariable", [new IrDeclare(_b, Of(_readOnly, 1)), new IrAssign(_b, Of(_readOnly, 3, 5, 8)), new IrDeclare(_a, R(_b)), Run("Skip", Ref(_a), I(1)), Return(new IrBlockValue(Block(new IrDeclare(_sum, At(R(_a), I(0)))), Add(R(_sum), At(R(_b), R(_i)))))], i => {
      ReadOnlySpan<int> b = [1];
      b = [3, 5, 8];
      var a = b;
      Skip(ref a, 1);
      return a[0] + b[i];
    }),
    ("Captured", [new IrDeclare(_a, Of(_readOnly, 3, 5, 8)), Run("Skip", Ref(_a), I(1)), Return(new IrInvoke(IrType.I32, new IrLambda(IrType.Function(IrType.I32), [_a, _i], [], [], Block(Return(At(R(_a), R(_i))))), []))], i => new[] { 5, 8 }[i]),
    ("Namesakes", [Block(new IrDeclare(_a, Of(_readOnly, 3, 5)), new IrDeclare(_sum, Ask("Next", Ref(_a)))), Block(new IrDeclare(_twin, Of(_readOnly, 8, 9)), Run("Skip", Ref(_twin), I(1)), Return(At(R(_twin), R(_i))))], i => new[] { 9 }[i])
  ];

  private static IrFunction Caller((string Name, IrStmt[] Body, Func<int, int> Expected) caller) {
    var made = Function(caller.Name, IrType.I32, [_i], caller.Body);
    return caller.Name switch {
      "Namesakes" => made with { Locals = [_a, _twin, _sum] },
      "InAClosure" => made with { Locals = [] },
      "ByAnotherVariable" => made with { Locals = [_b, _a, _sum] },
      "BoundInAValue" => made with { Locals = [_b, _a, _sum] },
      _ => made
    };
  }

  private static IrModule Module() => new("Spans", [.. _callers.Select(Caller), .. _taking]);

  private static IrModule Legal(IrModule module, OptimizationLevel level = OptimizationLevel.Default)
    => JvmEmitter.Legalize(module, () => PrecomputedImplementations.Module, passes: new() { Level = level });

  /// <summary>Test design 1, 3 and 4: every caller with every input, with the passes and without them.</summary>
  [TestCase(OptimizationLevel.Default)]
  [TestCase(OptimizationLevel.None)]
  public void Java_GivesWhatDotNetGives(OptimizationLevel level) {
    var module = Module();
    Assert.That(IrVerifier.Verify(module), Is.Empty);
    var legal = Legal(module, level);
    Assert.That(IrVerifier.Verify(legal), Is.Empty);
    var output = RunHarness(JvmEmitter.Emit(legal, null, new() { PackageFormat = JvmPackageFormat.Class }), $$"""
      import java.lang.reflect.*;
      public class Harness {
        public static void main(String[] args) throws Exception {
          for (String name : "{{string.Join(' ', _callers.Select(caller => caller.Name))}}".split(" "))
            for (int i : new int[] { {{string.Join(", ", _inputs)}} }) {
              String result;
              try {
                result = String.valueOf(Spans.class.getMethod(name, int.class).invoke(null, i));
              } catch (InvocationTargetException e) {
                Throwable cause = e.getCause();
                result = cause instanceof IndexOutOfBoundsException ? "index" : cause instanceof IllegalArgumentException ? "range" : cause instanceof ArithmeticException ? "overflow" : cause.toString();
              }
              System.out.println(name + " " + i + " " + result);
            }
        }
      }
      """);
    Assert.That(output.Split('\n'), Is.EqualTo(_callers.SelectMany(caller => _inputs.Select(i => $"{caller.Name} {i.ToString(CultureInfo.InvariantCulture)} {Outcome(caller.Expected, i)}"))));
  }

  private static string Outcome(Func<int, int> function, int i) {
    try {
      return function(i).ToString(CultureInfo.InvariantCulture);
    } catch (IndexOutOfRangeException) {
      return "index";
    } catch (ArgumentOutOfRangeException) {
      return "range";
    } catch (OverflowException) {
      return "overflow";
    }
  }

  private static string Signature(IrModule module, string function)
    => string.Join(", ", module.Functions.Single(candidate => candidate.Name == function).Parameters.Select(parameter => $"{parameter.Type} {parameter.Name}"));

  /// <summary>Test design 1 and 2: an object for a reference, the span itself for one that is only read, no closure but those of the source and no reference.</summary>
  [Test]
  public void AReference_IsAnObjectThatHoldsTheSpan() {
    // Without the reference to an element of a span, which is the accessor box.
    var spans = Module();
    var module = JvmReferences.Lower(spans with { Functions = [.. spans.Functions.Where(function => function.Name is not "AnElementOfIt" and not "Raise")] });
    Assert.That(IrVerifier.Verify(module), Is.Empty);
    Assert.That(module.Functions.SelectMany(function => IrTree.Nodes(function.Body)).OfType<IrLambda>().Count(), Is.EqualTo(2));
    Assert.That(IrReferences.Of(module), Is.EqualTo(Array.Empty<string>()));
    Assert.That(module.Types.Select(type => type.Name), Is.EquivalentTo(new[] { "Spans$SpanReference", "Spans$SpanReference1" }));
    Assert.That(module.Types.SelectMany(type => ((IrClassType)type).Fields).Select(field => field.Type), Is.EquivalentTo(new[] { IrType.Memory(IrType.I32), IrType.ReadOnlyMemory(IrType.I32) }));
    Assert.That(new[] { "Next", "Make", "Peek", "PeekTwice", "Rest", "Parse" }.Select(name => Signature(module, name)), Is.EqualTo(new[] {
      "Spans$SpanReference a", "Spans$SpanReference1 o, i32 n", "readonly span<i32> a, i32 i", "readonly span<i32> a, i32 i", "readonly memory<i32> a, i32 n", "readonly memory<i32> aValue, i32 n"
    }));
    Assert.That(Signature(module, "After"), Is.EqualTo("Spans$SpanReference a, Spans$SpanReference b"));
    Assert.That(Signature(module, "Second"), Is.EqualTo("Spans$SpanReference a, i32 n"));
  }

  [Test]
  public void ANameTaken_IsNotUsedAgain() {
    var value = L("aValue", IrType.I32);
    var taken = new IrClassType("Spans$SpanReference");
    taken.Define([]);
    taken.DefineMembers([], [new("Spare", "Spare", true)], [], []);
    var module = new IrModule("Spans", [Private("Parse", IrType.I32, [_a, value], Run("Skip", Ref(_a), R(value)), Return(Length(R(_a)))), Private("Spans$SpanReference1.ctor", IrType.Void, [], Return()), Private("Spare", IrType.Void, [], Return()), _taking[2]]) { Types = [taken] };
    var lowered = JvmReferences.Lower(module);
    Assert.That(IrVerifier.Verify(lowered), Is.Empty);
    Assert.That(Signature(lowered, "Parse"), Is.EqualTo("readonly memory<i32> aValue_, i32 aValue"));
    Assert.That(lowered.Types.Select(type => type.Name), Is.EqualTo(new[] { "Spans$SpanReference", "Spans$SpanReference2" }));
  }

  /// <summary>A module without a reference to a span is not touched.</summary>
  [Test]
  public void OtherReferences_AreLeft() {
    var module = new IrModule("Spans", [_taking[^1]]);
    Assert.That(JvmSpanReferences.Lower(module), Is.SameAs(module));
  }

  /// <summary>A class with a method that takes a span and moves it on by reference, and a caller of it.</summary>
  private static IrModule Method(bool isStatic, Func<IrMethod, IrMethod> with) {
    var type = new IrClassType("Reader");
    var self = L("this", IrType.Object(type));
    var method = with(new("Read", "Reader.Read", isStatic));
    var constructor = new IrConstructor("Reader.ctor");
    type.Define([]);
    type.DefineMembers([constructor], [method], [], []);
    IrLocal[] receiver = isStatic ? [] : [self];
    var made = isStatic ? null : new IrNew(IrType.Object(type), constructor, [Of(_readOnly, 1, 2)]);
    var call = new IrMethodCall(IrType.I32, method, made, [Of(_readOnly, 3, 5, 8)]) { Kind = method.IsVirtual ? IrMethodCallKind.Virtual : IrMethodCallKind.Direct };
    return new("Spans", [
      Function("F", IrType.I32, [], Return(call)),
      Private("Reader.ctor", IrType.Void, [self, _a], Run("Skip", Ref(_a), I(1)), Return()),
      Private("Reader.Read", IrType.I32, [.. receiver, _a], Run("Skip", Ref(_a), I(1)), Return(At(R(_a), I(0)))),
      _taking[2]
    ]) { Types = [type] };
  }

  /// <summary>The span parameter of a method or a constructor only its own class declares is moved on as well.</summary>
  [TestCase(true)]
  [TestCase(false)]
  public void AParameterOfAMethod_IsPassedOn(bool isStatic) {
    var module = Method(isStatic, method => method);
    Assert.That(IrVerifier.Verify(module), Is.Empty);
    var output = RunHarness(JvmEmitter.Emit(Legal(module), null, new() { PackageFormat = JvmPackageFormat.Class }), "public class Harness { public static void main(String[] args) { System.out.println(Spans.F()); } }");
    Assert.That(output, Is.EqualTo("5"));
  }

  /// <summary>A class whose method gives the rest of a span, which its caller moves on.</summary>
  private static IrModule Giving(IrDispatch dispatch) {
    var type = new IrClassType("Reader");
    var self = L("this", IrType.Object(type));
    var (constructor, method) = (new IrConstructor("Reader.ctor"), new IrMethod("Rest", "Reader.Rest", false) { Dispatch = dispatch });
    type.Define([]);
    type.DefineMembers([constructor], [method], [], []);
    var call = new IrMethodCall(_readOnly, method, new IrNew(IrType.Object(type), constructor, []), [Of(_readOnly, 3, 5, 8)]) { Kind = method.IsVirtual ? IrMethodCallKind.Virtual : IrMethodCallKind.Direct };
    return new("Spans", [
      Function("F", IrType.I32, [], new IrDeclare(_a, call), Run("Skip", Ref(_a), I(1)), Return(At(R(_a), I(0)))),
      Private("Reader.ctor", IrType.Void, [self], Return()),
      Private("Reader.Rest", _readOnly, [self, _a], Return(From(R(_a), I(1)))),
      _taking[2]
    ]) { Types = [type] };
  }

  [Test]
  public void AResultOfAMethod_IsPassedOn() {
    var output = RunHarness(JvmEmitter.Emit(Legal(Giving(IrDispatch.Instance)), null, new() { PackageFormat = JvmPackageFormat.Class }), "public class Harness { public static void main(String[] args) { System.out.println(Spans.F()); } }");
    Assert.That(output, Is.EqualTo("8"));
  }

  private static IEnumerable<TestCaseData> Refused() {
    static TestCaseData Case(string name, IrModule module) => new TestCaseData(module).SetArgDisplayNames(name);
    static IrModule One(params IrStmt[] body) => new("Spans", [Function("F", IrType.I32, [_i], body), _taking[2]]);
    var words = IrType.ReadOnlySpan(IrType.U32);
    var bytes = Do(IrIntrinsicOp.Reinterpret, _readOnly, Do(IrIntrinsicOp.ViewOf, words, new IrNewArray(IrType.Array(IrType.U32), I(2))));
    var shaky = L("v", _readOnly.Volatile()) with { Mode = IrLocalMode.Ref };
    yield return Case("a reinterpretation", One(new IrDeclare(_a, bytes), Run("Skip", Ref(_a), I(1)), Return(Length(R(_a)))));
    yield return Case("a reinterpretation on one side", One(new IrDeclare(_a, new IrConditional(Bin(IrBinaryOp.Less, R(_i), I(0)), bytes, Of(_readOnly, 1))), Run("Skip", Ref(_a), I(1)), Return(Length(R(_a)))));
    yield return Case("a reinterpretation through a variable", One(new IrDeclare(_b, bytes), new IrDeclare(_a, From(R(_b), I(1))), Run("Skip", Ref(_a), I(1)), Return(Length(R(_a)))));
    yield return Case("a reinterpretation passed on by value", new("Spans", [Function("F", IrType.I32, [], Return(Ask("Parse", bytes, I(1)))), _taking[2], _taking.Single(function => function.Name == "Parse")]));
    yield return Case("a volatile span", new("Spans", [Private("F", IrType.I32, [shaky], Return(Length(Load(shaky))))]));
    yield return Case("a variable of its own in every pass", One(new IrDeclare(_a, Of(_readOnly, 1, 2)), new IrFor(Bin(IrBinaryOp.Less, I(0), Length(R(_a))), Block(Run("Skip", Ref(_a), I(1))), Block()) { PerIteration = [_a] }, Return(I(0))));
    yield return Case("a function that is a value", new("Spans", [Function("F", IrType.I32, [], new IrExprStmt(new IrFunctionRef(IrType.Function(IrType.I32, _readOnly, IrType.I32), "Parse")), Return(I(0))), _taking[2], _taking.Single(function => function.Name == "Parse")]));
    yield return Case("a result of a method others override", Giving(IrDispatch.Virtual));
    yield return Case("a method others override", Method(false, method => method with { Dispatch = IrDispatch.Virtual }));
  }

  /// <summary>Test design 4: refused by the name of the function, and never as ill-typed IR.</summary>
  [TestCaseSource(nameof(Refused))]
  public void ASpanNoMemoryCanHold_IsRefusedByName(IrModule module) {
    Assert.That(IrVerifier.Verify(module), Is.Empty);
    var problems = JvmEmitter.Check(Legal(module));
    Assert.That(problems.Select(problem => problem.Code).Distinct(), Is.EqualTo(new[] { JvmEmitter.UnsupportedConstructCode }));
    Assert.That(problems.Select(problem => problem.Message), Has.All.Contains("a reference to storage in function '"));
  }

}
