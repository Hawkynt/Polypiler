using System;
using System.IO;
using System.Linq;
using NUnit.Framework;
using Polypiler.Backends.Testing;
using Polypiler.Core.Frontends.JavaScript;
using Polypiler.Prototype.Testing;
using Polypiler.Tests.Acceptance.Infra;

namespace Polypiler.Tests.Acceptance.Prototype;

/// <summary>
/// Classes of JavaScript with a member <c>_name</c> whose base class has a private member <c>#name</c> (#4741),
/// written for every level: <c>node</c> runs the source and each translation, and the outcomes are equal.
/// </summary>
[TestFixture, Category("Acceptance"), Category("EndToEnd")]
[Layer("core")]
public sealed class JavaScriptPrivateNamesakeTests {

  private const string Fields = """
    class P {
      /** @type {number} */ #z;
      /** @param {int32} n */
      constructor(n) { this.#z = n * 2; }
      /** @returns {number} */
      own() { this.#z += 1; return this.#z; }
    }
    class Q extends P {
      /** @type {number} */ _z;
      /** @param {int32} n */
      constructor(n) { super(n); this._z = n * 5; }
      /** @returns {number} */
      mine() { this._z += 2; return this._z; }
    }
    /** @param {int32} a @returns {number} */
    export function f(a) { const q = new Q(a + 1); return q.own() * 10000 + q.mine() * 100 + q.own() + q.mine(); }
    """;

  private const string Methods = """
    class P {
      /** @type {number} */ n;
      /** @param {int32} n */
      constructor(n) { this.n = n; }
      /** @param {int32} k @returns {number} */
      #step(k) { return this.n + k; }
      /** @returns {number} */
      own() { return this.#step(3); }
    }
    class Q extends P {
      /** @param {int32} n */
      constructor(n) { super(n); }
      /** @param {int32} k @returns {number} */
      _step(k) { return this.n * k; }
      /** @returns {number} */
      mine() { return this._step(7); }
    }
    /** @param {int32} a @returns {number} */
    export function f(a) { const q = new Q(a + 1); return q.own() * 1000 + q.mine(); }
    """;

  private const string Specialisations = """
    class P {
      /** @param {string|uint8[]} v @returns {int32} */
      #hid(v) { return typeof v === 'string' ? v.length : v.length * 3; }
      /** @param {int32} a @returns {number} */
      own(a) { return this.#hid([a]) + this.#hid("abc"); }
    }
    class Q extends P {
      /** @param {string|uint8[]} v @returns {int32} */
      _hid(v) { return typeof v === 'string' ? v.length * 10 : v.length * 5; }
      /** @param {int32} a @returns {number} */
      mine(a) { return this._hid([a]) + this._hid("abc"); }
    }
    /** @param {int32} a @returns {number} */
    export function f(a) { const q = new Q(); return q.own(a) * 1000 + q.mine(a); }
    """;

  private static readonly PrototypeCall[] _calls = [new("f", [0]), new("f", [1]), new("f", [5])];

  private string _directory = "";

  [SetUp]
  public void CreateWorkingDirectory() {
    this._directory = Path.Combine(Path.GetTempPath(), "polypiler-" + Guid.NewGuid().ToString("N"));
    Directory.CreateDirectory(this._directory);
  }

  [TearDown]
  public void DeleteWorkingDirectory() => Directory.Delete(this._directory, true);

  [Test]
  public void ABaseAndADerivedClass_ComputeWhatNodeComputes(
    [Values(nameof(Fields), nameof(Methods), nameof(Specialisations))] string members,
    [Values("es5", "es2015", "es2017", "es2020", "es2022")] string level) {
    var source = members switch { nameof(Fields) => Fields, nameof(Methods) => Methods, _ => Specialisations };
    File.WriteAllText(Path.Combine(this._directory, "source.mjs"), source);
    var expected = Toolchain.NodeOutcomes(this._directory, "source.mjs", _calls);
    var result = JavaScriptFrontend.Import("snippet.js", source);
    Assert.That(result.Module, Is.Not.Null, string.Join(Environment.NewLine, result.Diagnostics));
    Assert.That(_calls.Select(call => PrototypeFixture.InterpretedOutcome(result.Module!, call)), Is.EqualTo(expected), "interpreter");
    var profile = ProfileCase.Of(["--profile", level]);
    var text = LegalizedJavaScript.Emit(result.Module!, profile.Parsed).Single().Content;
    var file = "translated" + profile.Parsed.Extension;
    File.WriteAllText(Path.Combine(this._directory, file), text);
    Assert.That(Toolchain.NodeOutcomes(this._directory, file, _calls, false, profile.Mode, profile.Global), Is.EqualTo(expected), text);
  }

}
