using System;
using System.Collections.Generic;
using System.Diagnostics;
using System.IO;
using System.Linq;
using NUnit.Framework;
using Polypiler.Backends.Testing;
using Polypiler.Core.Backends.CSharp;
using Polypiler.Core.Backends.JavaScript;
using Polypiler.Core.Backends.Python;
using Polypiler.Core.Backends.VisualBasic;
using Polypiler.Core.IR;
using Polypiler.Prototype.Testing;

namespace Polypiler.Tests.IR;

/// <summary>
/// The tags of the variant beyond Visual Basic's scalars (#1583): an object reference and a decimal of
/// COM's numbers, and Polypiler's own from 256 - JavaScript's <c>undefined</c>, a sequence, a map, a
/// function and a big integer - made, read and refused by the verifier, kept by the module format,
/// and written by the C#, JavaScript and Python backends as the interpreter computes them.
/// </summary>
[TestFixture]
public sealed class VariantTagTests {

  private static IrConst I(int value) => new(IrType.I32, value);

  private static IReadOnlyList<string> Problems(IrModule module) => [.. IrVerifier.Verify(module).Select(diagnostic => diagnostic.Message)];

  private static IrModule Returning(IrType type, IrExpr value) => new("Tags", [new IrFunction("F", true, type, [], [], new IrBlock([new IrReturn(value)]))]);

  [TestCase(IrVariantTag.Object, 9)]
  [TestCase(IrVariantTag.Decimal, 14)]
  [TestCase(IrVariantTag.Undefined, 256)]
  [TestCase(IrVariantTag.Sequence, 257)]
  [TestCase(IrVariantTag.Map, 258)]
  [TestCase(IrVariantTag.Function, 259)]
  [TestCase(IrVariantTag.BigInt, 260)]
  public void TheNumbers_AreCOMsAndPolypilersOwn(IrVariantTag tag, int number) => Assert.That((int)tag, Is.EqualTo(number));

  [Test]
  public void ThePayloadTypes_AreTheIrsOwn() {
    Assert.That(IrVariants.PayloadType(IrVariantTag.Object), Is.EqualTo(IrVariants.RootObjectType));
    Assert.That(IrVariants.PayloadType(IrVariantTag.Decimal), Is.EqualTo(IrType.Array(IrType.U32)));
    Assert.That(IrVariants.PayloadType(IrVariantTag.Sequence), Is.EqualTo(IrType.Array(IrType.Variant)));
    Assert.That(IrVariants.PayloadType(IrVariantTag.Map)!.ToString(), Is.EqualTo("map<str, variant, insertion>"));
    Assert.That(IrVariants.PayloadType(IrVariantTag.Function)!.Signature!.ToString(), Is.EqualTo("fn(variant[]) -> variant"));
    Assert.That(IrVariants.PayloadType(IrVariantTag.BigInt), Is.EqualTo(IrType.BigInt));
    Assert.That(IrVariants.PayloadType(IrVariantTag.Undefined), Is.Null);
    Assert.That(IrVariants.RootObject is { IsLibrary: true, Name: "Object", Base: null }, Is.True);
    Assert.That(IrVariants.IsMissing(IrVariantTag.Undefined) && IrVariants.IsMissing(IrVariantTag.Null) && !IrVariants.IsMissing(IrVariantTag.Map), Is.True);
  }

  [Test]
  public void TheTagOfAType_NamesTheNewTags() {
    Assert.That(IrVariants.TagOf(IrType.BigInt), Is.EqualTo(IrVariantTag.BigInt));
    Assert.That(IrVariants.TagOf(IrType.Object(UnionCases.Box)), Is.EqualTo(IrVariantTag.Object));
    Assert.That(IrVariants.TagOf(IrType.Array(IrType.Variant)), Is.EqualTo(IrVariantTag.Sequence));
    Assert.That(IrVariants.TagOf(IrVariants.PayloadType(IrVariantTag.Map)!), Is.EqualTo(IrVariantTag.Map));
    Assert.That(IrVariants.TagOf(IrVariants.PayloadType(IrVariantTag.Function)!), Is.EqualTo(IrVariantTag.Function));
    Assert.That(IrVariants.TagOf(IrType.Array(IrType.U32)), Is.Null, "a decimal only where the tag says so");
    Assert.That(IrVariants.IsPayload(IrVariantTag.Object, IrType.Object(UnionCases.Box)) && !IrVariants.IsPayload(IrVariantTag.Object, IrType.String), Is.True);
    Assert.Throws<ArgumentNullException>(() => IrVariants.IsPayload(IrVariantTag.Object, null!));
  }

  [Test]
  public void ASequence_HoldsItsTag() {
    var module = Returning(IrType.I32, new IrVariantTagOf(new IrVariantOf(IrVariantTag.Sequence, new IrIntrinsic(IrIntrinsicOp.ArrayOf, IrType.Array(IrType.Variant), [new IrVariantOf(IrVariantTag.I32, I(1))]))));
    Assert.That(Problems(module), Is.Empty);
    Assert.That(IrInterpreter.Call(module, "F", []), Is.EqualTo(257));
  }

  [Test]
  public void AnUndefined_IsNoNull() {
    var undefined = Returning(IrType.I32, new IrVariantTagOf(new IrVariantOf(IrVariantTag.Undefined, null)));
    var none = Returning(IrType.I32, new IrVariantTagOf(new IrVariantOf(IrVariantTag.Null, null)));
    Assert.That((IrInterpreter.Call(undefined, "F", []), IrInterpreter.Call(none, "F", [])), Is.EqualTo((256, 1)));
    Assert.That(IrInterpreter.Call(Returning(IrType.Variant, new IrVariantOf(IrVariantTag.Undefined, null)), "F", []), Is.EqualTo(new IrVariant(IrVariantTag.Undefined, null)));
  }

  [Test]
  public void APayloadOfTheWrongType_IsRefused() {
    Assert.That(Problems(Returning(IrType.Variant, new IrVariantOf(IrVariantTag.Sequence, new IrStrConst("a")))), Has.Some.Contains("a variant of the tag Sequence with a payload of the type str, not variant[]"));
    Assert.That(Problems(Returning(IrType.Variant, new IrVariantOf(IrVariantTag.Object, new IrStrConst("a")))), Has.Some.Contains("a variant of the tag Object with a payload of the type str"));
    Assert.That(Problems(Returning(IrType.Variant, new IrVariantOf(IrVariantTag.Undefined, new IrStrConst("a")))), Has.Some.Contains("which has no payload"));
  }

  [Test]
  public void APayloadOfAnotherTag_TrapsWithInvalidCast() {
    var sequence = new IrVariantOf(IrVariantTag.Sequence, new IrIntrinsic(IrIntrinsicOp.ArrayOf, IrType.Array(IrType.Variant), []));
    var module = Returning(IrVariants.PayloadType(IrVariantTag.Map)!, new IrVariantValue(sequence, IrVariantTag.Map));
    Assert.That(Problems(module), Is.Empty);
    Assert.That(() => IrInterpreter.Call(module, "F", []), Throws.TypeOf<IrTrapException>().With.Property(nameof(IrTrapException.Trap)).EqualTo(IrTrap.InvalidCast));
  }

  [TestCase(20, true)]
  [TestCase(21, true)]
  [TestCase(22, false)]
  [TestCase(255, false)]
  [TestCase(256, true)]
  [TestCase(260, true)]
  [TestCase(261, false)]
  public void TheEndOfCOMsRange_AndTheFirstTagOfPolypilersOwn_AreTags(int number, bool valid) {
    var payload = IrVariants.PayloadType((IrVariantTag)number);
    IrExpr? value = payload is null ? null : payload == IrType.I64 || payload == IrType.U64 ? new IrConst(payload, 1) : new IrBigConst(1);
    var problems = Problems(Returning(IrType.Variant, new IrVariantOf((IrVariantTag)number, value)));
    Assert.That(problems.Any(problem => problem.Contains("which is none")), Is.EqualTo(!valid));
  }

  [Test]
  public void TheModuleFormat_KeepsTheTagsAndTheRootObject() {
    var module = Module();
    var read = IrModuleFormat.Read(IrModuleFormat.Write(module));
    Assert.That(IrModuleFormat.Write(read), Is.EqualTo(IrModuleFormat.Write(module)));
    Assert.That(Problems(read), Is.Empty);
    Assert.That(IrTree.Nodes(read.Functions.Single(function => function.Name == "Make").Body).OfType<IrVariantOf>().Select(made => made.Tag),
      Is.SupersetOf(new[] { IrVariantTag.Object, IrVariantTag.Decimal, IrVariantTag.Undefined, IrVariantTag.Sequence, IrVariantTag.Map, IrVariantTag.Function, IrVariantTag.BigInt }));
    Assert.That(read.Functions.Single(function => function.Name == "Root").ReturnType.ClassType, Is.SameAs(IrVariants.RootObject));
  }

  [Test]
  public void VisualBasic_RefusesTheTagsItNeverShows() {
    var problems = VisualBasicEmitter.Check(Module(), VisualBasicProfile.Vb6).Select(problem => problem.Message).ToList();
    Assert.That(problems, Has.Some.Contains("a variant of the tag Undefined").And.Some.Contains("a variant of the tag Object").And.Some.Contains("a variant of the tag Decimal"));
  }

  /// <summary>
  /// A module that makes a value of every new tag by its argument, and public functions that read the
  /// tag and every payload: none of an object, the words of a decimal, the elements of a sequence, the
  /// keys of a map, the result of a function, a big integer.
  /// </summary>
  private static IrModule Module() {
    var which = new IrLocal("which", IrType.I32);
    var arguments = new IrLocal("arguments", IrType.Array(IrType.Variant));
    var mapType = IrVariants.PayloadType(IrVariantTag.Map)!;
    var functionType = IrVariants.PayloadType(IrVariantTag.Function)!;
    IrExpr Words(params int[] words) => new IrIntrinsic(IrIntrinsicOp.ArrayOf, IrType.Array(IrType.U32), [.. words.Select(word => (IrExpr)new IrConst(IrType.U32, word))]);
    IrExpr[] made = [
      new IrVariantOf(IrVariantTag.Object, new IrNew(IrType.Object(UnionCases.Box), UnionCases.Box.Constructors[0], [])),
      new IrVariantOf(IrVariantTag.Object, new IrNull(IrType.Object(UnionCases.Box))),
      new IrVariantOf(IrVariantTag.Decimal, Words(15, 0, 0, 0x00010000)),
      new IrVariantOf(IrVariantTag.Undefined, null),
      new IrVariantOf(IrVariantTag.Sequence, new IrIntrinsic(IrIntrinsicOp.ArrayOf, IrType.Array(IrType.Variant), [new IrVariantOf(IrVariantTag.I32, I(1)), new IrVariantOf(IrVariantTag.Null, null)])),
      new IrVariantOf(IrVariantTag.Map, new IrCollection(IrCollectionOp.MapNew, mapType, [])),
      new IrVariantOf(IrVariantTag.Function, new IrFunctionRef(functionType, "First")),
      new IrVariantOf(IrVariantTag.BigInt, new IrBigConst(System.Numerics.BigInteger.Pow(2, 70))),
      new IrVariantOf(IrVariantTag.Null, null)
    ];
    var body = made.SkipLast(1).Select((value, index) => (IrStmt)new IrIf(new IrBinary(IrBinaryOp.Equal, new IrLocalRef(which), I(index)), new IrBlock([new IrReturn(value)]), null)).Append(new IrReturn(made[^1]));
    IrExpr Made() => new IrCall("Make", IrType.Variant, [new IrLocalRef(which)]);
    IrFunction Public(string name, IrType type, IrExpr value) => new(name, true, type, [which], [], new IrBlock([new IrReturn(value)]));
    return new IrModule("Tags", [
      UnionCases.BoxConstructor(),
      new IrFunction("Make", false, IrType.Variant, [which], [], new IrBlock([.. body])),
      new IrFunction("First", false, IrType.Variant, [arguments], [], new IrBlock([new IrReturn(new IrArrayLoad(new IrLocalRef(arguments), I(0)))])),
      new IrFunction("Root", false, IrVariants.RootObjectType, [which], [], new IrBlock([new IrReturn(new IrVariantValue(Made(), IrVariantTag.Object))])),
      Public("Tag", IrType.I32, new IrVariantTagOf(Made())),
      Public("IsNothing", IrType.Bool, new IrIsNull(new IrCall("Root", IrVariants.RootObjectType, [new IrLocalRef(which)]))),
      Public("Words", IrType.I32, new IrArrayLength(new IrVariantValue(Made(), IrVariantTag.Decimal))),
      Public("Elements", IrType.I32, new IrArrayLength(new IrVariantValue(Made(), IrVariantTag.Sequence))),
      Public("Keys", IrType.I32, new IrCollection(IrCollectionOp.MapCount, IrType.I32, [new IrVariantValue(Made(), IrVariantTag.Map)])),
      Public("Called", IrType.I32, new IrVariantTagOf(new IrInvoke(IrType.Variant, new IrVariantValue(Made(), IrVariantTag.Function),
        [new IrIntrinsic(IrIntrinsicOp.ArrayOf, IrType.Array(IrType.Variant), [new IrVariantOf(IrVariantTag.String, new IrStrConst("x"))])]))),
      Public("Big", IrType.Bool, new IrBinary(IrBinaryOp.Equal, new IrVariantValue(Made(), IrVariantTag.BigInt), new IrBigConst(System.Numerics.BigInteger.Pow(2, 70))))
    ]) { Types = [UnionCases.Box] };
  }

  /// <summary>Every call of the module: each function with each tag the maker makes.</summary>
  private static IReadOnlyList<(string Function, int Which)> Calls()
    => [.. new[] { "Tag", "IsNothing", "Words", "Elements", "Keys", "Called", "Big" }.SelectMany(function => Enumerable.Range(0, 9).Select(which => (function, which)))];

  [Test]
  public void TheModule_RunsInTheInterpreter() {
    var module = Module();
    Assert.That(Problems(module), Is.Empty);
    Assert.That(Calls().Where(call => call.Function == "Tag").Select(call => UnionCases.Expected(module, "Tag", [call.Which])), Is.EqualTo(new[] { "9", "9", "14", "256", "257", "258", "259", "260", "1" }));
    Assert.That(UnionCases.Expected(module, "IsNothing", [1]), Is.EqualTo("true"));
    Assert.That(UnionCases.Expected(module, "Called", [6]), Is.EqualTo("8"));
  }

  [Test]
  public void CSharp_BoxesTheNewTags() {
    var text = CSharpEmitter.Emit(Module(), CSharpProfile.Default).Single().Content;
    Assert.That(text, Does.Contain("public sealed class VariantBox").And.Contain("new VariantBox(14, (object)(uint[])").And.Contain("?? new VariantBox(9, null)").And.Contain("VariantTagWide(").And.Contain("VariantObject(").And.Contain("VariantBoxed("));
    var plain = CSharpEmitter.Emit(new IrModule("M", [new IrFunction("F", true, IrType.I32, [new IrLocal("v", IrType.Variant)], [], new IrBlock([new IrReturn(new IrVariantTagOf(new IrLocalRef(new IrLocal("v", IrType.Variant))))]))]), CSharpProfile.Default).Single().Content;
    Assert.That(plain, Does.Contain("VariantTag(").And.Not.Contain("VariantBox"), "a module of Visual Basic's tags only keeps its helper");
  }

  [Test, Category("Slow")]
  public void CSharp_ComputesWhatTheInterpreterComputes() {
    var module = Module();
    var text = CSharpEmitter.Emit(module, CSharpProfile.Default).Single().Content;
    var build = GeneratedCSharp.Compile(text, false);
    foreach (var (function, which) in Calls()) {
      var call = new PrototypeCall(function, [which]);
      Assert.That(build.Outcome(call), Is.EqualTo(PrototypeFixture.InterpretedOutcome(module, call)), $"{function}({which})\n{text}");
    }

    Assert.That(GeneratedCSharp.ComplaintsFor(CSharpEmitter.Emit(module, CSharpProfile.Net46).Single().Content, "net4.6", "6"), Is.Empty, "the oldest profile with a BigInteger");
  }

  [Test, Category("EndToEnd")]
  public void JavaScript_ComputesWhatTheInterpreterComputes() {
    var module = Module();
    var text = JavaScriptEmitter.Emit(module, JavaScriptProfile.Default).Single().Content;
    var work = Directory.CreateTempSubdirectory("polypiler-tags-").FullName;
    try {
      File.WriteAllText(Path.Combine(work, "tags.mjs"), text);
      var list = string.Join(", ", Calls().Select(call => $"[\"{call.Function}\", {call.Which}]"));
      File.WriteAllText(Path.Combine(work, "run.mjs"), $$"""
        const m = await import("./tags.mjs");
        for (const [name, which] of [{{list}}]) {
          try {
            console.log(String(m[name](which)));
          } catch (e) {
            console.log(e.constructor.name === "InvalidCastError" ? "trap" : "error: " + e);
          }
        }
        """);
      Assert.That(Run("node", work, "run.mjs"), Is.EqualTo(Calls().Select(call => UnionCases.Expected(module, call.Function, [call.Which]))), text);
    } finally {
      Directory.Delete(work, true);
    }
  }

  [Test, Category("EndToEnd")]
  public void Python_ComputesWhatTheInterpreterComputes() {
    var module = Module();
    var text = PythonEmitter.Emit(module, PythonProfile.Default).Single().Content;
    var names = PythonEmitter.FunctionNames(module);
    var list = string.Join(", ", Calls().Select(call => $"({names[call.Function]}, {call.Which})"));
    var script = text + $$"""


      for function, which in [{{list}}]:
          try:
              result = function(which)
              print("true" if result is True else "false" if result is False else str(result))
          except InvalidCastError:
              print("trap")
      """;
    Assert.That(Run("python3", null, "-I", "-c", script), Is.EqualTo(Calls().Select(call => UnionCases.Expected(module, call.Function, [call.Which]))), script);
  }

  private static string[] Run(string program, string? directory, params string[] arguments) {
    var start = new ProcessStartInfo(program, arguments) { RedirectStandardOutput = true, RedirectStandardError = true };
    if (directory is not null)
      start.WorkingDirectory = directory;
    using var process = Process.Start(start)!;
    var output = process.StandardOutput.ReadToEnd();
    var error = process.StandardError.ReadToEnd();
    process.WaitForExit();
    Assert.That(process.ExitCode, Is.Zero, error);
    return output.ReplaceLineEndings("\n").TrimEnd('\n').Split('\n');
  }

}
