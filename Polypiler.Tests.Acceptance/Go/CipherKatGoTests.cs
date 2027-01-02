using System;
using System.Collections.Generic;
using System.IO;
using System.Linq;
using NUnit.Framework;
using Polypiler.Prototype.Testing;
using Polypiler.Tests.Acceptance.Infra;
using Polypiler.Tooling.Cipher;
using Polypiler.Tooling.Toolchains;

namespace Polypiler.Tests.Acceptance.Go;

/// <summary>
/// The Go target of <c>polypiler-tooling cipher kat</c> (#2885) on the pinned go, beside the scenarios
/// of <c>tests/features/infra/infra-cipher-kat-go.feature</c>: every recorded kind of value reaches the
/// stand-in translation of <c>tests/fixtures/infra/cipher-mini/go</c> as the type it declares, or is
/// refused; results that are no bytes, or too many or too few; and a package that ends its test
/// program, before a vector ran and in the middle of them.
/// </summary>
[TestFixture, Layer("go")]
[Category("Acceptance"), Category("EndToEnd")]
public sealed class CipherKatGoTests {

  /// <summary>The fixture: a file of the shape of Cipher's, its golden files and its stand-in translations.</summary>
  internal static readonly string Mini = Path.Combine(PrototypeFixture.RepositoryRoot, "tests", "fixtures", "infra", "cipher-mini");

  private string _work = "";

  [SetUp]
  public void CreateWork() => this._work = Directory.CreateTempSubdirectory("polypiler-cipher-kat-go-").FullName;

  [TearDown]
  public void DeleteWork() => Directory.Delete(this._work, true);

  /// <summary>Polypiler for the translation, which writes the stand-in package, perhaps changed; go as it is.</summary>
  internal sealed class StandIn(Action<string>? change = null) : IProcessRunner {

    private readonly ProcessRunner _real = new();

    public ProcessResult Run(IReadOnlyList<string> argv, TimeSpan timeout) {
      if (!argv.Contains("translate"))
        return this._real.Run(argv, timeout);

      var output = argv[argv.ToList().IndexOf("--output") + 1];
      Directory.CreateDirectory(output);
      foreach (var file in Directory.EnumerateFiles(Path.Combine(Mini, "go")))
        File.Copy(file, Path.Combine(output, Path.GetFileName(file)));
      change?.Invoke(output);
      return new(0, "", "", false);
    }

  }

  private KatTargetResult Check(string goldens, Action<string>? change = null)
    => new KatHarness(new StandIn(change), ["polypiler"], Mini, Path.Combine(Mini, goldens), this._work).Check("checksum/xorsum.js", [KatTarget.Go]).Targets[0];

  /// <summary>Changes a text of the stand-in, which must hold it.</summary>
  private static Action<string> Replacing(string text, string by) => output => {
    var file = Path.Combine(output, "xorsum.go");
    var source = File.ReadAllText(file).ReplaceLineEndings("\n");
    Assert.That(source, Does.Contain(text));
    File.WriteAllText(file, source.Replace(text, by, StringComparison.Ordinal));
  };

  /// <summary>
  /// The stand-in in the form the Go backend gives classes (#3025): the instance is known as the struct of
  /// a base class two levels up, embedded in it first, and <c>Object</c> of the root gives it back.
  /// </summary>
  internal static void Embedding(string output) {
    Replacing("type instanceBase struct {\n\tInput []uint8\n}", "type Root struct {\n\tself  any\n\tInput []uint8\n}\n\nfunc (this *Root) Object() any {\n\treturn this.self\n}\n\ntype InstanceBase struct {\n\tRoot\n}")(output);
    Replacing("func (this *instanceBase)", "func (this *Root)")(output);
    Replacing("\tinstanceBase\n", "\tInstanceBase\n")(output);
    Replacing("CreateInstance(isInverse bool) Instance", "CreateInstance(isInverse bool) *InstanceBase")(output);
    Replacing("return &XorSumInstance{Seed: this.Seed}", "instance := &XorSumInstance{Seed: this.Seed}\n\tinstance.self = instance\n\treturn &instance.InstanceBase")(output);
    Replacing("TakeCipher(cipher *XorSumInstance) {\n\tthis.Key ^= cipher.Key", "TakeCipher(cipher *Root) {\n\tthis.Key ^= cipher.self.(*XorSumInstance).Key")(output);
  }

  [TestCase(false)]
  [TestCase(true)]
  [RequiresToolchain("go")]
  public void RecordedValues_ReachTheTranslationAsTheTypeItDeclares_OrAreRefused(bool embedding) {
    var result = this.Check("go-values", embedding ? Embedding : null);
    Assert.That(result.Failures, Is.EqualTo(new[] {
      "XorSum-0 #10: the number 256 is given where the translation takes uint8",
      "XorSum-0 #11: the number -1 is given where the translation takes uint8",
      "XorSum-0 #12: the number 256 is given where the translation takes uint8",
      "XorSum-0 #13: the number 1.5 is given where the translation takes int32",
      "XorSum-0 #14: the number +Inf is given where the translation takes int32",
      "XorSum-0 #15: the number 1 is given where the translation takes bool",
      "XorSum-0 #16: a recorded value of the kind 'null' cannot be given as int32",
      "XorSum-0 #17: a sequence of 3 elements is given where the translation takes [2]uint8",
      "XorSum-0 #18: a recorded value of the kind 'symbol' cannot be given as int32",
      "XorSum-0 #19: a recorded value of the kind 'symbol' cannot be given as interface {}",
      "XorSum-0 #20: a recorded value of the kind 'number' cannot be given as error",
      "XorSum-0 #21: a recorded value of the kind 'bigint' cannot be given as error",
      "XorSum-0 #22: the translation of XorSumInstance has no method 'setKey' of 2 arguments",
      "XorSum-0 #23: the translation of XorSumInstance has no property 'hidden' to set",
      "XorSum-0 #24: refuse threw refused",
      "XorSum-0 #25: the translation registers no algorithm named 'Nope'",
      "XorSum-0 #26: the instance of XorSum-0, a XorSumInstance, cannot be given as *xorsum.XorSum",
      "XorSum-99 #1: CreateInstance gave no instance"
    }));
    Assert.That((result.Stage, result.Passed), Is.EqualTo((KatStage.Ran, 10)));
  }

  /// <summary>
  /// A property is set by its accessor, also by one that gave way to a method of the program, never by that
  /// method (#3063): <c>SetTurns</c> beside the field <c>Turns</c>, <c>SetMask</c> beside <c>SetMaskProperty</c>.
  /// </summary>
  [Test]
  [RequiresToolchain("go")]
  public void AMethodNamedAsASetter_IsNotTakenForTheProperty() {
    const string wrong = " {\n\tpanic(\"a method was called for a property\")\n}\n";
    var expected = this.Check("go-values");
    Directory.Delete(this._work, true);
    var result = this.Check("go-values", output => {
      Replacing(") SetMask(", ") SetMaskProperty(")(output);
      File.WriteAllText(Path.Combine(output, "methods.go"), "package xorsum\n\nfunc (this *XorSumInstance) SetTurns(turns float64)" + wrong + "\nfunc (this *XorSumInstance) SetMask(mask []uint8)" + wrong
        + "\nfunc (this *XorSumInstance) SetWidthProperty()" + wrong);
    });
    Assert.That((result.Stage, result.Passed), Is.EqualTo((KatStage.Ran, expected.Passed)), result.Reason);
    Assert.That(result.Failures, Is.EqualTo(expected.Failures));
  }

  private const string NumberSetter = ") SetScaleNumber(scale float64) {\n\tthis.Key = int32(scale) - 1\n}";

  /// <summary>
  /// A Number goes to the method a setter of a BigInt has for it, any other kind to the setter, its refusal
  /// included; a method of that name beside another setter, or with other parameters, is one of the program (#5003).
  /// </summary>
  [TestCase("number", "17", ") SetScale(scale *big.Int)", NumberSetter, null)]
  [TestCase("number", "17", ") SetScaleProperty(scale *big.Int)", NumberSetter, null)]
  [TestCase("bigint", "\"16\"", ") SetScale(scale *big.Int)", NumberSetter, null)]
  [TestCase("number", "16", ") SetScale(scale int32)", NumberSetter, null)]
  [TestCase("bool", "true", ") SetScale(scale *big.Int)", NumberSetter, "XorSum-0 #2: a recorded value of the kind 'bool' cannot be given as big.Int")]
  [TestCase("number", "17", ") SetScale(scale *big.Int)", ") ScaleNumber() {\n}", "XorSum-0 #2: the number 17 is given where the translation takes big.Int")]
  [TestCase("number", "17", ") SetScale(scale *big.Int)", ") SetScaleNumber(scale int32) {\n}", "XorSum-0 #2: the number 17 is given where the translation takes big.Int")]
  [TestCase("number", "17", ") SetScale(scale *big.Int)", ") SetScaleNumber(scale float64, round bool) {\n}", "XorSum-0 #2: the number 17 is given where the translation takes big.Int")]
  [RequiresToolchain("go")]
  public void ANumber_GoesToTheMethodASetterOfABigIntHasForIt(string kind, string value, string setter, string beside, string? failure) {
    const string called = """{"call":"setKey","args":[{"t":"number","v":16}]}""";
    var goldens = Path.Combine(this._work, "goldens");
    Directory.CreateDirectory(Path.Combine(goldens, "checksum"));
    var golden = File.ReadAllText(Path.Combine(Mini, "goldens", "checksum", "xorsum.kat.json"));
    Assert.That(golden, Does.Contain(called));
    File.WriteAllText(Path.Combine(goldens, "checksum", "xorsum.kat.json"), golden.Replace(called, $"{{\"set\":\"scale\",\"value\":{{\"t\":\"{kind}\",\"v\":{value}}}}}", StringComparison.Ordinal));
    var big = setter.Contains("big.Int", StringComparison.Ordinal);
    var result = this.Check(goldens, output => File.WriteAllText(Path.Combine(output, "scale.go"),
      $"package xorsum\n{(big ? "\nimport \"math/big\"\n" : "")}\nfunc (this *XorSumInstance{setter} {{\n\tthis.Key = int32(scale{(big ? ".Int64()" : "")})\n}}\n\nfunc (this *XorSumInstance{beside}\n"));
    Assert.That((result.Stage, result.Failures), Is.EqualTo((KatStage.Ran, failure is null ? new List<string>() : [failure])), result.Reason);
  }

  private const string ByteResult = "return []uint8{uint8(sum)}";

  /// <summary>What a result may be, and how one that is no answer fails.</summary>
  [TestCase("[]uint8", "return nil", "first differing byte at 0: expected 1 bytes, got 0")]
  [TestCase("[]uint8", "return []uint8{uint8(sum), 0}", "first differing byte at 1: expected 1 bytes, got 2")]
  [TestCase("*[]uint8", "return nil", "Result gave nothing, not a sequence of bytes")]
  [TestCase("*[]float64", "return &[]float64{float64(sum)}", null)]
  [TestCase("[1]int32", "return [1]int32{sum}", null)]
  [TestCase("any", "return []any{sum}", null)]
  [TestCase("any", "return []any{nil}", "Result gave nothing at 0, which is no byte")]
  [TestCase("any", "return sum", "Result gave int32, not a sequence of bytes")]
  [TestCase("[]string", "return []string{\"a\"}", "Result gave string at 0, which is no byte")]
  [TestCase("[]int32", "return []int32{sum + 256}", "Result gave * at 0, which is no byte")]
  [TestCase("[]float64", "return []float64{0.5}", "Result gave 0.5 at 0, which is no byte")]
  [TestCase("[]float64", "return []float64{math.NaN()}", "Result gave NaN at 0, which is no byte")]
  [RequiresToolchain("go")]
  public void Result_IsASequenceOfBytes_OrFails(string type, string body, string? failure) {
    var result = this.Check("goldens", output => {
      Replacing("Result() []uint8", $"Result() {type}")(output);
      Replacing(ByteResult, body)(output);
    });
    Assert.That(result.Stage, Is.EqualTo(KatStage.Ran), result.Reason);
    if (failure is null) {
      Assert.That((result.Passed, result.Failures), Is.EqualTo((3, new List<string>())));
      return;
    }

    var parts = failure.Split('*');
    Assert.That(result.Failures[0], Does.StartWith("XorSum-0 #1: " + parts[0]).And.EndWith(parts[^1]));
  }

  /// <summary>A method <c>Object</c> that gives no object the value is a part of is one of the program: the value itself is tested.</summary>
  [TestCase("Object() any {\n\treturn nil\n}")]
  [TestCase("Object() any {\n\treturn 5\n}")]
  [TestCase("Object() any {\n\treturn (*XorSum)(nil)\n}")]
  [TestCase("Object() any {\n\treturn &XorSum{Seed: 1}\n}")]
  [TestCase("Object() any {\n\treturn &struct{}{}\n}")]
  [TestCase("Object() any {\n\treturn &struct{ XorSum }{}\n}")]
  [TestCase("Object(depth int32) any {\n\treturn depth\n}")]
  [TestCase("Object() int32 {\n\treturn 5\n}")]
  [RequiresToolchain("go")]
  public void AnObjectOfAnotherMeaning_IsNotFollowed(string method) {
    var result = this.Check("goldens", output => File.WriteAllText(Path.Combine(output, "object.go"), $"package xorsum\n\nfunc (this *XorSumInstance) {method}\n"));
    Assert.That((result.Stage, result.Passed, result.Failures), Is.EqualTo((KatStage.Ran, 3, new List<string>())), result.Reason);
  }

  /// <summary>An algorithm may give its name through a method, and its CreateInstance may take nothing.</summary>
  [Test]
  [RequiresToolchain("go")]
  public void Algorithm_WithANameMethod_AndACreateInstanceWithoutParameters_IsReached() {
    var result = this.Check("goldens", output => {
      Replacing("\tName string\n", "\tname string\n")(output);
      Replacing("{Name: ", "{name: ")(output);
      Replacing("CreateInstance(isInverse bool)", "CreateInstance()")(output);
      File.WriteAllText(Path.Combine(output, "name.go"), "package xorsum\n\nfunc (this *XorSum) Name() *string {\n\treturn &this.name\n}\n");
    });
    Assert.That((result.Stage, result.Passed, result.Failures), Is.EqualTo((KatStage.Ran, 3, new List<string>())), result.Reason);
  }

  /// <summary>Elements whose name is no text, or that have none, are no registered algorithms.</summary>
  [TestCase("package xorsum\n\ntype odd struct{ Name int }\n\nvar oddities = []any{odd{1}, 7, nil, named{}}\n\ntype named struct{}\n\nfunc (named) Name(int) string { return \"XorSum-0\" }\n")]
  [RequiresToolchain("go")]
  public void Registry_IsNotMistakenForAnotherList(string file) {
    var result = this.Check("goldens", output => File.WriteAllText(Path.Combine(output, "odd.go"), file));
    Assert.That((result.Stage, result.Passed), Is.EqualTo((KatStage.Ran, 3)), result.Reason);
  }

  [Test]
  [RequiresToolchain("go")]
  public void PackageThatPanicsWhileItLoads_IsNotRun() {
    var result = this.Check("goldens", output => File.WriteAllText(Path.Combine(output, "broken.go"), "package xorsum\n\nfunc init() {\n\tpanic(\"no tables\")\n}\n"));
    Assert.That((result.Stage, result.Reason), Is.EqualTo((KatStage.BuildFailed, (string?)"panic: no tables")));
  }

  /// <summary>A fatal error Go does not recover from: the vector before it counts, the others name it.</summary>
  [Test]
  [RequiresToolchain("go")]
  public void RecursionWithoutAnEnd_KeepsTheVectorsBeforeIt() {
    var result = this.Check("goldens", Replacing("\tthis.Key = key & 0xFF\n", "\tthis.Key = this.Recurse(key)\n"));
    Assert.That((result.Stage, result.Passed), Is.EqualTo((KatStage.Ran, 1)), result.Reason);
    Assert.That(result.Failures, Is.EqualTo(new[] { "XorSum-0 #2: did not run: fatal error: stack overflow", "XorSum-7 #1: did not run: fatal error: stack overflow" }));
  }

}
