using System.Linq;
using NUnit.Framework;
using Polypiler.Backends.Testing;
using Polypiler.Core.Frontends.JavaScript;
using Polypiler.Core.IR;

namespace Polypiler.Tests.Backends.Rust;

/// <summary>
/// A variable that names a field's array across a call that makes another object of its class and runs a closure
/// (#2670), in the shape of PBKDF1's <c>Result</c>: <c>const slt = this.salt;</c> lives across <c>deriveKey</c>, whose
/// hash creates an instance and absorbs through a callback. A constructor stores into the object it makes, and the
/// closure into another class, so nothing gives the salt another array while the variable lives: it is the field, its
/// cell borrowed where it is used. A closure or a constructor that does store the field keeps the refusal.
/// </summary>
[TestFixture]
public sealed class FieldStoreReachEmitTests {

  /// <summary>The shape, the salt the constructor gives where <c>SALT</c> stands.</summary>
  internal const string Source = """
    class Absorber {
      /** @param {function(uint8[]): void} process */
      constructor(process) { this.process = process; }
      /** @param {uint8[]} data @returns {void} */
      absorb(data) { this.process(data); }
    }
    class Hash {
      constructor() { /** @type {int32} */ this.h = 1; this.absorber = new Absorber((block) => { for (let i = 0; i < block.length; i++) this.h = (this.h * 31 + block[i]) | 0; }); }
      /** @param {uint8[]} data @returns {int32} */
      digest(data) { this.absorber.absorb(data); return this.h; }
    }
    class Kdf {
      constructor() { /** @type {uint8[]} */ this.salt = SALT; /** @type {int32} */ this.rounds = 2; }
      /** @param {uint8[]} s @returns {void} */
      setSalt(s) { this.salt = s; }
      /** @returns {int32} */
      count() { return this.rounds + this.salt.length; }
      /** @param {uint8[]} s @param {int32} n @returns {int32} */
      derive(s, n) { const fresh = new Kdf(); const hash = new Hash(); let h = hash.digest(s) + fresh.rounds; for (let i = 0; i < s.length; i++) h = (h * 7 + s[i] * n) | 0; return h; }
      /** @returns {int32} */
      result() {
        const slt = this.salt;
        const n = this.count();
        return this.derive(slt, n);
      }
    }
    /** @param {int32} k @returns {int32} */
    export function run(k) { const a = new Kdf(); const b = a; const r1 = (k % 2 == 0 ? a : b).result(); b.setSalt([k & 255, 4]); return (r1 * 7 + a.result()) | 0; }
    """;

  private const string Refused = "'a variable that names a field's array where the function touches the field otherwise while it lives'";

  internal static IrModule Module(string source, string salt = "[1, 2, 3]") => JavaScriptFrontend.Import("kdf.mjs", source.Replace("SALT", salt, System.StringComparison.Ordinal)).Module!;

  [TestCase("[]"), TestCase("[7]"), TestCase("[1, 2, 3]")]
  public void AVariableOfAFieldsArray_AcrossACallThatMakesAnObjectAndRunsAClosure_IsTheField(string salt) {
    var module = Module(Source, salt);
    Assert.That(RustCrates.Check(module), Is.Empty);
    Assert.That(RustCrates.ModuleText(RustCrates.Emit(module)), Does.Contain("self.derive(&self.salt.borrow(), n)"));
  }

  [Test]
  public void AClosureThatGivesTheFieldAnotherArray_KeepsTheRefusal() {
    var source = Source.Replace("const hash = new Hash();", "const hash = new Hash(); hash.absorber = new Absorber((block) => { this.salt = block; });", System.StringComparison.Ordinal);
    Assert.That(RustCrates.Check(Module(source)).Select(problem => problem.Message), Has.Some.Contain(Refused));
  }

  [Test]
  public void AConstructorThatGivesAnotherObjectsFieldAnArray_KeepsTheRefusal() {
    var source = Source.Replace("constructor() { /** @type {uint8[]} */ this.salt", "/** @param {Kdf} other */ constructor(other) { if (other) other.salt = [9]; /** @type {uint8[]} */ this.salt", System.StringComparison.Ordinal)
      .Replace("new Kdf()", "new Kdf(null)", System.StringComparison.Ordinal).Replace("const fresh = new Kdf(null);", "const fresh = new Kdf(this);", System.StringComparison.Ordinal);
    Assert.That(source, Does.Contain("new Kdf(this)").And.Contain("other.salt = [9]"));
    Assert.That(RustCrates.Check(Module(source)).Select(problem => problem.Message), Has.Some.Contain(Refused));
  }

  [Test]
  public void AFunctionValueOfAFunctionOrAClosureThatCallsAMethod_StoresWhatItRuns() {
    // The closure replaced by a function of the module and by a closure that calls the setter: both store the field.
    var named = Source.Replace("const hash = new Hash();", "const hash = new Hash(); hash.absorber = new Absorber(reset);", System.StringComparison.Ordinal)
      + "\n/** @param {uint8[]} block @returns {void} */\nfunction reset(block) { new Kdf().setSalt(block); }\n";
    Assert.That(RustCrates.Check(Module(named)).Select(problem => problem.Message), Has.Some.Contain(Refused));
    var calling = Source.Replace("const hash = new Hash();", "const hash = new Hash(); hash.absorber = new Absorber((block) => this.setSalt(block));", System.StringComparison.Ordinal);
    Assert.That(RustCrates.Check(Module(calling)).Select(problem => problem.Message), Has.Some.Contain(Refused));
  }

}
