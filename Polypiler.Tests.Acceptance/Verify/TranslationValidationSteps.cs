using System;
using System.Collections.Generic;
using System.Linq;
using NUnit.Framework;
using Polypiler.Core.IR;
using Polypiler.Core.Optimize;
using Polypiler.Core.Optimize.Passes;
using Polypiler.Core.Recognize;
using Polypiler.Core.Verification.Validation;
using Polypiler.Prototype.Testing;
using Polypiler.Tests.Verification.Validation.Support;
using Reqnroll;

namespace Polypiler.Tests.Acceptance.Verify;

/// <summary>
/// The steps of <c>tests/features/infra/ver-translation-validation.feature</c> (#2240): rewrites run with a
/// <see cref="TranslationValidator"/>, whose oracle is Z3 and not the optimizer's rules.
/// </summary>
[Binding, Scope(Feature = "Translation validation of rewrites")]
public sealed class TranslationValidationSteps {

  private IrModule _module = null!;
  private OptimizationResult? _result;
  private TranslationValidationException? _failure;
  private readonly List<(string Fixture, string Plain, string Validated)> _translations = [];

  /// <summary>A function of one parameter <c>x</c> that returns the expression.</summary>
  [Given("^the expression \"([^\"]+)\" over (u8|u16|u32|u64|i32|i64)$")]
  public void Expression(string expression, string type) => this._module = RewriteValidationFixtures.Snippet($"public static {CSharp(type)} F({CSharp(type)} x) => {expression};");

  /// <summary>Runs constant folding over the function, validated.</summary>
  [When("^O0001 folds it with rewrite validation on$")]
  public void Folds() => this._result = RewriteValidationFixtures.Pipeline(this._module, new RewriteValidationFixtures.EveryFunction(new O0001ConstantFolding()), new TranslationValidator());

  /// <summary>The one rewrite got the verdict.</summary>
  [Then("^the validator reports \"(proved|tested)\" for the rewrite$")]
  public void Reports(string verdict) {
    Assert.That(this._result!.Applications.Select(application => application.Id), Does.Contain("O0001"));
    Assert.That(this._result.Validations.Select(validation => validation.Evidence), Is.EqualTo(new[] { verdict == "proved" ? RewriteEvidence.Proved : RewriteEvidence.Tested }));
  }

  /// <summary>The wrong test rule and a function it applies to.</summary>
  [Given("^a test rule that rewrites \"x / 2\" over i32 to \"x >> 1\"$")]
  public void WrongRule() => this._module = RewriteValidationFixtures.Snippet("public static int F(int x) => x / 2;");

  /// <summary>Runs the wrong rule, validated, and keeps the failure.</summary>
  [When("^it runs with rewrite validation on$")]
  public void Runs() {
    try {
      this._result = RewriteValidationFixtures.Pipeline(this._module, new RewriteValidationFixtures.HalvingByShift(), new TranslationValidator());
    } catch (TranslationValidationException exception) {
      this._failure = exception;
    }
  }

  /// <summary>The failure is PLY0309, and its counterexample names the input.</summary>
  [Then("^PLY0309 is reported with a counterexample x = (-?\\d+)$")]
  public void Refuted(int value) {
    Assert.That(this._failure, Is.Not.Null, "the wrong rewrite was not caught");
    Assert.That(this._failure!.Diagnostic.Code, Is.EqualTo("PLY0309"));
    Assert.That(this._failure.Diagnostic.Message, Does.StartWith($"rewrite by 'T0001' in 'F' is not equivalent: x = {value} "));
  }

  /// <summary>Nothing to load: the fixtures are those of the prototype.</summary>
  [Given("^every prototype fixture$")]
  public void EveryFixture() => Assert.That(PrototypeFixture.Names, Is.Not.Empty);

  /// <summary>Translates each fixture to C# twice.</summary>
  [When("^it is translated with and without rewrite validation$")]
  public void Translated() {
    foreach (var fixture in PrototypeFixture.Names)
      this._translations.Add((fixture, RewriteValidationFixtures.Translate(fixture, null).Text, RewriteValidationFixtures.Translate(fixture, new TranslationValidator()).Text));
  }

  /// <summary>Each fixture's two translations are the same text.</summary>
  [Then("^the outputs are identical$")]
  public void Identical() => Assert.Multiple(() => {
    foreach (var (fixture, plain, validated) in this._translations)
      Assert.That(validated, Is.EqualTo(plain), fixture);
  });

  private static string CSharp(string type) => type switch {
    "u8" => "byte",
    "u16" => "ushort",
    "u32" => "uint",
    "u64" => "ulong",
    "i32" => "int",
    "i64" => "long",
    _ => throw new ArgumentOutOfRangeException(nameof(type), type, "no C# type")
  };

}
