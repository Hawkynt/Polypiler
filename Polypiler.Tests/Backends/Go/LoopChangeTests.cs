using System;
using System.Linq;
using NUnit.Framework;
using Polypiler.Backends.Testing;
using Polypiler.Core.Backends.Go;
using Polypiler.Core.IR;
using Polypiler.Prototype.Testing;

namespace Polypiler.Tests.Backends.Go;

/// <summary>
/// Checked loops in Go (#4439): refused where a step may come behind a change of the collection, a plain loop where
/// none does; told by a variable where its own statements change the list (#4956). <c>GoLookupSteps</c> runs <see cref="GoLoopCases"/> and <see cref="GoToldLoopCases"/> against .NET.
/// </summary>
[TestFixture]
public sealed class LoopChangeTests {

  private static IrModule Imported(string members)
    => PrototypeFixture.Import("S.cs", $"using System; using System.Collections.Generic; public class N {{ public int V; }} public static class S {{ {members} }}");

  private static string[] Problems(string members) => [.. GoEmitter.Check(Imported(members), GoProfile.Default).Select(problem => problem.ToString())];

  private static string Text(string members) => string.Join('\n', GoFixtures.Translate(Imported(members)).Files!.Select(file => file.Content));

  /// <summary>Whether a loop reckons with a change of its list: it is refused, or asks a variable before every step. Judged as it is written, before the optimizer.</summary>
  private static bool Reckons(string members) => Problems(members) is { Length: > 0 } problems ? problems.Any(problem => problem.Contains("PLY2160", StringComparison.Ordinal)) : GoEmitter.Emit(Imported(members), GoProfile.Default).Any(file => file.Content.Contains("= plyNextIndex(", StringComparison.Ordinal));

  private static string Method(string body) => $"private static void Grow(List<int> l) {{ l.Add(1); }} private static bool More(List<int> l) {{ l.Add(1); return true; }} public static int F(List<int> l, int n) {{ var s = 0; foreach (var x in l) {{ {body} }} return s + l.Count; }}";

  private static string[] InLoop(string body) => Problems(Method(body));

  // Rows 1, 2 and 6.
  [TestCase("if (x > n) { l.Add(x); break; }", TestName = "Go checked loop: a change, then break")]
  [TestCase("if (x > n) { l.Add(x); return 5; }", TestName = "Go checked loop: a change, then return")]
  [TestCase("if (x > n) { l.Add(x); throw new InvalidOperationException(\"x\"); }", TestName = "Go checked loop: a change, then throw")]
  [TestCase("if (x > n) return l.Remove0();", TestName = "Go checked loop: a change in what is returned")]
  [TestCase("if (x > n) { Grow(l); s += x; if (s > 9) s--; l[0] = s; break; }", TestName = "Go checked loop: statements between the change and the jump")]
  [TestCase("if (x > n) { s++; if (x > 9) { l.Clear(); break; } s += 2; }", TestName = "Go checked loop: two conditions deep")]
  [TestCase("if (x > n) s++; else { l.Clear(); break; }", TestName = "Go checked loop: in the other arm")]
  [TestCase("if (x > n) { l.Add(1); break; } if (x < 0) { l.Add(2); return 1; } s += x;", TestName = "Go checked loop: two changes that leave")]
  [TestCase("l.Add(x); break;", TestName = "Go checked loop: one step only")]
  [TestCase("if (x > n) { l.Add(1); while (s < 5) { s++; if (s == 3) break; } break; }", TestName = "Go checked loop: a loop of its own before the jump")]
  public void AChangeThatLeaves_IsNoneForTheLoop(string body)
    => Assert.That(InLoop(body.Replace("l.Remove0()", "(More(l) ? 1 : 0)", StringComparison.Ordinal)), Is.Empty);

  // Row 5 and the last of row 6.
  [TestCase("if (x > n) l.Add(x);", TestName = "Go checked loop: a change and a step")]
  [TestCase("l.Add(x); if (x > n) break;", TestName = "Go checked loop: a change in front of a condition")]
  [TestCase("if (x > n) { l.Add(x); if (s > 3) continue; break; }", TestName = "Go checked loop: continue between the change and the jump")]
  [TestCase("if (x > n) { try { l.Add(x); s /= n; } catch (DivideByZeroException) { s = 1; } }", TestName = "Go checked loop: a change in a try")]
  [TestCase("if (x > n) { l.Add(x); try { s /= n; } catch (DivideByZeroException) { s = 1; } break; }", TestName = "Go checked loop: a try between the change and the jump")]
  [TestCase("while (s < 5) { s++; l.Add(x); break; }", TestName = "Go checked loop: the break of an inner loop")]
  [TestCase("if (x > n) { s++; if (x > 9) l.Clear(); s += 2; }", TestName = "Go checked loop: two conditions deep and a step")]
  [TestCase("if (x > n) s++; else l.Clear();", TestName = "Go checked loop: in the other arm and a step")]
  public void AStepBehindAChangeOfItsOwn_IsTold(string body) {
    var text = Text(Method(body));
    Assert.That(text, Does.Contain("for t, changed := 0, false; t < len(*l); t = plyNextIndex(t, changed) {"));
    Assert.That(text, Does.Contain("changed = true").And.Not.Contain("== l {"), "the variable looped over needs no test");
  }

  [TestCase("if (More(l)) s++;", TestName = "Go checked loop: a change in a condition")]
  [TestCase("if (x > n) Grow(l);", TestName = "Go checked loop: a change in a function")]
  [TestCase("if (x > n) Grow(l); else l.Add(x);", TestName = "Go checked loop: a change in a function and one of its own")]
  [TestCase("Action g = () => l.Add(x); if (x > n) g();", TestName = "Go checked loop: a change in a closure")]
  [TestCase("l.Add(More(l) ? 1 : 2);", TestName = "Go checked loop: a change in the value of another")]
  public void AStepBehindAChangeOfACall_IsRefused(string body) => Assert.That(InLoop(body), Has.One.Items.And.All.Contain("PLY2160").And.All.Contain("a checked loop over a list<i32>"));

  [TestCase("private static List<int> Id(List<int> l) => l; public static int F(List<int> l) { foreach (var x in l) Id(l).Add(x); return l.Count; }", TestName = "Go checked loop: the list a call gives")]
  [TestCase("public static IEnumerable<int> F(List<int> l) { foreach (var x in l) { l.Add(x); yield return x; } }", TestName = "Go checked loop: a change in an iterator")]
  public void AChangeNoVariableTells_IsRefused(string members) => Assert.That(Problems(members), Has.Some.Contains("PLY2160"));

  // A list that may be another one is asked for, one that is another one is not told of.
  [TestCase("public static int F(List<int> l, List<int> r) { foreach (var x in l) r.Add(x); return r.Count; }", "if r == l {", TestName = "Go told loop: another parameter")]
  [TestCase("private static List<int> _k = new List<int>(); public static int F(List<int> l) { foreach (var x in l) { _k.Add(x); _k.Add(1); } return 0; }", "if k == l {", TestName = "Go told loop: a global, two appends in one")]
  [TestCase("private static List<int> _k = new List<int>(); public static int F(List<int> l) { foreach (var x in _k) l.Add(x); return 0; }", "if l == t {", TestName = "Go told loop: over a global")]
  [TestCase("public static int F(List<int> l) { var k = l; foreach (var x in l) { l = new List<int>(); k.Add(x); } return 0; }", "if k == t {", TestName = "Go told loop: over a variable that gets another list")]
  public void AListThatMayBeAnotherOne_IsComparedFirst(string members, string expected) => Assert.That(Text(members), Does.Contain(expected));

  [Test]
  public void ALoopOfAppends_KeepsItsPasses_WhereALoopIsTold() {
    var text = Text("public static int F(List<int> l, int[] a, int n) { foreach (var x in l) { if (x == n) foreach (var y in a) l.Add(y); if (x == 3) for (var i = 0; i < a.Length; i++) l.Add(a[i]); } return l.Count; }");
    Assert.That(text, Does.Not.Contain("a..."));
    Assert.That(text.Split("changed = true"), Has.Length.EqualTo(3));
  }

  // Each change tells behind itself, where it was made.
  [TestCase("l.Insert(1, n);", "*l = slices.Insert(*l, 1, n)\n\t\tchanged = true\n", "go1.27", TestName = "Go told loop: an insertion")]
  [TestCase("l.Insert(1, n);", "(*l)[1:]...)...)\n\t\tchanged = true\n", "go1.18", TestName = "Go told loop: an insertion below 1.21")]
  [TestCase("l.Clear();", "*l = (*l)[:0]\n\t\tchanged = true\n", "go1.27", TestName = "Go told loop: a clear")]
  [TestCase("l.RemoveAt(0);", "*l = (*l)[1:]\n\t\tchanged = true\n", "go1.27", TestName = "Go told loop: the first element removed")]
  [TestCase("l.RemoveAt(n);", "(*l)[n+1:]...)\n\t\tchanged = true\n", "go1.27", TestName = "Go told loop: an element removed")]
  [TestCase("l[0] = n;", "(*l)[0] = n\n\t\tchanged = true\n", "go1.27", TestName = "Go told loop: a written element")]
  [TestCase("l[0]++;", "(*l)[0]++\n\t\tchanged = true\n", "go1.27", TestName = "Go told loop: a counted element")]
  public void AChange_TellsBehindItself(string body, string expected, string profile)
    => Assert.That(string.Join('\n', GoEmitter.Emit(Imported($"public static int F(List<int> l, int n) {{ foreach (var x in l) {{ {body} }} return n; }}"), GoProfile.Parse(profile)).Select(file => file.Content)), Does.Contain(expected));

  /// <summary>A change in a loop in a loop tells both, each of its own list.</summary>
  [Test]
  public void AChange_TellsEveryLoopAroundIt() {
    var text = Text("public static int F(List<int> l, List<int> q) { var s = 0; foreach (var x in l) foreach (var y in q) { s += x * y; if (s > 9) l.Add(y); } return s; }");
    Assert.That(text, Does.Contain("*l = append(*l, y)\n\t\t\t\tchanged = true\n\t\t\t\tif l == q {\n\t\t\t\t\tchanged2 = true\n"));
  }

  /// <summary>Boundary: an empty list loses no element, so nothing is told.</summary>
  [TestCase(true)]
  [TestCase(false)]
  public void TheLastElementRemoved_TellsWhereThereIsOne(bool isRead) {
    var (list, element, last) = (GoIr.L("l", IrType.List(IrType.Object(Item))), GoIr.L("x", IrType.Object(Item)), GoIr.L("v", IrType.Object(Item)));
    var removal = new IrCollection(IrCollectionOp.ListRemoveLast, IrType.Object(Item), [GoIr.R(list)]);
    IrStmt[] body = isRead ? [new IrDeclare(last, removal), new IrReturn(new IrIsNull(GoIr.R(last)))] : [new IrExprStmt(removal)];
    var loop = new IrForEachCollection(GoIr.R(list), EnumerationMode.Checked, element, null, isRead ? new IrBlock([body[0], new IrIf(new IrIsNull(GoIr.R(last)), new IrBlock([body[1]]), null)]) : new IrBlock(body));
    var function = GoIr.Function("f", IrType.Bool, [list], loop, new IrReturn(new IrConst(IrType.Bool, 0)));
    var text = GoIr.Emit(new IrModule("M", [function]) { Types = [Item] });
    Assert.That(text, Does.Match(@"if n := len\(\*l\); n > 0 \{\n(\t+\w+ = .*\n)?\t+\*l = \(\*l\)\[:n-1\]\n\t+changed = true\n\t+\}"));
  }

  private static readonly IrClassType Item = Defined();

  private static IrClassType Defined() {
    var type = new IrClassType("Item");
    type.Define([new IrField("Value", IrType.I32, false)]);
    type.DefineMembers([], [], [], []);
    return type;
  }

  /// <summary>The handler of a class the trap is of knows its text where a loop may panic with it, and only there.</summary>
  [TestCase("l.Add(x);", true)]
  [TestCase("if (x > 3) { l.Add(x); break; }", false)]
  [TestCase("s += x;", false)]
  public void AHandler_KnowsThePanic(string body, bool knows)
    => Assert.That(Text($"public static int F(List<int> l) {{ var s = 0; try {{ foreach (var x in l) {{ {body} }} }} catch (InvalidOperationException) {{ return -1; }} return s; }}").Contains("collection modified", StringComparison.Ordinal), Is.EqualTo(knows));

  // #4457: a collection nothing but its variable can reach is not the one the loop goes over.
  [TestCase("public static List<int> F(List<int> l) { var r = new List<int>(); foreach (var x in l) r.Add(x * 2); return r; }", TestName = "Go own collection: an append")]
  [TestCase("public static List<int> F(List<int> l) { var r = new List<int>(l); foreach (var x in l) if (x > 1) { r[0] = x; r.Insert(0, x); } else r.Clear(); return r; }", TestName = "Go own collection: every change of a copy")]
  [TestCase("public static int F(List<int> l) { var s = 0; foreach (var x in l) { var r = new List<int>(); r.Add(x); foreach (var y in r) s += y; } return s; }", TestName = "Go own collection: made in the loop, looped over in it")]
  [TestCase("public static List<int> F(List<int> l) { var r = new List<int>(); foreach (var x in l) foreach (var y in l) { try { r.Add(x / y); } catch (DivideByZeroException) { r.Add(0); } } return r; }", TestName = "Go own collection: two loops and a try")]
  [TestCase("private static List<int> M(List<int> l) { var r = new List<int>(); foreach (var x in l) r.Add(x); return r; } public static int F(List<int> l) { var s = 0; foreach (var x in l) s += M(l).Count; return s; }", TestName = "Go own collection: in a function the loop calls")]
  [TestCase("public static int F(List<int> l) { Func<int, int> g = x => { var r = new List<int>(); r.Add(x); return r.Count; }; " + Loop, TestName = "Go own collection: in a function value the loop calls")]
  [TestCase("public static Dictionary<int, int> F(Dictionary<int, int> d) { var r = new Dictionary<int, int>(); foreach (var p in d) r[p.Value] = p.Key; return r; }", TestName = "Go own collection: a map")]
  [TestCase("public static HashSet<int> F(HashSet<int> d) { var r = new HashSet<int>(); foreach (var p in d) if (r.Add(p / 2)) r.Remove(3); return r; }", TestName = "Go own collection: a set")]
  public void AChangeOfAnotherCollection_IsNoneForTheLoop(string members) => Assert.That(Problems(members), Is.Empty);

  [TestCase("public static List<int> F(List<int> l) { var r = new List<int>(); r.Add(1); foreach (var x in r) r.Add(x); return r; }", TestName = "Go own collection: the one looped over")]
  [TestCase("public static List<int> F(List<int> l) { var r = new List<int>(); var q = r; foreach (var x in q) r.Add(x); return r; }", TestName = "Go own collection: another variable for it")]
  [TestCase("private static List<int> _k = new List<int>(); public static List<int> F(List<int> l) { var r = new List<int>(); _k = r; foreach (var x in _k) r.Add(x); return r; }", TestName = "Go own collection: stored before the loop")]
  [TestCase("public static List<int> F(List<int> l) { var r = new List<int>(); foreach (var x in l) { r.Add(x); l = r; } return r; }", TestName = "Go own collection: stored in the loop")]
  [TestCase("public static List<int> F(List<int> l) { var r = new List<int>(); r = l; foreach (var x in l) r.Add(x); return r; }", TestName = "Go own collection: the variable gets the other list")]
  [TestCase("public static List<int> F(List<int> l) { var r = new List<int>(); Action a = () => r = l; a(); foreach (var x in l) r.Add(x); return r; }", TestName = "Go own collection: a closure gives it the other list")]
  [TestCase("private static int Grow(List<int> l) { l.Add(1); return 1; } public static List<int> F(List<int> l) { var r = new List<int>(); foreach (var x in l) r.Add(Grow(l)); return r; }", TestName = "Go own collection: the value changes the list")]
  [TestCase("public static List<int> F(List<int> l, List<int> r) { foreach (var x in l) r.Add(x); return r; }", TestName = "Go own collection: a parameter")]
  [TestCase("public static Dictionary<int, int> F() { var r = new Dictionary<int, int>(); r[1] = 1; foreach (var p in r) r[p.Value + 1] = p.Key; return r; }", TestName = "Go own collection: the map looped over")]
  public void AChangeThatMayBeOfTheCollection_IsReckonedWith(string members) => Assert.That(Reckons(members));

  // #4465: a variable that only ever gets collections made on the spot holds none a parameter or another such variable does.
  private const string Cut = "if (part.Count == k) { all.Add(part); part = new List<int>(); } part.Add(x);";
  private const string All = "var all = new List<List<int>>(); ";

  // Rows 1 and 2.
  [TestCase("public static List<List<int>> F(List<int> l, int k) { " + All + "var part = new List<int>(); foreach (var x in l) { " + Cut + " } all.Add(part); return all; }", TestName = "Go parts: over a parameter")]
  [TestCase("public static List<List<int>> F(int k) { " + All + "var l = new List<int>(); l.Add(k); all.Add(l); var part = new List<int>(); foreach (var x in l) { " + Cut + " } return all; }", TestName = "Go parts: over another variable of the kind")]
  [TestCase("private static readonly List<int> _l = new List<int>(); public static List<List<int>> F(int k) { " + All + "foreach (var x in _l) { var part = new List<int>(); all.Add(part); part.Add(x); } return all; }", TestName = "Go parts: declared in the loop, over anything")]
  [TestCase("public static List<Dictionary<int, int>> F(Dictionary<int, int> d) { var all = new List<Dictionary<int, int>>(); var part = new Dictionary<int, int>(); foreach (var p in d) { if (part.Count == 2) { all.Add(part); part = new Dictionary<int, int>(); } part[p.Key] = p.Value; } return all; }", TestName = "Go parts: a map")]
  // Row 3.
  [TestCase("private static readonly List<int> _l = new List<int>(); private static List<int> _k; private static int G(int x) { var r = new List<int>(); _k = r; r.Add(x); return _k.Count; } public static int F() { var s = 0; foreach (var x in _l) s += G(x); return s; }", TestName = "Go parts: in a function the loop calls")]
  [TestCase("private static List<int> _k; public static int F(List<int> l) { Func<int, int> g = x => { var r = new List<int>(); _k = r; r.Add(x); return _k.Count; }; " + Loop, TestName = "Go parts: in a function value the loop calls")]
  [TestCase("public static List<int> F(List<int> l, int n) { var r = new List<int>(); foreach (var x in l) { if (n > 0) r = new List<int>(); r.Add(x); if (n > 1) r.Add(F(r, n - 1).Count); } return r; }", TestName = "Go parts: in a function that calls itself")]
  public void AChangeOfACollectionMadeHere_IsNoneForTheLoop(string members) => Assert.That(Problems(members), Is.Empty);

  // Row 4.
  [TestCase("public static List<List<int>> F(List<int> l, int k) { " + All + "var part = l; foreach (var x in l) { " + Cut + " } return all; }", TestName = "Go parts: the variable starts as the parameter")]
  [TestCase("public static List<List<int>> F(List<int> l, int k) { " + All + "var part = new List<int>(); foreach (var x in l) { " + Cut + " if (k > 3) part = l; } return all; }", TestName = "Go parts: the variable gets the parameter")]
  [TestCase("public static List<List<int>> F(List<int> l, int k) { " + All + "var part = new List<int>(); all.Add(part); l = part; foreach (var x in l) { " + Cut + " } return all; }", TestName = "Go parts: the parameter gets the variable")]
  [TestCase("public static List<List<int>> F(List<int> l, int k) { " + All + "var part = new List<int>(); all.Add(part); Action a = () => l = part; a(); foreach (var x in l) { " + Cut + " } return all; }", TestName = "Go parts: a closure gives the parameter the variable")]
  [TestCase("private static void Set(ref List<int> a, List<int> b) { a = b; } public static List<List<int>> F(List<int> l, int k) { " + All + "var part = new List<int>(); Set(ref part, l); foreach (var x in l) { " + Cut + " } return all; }", TestName = "Go parts: a call gives the variable the parameter")]
  [TestCase("private static void Set(ref List<int> a, List<int> b) { a = b; } public static List<List<int>> F(List<int> l, int k) { " + All + "var part = new List<int>(); Set(ref l, part); foreach (var x in l) { " + Cut + " } return all; }", TestName = "Go parts: a call gives the parameter the variable")]
  [TestCase("private static List<int> _k; public static List<List<int>> F(int k) { " + All + "var part = new List<int>(); _k = part; foreach (var x in _k) { " + Cut + " } return all; }", TestName = "Go parts: over a field that holds it")]
  [TestCase("public static List<List<int>> F(int k) { " + All + "var part = new List<int>(); all.Add(part); foreach (var x in part) { " + Cut + " } return all; }", TestName = "Go parts: over the variable itself")]
  [TestCase("public static List<List<int>> F(int k) { " + All + "var part = new List<int>(); all.Add(part); foreach (var x in all[0]) { " + Cut + " } return all; }", TestName = "Go parts: over an element that is it")]
  [TestCase("private static List<int> _k; public static int F(int k) { var r = new List<int>(); _k = r; Action<int> g = x => r.Add(x); foreach (var x in _k) g(x); return r.Count; }", TestName = "Go parts: a closure changes what was made around it")]
  [TestCase("private static void Go(Action<List<int>> a, List<int> l) => a(l); public static int F(int k) { var r = new List<int>(); r.Add(k); Go(p => { foreach (var x in p) r.Add(x); }, r); return r.Count; }", TestName = "Go parts: the parameter of a closure holds it")]
  [TestCase("private static IEnumerable<List<int>> G() { yield return new List<int>(); } public static int F(List<int> l) { var s = 0; foreach (var x in l) { foreach (var r in G()) s += r.Count; { var r = new List<int>(); r.Add(x); s += r.Count; } } foreach (var r in G()) foreach (var x in l) r.Add(x); return s; }", TestName = "Go parts: a name that is an element of a sequence in another block")]
  [TestCase("public static int F(List<int> l, List<List<int>> all) { foreach (var r in all) foreach (var x in l) r.Add(x); { var r = new List<int>(); r.Add(1); return r.Count; } }", TestName = "Go parts: a name that is an element of a list in another block")]
  [TestCase("public static List<List<int>> F(List<int> l, int k) { " + All + "var part = new List<int>(); if ((part = l).Count > k) all.Add(part); foreach (var x in l) { " + Cut + " } return all; }", TestName = "Go parts: the variable gets the parameter in an expression")]
  [TestCase("private static void G(ref List<int> l, List<int> o) { l = o; var r = new List<int>(); o.Add(1); foreach (var x in l) o.Add(x); } public static int F(List<int> l) { G(ref l, l); return l.Count; }", TestName = "Go parts: over a parameter by reference")]
  [TestCase("private static IEnumerable<List<int>> G() { var r = new List<int>(); r.Add(1); yield return r; r.Add(2); yield return r; } public static int F() { var s = 0; foreach (var q in G()) foreach (var x in q) foreach (var z in G()) s += z.Count; return s; }", TestName = "Go parts: an iterator changes the list it gave out")]
  public void ACollectionTheLoopMayGoOver_IsReckonedWith(string members) => Assert.That(Reckons(members));

  // #4479: an assignment makes a collection as a declaration does.
  // Rows 1 to 3.
  [TestCase("public static int F(List<int> l) { var s = 0; foreach (var x in l) { s += x; if (x == 2) { l = new List<int>(); l.Add(x); } } return s + l.Count; }", TestName = "Go new collection: the variable gets a new list")]
  [TestCase("public static int F(List<int> l) { var s = 0; foreach (var x in l) { l = new List<int>(l); if (x > 1) l.Add(x); else l[0] = x; s += l.Count; } return s; }", TestName = "Go new collection: a copy of the one looped over")]
  [TestCase("public static int F(Dictionary<int, int> d) { var s = 0; foreach (var p in d) { s += p.Value; d = new Dictionary<int, int>(); d[p.Key] = s; } return s + d.Count; }", TestName = "Go new collection: a map")]
  [TestCase("public static int F(HashSet<int> d) { var s = 0; foreach (var p in d) { s += p; d = new HashSet<int>(); d.Add(s); } return s + d.Count; }", TestName = "Go new collection: a set")]
  [TestCase("public static int F(List<int> l) { Func<List<int>, int> g = q => { q = new List<int>(); q.Add(1); return q.Count; }; var s = 0; foreach (var x in l) s += g(l); return s; }", TestName = "Go new collection: in a function value the loop calls")]
  [TestCase("public static int F(List<int> l) { var s = 0; foreach (var x in l) { s += x; if (x == 2) { l = new List<int> { 9, x }; l.Add(x); } } return s + l.Count; }", TestName = "Go new collection: made of its elements")]
  [TestCase("public static int F(Dictionary<int, int> d) { var s = 0; foreach (var p in d) { s += p.Value; d = new Dictionary<int, int> { { 1, s } }; d[p.Key] = s; } return s + d.Count; }", TestName = "Go new collection: a map made of its entries")]
  [TestCase("public static int F(List<int> l) { var s = 0; foreach (var x in l) { var t = new List<int>(); t.Add(x); var u = t; u.Add(s); t.Add(1); s += u.Count; } return s; }", TestName = "Go new collection: two variables for it")]
  [TestCase("public static List<List<int>> F(List<int> l, int k) { " + All + "var part = new List<int> { 0 }; foreach (var x in l) { if (part.Count == k) { all.Add(part); part = new List<int> { 0 }; } part.Add(x); } return all; }", TestName = "Go new collection: parts made of their first element")]
  [TestCase("private static int G(List<int> q) { q = new List<int>(); q.Add(1); return q.Count; } public static int F(List<int> l) { var s = 0; foreach (var x in l) s += G(l); return s; }", TestName = "Go new collection: in a function the loop calls")]
  public void AChangeOfACollectionAnAssignmentMade_IsNoneForTheLoop(string members) => Assert.That(Problems(members), Is.Empty);

  // Row 4.
  [TestCase("public static int F(List<int> l) { var s = 0; foreach (var x in l) { s += x; l.Add(x); l = new List<int>(); } return s; }", TestName = "Go new collection: changed in front of the assignment")]
  [TestCase("public static int F(List<int> l) { var s = 0; foreach (var x in l) { s += x; if (x > 2) l = new List<int>(); l.Add(x); } return s; }", TestName = "Go new collection: assigned on one path")]
  [TestCase("public static int F(List<int> l) { var s = 0; var k = l; foreach (var x in l) { s += x; l = new List<int>(); l = k; l.Add(x); } return s; }", TestName = "Go new collection: the old list again")]
  [TestCase("public static int F(List<int> l) { var s = 0; l = new List<int>(); l.Add(1); foreach (var x in l) { s += x; l.Add(x); } return s; }", TestName = "Go new collection: the one looped over")]
  [TestCase("public static int F(List<int> l) { var s = 0; var k = l; Action a = () => l = k; foreach (var x in k) { s += x; l = new List<int>(); a(); l.Add(x); } return s; }", TestName = "Go new collection: a closure gives the old list back")]
  [TestCase("private static List<int> _k = new List<int>(); private static void Back(List<int> o) { _k = o; } private static int G(ref List<int> l, List<int> o) { var s = 0; foreach (var x in o) { s += x; l = new List<int>(); Back(o); l.Add(x); } return s; } public static int F(List<int> l) => G(ref _k, l);", TestName = "Go new collection: a place a function called writes")]
  [TestCase("public static int F(List<int> l) { var s = 0; var k = l; foreach (var x in l) { s += x; var t = new List<int>(); l = t; t = k; t.Add(x); } return s; }", TestName = "Go new collection: the temporary gets the old list")]
  [TestCase("public static int F(int n) { var s = 0; var t = new List<int>(); t.Add(n); var u = t; foreach (var x in t) { s += x; u.Add(x); } return s; }", TestName = "Go new collection: moved, and the first variable looped over")]
  [TestCase("public static int F(int n) { var s = 0; var t = new List<int>(); t.Add(n); var u = t; foreach (var x in u) { s += x; t.Add(x); } return s; }", TestName = "Go new collection: moved, and the second variable looped over")]
  [TestCase("public static int F(int n) { var s = 0; " + All + "var t = new List<int>(); for (var i = 0; i < n; ++i) { var u = t; all.Add(u); foreach (var x in all[0]) { s += x; u = t; u.Add(x); } } return s; }", TestName = "Go new collection: moved in a loop behind the one that made it")]
  [TestCase("public static List<List<int>> F(List<int> l, int k) { " + All + "var t = new List<int> { 1 }; var part = t; foreach (var x in part) { all.Add(part); t.Add(x); } return all; }", TestName = "Go new collection: moved and changed by its first name")]
  public void ACollectionTheAssignmentDoesNotReach_IsReckonedWith(string members) => Assert.That(Reckons(members));

  // #4482: parameters every call gives two collections for, and changes a called function makes through a parameter.
  private const string Put = "private static void Put(List<int> o, int x) { o.Add(x); if (x > 9) o.Add(0); } ";
  private const string Flush = "private static void Flush(List<int> run, List<int> o) { foreach (var x in run) o.Add(x); run.Clear(); } ";
  private const string Two = "var run = new List<int>(); var o = new List<int>(); run.Add(n); ";

  // Rows 1 to 3.
  [TestCase(Put + "public static int F(List<int> l) { var o = new List<int>(); foreach (var x in l) Put(o, x * 2); return o.Count; }", TestName = "Go apart: a helper appends")]
  [TestCase(Put + "private static void Pair(List<int> o, int x) { Put(o, x); Put(o, -x); } public static int F(int n) { " + Two + "foreach (var x in run) Pair(o, x); return o.Count; }", TestName = "Go apart: through two helpers")]
  [TestCase(Put + "public static int F(List<int> l) { foreach (var x in l) Put(new List<int>(), x); return l.Count; }", TestName = "Go apart: a list made in the call")]
  [TestCase("private static void Down(List<int> o, int x) { o.Add(x); if (x > 0) Down(o, x - 1); } public static int F(int n) { " + Two + "foreach (var x in run) Down(o, x); return o.Count; }", TestName = "Go apart: a helper that calls itself")]
  [TestCase(Flush + "public static int F(int n) { " + Two + "Flush(run, o); run.Add(3); Flush(run, o); return o.Count; }", TestName = "Go apart: two parameters")]
  [TestCase(Flush + "public static int F(List<int> l, int n) { " + Two + "Flush(l, o); Flush(o, run); Flush(run, l); Flush(new List<int>(), l); return o.Count; }", TestName = "Go apart: every kind of call")]
  [TestCase(Flush + "private static void Outer(int n, List<int> b, List<int> a) { if (n > 0) { Outer(n - 1, b, a); Outer(n - 1, a, b); } Flush(a, b); } public static int F(int n) { " + Two + "Outer(2, o, run); return o.Count; }", TestName = "Go apart: a chain that exchanges them")]
  [TestCase("private static void Copy(List<int> a, List<int> b, int k) { foreach (var x in a) b.Add(x * k); if (k > 1) Copy(b, new List<int>(), k - 1); } public static int F(int n) { " + Two + "Copy(run, o, n); return o.Count; }", TestName = "Go apart: a function that calls itself with a new one")]
  [TestCase("public static int F(int n) { " + Two + "void Flush() { foreach (var x in run) o.Add(x); run = new List<int>(); } Flush(); run.Add(4); Flush(); return o.Count; }", TestName = "Go apart: two variables closures share")]
  [TestCase("public static int F(int n) { " + Two + "void Emit(int x) { o.Add(x); } void Flush() { foreach (var x in run) Emit(x); run = new List<int>(); } Flush(); run.Add(4); Flush(); return o.Count; }", TestName = "Go apart: a closure fills the other one")]
  [TestCase("private static IEnumerable<int> G(int n) { yield return n; } public static int F(int n) { " + Two + "void Emit(int x) { o.Add(x); } void Flush() { foreach (var x in run) { Emit(x); foreach (var y in G(x)) n += y; } } Flush(); return o.Count; }", TestName = "Go apart: a closure, and an iterator that changes nothing")]
  [TestCase("private static void Merge(Dictionary<int, int> a, Dictionary<int, int> b) { foreach (var p in a) b[p.Key] = p.Value; } public static int F(int n) { var a = new Dictionary<int, int>(); var b = new Dictionary<int, int>(); a[n] = 1; Merge(a, b); return b.Count; }", TestName = "Go apart: two maps")]
  [TestCase("private static void Note(HashSet<int> h, int x) { h.Add(x); } public static int F(HashSet<int> l) { var h = new HashSet<int>(); foreach (var x in l) Note(h, x / 2); return h.Count; }", TestName = "Go apart: a set a helper fills")]
  [TestCase("private sealed class W { private int _n; public int Run(List<int> l) { var o = new List<int>(); foreach (var x in l) this.Put(o, x); return o.Count + this._n; } private void Put(List<int> o, int x) { o.Add(x); this._n++; } } public static int F(List<int> l) => new W().Run(l);", TestName = "Go apart: a private method of a class")]
  [TestCase("private sealed class W { public int N; public W(int n) { this.N = n; } } " + Put + "public static int F(List<int> l) { var o = new List<int>(); var s = 0; foreach (var x in l) { s += new W(x).N; Put(o, x); } return s; }", TestName = "Go apart: a constructor beside the helper")]
  public void AChangeOfAListThatIsApart_IsNoneForTheLoop(string members) => Assert.That(Problems(members), Is.Empty);

  // Row 4.
  [TestCase(Put + "public static int F(List<int> l) { foreach (var x in l) Put(l, x); return l.Count; }", TestName = "Go apart: the list looped over handed to the helper")]
  [TestCase(Put + "public static int F(List<int> l) { var o = new List<int>(); foreach (var x in l) { Put(o, x); if (x > 5) Put(l, x); } return o.Count; }", TestName = "Go apart: handed to the helper at the second call")]
  [TestCase(Put + "private static void Pair(List<int> a, List<int> b, int x) { Put(a, x); if (x > 0) Pair(b, a, x - 1); } public static int F(int n) { " + Two + "foreach (var x in run) Pair(o, run, x); return o.Count; }", TestName = "Go apart: exchanged in a helper that calls itself")]
  [TestCase(Put + "public static int F(List<int> l, List<int> o) { foreach (var x in l) Put(o, x); return o.Count; }", TestName = "Go apart: two parameters of a public function")]
  [TestCase("private static List<int> _k; private static void Keep(int x) { _k.Add(x); } public static int F(List<int> l) { _k = l; foreach (var x in l) Keep(x); return l.Count; }", TestName = "Go apart: a helper that changes a field")]
  [TestCase("private static void Set(List<int> o, List<int> p, int x) { o = p; o.Add(x); } public static int F(List<int> l) { var o = new List<int>(); foreach (var x in l) Set(o, l, x); return l.Count; }", TestName = "Go apart: a helper whose parameter gets another list")]
  [TestCase(Put + "public static int F(List<int> l, int n) { Action<List<int>, int> g = Put; var o = new List<int>(); foreach (var x in l) { Put(o, x); g(l, x); } return o.Count; }", TestName = "Go apart: the helper called through a value as well")]
  [TestCase("private class W { public virtual void Put(List<int> o, int x) { o.Add(x); } } public static int F(List<int> l) { var o = new List<int>(); var w = new W(); foreach (var x in l) w.Put(o, x); return o.Count; }", TestName = "Go apart: a virtual method")]
  [TestCase("private class W { public W(List<int> o, int x) { o.Add(x); } } public static int F(List<int> l) { var o = new List<int>(); foreach (var x in l) new W(o, x); return o.Count; }", TestName = "Go apart: a constructor that changes it")]
  [TestCase(Flush + "public static int F(int n) { " + Two + "Flush(run, o); Flush(run, run); return o.Count; }", TestName = "Go apart: one list twice")]
  [TestCase(Flush + "private static void Outer(List<int> a, List<int> b) => Flush(a, b); public static int F(int n) { " + Two + "Outer(run, o); Outer(o, o); return o.Count; }", TestName = "Go apart: one list twice, through a chain")]
  [TestCase(Flush + "private static void Outer(int n, List<int> a, List<int> b, List<int> c) { if (n > 0) Outer(n - 1, b, c, c); Flush(a, b); } public static int F(int n) { " + Two + "Outer(3, run, o, new List<int>()); return o.Count; }", TestName = "Go apart: one list twice, deep in a recursion")]
  [TestCase(Flush + "public static int F(List<int> a, List<int> b) { Flush(a, b); return b.Count; }", TestName = "Go apart: what a public function is given")]
  [TestCase(Flush + "private static List<int> _k = new List<int>(); public static int F(int n) { var o = new List<int>(); Flush(_k, o); _k = o; return o.Count; }", TestName = "Go apart: a field at the call")]
  [TestCase(Flush + "public static int F(int n) { " + Two + "Action<List<int>, List<int>> g = Flush; g(run, run); Flush(run, o); return o.Count; }", TestName = "Go apart: a function that is made a value")]
  [TestCase("public static void Flush(List<int> run, List<int> o) { foreach (var x in run) o.Add(x); }", TestName = "Go apart: a public function")]
  [TestCase("public class W { public void Flush(List<int> run, List<int> o) { foreach (var x in run) o.Add(x); } } public static int F(int n) { " + Two + "new W().Flush(run, o); return o.Count; }", TestName = "Go apart: a public method")]
  [TestCase("public static int F(int n) { " + Two + "void Flush() { foreach (var x in run) o.Add(x); run = o; } Flush(); Flush(); return o.Count; }", TestName = "Go apart: two shared variables, one gets the other")]
  [TestCase("private static IEnumerable<int> G(List<int> o) { yield return 1; o.Add(2); yield return 3; } public static int F(List<int> l) { var s = 0; foreach (var x in l) foreach (var y in G(l)) s += y; return s; }", TestName = "Go apart: an iterator in the loop")]
  [TestCase("public static int F(int n) { " + Two + "void Emit(int x) { run.Add(x); } void Flush() { foreach (var x in run) Emit(x); } Flush(); return o.Count; }", TestName = "Go apart: a closure fills the one looped over")]
  [TestCase("public static int F(int n) { " + Two + "List<int> Both() => n > 3 ? run : o; void Emit(int x) { Both().Add(x); } void Flush() { foreach (var x in run) Emit(x); } Flush(); return o.Count; }", TestName = "Go apart: a closure fills one of both")]
  [TestCase("private static IEnumerable<int> G(List<int> o) { yield return 1; o.Add(2); yield return 3; } public static int F(int n) { " + Two + "void Emit(int x) { o.Add(x); } void Flush() { foreach (var x in run) { Emit(x); foreach (var y in G(run)) n += y; } } Flush(); return o.Count; }", TestName = "Go apart: a closure, and an iterator that changes the one looped over")]
  public void AListTheLoopMayGoOverInAHelper_IsReckonedWith(string members) => Assert.That(Reckons(members));

  // #4521: what a function returns that makes a collection at every call is made on the spot.
  [TestCase("private static List<int> Copy(List<int> l) { var r = new List<int>(); foreach (var x in l) r.Add(x); return r; } public static List<int> F(List<int> l) { var r = Copy(l); foreach (var x in l) r.Add(x); return r; }", TestName = "Go maker: a copy by a helper")]
  [TestCase("private static List<int> One(int n) => new List<int> { n }; private static List<int> Two(int n) => One(n + 1); public static List<int> F(List<int> l) { var r = Two(3); foreach (var x in l) r.Add(x); return r; }", TestName = "Go maker: a helper of a helper")]
  [TestCase("private static List<int> Some(int n) { if (n > 3) return new List<int>(); var r = new List<int>(); r.Add(n); if (n > 1) return r; r.Add(2); return r; } public static List<int> F(List<int> l) { var r = Some(l.Count); foreach (var x in l) r.Add(x); return r; }", TestName = "Go maker: three returns")]
  [TestCase("public static List<int> Made(int n) { var r = new List<int>(); r.Add(n); return r; } public static List<int> F(List<int> l) { List<int> r; r = Made(1); foreach (var x in l) r.Add(x); return r; }", TestName = "Go maker: a public one, assigned")]
  [TestCase("private static HashSet<int> Of(int n) { var r = new HashSet<int>(); r.Add(n); return r; } public static HashSet<int> F(HashSet<int> l) { var r = Of(1); foreach (var x in l) r.Add(x); return r; }", TestName = "Go maker: a set")]
  [TestCase("private static Dictionary<int, int> Of(int n) { var r = new Dictionary<int, int>(); r[n] = n; return r; } public static Dictionary<int, int> F(Dictionary<int, int> l) { var r = Of(1); foreach (var p in l) r[p.Value] = p.Key; return r; }", TestName = "Go maker: a map")]
  [TestCase("private static List<int> One(int n) => new List<int> { n }; private static void Into(List<int> t, List<int> l) { foreach (var x in l) t.Add(x); } public static List<int> F(List<int> l) { Into(l, One(4)); return l; }", TestName = "Go maker: given to a parameter")]
  [TestCase("private static List<int> One(int n) => new List<int> { n }; public static List<List<int>> F(List<int> l) { var a = new List<List<int>>(); var r = One(0); foreach (var x in l) { if (x > 3) { a.Add(r); r = One(x); } r.Add(x); } return a; }", TestName = "Go maker: stored by the caller")]
  public void AChangeOfWhatAMakerReturned_IsNoneForTheLoop(string members) => Assert.That(Problems(members), Is.Empty);

  [TestCase("private static List<int> Same(List<int> l) => l; public static List<int> F(List<int> l) { var r = Same(l); foreach (var x in l) r.Add(x); return r; }", TestName = "Go maker: returns the parameter")]
  [TestCase("private static List<int> Some(List<int> l) { if (l.Count > 3) return l; return new List<int>(); } public static List<int> F(List<int> l) { var r = Some(l); foreach (var x in l) r.Add(x); return r; }", TestName = "Go maker: returns the parameter on one path")]
  [TestCase("private static List<int> _k = new List<int>(); private static List<int> Made() { var r = new List<int>(); _k = r; return r; } public static List<int> F(List<int> l) { var r = Made(); foreach (var x in _k) r.Add(x); return r; }", TestName = "Go maker: stores it in a field")]
  [TestCase("private static List<int> _k = new List<int>(); private static void Keep(List<int> l) => _k = l; private static List<int> Made() { var r = new List<int>(); Keep(r); return r; } public static List<int> F(List<int> l) { var r = Made(); foreach (var x in _k) r.Add(x); return r; }", TestName = "Go maker: hands it on")]
  [TestCase("private static List<int> _k = new List<int>(); private static List<int> Made() => _k; public static List<int> F(List<int> l) { var r = Made(); foreach (var x in l) r.Add(x); return r; }", TestName = "Go maker: returns a field")]
  [TestCase("private static List<int> Made(int n) { var r = new List<int>(); Action a = () => r.Add(n); a(); return r; } public static List<int> F(List<int> l) { var r = Made(1); foreach (var x in l) r.Add(x); return r; }", TestName = "Go maker: a closure has it")]
  [TestCase("private static List<int> Made(int n) => n > 0 ? Made(n - 1) : new List<int>(); public static List<int> F(List<int> l) { var r = Made(1); foreach (var x in l) r.Add(x); return r; }", TestName = "Go maker: calls itself")]
  [TestCase("private static List<int> One(int n) => new List<int> { n }; public static List<int> F(List<int> l) { var r = One(1); foreach (var x in r) r.Add(x); return r; }", TestName = "Go maker: the loop goes over it")]
  [TestCase("private static List<int> One(int n) => new List<int> { n }; public static List<int> F(List<int> l) { var r = One(1); var q = r; foreach (var x in q) r.Add(x); return r; }", TestName = "Go maker: the loop goes over it by another name")]
  public void AChangeOfWhatAnyOtherFunctionReturned_IsReckonedWith(string members) => Assert.That(Reckons(members));

  // A loop that counts asks for the collection itself, not for one it goes over.
  [TestCase("for (var i = 0; i < r.Count; ++i) r[i] = 0;", "[i] = 0", TestName = "Go own collection: a counted loop that stores")]
  [TestCase("for (var i = 0; i < r.Count; ++i) if (i < 9) r.Add(5);", "i < int32(len(r))", TestName = "Go own collection: a counted loop that appends")]
  public void AChangeInACountedLoop_IsOneOfItsList(string loop, string expected) {
    var module = PrototypeFixture.Import("S.cs", $"using System.Collections.Generic; public static class S {{ public static List<int> F(int n) {{ var r = new List<int>(); r.Add(n); r.Add(n); {loop} return r; }} }}");
    Assert.That(string.Concat(GoEmitter.Emit(module, GoProfile.Default).Select(file => file.Content)), Does.Contain(expected));
  }

  private const string Loop = "var s = 0; foreach (var x in l) s += g(x); return s; }";

  // Row 1 and the first of row 3: what the functions of the module do is known.
  [TestCase("private static int T(int x) => x + 1; public static int F(List<int> l) { Func<int, int> g = T; " + Loop, TestName = "Go function value: a method")]
  [TestCase("public static int F(List<int> l) { var c = 0; Func<int, int> g = x => c += x; " + Loop, TestName = "Go function value: a lambda with a variable")]
  [TestCase("public static int F(List<int> l) { var o = new List<string>(); Func<int, int> g = x => { o.Add(\"a\"); return x; }; " + Loop, TestName = "Go function value: a change of another list")]
  [TestCase("public static int F(List<int> l) { Func<int, int> g = x => x; Action a = () => l.Add(1); a(); " + Loop, TestName = "Go function value: another number of parameters")]
  [TestCase("private sealed class B { public int N; public int G(int x) => this.N += x; } public static int F(List<int> l) { Func<int, int> g = new B().G; " + Loop, TestName = "Go function value: a method of an object")]
  public void AFunctionOfTheModule_ChangesWhatItsBodyDoes(string members) => Assert.That(Problems(members), Is.Empty);

  // Rows 3 and 4.
  [TestCase("private static void Grow(List<int> l) { l.Add(1); } public static int F(List<int> l) { Func<int, int> g = x => { Grow(l); return x; }; " + Loop, TestName = "Go function value: a lambda that changes the list by a call")]
  [TestCase("public static int F(List<int> l, bool b) { Func<int, int> g = x => x; if (b) g = x => { l.Add(x); return x; }; " + Loop, TestName = "Go function value: one of two changes the list")]
  [TestCase("public static int F(List<int> l) { Func<int, int, int> h = (a, b) => { l.Add(a); return b; }; Func<int, int> g = x => h(x, x); " + Loop, TestName = "Go function value: one that calls another")]
  [TestCase("public static int F(List<int> l, Func<int, int> g) { " + Loop, TestName = "Go function value: from the caller")]
  [TestCase("public static int F(List<int> l, List<Func<int, int>> gs) { var g = gs[0]; " + Loop, TestName = "Go function value: in a list from the caller")]
  [TestCase("public static Func<int, int> Give() => x => x; public static int F(List<int> l) { var g = Give(); " + Loop, TestName = "Go function value: of a type a public function gives")]
  [TestCase("private sealed class H { public Func<int, int> G = x => x; } public static int F(List<int> l) { var g = new H().G; " + Loop, TestName = "Go function value: in a field")]
  [TestCase("public sealed class K { public int S; public K(List<int> l, Func<int, int> g) { foreach (var x in l) this.S += g(x); } } public static int F(List<int> l) => new K(l, x => x).S;", TestName = "Go function value: from the caller of a constructor")]
  [TestCase("public sealed class K { public int Sum(List<int> l, Func<int, int> g) { " + Loop + " } public static int F(List<int> l) => new K().Sum(l, x => x);", TestName = "Go function value: from the caller of a method")]
  [TestCase("public interface I { Func<int, int> Give(); } public static int F(List<int> l, I i) { var g = i.Give(); " + Loop, TestName = "Go function value: from an interface nothing implements")]
  [TestCase("private sealed class B { public List<int> L; public int G(int x) { this.L.Add(x); return x; } } public static int F(List<int> l) { var b = new B(); b.L = l; Func<int, int> g = b.G; " + Loop, TestName = "Go function value: a method of an object that changes the list")]
  public void AFunctionThatMayChangeTheList_IsRefused(string members) => Assert.That(Problems(members), Has.Some.Contains("PLY2160"));

  [TestCase("Dictionary<int, int>", "d[p.Key + 1] = 2;", "foreach (var p in d)", TestName = "Go checked loop: a map")]
  [TestCase("HashSet<int>", "d.Add(p + 1);", "foreach (var p in d)", TestName = "Go checked loop: a set")]
  public void AMapThatGrows_IsTheSame(string type, string change, string loop) {
    var head = $"public static int F({type} d, int n) {{ {loop} if (n > 3) {{ {change} ";
    Assert.That(Problems(head + "break; } return d.Count; }"), Is.Empty);
    Assert.That(Problems(head + "} return d.Count; }"), Has.One.Items.And.All.Contain("PLY2160").And.All.Contain("may insert"));
  }

  // #4924: no function value reaches a collection the function keeps to itself, whoever wrote it.
  private const string Open = "public interface I { int G(int x); } public class H { public Func<int, int> Call; } private static List<int> _k; private static int Count(List<int> l) => l.Count; ";

  [TestCase("public static int F(H h) { var l = new List<int>(); l.Add(1); var s = 0; foreach (var x in l) s += h.Call(x); l.Add(2); return s + l.Count; }", TestName = "Go list out of reach: a function from outside")]
  [TestCase("public static int F(H h) { var l = new List<int> { 1, 2 }; var s = 0; foreach (var x in l) s += h.Call(x); return s; }", TestName = "Go list out of reach: filled through a temporary")]
  [TestCase("public static int F(I i) { var l = new List<int>(); l.Add(1); var s = 0; foreach (var x in l) foreach (var y in l) s += i.G(x + y); return s; }", TestName = "Go list out of reach: an interface no class implements, two loops")]
  [TestCase("public static int F(H h) { var l = new List<int>(); l.Add(1); var s = 0; foreach (var x in l) { l = new List<int>(); s += h.Call(x); } return s + l.Count; }", TestName = "Go list out of reach: the variable gets a new one")]
  [TestCase("public static int F(H h) { var d = new Dictionary<int, int>(); d[1] = 2; var s = 0; foreach (var p in d) s += h.Call(p.Value); return s; }", TestName = "Go list out of reach: a dictionary")]
  [TestCase("public static int F(H h) { var d = new HashSet<int>(); d.Add(2); var s = 0; foreach (var x in d) s += h.Call(x); return s; }", TestName = "Go list out of reach: a set")]
  public void ACollectionOnlyTheFunctionHas_IsChangedByNoFunctionValue(string members) => Assert.That(Problems(Open + members), Is.Empty);

  [TestCase("public static int F(H h) { var l = new List<int>(); l.Add(1); _k = l; var s = 0; foreach (var x in l) s += h.Call(x); return s; }", TestName = "Go list in reach: stored")]
  [TestCase("public static List<int> F(H h) { var l = new List<int>(); l.Add(1); foreach (var x in l) h.Call(x); return l; }", TestName = "Go list in reach: returned")]
  [TestCase("public static int F(H h) { var l = new List<int>(); l.Add(1); var s = Count(l); foreach (var x in l) s += h.Call(x); return s; }", TestName = "Go list in reach: passed on")]
  [TestCase("public static int F(H h) { var l = new List<int>(); l.Add(1); var m = l; var s = 0; foreach (var x in l) s += h.Call(x); return s + m.Count; }", TestName = "Go list in reach: a second variable")]
  [TestCase("public static int F(H h) { var l = new List<int>(); l.Add(1); h.Call = x => { l.Add(x); return x; }; var s = 0; foreach (var x in l) s += h.Call(x); return s; }", TestName = "Go list in reach: captured")]
  [TestCase("public static int F(H h) { Func<int> g = () => { var l = new List<int>(); l.Add(1); _k = l; var s = 0; foreach (var x in l) s += h.Call(x); return s; }; return g(); }", TestName = "Go list in reach: made in a closure and stored")]
  [TestCase("public static int F(H h, List<int> l) { var s = 0; foreach (var x in l) s += h.Call(x); return s; }", TestName = "Go list in reach: a parameter")]
  [TestCase("public static int F(H h) { var l = new List<int>(); l.Add(1); var s = 0; foreach (var x in l) { s += h.Call(x); if (s < 9) l.Add(s); } return s; }", TestName = "Go list in reach: the loop adds to it")]
  public void ACollectionAnyoneElseMayHave_IsRefused(string members) => Assert.That(Problems(Open + members), Has.Some.Contains("PLY2160"));

  /// <summary>A function value whose body is not in the module, or which a virtual call selects, may do anything.</summary>
  [Test]
  public void ABoundVirtualMethod_IsNotKnown()
    => Assert.That(Problems("private class B { public virtual int G(int x) => x; } public static int F(List<int> l) { Func<int, int> g = new B().G; " + Loop), Has.Some.Contains("PLY2160"));

}
