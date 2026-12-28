using System.Collections.Generic;
using System.Linq;
using NUnit.Framework;
using Polypiler.Backends.Testing;
using Polypiler.Core.Backends.CSharp;
using Polypiler.Core.Frontends.CSharp;
using Polypiler.Core.IR;
using Polypiler.Prototype.Testing;

namespace Polypiler.Tests.Frontends.CSharp;

/// <summary>
/// Steps of pointers whose value is used (#3727): what the module computes, interpreted and written back as C#,
/// against the C# compiler's build of the same source, where the step stands, and what stays refused, by name.
/// </summary>
[TestFixture]
public sealed class CSharpPointerStepTests {

  private const string Refusal = "a step of a pointer whose value is used";

  private static string Snippet(string members) => $"using System; public static unsafe class Snippet {{ {members} }}";

  /// <summary>A method over the pinned elements 1, 2, 4, 8, 16, 32 and a walking pointer <c>q</c>, which starts at the element <c>n</c>.</summary>
  private static string Walk(string body, string others = "")
    => $"{others} public static int F(int n) {{ int[] a = {{ 1, 2, 4, 8, 16, 32 }}; int r = 0; fixed (int* p = a) {{ int* q = p + n; {body} r = r * 10 + (int)(q - p); }} foreach (var v in a) r = r * 7 + v; return r; }}";

  private static IrModule AgreesWithDotNet(string members) {
    var source = Snippet(members);
    var module = PrototypeFixture.Import("Snippet.cs", source);
    Assert.That(IrVerifier.Verify(module), Is.Empty);
    var original = GeneratedCSharp.Compile(source, false);
    var written = GeneratedCSharp.CompileSource(LegalizedCSharp.Emit(module, CSharpProfile.Default)[0].Content);
    foreach (var call in new[] { 1, 2, 3 }.Select(n => new PrototypeCall("F", [n]))) {
      Assert.That(PrototypeFixture.InterpretedOutcome(module, call), Is.EqualTo(original.Outcome(call)), call.ToString());
      Assert.That(written.Outcome(call), Is.EqualTo(original.Outcome(call)), call.ToString());
    }

    return module;
  }

  /// <summary>Test design 1 and 3: the four steps in a statement, on either side of an assignment and in arguments.</summary>
  [TestCase("*q++ = 5;", TestName = "written through, then stepped")]
  [TestCase("*q-- = 5;", TestName = "written through, then stepped back")]
  [TestCase("*++q = 5;", TestName = "stepped, then written through")]
  [TestCase("*--q = 5;", TestName = "stepped back, then written through")]
  [TestCase("r = *q++;", TestName = "read, then stepped")]
  [TestCase("r = *++q + 1;", TestName = "stepped, then read")]
  [TestCase("*q++ += 3; *q++ ^= n; ++*q++;", TestName = "compound assignments and a step of the element")]
  [TestCase("int* s = p; *s++ = *q++; *s++ = *q++; r = (int)(s - p);", TestName = "two pointers")]
  [TestCase("*q++ = *q++;", TestName = "one pointer on both sides")]
  [TestCase("r = *q++ * 100 + *q++; r = r * 3 + *q++ - q[-2];", TestName = "one pointer twice, and read behind the step")]
  [TestCase("r = *++q * 100 + *--q;", TestName = "one pointer forth and back")]
  [TestCase("a[n] = *q++; r = a[n] + *q++;", TestName = "an array beside the step")]
  [TestCase("int i = 0; a[i++] = *q++; r = i;", TestName = "a step of an index beside it")]
  [TestCase("var s = a.AsSpan(1); s[0] = *q++;", TestName = "an element of a span beside it")]
  [TestCase("_ = *q++;", TestName = "a discard")]
  [TestCase("int* s; s = q++; r = *s; s = ++q; r += *s; q = q++;", TestName = "the pointer itself")]
  [TestCase("r = ((byte*)q++)[0] + *(short*)++q;", TestName = "a cast between pointers around it")]
  public void Step_InAStatement(string body) => AgreesWithDotNet(Walk(body));

  /// <summary>Test design 1: arguments, evaluated from left to right, by position and by name, of functions that write.</summary>
  [TestCase("r = Mac(r, *q++, *s++); r = Mac(r, *q++, *s++);", TestName = "two pointers in arguments")]
  [TestCase("r = Mac(l: *q++, a: *q++, b: *q++);", TestName = "named arguments")]
  [TestCase("r = Mac(Put(s, 9), *q++, Put(s, 8));", TestName = "calls that write beside it")]
  [TestCase("Put(q++, 7); Put(++q, 6);", TestName = "the pointer handed on")]
  public void Step_InArguments(string body)
    => AgreesWithDotNet(Walk("int* s = p;" + body, "static int Mac(int l, int a, int b) => l * 31 + a * 5 - b; static int Put(int* to, int v) { *to = v; return v + 1; }"));

  /// <summary>Test design 2 and 3: every place a step may stand in.</summary>
  [TestCase("int x = *q++, y = *++q; r = x * 50 + y;", TestName = "initializers of locals")]
  [TestCase("int* s = q++; r = *s;", TestName = "the initializer of a pointer")]
  [TestCase("if (*q++ == 2) r = 1; else if (*q++ == 4) r = 2; else r = *q;", TestName = "the condition of an if")]
  [TestCase("while (*q++ != 8) ++r;", TestName = "the condition of a while")]
  [TestCase("while (*++q != 16) { if (*q == 8) continue; ++r; }", TestName = "the condition of a while with a continue")]
  [TestCase("do { if (*q == 4) continue; ++r; } while (*++q != 16);", TestName = "the condition of a do")]
  [TestCase("switch (*q++) { case 2: r = 5; break; case 4: r = *q++; break; default: r = 7; break; }", TestName = "the value of a switch")]
  [TestCase("int c = n; while (c-- > 0) r += *q++;", TestName = "the body of a loop without braces")]
  [TestCase("for (int i = 0; i < n; i++, *q++ = i) r += i;", TestName = "the step of a for")]
  [TestCase("try { *q++ = 3; r = *q++; } catch (IndexOutOfRangeException) { r = -1; }", TestName = "in a try")]
  [TestCase("goto on; on: int x = *q++; r = x;", TestName = "a declaration a jump leads to")]
  public void Step_InAPlace(string body) => AgreesWithDotNet(Walk(body));

  /// <summary>Test design 3: what a function returns, an arm of a conditional expression among them.</summary>
  [TestCase("static int G(int* q) => *q++;", TestName = "returned by an expression")]
  [TestCase("static int G(int* q) { return *++q * 3 + *q--; }", TestName = "returned by a statement")]
  [TestCase("static int G(int* q) { return *q > 2 ? *q++ + *q : *++q; }", TestName = "returned by an arm")]
  [TestCase("static void Copy(byte* d, byte* s, int n) { while (n-- > 0) *d++ = *s++; } static int G(int* q) { byte* b = stackalloc byte[8]; Copy(b, (byte*)q, 8); return (int)*(long*)b; }", TestName = "bytes copied")]
  [TestCase("static int G(int* q) { long* w = stackalloc long[3]; long* e = w; *e++ = *q++; *e++ = *q; return (int)(w[0] * 9 + w[1] + (e - w)); }", TestName = "elements of 8 bytes")]
  public void Step_Returned(string others) => AgreesWithDotNet(Walk("r = G(q);", others));

  /// <summary>Test design 2: a walk over no element and to the end of the array.</summary>
  [Test]
  public void Walk_ToTheEnd()
    => AgreesWithDotNet("static int Sum(int* p, int n) { int t = 0; while (n-- > 0) t = t * 10 + *p++; return t; } public static int F(int n) { int[] a = { 1, 2, 3 }; fixed (int* p = a) return Sum(p, n) * 7 + Sum(p, 0) + Sum(p + 3 - n, n); }");

  /// <summary>Specification: a postfix step stands behind its statement, and needs no variable, where the pointer is named once.</summary>
  [Test]
  public void PostfixStep_StandsBehindItsStatement() {
    var module = PrototypeFixture.Import("Snippet.cs", Snippet("static void Copy(int* d, int* s) { *d++ = *s++; int x = *s++; *d = x; } public static int F(int n) => n;"));
    var copy = module.Functions.Single(function => function.Name == "Copy").Body.Statements;
    Assert.That(copy.Select(statement => statement.GetType()), Is.EqualTo(new[] { typeof(IrExprStmt), typeof(IrAssign), typeof(IrAssign), typeof(IrDeclare), typeof(IrAssign), typeof(IrExprStmt) }));
    Assert.That(copy.OfType<IrAssign>().Select(assign => assign.Local.Name), Is.EqualTo(new[] { "d", "s", "s" }));
  }

  /// <summary>Specification: a generic method, which is lowered once for each type, has its steps in the same places every time.</summary>
  [Test]
  public void GenericMethod_StepsAlikeForEveryType() {
    var module = AgreesWithDotNet(Walk("r = G(q, 1) + G(q, 2L);", "static int G<T>(int* p, T x) { *p++ = 3; int t = *p++; *p = t + 1; return t; }"));
    var steps = module.Functions.Where(function => function.Name != "F").Select(function => function.Body.Statements.Select(statement => statement.GetType()).ToList()).ToList();
    Assert.That(steps, Has.Count.EqualTo(2));
    Assert.That(steps[1], Is.EqualTo(steps[0]));
    Assert.That(steps[0].Count(type => type == typeof(IrDeclare)), Is.EqualTo(1), "the variable t");
  }

  /// <summary>Test design 4: a step that cannot stand in front of or behind its statement.</summary>
  [TestCase("if (n > 1 && *q++ == 1) r = 1;", TestName = "taken only sometimes")]
  [TestCase("r = n > 1 ? *q++ : 0;", TestName = "an arm of a conditional expression")]
  [TestCase("for (; *q++ != 8;) ++r;", TestName = "the condition of a for")]
  [TestCase("do { ++r; } while (*q++ != 8);", TestName = "a postfix step in the condition of a do")]
  [TestCase("var b = new int[*q++]; r = b.Length;", TestName = "the length of an array")]
  [TestCase("r = q[0] + *q++;", TestName = "behind a read of the pointer")]
  [TestCase("q[1] = *q++;", TestName = "behind a target that names the pointer")]
  [TestCase("r = Math.Max(*q, *++q);", TestName = "behind an argument that reads the pointer")]
  [TestCase("q += *q++;", TestName = "a compound assignment of the pointer")]
  [TestCase("try { r = a[n] + *q++; } catch (IndexOutOfRangeException) { r = 1; }", TestName = "in a try behind what may trap")]
  public void Step_IsRefused(string body) {
    var result = CSharpFrontend.Import("Snippet.cs", Snippet(Walk(body)));
    Assert.That(result.Module, Is.Null);
    var problems = string.Join("\n", result.Diagnostics);
    Assert.That(problems, Does.Contain(CSharpFrontend.Unsupported).And.Contain(Refusal));
  }

}
