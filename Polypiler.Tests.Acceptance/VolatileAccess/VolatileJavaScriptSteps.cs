using System;
using System.Linq;
using System.Text.RegularExpressions;
using NUnit.Framework;
using Polypiler.Core.Backends.JavaScript;
using Reqnroll;

namespace Polypiler.Tests.Acceptance.VolatileAccess;

/// <summary>The steps of <c>tests/features/lang/js/be-js-volatile.feature</c> (#2051).</summary>
[Binding, Scope(Feature = "Volatile accesses in JavaScript")]
public sealed class VolatileJavaScriptSteps(VolatileSource source) {

  private string _text = "";

  [When("^it is translated to JavaScript ES2017$")]
  public void Translated() {
    var profile = JavaScriptProfile.Parse("es2017");
    Assert.That(JavaScriptEmitter.Check(source.Module!, profile), Is.Empty);
    this._text = Polypiler.Backends.Testing.LegalizedJavaScript.Emit(source.Module!, profile).Single().Content;
  }

  /// <summary>The calls of the store helper in the function, and that the helper is Atomics.store.</summary>
  [Then("^the function calls Atomics.store twice$")]
  public void StoresTwice() {
    var start = this._text.IndexOf($"function {source.Function.Name}(", StringComparison.Ordinal);
    var body = this._text[start..this._text.IndexOf("\n}", start, StringComparison.Ordinal)];
    Assert.That(Regex.Count(body, @"\$astore\("), Is.EqualTo(2), this._text);
    Assert.That(this._text, Does.Contain("function $astore(array, index, value) {").And.Contain("  Atomics.store(array, index, value);"));
  }

}
