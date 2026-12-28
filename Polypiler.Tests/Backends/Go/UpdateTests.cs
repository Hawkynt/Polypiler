using System;
using System.Linq;
using NUnit.Framework;
using Polypiler.Core.Backends.Go.Passes;
using Polypiler.Core.Backends.Go.Printing;
using Polypiler.Core.Backends.Go.Syntax;

namespace Polypiler.Tests.Backends.Go;

/// <summary>Steps of a value, <c>x op= y</c> (#3901). The packages are built and run in <c>tests/features/lang/go/be-go-updates.feature</c>.</summary>
[TestFixture]
public sealed class UpdateTests {

  private static string Body(string body) {
    var tree = GoUpdates.Run(new([], "p", [], GoSyntaxReader.ReadDeclarations($"func F() {{\n{body}\n}}\n")));
    return Lines(GoPrinter.Print(tree.Declarations[0]).Split("{\n", 2)[1]);
  }

  private static string Lines(string text) => string.Join("\n", text.Split('\n').Select(line => line.Trim()).Where(line => line.Length > 0).SkipLast(1));

  [TestCase("+")]
  [TestCase("-")]
  [TestCase("*")]
  [TestCase("/")]
  [TestCase("%")]
  [TestCase("&")]
  [TestCase("|")]
  [TestCase("^")]
  [TestCase("<<")]
  [TestCase(">>")]
  [TestCase("&^")]
  public void EveryOperator_IsAStep(string op) => Assert.That(Body($"x = x {op} y"), Is.EqualTo($"x {op}= y"));

  [TestCase("s.n = s.n + f(y)", "s.n += f(y)")]
  [TestCase("(*a)[i] = (*a)[i] ^ b[i]", "(*a)[i] ^= b[i]")]
  [TestCase("a[i+1] = a[i+1] ^ b", "a[i+1] ^= b")]
  [TestCase("a[int(i)] = a[int(i)] ^ b", "a[int(i)] ^= b")]
  [TestCase("a[plyFloatToInt32Checked(i)] = a[plyFloatToInt32Checked(i)] ^ b", "a[plyFloatToInt32Checked(i)] ^= b")]
  [TestCase("x = x - (a - b)", "x -= a - b")]
  [TestCase("x = x * (a + b)", "x *= a + b")]
  [TestCase("x = x << (n & 31)", "x <<= n & 31")]
  public void APlace_IsEvaluatedOnce(string body, string expected) => Assert.That(Body(body), Is.EqualTo(expected));

  [TestCase("x = x ^ a ^ b", "x ^= a ^ b")]
  [TestCase("x = x ^ a ^ b ^ c", "x ^= a ^ b ^ c")]
  [TestCase("x = x | a&b | c", "x |= a&b | c")]
  [TestCase("x = x & a & b", "x &= a & b")]
  public void JoinedOperandsOfIntegers_AreOneStep(string body, string expected) => Assert.That(Body(body), Is.EqualTo(expected));

  [TestCase("x = x + 1", "x++")]
  [TestCase("x = x - 1", "x--")]
  [TestCase("x = x + 2", "x += 2")]
  [TestCase("x = x + 1.0", "x += 1.0")]
  [TestCase("x = x * 1", "x *= 1")]
  public void OneMore_IsAnIncrement(string body, string expected) => Assert.That(Body(body), Is.EqualTo(expected));

  [TestCase("for i := 0; i < n; i = i + 4 {\ng()\n}", "for i := 0; i < n; i += 4 {\ng()\n}")]
  [TestCase("outer:\nfor i := 0; i < n; i = i + 1 {\ncontinue outer\n}", "outer:\nfor i := 0; i < n; i++ {\ncontinue outer\n}")]
  [TestCase("if y {\nx = x ^ 2\n}", "if y {\nx ^= 2\n}")]
  [TestCase("g(func() {\nx = x ^ 2\n})", "g(func() {\nx ^= 2\n})")]
  public void EveryStatement_IsLookedAt(string body, string expected) => Assert.That(Body(body), Is.EqualTo(expected));

  [TestCase("x = x + a + b")]
  [TestCase("x = x * a * b")]
  [TestCase("x = x ^ a | b")]
  [TestCase("x = y ^ x")]
  [TestCase("x = y ^ a")]
  [TestCase("x = x == y")]
  [TestCase("x = -x")]
  [TestCase("x := x ^ a")]
  [TestCase("x, y = x^a, y")]
  [TestCase("a[0] = a[1] ^ 80")]
  [TestCase("a[f()] = a[f()] ^ 80")]
  [TestCase("a[s.f()] = a[s.f()] ^ 80")]
  [TestCase("for {\ng()\n}")]
  public void AnythingElse_Stays(string body) => Assert.That(Body(body), Is.EqualTo(Lines(body + "\n}")));

  [Test]
  public void TheHelpersAndOtherDeclarations_Stay() {
    var declarations = GoSyntaxReader.ReadDeclarations("func plyF(x int32) int32 {\n\tx = x ^ 2\n\treturn x\n}\n\nconst a = 5\n");
    var tree = GoUpdates.Run(new([], "p", [], [declarations[0] with { IsHelper = true }, declarations[1]]));
    Assert.Multiple(() => {
      Assert.That(GoPrinter.Print(tree.Declarations[0]), Does.Contain("x = x ^ 2"));
      Assert.That(tree.Declarations[1], Is.SameAs(declarations[1]));
      Assert.That(() => GoUpdates.Run(null!), Throws.TypeOf<ArgumentNullException>());
    });
  }

  [Test]
  public void TheLinesInFront_StayInFront() {
    GoStmt Commented(string body) => ((GoFuncDecl)GoSyntaxReader.ReadDeclarations($"func F() {{\n\t{body}\n}}\n")[0]).Body.Statements[0] with { Leading = new(0, ["why"]) };
    foreach (var body in new[] { "x = x + 1", "x = x + 2" }) {
      var function = (GoFuncDecl)GoSyntaxReader.ReadDeclarations("func F() {\n}\n")[0];
      var tree = GoUpdates.Run(new([], "p", [], [function with { Body = new([Commented(body)]) }]));
      Assert.That(GoPrinter.Print(tree.Declarations[0]), Does.Contain("// why\n\tx"));
    }
  }

}
