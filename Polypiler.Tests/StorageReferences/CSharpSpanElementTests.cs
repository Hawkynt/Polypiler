using System;
using System.Collections.Generic;
using System.Linq;
using NUnit.Framework;
using Polypiler.Backends.Testing;
using Polypiler.Core.Backends.JavaScript;
using Polypiler.Core.Backends.Python;
using Polypiler.Core.IR;
using Polypiler.Prototype.Testing;

namespace Polypiler.Tests.StorageReferences;

/// <summary>
/// Elements of spans passed by <c>ref</c>, <c>out</c> and <c>in</c> (#3873): the fixture
/// <c>tests/fixtures/prototype/references/SpanElements.cs</c> imported, run by the interpreter and written as C#
/// and compiled. The C# compiler's build of the fixture is the oracle.
/// </summary>
[TestFixture]
public sealed class CSharpSpanElementTests {

  private const string Fixture = "references/SpanElements";

  private static readonly Type _compiled = typeof(Polypiler.Fixtures.Prototype.References.SpanElements);

  /// <summary>Every call of the fixture: the first and the last index a part takes, both sides of the bounds, and the wraps of the numbers.</summary>
  private static readonly PrototypeCall[] _calls = [
    new("Words", [0u]), new("Words", [1u]), new("Words", [uint.MaxValue]), new("Same", [0]), new("Same", [int.MaxValue]), new("Part", [7]),
    new("Sliced", [0]), new("Sliced", [3]), new("Sliced", [5]),
    new("Model", [0]), new("Model", [5]), new("Model", [7]), new("OutAndIn", [255]), new("OutAndIn", [256]),
    new("Outside", [-1]), new("Outside", [0]), new("Outside", [1]), new("Outside", [2])
  ];

  private static IrModule Module => PrototypeFixture.Imported(Fixture);

  /// <summary>The outcome of every call, asked once and one after the other: <c>Outside</c> counts in a static field the cases would share (#4537).</summary>
  private static readonly Lazy<string[]> _outcomes = new(() => [.. _calls.Select(call => PrototypeFixture.InvokedOutcome(_compiled.GetMethod(call.Method)!, call))]);

  private static string Oracle(int call) => _outcomes.Value[call];

  private static IEnumerable<TestCaseData> Calls() => _calls.Select((call, index) => new TestCaseData(index).SetName($"{{m}}({call})"));

  /// <summary>Test design, happy path: the argument is the reference to the element of the view, by each mode.</summary>
  [TestCase("Words")]
  [TestCase("Sliced")]
  [TestCase("OutAndIn")]
  public void TheArgument_IsTheReferenceToTheElementOfTheView(string function) {
    var places = IrTree.Nodes(Module.Functions.Single(candidate => candidate.Name == function).Body).OfType<IrRef>().Select(reference => reference.Place).ToList();
    Assert.That(places, Is.Not.Empty.And.All.InstanceOf<IrArrayLoad>());
    Assert.That(places.Cast<IrArrayLoad>().Select(place => place.Array.Type.Kind), Is.All.EqualTo(IrTypeKind.Span));
  }

  /// <summary>Test design, boundaries and aliasing: the interpreter gives what the compiled fixture gives, traps included.</summary>
  [TestCaseSource(nameof(Calls))]
  public void TheInterpreter_AgreesWithTheCompiledFixture(int call)
    => Assert.That(PrototypeFixture.InterpretedOutcome(Module, _calls[call]), Is.EqualTo(Oracle(call)));

  /// <summary>Test design, order of the cases: the fixture counts in a static field, and cases that ask the oracle side by side get the one answer (#4537).</summary>
  [Test]
  public void TheOracle_GivesOneAnswer_ToCasesThatRunSideBySide() {
    var outside = Enumerable.Range(0, _calls.Length).Where(call => _calls[call].Method == "Outside").ToArray();
    var asked = Enumerable.Range(0, 20_000).AsParallel().WithDegreeOfParallelism(8).Select(at => (Call: at % outside.Length, Outcome: Oracle(outside[at % outside.Length]))).Distinct();
    Assert.That(asked, Is.EquivalentTo(new[] { (0, "-101"), (1, "110"), (2, "11"), (3, "-101") }));
  }

  /// <summary>The C# backend writes the reference as the source has it, and the compiled result gives what the fixture gives.</summary>
  [Test]
  public void CSharp_AgreesWithTheCompiledFixture() {
    var text = LegalizedCSharp.Emit(Module)[0].Content;
    Assert.That(text, Does.Contain("Mix(ref s[0], ref s[1])").And.Contain("out b[1]").And.Contain("in d[1]"));
    var generated = GeneratedCSharp.CompileSource(text);
    Assert.That(_calls.Select(generated.Outcome), Is.EqualTo(_outcomes.Value));
  }

  /// <summary>The boxing targets capture the span in the closures of the box, which no function takes as a parameter.</summary>
  [Test]
  public void JavaScriptAndPython_CaptureTheSpan() {
    Assert.That(LegalizedJavaScript.Check(Module, JavaScriptProfile.Default), Is.Empty);
    Assert.That(PythonEmitter.Check(Module, PythonProfile.Default), Is.Empty);
    Assert.That(LegalizedJavaScript.Emit(Module).Single().Content, Does.Contain("$get(s, 0)").And.Contain("$set(s, 0, value)"));
  }

  /// <summary>Test design, error: an element of a read-only span is a value; C# passes it <c>in</c>, and so does the module.</summary>
  [Test]
  public void AnElementOfAReadOnlySpan_IsPassedInAsAValue() {
    var module = PrototypeFixture.Import("ReadOnly.cs", PrototypeFixture.Wrap("private static int Peek(in int x) => x * 2; public static int F(System.ReadOnlySpan<int> s) => Peek(in s[1]);"));
    var call = IrTree.Nodes(module.Functions.Single(function => function.Name == "F").Body).OfType<IrCall>().Single();
    Assert.That(call.Arguments.Single(), Is.InstanceOf<IrArrayLoad>());
    Assert.That(IrInterpreter.Call(module, "F", [new[] { 3, 4 }]), Is.EqualTo(8));
  }

}
