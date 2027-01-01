using NUnit.Framework;
using Polypiler.Backends.Testing;
using Polypiler.Core.IR;
using Polypiler.Prototype.Testing;
using static Polypiler.Tests.Backends.Go.GoIr;

namespace Polypiler.Tests.Backends.Go;

/// <summary>
/// Filters that test the class of the exception caught in Go (#3231): Go tests a filter after the <c>finally</c>
/// blocks, where the class of an object is still the same. <c>be-go-exceptions.feature</c> compares what the
/// packages compute with .NET.
/// </summary>
[TestFixture]
public sealed class ExceptionFilterTests {

  private const string Classes = "public class Lost : Exception { public Lost(string m) : base(m) { } } public sealed class Gone : Lost { public Gone(string m) : base(m) { } } public sealed class Bad : FormatException { public Bad(string m) : base(m) { } }";

  private static IrModule Import(string members)
    => PrototypeFixture.Import("S.cs", $"using System; using System.Collections.Generic; {Classes} public static class S {{ static int G(int k) {{ if (k > 7) throw new Gone(\"g\"); if (k > 6) throw new Bad(\"b\"); if (k > 5) throw new FormatException(\"no\"); return 10 / k; }} {members} }}");

  private static string Text(string members) => Emit(Import(members));

  /// <summary>The body of the function <c>F</c>.</summary>
  private static string Written(string members) => Text(members).Split("func F(")[1].Split("\n}\n")[0].Split("{\n", 2)[1];

  [TestCase("e is FormatException", "if plyIsFormatException(e) {", TestName = "Go exception filter: a class of the library")]
  [TestCase("e is FormatException || e is OverflowException", "if plyIsFormatException(e) || plyIsOverflowException(e) {", TestName = "Go exception filter: two classes")]
  [TestCase("e is not FormatException", "if !plyIsFormatException(e) {", TestName = "Go exception filter: any other class")]
  [TestCase("k > 1 && e is FormatException", "if k > 1 && plyIsFormatException(e) {", TestName = "Go exception filter: behind another condition")]
  [TestCase("e is FormatException && e.Message == \"no\"", "if plyIsFormatException(e) && e.Error() == \"no\" {", TestName = "Go exception filter: in front of another condition")]
  public void AFilter_TestsTheClass(string filter, string condition)
    => Assert.That(Written($"public static int F(int k) {{ try {{ return G(k); }} catch (Exception e) when ({filter}) {{ return 1; }} }}"), Does.Contain("\t\t" + condition + "\n\t\t\treturn 1\n\t\t}\n\t\tpanic(e)\n"));

  [Test]
  public void AFilter_StandsBehindAFinallyBlock()
    => Assert.That(Written("public static int F(int k) { var n = 1; try { try { n += G(k); } finally { n *= 10; } } catch (Exception e) when (e is FormatException) { return n; } return n; }"),
      Does.Contain("defer func() {").And.Contain("\t\tif plyIsFormatException(e) {\n\t\t\treturn n\n\t\t}\n\t\tpanic(e)\n"));

  [Test]
  public void AFilterOfAClassOfTheModule_IsBehindItsTest()
    => Assert.That(Problems(Import("public static int F(int k) { try { return G(k); } catch (Lost e) when (e is Gone) { return 1; } catch (Exception e) when (e is Bad || e is Lost) { return 2; } }")), Is.Empty);

  // One text of Go for an index outside a list and one outside an array: what the body of the try may index decides.
  [TestCase("catch (Exception e) when (e is IndexOutOfRangeException) { return 1; }", TestName = "Go exception filter: an index of arrays only")]
  [TestCase("catch (Exception e) { return e is IndexOutOfRangeException ? 1 : 2; }", TestName = "Go exception filter: an index of arrays only, tested in the clause")]
  [TestCase("catch (Exception e) { return (e as IndexOutOfRangeException) == null ? 1 : 2; }", TestName = "Go exception filter: an index of arrays only, as")]
  public void ATestOfTheCaughtException_AsksTheBodyOfItsTry(string clause) {
    var text = Text($"public static int H(List<int> a, int k) => a[k]; public static int F(int[] b, int k) {{ try {{ return b[k]; }} {clause} }}");
    Assert.That(text, Does.Contain("\"index out of range\", \"slice bounds out of range\""));
  }

  [TestCase("public static int F(List<int> a, int[] b, int k) { try { return a[k] + b[k]; } catch (Exception e) when (e is IndexOutOfRangeException) { return 1; } }", TestName = "Go exception filter: a body that indexes both")]
  [TestCase("public static int F(List<int> a, int[] b, int k) { k = a[k]; try { return b[k]; } catch (Exception e) { e = new Exception(\"x\"); return e is IndexOutOfRangeException ? 1 : 2; } }", TestName = "Go exception filter: a variable that is assigned")]
  [TestCase("public static int F(List<int> a, int[] b, Exception o, int k) { k = a[k]; try { return b[k]; } catch (Exception) { return o is IndexOutOfRangeException ? 1 : 2; } }", TestName = "Go exception filter: another exception")]
  [TestCase("public static int F(List<int> a, int[] b, int k) { try { k = a[k]; } catch (Exception) { try { if (k > 1) throw; return b[k]; } catch (Exception e) when (e is IndexOutOfRangeException) { return 1; } } return k; }", TestName = "Go exception filter: a body that throws again what was caught around it")]
  public void AnIndexThatMayBeOfBoth_IsRefused(string members)
    => Assert.That(Problems(Import(members)), Has.Some.Contains("PLY2151").And.Some.Contains("TypeTest of an exception to IndexOutOfRangeException"));

  /// <summary>Two bodies that index differently have a test each, and so a conversion each.</summary>
  [Test]
  public void TwoTriesThatIndexDifferently_ConvertDifferently() {
    var text = Text("public static bool F(int[] b, int k) { try { return b[k] > 0; } catch (Exception e) { return (e as ArgumentException) == null; } } public static bool H(List<int> a, int k) { try { return a[k] > 0; } catch (Exception e) { return (e as ArgumentException) == null; } }");
    Assert.That(text, Does.Contain("func plyAsArgumentException(o error) error {\n\tif plyIsArgumentException(o) {").And.Contain("func plyAsArgumentException2(o error) error {\n\tif plyIsArgumentException2(o) {"));
  }

  /// <summary>The clause itself asks the same question of a body that throws again.</summary>
  [Test]
  public void AClauseAroundAThrowAgain_AsksTheModule()
    => Assert.That(Problems(Import("public static int F(List<int> a, int[] b, int k) { try { k = a[k]; } catch (Exception) { try { if (k > 1) throw; return b[k]; } catch (IndexOutOfRangeException) { return 1; } } return k; }")), Has.Some.Contains("PLY2160").And.Some.Contains("catch of IndexOutOfRangeException"));

  [Test]
  public void AThrowAgainInsideTheBody_IsOfTheBody()
    => Assert.That(Problems(Import("public static int H(List<int> a, int k) => a[k]; public static int F(int[] b, int k) { try { try { return b[k]; } catch (ArithmeticException) { throw; } finally { k = 0; } } catch (Exception e) when (e is IndexOutOfRangeException) { return 1; } }")), Is.Empty);

  [TestCase("o is FormatException", TestName = "Go exception filter: a test of another exception")]
  [TestCase("e.InnerException is FormatException", TestName = "Go exception filter: a test of the inner exception")]
  [TestCase("e is FormatException && G(k) > 1", TestName = "Go exception filter: a test beside a call")]
  [TestCase("e is FormatException && 10 / k > 1", TestName = "Go exception filter: a test beside a division")]
  public void AFilterThatHasToRunFirst_IsRefused(string filter)
    => Assert.That(Problems(Import($"public static int F(Exception o, int k) {{ try {{ return G(k); }} catch (Exception e) when ({filter}) {{ return 1; }} }}")), Has.Some.Contains("PLY2160").And.Some.Contains("exception filter"));

  // #4466: a field nothing but the constructors of its class writes is the same after the finally blocks.
  private const string Coded = "public enum Kind { A, B } public class Coded : Exception { public int Code; public string Name; public Kind Kind; public bool Hard; public Coded(int c, string m) : base(m) { this.Code = c; this.Name = m; this.Kind = c > 5 ? Kind.B : Kind.A; this.Hard = c > 7; } } public sealed class Deep : Coded { public Deep(int c) : base(c, \"deep\") { } } ";

  private static string[] CodedProblems(string filter, string members = "", string classes = Coded)
    => [.. Problems(PrototypeFixture.Import("S.cs", $"using System; {classes} public static class S {{ static int G(int k) {{ if (k > 3) throw new Coded(k, \"x\"); return k; }} {members} public static int F(Coded o, int k) {{ try {{ try {{ return G(k); }} finally {{ k = 0; }} }} catch (Coded e) when ({filter}) {{ return e.Code; }} }} }}"))];

  [TestCase("e.Code > 5", TestName = "Go exception filter: a number of the exception")]
  [TestCase("e.Name == \"x\" && e.Code != 4", TestName = "Go exception filter: a string of the exception")]
  [TestCase("e.Kind == Kind.B", TestName = "Go exception filter: an enum of the exception")]
  [TestCase("e.Hard || e.Message == \"x\"", TestName = "Go exception filter: a truth value of the exception")]
  public void AFieldOnlyTheConstructorWrites_StaysTheSame(string filter) => Assert.That(CodedProblems(filter), Is.Empty);

  [TestCase("o.Code > 5", "", TestName = "Go exception filter: a field of another exception")]
  [TestCase("e.Code > 5", "static void Set(Coded e) { e.Code = 1; }", TestName = "Go exception filter: a field a method writes")]
  [TestCase("e.Code > 5", "static void Set(Coded e) { e.Code++; }", TestName = "Go exception filter: a field a method steps")]
  [TestCase("e.Code > 5", "static void One(ref int n) { n = 1; } static void Set(Coded e) { One(ref e.Code); }", TestName = "Go exception filter: a field passed by reference")]
  [TestCase("e.Code > 5", "public sealed class Other { public Other(Coded e) { e.Code = 1; } }", TestName = "Go exception filter: a field the constructor of another class writes")]
  public void AFieldThatMayChange_IsRefused(string filter, string members) => Assert.That(CodedProblems(filter, members), Has.Some.Contains("PLY2160").And.Some.Contains("exception filter"));

  /// <summary>A clause without a variable, whose filter reads a field of another exception.</summary>
  [Test]
  public void AFieldInAClauseWithoutAVariable_IsRefused()
    => Assert.That(Problems(PrototypeFixture.Import("S.cs", $"using System; {Coded} public static class S {{ public static int F(Coded o, int k) {{ try {{ return 10 / k; }} catch (Coded) when (o.Code > 5) {{ return 1; }} }} }}")), Has.Some.Contains("PLY2160"));

  [TestCase("public Coded(int c, string m) : base(m) { this.Code = c; } public Coded(Coded o) : base(\"y\") { o.Code = 1; }", TestName = "Go exception filter: a constructor that writes another object")]
  [TestCase("public Coded(int c, string m) : base(m) { try { this.Code = 10 / c; } catch (DivideByZeroException) { this.Code = 1; } }", TestName = "Go exception filter: a constructor with a try")]
  [TestCase("public Coded(int c, string m) : base(m) { Action a = () => this.Code = c; a(); }", TestName = "Go exception filter: a constructor with a closure")]
  public void AConstructorThatDoesMore_IsRefused(string constructors)
    => Assert.That(CodedProblems("e.Code > 5", "", "public class Coded : Exception { public int Code; " + constructors + " }"), Has.Some.Contains("PLY2160"));

  /// <summary>A clause without a variable has no exception its filter could test.</summary>
  [Test]
  public void AFilterWithoutAVariable_MayTestNoClass()
    => Assert.That(Problems(Import("public static int F(Exception o, int k) { try { return G(k); } catch (Exception) when (o is FormatException) { return 1; } }")), Has.Some.Contains("PLY2160"));

  [Test]
  public void TheCases_HaveNoProblem() => Assert.That(Problems(PrototypeFixture.Import("S.cs", GoExceptionFilterCases.Source)), Is.Empty);

}
