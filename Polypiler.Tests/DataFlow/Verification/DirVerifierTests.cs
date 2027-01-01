using System;
using System.Collections.Generic;
using System.IO;
using System.Linq;
using NUnit.Framework;
using Polypiler.Core;
using Polypiler.Core.DataFlow;
using Polypiler.Core.DataFlow.Verification;
using Polypiler.Core.IR;
using Polypiler.DataFlow.Testing;

namespace Polypiler.Tests.DataFlow.Verification;

/// <summary>The verifier of DIR (#130): its structural rules, the fixtures beside their LLVM twins, and the rule registry.</summary>
[TestFixture]
public sealed class DirVerifierTests {

  /// <summary>The code each invalid fixture is refused with, and nothing else.</summary>
  private static readonly Dictionary<string, string[]> _refusals = new(StringComparer.Ordinal) {
    ["branch-condition"] = ["PLY4100"],
    ["call-arity"] = ["PLY4108"],
    ["call-type"] = ["PLY4108"],
    ["duplicate-label"] = ["PLY4104"],
    ["edge-count"] = ["PLY4102"],
    ["edge-type"] = ["PLY4102"],
    ["entry-predecessor"] = ["PLY4104"],
    ["indirect-edge"] = ["PLY4102"],
    ["not-dominated"] = ["PLY4101"],
    ["operand-type"] = ["PLY4100"],
    ["return-type"] = ["PLY4100"],
    ["self-use"] = ["PLY4101"],
    ["switch-selector"] = ["PLY4100"]
  };

  private static string Folder(string verdict) => DirVerifierFixtures.Folder(verdict);

  private static IEnumerable<string> Fixtures(string verdict) => DirVerifierFixtures.Names(verdict);

  private static IEnumerable<string> ValidFixtures() => Fixtures("valid");

  private static IEnumerable<string> InvalidFixtures() => Fixtures("invalid");

  private static DirModule Module(string verdict, string name) => DirVerifierFixtures.Module(verdict, name);

  private static DirVerification VerifyFixture(string verdict, string name) => DirVerifierFixtures.Verify(verdict, name);

  private static DirVerification VerifyText(string text, DirModuleContext? context = null) => DirVerifier.Verify(DirText.Parse(text), context);

  private static string[] Messages(DirVerification verification) => [.. verification.Diagnostics.Select(diagnostic => $"{diagnostic.Code} {diagnostic.Message}")];

  [TestCaseSource(nameof(ValidFixtures))]
  public void AValidFixture_IsAccepted(string name)
    => Assert.That(Messages(VerifyFixture("valid", name)), Is.Empty);

  [TestCaseSource(nameof(InvalidFixtures))]
  public void AnInvalidFixture_IsRefusedWithItsCode(string name) {
    var verification = VerifyFixture("invalid", name);
    Assert.That(verification.IsValid, Is.False);
    Assert.That(verification.Diagnostics.Select(diagnostic => diagnostic.Code).Distinct(), Is.EqualTo(_refusals[name]), string.Join("\n", Messages(verification)));
  }

  /// <summary>Every fixture has its LLVM twin, and every invalid one its expected code.</summary>
  [Test]
  public void EveryFixture_HasItsTwinAndVerdict() {
    foreach (var verdict in new[] { "valid", "invalid" })
      Assert.That(Directory.GetFiles(Folder(verdict)).Select(Path.GetFileName).Order(StringComparer.Ordinal),
        Is.EqualTo(Fixtures(verdict).SelectMany(name => new[] { name + ".dir", name + ".ll" }).Order(StringComparer.Ordinal)), verdict);
    Assert.That(InvalidFixtures(), Is.EquivalentTo(_refusals.Keys));
    Assert.That(ValidFixtures().Count() + InvalidFixtures().Count(), Is.GreaterThanOrEqualTo(20));
  }

  // Rows 2 and 3 of the test design, with the messages of the issue.
  [Test]
  public void AUseItsDefinitionDoesNotDominate_IsPly4101()
    => Assert.That(Messages(VerifyFixture("invalid", "not-dominated")), Is.EqualTo(new[] { "PLY4101 DIR 'f': use of x in block b is not dominated by its definition" }));

  [Test]
  public void AnEdgeWithTooManyArguments_IsPly4102()
    => Assert.That(Messages(VerifyText("fn f() -> i32 {\nentry: jump exit(1, 2:i32)\nexit(r: i32): return r\n}")),
      Is.EqualTo(new[] { "PLY4102 DIR 'f': edge 0 of block entry to block exit passes 2 arguments, the target has 1 parameter" }));

  [Test]
  public void AnEdgeWithTooFewArguments_IsPly4102()
    => Assert.That(Messages(VerifyText("fn f() -> i32 {\nentry: jump exit()\nexit(r: i32, s: i32): return r\n}")),
      Is.EqualTo(new[] { "PLY4102 DIR 'f': edge 0 of block entry to block exit passes 0 arguments, the target has 2 parameters" }));

  [Test]
  public void AnEdgeArgumentOfAnotherType_IsPly4102()
    => Assert.That(Messages(VerifyFixture("invalid", "edge-type")),
      Is.EqualTo(new[] { "PLY4102 DIR 'f': edge 0 of block entry to block exit argument 0 has type i64, parameter has i32" }));

  [Test]
  public void AnOperandOfAnotherType_IsPly4100()
    => Assert.That(Messages(VerifyFixture("invalid", "operand-type")),
      Is.EqualTo(new[] { "PLY4100 DIR 'f' block entry instruction 0: operand 0 of 'add.i32' has type i64, expected i32" }));

  [Test]
  public void TheShiftCount_IsAnI32()
    => Assert.That(Messages(VerifyText("fn f(a: i64) -> i64 {\nentry:\n  x = shl.i64 a, a\n  return x\n}")),
      Is.EqualTo(new[] { "PLY4100 DIR 'f' block entry instruction 0: operand 1 of 'shl.i64' has type i64, expected i32" }));

  [Test]
  public void AComparison_IsNamedByItsFirstOperand()
    => Assert.That(Messages(VerifyText("fn f(a: i32, b: i64) -> bool {\nentry:\n  x = lt.i32 a, b\n  return x\n}")),
      Is.EqualTo(new[] { "PLY4100 DIR 'f' block entry instruction 0: operand 1 of 'lt.i32' has type i64, expected i32" }));

  [Test]
  public void ALogicalOperator_TakesBools()
    => Assert.That(Messages(VerifyText("fn f(a: i32, b: bool) -> bool {\nentry:\n  x = logical_and.bool a, b\n  return x\n}")),
      Is.EqualTo(new[] { "PLY4100 DIR 'f' block entry instruction 0: operand 0 of 'logical_and.bool' has type i32, expected bool" }));

  /// <summary>An operator of the right operand types that the tree does not define is refused with the tree verifier's reason.</summary>
  [Test]
  public void AnOperatorTheTreeDoesNotDefine_IsPly4100WithTheTreesReason() {
    var messages = Messages(VerifyText("fn f(a: bool) -> bool {\nentry:\n  x = add.bool a, a\n  y = add.bool x, x\n  return y\n}"));
    Assert.That(messages, Has.Length.EqualTo(2));
    Assert.That(messages, Has.All.StartsWith("PLY4100 DIR 'f' block entry instruction ").And.Contains("'add.bool' is not well-typed: Add is applied to bool and bool"));
  }

  [Test]
  public void ResultTypes_AreTheTreeNodes() {
    var function = new DirFunction("f", IrType.I32, "entry");
    var a = function.AddParameter(function.Entry, IrType.I32, "a");
    var xs = function.AddParameter(function.Entry, IrType.Array(IrType.I32), "xs");
    var less = function.Append(function.Entry, new DirBinary(IrBinaryOp.Less), IrType.I32, [a, a], "c");
    var length = function.Append(function.Entry, DirArrayLength.Instance, IrType.I64, [xs], "n");
    var store = function.Append(function.Entry, DirStoreElement.Instance, IrType.I32, [xs, a, a], "s");
    function.SetTerminator(function.Entry, new DirReturn(less));
    Assert.That(Messages(DirVerifier.Verify(function)), Is.EqualTo(new[] {
      "PLY4100 DIR 'f' block entry instruction 0: the result of 'lt.i32' has type i32, expected bool",
      "PLY4100 DIR 'f' block entry instruction 1: the result of 'array_length.i64' has type i64, expected i32",
      "PLY4100 DIR 'f' block entry instruction 2: the result of 'store_element.i32' has type i32, expected void"
    }));
    _ = (length, store);
  }

  [Test]
  public void AnOperatorOfAnotherResultType_IsNamedByIt() {
    var function = new DirFunction("f", IrType.I64, "entry");
    var a = function.AddParameter(function.Entry, IrType.I32, "a");
    var sum = function.Append(function.Entry, new DirBinary(IrBinaryOp.Add), IrType.I64, [a, a], "s");
    function.SetTerminator(function.Entry, new DirReturn(sum));
    Assert.That(Messages(DirVerifier.Verify(function)), Is.EqualTo(new[] {
      "PLY4100 DIR 'f' block entry instruction 0: operand 0 of 'add.i64' has type i32, expected i64",
      "PLY4100 DIR 'f' block entry instruction 0: operand 1 of 'add.i64' has type i32, expected i64"
    }));
  }

  [Test]
  public void AWrongNumberOfOperands_IsPly4100() {
    var function = new DirFunction("f", IrType.I32, "entry");
    var a = function.AddParameter(function.Entry, IrType.I32, "a");
    var negated = function.Append(function.Entry, new DirUnary(IrUnaryOp.Negate), IrType.I32, [a, a], "n");
    var sum = function.Append(function.Entry, new DirBinary(IrBinaryOp.Add), IrType.I32, [a], "s");
    function.SetTerminator(function.Entry, new DirReturn(sum));
    Assert.That(Messages(DirVerifier.Verify(function)), Is.EqualTo(new[] {
      "PLY4100 DIR 'f' block entry instruction 0: 'neg.i32' takes 1 operand, it has 2",
      "PLY4100 DIR 'f' block entry instruction 1: 'add.i32' takes 2 operands, it has 1"
    }));
    _ = negated;
  }

  /// <summary>The operations other than the operators are checked by their tree form alone.</summary>
  [Test]
  public void TheOtherOperations_HoldTheTreesRules() {
    var function = new DirFunction("f", IrType.I32, "entry");
    var array = function.AddParameter(function.Entry, IrType.Array(IrType.I32), "xs");
    var index = function.AddParameter(function.Entry, IrType.I64, "i");
    var element = function.Append(function.Entry, DirLoadElement.Instance, IrType.I32, [array, index], "x");
    var created = function.Append(function.Entry, DirNewArray.Instance, IrType.Array(IrType.I32), [function.Constant(IrType.F64, 0)], "ys");
    var host = function.Append(function.Entry, new DirHost(IrHostOp.Open), IrType.I32, [], "h");
    function.SetTerminator(function.Entry, new DirReturn(element));
    var messages = Messages(DirVerifier.Verify(function));
    Assert.That(messages.Where(message => message.Contains("instruction 0", StringComparison.Ordinal)), Is.EqualTo(new[] { "PLY4100 DIR 'f' block entry instruction 0: 'load_element.i32' is not well-typed: an array index has the type i64" }));
    Assert.That(messages.Where(message => message.Contains("instruction 1", StringComparison.Ordinal)), Has.All.Contains("'new_array.i32[]' is not well-typed: an array length has the type f64").And.Not.Empty);
    Assert.That(messages.Where(message => message.Contains("instruction 2", StringComparison.Ordinal)), Has.All.Contains("'host_open.i32' is not well-typed: ").And.Not.Empty);
    _ = (created, host);
  }

  /// <summary>A statement of the tree and an effect without a value are checked by the tree verifier too.</summary>
  [Test]
  public void StoresAndEffects_AreValid()
    => Assert.That(Messages(VerifyText("fn f(xs: i32[], s: str) {\nentry:\n  store_element xs, 0, 7:i32\n  host_writeoutput s\n  return\n}")), Is.Empty);

  [Test]
  public void AComparisonWithoutOperands_IsNamedByItsResult() {
    var function = new DirFunction("f", IrType.Bool, "entry");
    var less = function.Append(function.Entry, new DirBinary(IrBinaryOp.Less), IrType.Bool, [], "c");
    function.SetTerminator(function.Entry, new DirReturn(less));
    Assert.That(Messages(DirVerifier.Verify(function)), Is.EqualTo(new[] { "PLY4100 DIR 'f' block entry instruction 0: 'lt.bool' takes 2 operands, it has 0" }));
  }

  [Test]
  public void TheEntryWithAPredecessor_IsPly4104()
    => Assert.That(Messages(VerifyFixture("invalid", "entry-predecessor")), Is.EqualTo(new[] { "PLY4104 DIR 'f' block entry: the entry block has predecessors" }));

  [Test]
  public void DuplicateSwitchLabels_ArePly4104EachOnce()
    => Assert.That(Messages(VerifyText("fn f(v: i32) -> i32 {\nentry: switch v, 1: a(), 1: b(), 2: a(), 2: b(), 2: a(), default: b()\na(): return 1\nb(): return 2\n}")),
      Is.EqualTo(new[] { "PLY4104 DIR 'f' block entry: duplicate switch label 1", "PLY4104 DIR 'f' block entry: duplicate switch label 2" }));

  [Test]
  public void ABlockWithoutTerminator_IsPly4104() {
    var function = new DirFunction("f", IrType.Void, "entry");
    Assert.That(Messages(DirVerifier.Verify(function)), Is.EqualTo(new[] { "PLY4104 DIR 'f' block entry: no terminator" }));
  }

  [Test]
  public void EntryParametersOtherThanTheSignatures_ArePly4104() {
    var function = DirText.Parse("fn f(a: i32) -> i32 {\nentry: return a\n}");
    var context = new DirModuleContext([KeyValuePair.Create("f", new DirSignature([IrType.I64], IrType.I32))]);
    Assert.That(Messages(DirVerifier.Verify(function, context)), Is.EqualTo(new[] { "PLY4104 DIR 'f' block entry: entry parameters differ from the function's" }));
    Assert.That(DirVerifier.Verify(function, DirModuleContext.Of(new DirModule("m", [function]))).IsValid, Is.True);
  }

  /// <summary>The context of a tree module gives the signatures the functions have there.</summary>
  [Test]
  public void TheContextOfATreeModule_HasItsSignatures() {
    var a = new IrLocal("a", IrType.I32);
    var tree = new IrFunction("g", true, IrType.I64, [a], [], new IrBlock([new IrReturn(new IrConvert(IrType.I64, new IrLocalRef(a), IrConversion.Wrap))]));
    var signature = DirModuleContext.Of(new IrModule("m", [tree])).SignatureOf("g");
    Assert.That((signature!.Parameters, signature.ReturnType), Is.EqualTo((new[] { IrType.I32 }, IrType.I64)));
    Assert.That(DirModuleContext.Empty.SignatureOf("g"), Is.Null);
  }

  [Test]
  public void ABranchOnANonBool_IsPly4100()
    => Assert.That(Messages(VerifyFixture("invalid", "branch-condition")), Is.EqualTo(new[] { "PLY4100 DIR 'f' block entry terminator: the condition of 'branch' has type i32, expected bool" }));

  [Test]
  public void ASwitchOnANonInteger_IsPly4100()
    => Assert.That(Messages(VerifyFixture("invalid", "switch-selector")), Is.EqualTo(new[] { "PLY4100 DIR 'f' block entry terminator: the selector of 'switch' has type f64, expected an integer" }));

  [Test]
  public void AReturnOfAnotherType_IsPly4100()
    => Assert.That(Messages(VerifyFixture("invalid", "return-type")), Is.EqualTo(new[] { "PLY4100 DIR 'f' block entry terminator: the value of 'return' has type i64, expected i32" }));

  [Test]
  public void AReturnOfAValueFromAVoidFunction_IsPly4100() {
    var function = new DirFunction("f", IrType.Void, "entry");
    function.SetTerminator(function.Entry, new DirReturn(function.AddParameter(function.Entry, IrType.I32, "a")));
    Assert.That(Messages(DirVerifier.Verify(function)), Is.EqualTo(new[] { "PLY4100 DIR 'f' block entry terminator: the value of 'return' has type i32, expected void" }));
  }

  [Test]
  public void AReturnWithoutValueFromANonVoidFunction_IsPly4100() {
    var function = new DirFunction("f", IrType.I32, "entry");
    function.SetTerminator(function.Entry, new DirReturn(null));
    Assert.That(Messages(DirVerifier.Verify(function)), Is.EqualTo(new[] { "PLY4100 DIR 'f' block entry terminator: the value of 'return' has type void, expected i32" }));
  }

  [Test]
  public void CallArityAndTypes_ArePly4108() {
    Assert.That(Messages(VerifyFixture("invalid", "call-arity")), Is.EqualTo(new[] { "PLY4108 DIR 'caller': call of 'add2' with 1 arguments, it takes 2" }));
    Assert.That(Messages(VerifyFixture("invalid", "call-type")), Is.EqualTo(new[] { "PLY4108 DIR 'caller': call of 'add2': argument 0 has type i64, expected i32" }));
  }

  [Test]
  public void ACallResultOfAnotherType_IsPly4100() {
    var context = new DirModuleContext([KeyValuePair.Create("g", new DirSignature([], IrType.I64))]);
    Assert.That(Messages(VerifyText("fn f() -> i32 {\nentry:\n  x = call.i32 @g()\n  return x\n}", context)),
      Is.EqualTo(new[] { "PLY4100 DIR 'f' block entry instruction 0: the result of 'call @g' has type i32, expected i64" }));
  }

  [Test]
  public void ACallOfAnUnknownFunction_IsNotChecked()
    => Assert.That(VerifyText("fn f() -> i32 {\nentry:\n  x = call.i32 @g(1:i32, 2.5:f64)\n  return x\n}").IsValid, Is.True);

  // Rows 10 and 11: unreachable blocks are not checked for dominance, constants never are.
  [Test]
  public void AnUnreachableUse_IsNotCheckedForDominance()
    => Assert.That(VerifyFixture("valid", "unreachable").IsValid, Is.True);

  [Test]
  public void AnUnreachableDefinition_DominatesNoReachableUse()
    => Assert.That(Messages(VerifyText("fn f() -> i32 {\nentry: jump b()\na():\n  x = add.i32 1, 2\n  jump b()\nb(): return x\n}")),
      Is.EqualTo(new[] { "PLY4101 DIR 'f': use of x in block b is not dominated by its definition" }));

  [Test]
  public void AnUnreachableBlock_IsCheckedForTypes()
    => Assert.That(Messages(VerifyText("fn f(a: i64) -> i32 {\nentry: return 0\ndead():\n  x = add.i32 a, 1\n  return x\n}")),
      Is.EqualTo(new[] { "PLY4100 DIR 'f' block dead instruction 0: operand 0 of 'add.i32' has type i64, expected i32" }));

  [Test]
  public void Constants_AreUsableEverywhere()
    => Assert.That(VerifyFixture("valid", "constants").IsValid, Is.True);

  [Test]
  public void AUseBeforeItsDefinitionInTheBlock_IsPly4101OncePerBlock()
    => Assert.That(Messages(VerifyText("fn f() -> i32 {\nentry:\n  y = add.i32 x, x\n  x = add.i32 1, 2\n  return y\n}")),
      Is.EqualTo(new[] { "PLY4101 DIR 'f': use of x in block entry is not dominated by its definition" }));

  [Test]
  public void ATerminatorUse_IsDominatedByTheWholeBlock()
    => Assert.That(VerifyText("fn f(c: bool) -> i32 {\nentry:\n  x = add.i32 1, 2\n  branch c, a(x), a(3)\na(r: i32): return r\n}").IsValid, Is.True);

  /// <summary>A parameter removed from its block has no definition, and a use of it that survived is refused.</summary>
  [Test]
  public void AUseOfARemovedParameter_IsPly4101() {
    var function = DirText.Parse("fn f() -> i32 {\nentry: jump b(1)\nb(p: i32):\n  x = add.i32 p, 1\n  return x\n}");
    function.RemoveParameter(new DirBlock(1), 0);
    Assert.That(Messages(DirVerifier.Verify(function)), Is.EqualTo(new[] { "PLY4101 DIR 'f': use of p in block b is not dominated by its definition" }));
  }

  /// <summary>A replaced value is read as its replacement: the verifier sees the replacement and judges it.</summary>
  [Test]
  public void AReplacedValue_IsReadAsItsReplacement() {
    var function = DirText.Parse("fn f(c: bool) -> i32 {\nentry: branch c, a(), b()\na():\n  x = add.i32 1, 2\n  jump b()\nb():\n  y = add.i32 3, 4\n  return y\n}");
    var x = function.InstructionsOf(new DirBlock(1))[0];
    var y = function.InstructionsOf(new DirBlock(2))[0];
    Assert.That(DirVerifier.Verify(function).IsValid, Is.True);
    function.ReplaceUses(y, x);
    Assert.That(Messages(DirVerifier.Verify(function)), Is.EqualTo(new[] { "PLY4101 DIR 'f': use of x in block b is not dominated by its definition" }));
  }

  [Test]
  public void ADiagnostic_CarriesTheLocationOfTheInstructionsOrigin() {
    var function = DirText.Parse("fn f(a: i64) -> i64 {\nentry:\n  x = add.i32 a, 1\n  y = add.i64 a, a\n  return y\n}");
    var x = function.InstructionsOf(function.Entry)[0];
    function.SetOrigins(x, [new SourceSpan(0, 12, 5, 12, 9)]);
    var diagnostic = DirVerifier.Verify(function).Diagnostics.Single();
    Assert.That((diagnostic.Line, diagnostic.Column), Is.EqualTo((12, 5)));
  }

  [Test]
  public void UnnamedValuesAndBlocks_AreNamedByNumber() {
    var function = new DirFunction("f", IrType.I32);
    var other = function.AddBlock();
    function.SetTerminator(function.Entry, new DirJump(DirEdge.To(other)));
    var x = function.Append(other, new DirBinary(IrBinaryOp.Add), IrType.I32, [function.Constant(IrType.I32, 1), function.Constant(IrType.I32, 2)]);
    var y = function.Append(other, new DirBinary(IrBinaryOp.Add), IrType.I32, [x, x]);
    function.SetTerminator(other, new DirReturn(y));
    function.SetTerminator(function.Entry, new DirJump(new DirEdge(other, [y])));
    Assert.That(Messages(DirVerifier.Verify(function)), Is.EqualTo(new[] {
      $"PLY4101 DIR 'f': use of {y} in block b0 is not dominated by its definition",
      "PLY4102 DIR 'f': edge 0 of block b0 to block b1 passes 1 argument, the target has 0 parameters"
    }));
  }

  [Test]
  public void EveryFunction_IsChecked() {
    var verification = DirVerifier.Verify([DirText.Parse("fn f() -> i32 {\nentry: return 1\n}"), DirText.Parse("fn g(a: i64) -> i32 {\nentry: return a\n}")]);
    Assert.That(verification.Diagnostics.Select(diagnostic => diagnostic.Message), Has.One.StartsWith("DIR 'g'"));
  }

  [Test]
  public void Arguments_AreChecked() {
    Assert.Throws<ArgumentNullException>(() => DirVerifier.Verify((DirFunction)null!));
    Assert.Throws<ArgumentNullException>(() => DirVerifier.Verify((IEnumerable<DirFunction>)null!));
    Assert.Throws<ArgumentException>(() => DirVerifier.Verify([null!]));
    Assert.Throws<ArgumentNullException>(() => new DirModuleContext(null!));
    Assert.Throws<ArgumentNullException>(() => DirModuleContext.Of((DirModule)null!));
    Assert.Throws<ArgumentNullException>(() => DirModuleContext.Of((IrModule)null!));
    Assert.Throws<ArgumentNullException>(() => new DirSignature(null!, IrType.Void));
    Assert.Throws<ArgumentNullException>(() => new DirVerifierRuleRegistry().Register(null!));
    Assert.Throws<ArgumentNullException>(() => new DirVerifierRuleRegistry().AddResolver(null!));
  }

  /// <summary>A rule that reports every instruction it is run on.</summary>
  private sealed class Reporting(string id) : IDirVerifierRule {

    public string Id => id;

    public List<DirRuleContext> Seen { get; } = [];

    public void Check(DirRuleContext context) {
      this.Seen.Add(context);
      context.ReportIllTyped($"rule {id}");
    }

  }

  private const string Divides = "fn f(a: i32) -> i32 {\nentry:\n  x = div.i32 a, 2\n  y = add.i32 x, 1\n  return y\n}";

  // Row 13: a rule registered runs on every instruction, one a resolver names on its operations, each once.
  [Test]
  public void ARegisteredRule_RunsOncePerInstruction() {
    var rule = new Reporting("every");
    var rules = new DirVerifierRuleRegistry().Register(rule).AddResolver(_ => rule);
    var messages = Messages(VerifyText(Divides, new DirModuleContext([], rules)));
    Assert.That(messages, Is.EqualTo(new[] { "PLY4100 DIR 'f' block entry instruction 0: rule every", "PLY4100 DIR 'f' block entry instruction 1: rule every" }));
    Assert.That(rule.Seen.Select(context => (context.Function.Name, context.Block, context.Index, context.Instruction.Operation)),
      Is.EqualTo(new[] { ("f", new DirBlock(0), 0, (DirOperation)new DirBinary(IrBinaryOp.Divide)), ("f", new DirBlock(0), 1, new DirBinary(IrBinaryOp.Add)) }));
    Assert.That(rule.Seen.Select(context => context.Module.Rules), Has.All.SameAs(rules));
    Assert.That(rules.Rules, Is.EqualTo(new[] { rule }));
  }

  [Test]
  public void AResolvedRule_RunsOnItsOperationOnly() {
    var rule = new Reporting("no-divide");
    var rules = new DirVerifierRuleRegistry().AddResolver(operation => operation is DirBinary { Op: IrBinaryOp.Divide } ? rule : null);
    Assert.That(Messages(VerifyText(Divides, new DirModuleContext([], rules))), Is.EqualTo(new[] { "PLY4100 DIR 'f' block entry instruction 0: rule no-divide" }));
  }

  [Test]
  public void ARuleMayReportAnyDiagnostic() {
    var rule = new Lambda("custom", context => context.Report(DataFlowDiagnostics.MalformedAt(context.Function.Name, "entry", "custom")));
    var rules = new DirVerifierRuleRegistry().Register(rule);
    Assert.That(Messages(VerifyText("fn f() -> i32 {\nentry:\n  x = add.i32 1, 2\n  return x\n}", new DirModuleContext([], rules))), Is.EqualTo(new[] { "PLY4104 DIR 'f' block entry: custom" }));
    Assert.Throws<ArgumentNullException>(() => VerifyText(Divides, new DirModuleContext([], new DirVerifierRuleRegistry().Register(new Lambda("null", context => context.Report(null!))))));
    Assert.Throws<ArgumentException>(() => VerifyText(Divides, new DirModuleContext([], new DirVerifierRuleRegistry().Register(new Lambda("empty", context => context.ReportIllTyped(""))))));
  }

  [Test]
  public void TwoRulesOfOneId_AreRefused()
    => Assert.Throws<ArgumentException>(() => new DirVerifierRuleRegistry().Register(new Reporting("a")).Register(new Reporting("a")));

  private sealed class Lambda(string id, Action<DirRuleContext> check) : IDirVerifierRule {

    public string Id => id;

    public void Check(DirRuleContext context) => check(context);

  }

  /// <summary>LLVM's inorder dominator tree, as the native oracle test reads it, against the tree of the same function.</summary>
  [Test]
  public void TheDominatorTreeLlvmPrints_IsReadAsImmediateDominators() {
    const string Printed = """
      DominatorTree for function: sum
      =============================--------------------------------
      Inorder Dominator Tree: DFSNumbers invalid: 0 slow queries.
        [1] %entry {4294967295,4294967295} [0]
          [2] %loop {4294967295,4294967295} [1]
            [3] %body {4294967295,4294967295} [2]
            [3] %exit {4294967295,4294967295} [2]
      Roots: %entry
      DominatorTree for function: nothing
      =============================--------------------------------
      Inorder Dominator Tree: DFSNumbers invalid: 0 slow queries.
        [1] %entry {4294967295,4294967295} [0]
      Roots: %entry
      """;
    var trees = DirVerifierFixtures.ParseDominatorTrees(Printed);
    Assert.That(trees["sum"], Is.EqualTo(DirVerifierFixtures.DominatorsOf(Module("valid", "sum").Functions[0])));
    Assert.That(trees["sum"]["exit"], Is.EqualTo("loop"));
    Assert.That(trees["nothing"], Is.EqualTo(new Dictionary<string, string> { ["entry"] = "" }));
  }

  /// <summary>The interpreter, which shares the tree form of an instruction with the verifier, still runs the loop.</summary>
  [Test]
  public void TheInterpreter_StillRunsTheTreeForm()
    => Assert.That(DirInterpreter.Run(Module("valid", "sum"), "sum", [10]), Is.EqualTo(45));

}
