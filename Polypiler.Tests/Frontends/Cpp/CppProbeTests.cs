using System;
using System.Collections.Generic;
using System.IO;
using System.Linq;
using System.Text;
using NUnit.Framework;
using Polypiler.Core.Frontends.Cpp;
using Polypiler.Core.Frontends.Cpp.Syntax;
using Polypiler.Prototype.Testing;

namespace Polypiler.Tests.Frontends.Cpp;

/// <summary>
/// The probe corpus of the C++ grammar: the shapes the fixtures hold too thin - every literal form
/// and its width and signedness, every operator level, every construct outside the imported subset
/// and the message of every syntax error - against the outcome recorded from the hand-written parser
/// before the migration. The trees of the fixtures (<see cref="CppGrammarTests"/>) pin the rest.
/// </summary>
[TestFixture]
public sealed class CppProbeTests {

  private static readonly string Golden = Path.Combine(PrototypeFixture.RepositoryRoot, "tests", "fixtures", "cpp", "golden", "probes.golden");

  /// <summary>A probe: the source and the outcome the parser gives it, as the golden holds them.</summary>
  /// <param name="Source">The source.</param>
  /// <param name="Outcome">The tree on text form, or the refusal.</param>
  public sealed record Probe(string Source, string Outcome) {

    /// <summary>The first line of the source, so the test names the probe without printing its whole text.</summary>
    public override string ToString() {
      var end = this.Source.IndexOf('\n');
      var first = end < 0 ? this.Source : this.Source[..end];
      return first.Length > 60 ? first[..60] + "…" : first;
    }

  }

  /// <summary>The corpus of the probes: one entry per decision the parser takes.</summary>
  private static readonly string[] Sources = [
    // literals: the forms, the suffixes and the width and signedness rules of ParseIntToken and ParseFloatToken
    """int a = 42;""",
    """int h = 0x1F;""",
    """int b = 0b1010;""",
    """int o = 0777;""",
    """int m = 1'000'000;""",
    """unsigned u = 4294967295u;""",
    """long big = 3000000000;""",
    """auto hexu = 0xFFFFFFFF;""",
    """auto over = 9223372036854775808;""",
    """float f = 1.5f;""",
    """double d = .5;""",
    """auto e = 1e3;""",
    """auto ef = 2.5E-3f;""",
    """char c = 'x';""",
    """char esc = '\x41';""",
    """char nl = '\n';""",
    """const char* s = "a" "b";""",
    """bool t = true; bool g = false;""",
    """auto n = nullptr;""",
    """auto o = std::nullopt;""",
    """auto o2 = nullopt;""",
    // statements: every form and the empty-statement edges
    """int f() { if (a) b(); else if (c) d(); else e(); return 0; }""",
    """void f() { if (a) if (b) c(); else d(); }""",
    """void f() { while (a) b(); }""",
    """void f() { do b(); while (a); }""",
    """void f() { for (int i = 0; i < n; i++) b(); }""",
    """void f() { for (;;) b(); }""",
    """void f() { for (auto& x : v) u(x); }""",
    """void f() { for (const auto x : v); }""",
    """void f() { switch (x) { case 1: case 2: a(); break; default: b(); } }""",
    """void f() { try { a(); } catch (...) { b(); } catch (const std::exception& e) { c(); } }""",
    """void f() { throw; } void g() { throw 1; }""",
    """void f() { { } ; }""",
    """void f() { break; continue; }""",
    // expressions: the precedence ladder, associativity, ternary and assignments
    """int v = a | b ^ c & d == e < f << g + h * i;""",
    """auto v = a ? b : c ? d : e;""",
    """void f() { x += y -= z *= w /= v %= u; }""",
    """void f() { a <<= b >>= c; }""",
    """int v = -a + !b * ~c;""",
    """int v = ++a + a-- + -b;""",
    """int v = (int)x; auto v2 = (const char*)s; auto v3 = (unsigned long long)p;""",
    """auto v = static_cast<int>(x); auto w = reinterpret_cast<long long>(p);""",
    """auto v = std::bit_cast<float>(u); auto w = bit_cast<int>(f);""",
    """size_t s = sizeof(int); auto t = sizeof(unsigned long long);""",
    """void f() { g(); g(1); g(1, 2, 3); }""",
    """auto v = f<int>(0); auto w = f<int, long>(1, 2);""",
    """auto v = std::vector<std::vector<int>>();""",
    """int v = a[i + 1]; int w = a[b[0]];""",
    """auto v = x.y.z; auto w = p->q->r;""",
    // declarations: types with every decoration, containers, init lists
    """int a[3] = {1, 2, 3};""",
    """std::array<int, 3> a = {1, 2, 3};""",
    """std::vector<int> v = {1, 2,};""",
    """std::vector<std::string> v;""",
    """struct Point { int x; int y = 5; }; Point p = {1, 2}; auto q = Point{3, 4};""",
    """std::optional<int> o = std::nullopt;""",
    """std::span<const int> sp;""",
    """const std::string& r = s;""",
    """int global_arr[4];""",
    """int dyn[];""",
    """unsigned long long int wide;""",
    """int* p; int** q; int& r2;""",
    // top-level forms: namespaces, using, aliases, templates, storage class
    """namespace a { namespace b { int x = 1; } } int y = a::b::x;""",
    """using namespace std; using Alias = unsigned int; Alias v = 1;""",
    """template<typename T, typename U> T pick(U u) { return t; }""",
    """static int g = 5; inline void h() {} constexpr int k = 2; const int m = 3;""",
    """enum class Color : uint8_t { R = 1, G, B = 7 }; enum Plain { A, B };""",
    """struct S { bool operator==(const S& o) const = default; };""",
    // the refusal boundary: constructs the subset does not take
    """class C { };""",
    """union U { };""",
    """struct S : B { };""",
    """struct S { int f() { return 0; } };""",
    """struct S { virtual int f(); };""",
    """struct S { bool operator<(const S& o) const { return true; } };""",
    """struct S { bool operator==(const S& o) const { return true; } };""",
    """template<int N> struct S { };""",
    """template<typename T> struct S { };""",
    """template<typename T> T v = 0;""",
    """void f() { int* p = new int; }""",
    """void f() { delete p; }""",
    """void f() { goto l; }""",
    """void f() { asm("x"); }""",
    """void f() { co_await g(); }""",
    """void f() { auto v = const_cast<int>(x); }""",
    """void f() { auto w = dynamic_cast<D*>(p); }""",
    """void f() { x = &&a; }""",
    "#define M 1\nint v = 1;",
    "#include <vector>\nint v = 1;",
    "#pragma once\nint v = 1;",
    // syntax errors: the message of every expectation
    """/* abc""",
    """const char* s = "abc;""",
    """char c = 'a;""",
    """char c = '\q';""",
    """int @ = 1;""",
    """int x""",
    """void f() { g(1 }""",
    """int v = a ? b;""",
    """std::vector<int v = {};""",
    """void f(1) {}""",
    """struct { int x; } anon;""",
  ];

  /// <summary>The probes, read from the golden: the pairs of <c>@@@ source</c> and <c>@@@ outcome</c> sections.</summary>
  private static IEnumerable<Probe> Probes() {
    var lines = File.ReadAllLines(Golden);
    var index = 0;
    while (index < lines.Length) {
      var source = ReadSection(lines, index + 1, out var after, "@@@ source");
      var outcome = ReadSection(lines, after + 1, out after, "@@@ outcome");
      yield return new Probe(source, outcome);
      index = after;
    }
  }

  private static string ReadSection(string[] lines, int from, out int next, string marker) {
    Assert.That(lines[from - 1], Is.EqualTo(marker), $"section at line {from}");
    var text = new StringBuilder();
    var index = from;
    for (; index < lines.Length && !lines[index].StartsWith("@@@", StringComparison.Ordinal); ++index)
      text.Append(lines[index]).Append('\n');

    next = index;
    return text.ToString();
  }

  /// <summary>The tree of a source on text form, or the diagnostic that refuses it.</summary>
  private static string Outcome(string source) {
    try {
      return CppTreeText.Of(CppGrammarParser.Parse("probe.cpp", CppLexer.Tokenize("probe.cpp", source)));
    } catch (CppDiagnosticException exception) {
      return $"{exception.Diagnostic}\n";
    }
  }

  /// <summary>Scenario: every probe parses, or refuses, as recorded.</summary>
  [TestCaseSource(nameof(Probes))]
  public void EveryProbe_ReadsAsRecorded(Probe probe)
    => Assert.That(Outcome(probe.Source), Is.EqualTo(probe.Outcome));

  /// <summary>The corpus holds every probe and none of them is empty.</summary>
  [Test]
  public void TheCorpus_IsComplete()
    => Assert.That(Probes().ToList(), Has.Count.EqualTo(Sources.Length).And.All.Property("Outcome").Not.Empty);

  /// <summary>Records the probe golden from the parser as it stands - the recording step of #1645, never the gate.</summary>
  [Test, Explicit("records the probe golden")]
  public void Record() {
    var text = new StringBuilder();
    foreach (var raw in Sources.Select(s => s.ReplaceLineEndings("\n"))) {
      var source = raw.EndsWith('\n') ? raw : raw + "\n";
      text.Append("@@@ source\n").Append(source);
      text.Append("@@@ outcome\n").Append(Outcome(source));
    }

    Directory.CreateDirectory(Path.GetDirectoryName(Golden)!);
    File.WriteAllText(Golden, text.ToString());
  }

}
