using System;
using System.Collections.Generic;
using System.IO;
using System.Linq;
using NUnit.Framework;
using Polypiler.Core;
using Polypiler.Core.DataFlow;
using Polypiler.Core.IR;
using Polypiler.Prototype.Testing;

namespace Polypiler.Tests.DataFlow;

/// <summary>SSA construction from the tree (#2208): blocks, block parameters, memory locals, refusals and agreement with the tree.</summary>
[TestFixture]
public sealed class TreeToDirTests {

  private static IrModule Snippet(string methods) => PrototypeFixture.Import("Snippet.cs", PrototypeFixture.Wrap(methods));

  /// <summary>The function of a snippet in DIR, and the module it came from.</summary>
  private static (DirFunction Function, IrModule Module) Converted(string methods, string name) {
    var module = Snippet(methods);
    var diagnostics = new List<Diagnostic>();
    var function = TreeToDir.Convert(module, module.Functions.Single(candidate => candidate.Name == name), diagnostics);
    Assert.That(diagnostics, Is.Empty);
    return (function!, module);
  }

  private static object? Run(DirFunction function, params object[] arguments)
    => DirInterpreter.Run(new DirModule("m", [function]), function.Name, arguments);

  private static DirBlock BlockNamed(DirFunction function, string name) => function.Blocks.Single(block => function.NameOf(block) == name);

  private static IEnumerable<DirInstruction> Instructions(DirFunction function)
    => function.Blocks.SelectMany(function.InstructionsOf).Select(function.InstructionOf);

  private const string Sum = "static int S(int n) { int s = 0; for (int i = 0; i < n; i++) s += i; return s; }";

  /// <summary>Row 1: the counted loop has one parameter per changed local on its header, and sums.</summary>
  [Test]
  public void ACountedLoop_GetsOneParameterPerChangedLocal() {
    var (function, _) = Converted(Sum, "S");
    var header = BlockNamed(function, "loop");
    Assert.Multiple(() => {
      Assert.That(function.ParametersOf(header).Select(parameter => function.NameOf(parameter)), Is.EquivalentTo(new[] { "i", "s" }));
      Assert.That(Run(function, 10), Is.EqualTo(45));
      Assert.That(Run(function, 0), Is.EqualTo(0));
    });
  }

  /// <summary>Row 2: an if/else that assigns a local joins with one parameter.</summary>
  [Test]
  public void AnIfElseJoin_HasOneParameter() {
    var (function, _) = Converted("static int Max(int a, int b) { int m; if (a > b) m = a; else m = b; return m; }", "Max");
    var join = BlockNamed(function, "join");
    Assert.Multiple(() => {
      Assert.That(function.ParametersOf(join), Has.Count.EqualTo(1));
      Assert.That(Run(function, 3, 9), Is.EqualTo(9));
      Assert.That(Run(function, 9, 3), Is.EqualTo(9));
    });
  }

  /// <summary>Row 4: a body that changes no local has no block parameter beyond the function's.</summary>
  [Test]
  public void APureExpression_HasNoBlockParameters() {
    var (function, _) = Converted("static int F(int a, int b) { return (a + b) * (a - b) ^ 7; }", "F");
    Assert.Multiple(() => {
      Assert.That(function.Blocks.Skip(1).SelectMany(function.ParametersOf), Is.Empty);
      Assert.That(Run(function, 5, 3), Is.EqualTo((5 + 3) * (5 - 3) ^ 7));
    });
  }

  /// <summary>Row 5: break and continue of nested loops leave the right loop.</summary>
  [TestCase(0)]
  [TestCase(1)]
  [TestCase(7)]
  [TestCase(30)]
  public void BreakAndContinue_OfNestedLoops_AgreeWithTheTree(int n) {
    const string Nested = """
      static int N(int n) {
        int total = 0;
        for (int i = 0; i < n; i++) {
          if (i % 3 == 0) continue;
          int j = 0;
          while (true) {
            j++;
            if (j > i) break;
            if (j % 2 == 0) continue;
            total += j;
          }
          if (total > 100) break;
        }
        do { total--; } while (total % 5 != 0);
        return total;
      }
      """;
    var (function, module) = Converted(Nested, "N");
    Assert.That(Run(function, n), Is.EqualTo(IrInterpreter.Call(module, "N", [n])));
  }

  /// <summary>Row 6, a plain local: a value, never read or written by element.</summary>
  [Test]
  public void APlainLocal_IsAValue() {
    var (function, _) = Converted(Sum, "S");
    Assert.That(Instructions(function).Select(instruction => instruction.Operation), Has.None.InstanceOf<DirLoadElement>().And.None.InstanceOf<DirStoreElement>());
  }

  /// <summary>Row 6 and scenario 2: a local whose address is taken stays in memory, read and written by element.</summary>
  [Test]
  public void AnAddressTakenLocal_StaysInMemory() {
    var (function, _) = Converted("static unsafe int A() { int x = 1; int* p = &x; *p = 2; return x; }", "A");
    var operations = Instructions(function).Select(instruction => instruction.Operation).ToList();
    Assert.Multiple(() => {
      Assert.That(operations, Has.Some.InstanceOf<DirLoadElement>());
      Assert.That(operations, Has.Some.EqualTo(new DirIntrinsic(IrIntrinsicOp.ArrayOf)));
      Assert.That(operations, Has.Some.EqualTo(new DirIntrinsic(IrIntrinsicOp.Pin)));
      Assert.That(Run(function), Is.EqualTo(2));
    });
  }

  /// <summary>An address-taken parameter, assigned and stepped, also stays in memory.</summary>
  [Test]
  public void AnAddressTakenParameter_StaysInMemory() {
    var (function, module) = Converted("static unsafe int P(int x) { int* p = &x; x++; x = x + *p; return x; }", "P");
    Assert.Multiple(() => {
      Assert.That(Instructions(function).Select(instruction => instruction.Operation), Has.Some.InstanceOf<DirStoreElement>());
      Assert.That(Run(function, 20), Is.EqualTo(IrInterpreter.Call(module, "P", [20])));
    });
  }

  /// <summary>Row 3 and row 6: a construct without a DIR form leaves the function a tree, with PLY4107 naming it.</summary>
  [TestCase("static async System.Threading.Tasks.Task<int> F() { await System.Threading.Tasks.Task.CompletedTask; return 1; }", "F", "await", TestName = "Await")]
  [TestCase("static int F(int a) { System.Func<int> f = () => a; return f(); }", "F", "lambda", TestName = "A captured local")]
  [TestCase("static void Inc(ref int x) { x++; } static int F(int a) { Inc(ref a); return a; }", "F", "ref", TestName = "A local by reference")]
  [TestCase("static int F(int a) { try { return 10 / a; } catch (System.DivideByZeroException) { return 0; } }", "F", "try", TestName = "Try")]
  [TestCase("static string F() { return \"x\"; }", "F", "str const", TestName = "A string")]
  [TestCase("static unsafe int F(int[] a) { fixed (int* p = a) { return *p; } }", "F", "a pin", TestName = "A pin")]
  [TestCase("static unsafe int F() { int* p = stackalloc int[2]; p[1] = 3; return p[1]; }", "F", "a stackalloc into a pointer", TestName = "A stackalloc into a pointer")]
  public void AConstructWithoutADirForm_IsLeftAlone(string methods, string name, string construct) {
    var module = Snippet(methods);
    var function = module.Functions.Single(candidate => candidate.Name == name);
    var diagnostics = new List<Diagnostic>();
    Assert.Multiple(() => {
      Assert.That(TreeToDir.Convert(module, function, diagnostics), Is.Null);
      Assert.That(diagnostics.Single().Code, Is.EqualTo("PLY4107"));
      Assert.That(diagnostics.Single().Severity, Is.EqualTo(DiagnosticSeverity.Warning));
      Assert.That(diagnostics.Single().Message, Does.StartWith($"'{name}' stays a tree: ").And.Contains(construct).And.EndWith(" has no DIR form yet"));
    });
  }

  /// <summary>A function calling one that stays a tree stays a tree too in the module conversion.</summary>
  [Test]
  public void ACallerOfATree_StaysATree() {
    var module = Snippet("static int G(int a) { System.Func<int> f = () => a; return f(); } static int F(int a) => G(a) + 1; static int H(int a) => a * 2;");
    var diagnostics = new List<Diagnostic>();
    var converted = TreeToDir.Convert(module, diagnostics);
    Assert.Multiple(() => {
      Assert.That(converted.Functions.Select(function => function.Name), Is.EqualTo(new[] { "H" }));
      Assert.That(diagnostics.Select(diagnostic => diagnostic.Message), Has.Some.Contains("'F' stays a tree: a call of 'G', which stays a tree,"));
    });
  }

  /// <summary>Every instruction keeps the origins of its expression or statement.</summary>
  [Test]
  public void Instructions_KeepTheirOrigins() {
    var origins = new List<Origin> { new SourceSpan(0, 3, 5, 3, 9) };
    var a = new IrLocal("a", IrType.I32);
    var sum = new IrBinary(IrBinaryOp.Add, new IrLocalRef(a), new IrConst(IrType.I32, 1)) { Origins = origins };
    var tree = new IrFunction("f", true, IrType.I32, [a], [], new IrBlock([new IrReturn(sum)]));
    var function = TreeToDir.Convert(new IrModule("m", [tree]), tree, [])!;
    Assert.That(function.OriginsOf(function.InstructionsOf(function.Entry).Single()), Is.EqualTo(origins));
  }

  private static readonly IrLocal _a = new("a", IrType.I32);

  private static DirFunction? Tree(IrType returns, IReadOnlyList<IrLocal> parameters, params IrStmt[] body)
    => Tree(returns, parameters, [], body);

  private static DirFunction? Tree(IrType returns, IReadOnlyList<IrLocal> parameters, List<Diagnostic> diagnostics, params IrStmt[] body) {
    var tree = new IrFunction("f", true, returns, parameters, [], new IrBlock(body));
    return TreeToDir.Convert(new IrModule("m", [tree]), tree, diagnostics);
  }

  /// <summary>Code after a return reads what it likes: zero for a number, as the tree never runs it.</summary>
  [Test]
  public void CodeAfterAReturn_ReadsZero() {
    var function = Tree(IrType.I32, [_a], new IrReturn(new IrLocalRef(_a)), new IrReturn(new IrBinary(IrBinaryOp.Add, new IrLocalRef(_a), new IrConst(IrType.I32, 1))))!;
    Assert.Multiple(() => {
      Assert.That(Run(function, 5), Is.EqualTo(5));
      Assert.That(function.Blocks.Skip(1).SelectMany(function.InstructionsOf).Select(value => function.InstructionOf(value).Arguments[0]), Has.All.Matches<DirValue>(value => function.KindOf(value) == DirValueKind.Constant));
    });
  }

  /// <summary>A loop no edge reaches keeps the parameter of a local only the loop passes itself, and never runs.</summary>
  [Test]
  public void AnUnreachableLoop_KeepsItsSelfPassedParameter() {
    var x = new IrLocal("x", IrType.I32);
    var test = new IrBinary(IrBinaryOp.Less, new IrLocalRef(x), new IrConst(IrType.I32, 3));
    var function = Tree(IrType.I32, [_a], new IrReturn(new IrLocalRef(_a)), new IrWhile(test, new IrBlock([new IrExprStmt(new IrLocalRef(x))])), new IrReturn(new IrLocalRef(x)))!;
    Assert.That(Run(function, 4), Is.EqualTo(4));
  }

  /// <summary>A memory local declared without a value starts at zero.</summary>
  [Test]
  public void AMemoryLocalWithoutAValue_StartsAtZero() {
    var (function, module) = Converted("static unsafe int A(int v) { int x; int* p = &x; *p = v; return x; }", "A");
    Assert.That(Run(function, 6), Is.EqualTo(IrInterpreter.Call(module, "A", [6])));
  }

  /// <summary>An instruction without origins of its own takes those of its statement.</summary>
  [Test]
  public void AnExpressionWithoutOrigins_TakesItsStatements() {
    var origins = new List<Origin> { new SourceSpan(0, 7, 1, 7, 20) };
    var function = Tree(IrType.I32, [_a], new IrReturn(new IrBinary(IrBinaryOp.Multiply, new IrLocalRef(_a), new IrLocalRef(_a))) { Origins = origins })!;
    Assert.That(function.OriginsOf(function.InstructionsOf(function.Entry).Single()), Is.EqualTo(origins));
  }

  /// <summary>A host operation, a block value and a module constant convert, and run as in the tree.</summary>
  [Test]
  public void HostOperationsBlockValuesAndModuleConstants_Convert() {
    var text = new IrLocal("s", IrType.String);
    var t = new IrLocal("t", IrType.I32);
    var seven = new IrModuleConst("Seven", IrType.I32, [7]);
    var body = new IrBlock([
      new IrExprStmt(new IrHost(IrHostOp.WriteOutput, IrType.Void, [new IrLocalRef(text)])),
      new IrReturn(new IrBlockValue(new IrBlock([new IrDeclare(t, new IrConstRef(seven))]), new IrBinary(IrBinaryOp.Add, new IrLocalRef(t), new IrConstRef(seven))))
    ]);
    var tree = new IrFunction("f", true, IrType.I32, [text], [t], body);
    var function = TreeToDir.Convert(new IrModule("m", [tree], [seven]), tree, [])!;
    var host = new FixedHost([], new Dictionary<string, string>());
    Assert.Multiple(() => {
      Assert.That(DirInterpreter.Run(new DirModule("m", [function]), "f", ["out"], new DirInterpreterOptions { Host = host }), Is.EqualTo(14));
      Assert.That(host.Output, Is.EqualTo("out"));
    });
  }

  /// <summary>What has no DIR value leaves the function a tree, named.</summary>
  [Test]
  public void ValuesWithoutADirForm_LeaveTheFunctionATree() {
    var big = new IrLocal("b", IrType.BigInt);
    var list = new IrLocal("l", IrType.Array(IrType.I32));
    var text = IrModuleConst.OfStrings("Text", IrType.String, ["x"]);
    IrStmt[][] bodies = [
      [new IrExprStmt(new IrStep(new IrLocalRef(big), true, false, false)), new IrReturn(new IrConst(IrType.I32, 0))],
      [new IrReturn(new IrConst(IrType.I32, 0)), new IrExprStmt(new IrArrayLength(new IrLocalRef(list))), new IrReturn(new IrConst(IrType.I32, 0))],
      [new IrExprStmt(new IrConst(IrType.BigInt, 1)), new IrReturn(new IrConst(IrType.I32, 0))],
      [new IrExprStmt(new IrConstRef(text)), new IrReturn(new IrConst(IrType.I32, 0))]
    ];
    string[] constructs = ["a step of bigint", "a read of 'l' where it may hold no value", "a constant of type bigint", "a constant string"];
    for (var index = 0; index < bodies.Length; ++index) {
      var diagnostics = new List<Diagnostic>();
      var tree = new IrFunction("f", true, IrType.I32, [big], [list], new IrBlock(bodies[index]));
      Assert.That(TreeToDir.Convert(new IrModule("m", [tree], [text]), tree, diagnostics), Is.Null);
      Assert.That(diagnostics.Single().Message, Is.EqualTo($"'f' stays a tree: {constructs[index]} has no DIR form yet"));
    }
  }

  /// <summary>The DIR text of a converted function reads back as itself.</summary>
  [Test]
  public void AConvertedFunction_PrintsAndParsesBack() {
    var (function, _) = Converted(Sum, "S");
    var text = DirText.Print(function);
    Assert.That(DirText.Print(DirText.Parse(text)), Is.EqualTo(text));
  }

  [Test]
  public void TheOperands_AreChecked() {
    var module = Snippet("static int F() => 1;");
    Assert.Multiple(() => {
      Assert.That(() => TreeToDir.Convert(null!, module.Functions[0], []), Throws.ArgumentNullException);
      Assert.That(() => TreeToDir.Convert(module, null!, []), Throws.ArgumentNullException);
      Assert.That(() => TreeToDir.Convert(module, module.Functions[0], null!), Throws.ArgumentNullException);
      Assert.That(() => TreeToDir.Convert(null!, []), Throws.ArgumentNullException);
      Assert.That(() => TreeToDir.Convert(module, (ICollection<Diagnostic>)null!), Throws.ArgumentNullException);
    });
  }

  /// <summary>Row 7: every call of every prototype fixture with calls has the tree's outcome in DIR, for every function that converts.</summary>
  [TestCaseSource(typeof(PrototypeFixture), nameof(PrototypeFixture.Names))]
  public void EveryPrototypeFixture_AgreesWithTheTree(string fixture) {
    var module = PrototypeFixture.Imported(fixture);
    var diagnostics = new List<Diagnostic>();
    var dir = TreeToDir.Convert(module, diagnostics);
    var mismatches = new List<string>();
    var compared = 0;
    foreach (var call in PrototypeCases.For(fixture).Where(call => dir.Find(call.Method) is not null)) {
      ++compared;
      var tree = PrototypeFixture.InterpretedOutcome(module, call);
      var converted = Outcome(dir, call);
      if (converted != tree)
        mismatches.Add($"{call}: tree {tree}, DIR {converted}");
    }

    TestContext.Out.WriteLine($"{fixture}: {dir.Functions.Count} of {module.Functions.Count} functions converted, {compared} calls compared; stays a tree: {string.Join("; ", diagnostics.Select(diagnostic => diagnostic.Message))}");
    Assert.That(mismatches, Is.Empty);
  }

  /// <summary>
  /// The measurement of the share left as a tree: every C# file of <c>tests/fixtures/prototype</c> the
  /// frontend imports alone, converted function by function, with the constructs that leave functions a tree.
  /// </summary>
  [Test]
  public void ThePrototypeFixtures_ConvertWithTheShareLeftAsATreeRecorded() {
    var root = Path.Combine(PrototypeFixture.RepositoryRoot, "tests", "fixtures", "prototype");
    var functions = 0;
    var converted = 0;
    var constructs = new Dictionary<string, int>(StringComparer.Ordinal);
    foreach (var file in Directory.GetFiles(root, "*.cs", SearchOption.AllDirectories).Order(StringComparer.Ordinal)) {
      IrModule module;
      try {
        module = PrototypeFixture.Import(Path.GetFileName(file), File.ReadAllText(file));
      } catch (InvalidOperationException) {
        continue;
      }

      foreach (var function in module.Functions) {
        var diagnostics = new List<Diagnostic>();
        ++functions;
        if (TreeToDir.Convert(module, function, diagnostics) is not null) {
          ++converted;
          continue;
        }

        var construct = diagnostics.Single().Message.Split(" stays a tree: ")[1].Replace(" has no DIR form yet", "", StringComparison.Ordinal);
        construct = construct.StartsWith("a call of", StringComparison.Ordinal) ? "a call of a function the module does not define" : construct;
        constructs[construct] = constructs.GetValueOrDefault(construct) + 1;
      }
    }

    TestContext.Out.WriteLine($"{converted} of {functions} functions converted ({100.0 * converted / functions:F1} %); left as a tree, by construct:");
    foreach (var (construct, count) in constructs.OrderByDescending(entry => entry.Value).ThenBy(entry => entry.Key, StringComparer.Ordinal))
      TestContext.Out.WriteLine($"  {count,5}  {construct}");
    Assert.That(converted, Is.Positive);
  }

  private static string Outcome(DirModule module, PrototypeCall call) {
    var arguments = call.FreshArguments();
    try {
      return PrototypeFixture.Outcome(DirInterpreter.Run(module, call.Method, arguments), arguments);
    } catch (IrTrapException exception) {
      return PrototypeFixture.Trap(exception.Trap);
    }
  }


  /// <summary>A test of a local that holds a constant on every edge into its block sends each edge where the test goes (#2210).</summary>
  [TestCase("if (k == 1) return 10; return 20;")]
  [TestCase("if (1 != k) return 20; return 10;")]
  [TestCase("switch (k) { case 1: return 10; case 2: return 20; default: return 0; }")]
  public void ATestOfAConstantOnEveryEdge_IsDecidedOnTheEdges(string test) {
    var (function, module) = Converted($"static int F(bool a) {{ int k; if (a) k = 1; else k = 2; {test} }}", "F");
    Assert.Multiple(() => {
      Assert.That(Instructions(function).Select(instruction => instruction.Operation), Has.None.InstanceOf<DirBinary>());
      Assert.That(function.Blocks.Select(function.TerminatorOf), Has.None.InstanceOf<DirSwitch>());
      foreach (var a in new[] { false, true })
        Assert.That(Run(function, a), Is.EqualTo(IrInterpreter.Call(module, "F", [a])), $"a = {a}");
    });
  }

  /// <summary>A flag whose loop changes it is no constant at the loop's header: the guess fails, and the conversion reads it as a parameter.</summary>
  [TestCase(0)]
  [TestCase(1)]
  [TestCase(4)]
  [TestCase(9)]
  public void AFlagTheLoopChanges_IsAParameterOfTheHeader(int n) {
    const string Source = "static int F(int n) { int flag = 0; int r = 0; for (int i = 0; i < n; i++) { if (i % 3 == 1) flag = 1; if (flag == 1) r += i; } return r; }";
    var (function, module) = Converted(Source, "F");
    Assert.Multiple(() => {
      Assert.That(function.ParametersOf(BlockNamed(function, "loop")).Select(parameter => function.NameOf(parameter)), Does.Contain("flag"));
      Assert.That(Run(function, n), Is.EqualTo(IrInterpreter.Call(module, "F", [n])));
    });
  }

  /// <summary>An operation on integer and bool constants is a constant; one that traps stays an instruction and traps where it runs.</summary>
  [Test]
  public void AnOperationOnConstants_IsAConstantUnlessItTraps() {
    var x = new IrLocal("x", IrType.I32);
    var folded = new IrFunction("Folded", true, IrType.I32, [], [x], new IrBlock([
      new IrDeclare(x, new IrBinary(IrBinaryOp.Add, new IrConst(IrType.I32, 3), new IrConvert(IrType.I32, new IrUnary(IrUnaryOp.Negate, new IrConst(IrType.I64, 4)), IrConversion.Wrap))),
      new IrReturn(new IrBinary(IrBinaryOp.Multiply, new IrLocalRef(x), new IrConst(IrType.I32, 6)))]));
    var trapping = new IrFunction("Trapping", true, IrType.I32, [], [], new IrBlock([new IrReturn(new IrBinary(IrBinaryOp.Divide, new IrConst(IrType.I32, 1), new IrConst(IrType.I32, 0)))]));
    var module = new IrModule("m", [folded, trapping]);
    var diagnostics = new List<Diagnostic>();
    var (first, second) = (TreeToDir.Convert(module, folded, diagnostics)!, TreeToDir.Convert(module, trapping, diagnostics)!);
    Assert.Multiple(() => {
      Assert.That(diagnostics, Is.Empty);
      Assert.That(Instructions(first), Is.Empty);
      Assert.That(Run(first), Is.EqualTo(-6));
      Assert.That(Instructions(second).Single().Operation, Is.EqualTo(new DirBinary(IrBinaryOp.Divide)));
      Assert.That(() => Run(second), Throws.TypeOf<IrTrapException>().With.Property(nameof(IrTrapException.Trap)).EqualTo(IrTrap.DivideByZero));
    });
  }

  /// <summary>An endless loop is its header: only a break reaches the block after it.</summary>
  [Test]
  public void AnEndlessLoop_IsItsHeader() {
    var (function, module) = Converted("static int F(int n) { int i = 0; while (true) { if (i >= n) break; i++; } return i; }", "F");
    Assert.Multiple(() => {
      Assert.That(function.TerminatorOf(BlockNamed(function, "loop")), Is.Not.InstanceOf<DirJump>());
      Assert.That(function.Blocks.Select(block => function.NameOf(block)), Has.None.EqualTo("body"));
      Assert.That(Run(function, 5), Is.EqualTo(5));
    });
  }


  /// <summary>A step of a narrow integer is one in i32 narrowed back, wrapping or trapping, as the tree's arithmetic is on the wide types (#2210).</summary>
  [TestCase("static byte F(byte b) { b++; return b; }", (byte)255, TestName = "A byte wraps")]
  [TestCase("static short F(short s) { s--; return s; }", (short)-32768, TestName = "A short wraps")]
  [TestCase("static byte F(byte b) { checked { b++; } return b; }", (byte)254, TestName = "A checked byte steps")]
  public void AStepOfANarrowInteger_IsOneInI32(string source, object argument) {
    var (function, module) = Converted(source, "F");
    Assert.Multiple(() => {
      Assert.That(Instructions(function).Where(instruction => instruction.Operation is DirBinary).Select(instruction => instruction.Type), Has.All.EqualTo(IrType.I32));
      Assert.That(Run(function, argument), Is.EqualTo(IrInterpreter.Call(module, "F", [argument])));
    });
  }

  /// <summary>A checked step of a narrow integer past its range traps, as the tree's does.</summary>
  [Test]
  public void ACheckedStepOfANarrowIntegerPastItsRange_Traps() {
    var (function, _) = Converted("static byte F(byte b) { checked { b++; } return b; }", "F");
    Assert.That(() => Run(function, (byte)255), Throws.TypeOf<IrTrapException>());
  }

  /// <summary>The signature of an abstract method has no code: the module conversion leaves it out without a diagnostic.</summary>
  [Test]
  public void TheSignatureOfAnAbstractMethod_IsLeftOut() {
    var module = PrototypeFixture.Import("Snippet.cs", "abstract class Shape { public abstract int Sides(); } sealed class Square : Shape { public override int Sides() => 4; } static class Program { public static int F() => new Square().Sides(); }");
    var signature = module.Functions.Single(TreeToDir.IsSignature);
    var diagnostics = new List<Diagnostic>();
    var converted = TreeToDir.Convert(module, diagnostics);
    Assert.Multiple(() => {
      Assert.That(converted.Find(signature.Name), Is.Null);
      Assert.That(diagnostics.Select(diagnostic => diagnostic.Message), Has.None.Contains(signature.Name));
    });
  }

  /// <summary>An element at a constant index of a fresh array of constants is that constant.</summary>
  [Test]
  public void AnElementOfAFreshArrayOfConstants_IsThatConstant() {
    var array = new IrIntrinsic(IrIntrinsicOp.ArrayOf, IrType.Array(IrType.I32), [new IrConst(IrType.I32, 7), new IrConst(IrType.I32, 9)]);
    var function = Tree(IrType.I32, [], new IrReturn(new IrArrayLoad(array, new IrConst(IrType.I32, 1))))!;
    Assert.Multiple(() => {
      Assert.That(Instructions(function), Is.Empty);
      Assert.That(Run(function), Is.EqualTo(9));
    });
  }

  /// <summary>The body of a loop whose condition is the constant false is a block run once: a flag tested in it is decided on its edges.</summary>
  [Test]
  public void ALoopOnceAround_IsABlock() {
    var (function, module) = Converted("static int F(bool a) { int k = 0; do { if (a) { k = 1; break; } k = 2; } while (false); if (k == 1) return 10; return 20; }", "F");
    Assert.Multiple(() => {
      Assert.That(Instructions(function).Select(instruction => instruction.Operation), Has.None.EqualTo(new DirBinary(IrBinaryOp.Equal)));
      foreach (var a in new[] { false, true })
        Assert.That(Run(function, a), Is.EqualTo(IrInterpreter.Call(module, "F", [a])), $"a = {a}");
    });
  }

}
