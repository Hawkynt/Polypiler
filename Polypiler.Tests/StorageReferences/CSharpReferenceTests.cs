using System;
using System.Collections.Generic;
using System.Linq;
using NUnit.Framework;
using Polypiler.Backends.Testing;
using Polypiler.Core;
using Polypiler.Core.Backends.CSharp;
using Polypiler.Core.Backends.JavaScript;
using Polypiler.Core.Backends.Python;
using Polypiler.Core.IR;
using Polypiler.Prototype.Testing;

namespace Polypiler.Tests.StorageReferences;

/// <summary>
/// <c>ref</c>, <c>out</c> and <c>in</c> of the C# frontend and the backends that write them (#1997 step 2,
/// ADR 0013): the fixture <c>tests/fixtures/prototype/references/StorageReferences.cs</c> imported, run by
/// the interpreter, written as C# with real references and compiled, and checked by the JavaScript and
/// Python backends, which write the accessor box. The C# compiler's build of the fixture is the oracle.
/// </summary>
[TestFixture]
public sealed class CSharpReferenceTests {

  private const string Fixture = "references/StorageReferences";

  private static readonly Type _compiled = typeof(Polypiler.Fixtures.Prototype.References.StorageReferences);

  /// <summary>Every call of the fixture: each place, the aliasing, out and in, and the bounds trap where a reference is bound.</summary>
  private static readonly PrototypeCall[] _calls = [
    new("Local", [1]), new("Local", [-5]), new("Element", [0]), new("Element", [1]), new("Element", [2]),
    new("Field", [4]), new("Static", [3]), new("Aliased", [1]), new("Out", [9]), new("Out", [8]), new("Out", [-3]),
    new("In", [5]), new("Outside", [2]), new("Outside", [-1]), new("Outside", [1])
  ];

  private static IrModule Module => PrototypeFixture.Imported(Fixture);

  private static IrFunction Function(IrModule module, string name) => module.Functions.Single(function => function.Name == name);

  private static string Oracle(PrototypeCall call) => PrototypeFixture.InvokedOutcome(_compiled.GetMethod(call.Method)!, call);

  private static IEnumerable<TestCaseData> Calls() => _calls.Select((call, index) => new TestCaseData(index).SetName($"{{m}}({call})"));

  /// <summary>Test design, equivalence of the modes: each parameter keeps the mode it was declared with, the others are values.</summary>
  [Test]
  public void TheParameters_KeepTheirModes() {
    var module = Module;
    Assert.That(IrVerifier.Verify(module), Is.Empty);
    Assert.That(Function(module, "Inc").Parameters.Select(parameter => parameter.Mode), Is.EqualTo(new[] { IrLocalMode.Ref }));
    Assert.That(Function(module, "AddBoth").Parameters.Select(parameter => parameter.Mode), Is.EqualTo(new[] { IrLocalMode.Ref, IrLocalMode.Ref }));
    Assert.That(Function(module, "Halve").Parameters.Select(parameter => parameter.Mode), Is.EqualTo(new[] { IrLocalMode.Value, IrLocalMode.Out }));
    Assert.That(Function(module, "Peek").Parameters.Select(parameter => parameter.Mode), Is.EqualTo(new[] { IrLocalMode.In }));
    Assert.That(Function(module, "Local").Parameters.Select(parameter => parameter.Mode), Is.EqualTo(new[] { IrLocalMode.Value }));
  }

  /// <summary>Test design, happy path: the argument of each kind of place is the reference to that place; a reference parameter is passed on as itself.</summary>
  [TestCase("Local", typeof(IrLocalRef))]
  [TestCase("Element", typeof(IrArrayLoad))]
  [TestCase("Field", typeof(IrFieldLoad))]
  [TestCase("Static", typeof(IrGlobalRef))]
  [TestCase("IncTwice", typeof(IrRefLoad))]
  public void TheArgument_IsTheReferenceToThePlace(string function, Type place) {
    var reference = IrTree.Nodes(Function(Module, function).Body).OfType<IrRef>().First();
    Assert.That(reference.Place, Is.TypeOf(place));
  }

  /// <summary>An <c>in</c> argument that is no place is the value, which the call reads as a variable of its own.</summary>
  [Test]
  public void AValuePassedIn_IsTheValue() {
    var call = IrTree.Nodes(Function(Module, "In").Body).OfType<IrCall>().Last();
    Assert.That(call.Arguments.Single(), Is.TypeOf<IrBinary>());
  }

  /// <summary>Every call has one outcome in the interpreter and in the fixture as the C# compiler built it.</summary>
  [TestCaseSource(nameof(Calls))]
  public void TheInterpreter_AgreesWithTheCompiledFixture(int call)
    => Assert.That(PrototypeFixture.InterpretedOutcome(Module, _calls[call]), Is.EqualTo(Oracle(_calls[call])));

  /// <summary>The C# backend writes real references: the parameters with their keywords and each argument with the keyword of its parameter.</summary>
  [Test]
  public void CSharp_WritesRealReferences() {
    var text = LegalizedCSharp.Emit(Module)[0].Content;
    Assert.That(text, Does.Contain("void Inc(ref int x)").And.Contain("bool Halve(int value, out int half)").And.Contain("int Peek(in int value)"));
    Assert.That(text, Does.Contain("Inc(ref local)").And.Contain("Inc(ref values[index])").And.Contain("Inc(ref cell.Value)").And.Contain("Inc(ref x)"));
    Assert.That(text, Does.Contain("AddBoth(ref local, ref local)").And.Contain("Peek(in local)"));
    Assert.That(text, Does.Not.Contain("class Reference"));
  }

  /// <summary>Every call has one outcome in the C# the backend wrote, compiled, and in the fixture as the C# compiler built it.</summary>
  [Test]
  public void CSharp_AgreesWithTheCompiledFixture() {
    var generated = GeneratedCSharp.CompileSource(LegalizedCSharp.Emit(Module)[0].Content);
    Assert.That(_calls.Select(generated.Outcome), Is.EqualTo(_calls.Select(Oracle)));
  }

  /// <summary>The boxing targets take the module: no exported function takes a parameter by reference.</summary>
  [Test]
  public void JavaScriptAndPython_TakeTheModule() {
    Assert.That(LegalizedJavaScript.Check(Module, JavaScriptProfile.Default), Is.Empty);
    Assert.That(PythonEmitter.Check(Module, PythonProfile.Default), Is.Empty);
    Assert.That(LegalizedJavaScript.Emit(Module).Single().Content, Does.Contain("class Reference").And.Contain("x.set("));
  }

  /// <summary>The setter of a reference to a static field is a nested function that assigns the module's variable, so Python needs its <c>global</c>.</summary>
  [Test]
  public void Python_DeclaresTheGlobalTheSetterAssigns() {
    // Total reads the field too, so it stays the module's variable rather than a local of Static (O0389).
    var text = PythonFixtures.Translate(PrototypeFixture.Wrap("private static int _total; private static void Inc(ref int x) => x++; "
      + "public static int Static(int start) { _total = start; Inc(ref _total); return _total; } public static int Total() => _total;"), "Global.cs").Source!;
    Assert.That(text, Does.Contain("    def _lambda(value: int) -> None:\n        global _total\n        _total = value\n"));
  }

  /// <summary>Test design, equivalence of the targets: an exported function that takes a parameter by ref or out is refused by name where there is no reference.</summary>
  [Test]
  public void AnExportedReferenceParameter_IsRefusedByTheBoxingTargets() {
    var module = PrototypeFixture.Import("Exported.cs", PrototypeFixture.Wrap("public static void Inc(ref int x) => x++; public static int F() { var a = 1; Inc(ref a); return a; }"));
    Assert.That(Text(LegalizedJavaScript.Check(module, JavaScriptProfile.Default)),
      Is.EqualTo(new[] { $"{JavaScriptEmitter.Inexpressible}: 'ref or out parameter of an exported function' cannot be expressed in JavaScript profile '{JavaScriptProfile.Default.LevelName}' (function Inc)" }));
    Assert.That(Text(PythonEmitter.Check(module, PythonProfile.Default)),
      Is.EqualTo(new[] { $"{PythonEmitter.Inexpressible}: 'ref or out parameter of an exported function' cannot be expressed in Python profile '{PythonProfile.Default.Name}' (function Inc)" }));
    Assert.That(LegalizedCSharp.Check(module), Is.Empty);
  }

  /// <summary>An exported function that takes a parameter in keeps its native signature on the boxing targets and calls its implementation.</summary>
  [Test]
  public void AnExportedInParameter_KeepsItsSignature() {
    var module = PrototypeFixture.Import("Exported.cs", PrototypeFixture.Wrap("public static int Peek(in int x) => x * 2; public static int F(int a) => Peek(in a) + Peek(a + 1);"));
    var text = LegalizedJavaScript.Emit(module).Single().Content;
    Assert.That(text, Does.Contain("export function Peek(x)").And.Contain("function PeekRefs(x)"));
    Assert.That(IrInterpreter.Call(module, "F", [3]), Is.EqualTo(14));
  }

  /// <summary>Test design, boundary of the profiles: <c>in</c> needs C# 7.2, so net4.6 refuses it by name; net4.8 writes it.</summary>
  [Test]
  public void InBeforeCSharp72_IsRefused() {
    var module = Module;
    Assert.That(Text(LegalizedCSharp.Check(module, CSharpProfile.Net46)), Is.EqualTo(new[] { $"{CSharpEmitter.Inexpressible}: 'in parameter' cannot be expressed in C# profile 'net4.6' (function Peek)" }));
    Assert.That(LegalizedCSharp.Check(module, CSharpProfile.Net48), Is.Empty);
  }

  /// <summary>A reference to an element of a list has no C# form (CS0206); the backend refuses it by name.</summary>
  [Test]
  public void AReferenceToAListElement_IsRefusedByCSharp() {
    var list = new IrLocal("list", IrType.List(IrType.I32));
    var element = new IrCollection(IrCollectionOp.ListGet, IrType.I32, [new IrLocalRef(list), new IrConst(IrType.I32, 0)]);
    var module = ReferenceModules.Module(ReferenceModules.Entry("F", [list],
      new IrDeclare(list, new IrCollection(IrCollectionOp.ListNew, list.Type, [])),
      new IrExprStmt(new IrCollection(IrCollectionOp.ListAdd, IrType.Void, [new IrLocalRef(list), new IrConst(IrType.I32, 4)])),
      ReferenceModules.Call("Inc", ReferenceModules.Ref(element)),
      new IrReturn(element)));
    Assert.That(Text(LegalizedCSharp.Check(module)), Is.EqualTo(new[] { $"{CSharpEmitter.Inexpressible}: 'reference to an element of a list' cannot be expressed in C# profile '{CSharpProfile.Default.Name}' (function F)" }));
  }

  /// <summary>The effect query reports the write through the reference to the static field and to the elements of the array.</summary>
  [Test]
  public void TheEffectQuery_ReportsTheWriteToThePlace() {
    var module = Module;
    Assert.That(IrEffectQuery.Of(module, "Static").Writes, Does.Contain(new IrPlace(IrPlaceKind.Global, "_total")));
    Assert.That(IrEffectQuery.Of(module, "Inc").Writes, Is.EquivalentTo(new[] { new IrPlace(IrPlaceKind.Referent, "x") }));
  }

  /// <summary>Test design, error path: what the frontend still refuses, by name.</summary>
  [TestCase("static int F(int a) { return Twice(ref a); } static int Twice(ref int x) { var y = x > 0 ? x++ : 0; return y; }", "a step of a parameter passed by reference whose value is used")]
  [TestCase("static int F() { var a = new int[1]; ref int r = ref a[0]; r = 2; return a[0]; }", "a ref expression")]
  public void WhatTheFrontendRefuses_IsNamed(string methods, string message) {
    var result = Core.Frontends.CSharp.CSharpFrontend.Import("Refused.cs", PrototypeFixture.Wrap(methods));
    Assert.That(result.Diagnostics, Is.Not.Empty);
    Assert.That(string.Join("\n", result.Diagnostics), Does.Contain(message));
  }

  private static string[] Text(IReadOnlyList<Diagnostic> problems)
    => [.. problems.Select(problem => problem.Cause is null ? $"{problem.Code}: {problem.Message}" : $"{problem.Code}: {problem.Message} ({problem.Cause})")];

}
