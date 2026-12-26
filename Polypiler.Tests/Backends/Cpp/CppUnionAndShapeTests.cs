using System.Linq;
using System.Text.RegularExpressions;
using NUnit.Framework;
using Polypiler.Backends.Testing;
using Polypiler.Core.Backends.Cpp;
using Polypiler.Core.IR;
using static Polypiler.Tests.Backends.Cpp.CppTestHarness;

namespace Polypiler.Tests.Backends.Cpp;

/// <summary>
/// Closed unions and the records of shapes in C++ (#1603): a union is <c>std::variant</c> of its members,
/// its tag the index, an untested payload of another member <c>std::bad_cast</c>; a shape is a class held
/// by <c>std::shared_ptr</c>, so that two variables share one record as the map of its source is shared.
/// The cases of <see cref="UnionCases"/> and <see cref="ShapeCases"/>, compiled by g++ and run against the
/// interpreter in every standard.
/// </summary>
[TestFixture]
public sealed class CppUnionAndShapeTests {

  /// <summary>The driver: each call printed as the runners print it, <c>trap</c> for a <c>std::bad_cast</c>.</summary>
  private static string Driver(string header, string space, System.Collections.Generic.IEnumerable<string> calls) => $$"""
    #include "{{header}}"
    #include <cstdint>
    #include <iostream>
    #include <string>
    #include <typeinfo>
    using namespace {{space}};
    inline void show(bool v) { std::cout << (v ? "true" : "false"); }
    inline void show(const std::string& v) { std::cout << v; }
    inline void show(double v) { std::cout << v; }
    inline void show(std::int32_t v) { std::cout << v; }
    template <typename F> static void run(F f) {
      try { show(f()); } catch (const std::bad_cast&) { std::cout << "trap"; }
      std::cout << "\n";
    }
    int main() {
    {{string.Concat(calls.Select(call => $"  run([] {{ return {call}; }});\n"))}}  return 0;
    }
    """;

  /// <summary>The name the backend gives a function of the IR: snake case, <c>FourTag</c> as <c>four_tag</c>.</summary>
  private static string Snake(string name) => Regex.Replace(name, "(?<=[a-z0-9])([A-Z])", "_$1").ToLowerInvariant();

  private static string Emitted(IrModule module) => string.Concat(CppEmitter.Emit(module, CppProfile.Default).Select(file => file.Content));

  [Test]
  public void AUnion_IsAVariantReadByItsIndex() {
    var text = Emitted(UnionCases.Module());
    Assert.Multiple(() => {
      Assert.That(text, Does.Contain("std::variant<std::int32_t, std::string>"));
      Assert.That(text, Does.Contain("std::in_place_index<1>"));
      Assert.That(text, Does.Contain(".index())"));
      Assert.That(text, Does.Contain("ply_union_as<1>(").And.Contain("throw std::bad_cast();"), "an untested payload of another member");
      Assert.That(text, Does.Contain("std::get<1>("), "a tested payload");
    });
  }

  /// <summary>Test design 1–4: every kind of member - scalar, string, struct, object, optional - against the interpreter, in every standard.</summary>
  [Test, Category("Slow")]
  public void TheUnionCases_ComputeWhatTheInterpreterComputes() {
    var module = UnionCases.Module();
    var calls = UnionCases.Calls();
    var expected = string.Concat(calls.Select(call => UnionCases.Expected(module, call.Function, call.Arguments) + "\n"));
    var driver = Driver("unions.hpp", "unions", calls.Select(call => $"{Snake(call.Function)}({string.Join(", ", call.Arguments)})"));
    CompileAndRunAllStandards(module, driver, output => Assert.That(output.ReplaceLineEndings("\n"), Is.EqualTo(expected)));
  }

  /// <summary>Test design (#3015): a BigInt member, and lists and arrays of the union cleared with the Number 0, against the interpreter, in every standard.</summary>
  [Test, Category("Slow")]
  public void TheBigNumberCases_ComputeWhatTheInterpreterComputes() {
    var module = BigNumberUnionCases.Module();
    var calls = BigNumberUnionCases.Calls();
    var expected = string.Concat(calls.Select(call => UnionCases.Expected(module, call.Function, call.Arguments) + "\n"));
    var driver = Driver("big_unions.hpp", "big_unions", calls.Select(call => $"{Snake(call.Function)}({string.Join(", ", call.Arguments)})"));
    CompileAndRunAllStandards(module, driver, output => Assert.That(output.ReplaceLineEndings("\n"), Is.EqualTo(expected)));
  }

  /// <summary>A new array of a union of an integer, a double or a truth value first holds that member's zero in every element (#3015).</summary>
  [Test, Category("Slow")]
  public void TheFreshUnionArrays_ComputeWhatTheInterpreterComputes() {
    var module = FreshUnionCases.Module();
    var calls = FreshUnionCases.Calls();
    var expected = string.Concat(calls.Select(call => UnionCases.Expected(module, call.Function, call.Arguments) + "\n"));
    var driver = Driver("fresh_unions.hpp", "fresh_unions", calls.Select(call => $"{Snake(call.Function)}({string.Join(", ", call.Arguments)})"));
    CompileAndRunAllStandards(module, driver, output => Assert.That(output.ReplaceLineEndings("\n"), Is.EqualTo(expected)));
  }

  /// <summary>Test design 5: a record written through an alias is read through the original, as the IR shares it.</summary>
  [Test, Category("Slow")]
  public void TheShapes_ComputeWhatTheInterpreterComputes() {
    var calls = ShapeCases.Calls();
    var expected = string.Concat(calls.Select(call => ShapeCases.Expected(call) + "\n"));
    var driver = Driver("shapes.hpp", "shapes", calls.Select(call => $"{Snake(call.Function)}({(call.Argument is bool flag ? (flag ? "true" : "false") : call.Argument)})"));
    CompileAndRunAllStandards(ShapeCases.Module(), driver, output => Assert.That(output.ReplaceLineEndings("\n"), Is.EqualTo(expected)));
  }

  /// <summary>Two values of a union with a struct member are not compared: the struct's own <c>==</c> counts a NaN field equal to a NaN.</summary>
  [Test]
  public void ComparingAUnionWithAStructMember_IsRefused() {
    var union = IrType.Union(IrType.Struct(UnionCases.Point), IrType.String);
    var (a, b) = (new IrLocal("a", union), new IrLocal("b", union));
    var module = new IrModule("M", [new IrFunction("F", true, IrType.Bool, [a, b], [], new IrBlock([new IrReturn(new IrBinary(IrBinaryOp.Equal, new IrLocalRef(a), new IrLocalRef(b)))]))]) { Types = [UnionCases.Point] };
    Assert.That(CppEmitter.Check(module, CppProfile.Default).Select(problem => problem.ToString()), Has.Some.Contains("PLY1450").And.Some.Contains($"== of {union}"));
  }

}
