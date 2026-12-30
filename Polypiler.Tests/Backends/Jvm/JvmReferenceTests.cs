using System;
using System.Collections.Generic;
using System.Globalization;
using System.Linq;
using System.Text;
using NUnit.Framework;
using Polypiler.Cli;
using Polypiler.Core;
using Polypiler.Core.Backends.Jvm;
using Polypiler.Core.Frontends.CSharp;
using Polypiler.Core.IR;
using Polypiler.Tests.StorageReferences;
using static Polypiler.Tests.Backends.Jvm.JvmTestRunner;

namespace Polypiler.Tests.Backends.Jvm;

/// <summary>
/// Parameters passed by reference on the JVM (#3104, ADR 0013): an array and an index, or the accessor box, each run by
/// <c>java -Xverify:all</c> and compared with the interpreter on the module before the lowering; which parameter gets
/// which form; the checks where a reference is bound.
/// </summary>
[TestFixture]
public sealed class JvmReferenceTests {

  private const string Boxed = "Reference";

  private static readonly IrType _ints = IrType.Array(IrType.I32);

  private static IrModule Imported(string members, string name = "Refs") {
    var result = CSharpFrontend.Import("Refs.cs", $"using System; using System.Collections.Generic; public static class {name} {{ {members} }}");
    Assert.That(result.Module, Is.Not.Null, string.Join("; ", result.Diagnostics.Select(diagnostic => diagnostic.Message)));
    return result.Module!;
  }

  private static IrModule Legal(IrModule module) {
    Assert.That(IrVerifier.Verify(module), Is.Empty);
    var legal = JvmEmitter.Legalize(module, () => PrecomputedImplementations.Module);
    Assert.That(IrVerifier.Verify(legal), Is.Empty);
    Assert.That(JvmEmitter.Check(legal), Is.Empty);
    return legal;
  }

  /// <summary>The value of the interpreter, or the exception the JVM throws for its trap.</summary>
  private static string Outcome(IrModule module, string function, params long[] arguments) {
    try {
      return Convert.ToString(IrInterpreter.Call(module, function, [.. arguments.Select(argument => (object)(int)argument)]), CultureInfo.InvariantCulture)!;
    } catch (IrTrapException trap) {
      return trap.Trap switch {
        IrTrap.NullReference => "java.lang.NullPointerException",
        IrTrap.IndexOutOfRange => "java.lang.ArrayIndexOutOfBoundsException",
        IrTrap.ArgumentOutOfRange => "java.lang.IndexOutOfBoundsException",
        _ => trap.Trap.ToString()
      };
    }
  }

  private static string Try(string call)
    => $"    try {{ System.out.println({call}); }} catch (RuntimeException problem) {{ System.out.println(problem.getClass().getName()); }}\n";

  private static string[] Java(IEnumerable<GeneratedFile> files, string body)
    => RunHarness([.. files], $"public class Harness {{\n  public static void main(String[] args) {{\n{body}  }}\n}}\n").Split('\n');

  /// <summary>Every <c>f…(int)</c> of a source, called with each argument, gives what the interpreter gives.</summary>
  private static IrModule Runs(string members, params int[] arguments) {
    var module = Imported(members);
    var legal = Legal(module);
    var calls = (from function in module.Functions where function.IsPublic && function.Name[0] == 'f' from argument in arguments select (function.Name, Argument: argument)).ToList();
    Assert.That(calls, Is.Not.Empty);
    var printed = Java(JvmEmitter.Emit(legal), string.Concat(calls.Select(call => Try($"Refs.{call.Name}({call.Argument})"))));
    Assert.That(calls.Zip(printed, (call, line) => $"{call.Name}({call.Argument}) = {line}"), Is.EqualTo(calls.Select(call => $"{call.Name}({call.Argument}) = {Outcome(module, call.Name, call.Argument)}")));
    return legal;
  }

  private static string Signature(IrModule module, string function)
    => string.Join(", ", module.Functions.Single(candidate => candidate.Name == function).Parameters.Select(parameter => $"{parameter.Type} {parameter.Name}"));

  private static bool Closes(IrModule module) => module.Functions.Any(function => IrTree.Nodes(function.Body).OfType<IrLambda>().Any());

  /// <summary>Test design 1, 3, 4, 5, 7: every module the lowerings of references are checked with gives the interpreter's value or trap.</summary>
  [Test]
  public void EveryModuleOfTheLowerings_GivesWhatTheInterpreterGives() {
    var cases = ReferenceLoweringTests.Modules().Select((test, index) => (test.TestName, Module: (IrModule)test.Arguments[0]! with { Name = $"M{index}" })).ToList();
    // Each in a package of its own: every one that needs a box has a class Reference.
    var files = new List<GeneratedFile>();
    var body = new StringBuilder();
    foreach (var (_, module) in cases) {
      var package = module.Name.ToLowerInvariant();
      files.AddRange(JvmEmitter.Emit(Legal(module), null, new() { PackageFormat = JvmPackageFormat.Class, PackageName = package }));
      body.Append(Try($"{package}.{module.Name}.F()"));
    }

    Assert.That(cases.Zip(Java(files, body.ToString()), (test, line) => $"{test.TestName}: {line}"), Is.EqualTo(cases.Select(test => $"{test.TestName}: {Outcome(test.Module, "F")}")));
  }

  /// <summary>Test design 1, 4: locals, parameters and elements by <c>ref</c>, <c>out</c> and <c>in</c>, one place twice, a reference passed on; no closure.</summary>
  [Test]
  public void AVariableAndAnElement_AreAnArrayAndAnIndex() {
    var legal = Runs("""
      static void Mix(ref int a, ref int b, int r) { a += b; b = (b << r) ^ a; }
      static void Twice(ref int x, int r) { Mix(ref x, ref x, r); Mix(ref x, ref x, r + 1); }
      static bool Half(int v, out int h) { h = v / 2; return v % 2 == 0; }
      static int Look(in int x, ref int y) { y += 10; return x * 3; }
      public static int fLocal(int n) { var a = n; var b = 3; Mix(ref a, ref b, 5); return a * 31 + b; }
      public static int fParameter(int n) { Mix(ref n, ref n, 2); return n; }
      public static int fElements(int n) { var w = new[] { n, 3, 9 }; for (var i = 0; i < 2; ++i) { Mix(ref w[i], ref w[i + 1], 5 + i); Twice(ref w[2], i); } return w[0] ^ w[1] ^ w[2]; }
      public static int fOut(int n) { var even = Half(n, out var h); return even ? h : -h; }
      public static int fIn(int n) { var a = n; var s = Look(in a, ref a); return s + Look(n + 1, ref a) + a; }
      """, 0, 1, 7, -8);
    Assert.That(Closes(legal), Is.False);
    Assert.That(Signature(legal, "Mix"), Is.EqualTo("i32[] a, i32 aAt, i32[] b, i32 bAt, i32 r"));
    Assert.That(Signature(legal, "Look"), Is.EqualTo("i32[] x, i32 xAt, i32[] y, i32 yAt"));
  }

  /// <summary>Test design 2: every numeric type and <c>bool</c>, a variable and an element.</summary>
  [Test]
  public void EveryPrimitiveType_IsAnArrayAndAnIndex() {
    string[] types = ["byte", "sbyte", "ushort", "short", "uint", "int", "ulong", "long", "float", "double"];
    var members = string.Concat(types.Select(type => $$"""
      static void Step{{type}}(ref {{type}} x, out {{type}} old) { old = x; x = ({{type}})(x * 3 + 1); }
      public static int f{{type}}(int n) { var w = new {{type}}[2]; w[1] = ({{type}})n; Step{{type}}(ref w[1], out var o); Step{{type}}(ref w[1], out w[0]); return (int)o + 7 * (int)w[0] + 31 * (int)w[1]; }

      """)) + """
      static void Flip(ref bool x, ref char c) { x = !x; c = (char)(c + 1); }
      public static int fTruth(int n) { var b = n > 1; var c = 'a'; Flip(ref b, ref c); return (b ? 1000 : 0) + c; }
      """;
    var legal = Runs(members, 0, 1, 100);
    Assert.That(Closes(legal), Is.False);
  }

  /// <summary>#4277, test design 1, 3: an array and an object, as a variable, an element, a parameter, passed on, by <c>out</c> and <c>in</c>, one place twice.</summary>
  [Test]
  public void AnArrayAndAnObject_AreAnArrayAndAnIndex() {
    var legal = Runs("""
      public sealed class Node { public int Value; }
      static void Swap(ref int[] a, ref int[] b) { (a, b) = (b, a); }
      static void Pass(ref int[] a, ref int[] b) { a[0]++; Swap(ref a, ref b); b[0] += 5; }
      static void Rows(ref int[][] a) { a = new[] { a[1], a[0], new[] { 9 } }; }
      static bool Make(int n, out Node made, out int[] data) { made = new Node { Value = n }; data = new[] { n, n + 1 }; return n > 0; }
      public readonly struct Point { public readonly int X; public Point(int x) { X = x; } }
      static void Names(ref string[] a) { a = new[] { a[0] + "b", "cd" }; a[1] += "e"; }
      static void Points(ref Point[] a) { a = new[] { a[0], new Point(a[0].X + 5) }; }
      static void Next(ref Node node) => node = new Node { Value = node.Value * 2 + 1 };
      static int Look(in int[] x, ref int[] y) { y = new[] { 40 }; return x[0]; }
      static void Skip(ref int[] a) { }
      public static int fVariables(int n) { var a = new[] { n, 2 }; var b = new[] { 3 }; Swap(ref a, ref b); Pass(ref a, ref b); return a.Length * 1000 + a[0] * 100 + b[0]; }
      public static int fSame(int n) { var a = new[] { n, 2 }; Pass(ref a, ref a); return a[0]; }
      public static int fElements(int n) { var w = new[] { new[] { n }, new[] { 1, 2 }, new[] { 4, 5, 6 } }; for (var i = 0; i < 2; ++i) Swap(ref w[i], ref w[i + 1]); return w[0].Length * 100 + w[1].Length * 10 + w[2][0]; }
      public static int fRows(int n) { var w = new[] { new[] { n }, new[] { 1, 2 } }; Rows(ref w); return w.Length * 100 + w[0][1] * 10 + w[1][0]; }
      public static int fOut(int n) { var made = Make(n, out var node, out var data); Next(ref node); return (made ? 1000 : 0) + node.Value * 10 + data[1]; }
      public static int fIn(int n) { var a = new[] { n }; return Look(in a, ref a) * 100 + Look(new[] { 7 }, ref a) + a[0]; }
      public static int fNames(int n) { var s = new[] { "a" }; Names(ref s); return s.Length * 100 + s[0].Length * 10 + s[1].Length + n; }
      public static int fPoints(int n) { var p = new[] { new Point(n) }; Points(ref p); return p.Length * 100 + p[1].X; }
      public static int fClosure(int n) { var a = new[] { n }; Func<int> read = () => a.Length; Rename(ref a); return read() * 10 + a.Length; }
      static void Rename(ref int[] a) => a = new int[a.Length + 1];
      public static int fIndex(int n) { var w = new[] { new[] { 1 }, new[] { 2 }, new[] { 3 } }; Skip(ref w[n]); return 7; }
      """, 0, 2, 3, -1);
    Assert.That(legal.Types.Any(type => type.Name == Boxed), Is.False);
    Assert.That(Signature(legal, "Swap"), Is.EqualTo("i32[][] a, i32 aAt, i32[][] b, i32 bAt"));
    Assert.That(Signature(legal, "Pass"), Is.EqualTo("i32[][] a, i32 aAt, i32[][] b, i32 bAt"));
    Assert.That(Signature(legal, "Rows"), Is.EqualTo("i32[][][] a, i32 aAt"));
    Assert.That(Signature(legal, "Next"), Is.EqualTo("Node[] node, i32 nodeAt"));
  }

  /// <summary>Test design 3, 4: a field and a static field are a box, and so is every reference such a parameter is passed on to; so are a text, a list and a function by reference (#4277).</summary>
  [Test]
  public void EveryOtherPlace_IsTheAccessorBox() {
    var legal = Runs("""
      public sealed class Cell { public int Value; public int[] Data = new int[1]; }
      static int _total;
      static string _name = "";
      static void Inc(ref int x) => x++;
      static void Pass(ref int x) => Inc(ref x);
      static void Only(ref int x) { x += 2; Inc(ref x); }
      static void Text(ref string s) => s += "b";
      static void Grow(ref int[] a) { a = new int[a.Length + 1]; a[0] = 4; }
      static void Listed(ref List<int> a) { a = new List<int> { a.Count, 8 }; }
      static void Twice(ref Func<int, int> f) { f = x => x * 2; }
      public static int fField(int n) { var c = new Cell { Value = n }; Pass(ref c.Value); return c.Value; }
      public static int fStatic(int n) { _total = n; Inc(ref _total); return _total; }
      public static int fBoth(int n) { var a = n; Inc(ref a); Only(ref a); return a; }
      public static int fText(int n) { _name = "a"; Text(ref _name); var s = _name; Text(ref s); return s.Length * 10 + _name.Length + n; }
      public static int fArray(int n) { var c = new Cell(); Grow(ref c.Data); return c.Data.Length * 10 + c.Data[0] + n; }
      public static int fList(int n) { var a = new List<int> { n }; Listed(ref a); return a.Count * 10 + a[0]; }
      public static int fFunction(int n) { Func<int, int> f = x => x; Twice(ref f); return f(n); }
      """, 0, 5);
    Assert.That(Signature(legal, "Inc"), Does.Contain(Boxed));
    Assert.That(Signature(legal, "Pass"), Does.Contain(Boxed));
    Assert.That(Signature(legal, "Text"), Does.Contain(Boxed));
    Assert.That(Signature(legal, "Grow"), Does.Contain(Boxed));
    Assert.That(Signature(legal, "Listed"), Does.Contain(Boxed));
    Assert.That(Signature(legal, "Twice"), Does.Contain(Boxed));
    Assert.That(Signature(legal, "Only"), Is.EqualTo("i32[] x, i32 xAt"));
  }

  /// <summary>Test design 5: a variable a closure shares, one of a loop, one written by a loop over a collection.</summary>
  [Test]
  public void AVariableSharedOrMadeInALoop_KeepsItsValue()
    => Runs("""
      static void Inc(ref int x) => x++;
      public static int fClosure(int n) { var a = n; Func<int> read = () => a * 10; Inc(ref a); a += 1; Inc(ref a); return read() + a; }
      public static int fLoop(int n) { var s = 0; for (var i = 0; i < 6; ++i) { var a = i + n; Inc(ref a); s += a; Inc(ref i); } return s; }
      public static int fHandler(int n) { var a = 1; try { Inc(ref a); if (n > 0) throw new InvalidOperationException(); a = 50; } catch (InvalidOperationException) { Inc(ref a); } finally { Inc(ref a); } return a; }
      """, 0, 3);

  private static readonly IrLocal _x = ReferenceModules.Reference("x", IrLocalMode.Ref);

  /// <summary><c>static void Inc(ref int x)</c> beside a function, in a module of their own.</summary>
  private static IrModule With(params IrFunction[] functions) => new("Refs", [ReferenceModules.Inc(), ReferenceModules.Ignore(), .. functions]);

  /// <summary>Test design 5: the variable of a <c>foreach</c>, the parameter of a lambda and a variable an expression writes move into an array.</summary>
  [Test]
  public void AVariableALoopALambdaOrAnExpressionWrites_MovesIntoAnArray() {
    var list = L("list", IrType.List(IrType.I32));
    var map = L("map", IrType.Map(IrType.I32, IrType.I32, MapOrder.Insertion));
    var (item, value, sum) = (L("item", IrType.I32), L("value", IrType.I32), L("sum", IrType.I32));
    IrStmt Mix(IrExpr by) => new IrAssign(sum, Bin(IrBinaryOp.Add, Bin(IrBinaryOp.Multiply, R(sum), I(10)), by));
    IrStmt Inc(IrLocal local) => ReferenceModules.Call("Inc", ReferenceModules.Ref(local));
    var add = new IrExprStmt(new IrCollection(IrCollectionOp.ListAdd, IrType.Void, [R(list), I(4)]));
    var each = Function("F", IrType.I32, [],
      new IrDeclare(sum, I(0)), new IrDeclare(list, new IrCollection(IrCollectionOp.ListNew, list.Type, [])), add, add,
      new IrForEachCollection(R(list), EnumerationMode.Live, item, null, Block(Inc(item), Mix(R(item)))),
      new IrReturn(R(sum)));
    var pairs = Function("G", IrType.I32, [],
      new IrDeclare(sum, I(0)), new IrDeclare(map, new IrCollection(IrCollectionOp.MapNew, map.Type, [])),
      new IrExprStmt(new IrCollection(IrCollectionOp.MapPut, IrType.Void, [R(map), I(2), I(7)])),
      new IrForEachCollection(R(map), EnumerationMode.Live, item, value, Block(Inc(value), Mix(R(item)), Mix(R(value)))),
      new IrReturn(R(sum)));
    var sequence = Function("H", IrType.I32, [],
      new IrDeclare(sum, I(0)),
      new IrForEachSequence(item, new IrArraySequence(new IrNewArray(_ints, I(3))), Block(Inc(item), Mix(R(item)))),
      new IrReturn(R(sum)));
    var bound = Function("I", IrType.I32, [],
      new IrDeclare(item, I(1)), new IrDeclare(sum, new IrBind(item, I(6))), Inc(item), new IrReturn(Bin(IrBinaryOp.Add, R(sum), R(item))));
    var lambda = new IrLambda(IrType.Function(IrType.I32, IrType.I32), [], [value], [], Block(Inc(value), Inc(value), new IrReturn(R(value))));
    var called = Function("J", IrType.I32, [], new IrReturn(new IrInvoke(IrType.I32, lambda, [I(5)])));
    var module = With(each, pairs, sequence, bound, called);
    var legal = Legal(module);
    Assert.That(Signature(legal, "Inc"), Is.EqualTo("i32[] x, i32 xAt"));
    Assert.That(Java(JvmEmitter.Emit(legal), string.Concat("FGHIJ".Select(name => Try($"Refs.{name}()")))), Is.EqualTo(new[] { "55", "28", "111", "13", "7" }));
    Assert.That("FGHIJ".Select(name => Outcome(module, $"{name}")), Is.EqualTo(new[] { "55", "28", "111", "13", "7" }));
  }

  /// <summary>Test design 5: a variable every pass of a loop has anew for its closures is captured by a box.</summary>
  [Test]
  public void AVariableOfEveryPass_IsTheAccessorBox() {
    var (at, sum) = (L("at", IrType.I32), L("sum", IrType.I32));
    var module = With(Function("F", IrType.I32, [],
      new IrDeclare(sum, I(0)), new IrDeclare(at, I(0)),
      new IrFor(Bin(IrBinaryOp.Less, R(at), I(5)), Block(ReferenceModules.Call("Inc", ReferenceModules.Ref(at)), new IrAssign(sum, Bin(IrBinaryOp.Add, R(sum), R(at)))),
        Block(new IrAssign(at, Bin(IrBinaryOp.Add, R(at), I(1))))) { PerIteration = [at] },
      new IrReturn(R(sum))));
    var legal = Legal(module);
    Assert.That(Signature(legal, "Inc"), Does.Contain(Boxed));
    Assert.That(Java(JvmEmitter.Emit(legal), Try("Refs.F()")), Is.EqualTo(new[] { "9" }));
    Assert.That(Outcome(module, "F"), Is.EqualTo("9"));
  }

  /// <summary>Test design 6, 7: the index is checked where the reference is bound, by a function that never touches it too.</summary>
  [TestCase(-1)]
  [TestCase(0)]
  [TestCase(2)]
  [TestCase(3)]
  public void TheIndex_IsCheckedWhereTheReferenceIsBound(int index) {
    var array = L("array", _ints);
    IrFunction Bound(string name, IrExpr at) => Function(name, IrType.I32, [],
      new IrDeclare(array, new IrNewArray(_ints, I(3))), ReferenceModules.Call("Ignore", new IrRef(new IrArrayLoad(R(array), at))), new IrReturn(I(1)));
    var module = With(Bound("F", I(index)), Bound("G", U32(unchecked((uint)index))));
    var legal = Legal(module);
    Assert.That(Closes(legal), Is.False);
    Assert.That(Java(JvmEmitter.Emit(legal), Try("Refs.F()") + Try("Refs.G()")), Is.EqualTo(new[] { Outcome(module, "F"), Outcome(module, "G") }));
  }

  /// <summary>Test design 7: the array and the index are evaluated once and in order, also where either has an effect.</summary>
  [Test]
  public void AnArrayMadeByACall_IsEvaluatedOnce() {
    var legal = Runs("""
      static readonly int[] _a = new int[4];
      static int _calls;
      static int[] Made() { ++_calls; return _a; }
      static int Next() { _calls = _calls * 10 + 2; return 1; }
      static void Add(ref int x, int by, ref int y) { x += by; y += x; }
      public static int fCall(int n) { _calls = n; _a[1] = 0; _a[2] = 0; Add(ref Made()[Next()], _calls, ref Made()[2]); return _calls * 1000 + _a[1] * 10 + _a[2]; }
      public static int fChanged(int n) { var a = new[] { n, 5 }; var b = a; Func<int> swap = () => { a = new int[2]; return 2; }; Add(ref a[1], swap(), ref a[0]); return b[1] * 100 + a[0]; }
      """, 0, 3);
    Assert.That(Signature(legal, "Add"), Is.EqualTo("i32[] x, i32 xAt, i32 by, i32[] y, i32 yAt"));
  }

  /// <summary>Test design 8: names that are taken, and a default value of a parameter that has become two.</summary>
  [Test]
  public void ANameThatIsTaken_GetsANumber() {
    var at = L("xAt", IrType.I32);
    var taken = new IrFunction("Add", false, IrType.Void, [_x, at], [], Block(new IrRefStore(_x, Bin(IrBinaryOp.Add, new IrRefLoad(_x), R(at))), new IrReturn(null)));
    var read = ReferenceModules.Reference("v", IrLocalMode.In);
    var optional = Function("Peek", IrType.I32, [read], new IrReturn(new IrRefLoad(read))) with { Defaults = [I(5)] };
    var a = L("a", IrType.I32);
    var module = With(taken, optional, new IrFunction("ReferenceIndex", false, IrType.Void, [], [], Block(new IrReturn(null))),
      Function("F", IrType.I32, [], new IrDeclare(a, I(1)), new IrExprStmt(new IrCall("Add", IrType.Void, [ReferenceModules.Ref(a), I(8)])), new IrReturn(Bin(IrBinaryOp.Add, R(a), new IrCall("Peek", IrType.I32, [I(5)])))));
    var legal = Legal(module);
    Assert.That(Signature(legal, "Add"), Is.EqualTo("i32[] x, i32 xAt1, i32 xAt"));
    Assert.That(legal.Functions.Single(function => function.Name == "Peek").Defaults, Is.Empty);
    Assert.That(Java(JvmEmitter.Emit(legal), Try("Refs.F()")), Is.EqualTo(new[] { "14" }));
  }

  /// <summary>Test design 9: a module without references or with an error of the verifier stays; one that was not legalized is refused.</summary>
  [Test]
  public void AModuleTheVerifierRejects_StaysAsItIs() {
    var rejected = With(Function("F", IrType.I32, [], new IrReturn(new IrRefLoad(_x))));
    Assert.That(JvmReferences.Lower(rejected), Is.SameAs(rejected));
    var plain = new IrModule("Refs", [Function("F", IrType.I32, [], new IrReturn(I(1)))]);
    Assert.That(JvmReferences.Lower(plain), Is.SameAs(plain));
    Assert.That(JvmEmitter.Check(With()).Select(problem => problem.Code), Is.EqualTo(new[] { JvmEmitter.UnsupportedConstructCode, JvmEmitter.UnsupportedConstructCode }));
  }

  /// <summary>Test design 10: the class of a span that stands only in a signature is part of the translation.</summary>
  [Test]
  public void ASpanThatIsNeverRead_HasItsClass() {
    var legal = Legal(Imported("public static int F(ReadOnlySpan<byte> data) => throw new InvalidOperationException(\"no\"); public static int G() => 3;"));
    var files = JvmEmitter.Emit(legal, null, new() { PackageFormat = JvmPackageFormat.Class });
    Assert.That(files.Select(file => file.Path), Is.EquivalentTo(new[] { "Refs.class", "Refs$Span_B.class" }));
    Assert.That(Java(files, Try("Refs.F(new Refs$Span_B(new byte[0], 0, 0))") + Try("Refs.G()")), Is.EqualTo(new[] { "java.lang.IllegalStateException", "3" }));
  }

}
