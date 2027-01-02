using System.Collections.Generic;
using System.Linq;
using NUnit.Framework;
using Polypiler.Cli;
using Polypiler.Core.Backends.Cpp;
using Polypiler.Core.Frontends.JavaScript;
using Polypiler.Core.IR;
using Polypiler.Core.Optimize.Target;
using static Polypiler.Tests.Backends.Cpp.CppTestHarness;

namespace Polypiler.Tests.Backends.Cpp;

/// <summary>A text of one unit that is only compared or read is the unit (#5035).</summary>
[TestFixture]
public sealed class CppUnitTextTests {

  private static IrModule JavaScript(string source) {
    var imported = JavaScriptFrontend.Import("units.js", source);
    Assert.That(imported.Diagnostics.Where(problem => problem.Severity == Polypiler.Core.DiagnosticSeverity.Error), Is.Empty);
    return imported.Module!;
  }

  private static IrModule Function(string name, string body) => JavaScript($"/** @param {{int32}} n @returns {{number}} */ export function {name}(n) {{ {body} }}");

  private static string Emitted(IrModule module, TargetPassOptions? passes = null)
    => string.Concat(CppEmitter.Emit(CppEmitter.Legalize(module, () => PrecomputedImplementations.Module, CppProfile.Cpp20, passes: passes), CppProfile.Cpp20).Select(file => file.Content));

  /// <summary>The bodies over a number <c>n</c>, and whether one still makes the text of a unit.</summary>
  private static readonly (string Name, string Body, bool MakesText)[] _bodies = [
    ("compared", "let r = 0; const d = new Uint8Array([47 + n, 48, 57, 58, 65 + n, 200]); for (let i = 0; i < d.length; i++) { const c = String.fromCharCode(d[i]); if (c >= '0' && c <= '9') r = r * 7 + d[i]; else if (c > 'A' || c < '0') r += 3; if (c !== 'B') r++; } return r;", false),
    ("read", "let r = 0; for (let i = 0; i < 9; i++) { const c = String.fromCharCode(44 + n + i); if (c >= '0' && c <= '9') r = r * 10 + c.charCodeAt(0) - 48; } return r;", false),
    ("missing", "const s = 'xyz'; let r = 0; if (s.charAt(n) === 'y') r += 1; if (s.charAt(n) !== 'y') r += 2; if (s.charAt(n) < 'y') r += 4; if (s.charAt(n) <= 'y') r += 8; if (s.charAt(n) > 'x') r += 16; if (s.charAt(n) >= 'x') r += 32; return r;", false),
    ("sides", "const c = String.fromCharCode(65 + n), d = String.fromCharCode(67); return ('B' < c ? 1 : 0) + ('B' <= c ? 2 : 0) + ('B' === c ? 4 : 0) + (c < d ? 8 : 0) + (c === d ? 16 : 0) + (d >= c ? 32 : 0);", false),
    ("lengths", "const c = String.fromCharCode(65 + n); return (c ? 1 : 2) + c.length * 4 + (Number.isNaN(c.charCodeAt(1)) ? 8 : 16) + c.charCodeAt(0) * 32;", false),
    ("others", "const c = String.fromCharCode(65 + n); return (c === '' ? 1 : 2) + (c < '' ? 4 : 8) + (c > '' ? 16 : 32) + (c === 'AB' ? 64 : 0) + (c < 'AB' ? 128 : 0) + (c < 'B' ? 256 : 0);", true),
    ("switched", "let r = 0; for (let i = 0; i < 5; i++) { const c = String.fromCharCode(64 + n + i); switch (c) { case 'A': r += 1; break; case 'C': r += 10; break; default: r += 100; } } return r;", false),
    ("switchedOnce", "const a = ['-']; for (let i = 0; i < 5; i++) { const c = String.fromCharCode(64 + n + i); switch (i & 1) { case 0: if (c > 'B') a.push(c); break; default: a.push('+'); } } return a.join('').length * 100 + a.join('').charCodeAt(1);", true),
    ("matched", "let r = 0; for (let i = 0; i < 12; i++) { const c = String.fromCharCode(44 + n + i * 5); if (/^[0-9]$/.test(c)) r += 1; if (/^[0-9]*$/.test(c)) r += 10; if (/^[A-Z]+$/.test(c)) r += 100; if (/[^a-z]/.test(c)) r += 1000; if (c > 'a') r += 10000; } return r;", true),
    ("matchedClass", "let r = 0; for (let i = 0; i < 12; i++) { const c = String.fromCharCode(44 + n + i * 5); if (/[A-Za-z]/.test(c)) r += c < 'a' ? 1 : 100; } return r;", false),
    ("matchedTwice", "let r = 0; for (let i = 0; i < 12; i++) { const c = String.fromCharCode(44 + n + i * 5); if (/^[A-Z]{2,}$/.test(c)) r += 1000; if (c < 'a') r += 1; } return r;", true),
    ("constant", "const s = 'HELLO'; let r = 0; for (let i = 0; i < s.length; i++) r = r * 3 + (s.charCodeAt(i) - 'A'.charCodeAt(0) + n) % 26; return r + 'xyz'.length;", false),
    ("sameName", "let r = 0; { const c = String.fromCharCode(65 + n); if (c > 'B') r += 1; } { const c = String.fromCharCode(70 - n); if (c > 'B') r += c.charCodeAt(0); } return r;", false),
    ("wide", "const c = String.fromCharCode(0xFFFD + n); let r = 0; if (c < 'A') r = 1; if (c > '\\u4e00') r += 2; return r * 100000 + c.charCodeAt(0);", false),
    ("walked", "let r = 0; for (const c of 'b7a' + n) if (c >= '0' && c <= '9') r = r * 10 + (c.charCodeAt(0) - 48); return r;", false),
    ("onePlace", "let t = ''; for (let i = 0; i < 9; i++) { const c = String.fromCharCode(60 + n + i); if (c < 'A') t = c + t; } return t.length * 1000 + (t.charCodeAt(0) || 0);", true),
    ("twoPlaces", "const a = []; for (let i = 0; i < 3; i++) { const c = String.fromCharCode(64 + n + i); if (c > 'B') { a.push(c); a.push(c); } } return a.join('').length;", true),
    ("inLoop", "const c = String.fromCharCode(64 + n); const a = []; if (c > 'A') for (let i = 0; i < 3; i++) a.push(c); return a.join('').length * 100 + c.charCodeAt(0);", true),
    ("captured", "const c = String.fromCharCode(64 + n); const g = k => c >= 'B' ? k : 2; return g(n) * 10 + (c === 'C' ? 5 : 6) + [3, 1].map(g)[0] * 100;", true),
    ("written", "let c = String.fromCharCode(64 + n); if (c > 'A') c = c + 'x'; return c.length * 10 + (c > 'B' ? 1 : 0);", true)
  ];

  private static IEnumerable<TestCaseData> Bodies() => _bodies.Select(body => new TestCaseData(body.Name, body.Body, body.MakesText).SetArgDisplayNames(body.Name));

  [TestCaseSource(nameof(Bodies))]
  public void ATextOfOneUnit_IsMadeWhereItIsNeeded(string name, string body, bool makesText)
    => Assert.That(Emitted(Function(name, body)), makesText ? Does.Contain("string(1, ") : Does.Not.Contain("string(1, ").And.Not.Contain("ply_str_cmp"));

  /// <summary>The values are those of node for 0 to 5.</summary>
  [Test, Category("Slow")]
  public void TextsOfOneUnit_GiveTheValuesOfNode([Values] CppStandard standard) {
    var profile = AllProfiles.Single(candidate => candidate.Standard == standard);
    var module = Legalize(JavaScript(string.Join("\n", _bodies.Select(body => $"/** @param {{int32}} n @returns {{number}} */ export function {body.Name}(n) {{ {body.Body} }}"))), profile);
    var calls = string.Concat(_bodies.Select(body => $"  show(\"{body.Name}\", units::{CppNaming.Snake(body.Name)});\n"));
    var output = CompileAndRun(module, profile, $$"""
      #include "units.hpp"
      #include <iostream>

      template <typename Call>
      void show(const char* name, Call call) {
        std::cout << name << ':';
        for (std::int32_t n = 0; n < 6; ++n)
          std::cout << ' ' << static_cast<long long>(call(n));
        std::cout << '\n';
      }

      int main() {
      {{calls}}}
      """, flags: System.OperatingSystem.IsLinux() ? ["-fsanitize=address,undefined", "-fno-sanitize-recover=all"] : []);
    Assert.That(output, Is.EqualTo(Node.ReplaceLineEndings("\n") + "\n"));
  }

  private const string Node = """
    compared: 603 2810 2860 2909 2958 3007
    read: 1234 12345 123456 1234567 12345678 123456789
    missing: 46 57 50 14 14 14
    sides: 40 46 51 3 3 3
    lengths: 2093 2125 2157 2189 2221 2253
    others: 410 26 26 26 26 26
    switched: 311 311 410 410 500 500
    switchedOnce: 443 543 543 667 668 669
    matched: 21522 21622 21522 20522 30522 30522
    matchedClass: 105 106 105 205 205 205
    matchedTwice: 11 11 11 10 10 10
    constant: 824 945 1066 1187 1308 1429
    sameName: 70 69 69 68 1 1
    wide: 265533 265534 265535 100000 100001 100002
    walked: 70 71 72 73 74 75
    onePlace: 5064 4064 3064 2064 1064 0
    twoPlaces: 0 2 4 6 6 6
    inLoop: 64 65 366 367 368 369
    captured: 226 226 326 335 346 356
    written: 10 10 21 21 21 21
    """;

  private const string CSharp = """
    using System;
    public static class Units {
      private static int Twice(ref string s) { s += s; return s.Length; }
      private static int _calls;
      private static int Next(int n) { ++_calls; return n + _calls; }
      public static int Order(int n) { var c = ((char)n).ToString(); return (string.CompareOrdinal(c, "B") > 0 ? 1 : 0) + (c == "B" ? 2 : 0) + (c != "B" ? 4 : 0) + c[0] * 8; }
      public static int Outside(int n) { var c = ((char)(66 + n)).ToString(); try { return c == "B" ? c[n] : c[n & 1]; } catch (IndexOutOfRangeException) { return -1; } }
      public static int Given(int n) { var c = ((char)n).ToString(); var r = c == "B" ? 1 : 0; return r + Twice(ref c) * 10 + c[1] * 100; }
      public static int Effect(int n) { _calls = 0; var l = ((char)Next(n)).ToString().Length; var c = ((char)Next(n)).ToString(); return l + _calls * 10 + (c == "C" ? 100 : 0); }
      public static int Names(int n) { var r = 0; { var c = (char)(n + 1); r += c; } { var c = ((char)n).ToString(); r += c == "B" ? 1000 : c[0]; } return r; }
    }
    """;

  private const string DotNet = """
    Order: 4 12 524 530 541 2045 524285
    Outside: 66 -1 -1 132 -1 -1 -1
    Given: 20 120 6520 6621 6720 25520 6553520
    Effect: 21 21 121 21 21 21 21
    Names: 1 3 131 1067 135 511 65535
    """;

  [Test, Category("Slow")]
  public void TextsOfOneUnit_GiveTheValuesOfDotNet([Values(CppStandard.Cpp17, CppStandard.Cpp23)] CppStandard standard) => GivesTheValuesOfDotNet(CSharp, "units", DotNet, [0, 1, 65, 66, 67, 255, 65535], standard);

  [Test]
  public void WithoutO0010_TheTextStays() {
    var module = Function("read", _bodies.Single(body => body.Name == "read").Body);
    Assert.That(Emitted(module, TargetPassOptions.Default with { Disabled = new HashSet<string> { "O0010" } }), Does.Contain("string(1, "));
  }

  [Test]
  public void AModuleWithoutSuchATest_IsTheSame() {
    var module = Function("joined", "const c = String.fromCharCode(65 + n); return (c + 'x' + c).length;");
    Assert.That(CppUnitTexts.Run(module), Is.SameAs(module));
  }

}
