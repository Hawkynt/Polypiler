using System;
using System.Linq;
using System.Threading.Tasks;
using NUnit.Framework;
using Polypiler.Core.Frontends.CSharp;

namespace Polypiler.Tests.Frontends.CSharp.Projects;

/// <summary>The functions of C# files, each imported alone (#4571).</summary>
[TestFixture]
public sealed class CSharpFunctionsTests {

  private const string Members = """
    using System;
    namespace N;
    public abstract class C<T> {
      public int M(T x) => 1;
    }
    public class D {
      private int _v;
      public D(int v) { _v = v; }
      public int Auto { get; set; }
      public int Arrow => _v;
      public int Full { get { return _v; } set => _v = value; }
      public int this[int i] => i;
      public event Action E { add { } remove { } }
      public static D operator +(D a, D b) => a;
      public static implicit operator int(D d) => 1;
      public static int G<T>(T x) => Local(2);
      private static int Local(int x) { int Inner(int y) => y; return Inner(x); }
      private static extern int Native();
      public class Inside { public void Q() { } }
    }
    public interface I { int Abstract(); int Default() => 1; }
    public enum K { A, B }
    """;

  private static CSharpFunctions Of(string text, params string[] entries) => new([new("b.cs", "class Z { void Y() { } }"), new("a.cs", text)], new CSharpImportOptions { Entries = entries });

  [Test]
  public void AFunction_IsAMemberWithCode() {
    var all = Of(Members).All;
    Assert.That(all.Select(function => function.Name), Is.EqualTo(new[] {
      "N.C<T>.M(T)", "N.D.D(int)", "N.D.Arrow", "N.D.Full", "N.D.this[int]", "N.D.E", "N.D.operator +(N.D, N.D)", "N.D.implicit operator int(N.D)", "N.D.G<T>(T)", "N.D.Local(int)", "N.D.Inside.Q()", "N.I.Default()", "Z.Y()"
    }));
    Assert.That(all.Where(function => function.IsGeneric).Select(function => function.Name), Is.EqualTo(new[] { "N.C<T>.M(T)", "N.D.G<T>(T)" }));
    Assert.That((all[1].File, all[1].Line, all[1].EndLine, all[^1].File), Is.EqualTo(("a.cs", 8, 8, "b.cs")));
  }

  [Test]
  public void WithEntries_TheFunctionsAreThoseTheyNeed()
    => Assert.That(Of(Calls, "A.G").All.Select(function => function.Name), Is.EqualTo(new[] { "A.F()", "A.G()" }));

  [Test]
  public void WhatIsNeeded_HasTheFunctionItself() {
    var functions = Of(Calls);
    Assert.That(functions.NeededBy(functions.All[1]).Select(function => function.Name), Is.EqualTo(new[] { "A.F()", "A.G()" }));
  }

  /// <summary>The span of a function, on each of its borders and just outside of them.</summary>
  [TestCase("a.cs", 3, 3, true)]
  [TestCase("a.cs", 3, 2, false)]
  [TestCase("a.cs", 3, 29, true)]
  [TestCase("a.cs", 3, 30, false)]
  [TestCase("a.cs", 2, 9, false)]
  [TestCase("a.cs", 4, 9, false)]
  [TestCase("b.cs", 3, 3, false)]
  [TestCase(null, 0, 0, false)]
  public void Holds_IsTrueFromTheFirstCharacterToTheLast(string? file, int line, int column, bool holds)
    => Assert.That(Of(Calls).All[0].Holds(file, line, column), Is.EqualTo(holds));

  private const string Calls = """
    public static class A {
      private const int N = 1, O = 2;
      public static int F() => N;
      public static int G() => F();
      public static int H() => 3;
    }
    """;

  /// <summary>A place stands for the innermost declaration around it; one in no declaration, or in no file, for nothing.</summary>
  [TestCase("a.cs", 2, 21, "A.F() A.G()")]
  [TestCase("a.cs", 3, 28, "A.F() A.G()")]
  [TestCase("a.cs", 5, 1, "A.H()")]
  [TestCase("a.cs", 5, 0, "A.H()")]
  [TestCase("a.cs", 1, 10, "A.F() A.G() A.H()")]
  [TestCase("a.cs", 0, 0, "")]
  [TestCase("a.cs", 99, 1, "")]
  [TestCase("none.cs", 1, 1, "")]
  public void Needing_FollowsThePlaceToItsFunctions(string file, int line, int column, string names)
    => Assert.That(string.Join(' ', Of(Calls).Needing([(file, line, column)]).Select(function => function.Name)), Is.EqualTo(names));

  /// <summary>Many questions at once end: none waits for threads of the pool that the others hold (#4571).</summary>
  [Test, NonParallelizable]
  public void ManyQuestionsAtOnce_DoNotWaitForEachOther() {
    var functions = Of(Calls);
    var expected = functions.Needing([("a.cs", 3, 3)]);
    var questions = Enumerable.Range(0, 32 * Environment.ProcessorCount).Select(_ => Task.Run(() => functions.Needing([("a.cs", 3, 3)]))).ToArray();
    Assert.That(Task.WaitAll(questions, TimeSpan.FromMinutes(1)), Is.True, $"{questions.Count(question => !question.IsCompleted)} of {questions.Length} questions still wait");
    Assert.That(questions.Select(question => question.Result), Is.All.EqualTo(expected));
  }

  /// <summary>An import has the functions named and what they need, and refusals of nothing else.</summary>
  [Test]
  public void AnImport_HasOnlyWhatItsFunctionsNeed() {
    var functions = Of("public static class A { public static int F() => G(); private static int G() => 1; public static decimal M() => 1; }");
    var module = functions.Import([functions.All[0]]).Module!;
    Assert.That(module.Functions.Select(function => function.Name), Is.EqualTo(new[] { "F", "G" }));
    Assert.That(functions.Import([functions.All[2]]).Diagnostics.Single().Code, Is.EqualTo(CSharpFrontend.Unsupported));
  }

  [Test]
  public void AWrongOption_IsRefused() {
    Assert.That(() => Of(Calls, "Nobody"), Throws.ArgumentException);
    Assert.That(() => new CSharpFunctions([new("a.cs", Calls)], new CSharpImportOptions { LanguageVersion = "x" }), Throws.ArgumentException);
  }

  [Test]
  public void Null_IsRefused() {
    var functions = Of(Calls);
    Assert.That(() => new CSharpFunctions(null!, new()), Throws.ArgumentNullException);
    Assert.That(() => new CSharpFunctions([], null!), Throws.ArgumentNullException);
    Assert.That(() => functions.Import(null!), Throws.ArgumentNullException);
    Assert.That(() => functions.NeededBy(null!), Throws.ArgumentNullException);
    Assert.That(() => functions.Needing(null!), Throws.ArgumentNullException);
    Assert.That(() => functions.All[0].IsNamed(null!), Throws.ArgumentNullException);
  }

}
