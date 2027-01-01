using System;
using System.Collections.Generic;
using System.Linq;
using System.Numerics;
using System.Text.RegularExpressions;
using NUnit.Framework;
using Polypiler.Core.Backends.Go;
using Polypiler.Core.Backends.Go.Passes;
using Polypiler.Core.Frontends.JavaScript;
using Polypiler.Core.IR;
using Polypiler.Core.Optimize;
using Polypiler.Core.Optimize.Target;
using static Polypiler.Tests.Backends.Go.GoIr;

namespace Polypiler.Tests.Backends.Go;

/// <summary>The copies of exported methods (#3979), the public functions that call their copies (#3980), and the methods that are one operator (#3982).</summary>
public sealed partial class BigWordTests {

  private const string City = """
    class City {
      constructor() { /** @type {bigint} */ this._k = 0x9AE16A3B2F90404Fn; }
      /** @param {bigint} v @returns {bigint} */
      mask(v) { return v & M; }
      /** @param {bigint} a @param {bigint} b @returns {bigint} */
      mul(a, b) { return this.mask(a * b); }
      /** @param {bigint} v @returns {bigint} */
      mix(v) { const w = this.mask(v); return w ^ (w >> 47n); }
      /** @param {bigint} u @param {bigint} v @returns {bigint} */
      hash(u, v) { let a = this.mul(u ^ v, this._k); a = this.mix(a); return this.mul(this.mix(v ^ a), this._k); }
    }
    export function f(n) { const c = new City(); return c.hash(BigInt(n) * 0x9E3779B97F4A7C15F39Cn, BigInt(n) - 7n).toString() + c.mix(BigInt(n) - 3n).toString(); }
    """;

  private static IrFunction Named(IrModule module, string suffix) => module.Functions.Single(function => function.Name.EndsWith(suffix, StringComparison.Ordinal));

  private static string[] Copies(IrModule module) => [.. module.Functions.Where(function => function.Name.Contains("$words", StringComparison.Ordinal)).Select(function => function.Name.Split('$', '.')[^2])];

  private static int Operators(IrFunction function) => IrTree.Nodes(function.Body).Count(node => node is IrBinary { Type.IsBigInt: true });

  [Test]
  public void TheMethodsOfAHash_CallEachOtherWithWords() {
    var module = Script(Helpers + City);
    var printed = IrPrinter.Print(module);
    var words = Same(module);
    Assert.That(Copies(words), Is.EqualTo(new[] { "mix", "hash" }));
    Assert.That(Named(words, "hash$words") is { IsPublic: false } copy && copy.Parameters.Skip(1).All(parameter => parameter.Type == IrType.U64) && copy.ReturnType == IrType.U64, Is.True);
    Assert.That(words.Functions.Where(function => function.Name.Contains("$words", StringComparison.Ordinal)).Sum(Operators), Is.Zero);
    Assert.That(words.Types.OfType<IrClassType>().Single(type => type.Name == "City").Methods.Select(method => method.Name), Is.EqualTo(new[] { "mask", "mul", "mix", "mix$words", "hash", "hash$words" }));
    Assert.That(Text(module), Does.Contain("Mix(v *big.Int) *big.Int {").And.Contain("hashWords(u, v uint64) uint64 {").And.Contain("a := (u ^ v) * c.k\n").And.Not.Contain("maskWords").And.Not.Contain("mulWords"));
    Assert.That(IrPrinter.Print(module), Is.EqualTo(printed), "the module given stays as it is");
  }

  /// <summary>The body of a method that makes and gives numbers decides whether its copy does with words.</summary>
  [TestCase("const w = v & M; return w ^ (w >> 7n);", true)]
  [TestCase("const w = v & M; return w | 0xFFFFFFFFFFFFFFFFn;", true)]
  [TestCase("const w = v & M; return w | 0x10000000000000000n;", false)]
  [TestCase("const w = v & M; return w - 1n;", false)]
  [TestCase("const w = v * v; return (w >> 100n) & M;", false)]
  [TestCase("if ((v & 1n) === 0n) return 0n; return this.go((v & M) >> 1n) + 1n & M;", true)]
  public void AMethod_HasACopyWhereItTakesAndGivesWords(string body, bool isCopied) {
    var words = Same(Boxed($"constructor(n) {{ this._n = n; }} /** @param {{bigint}} v @returns {{bigint}} */ go(v) {{ {body} }}", "return (box.go(BigInt(n) * 0x9E3779B97F4A7C15F39Cn) >> 3n).toString();"));
    var copy = words.Functions.SingleOrDefault(function => function.Name.EndsWith("go$words", StringComparison.Ordinal));
    Assert.That(copy is not null && copy.Parameters[1].Type == IrType.U64 && copy.ReturnType == IrType.U64, Is.EqualTo(isCopied));
  }

  /// <summary>
  /// A class <c>Box</c> with a method <c>mix</c> of two statements, and <c>f</c>, which calls it on one with a number of any size and
  /// reads all of what it gives.
  /// </summary>
  /// <param name="kind">What is special about it.</param>
  private static IrModule Mixing(string kind) {
    static IrGenericOrigin Origin(IrType of) => new("G", ["T"], [of], []);
    var type = new IrClassType("Box") { Origin = kind == "generic class" ? Origin(IrType.I32) : null };
    var other = new IrStructType("Other");
    other.Define(kind == "named by a struct" ? [new("b", IrType.Object(type), false)] : [new("n", IrType.I32, false)]);
    var (self, v, w, box, n) = (L("self", IrType.Object(type)), L("v", IrType.BigInt), L("w", IrType.BigInt), L("box", IrType.Object(type)), L("n", IrType.I32));
    var isStatic = kind == "static";
    var contract = new IrInterfaceType("Mixes");
    var asked = new IrMethod("mix", "Mixes.mix", false) { Dispatch = IrDispatch.Abstract };
    contract.DefineMembers([asked], [], []);
    var mix = new IrMethod(kind == "unexported" ? "_mix" : "mix", "Box$mix", isStatic) {
      Dispatch = kind == "virtual" ? IrDispatch.Virtual : isStatic ? IrDispatch.Static : IrDispatch.Instance,
      Implements = kind == "interface" ? [asked] : [],
      IsSpecialisation = kind == "specialisation"
    };
    type.Define([]);
    type.Inherit(null, kind == "interface" ? [contract] : []);
    type.DefineMembers([new("Box$new")], [mix], [], []);
    var body = Function("Box$mix", IrType.BigInt, isStatic ? [v] : [self, v], new IrDeclare(w, Masked(R(v))), new IrReturn(Bin(IrBinaryOp.Xor, R(w), Bin(IrBinaryOp.ShiftRight, R(w), I(7)))))
      with { IsPublic = false, Origin = kind == "generic method" ? Origin(IrType.I32) : null };
    IrExpr target = kind == "null" ? new IrNull(IrType.Object(type)) : R(box);
    var call = new IrMethodCall(IrType.BigInt, mix, isStatic ? null : target, [Bin(IrBinaryOp.Multiply, Big(R(n)), new IrBigConst(-7))]) { Kind = kind == "virtual" ? IrMethodCallKind.Virtual : IrMethodCallKind.Direct };
    var f = Function("f", IrType.BigInt, [n], new IrDeclare(box, new IrNew(IrType.Object(type), type.Constructors[0], [])), new IrReturn(Bin(IrBinaryOp.ShiftRight, call, I(1))));
    return new("Words", [f, body, Own("Box$new", IrType.Void, [self])]) { Types = kind == "interface" ? [contract, type] : [type, other] };
  }

  [TestCase("none", true)]
  [TestCase("static", true)]
  [TestCase("unexported", false)]
  [TestCase("virtual", false)]
  [TestCase("interface", false)]
  [TestCase("specialisation", false)]
  [TestCase("generic class", false)]
  [TestCase("generic method", false)]
  [TestCase("named by a struct", false)]
  [TestCase("null", true)]
  public void AMethod_HasACopyWhereItsNameAloneSelectsIt(string kind, bool isCopied) {
    var module = Mixing(kind);
    // Those a program has with more around them are looked at alone.
    var words = kind is "interface" or "specialisation" or "named by a struct" || kind.StartsWith("generic", StringComparison.Ordinal) ? GoBigWords.Run(module) : Same(module);
    Assert.That(words.Functions.Any(function => function.Name == "Box$mix$words"), Is.EqualTo(isCopied));
    // One nobody else can call takes the words itself.
    Assert.That(words.Functions.Single(function => function.Name == "Box$mix").ReturnType, Is.EqualTo(kind == "unexported" ? IrType.U64 : IrType.BigInt));
  }

  [Test]
  public void AnArrayOfWords_GoesThroughTheCopies() {
    var words = Same(Boxed("""
      constructor(n) { this._n = n; }
      /** @param {bigint[]} w @param {bigint} v */ put(w, v) { w[0] = v & M; w[1] = (v * 3n) & M; }
      /** @param {bigint} v @returns {bigint[]} */ pair(v) { const w = [0n, 0n]; this.put(w, v); return w; }
      """, "const p = box.pair(BigInt(n) - 5n); return (p[0] >> 1n).toString() + p[1].toString();"));
    Assert.That(Copies(words), Is.EqualTo(new[] { "put", "pair" }));
    Assert.That(Named(words, "pair$words").ReturnType, Is.EqualTo(IrType.Array(IrType.U64)).Or.EqualTo(IrType.List(IrType.U64)));
    Assert.That(IrTree.Nodes(Named(words, "pair").Body).OfType<IrMethodCall>().Single().Method.Name, Is.EqualTo("put"), "the caller's array holds numbers of any size");
  }

  [Test]
  public void AMethodOfThatName_KeepsIt() {
    var module = Boxed("constructor(n) { this._n = n; } /** @param {bigint} v @returns {bigint} */ mix(v) { const w = v & M; return w ^ (w >> 7n); } /** @param {int32} k @returns {int32} */ mixWords(k) { return k + 1; }", "return (box.mix(BigInt(n) - 9n) >> 1n).toString() + box.mixWords(n);");
    Same(module);
    Assert.That(Text(module), Does.Contain(") MixWords(k ").And.Match(@"\) mixWords\w*\(v uint64\) uint64"));
  }

  // ---- A public function is a call of its copy ---------------------------------------------------

  /// <summary>A caller of the package gives any number: the public function calls its copy where that reads and gives words for all of them.</summary>
  [TestCase("const w = v & M; return w ^ (w >> 7n);", "", true)]
  [TestCase("const w = v * 3n; return (w + 1n) & M;", "", true)]
  [TestCase("const w = (v >> 56n) & 0xFFn; return w * 5n;", "", true)]
  [TestCase("const w = (v >> 57n) & 0xFFn; return w * 5n;", "", false)]
  [TestCase("const w = v >> 7n; return w ^ 5n;", "", false)]
  [TestCase("const w = v * 3n; return w + 1n;", "& M", false)]
  [TestCase("if (v > 9n) return 1n; return 2n;", "", false)]
  [TestCase("const w = 1000n / ((v & M) >> 1n); return w;", "", true)]
  [TestCase("const get = () => v; return get() & M;", "", false)]
  [TestCase("return (v ^ (v >> 7n) * 5n) & 0xFFFFn;", "", false)]
  public void APublicFunction_IsACallOfItsCopy(string body, string cut, bool isShort) {
    var module = Script(Helpers + $"/** @param {{bigint}} v @returns {{bigint}} */ export function g(v) {{ {body} }} export function f(n) {{ return (g(BigInt(n) & M) {cut}).toString() + (g(5n) {cut}).toString(); }}");
    var words = Same(module);
    var own = words.Functions.Single(function => function.Name == "g");
    Assert.That(own.Body.Statements is [IrReturn { Value: { } value }] && IrTree.Nodes(value).OfType<IrCall>().Any(call => call.Function == "g$words"), Is.EqualTo(isShort));
    Assert.That((own.Parameters[0].Type, own.ReturnType, own.IsPublic), Is.EqualTo((IrType.BigInt, module.Functions.Single(function => function.Name == "g").ReturnType, true)));
    foreach (var number in _given.Append((BigInteger)ulong.MaxValue + 6))
      Assert.That(Given(words, number), Is.EqualTo(Given(module, number)), $"g({number})");

    static string Given(IrModule module, BigInteger number) {
      try {
        return IrInterpreter.Call(module, "g", [number])!.ToString()!;
      } catch (Exception thrown) when (thrown is IrTrapException or IrException) {
        return thrown.Message;
      }
    }
  }

  /// <summary>One that keeps its body lets those it calls keep theirs: each is looked at with what the others came to.</summary>
  [Test]
  public void AFunctionThatNeedsItsBody_AsksTheOthersAgain() {
    var words = Same(Script(Helpers + """
      /** @param {bigint} v @returns {bigint} */
      function top(v) { const w = v >> 3n; return w ^ 1n; }
      /** @param {bigint} v @returns {bigint} */
      export function outer(v) { const w = top(v); return w & 0xFFn; }
      /** @param {bigint} v @returns {bigint} */
      export function low(v) { const w = v & M; return w ^ (w >> 9n); }
      export function f(n) { return outer(BigInt(n) & M).toString() + low(BigInt(n) - 9n).toString(); }
      """));
    Assert.That(words.Functions.Single(function => function.Name == "low").Body.Statements, Has.Count.EqualTo(1));
    Assert.That(words.Functions.Single(function => function.Name == "outer").Body.Statements, Has.Count.GreaterThan(1));
  }

  /// <summary>Of a function nothing else calls there is one body, its own; one that only calls itself is called by itself.</summary>
  [TestCase("const w = v & M; return w ^ (w >> 7n);", "1", 0)]
  [TestCase("const w = v & M; if (w < 5n) return w; return g(w >> 9n);", "1", 1)]
  [TestCase("const w = v & M; return w ^ (w >> 7n);", "[BigInt(n)].map(k => g(k))[0]", 0)]
  public void AFunctionNothingCallsDirectly_HasNoCopy(string body, string value, int copies) {
    var words = Same(Script(Helpers + $"/** @param {{bigint}} v @returns {{bigint}} */ export function g(v) {{ {body} }} export function f(n) {{ return ({value}).toString(); }}"));
    Assert.That(Copies(words), Has.Length.EqualTo(copies));
  }

  /// <summary>One that gives nothing calls its copy as a statement; one with a reference keeps its body.</summary>
  [TestCase(false)]
  [TestCase(true)]
  public void AFunctionThatGivesNothing_IsACallToo(bool isReference) {
    var (v, sum, by) = (L("v", IrType.BigInt), new IrGlobal("sum", IrType.U32, I(0) with { Type = IrType.U32 }), L("by", IrType.I32) with { Mode = IrLocalMode.Ref });
    var add = Function("add", IrType.Void, isReference ? [v, by] : [v],
      new IrGlobalAssign(sum, new IrConvert(IrType.U32, Bin(IrBinaryOp.Multiply, R(v), R(v)))), new IrGlobalAssign(sum, Bin(IrBinaryOp.Add, new IrGlobalRef(sum), new IrConvert(IrType.U32, R(v)))));
    var n = L("n", IrType.I32);
    var f = Function("f", IrType.U32, [n], new IrExprStmt(new IrCall("add", IrType.Void, isReference ? [Big(R(n)), new IrRef(R(n))] : [Big(R(n))])), new IrReturn(new IrGlobalRef(sum)));
    var words = Same(new IrModule("Words", [f, add]) { Globals = [sum] });
    Assert.That(words.Functions.Single(function => function.Name == "add").Body.Statements, Has.Count.EqualTo(isReference ? 2 : 1));
  }

  // ---- A method that is one operator ------------------------------------------------------------

  /// <summary>The members of the class, the call in its method <c>go</c>, and whether that stays a call.</summary>
  [TestCase("mask(v) { return v & M; }", "this.mask(v + 1n)", false)]
  [TestCase("static mask(v) { return v & M; }", "Box.mask(v + 1n)", false)]
  [TestCase("mask(v) { return this.low(v); } /** @param {bigint} v @returns {bigint} */ low(v) { return v & M; }", "this.mask(v + 1n)", false)]
  [TestCase("mask(v) { return v * 3n & M; }", "this.mask(v + 1n)", false)]
  [TestCase("mask(v) { return (v * 3n + 1n) & M; }", "this.mask(v + 1n)", true)]
  [TestCase("mask(v) { return (v ^ this._key) & M; }", "this.mask(v + 1n)", true)]
  [TestCase("mask(v) { return v & M; }", "other.mask(v + 1n)", true)]
  [TestCase("mask(v) { return v * v & M; }", "this.mask(this.draw(v))", true)]
  [TestCase("mask(v) { return v * v & M; }", "this.mask(v)", false)]
  public void AMethodThatIsOneOperator_IsWrittenWhereItIsCalled(string method, string call, bool isCall) {
    var words = Same(Boxed("""
      constructor(n) { /** @type {bigint} */ this._key = 5n; this._count = 0; }
      /** @param {bigint} v @returns {bigint} */ draw(v) { this._count++; if (this._count > 3) throw new Error('drawn'); return (v * 7n) & M; }
      /** @param {Box} other @param {bigint} v @returns {bigint} */ go(other, v) { const w = CALL; return w ^ (w >> 9n); }
      /** @param {bigint} v @returns {bigint} */
      """.Replace("CALL", call, StringComparison.Ordinal) + method, "const p = new Box(1); return box.go(p, BigInt(n) * 0x9E3779B97F4A7C15F39Cn).toString() + box.go(p, 3n).toString() + (n > 60 ? box.go(p, 3n).toString() + box.go(p, 3n).toString() : '');"));
    Assert.That(IrTree.Nodes(Named(words, "go$words").Body).OfType<IrMethodCall>().Count(made => made.Method.Name.StartsWith("mask", StringComparison.Ordinal)), Is.EqualTo(isCall ? 1 : 0));
    Assert.That(Copies(words), isCall ? Does.Contain("mask") : Does.Not.Contain("mask"), "a copy nothing calls is not written");
  }

  /// <summary>A copy that only the first value of a global calls is there, although no function changes.</summary>
  [Test]
  public void ACopyTheFirstValueOfAGlobalCalls_IsWritten() {
    var (v, n) = (L("v", IrType.BigInt), L("n", IrType.I32));
    var global = new IrGlobal("first", IrType.BigInt, new IrCall("same", IrType.BigInt, [new IrBigConst(5)]));
    var same = Function("same", IrType.BigInt, [v], new IrReturn(R(v)));
    var f = Function("f", IrType.BigInt, [n], new IrReturn(Bin(IrBinaryOp.Multiply, Big(R(n)), new IrBigConst(BigInteger.Pow(3, 70)))));
    var module = new IrModule("Words", [f, same]) { Globals = [global] };
    var words = GoBigWords.Run(module);
    Assert.That(IrVerifier.Verify(words), Is.Empty);
    Assert.That(IrInterpreter.Call(words, "f", [5]), Is.EqualTo(IrInterpreter.Call(module, "f", [5])));
  }

  /// <summary>A method of integers stays a call: Go's compiler writes it in place, and the reader sees its name.</summary>
  [Test]
  public void AMethodOfIntegers_StaysACall()
    => Assert.That(Text(Boxed("constructor(n) { this._n = n; } /** @param {int32} v @returns {int32} */ twice(v) { return (v * 2) | 0; } /** @param {int32} v @returns {int32} */ go(v) { return this.twice(v) ^ 5; }", "return (BigInt(box.go(n | 0)) * 3n).toString();")), Does.Contain("b.Twice(v)"));

  /// <summary>One that is not exported would be left without a call, and another part of the optimizer decides about it all.</summary>
  [Test]
  public void AMethodThatIsNotExported_StaysACall_AndO0006IsTheSwitch() {
    var module = Boxed("constructor(n) { this._n = n; } /** @param {bigint} v @returns {bigint} */ _mask(v) { return v & M; } /** @param {bigint} v @returns {bigint} */ go(v) { const w = this._mask(v + 1n); return w ^ (w >> 9n); }", "return box.go(BigInt(n)).toString();");
    Assert.That(IrTree.Nodes(Named(Same(module), "go$words").Body).OfType<IrMethodCall>().Count(), Is.EqualTo(1));
    Assert.That(Text(Script(Helpers + City), new TargetPassOptions { Disabled = new HashSet<string> { "O0006" } }), Does.Contain("maskWords("));
    Assert.That(Text(Script(Helpers + City), new TargetPassOptions { Disabled = new HashSet<string> { "O0062" } }), Does.Not.Contain("Words("));
    Assert.That(Text(Script(Helpers + City), new TargetPassOptions { Level = OptimizationLevel.None }), Does.Not.Contain("Words("));
    var once = GoBigWords.Run(GoOperatorCalls.RunOfAnySize(Script(Helpers + City)));
    Assert.That(IrPrinter.Print(GoBigWords.Run(GoOperatorCalls.RunOfAnySize(once))), Is.EqualTo(IrPrinter.Print(once)));
  }

  // ---- Programs drawn at random -----------------------------------------------------------------

  private static readonly BigInteger[] _given = [0, 1, -1, 77, long.MinValue, ulong.MaxValue, (BigInteger)ulong.MaxValue + 1, BigInteger.Pow(-3, 90), BigInteger.Pow(7, 61)];

  /// <summary>Programs whose helpers are exported methods, or public functions any number is given to, give what they gave before.</summary>
  [TestCase(0, 8)]
  [TestCase(8, 40, Category = "Slow")]
  [TestCase(40, 75, Category = "Slow")]
  [TestCase(75, 110, Category = "Slow")]
  [TestCase(110, 145, Category = "Slow")]
  public void DrawnPrograms_KeepTheValuesOfTheirMethods(int first, int end) {
    var (copies, calls) = (0, 0);
    for (var round = first; round < end; ++round) {
      if (JavaScriptFrontend.Import("Words.mjs", new Drawn(new Random(round)).Methods()).Module is { } methods)
        copies += Copies(Same(methods)).Length;
      if (JavaScriptFrontend.Import("Words.mjs", new Drawn(new Random(round)).Public()).Module is not { } module)
        continue;

      var words = Same(module);
      calls += words.Functions.Count(function => function is { IsPublic: true, Body.Statements: [IrReturn { Value: IrCall { Function: var called } }] } && called == function.Name + "$words");
      foreach (var name in new[] { "pick", "low" })
        foreach (var (a, b) in _given.Zip(_given.Reverse()))
          Assert.That(IrInterpreter.Call(words, name, [a, b], 2_000_000), Is.EqualTo(IrInterpreter.Call(module, name, [a, b], 2_000_000)), $"{round}: {name}({a}, {b})");
    }

    Assert.That(copies, Is.GreaterThan(end - first), "the programs have too few copies of methods");
    Assert.That(calls, Is.GreaterThan((end - first) / 20), "too few public functions call their copies");
  }

  private sealed partial class Drawn {

    /// <summary>A program whose helpers are public functions.</summary>
    public string Public() => this.Module().Replace("function pick", "export function pick", StringComparison.Ordinal).Replace("function low", "export function low", StringComparison.Ordinal);

    /// <summary>A program whose functions are the exported methods of a class.</summary>
    public string Methods() {
      var members = Regex.Replace(Regex.Replace(Helpers[Helpers.IndexOf("/**", StringComparison.Ordinal)..] + this.Functions(), @"\b(xor|shr|rotr|rotl|pick|low)\(", "this.$1("), @"function this\.", "");
      return "const M = 0xFFFFFFFFFFFFFFFFn;\nclass Tools {\nconstructor() { this.n = 0; }\n" + members + Regex.Replace($$"""
        /** @param {int32} n */
        run(n) {
          let x = BigInt(n), y = {{this.Constant()}}, z = {{this.Constant()}};
          const w = [1n, 2n, {{this.Constant()}}, 4n];
          {{this.Block(3)}}
          return x.toString() + ' ' + y.toString() + ' ' + (z & M).toString() + ' ' + w[0].toString() + ' ' + w[2].toString();
        }
        """, @"\b(xor|rotr|rotl|pick|low)\(", "this.$1(") + "\n}\n/** @param {int32} n */\nexport function f(n) { return new Tools().run(n); }\n";
    }

  }

}
