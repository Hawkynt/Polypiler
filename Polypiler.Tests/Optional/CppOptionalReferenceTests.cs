using System.Linq;
using NUnit.Framework;
using Polypiler.Core.Backends.Cpp;
using Polypiler.Core.IR;
using Polypiler.Tests.Acceptance.IR;
using Polypiler.Tests.Backends.Cpp;

namespace Polypiler.Tests.Optional;

/// <summary>
/// Optional references in C++ (#1756). A list, an array or a map is a value in C++, so its optional is
/// a <c>std::shared_ptr</c> to the storage the variable it was made of also uses: some never copies,
/// none is <c>nullptr</c>. A string and a function value cannot be changed, and an object is already a
/// <c>std::shared_ptr</c>, so theirs stays a <c>std::optional</c>.
/// </summary>
[TestFixture]
public sealed class CppOptionalReferenceTests {

  private static string Emit(IrModule module)
    => CppEmitter.Emit(CppTestHarness.Legalize(module, CppProfile.Default), CppProfile.Default).Single(file => file.Path.EndsWith(".cpp", System.StringComparison.Ordinal)).Content;

  /// <summary>Test design 4: each kind of reference has its form, a container never <c>std::optional</c>.</summary>
  [TestCase("map", "std::shared_ptr<PlyMap<std::string, std::int32_t, false>> held")]
  [TestCase("list", "std::shared_ptr<std::vector<std::int32_t>> held")]
  [TestCase("array", "std::shared_ptr<std::vector<std::int32_t>> held")]
  [TestCase("object", "std::optional<")]
  [TestCase("string", "std::optional<std::string> held")]
  [TestCase("function", "std::optional<std::function<std::int32_t(std::int32_t)>> held")]
  public void EveryKind_HasItsForm(string kind, string declared) {
    var text = Emit(OptionalReferenceModules.SomeOrNone(kind));
    Assert.That(text, Does.Contain(declared).And.Not.Contain("std::optional<std::vector").And.Not.Contain("std::optional<PlyMap"), text);
  }

  /// <summary>Test design 7: some of a variable is the variable's own storage, held by both.</summary>
  [Test]
  public void SomeOfAVariable_SharesItsStorage() {
    var text = Emit(OptionalReferenceModules.Aliased());
    Assert.That(text, Does.Contain("auto list = std::make_shared<std::vector<std::int32_t>>();"), text);
    Assert.That(text, Does.Contain("std::shared_ptr<std::vector<std::int32_t>> held = list;"), text);
    Assert.That(text, Does.Contain("((*list)).push_back(7)"), text);
  }

  /// <summary>A variable given a new array after its optional was made gets new storage; the optional keeps the old one.</summary>
  [Test]
  public void AVariableGivenANewValue_GetsNewStorage() {
    var text = Emit(OptionalReferenceModules.Rebound());
    Assert.That(text, Does.Contain("array = std::make_shared<std::vector<std::int32_t>>("), text);
  }

  /// <summary>
  /// The cell of a variable a closure captures holds the list as a shared pointer too: a new list given to
  /// the variable is seen by the closure, and the optional keeps the one it was made of (#3206).
  /// </summary>
  [Test]
  public void AVariableAClosureCaptures_LeavesTheOptional() {
    var ints = IrType.List(IrType.I32);
    var list = new IrLocal("list", ints);
    var held = new IrLocal("held", IrType.Optional(ints));
    var lambda = new IrLambda(IrType.Function(IrType.I32), [list], [], [], new IrBlock([new IrReturn(new IrCollection(IrCollectionOp.ListCount, IrType.I32, [new IrLocalRef(list)]))]));
    var count = new IrLocal("count", lambda.Type);
    var module = new IrModule("M", [new IrFunction("F", true, IrType.I32, [], [list, held, count], new IrBlock([
      new IrDeclare(list, new IrCollection(IrCollectionOp.ListNew, ints, [])),
      new IrDeclare(held, new IrSome(new IrLocalRef(list))),
      new IrAssign(list, new IrCollection(IrCollectionOp.ListNew, ints, [])),
      new IrDeclare(count, lambda),
      new IrReturn(new IrInvoke(IrType.I32, new IrLocalRef(count), []))]))]);
    var text = Emit(module);
    Assert.That(text, Does.Contain("held = (*list);").And.Contain("(*list) = std::make_shared<std::vector<std::int32_t>>();"), text);
  }

  /// <summary>A parameter an optional is made of is passed as the shared pointer the optional holds (#3206).</summary>
  [Test]
  public void SomeOfAParameter_SharesItsStorage() {
    var ints = IrType.List(IrType.I32);
    var list = new IrLocal("list", ints);
    var module = new IrModule("M", [new IrFunction("F", true, IrType.Bool, [list], [], new IrBlock([
      new IrReturn(new IrIsNone(new IrSome(new IrLocalRef(list))))]))]);
    Assert.That(Emit(module), Does.Contain("bool f(std::shared_ptr<std::vector<std::int32_t>> list) {").And.Contain("return (list == nullptr);"));
  }

  /// <summary>A shared optional declared without a value is <c>nullptr</c>; <c>??</c> of two of them tests for <c>nullptr</c>.</summary>
  [Test]
  public void NoneAndCoalesce_TestForNullptr() {
    var optional = IrType.Optional(IrType.Array(IrType.I32));
    var held = new IrLocal("held", optional);
    var other = new IrLocal("other", optional);
    var module = new IrModule("M", [new IrFunction("F", true, optional, [other], [held], new IrBlock([
      new IrDeclare(held, null),
      new IrReturn(new IrCoalesce(new IrLocalRef(held), new IrLocalRef(other)))]))]);
    var text = Emit(module);
    Assert.That(text, Does.Contain("std::shared_ptr<std::vector<std::int32_t>> held = nullptr;")
      .And.Contain("return ply_opt != nullptr ? ply_opt : (other);"), text);
  }

  /// <summary>Every kind compiled by g++ and run: some is not none, none is.</summary>
  [Test, Category("EndToEnd")]
  public void EveryKind_CompilesAndRuns() {
    foreach (var kind in OptionalReferenceModules.Kinds)
      CppTestHarness.CompileAndRunAllStandards(OptionalReferenceModules.SomeOrNone(kind),
        "#include \"m.hpp\"\n#include <cassert>\nint main() { assert(!m::f(true)); assert(m::f(false)); return 0; }\n");
  }

  /// <summary>Test design 7 by g++: the list changed after it was made optional is the list the optional holds.</summary>
  [Test, Category("EndToEnd")]
  public void TheAliasedList_IsSeenThroughTheOptional() {
    const string Driver = "#include \"m.hpp\"\n#include <cassert>\nint main() { assert(m::f() == 7); return 0; }\n";
    CppTestHarness.CompileAndRunAllStandards(OptionalReferenceModules.Aliased(), Driver);
    CppTestHarness.CompileAndRunAllStandards(OptionalReferenceModules.AliasedArray(), Driver);
  }

  /// <summary>By g++: the optional keeps the array the variable held when it was made.</summary>
  [Test, Category("EndToEnd")]
  public void TheReboundVariable_LeavesTheOptional() {
    Assert.That(IrInterpreter.Call(OptionalReferenceModules.Rebound(), "F", []), Is.EqualTo(2));
    CppTestHarness.CompileAndRunAllStandards(OptionalReferenceModules.Rebound(),
      "#include \"m.hpp\"\n#include <cassert>\nint main() { assert(m::f() == 2); return 0; }\n");
  }

  /// <summary>By g++: <c>??</c> with a list fallback, and the unwrap of none throws "missing value".</summary>
  [Test, Category("EndToEnd")]
  public void CoalesceAndUnwrap_RunAsTheInterpreterDoes() {
    var module = OptionalReferenceModules.Coalesced();
    Assert.That((IrInterpreter.Call(module, "Count", [true]), IrInterpreter.Call(module, "Count", [false])), Is.EqualTo((1, 0)));
    CppTestHarness.CompileAndRunAllStandards(module, """
      #include "m.hpp"
      #include <cassert>
      #include <stdexcept>
      #include <string>
      int main() {
        assert(m::count(true) == 1 && m::count(false) == 0);
        assert(m::unwrapped(true) == 1);
        assert(m::made(false) == nullptr && (*m::made(true))[0] == 4);
        bool missing = false;
        try { (void)m::unwrapped(false); } catch (const std::logic_error& error) { missing = std::string(error.what()) == "missing value"; }
        assert(missing);
        return 0;
      }
      """);
  }

}
