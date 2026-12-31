using System.Linq;
using NUnit.Framework;
using Polypiler.Core.Backends.Go;
using Polypiler.Core.IR;
using Polypiler.Prototype.Testing;

namespace Polypiler.Tests.Backends.Go;

/// <summary>
/// A clause for <c>IndexOutOfRangeException</c> beside lists, whose indexes out of range panic with the same text (#4456):
/// taken where a test keeps the index of every list inside, refused where one may be outside.
/// </summary>
[TestFixture]
public sealed class TestedIndexTests {

  private static string[] Problems(string helper, string members = "")
    => [.. GoEmitter.Check(PrototypeFixture.Import("S.cs", $"using System; using System.Collections.Generic; public static class S {{ static int _g; static void Touch(List<int> l) {{ l.Clear(); }} {members} static int G(List<int> l, int[] a, int i, long w, uint u) {{ {helper} }} public static int F(List<int> l, int[] a, int i) {{ try {{ return G(l, a, i, i, 3) + a[i]; }} catch (IndexOutOfRangeException) {{ return -1; }} }} }}"), GoProfile.Default).Select(problem => problem.ToString())];

  private const string Guard = "if (i < 0 || i >= l.Count) throw new IndexOutOfRangeException(); ";

  [TestCase(Guard + "return l[i];", TestName = "Go tested index: one condition")]
  [TestCase("if (i < 0) return 0; if (i >= l.Count) return 1; return l[i];", TestName = "Go tested index: two conditions")]
  [TestCase("if (i < 0 || !(i < l.Count)) return 0; return l[i];", TestName = "Go tested index: a denied comparison")]
  [TestCase("if (w < 0 || w >= l.Count) return 0; return l[(int)w];", TestName = "Go tested index: an index of 64 bits")]
  [TestCase("if (i < 0 || (long)i >= l.Count) return 0; return l[i];", TestName = "Go tested index: compared in 64 bits")]
  [TestCase("if (u >= (uint)l.Count) return 0; return l[(int)u];", TestName = "Go tested index: an unsigned index")]
  [TestCase("var n = l.Count; if (i < 0 || i >= n) return 0; return l[i];", TestName = "Go tested index: a length in a variable")]
  [TestCase("int n; n = l.Count; if (i < 0 || i >= n) return 0; return l[i];", TestName = "Go tested index: a length assigned")]
  [TestCase(Guard + "l[i] = 3; return l[i];", TestName = "Go tested index: a write")]
  [TestCase(Guard + "l.RemoveAt(i); return 0;", TestName = "Go tested index: a removal")]
  [TestCase(Guard + "if (w > 3) return l[i]; else return l[i] + 1;", TestName = "Go tested index: in both branches")]
  [TestCase(Guard + "{ return l[i]; }", TestName = "Go tested index: in a block")]
  [TestCase(Guard + "i = l[i]; return i;", TestName = "Go tested index: read before it is written")]
  [TestCase("while (true) { if (i < 0 || i >= l.Count) break; return l[i]; } return 0;", TestName = "Go tested index: inside a loop")]
  [TestCase("if (i < 0 || i >= a.Length) return 0; return a[i];", TestName = "Go tested index: an array")]
  [TestCase("if (i < 0 || i >= a.Length) return 0; a[i] = 4; return 0;", TestName = "Go tested index: a write of an array")]
  public void AnIndexThatIsTested_IsNoOneOfAList(string helper) => Assert.That(Problems(helper), Is.Empty);

  [TestCase("return l[i];", TestName = "Go tested index: no test")]
  [TestCase("if (i >= l.Count) return 0; return l[i];", TestName = "Go tested index: no lower bound")]
  [TestCase("if (i < 0) return 0; return l[i];", TestName = "Go tested index: no upper bound")]
  [TestCase("if (i < 1 || i >= l.Count) return 0; return l[i - 1];", TestName = "Go tested index: another index")]
  [TestCase("if (i < 0 || i > l.Count) return 0; return l[i];", TestName = "Go tested index: the length itself")]
  [TestCase("if (i < 0 && i >= l.Count) return 0; return l[i];", TestName = "Go tested index: both at once")]
  [TestCase("if (i < 0 || i >= l.Count) _g = 1; return l[i];", TestName = "Go tested index: a branch that goes on")]
  [TestCase("if (i < 0 || i >= l.Count) return 0; else _g = 1; return l[i];", TestName = "Go tested index: a branch with another")]
  [TestCase("if (i < 0 || i >= l.Count || i++ > 7) return 0; return l[i];", TestName = "Go tested index: stepped in the test")]
  [TestCase(Guard + "i++; return l[i];", TestName = "Go tested index: stepped behind it")]
  [TestCase(Guard + "i = 7; return l[i];", TestName = "Go tested index: assigned behind it")]
  [TestCase(Guard + "if (w > 3) i = 9; return l[i];", TestName = "Go tested index: assigned in a branch")]
  [TestCase(Guard + "return i++ + l[i];", TestName = "Go tested index: stepped in the statement")]
  [TestCase(Guard + "if (i++ > 1) return l[i]; return 0;", TestName = "Go tested index: stepped in a condition")]
  [TestCase(Guard + "l = new List<int>(); return l[i];", TestName = "Go tested index: another list")]
  [TestCase(Guard + "l.Clear(); return l[i];", TestName = "Go tested index: a shorter list")]
  [TestCase(Guard + "Touch(l); return l[i];", TestName = "Go tested index: a call behind it")]
  [TestCase(Guard + "if (T(l)) return l[i]; return 0;", TestName = "Go tested index: a call in a condition")]
  [TestCase("if (i < 0 || i >= l.Count || T(l)) return 0; return l[i];", TestName = "Go tested index: a call in the test")]
  [TestCase("if (w < 0 || (int)w >= l.Count) return 0; return l[(int)w];", TestName = "Go tested index: compared in fewer bits")]
  [TestCase("if ((int)u >= l.Count) return 0; return l[(int)u];", TestName = "Go tested index: an unsigned index as a signed one")]
  [TestCase("var n = l.Count; l.Clear(); if (i < 0 || i >= n) return 0; return l[i];", TestName = "Go tested index: a length of before")]
  [TestCase("var n = l.Count; n++; if (i < 0 || i >= n) return 0; return l[i];", TestName = "Go tested index: a length that is stepped")]
  [TestCase(Guard + "while (l[i] > 3) { i++; } return 0;", TestName = "Go tested index: asked again by a loop")]
  [TestCase(Guard + "for (var k = 0; k < 3; k++) { _g += l[i]; i++; } return 0;", TestName = "Go tested index: stepped by a loop")]
  [TestCase(Guard + "Func<int> f = () => l[i]; i = 90; return f();", TestName = "Go tested index: read later")]
  public void AnIndexThatMayBeOutside_IsRefused(string helper)
    => Assert.That(Problems(helper, "static bool T(List<int> l) { l.Clear(); return false; }"), Is.Not.Empty.And.All.Contain("PLY2160").And.All.Contain("catch of IndexOutOfRangeException where an index"));

}
