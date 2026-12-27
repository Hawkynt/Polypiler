using System.Linq;
using NUnit.Framework;
using Polypiler.Backends.Testing;
using Polypiler.Core.IR;
using Polypiler.Tests.Acceptance.IR;

namespace Polypiler.Tests.Optional;

/// <summary>
/// Optional references in Go (#1756): a slice, a list, a map, a function value and the <c>error</c> of an
/// exception are <c>nil</c> for none and themselves for some, a string is a <c>*string</c>; an unwrap
/// that was not tested panics with "missing value".
/// </summary>
[TestFixture]
public sealed class GoOptionalReferenceTests {

  private static string Emit(IrModule module) {
    var translated = GoFixtures.Translate(module);
    Assert.That(translated.Problems, Is.Empty);
    return string.Join("\n", translated.Files!.Where(file => file.Path.EndsWith(".go", System.StringComparison.Ordinal)).Select(file => file.Content));
  }

  /// <summary>Test design 4: every kind, each its own form; an empty map is one, not <c>nil</c>.</summary>
  [TestCase("array", "var held []int32", "held == nil")]
  [TestCase("string", "var held *string", "held = &[]string{\"held\"}[0]")]
  [TestCase("function", "var held func(int32) int32", "held = G")]
  [TestCase("list", "var held *[]int32", "held = &[]int32{}")]
  [TestCase("map", "var held map[string]int32", "held = map[string]int32{}")]
  [TestCase("object", "var held error", "held = errors.New(\"held\")")]
  public void EveryKind_IsItsReferenceOrNil(string kind, string declared, string written) {
    var text = Emit(OptionalReferenceModules.SomeOrNone(kind));
    Assert.That(text, Does.Contain(declared).And.Contain(written), text);
  }

  /// <summary>Test design 7: some of a slice is the slice, so the element stored afterwards is seen through it.</summary>
  [Test]
  public void SomeOfASlice_IsTheSlice() {
    var text = Emit(OptionalReferenceModules.AliasedArray());
    Assert.That(text, Does.Contain("held := array").Or.Contain("var held []int32 = array"), text);
    Assert.That(text, Does.Not.Contain("copy("), text);
  }

  /// <summary>An unwrap not tested panics with "missing value"; <c>??</c> tests the optional once, held in a temporary.</summary>
  [Test]
  public void UnwrapAndCoalesce_TestForNil() {
    var text = Emit(OptionalReferenceModules.Coalesced());
    Assert.That(text, Does.Contain("panic(\"missing value\")").And.Contain("!= nil {"), text);
  }

  /// <summary>A string optional: <c>*x</c> once tested, and <c>??</c> to a string.</summary>
  [Test]
  public void AStringOptional_IsDereferenced() {
    var held = new IrLocal("held", IrType.Optional(IrType.String));
    var module = new IrModule("M", [
      new IrFunction("F", true, IrType.String, [held], [], new IrBlock([new IrReturn(new IrCoalesce(new IrLocalRef(held), new IrStrConst("none")))])),
      new IrFunction("G", true, IrType.String, [held], [], new IrBlock([
        new IrIf(new IrIsNone(new IrLocalRef(held)), new IrBlock([new IrReturn(new IrStrConst(""))]), null),
        new IrReturn(new IrUnwrap(new IrLocalRef(held)) { IsTested = true })]))]);
    var text = Emit(module);
    Assert.That(text, Does.Contain("if held != nil {\n\t\tt = *held\n").And.Contain("return *held"), text);
  }

}
