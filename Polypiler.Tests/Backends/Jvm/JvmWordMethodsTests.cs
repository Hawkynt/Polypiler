using System;
using System.Collections.Generic;
using System.Globalization;
using System.Linq;
using System.Numerics;
using NUnit.Framework;
using Polypiler.Cli;
using Polypiler.Core.Backends.Jvm;
using Polypiler.Core.IR;
using static Polypiler.Tests.Backends.Jvm.JvmTestRunner;
using static Polypiler.Tests.Backends.Jvm.JvmWordsTests;

namespace Polypiler.Tests.Backends.Jvm;

/// <summary>
/// The copies on <c>long</c> of methods, for the calls a class makes on its own object and those of static methods. The
/// oracles are the interpreter on the module before the pass, <c>ulong</c> of .NET, and java.
/// </summary>
[TestFixture]
public sealed class JvmWordMethodsTests {

  /// <summary>A keyed hash as SipHash is written: the state is an array of a method, which its rounds get.</summary>
  private const string Hash = """
    const M = 0xFFFFFFFFFFFFFFFFn;
    export class Hash {
      constructor() { this.rounds = 0; }
      /** @param {bigint} v @param {number} n @returns {bigint} */
      rotl(v, n) { let word = v; word = ((word << BigInt(n)) | (word >> BigInt(64 - n))) & M; return word; }
      /** @param {bigint[]} v @param {bigint} m */
      absorb(v, m) {
        this.rounds++;
        v[0] = (v[0] + (v[1] ^ m)) & M;
        v[1] = this.rotl(v[1], 13) ^ v[0];
      }
      /** @param {number} n @returns {bigint} */
      hash(n) {
        const v = [0x736f6d6570736575n, 0x646f72616e646f6dn];
        for (let i = 0; i < 6; i++) this.absorb(v, BigInt(n + i));
        return v[0] ^ v[1];
      }
    }
    export function f(n) { const hash = new Hash(); return hash.hash(n).toString() + "," + hash.rounds; }
    """;

  private static string[] Copies(IrModule module) => [.. module.Functions.Select(function => function.Name).Where(name => name.Contains("$word", StringComparison.Ordinal))];

  private static IEnumerable<IrExpr> Nodes(IrModule module, string function) => IrTree.Nodes(module.Functions.Single(candidate => candidate.Name == function).Body);

  /// <summary>Test design 1 and 2: java against the same steps in <c>ulong</c>, and what others give the methods.</summary>
  [TestCaseSource(typeof(JvmProfile), nameof(JvmProfile.Names))]
  public void AHashOfMethods_IsComputedOnWords(string profile) {
    static string Expected(int n) {
      var (a, b) = (0x736f6d6570736575UL, 0x646f72616e646f6dUL);
      for (var i = 0; i < 6; ++i) {
        a = unchecked(a + (b ^ (ulong)(n + i)));
        b = BitOperations.RotateLeft(b, 13) ^ a;
      }

      return (a ^ b).ToString(CultureInfo.InvariantCulture) + ",6";
    }

    var target = JvmProfile.Parse(profile);
    var module = Script(Hash);
    var words = Same(module);
    Assert.That(Copies(words), Is.EquivalentTo(new[] { "absorb$word", "hash$word", "rotl$word" }));
    Assert.That(Of(words, IrType.U64), Is.SupersetOf(new[] { "absorb$word.m", "rotl$word", "rotl$word.v" }));
    Assert.That(Nodes(words, "absorb$word").Any(node => node.Type.IsBigInt), Is.False);

    // A caller finds the methods with their signatures, and may give them numbers that are no words.
    Assert.That(RunHarness(JvmEmitter.Emit(JvmEmitter.Legalize(module, () => PrecomputedImplementations.Module, target), target), """
      import java.math.BigInteger;
      public class Harness {
        public static void main(String[] args) {
          for (int n = 0; n < 50; n++) System.out.println(Words.f(n));
          System.out.println(new Hash().rotl(BigInteger.ONE.shiftLeft(64), 1));
        }
      }
      """).Split('\n'), Is.EqualTo(Enumerable.Range(0, 50).Select(Expected).Append("2")));
  }

  private const string Step = "/** @param {bigint} v @returns {bigint} */ step(v) { let word = v; this.count++; word = (word ^ (word >> 9n)) * 5n & M; return word; }";

  private const string Run = "/** @param {number} n @returns {bigint} */ run(n) { return this.step(BigInt(n) & M); }";

  private const string Mixed = "const mixer = new Mixer(); return mixer.run(n).toString() + mixer.count;";

  /// <summary>Test design 3 to 9: which methods have a copy, and that each keeps the values and exceptions of the interpreter.</summary>
  [TestCase(Step + Run, "", Mixed, "step$word", TestName = "AMethod_CalledOnItsOwnObject")]
  [TestCase(Step, "", "const mixer = new Mixer(); return mixer.step(BigInt(n)).toString() + mixer.count;", "", TestName = "AMethod_CalledOnAnotherObject")]
  [TestCase(Step, "", "const mixer = new Mixer(); return mixer.step(BigInt(n) & M).toString() + mixer.count;", "step$word", TestName = "AMethod_CalledOnAnObjectTheCallerMade")]
  [TestCase(Step + Run, "class Other extends Mixer { constructor() { super(); } /** @param {bigint} v @returns {bigint} */ step(v) { return v + 1n; } }", "const mixer = new Mixer(), other = new Other(); return mixer.run(n).toString() + other.run(n) + mixer.count + other.count;", "", TestName = "AMethod_ThatIsOverridden")]
  [TestCase(Step + Run, "class Other extends Mixer { constructor() { super(); } /** @param {bigint} v @returns {bigint} */ step(v) { let word = super.step(v & M); word = word ^ 3n; return word & M; } /** @param {number} n @returns {bigint} */ twice(n) { return this.step(BigInt(n) & M); } }", "const mixer = new Other(); return mixer.run(n).toString() + mixer.twice(n) + mixer.count;", "", TestName = "AMethod_ThatCallsTheOneItOverrides")]
  [TestCase("/** @param {bigint} v @returns {bigint} */ static mix(v) { let word = v; word = (word ^ (word >> 9n)) * 5n & M; return word; }", "", "return Mixer.mix(BigInt(n) & M).toString();", "mix$word", TestName = "AStaticMethod")]
  [TestCase("/** @param {bigint} v @param {number} n @returns {bigint} */ again(v, n) { return n > 0 ? this.again((v * 3n + 1n) & M, n - 1) : v; } /** @param {number} n @returns {bigint} */ run(n) { return this.again(BigInt(n) & M, 5); }", "", Mixed, "again$word", TestName = "AMethod_ThatCallsItself")]
  [TestCase("/** @param {bigint} v @returns {bigint} */ step(v) { if (v > 5n) throw new Error('large'); return (v * 3n) & M; }" + Run, "", "try { " + Mixed + " } catch (e) { return e.message; }", "step$word", TestName = "AMethod_ThatThrows")]
  [TestCase("/** @param {bigint} v @returns {bigint} */ step(v) { let half = v; half = half >> 64n; return half - 1n; } /** @param {number} n @returns {bigint} */ run(n) { return this.step(BigInt(n) << 70n); }", "", Mixed, "", TestName = "AMethod_ThatNeedsWholeNumbers")]
  [TestCase(Step + "/** @param {number} n @returns {bigint} */ run(n) { let sum = 0n; [1, 2, n].forEach(x => { sum = (sum + this.step(BigInt(x) & M)) & M; }); return sum; }", "", Mixed, "step$word", TestName = "AMethod_CalledInAClosure")]
  [TestCase(Step + Run, "class Second { constructor() { this.count = 0; } " + Step + Run + " }", "const mixer = new Mixer(), second = new Second(); return mixer.run(n).toString() + second.run(n + 1) + mixer.count + second.count;", "step$word step$word$", TestName = "TwoMethods_OfOneName")]
  [TestCase(Step + "/** @param {number} n @returns {number} */ run(n) { return n + 1; }", "", Mixed, "", TestName = "AMethod_NobodyCalls")]
  public void AMethod_HasACopyWhereItIsGivenWords(string methods, string classes, string body, string copies) {
    var words = Same(Script($"const M = 0xFFFFFFFFFFFFFFFFn;\nclass Mixer {{ constructor() {{ this.count = 0; }} {methods} }}\n{classes}\nexport function f(n) {{ {body} }}"));
    Assert.That(Copies(words), Is.EquivalentTo(copies.Split(' ', StringSplitOptions.RemoveEmptyEntries)));
  }

  /// <summary>Test design 5 to 7 on java: the copies of methods of every kind pass its verifier and give the value of the interpreter.</summary>
  [Test]
  public void CopiesOfEveryKindOfMethod_RunOnJava() {
    var module = Script("const M = 0xFFFFFFFFFFFFFFFFn;\nexport class Mixer { constructor() { this.count = 0; this.start = Number(this.step(77n) & 0xFFFFn); }\n" + Step + """
      /** @param {bigint} v @returns {bigint} */
      static mix(v) { let word = v; word = (word ^ (word >> 7n)) * 9n & M; return word; }
      /** @param {bigint} v @returns {bigint} */
      #hidden(v) { let word = v; this.count += 2; word = (word ^ (word >> 5n)) * 7n & M; return word; }
      /** @param {bigint} v */
      strict(v) { if (v > 1000n) throw new Error("large"); this.count += 100; }
      /** @param {number} n @returns {bigint} */
      run(n) {
        let sum = Mixer.mix(BigInt(n) & M);
        [1, 2, n].forEach(x => { sum = (sum + this.step(BigInt(x) & M)) & M; });
        sum = sum ^ this.#hidden(BigInt(n + 3) & M);
        try { this.strict(BigInt(n * 50) & M); } catch (e) { this.count += 1000; }
        return sum;
      }
    }
    export function f(n) { const mixer = new Mixer(); return mixer.run(n).toString() + "," + mixer.count + "," + mixer.start; }
    """);
    Assert.That(Copies(Same(module)), Is.EquivalentTo(new[] { "step$word", "mix$word", "_hidden$word", "strict$word" }));
    Assert.That(RunHarness(JvmEmitter.Emit(JvmEmitter.Legalize(module, () => PrecomputedImplementations.Module)), """
      public class Harness { public static void main(String[] args) { for (int n = 0; n < 40; n++) System.out.println(Words.f(n)); } }
      """).Split('\n'), Is.EqualTo(Enumerable.Range(0, 40).Select(n => Called(module, "f", (double)n))));
  }

  /// <summary>Test design 9: a copy that saves nothing goes, and its call is the one of the method again.</summary>
  [TestCase("", "this")]
  [TestCase("static", "Sum")]
  public void ACopyOfAMethodThatSavesNothing_IsDropped(string modifier, string target) {
    var words = Same(Script($$"""
      class Sum {
        constructor() { this.count = 1; }
        /** @param {bigint} v @returns {bigint} */
        {{modifier}} wide(v) { let sum = v; sum = sum * sum * sum; return sum; }
        /** @param {number} n @returns {bigint} */
        run(n) { return {{target}}.wide(BigInt(n) << 70n) + BigInt(this.count); }
      }
      export function f(n) { const sum = new Sum(); return sum.run(n).toString(); }
      """));
    Assert.That(Copies(words), Is.Empty);
    var call = words.Functions.SelectMany(function => IrTree.Nodes(function.Body)).OfType<IrMethodCall>().Single(call => call.Method.Name == "wide");
    Assert.That(call.Target is null, Is.EqualTo(call.Method.IsStatic).And.EqualTo(modifier.Length > 0));
  }

  /// <summary>#3559, test design 1 and 2: a number that is cut where a function gives it stays cut, also when a copy elsewhere is dropped.</summary>
  [TestCase("function")]
  [TestCase("method")]
  public void ACutOfWhatACallGives_StaysWhenACopyIsDropped(string kind) {
    var (v, z, n) = (L("v", IrType.BigInt), L("z", IrType.BigInt), L("n", IrType.I32));
    IrFunction Wide(string name) => Function(name, IrType.BigInt, [v], [new IrDeclare(z, Bin(IrBinaryOp.Multiply, R(v), R(v))), new IrReturn(Bin(IrBinaryOp.Multiply, R(z), R(z)))]);
    IrExpr Given() => Bin(IrBinaryOp.ShiftLeft, new IrConvert(IrType.BigInt, R(n)), new IrConst(IrType.I32, 70));
    // "wide" is only called with numbers over 64 bits, so its copy goes; what "far" gives is cut to a word.
    IrExpr cut = new IrConvert(IrType.BigInt, new IrConvert(IrType.U64, new IrCall(kind == "function" ? "wide" : "far", IrType.BigInt, [Bin(IrBinaryOp.Add, Given(), new IrBigConst(3))]), IrConversion.Wrap));
    var words = Same(new IrModule("Words", [Wide("wide"), Wide("far"), Function("f", IrType.BigInt, [n], [new IrReturn(Bin(IrBinaryOp.Add, cut, new IrCall("wide", IrType.BigInt, [Given()])))])]));
    Assert.That(Copies(words), Is.Empty);
  }

}
