using System;
using System.Collections.Generic;
using System.Linq;
using NUnit.Framework;
using Polypiler.Backends.Testing;
using Polypiler.Core.Backends.Go;
using Polypiler.Core.Frontends.JavaScript;
using Polypiler.Core.IR;
using Polypiler.Prototype.Testing;
using Polypiler.Tests.Acceptance.Infra;
using Polypiler.Tooling.Toolchains;
using Reqnroll;

namespace Polypiler.Tests.Acceptance.Go;

/// <summary>
/// The steps of <c>tests/features/lang/go/be-go-text.feature</c> (#2933): the length and code units of
/// strings, the text of numbers, <c>parseInt</c> and the bit operations' conversion of a double,
/// vetted, built and run by the pinned go, and compared with what node gives and with the interpreter.
/// </summary>
[Binding, Scope(Feature = "Go backend: text and numbers")]
public sealed class GoTextSteps {

  private const string Script = """
    /** @param {string} s @returns {number} */
    export function length(s) { return s.length; }

    /** @param {string} s @param {number} i @returns {number} */
    export function unit(s, i) { return s.charCodeAt(i); }

    /** @param {number} x @returns {string} */
    export function text(x) { return "" + x; }

    /** @param {string} s @returns {number} */
    export function parse(s) { return parseInt(s); }

    /** @param {number} x @returns {number} */
    export function int32(x) { return x | 0; }

    /** @param {number} x @returns {number} */
    export function uint32(x) { return x >>> 0; }
    """;

  /// <summary>Every call of <see cref="Script"/> and of <see cref="ParseIn"/> with the value node gives.</summary>
  private static readonly (PrototypeCall Call, string Value)[] Cases = [
    (new("length", [""]), "0"), (new("length", ["a"]), "1"), (new("length", ["\u007F"]), "1"),
    (new("length", ["\u0080"]), "1"), (new("length", ["\u07FF"]), "1"), (new("length", ["\u0800"]), "1"),
    (new("length", ["\uFFFF"]), "1"), (new("length", ["\uD800\uDC00"]), "2"), (new("length", ["\uDBFF\uDFFF"]), "2"),
    (new("length", ["\u007F\u0080\u07FF\u0800\uFFFF\uD800\uDC00\uDBFF\uDFFF"]), "9"), (new("length", ["abcabcabcabcabcabcabcabcabcabcabcabcabcabcabcabcabcabcabcabc"]), "60"),
    (new("unit", ["\u007F\u0080\u07FF\u0800\uFFFF\uD800\uDC00\uDBFF\uDFFF", 0.0]), "127"), (new("unit", ["\u007F\u0080\u07FF\u0800\uFFFF\uD800\uDC00\uDBFF\uDFFF", 1.0]), "128"), (new("unit", ["\u007F\u0080\u07FF\u0800\uFFFF\uD800\uDC00\uDBFF\uDFFF", 2.0]), "2047"),
    (new("unit", ["\u007F\u0080\u07FF\u0800\uFFFF\uD800\uDC00\uDBFF\uDFFF", 3.0]), "2048"), (new("unit", ["\u007F\u0080\u07FF\u0800\uFFFF\uD800\uDC00\uDBFF\uDFFF", 4.0]), "65535"), (new("unit", ["\u007F\u0080\u07FF\u0800\uFFFF\uD800\uDC00\uDBFF\uDFFF", 5.0]), "55296"),
    (new("unit", ["\u007F\u0080\u07FF\u0800\uFFFF\uD800\uDC00\uDBFF\uDFFF", 6.0]), "56320"), (new("unit", ["\u007F\u0080\u07FF\u0800\uFFFF\uD800\uDC00\uDBFF\uDFFF", 7.0]), "56319"), (new("unit", ["\u007F\u0080\u07FF\u0800\uFFFF\uD800\uDC00\uDBFF\uDFFF", 8.0]), "57343"),
    (new("unit", ["abc", 2.0]), "99"),
    (new("text", [0.0]), "0"), (new("text", [-0.0]), "0"), (new("text", [1.0]), "1"),
    (new("text", [-1.0]), "-1"), (new("text", [0.1]), "0.1"), (new("text", [-1.5]), "-1.5"),
    (new("text", [123456789.0]), "123456789"), (new("text", [100000000000000000000.0]), "100000000000000000000"), (new("text", [999999999999999900000.0]), "999999999999999900000"),
    (new("text", [1e+21]), "1e+21"), (new("text", [-1e+21]), "-1e+21"), (new("text", [0.000001]), "0.000001"),
    (new("text", [9.999999999999997e-7]), "9.999999999999997e-7"), (new("text", [1.5e-7]), "1.5e-7"), (new("text", [1e-10]), "1e-10"),
    (new("text", [1e+100]), "1e+100"), (new("text", [1.2345e-100]), "1.2345e-100"), (new("text", [5e-324]), "5e-324"),
    (new("text", [1.7976931348623157e+308]), "1.7976931348623157e+308"), (new("text", [double.NaN]), "NaN"), (new("text", [double.PositiveInfinity]), "Infinity"),
    (new("text", [double.NegativeInfinity]), "-Infinity"),
    (new("parse", [""]), "NaN"), (new("parse", ["-"]), "NaN"), (new("parse", ["0"]), "0"),
    (new("parse", ["-0"]), "f:8000000000000000"), (new("parse", ["42"]), "42"), (new("parse", ["+42"]), "42"),
    (new("parse", ["-42abc"]), "-42"), (new("parse", ["abc"]), "NaN"), (new("parse", ["0x"]), "NaN"),
    (new("parse", ["0xfF"]), "255"), (new("parse", ["-0X10"]), "-16"), (new("parse", ["08"]), "8"),
    (new("parse", ["1e3"]), "1"), (new("parse", ["12.9"]), "12"), (new("parse", ["9007199254740993"]), "f:4340000000000000"),
    (new("parse", ["10000000000000000000000000000000000000000000000000000000000000000000000000000000000000000000000000000000000000000000000000000000000000000000000000000000000000000000000000000000000000000000000000000000000000000000000000000000000000000000000000000000000000000000000000000000000000000000000000000000000000000000000000000000000000000000000000000000000000000000000000000000000000000000000000000000000000000"]), "f:7ff0000000000000"), (new("parse", ["\uD83D\uDE001"]), "NaN"), (new("parse", ["\u0009\u000A\u000B\u000C\u000D \u00A0\u1680\u2000\u200A\u2028\u2029\u202F\u205F\u3000\uFEFF7"]), "7"),
    (new("parse", ["\u00857"]), "NaN"), (new("parse", ["\u200B7"]), "NaN"),
    (new("parseIn", ["ff", 16]), "255"), (new("parseIn", ["0xff", 16]), "255"), (new("parseIn", ["0xff", 10]), "0"),
    (new("parseIn", ["0xff", 36]), "43323"), (new("parseIn", ["zz", 36]), "1295"), (new("parseIn", ["Zz", 36]), "1295"),
    (new("parseIn", ["zz", 35]), "NaN"), (new("parseIn", ["101", 2]), "5"), (new("parseIn", ["102", 2]), "2"),
    (new("parseIn", ["2", 2]), "NaN"), (new("parseIn", ["777", 8]), "511"), (new("parseIn", ["vv", 32]), "1023"),
    (new("parseIn", ["33", 4]), "15"), (new("parseIn", ["11", 0]), "11"), (new("parseIn", ["11", -1]), "NaN"),
    (new("parseIn", ["11", 1]), "NaN"), (new("parseIn", ["11", 37]), "NaN"), (new("parseIn", ["11", 3]), "4"),
    (new("parseIn", ["g", 16]), "NaN"), (new("parseIn", ["100000000000000000000000000000000000000000000000000001", 2]), "f:4340000000000000"), (new("parseIn", ["1000000000000000000000000000000000000000000000000000001", 2]), "f:4350000000000000"),
    (new("parseIn", ["1000000000000000000000000000000000000000000000000000011", 2]), "f:4350000000000001"), (new("parseIn", ["10000000000000000000000000000000000000000000000000000010000000000000000000000000000000000000000000000000000000000000000000000000000000001", 2]), "f:4870000000000000"), (new("parseIn", ["20000000000001", 16]), "f:4340000000000000"),
    (new("parseIn", ["20000000000003", 16]), "f:4340000000000002"), (new("parseIn", ["200000000000010000000001", 16]), "f:45c0000000000001"), (new("parseIn", ["10000000000000000", 16]), "f:43f0000000000000"),
    (new("parseIn", ["ffffffffffffffffffffffffffffffffffffffffffffffffffffffffffffffffffffffffffffffffffffffffffffffffffffffffffffffffffffffffffffffffffffffffffffffffffffffffffffffffffffffffffffffffffffffffffffffffffffffffffffffffffffffffffffffffffffffffffffffffffffffffffffffffffffffffffffffffffffffffffffffffffffffffffff", 16]), "f:7ff0000000000000"), (new("parseIn", ["0000000000zzzzzzzzzzzzzzzzzz", 36]), "f:45c0a9f2345c8e37"), (new("parseIn", ["-2101201021012010210120102101201", 3]), "-493479614317708"),
    (new("parseIn", ["18446744073709551616", 10]), "f:43f0000000000000"),
    (new("int32", [0.0]), "0"), (new("int32", [-0.0]), "0"), (new("int32", [0.5]), "0"),
    (new("int32", [-0.5]), "0"), (new("int32", [1.9]), "1"), (new("int32", [-1.9]), "-1"),
    (new("int32", [2147483647.0]), "2147483647"), (new("int32", [2147483648.0]), "-2147483648"), (new("int32", [-2147483648.0]), "-2147483648"),
    (new("int32", [-2147483649.0]), "2147483647"), (new("int32", [4294967295.0]), "-1"), (new("int32", [4294967296.0]), "0"),
    (new("int32", [4294967297.0]), "1"), (new("int32", [9007199254740992.0]), "0"), (new("int32", [9007199254740991.0]), "-1"),
    (new("int32", [9223372036854776000.0]), "0"), (new("int32", [-9223372036854776000.0]), "0"), (new("int32", [9223372036854778000.0]), "2048"),
    (new("int32", [18446744073709556000.0]), "4096"), (new("int32", [1.9342813113834067e+25]), "0"), (new("int32", [9.671406556917036e+24]), "-2147483648"),
    (new("int32", [-9.671406556917036e+24]), "-2147483648"), (new("int32", [1.7976931348623157e+308]), "0"), (new("int32", [5e-324]), "0"),
    (new("int32", [double.NaN]), "0"), (new("int32", [double.PositiveInfinity]), "0"), (new("int32", [double.NegativeInfinity]), "0"),
    (new("uint32", [0.0]), "0"), (new("uint32", [-0.0]), "0"), (new("uint32", [0.5]), "0"),
    (new("uint32", [-0.5]), "0"), (new("uint32", [1.9]), "1"), (new("uint32", [-1.9]), "4294967295"),
    (new("uint32", [2147483647.0]), "2147483647"), (new("uint32", [2147483648.0]), "2147483648"), (new("uint32", [-2147483648.0]), "2147483648"),
    (new("uint32", [-2147483649.0]), "2147483647"), (new("uint32", [4294967295.0]), "4294967295"), (new("uint32", [4294967296.0]), "0"),
    (new("uint32", [4294967297.0]), "1"), (new("uint32", [9007199254740992.0]), "0"), (new("uint32", [9007199254740991.0]), "4294967295"),
    (new("uint32", [9223372036854776000.0]), "0"), (new("uint32", [-9223372036854776000.0]), "0"), (new("uint32", [9223372036854778000.0]), "2048"),
    (new("uint32", [18446744073709556000.0]), "4096"), (new("uint32", [1.9342813113834067e+25]), "0"), (new("uint32", [9.671406556917036e+24]), "2147483648"),
    (new("uint32", [-9.671406556917036e+24]), "2147483648"), (new("uint32", [1.7976931348623157e+308]), "0"), (new("uint32", [5e-324]), "0"),
    (new("uint32", [double.NaN]), "0"), (new("uint32", [double.PositiveInfinity]), "0"), (new("uint32", [double.NegativeInfinity]), "0")
  ];

  private IrModule? _module;
  private GoTranslation? _translation;
  private IReadOnlyList<string> _problems = [];

  private string Text => string.Join("\n", this._translation!.Files!.Select(file => file.Content));

  [Given("^the JavaScript functions of text and numbers$")]
  public void TheScript() {
    var imported = JavaScriptFrontend.Import("text.js", Script);
    Assert.That(imported.Module, Is.Not.Null, string.Join("; ", imported.Diagnostics));
    this._module = imported.Module! with { Functions = [.. imported.Module.Functions, ParseIn()] };
  }

  /// <summary><c>parseInt(s, radix)</c> with a radix known only at run time, which the frontend takes as a literal alone.</summary>
  private static IrFunction ParseIn() {
    var text = new IrLocal("s", IrType.String);
    var radix = new IrLocal("radix", IrType.I32);
    return new("parseIn", true, IrType.F64, [text, radix], [],
      new IrBlock([new IrReturn(new IrIntrinsic(IrIntrinsicOp.ParseIntEcma, IrType.F64, [new IrLocalRef(text), new IrLocalRef(radix)]))]));
  }

  [Given("^the C# source \"(.*)\"$")]
  public void TheSource(string source) => this._module = PrototypeFixture.Import("S.cs", source);

  [When("^(?:they are|it is) translated to Go for \"(.*)\"$")]
  public void Translate(string profile) {
    this._translation = GoFixtures.Translate(this._module!, GoProfile.Parse(profile));
    Assert.That(this._translation.Problems, Is.Empty);
  }

  [When("^it is checked for Go$")]
  public void Check() => this._problems = GoFixtures.Translate(this._module!).Problems;

  [Then("^every call gives what node gives$")]
  public void GivesNodes() => this.Runs(Cases);

  [Then("^the package contains \"(.*)\"$")]
  public void Contains(string text) => Assert.That(this.Text, Does.Contain(text));

  [Then("^the package does not contain \"(.*)\"$")]
  public void Lacks(string text) => Assert.That(this.Text, Does.Not.Contain(text));

  [Then("^F of \"(.*)\" gives (\\d+), (\\d+) and (\\d+) at 0, 1 and 2$")]
  public void Gives(string text, string first, string second, string third)
    => this.Runs([(new("F", [text, 0]), first), (new("F", [text, 1]), second), (new("F", [text, 2]), third)]);

  [Then("^F of \"(.*)\" traps with an index out of range at (-?\\d+) and (\\d+)$")]
  public void Traps(string text, int before, int behind)
    => this.Runs([(new("F", [text, before]), "trap: index out of range"), (new("F", [text, behind]), "trap: index out of range")]);

  [Then("^it is refused with \"(.*)\"$")]
  public void Refused(string code) => Assert.That(this._problems, Has.Some.Contains(code));

  private void Runs(IReadOnlyList<(PrototypeCall Call, string Value)> cases) {
    var calls = cases.Select(entry => entry.Call).ToList();
    var values = cases.Select(entry => entry.Value).ToList();
    Assert.That(calls.Select(call => PrototypeFixture.InterpretedOutcome(this._module!, call)), Is.EqualTo(values), "the interpreter");
    new RequiresToolchainAttribute("go").Check(Environment.GetEnvironmentVariable(ToolchainLocator.RequireVariable));
    Assert.That(GoDriver.Outcomes(this._translation!.Files!, this._translation.Names!, calls), Is.EqualTo(values), this.Text);
  }

}
