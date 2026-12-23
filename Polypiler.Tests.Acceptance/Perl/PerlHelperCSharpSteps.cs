using System;
using System.Reflection;
using NUnit.Framework;
using Polypiler.Backends.Testing;
using Polypiler.Core.Frontends.Perl;
using Polypiler.Core.Frontends.Perl.Semantics;
using Polypiler.Core.IR;
using Polypiler.Prototype.Testing;
using Reqnroll;

namespace Polypiler.Tests.Acceptance.Perl;

/// <summary>The steps of <c>tests/features/lang/pl/fe-pl-helpers-csharp.feature</c>.</summary>
[Binding, Scope(Feature = "Perl helpers compile cleanly in C#")]
public sealed class PerlHelperCSharpSteps {

  private IrModule? _module;
  private GeneratedCSharp? _compiled;
  private Exception? _failure;

  private GeneratedCSharp Compiled => this._compiled ?? throw new AssertionException("the translation did not compile: " + this._failure?.Message);

  /// <summary>The module of the sub, which the Perl frontend imports without a diagnostic.</summary>
  [Given("^the Perl sub \"(.*)\"$")]
  public void PerlSub(string sub) {
    var result = PerlFrontend.Import("t.pl", sub + "\n1;\n");
    Assert.That(result.Diagnostics, Is.Empty, string.Join("\n", result.Diagnostics));
    this._module = result.Module;
  }

  /// <summary>The C# of the module, compiled by Roslyn, which fails on any error or warning.</summary>
  [When("^it is translated to csharp and compiled with warnings as errors$")]
  public void Compile() {
    try {
      this._compiled = GeneratedCSharp.CompileSource(LegalizedCSharp.Emit(this._module!)[0].Content);
    } catch (InvalidOperationException failure) {
      this._failure = failure;
    }
  }

  /// <summary>No complaint of the compiler, and f's result for the text.</summary>
  [Then("^the compiler reports nothing and f\\(\"(.*)\"\\) returns (-?\\d+)$")]
  public void Returns(string text, long sum) {
    Assert.That(this._failure, Is.Null, this._failure?.Message);
    Assert.That(this.Compiled.Method("f").Invoke(null, [text]), Is.EqualTo(sum));
  }

  /// <summary>The refusal of the helper reaches the caller as the exception it throws.</summary>
  [Then("^f of a reference throws an InvalidCastException with the refusal message$")]
  public void Refused() {
    var thrown = Assert.Throws<TargetInvocationException>(() => this.Compiled.Method("f").Invoke(null, [new object()]));
    Assert.That(thrown!.InnerException, Is.InstanceOf<InvalidCastException>().With.Message.EqualTo(PerlHelpers.RefusedMessage));
  }

}
