using System;
using System.Collections.Generic;
using System.Linq;
using NUnit.Framework;
using Polypiler.Core.Backends.Go;
using Polypiler.Core.Backends.Go.Passes;
using Polypiler.Core.Backends.Go.Printing;
using Polypiler.Core.Backends.Go.Syntax;
using Polypiler.Core.Frontends.JavaScript;
using Polypiler.Core.IR;
using Polypiler.Core.Optimize.Target;

namespace Polypiler.Tests.Backends.Go;

/// <summary>
/// The bytes of a word a function gives and a caller appends, as one append of <c>encoding/binary</c> (#3453). The
/// packages are built and run in <c>tests/features/lang/go/be-go-append-loops.feature</c>.
/// </summary>
[TestFixture]
public sealed class WordAppendTests {

  private const string Little = "func le(w uint32) []uint8 {\n\treturn []uint8{uint8(w), uint8(w >> 8), uint8(w >> 16), uint8(w >> 24)}\n}\n";
  private const string Big = "func be(w uint32) *[]uint8 {\n\treturn &[]uint8{uint8(w >> 24), uint8(w >> 16), uint8(w >> 8), uint8(w)}\n}\n";
  private const string Constants = "const limit uint32 = 70000\n";

  private readonly List<string> _applied = [];

  private GoFile Run(string source, string profile = "go1.27") => GoWordAppends.Run(new([], "p", [], GoSyntaxReader.ReadDeclarations(source)), GoProfile.Parse(profile), this._applied.Add);

  /// <summary>The body of a function after the pass, without the tabs.</summary>
  private string Body(string body, string functions = Little + Big, string parameters = "l []uint8, o *[]uint8, x []uint32, w uint32, i int32, s *S", string profile = "go1.27") {
    var tree = this.Run(functions + Constants + $"func F({parameters}) {{\n{body}\n}}\n", profile);
    return Lines(GoPrinter.Print(tree.Declarations[^1]).Split("{\n", 2)[1]);
  }

  private static string Lines(string text) => string.Join("\n", text.Split('\n').Select(line => line.Trim()).Where(line => line.Length > 0).SkipLast(1));

  private void Stays(string body, string why, string functions = Little + Big) {
    var text = this.Body(body, functions);
    Assert.That(text, Is.EqualTo(Lines(body + "\n}")), why);
  }

  private static string Function(string elements, string type = "uint32", string before = "") => $"func le(w {type}) []uint8 {{\n{before}\n\treturn []uint8{{{elements}}}\n}}\n";

  [Test]
  public void BytesThatAreSpread_AreOneAppend() => Assert.Multiple(() => {
    this._applied.Clear();
    Assert.That(this.Body("t := le(w)\nl = append(l, t...)"), Is.EqualTo("l = binary.LittleEndian.AppendUint32(l, w)"));
    Assert.That(this.Body("t := be(w ^ 5)\nl = append(l, *t...)"), Is.EqualTo("l = binary.BigEndian.AppendUint32(l, w^5)"));
    Assert.That(this._applied, Is.EqualTo(new[] { "le into 'F'", "be into 'F'" }));
  });

  [TestCase(2, "uint16")]
  [TestCase(4, "uint32")]
  [TestCase(8, "uint64")]
  public void EveryWidth_IsAppended(int count, string type) => Assert.Multiple(() => {
    string Element(int place) => place == 0 ? "uint8(w)" : $"uint8(w >> {8 * place})";
    var places = Enumerable.Range(0, count).ToList();
    var method = "AppendU" + type[1..];
    var call = $"l = binary.{{0}}.{method}(l, w)";
    Assert.That(this.Body("t := le(w)\nl = append(l, t...)", Function(string.Join(", ", places.Select(Element)), type)), Is.EqualTo(string.Format(null, call, "LittleEndian")));
    Assert.That(this.Body("t := le(w)\nl = append(l, t...)", Function(string.Join(", ", places.Select(place => Element(count - 1 - place))), type)), Is.EqualTo(string.Format(null, call, "BigEndian")));
  });

  [TestCase("l = append(l, t[:4]...)")]
  [TestCase("l = append(l, t[:4:len(t)]...)")]
  [TestCase("l = append(l, t[0], t[1], t[2], t[3])")]
  [TestCase("l = append(l, t[0])\nl = append(l, t[1])\nl = append(l, t[2])\nl = append(l, t[3])")]
  [TestCase("l = append(l, t[0], t[1])\nl = append(l, t[2], t[3])")]
  [TestCase("if len(t) > 0 {\nl = append(l, t...)\n}")]
  public void EveryFormOfTheAppend_IsRead(string append)
    => Assert.That(this.Body("t := le(w)\n" + append + "\ni = 1"), Is.EqualTo("l = binary.LittleEndian.AppendUint32(l, w)\ni = 1"));

  [TestCase("l = append(l, t[0], t[2], t[1], t[3])")]
  [TestCase("l = append(l, t[0], t[1], t[2])")]
  [TestCase("l = append(l, t[0], t[1], t[2], t[3], t[3])")]
  [TestCase("l = append(l, t[0], t[1], t[2], 7)")]
  [TestCase("l = append(l, t[0], t[1], t[2], x[3])\ni = int32(t[3])")]
  [TestCase("l = append(l, t[0])\nl = append(l, t[1])\n*o = append(*o, t[2])\n*o = append(*o, t[3])")]
  [TestCase("l = append(l, t[0], t[1])\ni = 2\nl = append(l, t[2], t[3])")]
  [TestCase("l = append(l, t[i], t[1], t[2], t[3])")]
  [TestCase("l = append(l, t[:3]...)")]
  [TestCase("l = append(l, t[1:4]...)")]
  [TestCase("l = append(l, t[:]...)")]
  [TestCase("l = append(l, t[:4:4]...)")]
  [TestCase("l = append(l, x[:4]...)\ni = int32(len(t))")]
  [TestCase("l = append(*o, t...)")]
  [TestCase("l := append(l, t...)")]
  [TestCase("l = append(l, t...)\ni = int32(len(t))")]
  [TestCase("i = int32(len(t))\nl = append(l, t...)")]
  [TestCase("g(func() {\ng(t)\n})\nl = append(l, t...)")]
  [TestCase("if len(t) > 1 {\nl = append(l, t...)\n}")]
  [TestCase("if len(l) > 0 {\nl = append(l, t...)\n}")]
  [TestCase("if len(t) > 0 {\nl = append(l, t...)\n} else {\ni = 1\n}")]
  [TestCase("if len(t) > 0 {\nl = append(l, t...)\ni = 1\n}")]
  [TestCase("if i = 1; len(t) > 0 {\nl = append(l, t...)\n}")]
  [TestCase("*g() = append(*g(), t...)")]
  [TestCase("g(t)")]
  public void AnythingElse_Stays(string body) => this.Stays("t := le(w)\n" + body, body);

  [Test]
  public void BytesNothingReads_Stay() => this.Stays("t := le(w)\ni = 1", "no use");

  [TestCase("uint8(w), uint8(w >> 8), uint8(w >> 16), uint8(w >> 16)")]
  [TestCase("uint8(w), uint8(w >> 16), uint8(w >> 8), uint8(w >> 24)")]
  [TestCase("uint8(w), uint8(w >> 8), uint8(w >> 16)")]
  [TestCase("uint8(w)")]
  [TestCase("uint8(w), uint8(w >> 7)")]
  [TestCase("uint8(w), uint8(w << 8)")]
  [TestCase("uint8(w), uint8(v >> 8)")]
  [TestCase("uint8(v), uint8(w >> 8)")]
  [TestCase("uint8(w), uint8(w >> v)")]
  [TestCase("uint8(w), 7")]
  [TestCase("uint8(w), uint8(w >> 800)")]
  public void AFunctionOfOtherBytes_IsNone(string elements) => this.Stays("t := le(w)\nl = append(l, t...)", elements, Function(elements));

  [TestCase("func le(w, v uint32) []uint8 {\n\treturn []uint8{uint8(w), uint8(w >> 8)}\n}\n")]
  [TestCase("func le(w float64) []uint8 {\n\treturn []uint8{uint8(w), uint8(w >> 8)}\n}\n")]
  [TestCase("func le(w *uint32) []uint8 {\n\treturn []uint8{uint8(w), uint8(w >> 8)}\n}\n")]
  [TestCase("func le(w uint32) []uint8 {\n\treturn made\n}\n")]
  [TestCase("func le(w uint32) *[]uint8 {\n\treturn &made\n}\n")]
  [TestCase("func le(w uint32) []uint32 {\n\treturn []uint32{uint32(w), uint32(w >> 8)}\n}\n")]
  [TestCase("func le(w uint32) [2]uint8 {\n\treturn [2]uint8{uint8(w), uint8(w >> 8)}\n}\n")]
  [TestCase("func le(w uint32) []uint8 {\n\tg()\n\treturn []uint8{uint8(w), uint8(w >> 8)}\n}\n")]
  [TestCase("func le(w uint32) []uint8 {\n\tg()\n\tg()\n\treturn []uint8{uint8(w), uint8(w >> 8)}\n}\n")]
  [TestCase("func (s *S) le(w uint32) []uint8 {\n\treturn []uint8{uint8(w), uint8(w >> 8)}\n}\n")]
  public void AnotherFunction_IsNone(string function) => this.Stays("t := le(w)\nl = append(l, t...)", function, function);

  [Test]
  public void AHelper_IsNone() {
    var declarations = GoSyntaxReader.ReadDeclarations(Little + "func F(l []uint8, w uint32) {\n\tt := le(w)\n\tl = append(l, t...)\n}\n");
    var tree = new GoFile([], "p", [], [declarations[0] with { IsHelper = true }, declarations[1]]);
    Assert.That(GoWordAppends.Run(tree, GoProfile.Default, this._applied.Add), Is.SameAs(tree));
  }

  [TestCase("w = w & 65535", true)]
  [TestCase("w = w & 131071", true)]
  [TestCase("w = w & 65534", false)]
  [TestCase("w = w & 32767", false)]
  [TestCase("w = v & 65535", false)]
  [TestCase("w = w | 65535", false)]
  [TestCase("w = w & v", false)]
  [TestCase("w = 5", false)]
  [TestCase("v = w & 65535", false)]
  [TestCase("w := w & 65535", false)]
  public void AMask_KeepsAllBitsOfTheBytes(string mask, bool isWord) => Assert.That(this.Body("t := le(w)\nl = append(l, t...)", Function("uint8(w >> 8), uint8(w)", "uint32", mask)),
    isWord ? Is.EqualTo("l = binary.BigEndian.AppendUint16(l, uint16(w))") : Does.StartWith("t := le(w)"));

  [TestCase("int32", "uint8(w), uint8(w >> 8), uint8(w >> 16), uint8(w >> 24)", "l = binary.LittleEndian.AppendUint32(l, uint32(w))")]
  [TestCase("uint64", "uint8(w), uint8(w >> 8), uint8(w >> 16), uint8(w >> 24)", "l = binary.LittleEndian.AppendUint32(l, uint32(w))")]
  [TestCase("uint16", "uint8(w), uint8(w >> 8), uint8(w >> 16), uint8(w >> 24)", "t := le(w)\nl = append(l, t...)")]
  [TestCase("uint8", "uint8(w), uint8(w >> 8)", "t := le(w)\nl = append(l, t...)")]
  public void TheParameter_IsAtLeastAsWide(string type, string elements, string expected)
    => Assert.That(this.Body("t := le(w)\nl = append(l, t...)", Function(elements, type)), Is.EqualTo(expected));

  [TestCase("g()", "t := g()")]
  [TestCase("s.g(w)", "t := s.g(w)")]
  [TestCase("bits.Div32(w, w, w)", "t := bits.Div32(w, w, w)")]
  [TestCase("bits.Rem32(w, w, w)", "t := bits.Rem32(w, w, w)")]
  public void AWordThatCalls_StaysInFront(string word, string held)
    => Assert.That(this.Body($"t := le({word})\nl = append(l, t...)"), Is.EqualTo(held + "\nl = binary.LittleEndian.AppendUint32(l, t)"));

  [TestCase("x[i]")]
  [TestCase("*s")]
  [TestCase("s.w")]
  [TestCase("w / w")]
  [TestCase("w << i")]
  [TestCase("uint32(len(x[1:]))")]
  public void AWordThatMayPanic_StaysInFrontOfAListThatMay(string word) => Assert.Multiple(() => {
    Assert.That(this.Body($"t := le({word})\n*o = append(*o, t...)"), Is.EqualTo($"t := {Printed(word)}\n*o = binary.LittleEndian.AppendUint32(*o, t)"));
    Assert.That(this.Body($"t := le({word})\nl = append(l, t...)"), Is.EqualTo($"l = binary.LittleEndian.AppendUint32(l, {Tight(word)})"));
    Assert.That(this.Body($"m := &[]uint8{{}}\nt := le({word})\n*m = append(*m, t...)"), Is.EqualTo($"m := &[]uint8{{}}\n*m = binary.LittleEndian.AppendUint32(*m, {Tight(word)})"));
  });

  private static string Printed(string word) => GoPrinter.Print(GoSyntaxReader.ReadExpression(word));

  /// <summary>An operator among several arguments, which gofmt writes without spaces.</summary>
  private static string Tight(string word) => word.Contains(' ') ? word.Replace(" ", "") : word;

  [TestCase("m = o")]
  [TestCase("m, i = o, 1")]
  [TestCase("g(&m)")]
  public void AListThatIsNotOnlyTheOneMade_MayPanic(string changed)
    => Assert.That(this.Body($"m := &[]uint8{{}}\n{changed}\nt := le(x[i])\n*m = append(*m, t...)"), Does.EndWith("t := x[i]\n*m = binary.LittleEndian.AppendUint32(*m, t)"));

  [TestCase("bits.RotateLeft32(w, 3)")]
  [TestCase("w >> 3")]
  [TestCase("uint32(i)")]
  public void AWordThatCannotPanic_MovesBehindAnyList(string word)
    => Assert.That(this.Body($"t := le({word})\n*s.L = append(*s.L, t...)"), Is.EqualTo($"*s.L = binary.LittleEndian.AppendUint32(*s.L, {Tight(word).Replace(",3", ", 3")})"));

  [TestCase("w", "w")]
  [TestCase("x[i]", "x[i]")]
  [TestCase("limit", "limit")]
  [TestCase("5", "uint32(5)")]
  [TestCase("1 << i", "uint32(1 << i)")]
  [TestCase("math.MaxUint32", "uint32(math.MaxUint32)")]
  [TestCase("^w", "^w")]
  [TestCase("1 + w", "1 + w")]
  [TestCase("w + 1", "w + 1")]
  [TestCase("1 + 2", "uint32(1 + 2)")]
  [TestCase("s.w", "s.w")]
  [TestCase("s.p.w", "s.p.w")]
  [TestCase("(5)", "uint32(5)")]
  public void AStatementBetween_KeepsTheWordWhereItIs(string word, string held)
    => Assert.That(this.Body($"t := le({word})\nw = 1\nl = append(l, t...)"), Is.EqualTo($"t := {held}\nw = 1\nl = binary.LittleEndian.AppendUint32(l, t)"));

  /// <summary>Go does not compile <c>uint16(70000)</c>.</summary>
  [TestCase("limit", "t := limit\nl = binary.LittleEndian.AppendUint16(l, uint16(t))")]
  [TestCase("70000", "t := uint32(70000)\nl = binary.LittleEndian.AppendUint16(l, uint16(t))")]
  [TestCase("limit + w", "l = binary.LittleEndian.AppendUint16(l, uint16(limit+w))")]
  public void AConstant_IsNotConvertedToANarrowerType(string word, string expected)
    => Assert.That(this.Body($"t := le({word})\nl = append(l, t...)", Function("uint8(w), uint8(w >> 8)")), Is.EqualTo(expected));

  [Test]
  public void EveryListOfStatements_IsLookedThrough() => Assert.Multiple(() => {
    Assert.That(this.Body("switch i {\ncase 1:\nt := le(w)\nl = append(l, t...)\n}"), Is.EqualTo("switch i {\ncase 1:\nl = binary.LittleEndian.AppendUint32(l, w)\n}"));
    Assert.That(this.Body("g(func() {\nt := le(w)\nl = append(l, t...)\n})"), Is.EqualTo("g(func() {\nl = binary.LittleEndian.AppendUint32(l, w)\n})"));
    Assert.That(this.Body("for i < 9 {\nt := le(w)\nl = append(l, t...)\n}"), Is.EqualTo("for i < 9 {\nl = binary.LittleEndian.AppendUint32(l, w)\n}"));
    Assert.That(this.Body("t := le(w)\nif i > 0 {\nl = append(l, t...)\n}"), Does.StartWith("t := le(w)"), "an append in another block");
  });

  [Test]
  public void SeveralWords_AreAppendedInTheirOrder() => Assert.Multiple(() => {
    Assert.That(this.Body("t := le(w)\nl = append(l, t...)\nv := be(x[i])\nl = append(l, *v...)"), Is.EqualTo("l = binary.LittleEndian.AppendUint32(l, w)\nl = binary.BigEndian.AppendUint32(l, x[i])"));
    Assert.That(this.Body("t := le(w)\nv := le(x[i])\nl = append(l, t...)\nl = append(l, v...)"), Is.EqualTo("t := w\nv := x[i]\nl = binary.LittleEndian.AppendUint32(l, t)\nl = binary.LittleEndian.AppendUint32(l, v)"));
  });

  [Test]
  public void ACommentInFront_Stays() {
    var tree = this.Run(Little + "func F(l []uint8, w uint32) {\n\tw = 1\n\tt := le(w)\n\tl = append(l, t...)\n}\n");
    var function = (GoFuncDecl)GoSyntaxReader.ReadDeclarations("func F(l []uint8, w uint32) {\n\tt := le(w)\n\tl = append(l, t...)\n}\n")[0];
    function = function with { Body = new([function.Body.Statements[0] with { Leading = new(0, ["the word"]) }, function.Body.Statements[1]]) };
    tree = GoWordAppends.Run(tree with { Declarations = [tree.Declarations[0], function] }, GoProfile.Default, this._applied.Add);
    Assert.That(((GoFuncDecl)tree.Declarations[1]).Body.Statements.Single().Leading.Comments, Is.EqualTo(new[] { "the word" }));
  }

  [Test]
  public void AProfile_WritesWhatTheListedOneBelowItDoes() => Assert.Multiple(() => {
    Assert.That(this.Body("t := le(w)\nl = append(l, t...)", profile: "go1.20"), Does.StartWith("t := le(w)"));
    Assert.That(this.Body("t := le(w)\nl = append(l, t...)", profile: "go1.21"), Does.StartWith("l = binary."));
  });

  [Test]
  public void ThePass_IsSwitchedOffByItsNumber() {
    var module = JavaScriptFrontend.Import("s.js", "/** @param {uint32} w */ function u(w) { w = w >>> 0; return [w & 0xFF, (w >>> 8) & 0xFF, (w >>> 16) & 0xFF, (w >>> 24) & 0xFF]; } export function f(n) { const l = []; l.push(...u((n + 258) >>> 0)); return l.length; }").Module!;
    var reported = GoEmitter.Emit(module, GoProfile.Default, FloatMode.Accurate, null, TargetPassOptions.Default).Applications.Select(application => application.ToString());
    string Text(TargetPassOptions passes) => GoEmitter.Emit(module, GoProfile.Default, FloatMode.Accurate, null, passes).Files.First(file => file.Path.EndsWith(".go", StringComparison.Ordinal)).Content;
    Assert.Multiple(() => {
      Assert.That(reported, Is.EqualTo(new[] { "O0141 endian store from byte stores: u into 'F'" }));
      Assert.That(Text(TargetPassOptions.Default), Does.Contain("binary.LittleEndian.AppendUint32(").And.Contain("\"encoding/binary\""));
      Assert.That(Text(new() { Disabled = new HashSet<string> { "O0141" } }), Does.Not.Contain("binary"));
      Assert.That(Text(TargetPassOptions.None), Does.Not.Contain("binary"));
    });
  }

}
