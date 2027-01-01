using System;
using System.Collections.Generic;
using System.Linq;
using NUnit.Framework;
using Polypiler.Core.IR;
using Polypiler.Core.Optimize.Interprocedural;
using Polypiler.Tests.Precomputed.Support;

namespace Polypiler.Tests.Objects;

/// <summary>
/// The value of a class in its source language (#2599): <see cref="IrClassType.Equality"/>, the function
/// that says whether two objects are equal, with the fields it compares, and <see cref="IrClassType.Text"/>,
/// the function that writes an object as text, and <see cref="IrClassType.Hash"/>, the function that gives its hash
/// code (#2834); and <see cref="IrFunction.Defaults"/>, the values of the last
/// parameters a caller of another language may leave out (#2601). What the verifier refuses, and that the module
/// format and the sweep of unused functions keep them.
/// </summary>
[TestFixture]
public sealed class IrClassValueTests {

  /// <summary>The class V with the field x, its equality <c>eq</c>, its text <c>text</c> and the function <c>with</c>, whose last parameter is optional.</summary>
  public sealed class Built {

    private readonly IrType? _hashResult;

    public IrClassType V { get; } = new("V");

    public IrField X { get; } = new("x", IrType.I32, true);

    public IrField Other { get; } = new("other", IrType.I32, true);

    public IrConstructor Constructor { get; } = new("V.ctor");

    public List<IrFunction> Functions { get; } = [];

    public Built(IrType? equalityResult = null, IrType? textParameter = null, IrType? optional = null, IrType? hashResult = null) {
      this._hashResult = hashResult;
      this.V.Inherit(null, []);
      this.V.Define([this.X]);
      this.V.DefineMembers([this.Constructor], [], [], []);
      var self = new IrLocal("this", IrType.Object(this.V));
      var x = new IrLocal("x", IrType.I32);
      var (a, b) = (new IrLocal("a", IrType.Object(this.V)), new IrLocal("b", IrType.Object(this.V)));
      var shown = new IrLocal("value", textParameter ?? IrType.Object(this.V));
      var kept = new IrLocal("kept", optional ?? IrType.Optional(IrType.I32));
      this.Functions.AddRange([
        new IrFunction("V.ctor", false, IrType.Void, [self, x], [], new IrBlock([new IrFieldStore(new IrLocalRef(self), this.X, new IrLocalRef(x))])),
        new IrFunction("eq", false, equalityResult ?? IrType.Bool, [a, b], [], new IrBlock([new IrReturn(equalityResult is null
          ? new IrBinary(IrBinaryOp.Equal, new IrFieldLoad(new IrLocalRef(a), this.X), new IrFieldLoad(new IrLocalRef(b), this.X)) : new IrConst(equalityResult, 0))])),
        new IrFunction("text", false, IrType.String, [shown], [], new IrBlock([new IrReturn(new IrStrConst("V"))])),
        new IrFunction("hash", false, hashResult ?? IrType.I32, [new IrLocal("hashed", IrType.Object(this.V))], [], new IrBlock([new IrReturn(hashResult is null ? new IrConst(IrType.I32, 7) : new IrConst(hashResult, 7L))])),
        new IrFunction("with", true, IrType.I32, [new IrLocal("first", IrType.I32), kept], [], new IrBlock([new IrReturn(new IrConst(IrType.I32, 1))])) { Defaults = [new IrNone(kept.Type)] }
      ]);
    }

    public IrModule Module(string? equality = "eq", IReadOnlyList<IrField>? fields = null, string? text = "text", bool define = true, string? hash = null) {
      if (define)
        this.V.DefineValue(equality, fields ?? [this.X], text, hash ?? (this._hashResult is null ? null : "hash"));

      return new IrModule("M", [.. this.Functions]) { Types = [this.V] };
    }

  }

  private static IReadOnlyList<string> Problems(IrModule module) => [.. IrVerifier.Verify(module).Select(diagnostic => diagnostic.Message)];

  [Test]
  public void TheValue_IsVerifiedAndKeptByTheFormat() {
    var built = new Built();
    var module = built.Module();
    var read = IrModuleFormat.Read(IrModuleFormat.Write(module));
    var type = read.Types.OfType<IrClassType>().Single();
    Assert.Multiple(() => {
      Assert.That(Problems(module), Is.Empty);
      Assert.That(IrGraph.Difference(module, read), Is.Null);
      Assert.That((type.Equality, type.Text, type.Hash), Is.EqualTo(("eq", "text", (string?)null)));
      Assert.That(type.EqualityFields, Is.EqualTo(new[] { type.Fields[0] }));
      Assert.That(read.Functions.Single(function => function.Name == "with").Defaults, Is.EqualTo(new[] { new IrNone(IrType.Optional(IrType.I32)) }));
    });
  }

  // A hash of its own, as a Kotlin class's hashCode gives one.
  [Test]
  public void AHash_IsVerifiedAndKeptByTheFormat() {
    var module = new Built().Module(hash: "hash");
    var read = IrModuleFormat.Read(IrModuleFormat.Write(module)).Types.OfType<IrClassType>().Single();
    Assert.Multiple(() => {
      Assert.That(Problems(module), Is.Empty);
      Assert.That(read.Hash, Is.EqualTo("hash"));
      Assert.That(ModuleReachability.Compute(module).LiveFunctions.Select(function => function.Name), Does.Contain("hash"));
    });
  }

  // A text without an equality, as a data object has; a class without either.
  [Test]
  public void ATextAloneAndNoValue_AreKeptByTheFormat() {
    var text = IrModuleFormat.Read(IrModuleFormat.Write(new Built().Module(equality: null, fields: []))).Types.OfType<IrClassType>().Single();
    var none = IrModuleFormat.Read(IrModuleFormat.Write(new Built().Module(define: false))).Types.OfType<IrClassType>().Single();
    Assert.Multiple(() => {
      Assert.That((text.Equality, text.Text, text.EqualityFields.Count), Is.EqualTo(((string?)null, "text", 0)));
      Assert.That((none.Equality, none.Text, none.HasValue), Is.EqualTo(((string?)null, (string?)null, false)));
    });
  }

  [Test]
  public void TheValue_IsGivenOnceAndAfterTheMembers() {
    var built = new Built();
    built.V.DefineValue("eq", [built.X], "text");
    Assert.Multiple(() => {
      Assert.That(() => new IrClassType("E").DefineValue(null, [], "text"), Throws.InvalidOperationException.With.Message.Contains("'E'"));
      Assert.That(() => built.V.DefineValue("eq", [built.X], "text"), Throws.InvalidOperationException.With.Message.Contains("'V'"));
    });
  }

  [Test]
  public void TheFunctionsOfTheValue_AreLiveForTheSweepOfFunctions() {
    var module = new Built().Module();
    var live = ModuleReachability.Compute(module).LiveFunctions.Select(function => function.Name);
    Assert.That(live, Does.Contain("eq").And.Contain("text"));
  }

  private static IEnumerable<TestCaseData> Broken() {
    TestCaseData Case(string name, Func<Built, IrModule> make, string message) => new TestCaseData(make, message).SetName("Refused_" + name);
    yield return Case("AnEqualityThatDoesNotExist", built => built.Module(equality: "missing"), "the equality 'missing'");
    yield return Case("AnEqualityOfAnotherResult", _ => new Built(equalityResult: IrType.I32).Module(), "the equality 'eq'");
    yield return Case("ATextThatDoesNotExist", built => built.Module(text: "missing"), "the text 'missing'");
    yield return Case("ATextOfAnotherParameter", _ => new Built(textParameter: IrType.I32).Module(), "the text 'text'");
    yield return Case("AHashThatDoesNotExist", built => built.Module(hash: "missing"), "the hash 'missing'");
    yield return Case("AHashOfAnotherResult", _ => new Built(hashResult: IrType.I64).Module(), "the hash 'hash'");
    yield return Case("AFieldOfAnotherClass", built => built.Module(fields: [built.Other]), "a field 'other' that is not the class's");
    yield return Case("FieldsWithoutAnEquality", built => built.Module(equality: null), "a field 'x' that is not the class's");
    yield return Case("AMemberAsTheEquality", built => built.Module(equality: "V.ctor"), "the equality 'V.ctor'");
    yield return Case("ANoneDefaultOfAPlainType", _ => new Built(optional: IrType.I32).Module(), "defaults");
    yield return Case("MoreDefaultsThanParameters", built => {
      built.Functions[^1] = built.Functions[^1] with { Defaults = [new IrConst(IrType.I32, 1), new IrConst(IrType.I32, 1), new IrConst(IrType.I32, 1)] };
      return built.Module();
    }, "defaults");
  }

  [TestCaseSource(nameof(Broken))]
  public void AMisusedValue_IsRefused(Func<Built, IrModule> make, string message)
    => Assert.That(Problems(make(new Built())), Has.Some.Contains(message));

  // A record compares its fields as the IR says, which an equality of its own would contradict.
  [Test]
  public void ARecordWithAnEqualityOfItsOwn_IsRefused() {
    var record = new IrClassType("R") { IsRecord = true };
    record.Inherit(null, []);
    record.Define([]);
    record.DefineMembers([], [], [], []);
    var (a, b) = (new IrLocal("a", IrType.Object(record)), new IrLocal("b", IrType.Object(record)));
    record.DefineValue("eq", [], null);
    var module = new IrModule("M", [new IrFunction("eq", false, IrType.Bool, [a, b], [], new IrBlock([new IrReturn(new IrConst(IrType.Bool, 1))]))]) { Types = [record] };
    Assert.That(Problems(module), Has.Some.Contains("a record"));
  }

}
