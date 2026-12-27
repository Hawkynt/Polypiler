using System;
using System.Collections.Generic;
using System.Linq;
using NUnit.Framework;
using Polypiler.Core.Backends.VisualBasic;
using Polypiler.Core.Frontends.JavaScript;
using Polypiler.Core.IR;
using Polypiler.Tests.Backends.VisualBasic;
using Reqnroll;

namespace Polypiler.Tests.Acceptance.VisualBasic;

/// <summary>
/// The steps of <c>tests/features/lang/vb/be-vb-split-conditionals.feature</c> (#3300): a script through the
/// Visual Basic .NET backend, its refusal, or the file compiled by Roslyn's Visual Basic compiler and called.
/// </summary>
[Binding, Scope(Feature = "A conditional with statements in a branch in Visual Basic")]
public sealed class VisualBasicSplitConditionalSteps {

  private string _script = "";
  private string? _source;
  private IReadOnlyList<string> _refusals = [];

  /// <summary>The getter in a class, and <c>f</c>, which sets the key to [n, 2], changes what the getter returns and gives the key's first element.</summary>
  [Given("^the JavaScript getter \"(.*)\"$")]
  public void TheGetter(string getter) => this._script = $$"""
    class Cipher {
      constructor() { this._key = null; this.reads = 0; this.size = 0; }
      {{getter}}
      set key(bytes) { this._key = bytes ? [...bytes] : null; this.size = bytes ? bytes.length : 0; }
    }
    /** @param {number} n @returns {number} */
    export function f(n) { const c = new Cipher(); const none = c.key === null ? 1 : 0; c.key = [n, 2]; const read = c.key; read[0] = 99; const again = c.key; return none * 1000 + c.reads * 100 + again[0]; }
    """;

  [Given("^the JavaScript function \"(.*)\"$")]
  public void TheFunction(string body) => this._script = $$"""
    /** @param {number} n @returns {number} */
    export function f(n) { {{body}} }
    """;

  [When("^it is translated to \"(.*)\"$")]
  public void Translated(string name) {
    var profile = VisualBasicProfile.Parse(name);
    var imported = JavaScriptFrontend.Import("m.mjs", this._script);
    Assert.That(imported.Module, Is.Not.Null, string.Join("\n", imported.Diagnostics));
    var legalized = VisualBasicEmitter.Legalize(imported.Module!, () => throw new InvalidOperationException("no library is needed"), profile, FloatMode.Accurate);
    this._refusals = [.. IrBlockValues.Refusals(legalized, "visualbasic").Select(refusal => refusal.Code)];
    if (this._refusals.Count == 0)
      this._source = VbNetFixtures.Translate(imported.Module!, profile).Source;
  }

  [Then("^the file contains no \"(.*)\"$")]
  public void TheFileContainsNo(string text) => Assert.That(this._source, Is.Not.Null.And.Not.Contains(text));

  [Then("^a change of the array it returns does not change the key$")]
  public void TheKeyIsUnchanged() => this.Returns(7, 1207);

  [Then("^called with (\\d+) it returns (\\d+)$")]
  public void Returns(int argument, int expected)
    => Assert.That(VbNetFixtures.Procedure(VbNetFixtures.Load(this._source!), "f").Invoke(null, [(double)argument]), Is.EqualTo((double)expected), this._source);

  [Then("^the translation is refused with (PLY\\d{4})$")]
  public void Refused(string code) => Assert.That(this._refusals, Is.EqualTo(new[] { code }));

}
