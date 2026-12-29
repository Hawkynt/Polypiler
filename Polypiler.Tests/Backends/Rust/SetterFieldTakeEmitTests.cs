using System.Linq;
using NUnit.Framework;
using Polypiler.Backends.Testing;
using Polypiler.Core.Frontends.JavaScript;

namespace Polypiler.Tests.Backends.Rust;

/// <summary>
/// A field saved in a variable, replaced through a setter and stored back (#4081, asymmetric/dilithium.js's <c>Verify</c>): a
/// direct call of a method whose first touch of the field - itself or through what it calls - is a store with a value that does
/// not touch it gives the field another array, so the variable takes the old one out of the field, as a store of the field
/// itself does (#2549). A setter that touches the field before it stores, by a helper, its stored value or another variable of
/// the object, stays refused, as the variable would see the field emptied.
/// </summary>
[TestFixture]
public sealed class SetterFieldTakeEmitTests {

  private const string Source = """
    class I {
      constructor() {
        /** @type {uint8[]|null} */
        this._s = null;
      }
      /** @param {uint8[]} b */
      set s(b) { this._s = b ? b.slice() : null; }
      /** @returns {int32} */
      result() { return this._s ? this._s[0] : -1; }
      /** @param {uint8[]} b @returns {boolean} */
      verify(b) { const prev = this._s; this.s = b; const v = this.result() === 1; this._s = prev; return v; }
    }
    /** @param {int32} k @returns {int32} */
    export function run(k) { const i = new I(); i.s = new Uint8Array([k]); const a = i.verify(new Uint8Array([1])); return (a ? 10 : 0) + i.result(); }
    """;

  private const string Refusal = "'a variable that names a field's array where the function touches the field otherwise while it lives'";

  private static string[] Problems(string setter)
    => [.. RustCrates.Check(JavaScriptFrontend.Import("setter.mjs", Source.Replace("set s(b) { this._s = b ? b.slice() : null; }", setter, System.StringComparison.Ordinal)).Module!)
      .Select(problem => problem.Message)];

  [Test]
  public void ASetterThatStoresFirst_LetsTheVariableTakeTheArray() => Assert.That(Problems("set s(b) { this._s = b ? b.slice() : null; }"), Is.Empty);

  [Test]
  public void ADirectStoreBeforeTheSetter_StaysTheStoreThatFreesTheField()
    => Assert.That(RustCrates.Check(JavaScriptFrontend.Import("store.mjs", Source.Replace("const prev = this._s; this.s = b;", "const prev = this._s; this._s = b.slice(); this.s = b;", System.StringComparison.Ordinal)).Module!), Is.Empty);

  [TestCase("set s(b) { this.check(); this._s = b ? b.slice() : null; }\n  /** @returns {int32} */\n  check() { return this._s ? this._s.length : 0; }", TestName = "ASetterThatCallsAHelperReadingTheFieldFirst_IsRefused")]
  [TestCase("set s(b) { this._s = this._s ? b.slice() : b; }", TestName = "ASetterWhoseStoredValueReadsTheField_IsRefused")]
  [TestCase("set s(b) { const me = this; const n = me._s ? 1 : 0; this._s = n > 2 ? null : b.slice(); }", TestName = "ASetterThatReadsTheFieldThroughAnotherVariableFirst_IsRefused")]
  public void ASetterThatTouchesTheFieldBeforeItStores(string setter) => Assert.That(Problems(setter), Has.Some.Contain(Refusal));

}
