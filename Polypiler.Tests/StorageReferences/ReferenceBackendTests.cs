using System;
using System.Collections.Generic;
using System.Linq;
using NUnit.Framework;
using Polypiler.Backends.Testing;
using Polypiler.Core;
using Polypiler.Core.Backends.Batch;
using Polypiler.Core.Backends.Cpp;
using Polypiler.Core.Backends.CSharp;
using Polypiler.Core.Backends.Go;
using Polypiler.Core.Backends.JavaScript;
using Polypiler.Core.Backends.Jvm;
using Polypiler.Core.Backends.Kotlin;
using Polypiler.Core.Backends.Msil;
using Polypiler.Core.Backends.Perl;
using Polypiler.Core.Backends.PowerBasic;
using Polypiler.Core.Backends.Python;
using Polypiler.Core.Backends.Rust;
using Polypiler.Core.Backends.VBScript;
using Polypiler.Core.Backends.VisualBasic;
using Polypiler.Core.IR;
using static Polypiler.Tests.StorageReferences.ReferenceModules;

namespace Polypiler.Tests.StorageReferences;

/// <summary>
/// What the backends without a form of references to storage do with them (#1997, ADR 0013): each refuses
/// every function that takes, binds, reads or writes one, by name, rather than write a reference parameter
/// as a value or drop a write through one. C# writes them natively, JavaScript and Python as the accessor
/// box: they take every one of these functions.
/// </summary>
[TestFixture]
public sealed class ReferenceBackendTests {

  private static readonly IrLocal _a = new("a", IrType.I32);

  /// <summary>The helpers of <see cref="ReferenceModules"/> and a function <c>F</c> that passes a local by reference.</summary>
  private static IrModule Referencing() => Module(Entry("F", [_a], new IrDeclare(_a, I32(1)), Call("Inc", Ref(_a)), new IrReturn(new IrLocalRef(_a))));

  /// <summary>The functions of <see cref="Referencing"/> that use references: every one of them.</summary>
  private static readonly string[] _functions = ["Inc", "Both", "Look", "Half", "Twice", "Ignore", "F"];

  private static IEnumerable<TestCaseData> Refusals() {
    TestCaseData Case(string name, Func<IrModule, IReadOnlyList<Diagnostic>> check, string first) => new TestCaseData(check, first).SetName(name);

    yield return Case("Cpp", module => CppEmitter.Check(module), $"{CppEmitter.UnsupportedConstructCode}: construct 'reference to storage' cannot be emitted as C++ (function Inc)");
    yield return Case("Go", module => GoEmitter.Check(module, GoProfile.Default),
      $"{GoEmitter.Inexpressible}: 'reference to storage' cannot be expressed in Go profile '{GoProfile.Default.Name}' (function Inc)");
    yield return Case("Kotlin", module => KotlinEmitter.Check(module, KotlinProfile.Default),
      $"{KotlinEmitter.Inexpressible}: 'reference to storage' cannot be expressed in Kotlin profile '{KotlinProfile.Default.Name}' (function Inc)");
    yield return Case("VisualBasic", module => VisualBasicEmitter.Check(module, VisualBasicProfile.Default),
      $"{VisualBasicEmitter.Inexpressible}: 'reference to storage' cannot be expressed in Visual Basic profile '{VisualBasicProfile.Default.Name}' (function Inc)");
    yield return Case("PowerBasic", module => PowerBasicEmitter.Check(module, PowerBasicProfile.Default),
      $"{PowerBasicEmitter.Inexpressible}: 'reference to storage' cannot be expressed in PowerBASIC profile '{PowerBasicProfile.Default.Name}' (function Inc)");
    yield return Case("Rust", module => RustEmitter.Check(module, RustProfile.Default),
      $"{RustEmitter.Inexpressible}: 'reference to storage' cannot be expressed in Rust profile '{RustProfile.Default.Name}' (in function Inc)");
    yield return Case("Perl", module => PerlEmitter.Check(module), $"{PerlEmitter.OperationUnsupportedCode}: operation 'reference to storage' cannot be emitted as Perl (function Inc)");
    yield return Case("Batch", BatchEmitter.Check, "PLY2850: 'reference to storage in Inc' cannot be emitted for the cmd Batch profile");
    yield return Case("DosBatch", DosBatchEmitter.Check, "PLY2851: 'reference to storage in Inc' cannot be emitted for the dos622 Batch profile");
    yield return Case("Msil", module => MsilEmitter.Check(module), $"{MsilEmitter.UnsupportedConstructCode}: construct 'reference to storage' is not supported by the MSIL backend (function Inc)");
    yield return Case("Jvm", module => JvmEmitter.Check(module), $"{JvmEmitter.UnsupportedConstructCode}: a reference to storage in function 'Inc' is not supported by the JVM backend");
    yield return Case("VBScript", module => VBScriptEmitter.Check(module), $"{VBScriptEmitter.UnsupportedConstructCode}: construct 'reference to storage' cannot be emitted as VBScript (function Inc)");
  }

  /// <summary>Test design, native target and boxing targets: C#, JavaScript and Python take every function that uses a reference.</summary>
  [Test]
  public void CSharpJavaScriptAndPython_TakeEveryFunctionThatUsesAReference() {
    Assert.That(CSharpEmitter.Check(Referencing(), CSharpProfile.Default), Is.Empty);
    Assert.That(LegalizedJavaScript.Check(Referencing(), JavaScriptProfile.Default), Is.Empty);
    Assert.That(PythonEmitter.Check(Referencing(), PythonProfile.Default), Is.Empty);
  }

  private static string Text(Diagnostic problem) => problem.Cause is null ? $"{problem.Code}: {problem.Message}" : $"{problem.Code}: {problem.Message} ({problem.Cause})";

  /// <summary>Test design: each backend refuses each function that uses references, by name; the module without them it does not refuse for them.</summary>
  [TestCaseSource(nameof(Refusals))]
  public void ABackend_RefusesEveryFunctionThatUsesAReference(Func<IrModule, IReadOnlyList<Diagnostic>> check, string first) {
    var problems = check(Referencing());
    Assert.That(Text(problems[0]), Is.EqualTo(first));
    Assert.That(problems, Has.Count.EqualTo(_functions.Length));
    foreach (var function in _functions)
      Assert.That(problems.Select(Text), Has.Some.Contains($"{function}"));

    var plain = new IrModule("M", [Entry("F", [_a], new IrDeclare(_a, I32(1)), new IrReturn(new IrLocalRef(_a)))]);
    Assert.That(check(plain).Select(Text), Has.None.Contains("reference to storage"));
  }

}
