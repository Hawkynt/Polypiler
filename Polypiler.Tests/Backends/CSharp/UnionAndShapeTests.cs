using System.Collections.Generic;
using System.Linq;
using NUnit.Framework;
using Polypiler.Backends.Testing;
using Polypiler.Core.Backends.CSharp;
using Polypiler.Core.IR;
using Polypiler.Prototype.Testing;

namespace Polypiler.Tests.Backends.CSharp;

/// <summary>
/// The closed tagged unions in C# (#1596): a generated struct of a <c>byte</c> tag and one field per
/// member, made by its factories, read by its tag, its fields and its checked accessors, compared
/// with its operators; compiled for every profile and run against the interpreter.
/// </summary>
[TestFixture]
public sealed class UnionAndShapeTests {

  private static string Emit(IrModule module, CSharpProfile profile) => CSharpEmitter.Emit(module, profile).Single().Content;

  [Test]
  public void AUnion_IsAStructOfATagAndAFieldPerMember() {
    var text = Emit(UnionCases.Module(), CSharpProfile.Default);

    Assert.That(text, Does.Contain("public readonly struct Int32OrString").And.Contain("public readonly byte Tag;").And.Contain("public readonly int Value0;").And.Contain("public readonly string Value1;"));
    Assert.That(text, Does.Contain("return Int32OrString.Of1(\"a\");").And.Contain("(int)Make(which).Tag").And.Contain("Make(which).As1()"));
    Assert.That(text, Does.Contain("throw new global::System.InvalidCastException();"));
    Assert.That(text, Does.Contain("u.Value1"), "a tested payload reads the field");
    Assert.That(text, Does.Contain("public static bool operator ==(Int32OrString left, Int32OrString right)"));
    Assert.That(text, Does.Contain("struct BooleanOrDoubleOrInt32OrString"), "four members");
    Assert.That(text, Does.Contain("(object)left.Value"), "an object is compared by its identity");
  }

  [Test]
  public void AUnionThatIsNotCompared_HasNoOperators() {
    var module = UnionCases.Module();
    module = module with { Functions = [.. module.Functions.Where(function => function.Name is not ("Same" or "Differs"))] };

    Assert.That(Emit(module, CSharpProfile.Default), Does.Not.Contain("operator ==(Int32OrString"));
  }

  [Test]
  public void AProfileWithoutReadOnlyStructs_WritesAPlainStruct()
    => Assert.That(Emit(UnionCases.Module(), CSharpProfile.Net46), Does.Contain("public struct Int32OrString").And.Not.Contain("readonly struct"));

  [Test]
  public void AUnionNamedLikeAMember_TakesAnotherName() {
    var u = new IrLocal("u", UnionCases.NumberOrText);
    var module = new IrModule("M", [
      new IrFunction("Int32OrString", true, IrType.I32, [u], [], new IrBlock([new IrReturn(new IrUnionTagOf(new IrLocalRef(u)))])) with { IsPublic = false },
      new IrFunction("F", true, IrType.I32, [], [], new IrBlock([new IrReturn(new IrCall("Int32OrString", IrType.I32, [new IrUnionOf(UnionCases.NumberOrText, 0, new IrConst(IrType.I32, 1))]))]))
    ]);

    Assert.That(Emit(module, CSharpProfile.Default), Does.Contain("struct Int32OrString2"));
  }

  [Test]
  public void ComparingAUnionWithAStructMember_IsRefused() {
    var (a, b) = (new IrLocal("a", UnionCases.Kinds), new IrLocal("b", UnionCases.Kinds));
    var module = new IrModule("M", [UnionCases.BoxConstructor(), new IrFunction("F", true, IrType.Bool, [a, b], [], new IrBlock([new IrReturn(new IrBinary(IrBinaryOp.Equal, new IrLocalRef(a), new IrLocalRef(b)))]))]) {
      Types = [UnionCases.Point, UnionCases.Box]
    };

    Assert.That(CSharpEmitter.Check(module, CSharpProfile.Default).Select(problem => problem.Message), Has.Some.Contains($"== of {UnionCases.Kinds}"));
  }

  [Test, Category("Slow")]
  public void TheCases_ComputeWhatTheInterpreterComputes() {
    var module = UnionCases.Module();
    var build = GeneratedCSharp.Compile(Emit(module, CSharpProfile.Default), false);
    foreach (var (function, arguments) in UnionCases.Calls()) {
      var call = new PrototypeCall(function, [.. arguments.Cast<object>()]);
      Assert.That(build.Outcome(call), Is.EqualTo(PrototypeFixture.InterpretedOutcome(module, call)), $"{function}({string.Join(", ", arguments)})");
    }
  }

  [Test]
  public void ABigIntMember_IsABigIntegerField() {
    var text = Emit(BigNumberUnionCases.Module(), CSharpProfile.Default);

    Assert.That(CSharpEmitter.Check(BigNumberUnionCases.Module(), CSharpProfile.Default), Is.Empty);
    Assert.That(text, Does.Contain("struct BigIntegerOrDouble").And.Contain("BigInteger Value0;").And.Contain("public readonly double Value1;"));
    Assert.That(text, Does.Contain("List<BigIntegerOrDouble>"), "a list of the union");
  }

  [Test, Category("Slow")]
  public void TheBigNumberCases_ComputeWhatTheInterpreterComputes() {
    var module = BigNumberUnionCases.Module();
    // .NET Framework 4.6 is the oldest profile with a BigInteger, and has no readonly struct.
    foreach (var profile in new[] { CSharpProfile.Net46, CSharpProfile.Default }) {
      var text = Emit(module, profile);
      Assert.That(GeneratedCSharp.ComplaintsFor(text, profile.Name, profile.LanguageVersionName), Is.Empty, $"{profile}:\n{text}");
    }

    var build = GeneratedCSharp.Compile(Emit(module, CSharpProfile.Default), false);
    foreach (var (function, arguments) in BigNumberUnionCases.Calls()) {
      var call = new PrototypeCall(function, [.. arguments.Cast<object>()]);
      Assert.That(build.Outcome(call), Is.EqualTo(PrototypeFixture.InterpretedOutcome(module, call)), $"{function}({string.Join(", ", arguments)})");
    }
  }

  /// <summary>A new array of a union of an integer, a double or a truth value first holds that member's zero in every element (#3015).</summary>
  [Test, Category("Slow")]
  public void TheFreshUnionArrays_ComputeWhatTheInterpreterComputes() {
    var module = FreshUnionCases.Module();
    var build = GeneratedCSharp.Compile(Emit(module, CSharpProfile.Default), false);
    foreach (var (function, arguments) in FreshUnionCases.Calls()) {
      var call = new PrototypeCall(function, [.. arguments.Cast<object>()]);
      Assert.That(build.Outcome(call), Is.EqualTo(PrototypeFixture.InterpretedOutcome(module, call)), $"{function}({string.Join(", ", arguments)})");
    }
  }

  private static IEnumerable<CSharpProfile> Profiles() => CSharpProfile.All;

  [TestCaseSource(nameof(Profiles)), Category("Slow")]
  public void TheCases_CompileForEveryProfile(CSharpProfile profile) {
    var text = Emit(UnionCases.Module(), profile);
    Assert.That(GeneratedCSharp.ComplaintsFor(text, profile.Name, profile.LanguageVersionName), Is.Empty, $"{profile}:\n{text}");
  }

  [Test]
  public void AShape_IsASealedClassOfItsFields() {
    var text = Emit(ShapeCases.Module(), CSharpProfile.Default);
    Assert.That(text, Does.Contain("public sealed class FPShape").And.Contain("public int x;").And.Contain("new FPShape()"), text);
  }

  [Test, Category("Slow")]
  public void TheShapes_ComputeWhatTheInterpreterComputes() {
    var module = ShapeCases.Module();
    var build = GeneratedCSharp.Compile(Emit(module, CSharpProfile.Default), false);
    foreach (var (function, argument) in ShapeCases.Calls()) {
      var call = new PrototypeCall(function, [argument]);
      Assert.That(build.Outcome(call), Is.EqualTo(PrototypeFixture.InterpretedOutcome(ShapeCases.Source(), call)), $"{function}({argument})");
    }

    foreach (var profile in new[] { CSharpProfile.Net20, CSharpProfile.Net100 }) {
      var text = Emit(module, profile);
      Assert.That(GeneratedCSharp.ComplaintsFor(text, profile.Name, profile.LanguageVersionName), Is.Empty, $"{profile}:\n{text}");
    }
  }

}
