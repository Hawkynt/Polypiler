using System;
using System.Linq;
using NUnit.Framework;
using Polypiler.Core.Backends.Go.Passes;
using Polypiler.Core.Backends.Go.Printing;
using Polypiler.Core.Backends.Go.Syntax;

namespace Polypiler.Tests.Backends.Go;

/// <summary>Indexes Go checks itself (#4195). The packages are built and run in <c>tests/features/lang/go/be-go-checked-indexes.feature</c>.</summary>
[TestFixture]
public sealed class CheckedIndexTests {

  private const string Before = """
    package p

    const size = 3

    var shared []uint32

    func add(a, b uint32) uint32 {
    	return a + b
    }

    func twice(a uint32) uint32 {
    	return add(a, a)
    }

    func next() uint32 {
    	shared[0]++
    	return shared[0]
    }

    func forever(a uint32) uint32 {
    	return forever(a)
    }

    func f(w []uint32, l *[]uint32, h *Hash, k int32, i, j int64, u uint64, v uint32, y uint32) uint32 {

    """;

  private const string Check = "t := plyConvInt64ToInt32(i + j)\n";

  private const string Append = "if t == int32(len(w)) {\nw = append(w, y)\n} else {\nw[t] = y\n}";

  private const string Appended = "if t == int64(len(w)) {\nw = append(w, y)\n} else {\nw[t] = y\n}";

  private static string Run(string body, bool isOrdered = false, string before = Before)
    => GoPrinter.Print(GoCheckedIndexes.Run(GoSyntaxReader.ReadFile(before.Replace("\r\n", "\n", StringComparison.Ordinal) + body.Replace("\r\n", "\n", StringComparison.Ordinal) + "\nreturn y\n}\n"), isOrdered)).Replace("\r\n", "\n", StringComparison.Ordinal);

  private static string Body(string text) => string.Join("\n", text.Split('\n').Select(line => line.Trim()).SkipWhile(line => !line.StartsWith("func f(", StringComparison.Ordinal)).Skip(1).Where(line => line.Length > 0).SkipLast(2));

  /// <summary>The body as the printer writes it, for a comparison with one a pass left alone.</summary>
  private static string Printed(string body) => Body(GoPrinter.Print(GoSyntaxReader.ReadFile(Before.Replace("\r\n", "\n", StringComparison.Ordinal) + body + "\nreturn y\n}\n")).Replace("\r\n", "\n", StringComparison.Ordinal));

  [TestCase("i + j", "Int64", "int64")]
  [TestCase("u", "Uint64", "uint64")]
  [TestCase("v", "Uint32", "uint32")]
  public void AppendOrStore_ComparesTheNumberItself(string number, string from, string type)
    => Assert.That(Body(Run($"t := plyConv{from}ToInt32({number})\n{Append}")), Is.EqualTo($"t := {number}\n{Appended.Replace("int64", type, StringComparison.Ordinal)}"));

  [TestCase("t == int32(len(w))", "t == int64(len(w))")]
  [TestCase("t != int32(len(w))", "t != int64(len(w))")]
  [TestCase("t < int32(len(w))", "t < int64(len(w))")]
  [TestCase("t <= int32(len(w))", "t <= int64(len(w))")]
  [TestCase("t > int32(len(w))", "t > int64(len(w))")]
  [TestCase("t >= int32(len(w))", "t >= int64(len(w))")]
  [TestCase("int32(len(w)) > t", "int64(len(w)) > t")]
  [TestCase("int32(len(w)) == t", "int64(len(w)) == t")]
  public void AComparisonWithALength_IsOneInTheTypeOfTheNumber(string condition, string expected)
    => Assert.That(Body(Run($"{Check}if {condition} {{\ny = 1\n}}\nw[t] = y")), Is.EqualTo($"t := i + j\nif {expected} {{\ny = 1\n}}\nw[t] = y"));

  /// <summary>What stands between the check and the element, or takes it.</summary>
  [TestCase("w[t] &= 127", TestName = "a step of the element")]
  [TestCase("w[t]++", TestName = "a count of the element")]
  [TestCase("(*l)[t] = y", TestName = "an element behind a pointer")]
  [TestCase("x := w[t]\nshared[0] = x", TestName = "a read")]
  [TestCase("shared[0] = w[t]", TestName = "a read stored in a global")]
  [TestCase("var x uint32 = w[t]\nshared[0] = x", TestName = "a read with a type")]
  [TestCase("return w[t]", TestName = "a result")]
  [TestCase("if w[t] == 0 {\nshared[0] = 1\n}", TestName = "a condition")]
  [TestCase("g(w[t])", TestName = "an argument")]
  [TestCase("shared[0] = g(w[t])", TestName = "an argument of a call whose result is stored")]
  [TestCase("h.G(w[t])", TestName = "an argument of a method")]
  [TestCase("w[t] += g(w[t])", TestName = "an argument of the call that gives the step")]
  [TestCase("x := y ^ 1\nw[t] = x", TestName = "a variable between")]
  [TestCase("var x uint32\nx = add(y, 1)\nw[t] = x", TestName = "a call without effects between")]
  [TestCase("x := twice(y)\nw[t] = x", TestName = "a call of a function that calls one between")]
  [TestCase("i++\nw[t] = y", TestName = "a step of the number between")]
  [TestCase("if y > 3 {\ny = 3\n}\nw[t] = y", TestName = "a choice between")]
  [TestCase("if y > 3 {\ny = 3\n} else if y > 2 {\ny = 1\n} else {\ny = 2\n}\nw[t] = y", TestName = "a chain of choices between")]
  [TestCase("if y > 3 {\nw[t] = 1\n} else {\nw[t] = 2\n}\nshared[0] = 1", TestName = "an element in each arm")]
  [TestCase("if y > 3 {\nw[t] = 1\n}\nw[t] = 2", TestName = "an element in one arm and behind")]
  [TestCase("{\nw[t] = 1\n}\nshared[0] = 1", TestName = "a block")]
  [TestCase("if t == int32(len(w)) {\nshared[0] = next()\nw = append(w, y)\n} else {\nw[t] = y\n}", TestName = "a call where the index is the length")]
  public void WhereTheElementComesFirst_TheNumberIsNotChecked(string rest)
    => Assert.That(Body(Run(Check + rest)), Is.EqualTo(Printed("t := i + j\n" + rest.Replace("t == int32(", "t == int64(", StringComparison.Ordinal))));

  [TestCase("shared[0] = 1\nw[t] = y", TestName = "a global written before")]
  [TestCase("h.A = 1\nw[t] = y", TestName = "a field written before")]
  [TestCase("w[0]++\nw[t] = y", TestName = "another element stepped before")]
  [TestCase("x := next()\nw[t] = x", TestName = "a call that writes before")]
  [TestCase("x := forever(y)\nw[t] = x", TestName = "a call that never ends before")]
  [TestCase("g(y)\nw[t] = y", TestName = "a call for its effect before")]
  [TestCase("var x uint32 = next()\nw[t] = x", TestName = "a declaration by a call before")]
  [TestCase("w[t] = next()", TestName = "a value that writes")]
  [TestCase("x := add(w[t], next())\ny = x", TestName = "an argument beside a call that writes")]
  [TestCase("return next() + w[t]", TestName = "a result with a call")]
  [TestCase("if next() == 0 {\ny = 1\n}\nw[t] = y", TestName = "a condition that writes")]
  [TestCase("if y == 0 {\nw[t] = 1\n}\nshared[0] = 1", TestName = "a path without the element")]
  [TestCase("if y == 0 {\nw[t] = 1\n} else {\nshared[0] = 1\nw[t] = 1\n}", TestName = "a write in the other arm")]
  [TestCase("if y == 0 {\nw[t] = 1\n} else {\nreturn 5\n}", TestName = "a return before")]
  [TestCase("if y == 0 {\nw[t] = 1\n}", TestName = "an end without the element")]
  [TestCase("for y > 5 {\ny--\n}\nw[t] = y", TestName = "a loop before")]
  [TestCase("if y == 0 && w[t] == 0 {\ny = 1\n}\nshared[0] = 1", TestName = "an element that may not be read")]
  [TestCase("if y == 0 || w[t] == 0 {\ny = 1\n}\nshared[0] = 1", TestName = "an element behind an or")]
  [TestCase("x := len(h.Rows[t])\nshared[0] = uint32(x)", TestName = "a length, which may be a constant")]
  [TestCase("w[t] = uint32(t)", TestName = "the index as a value")]
  [TestCase("w[t] = y\nif t < 4 {\ny = 1\n}", TestName = "a comparison with something else")]
  [TestCase("if t == int32(len(w)) + 1 {\ny = 1\n}\nw[t] = y", TestName = "a comparison with a sum")]
  [TestCase("w[t] = y\nt++", TestName = "a step of the index")]
  [TestCase("w[t] = y\n{\nt := y\nw[0] = t\n}", TestName = "another variable of the name")]
  [TestCase("w[t] = y\nc := func() { w[t] = 1 }\nc()", TestName = "a closure that reads the index")]
  [TestCase("c := func() { y++ }\ny = 1\nw[t] = y\nc()", TestName = "a variable of a closure written before")]
  [TestCase("if x := next(); x == 0 {\ny = 1\n}\nw[t] = y", TestName = "a condition with a statement")]
  public void WhereSomethingMayBeSeenBefore_TheCheckStays(string rest) => Assert.That(Body(Run(Check + rest)), Is.EqualTo(Printed(Check + rest)));

  [TestCase("w[plyConvInt64ToInt32(i)] = y", "w[i] = y")]
  [TestCase("w[plyConvInt64ToInt32(i)]++", "w[i]++")]
  [TestCase("w[plyConvInt64ToInt32(i)] = w[plyConvUint64ToInt32(u)] + add(y, 1)", "w[i] = w[u] + add(y, 1)")]
  [TestCase("var x uint32 = w[plyConvInt64ToInt32(i)]\nw[0] = x", "var x uint32 = w[i]\nw[0] = x")]
  [TestCase("if w[plyConvInt64ToInt32(i)] == 0 {\ny = 1\n}", "if w[i] == 0 {\ny = 1\n}")]
  [TestCase("return w[plyConvInt64ToInt32(i)]", "return w[i]")]
  [TestCase("h.Rows[plyConvInt64ToInt32(i)][plyConvInt64ToInt32(j)] = y", "h.Rows[i][j] = y")]
  public void ACheckInAnIndex_IsLeftToGo(string body, string expected) => Assert.That(Body(Run(body)), Is.EqualTo(expected));

  [TestCase("w[plyConvInt64ToInt32(i)] = next()", TestName = "a value that writes behind the check")]
  [TestCase("w[k] = uint32(plyConvInt64ToInt32(i))", TestName = "a value")]
  [TestCase("w[plyConvInt64ToInt32(5)] = y", TestName = "a literal")]
  [TestCase("w[plyConvInt64ToInt32(size+1)] = y", TestName = "a constant")]
  [TestCase("w[plyConvInt64ToInt32(int64(size))] = y", TestName = "a converted constant")]
  [TestCase("w[plyConvInt64ToInt32(1<<i)] = y", TestName = "a shift of a constant")]
  [TestCase("w[plyConvInt64ToInt64(i)] = y", TestName = "another helper")]
  [TestCase("t := plyConvInt64ToInt32(1 << i)\nw[t] = y", TestName = "a shift of a constant in a variable")]
  [TestCase("t := plyConvInt64ToInt32(size)\nw[t] = y", TestName = "a constant in a variable")]
  [TestCase("t, x := plyConvInt64ToInt32(i), y\nw[t] = x", TestName = "two variables")]
  [TestCase("t := plyConvInt64ToInt32(i)\nw[t] = y\np := &t\n*p = 1", TestName = "an address of the index")]
  public void AnyOtherCheck_Stays(string body) => Assert.That(Body(Run(body)), Is.EqualTo(Printed(body)));

  [Test]
  public void WhereTrapsAreToldApart_TheCheckStays() => Assert.That(Body(Run(Check + Append, true)), Is.EqualTo(Printed(Check + Append)));

  /// <summary>The key of a map has a type of its own.</summary>
  [TestCase("map[int32]uint32", true)]
  [TestCase("map[K]uint32", true)]
  [TestCase("map[int64]uint32", false)]
  [TestCase("map[string]uint32", false)]
  public void APackageWithAMapOfSuchKeys_StaysAsItIs(string map, bool stays)
    => Assert.That(Run(Check + Append, before: Before.Replace("var shared", $"var table {map}\n\nvar shared", StringComparison.Ordinal)), stays ? Does.Contain("plyConvInt64ToInt32") : Does.Not.Contain("plyConvInt64ToInt32"));

  /// <summary>A variable of a function hides the function of its name.</summary>
  [TestCase("add := next2()\nw[plyConvInt64ToInt32(i)] = add(y, 1)")]
  [TestCase("c := func(add func(a, b uint32) uint32) {\nw[plyConvInt64ToInt32(i)] = add(y, 1)\n}\nc(nil)")]
  public void AFunctionHiddenByAVariable_IsNoOperator(string body) => Assert.That(Body(Run(body)), Is.EqualTo(Printed(body)));

  [Test]
  public void ANestedBlockAndAClosure_AreLookedAt()
    => Assert.That(Body(Run("for i := range w {\nt := plyConvInt64ToInt32(j)\nw[t] = y\n}\nc := func() {\nt2 := plyConvInt64ToInt32(j)\nw[t2] = y\n}\nc()")), Is.EqualTo(Printed("for i := range w {\nt := j\nw[t] = y\n}\nc := func() {\nt2 := j\nw[t2] = y\n}\nc()")));

  [Test]
  public void AHelper_StaysAsItIs() {
    var tree = GoSyntaxReader.ReadFile(Before.Replace("\r\n", "\n", StringComparison.Ordinal) + Check + Append + "\nreturn y\n}\n");
    var helpers = tree with { Declarations = [.. tree.Declarations.Select(declaration => declaration is GoFuncDecl function ? function with { IsHelper = true } : declaration)] };
    Assert.That(GoPrinter.Print(GoCheckedIndexes.Run(helpers, false)), Is.EqualTo(GoPrinter.Print(helpers)));
  }

  [Test]
  public void NoPackage_IsRefused() => Assert.That(() => GoCheckedIndexes.Run(null!, false), Throws.ArgumentNullException);

}
