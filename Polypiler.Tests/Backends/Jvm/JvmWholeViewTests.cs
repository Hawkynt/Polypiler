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

/// <summary>Spans over new memory (#3736), handed on as a whole too (#4282): each is a Java array, and gives what .NET's <see cref="Span{T}"/> gives.</summary>
[TestFixture]
public sealed class JvmWholeViewTests {

  private static readonly IrType _span = IrType.Span(IrType.I32);
  private static readonly IrType _readOnly = IrType.ReadOnlySpan(IrType.I32);
  private static readonly IrType _array = IrType.Array(IrType.I32);
  private static readonly IrLocal _i = L("i", IrType.I32);
  private static readonly IrLocal _k = L("k", IrType.I32);
  private static readonly IrLocal _sum = L("sum", IrType.I32);
  private static readonly IrLocal _t = L("t", _span);
  private static readonly IrLocal _s = L("s", _span);
  private static readonly IrLocal _p = L("p", _span);
  private static readonly IrLocal _r = L("r", _readOnly);
  private static readonly IrLocal _twin = L("t", _span);
  private static readonly int[] _inputs = [int.MinValue, -1, 0, 1, 2, 3, 4, 5, int.MaxValue];

  private static IrIntrinsic Do(IrIntrinsicOp op, IrType type, params IrExpr[] arguments) => new(op, type, arguments);

  private static IrIntrinsic Stack(IrExpr length) => Do(IrIntrinsicOp.StackAlloc, _span, length);

  private static IrIntrinsic Of(params int[] values) => Do(IrIntrinsicOp.ArrayOf, _array, [.. values.Select(I)]);

  private static IrIntrinsic View(IrExpr array, IrType? type = null) => Do(IrIntrinsicOp.ViewOf, type ?? _span, array);

  private static IrIntrinsic Length(IrExpr view) => Do(IrIntrinsicOp.ViewLength, IrType.I32, view);

  private static IrArrayLoad At(IrLocal view, IrExpr index) => new(R(view), index);

  private static IrDeclare New(IrLocal view, int length = 4) => new(view, Stack(I(length)));

  private static IrStore Put(IrLocal view, IrExpr index, IrExpr value) => new(R(view), index, value);

  private static IrExpr Add(IrExpr left, IrExpr right) => Bin(IrBinaryOp.Add, left, right);

  private static IrExpr Less(IrExpr left, IrExpr right) => Bin(IrBinaryOp.Less, left, right);

  private static IrReturn Return(IrExpr value) => new(value);

  /// <summary><c>for (k = 0; k &lt; end; ++k) body</c>.</summary>
  private static IrStmt[] Loop(IrExpr end, params IrStmt[] body)
    => [new IrDeclare(_k, I(0)), new IrFor(Less(R(_k), end), Block(body), Block(new IrAssign(_k, Add(R(_k), I(1)))))];

  /// <summary>Functions whose spans are arrays, each with the C# it stands for.</summary>
  private static readonly (string Name, IrStmt[] Body, Func<int, int> Expected)[] _arrays = [
    ("Read", [New(_t), Put(_t, I(2), I(7)), Return(At(_t, R(_i)))], i => {
      Span<int> t = stackalloc int[4];
      t[2] = 7;
      return t[i];
    }),
    ("Write", [New(_t), Put(_t, R(_i), I(7)), Return(Add(At(_t, I(0)), At(_t, I(3))))], i => {
      Span<int> t = stackalloc int[4];
      t[i] = 7;
      return t[0] + t[3];
    }),
    ("Step", [New(_t), new IrExprStmt(new IrStep(At(_t, R(_i)), true, true, false)), Return(Add(new IrStep(At(_t, R(_i)), true, true, false), At(_t, I(1))))], i => {
      Span<int> t = stackalloc int[4];
      t[i]++;
      return t[i]++ + t[1];
    }),
    ("Size", [new IrDeclare(_t, Stack(R(_i))), Return(Length(R(_t)))], i => i > 5 ? -2 : new Span<int>(new int[i]).Length),
    ("Fill", [New(_t), new IrExprStmt(Do(IrIntrinsicOp.ViewFill, IrType.Void, R(_t), R(_i))), Return(Add(At(_t, I(0)), At(_t, I(3))))], i => unchecked(i + i)),
    ("From", [New(_t), Put(_t, I(3), I(7)), new IrDeclare(_s, Do(IrIntrinsicOp.Slice, _span, R(_t), R(_i))), Return(Add(Length(R(_s)), At(_s, I(0))))], i => {
      Span<int> t = stackalloc int[4];
      t[3] = 7;
      var s = t[i..];
      return s.Length + s[0];
    }),
    ("Part", [New(_t), new IrDeclare(_s, Do(IrIntrinsicOp.Slice, _span, R(_t), I(2), R(_i))), new IrExprStmt(Do(IrIntrinsicOp.ViewFill, IrType.Void, R(_s), I(5))), Return(Add(At(_t, I(1)), At(_t, I(3))))], i => {
      Span<int> t = stackalloc int[4];
      t.Slice(2, i).Fill(5);
      return t[1] + t[3];
    }),
    ("Literal", [new IrDeclare(_r, View(Of(3, 5, 8), _readOnly)), Return(At(_r, R(_i)))], i => new ReadOnlySpan<int>([3, 5, 8])[i]),
    ("Created", [new IrDeclare(_t, View(new IrNewArray(_array, I(3)))), Put(_t, R(_i), I(1)), Return(At(_t, I(2)))], i => {
      var t = new Span<int>(new int[3]);
      t[i] = 1;
      return t[2];
    }),
    ("Choice", [new IrDeclare(_t, new IrConditional(Less(R(_i), I(3)), Stack(I(2)), View(Of(4, 5, 6, 7)))), Return(Add(Length(R(_t)), At(_t, R(_i))))], i => {
      var t = i < 3 ? new Span<int>(new int[2]) : new Span<int>([4, 5, 6, 7]);
      return t.Length + t[i];
    }),
    ("Again", [New(_t), Put(_t, I(0), I(9)), new IrAssign(_t, View(Of(1, 2))), Return(At(_t, R(_i)))], i => new Span<int>([1, 2])[i]),
    ("Fresh", [new IrDeclare(_sum, I(0)), .. Loop(I(3), New(_t), Put(_t, I(1), Add(At(_t, I(1)), R(_i))), new IrAssign(_sum, Add(R(_sum), At(_t, I(1))))), Return(R(_sum))], i => unchecked(i + i + i)),
    ("Twice", [new IrDeclare(_sum, I(0)), Block(New(_t), Put(_t, I(0), I(1)), new IrAssign(_sum, At(_t, I(0)))), Block(New(_t, 2), new IrAssign(_sum, Add(R(_sum), At(_t, R(_i))))),
      Return(R(_sum))], i => 1 + new Span<int>(new int[2])[i]),
    ("Namesakes", [Block(New(_t), Put(_t, I(0), I(1))), Block(New(_twin, 2), Put(_twin, I(0), I(4)), Return(Add(Length(R(_twin)), At(_twin, R(_i)))))], i => 2 + new Span<int>([4, 0])[i]),
    ("BesideAClosure", [New(_t), Put(_t, I(1), I(6)), Return(Add(At(_t, R(_i)), new IrInvoke(IrType.I32, new IrLambda(IrType.Function(IrType.I32), [], [], [], Block(Return(I(2)))), [])))], i => {
      Span<int> t = stackalloc int[4];
      t[1] = 6;
      return t[i] + 2;
    }),
    ("InAValue", [New(_t), Return(new IrBlockValue(Block(Put(_t, I(1), I(6))), At(_t, R(_i))))], i => {
      Span<int> t = stackalloc int[4];
      t[1] = 6;
      return t[i];
    })
  ];

  private static readonly IrLocal _bytes = L("b", IrType.Span(IrType.U8));

  /// <summary><c>static int Raise(Span&lt;int&gt; p) { p[0] += 1; return p.Length; }</c>.</summary>
  private static readonly IrFunction _raise = Function("Raise", IrType.I32, [_p], Put(_p, I(0), Add(At(_p, I(0)), I(1))), Return(Length(R(_p)))) with { IsPublic = false };

  private static IrExprStmt Copy(IrExpr from, IrExpr to) => new(Do(IrIntrinsicOp.ViewCopy, IrType.Void, from, to));

  /// <summary>Functions that ask for a span as a whole and for its elements (#4282), each with the C# it stands for.</summary>
  private static readonly (string Name, IrStmt[] Body, Func<int, int> Expected)[] _handed = [
    ("Passed", [New(_t), Put(_t, I(0), R(_i)), new IrDeclare(_sum, new IrCall("Raise", IrType.I32, [R(_t)])), Return(Add(R(_sum), At(_t, I(0))))], i => unchecked(4 + i + 1)),
    ("Behind", [New(_t), new IrExprStmt(new IrCall("Raise", IrType.I32, [R(_t)])), Return(At(_t, R(_i)))], i => {
      Span<int> t = stackalloc int[4];
      t[0] = 1;
      return t[i];
    }),
    ("CopiedBetween", [New(_t), New(_s), Put(_t, I(1), I(7)), Copy(R(_t), R(_s)), Put(_t, I(1), I(8)), Return(At(_s, R(_i)))], i => {
      Span<int> t = stackalloc int[4], s = stackalloc int[4];
      t[1] = 7;
      t.CopyTo(s);
      return s[i];
    }),
    ("CopiedShorter", [New(_t), New(_s, 2), Put(_t, I(1), I(7)), Copy(R(_t), R(_s)), Return(At(_s, R(_i)))], _ => throw new ArgumentException("the copy")),
    ("CopiedToArray", [New(_t), Put(_t, I(1), I(7)), Return(new IrArrayLoad(Do(IrIntrinsicOp.ViewToArray, _array, R(_t)), R(_i)))], i => {
      Span<int> t = stackalloc int[4];
      t[1] = 7;
      return t.ToArray()[i];
    }),
    ("OtherName", [New(_t), new IrDeclare(_p, R(_t)), Put(_p, I(1), I(7)), Return(At(_t, R(_i)))], i => {
      Span<int> t = stackalloc int[4];
      var p = t;
      p[1] = 7;
      return t[i];
    }),
    ("PassedAgain", [New(_t), new IrExprStmt(new IrCall("Raise", IrType.I32, [R(_t)])), new IrAssign(_t, View(Of(5, 6))), new IrDeclare(_sum, new IrCall("Raise", IrType.I32, [R(_t)])), Return(Add(R(_sum), At(_t, R(_i))))], i => 2 + new Span<int>([6, 6])[i]),
    ("PassedInALoop", [new IrDeclare(_sum, I(0)), .. Loop(I(3), New(_t), Put(_t, I(0), R(_k)), new IrExprStmt(new IrCall("Raise", IrType.I32, [R(_t)])), new IrAssign(_sum, Add(R(_sum), At(_t, R(_i))))), Return(R(_sum))], i => {
      Span<int> sums = [6, 0, 0, 0];
      return sums[i];
    }),
    ("ReadOnly", [New(_t), Put(_t, I(1), I(7)), new IrDeclare(_r, View(R(_t), _readOnly)), Return(At(_r, R(_i)))], i => {
      Span<int> t = stackalloc int[4];
      t[1] = 7;
      ReadOnlySpan<int> r = t;
      return r[i];
    }),
    ("Word", [new IrDeclare(_bytes, Do(IrIntrinsicOp.StackAlloc, _bytes.Type, I(5))), new IrStore(R(_bytes), I(1), new IrConst(IrType.U8, 2)),
      Return(new IrConvert(IrType.I32, Do(IrIntrinsicOp.LoadLittle, IrType.U32, R(_bytes), R(_i)), IrConversion.Wrap))], i => BitConverter.ToInt32(new byte[] { 0, 2, 0, 0, 0 }.AsSpan(i..(i + 4))))
  ];

  private static IrFunction Whole((string Name, IrStmt[] Body, Func<int, int> Expected) function) {
    var made = Function(function.Name, IrType.I32, [_i], function.Body);
    return function.Name == "Namesakes" ? made with { Locals = [_t, _twin] } : made;
  }

  private static IEnumerable<TestCaseData> Handed() => _handed.Select(function => new TestCaseData(Whole(function)).SetArgDisplayNames(function.Name));

  /// <summary>#4282, test design 1: the elements are those of an array, and the local is the view made beside each array.</summary>
  [TestCaseSource(nameof(Handed))]
  public void ASpanHandedOn_IsAnArray(IrFunction function) {
    var module = JvmWholeViews.Run(new("Whole", [function, _raise]));
    Assert.That(IrVerifier.Verify(module), Is.Empty);
    IrLocal[] made = [_t, _s, _bytes];
    var nodes = IrTree.Nodes(module.Functions[0].Body).ToList();
    Assert.That(nodes.OfType<IrArrayLoad>().Where(load => load.Array is IrLocalRef { Local: var local } && made.Contains(local, ReferenceEqualityComparer.Instance)), Is.Empty);
    Assert.That(nodes.OfType<IrIntrinsic>().Count(node => node is { Op: IrIntrinsicOp.ViewOf, Arguments: [IrLocalRef { Type.IsArray: true }] }), Is.EqualTo(function.Name is "PassedAgain" or "CopiedBetween" or "CopiedShorter" ? 2 : 1));
    Assert.That(module.Functions[1], Is.SameAs(_raise));
  }

  /// <summary>#4282, test design 2: however often it is asked for as a whole, one view is made; without an access the span stays as it is.</summary>
  [TestCase(1, 0, 0)]
  [TestCase(1, 1, 1)]
  [TestCase(1, 4, 1)]
  public void ASpanWithAnAccess_HasOneViewAtMost(int accesses, int uses, int views) {
    var body = Enumerable.Repeat<IrStmt>(Put(_t, I(0), I(1)), accesses).Concat(Enumerable.Repeat<IrStmt>(new IrExprStmt(new IrCall("Raise", IrType.I32, [R(_t)])), uses));
    var module = JvmWholeViews.Run(new("Whole", [Function("F", IrType.I32, [_i], [New(_t), .. body, Return(I(0))]), _raise]));
    Assert.That(IrVerifier.Verify(module), Is.Empty);
    Assert.That(module.Functions[0].Locals.Count(local => local.Type.IsArray), Is.EqualTo(1));
    Assert.That(IrTree.Nodes(module.Functions[0].Body).OfType<IrIntrinsic>().Count(node => node.Op == IrIntrinsicOp.ViewOf), Is.EqualTo(views));
  }

  private static IEnumerable<TestCaseData> Arrays() => _arrays.Select(function => new TestCaseData(Whole(function)).SetArgDisplayNames(function.Name));

  private static IrModule Legal(IrModule module, OptimizationLevel level)
    => JvmEmitter.Legalize(module, () => PrecomputedImplementations.Module, passes: new() { Level = level });

  [TestCaseSource(nameof(Arrays))]
  public void ASpanOverNewMemory_IsAnArray(IrFunction function) {
    var module = JvmWholeViews.Run(new("Whole", [function]));
    Assert.That(IrVerifier.Verify(module), Is.Empty);
    Assert.That(module.Functions[0].Locals.Where(local => local.Type.IsView && local != _s), Is.Empty);
    Assert.That(IrTree.Nodes(module.Functions[0].Body).Count(node => node.Type.IsView && node is IrIntrinsic), Is.EqualTo(module.Functions[0].Locals.Contains(_s) ? 1 : 0));
  }

  /// <summary>With the pass and without it, so that the views give the same.</summary>
  [TestCase(OptimizationLevel.Default)]
  [TestCase(OptimizationLevel.None)]
  public void Java_GivesWhatDotNetGives(OptimizationLevel level) {
    (string Name, IrStmt[] Body, Func<int, int> Expected)[] all = [.. _arrays, .. _handed];
    var module = Legal(new("Whole", [.. all.Select(Whole), _raise]), level);
    var output = RunHarness(JvmEmitter.Emit(module, null, new() { PackageFormat = JvmPackageFormat.Class }), $$"""
      import java.lang.reflect.*;
      public class Harness {
        public static void main(String[] args) throws Exception {
          for (String name : "{{string.Join(' ', all.Select(function => function.Name))}}".split(" "))
            for (int i : new int[] { {{string.Join(", ", _inputs)}} }) {
              String result;
              try {
                // An array of the largest length needs more memory than there is.
                result = name.equals("Size") && i > 5 ? "-2" : String.valueOf(Whole.class.getMethod(name, int.class).invoke(null, i));
              } catch (InvocationTargetException e) {
                Throwable cause = e.getCause();
                result = cause instanceof IndexOutOfBoundsException ? "index" : cause instanceof IllegalArgumentException ? "argument" : cause instanceof ArithmeticException ? "overflow" : cause.toString();
              }
              System.out.println(name + " " + i + " " + result);
            }
        }
      }
      """);
    Assert.That(output.Split('\n'), Is.EqualTo(all.SelectMany(function => _inputs.Select(i => $"{function.Name} {i.ToString(CultureInfo.InvariantCulture)} {Outcome(function.Expected, i)}"))));
  }

  private static string Outcome(Func<int, int> function, int i) {
    try {
      return function(i).ToString(CultureInfo.InvariantCulture);
    } catch (Exception e) when (e is IndexOutOfRangeException or ArgumentOutOfRangeException { ParamName: "start" or "startIndex" }) {
      return "index";
    } catch (ArgumentException) {
      return "argument";
    } catch (OverflowException) {
      return "overflow";
    }
  }

  private static readonly IrType[] _elements = [IrType.I8, IrType.U8, IrType.I16, IrType.U16, IrType.I32, IrType.U32, IrType.I64, IrType.U64, IrType.F32, IrType.F64];

  /// <summary>A value of every element type goes in and comes out, beside a zero; a fill reaches the last element.</summary>
  [Test]
  public void EveryElementType_KeepsItsValues() {
    var functions = _elements.Select(type => {
      var value = L("v", type);
      var view = L("t", IrType.Span(type));
      return Function("Of" + type.Kind, type, [value, _i], new IrDeclare(view, Do(IrIntrinsicOp.StackAlloc, view.Type, I(3))), Put(view, I(1), R(value)),
        new IrIf(Less(R(_i), I(0)), Block(new IrExprStmt(Do(IrIntrinsicOp.ViewFill, IrType.Void, R(view), R(value))), Return(At(view, I(2)))), null), Return(At(view, R(_i))));
    });
    var module = JvmWholeViews.Run(new("Whole", [.. functions]));
    Assert.That(module.Functions.SelectMany(function => function.Locals).Where(local => local.Type.IsView), Is.Empty);
    var output = RunHarness(JvmEmitter.Emit(module, null, new() { PackageFormat = JvmPackageFormat.Class }), """
      public class Harness {
        public static void main(String[] args) {
          for (int i = -1; i < 2; i++)
            System.out.println(Whole.OfI8((byte) -128, i) + " " + (Whole.OfU8((byte) 255, i) & 255) + " " + Whole.OfI16((short) -32768, i) + " " + (Whole.OfU16((char) 65535, i) & 65535)
              + " " + Whole.OfI32(-7, i) + " " + Integer.toUnsignedString(Whole.OfU32(-1, i)) + " " + Whole.OfI64(-5000000000L, i) + " " + Long.toUnsignedString(Whole.OfU64(-1L, i))
              + " " + Whole.OfF32(1.5f, i) + " " + Whole.OfF64(-2.25, i));
        }
      }
      """);
    const string values = "-128 255 -32768 65535 -7 4294967295 -5000000000 18446744073709551615 1.5 -2.25";
    Assert.That(output.Split('\n'), Is.EqualTo(new[] { values, "0 0 0 0 0 0 0 0 0.0 0.0", values }));
  }

  /// <summary>Functions with a use that needs the view, or a value that is no new array.</summary>
  private static IEnumerable<TestCaseData> Views() {
    static TestCaseData Case(string name, params IrStmt[] body) => new TestCaseData(Function("F", IrType.I32, [_i, _p], body)).SetArgDisplayNames(name);
    var bytes = L("b", IrType.Span(IrType.U8));
    var twin = L("a", _array);
    var action = IrType.Function(IrType.I32);
    yield return Case("argument", New(_t), Return(new IrCall("G", IrType.I32, [R(_t)])));
    yield return Case("copied from", New(_t), new IrExprStmt(Do(IrIntrinsicOp.ViewCopy, IrType.Void, R(_t), R(_p))), Return(I(0)));
    yield return Case("copied into", New(_t), new IrExprStmt(Do(IrIntrinsicOp.ViewCopy, IrType.Void, R(_p), R(_t))), Return(I(0)));
    yield return Case("copied out", New(_t), Return(new IrArrayLength(Do(IrIntrinsicOp.ViewToArray, _array, R(_t)))));
    yield return Case("another name", New(_t), new IrDeclare(_s, R(_t)), Return(At(_s, I(0))));
    yield return Case("read as a word", new IrDeclare(bytes, Do(IrIntrinsicOp.StackAlloc, bytes.Type, I(4))), Return(new IrConvert(IrType.I32, Do(IrIntrinsicOp.LoadLittle, IrType.U32, R(bytes), I(0)), IrConversion.Wrap)));
    yield return Case("read-only view of it", New(_t), Return(Length(View(R(_t), _readOnly))));
    yield return Case("no first value", new IrDeclare(_t, null), new IrAssign(_t, Stack(I(4))), Return(At(_t, I(0))));
    yield return Case("another view later", New(_t), new IrAssign(_t, R(_p)), Return(At(_t, I(0))));
    yield return Case("one side of a choice", new IrDeclare(_t, new IrConditional(Less(R(_i), I(3)), Stack(I(2)), R(_p))), Return(At(_t, I(0))));
    yield return Case("other side of a choice", new IrDeclare(_t, new IrConditional(Less(R(_i), I(3)), R(_p), Stack(I(2)))), Return(At(_t, I(0))));
    yield return Case("a named array", new IrDeclare(twin, new IrNewArray(_array, I(4))), new IrDeclare(_t, View(R(twin))), Return(At(_t, I(0))));
    yield return Case("part of a new array", new IrDeclare(_t, Do(IrIntrinsicOp.ViewOf, _span, Of(1, 2, 3), I(1))), Return(At(_t, I(0))));
    yield return Case("a parameter", new IrAssign(_p, Stack(I(4))), Return(At(_p, I(0))));
    yield return Case("bound in an expression", New(_t), new IrExprStmt(new IrBind(_t, Stack(I(2)))), Return(At(_t, I(0))));
    yield return Case("captured", New(_t), new IrExprStmt(new IrLambda(action, [_t], [], [], Block(Return(At(_t, I(0)))))), Return(At(_t, I(0))));
  }

  [TestCaseSource(nameof(Views))]
  public void AViewSomethingElseNeeds_Stays(IrFunction function) {
    var module = new IrModule("Whole", [function, Function("G", IrType.I32, [_p], Return(Length(R(_p))))]);
    Assert.That(JvmWholeViews.Run(module), Is.SameAs(module));
  }

  [Test]
  public void VolatileElements_StayInAView() {
    var view = L("t", IrType.Span(IrType.I32).Volatile());
    var module = new IrModule("Whole", [Function("F", IrType.I32, [], new IrDeclare(view, View(new IrNewArray(_array, I(4)), view.Type)), Return(At(view, I(0))))]);
    Assert.That(JvmWholeViews.Run(module), Is.SameAs(module));
  }

  /// <summary>Beside one that stays a view, and in a function next to one without any.</summary>
  [Test]
  public void EachSpan_IsDecidedForItself() {
    var other = Function("G", IrType.I32, [_i], Return(R(_i)));
    var module = JvmWholeViews.Run(new("Whole", [Function("F", IrType.I32, [_p], New(_t), New(_s), Copy(R(_p), R(_s)), Return(At(_t, I(0)))), other]));
    Assert.That(IrVerifier.Verify(module), Is.Empty);
    Assert.That(module.Functions[0].Locals.Where(local => local.Type.IsView), Is.EqualTo(new[] { _s }));
    Assert.That(module.Functions[1], Is.SameAs(other));
  }

  /// <summary>A function may hold two locals of one name and type, each with uses of its own.</summary>
  [Test]
  public void Namesakes_AreDecidedEachForItself() {
    var module = JvmWholeViews.Run(new("Whole", [Function("F", IrType.I32, [_p], Block(New(_t), Put(_t, I(0), I(1))), Block(New(_twin), Return(new IrCall("F", IrType.I32, [R(_twin)])))) with { Locals = [_t, _twin] }]));
    Assert.That(IrVerifier.Verify(module), Is.Empty);
    Assert.That(module.Functions[0].Locals.Select(local => local.Type), Is.EqualTo(new[] { _array, _span }));
    Assert.That(module.Functions[0].Locals[1], Is.SameAs(_twin));
  }

  /// <summary>The pass runs with the other passes of the backend, and not at the level without any.</summary>
  [TestCase(OptimizationLevel.Default, false)]
  [TestCase(OptimizationLevel.None, true)]
  public void Legalize_RunsItWithThePasses(OptimizationLevel level, bool isView) {
    var module = Legal(new("Whole", [Function("F", IrType.I32, [_i], New(_t), Return(At(_t, R(_i))))]), level);
    Assert.That(module.Functions[0].Locals.Any(local => local.Type.IsView), Is.EqualTo(isView));
    var files = JvmEmitter.Emit(module, null, new() { PackageFormat = JvmPackageFormat.Class });
    Assert.That(files.Select(file => file.Path).Contains("Whole$Span_I.class"), Is.EqualTo(isView));
  }

}
