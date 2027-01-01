using System;
using System.Collections.Generic;
using System.Linq;
using System.Text.RegularExpressions;
using NUnit.Framework;
using Polypiler.Core.Backends.Cpp;
using Polypiler.Core.IR;
using static Polypiler.Tests.Backends.Cpp.CppTestHarness;

namespace Polypiler.Tests.Backends.Cpp;

/// <summary>
/// Two variables of the C++ share a name where neither is in scope with the other (#4856). The C++ is compiled and run in
/// <c>tests/features/lang/cpp/be-cpp-whole-numbers.feature</c>.
/// </summary>
[TestFixture]
public sealed class CppLocalNameTests {

  private static readonly IrLocal _n = L("n", IrType.I32);
  private static readonly IrLocal _i = L("i", IrType.I32);
  private static readonly IrLocal _f = L("i", IrType.F64);
  private static readonly IrLocal _u = L("i", IrType.U32);
  private static readonly IrLocal _list = L("list", IrType.List(IrType.I32));

  private static IrDeclare Of(IrLocal local) => new(local, null);

  private static IrWriteLine Read(IrLocal local) => new(R(local));

  /// <summary>The C++ names of the variables, each once in the order of the list.</summary>
  private static string Names(IEnumerable<IrLocal> locals, params IrStmt[] body) {
    var names = CppLocalNames.Of([_n], locals, Block(body));
    return string.Join(' ', locals.Distinct().Select(local => names[local]));
  }

  // ---- Scopes ---------------------------------------------------------------------------------

  [Test]
  public void BlocksBesideEachOther_ShareAName() => Assert.Multiple(() => {
    Assert.That(Names([_i, _f], Block(Of(_i), Read(_i)), Block(Of(_f), Read(_f))), Is.EqualTo("i i"));
    Assert.That(Names([_i, _f, _i, _i], Block(Of(_i)), Block(Of(_f)), Block(Of(_i)), Block(Block(Of(_i)))), Is.EqualTo("i i"), "a variable is listed as often as it is declared");
    Assert.That(Names([_i, _f], new IrIf(new IrConst(IrType.Bool, 1), Block(Of(_i)), Block(Of(_f)))), Is.EqualTo("i i"), "two branches");
  });

  [Test]
  public void ABlockInTheOther_HasANumber() => Assert.Multiple(() => {
    Assert.That(Names([_i, _f], Block(Of(_i), Block(Of(_f)))), Is.EqualTo("i i_2"));
    Assert.That(Names([_i, _f], Block(Block(Of(_f)), Of(_i))), Is.EqualTo("i i_2"), "also in front of the declaration: no name hides another one");
    Assert.That(Names([_i, _f], Of(_i), Of(_f)), Is.EqualTo("i i_2"), "one block");
    Assert.That(Names([_i, _f], Block(Of(_i), Block(Of(_f))), Block(Of(_f))), Is.EqualTo("i i_2"), "one meeting is enough, a variable has one name");
  });

  [Test]
  public void OfThree_TheFirstFreeNumberIsTaken() => Assert.Multiple(() => {
    Assert.That(Names([_i, _f, _u], Block(Of(_i), Block(Of(_f)), Block(Of(_u)))), Is.EqualTo("i i_2 i_2"));
    Assert.That(Names([_i, _f, _u], Block(Of(_i), Block(Of(_f), Block(Of(_u))))), Is.EqualTo("i i_2 i_3"));
    Assert.That(Names([_i, _f, _u], Block(Of(_i), Block(Of(_f))), Block(Of(_u))), Is.EqualTo("i i_2 i"));
  });

  [TestCase("i$2", "i i")]
  [TestCase("i.14", "i i_14")]
  [TestCase("i$2$3", "i i_2")]
  [TestCase("i$", "i i")]
  [TestCase("i$x", "i i_x")]
  [TestCase("i_2", "i i_2")]
  [TestCase("$2", "i n_2")]
  public void TheNumberOfThePasses_IsNoPartOfAName(string name, string expected) {
    var other = L(name, IrType.I32);
    Assert.That(Names([_i, other], Block(Of(_i)), Block(Of(other))), Is.EqualTo(expected));
  }

  [Test]
  public void AParameterAndAReservedWord_AreTakenEverywhere() {
    var (own, word) = (L("n$1", IrType.I32), L("for", IrType.I32));
    Assert.That(Names([own, word], Block(Of(own)), Block(Of(word))), Is.EqualTo("n_2 for_"));
  }

  // ---- Who declares ---------------------------------------------------------------------------

  private static IEnumerable<TestCaseData> Declaring() {
    yield return new TestCaseData(new IrForEachCollection(R(_list), EnumerationMode.Live, _f, null, Block(Read(_f)))).SetName("the element of a list");
    yield return new TestCaseData(new IrForEachCollection(R(_list), EnumerationMode.Live, null, _f, Block(Read(_f)))).SetName("the value of a map");
    yield return new TestCaseData(new IrForEachSequence(_f, R(_list), Block(Read(_f)))).SetName("the element of a sequence");
    yield return new TestCaseData(new IrTry(Block(), [new IrCatch(IrExceptionClass.Exception, _f, null, Block(Read(_f)))], null)).SetName("the exception of a clause");
    yield return new TestCaseData(new IrUsing(_f, F64(1), null!, Block(Read(_f)))).SetName("a resource");
  }

  [TestCaseSource(nameof(Declaring))]
  public void AStatementThatDeclares_IsTheScope(IrStmt statement) => Assert.Multiple(() => {
    Assert.That(Names([_i, _f], Block(Of(_i)), statement), Is.EqualTo("i i"));
    Assert.That(Names([_i, _f], Of(_i), statement), Is.EqualTo("i i_2"));
    Assert.That(Names([_i, _f], Block(Of(_i)), statement, Read(_f)), Is.EqualTo("i i_2"), "named behind it");
  });

  [Test]
  public void WhatNothingDeclares_IsInScopeEverywhere()
    => Assert.That(Names([_i, _f], Block(Of(_i)), Block(new IrAssign(_f, F64(1)))), Is.EqualTo("i i_2"));

  [Test]
  public void AValueWithStatements_DeclaresAroundItsStatement() => Assert.Multiple(() => {
    IrStmt Value() => new IrWriteLine(new IrBlockValue(Block(Of(_f)), R(_f)));
    Assert.That(Names([_i, _f], Block(Of(_i)), Value()), Is.EqualTo("i i_2"));
    Assert.That(Names([_i, _f], Block(Of(_i)), Block(Value())), Is.EqualTo("i i"));
  });

  // ---- Who names it ---------------------------------------------------------------------------

  private static IEnumerable<TestCaseData> Naming() {
    var always = new IrConst(IrType.Bool, 1);
    yield return new TestCaseData(Read(_f)).SetName("a read");
    yield return new TestCaseData(new IrAssign(_f, F64(1))).SetName("a write");
    yield return new TestCaseData(new IrExprStmt(new IrBind(_f, F64(1)))).SetName("an assignment in an expression");
    yield return new TestCaseData(new IrRefStore(_f, F64(1))).SetName("a write through a reference");
    yield return new TestCaseData(new IrExprStmt(new IrRefLoad(_f))).SetName("a read through a reference");
    yield return new TestCaseData(new IrFor(always, Block(), Block()) { PerIteration = [_f] }).SetName("a loop that makes it anew");
    yield return new TestCaseData(new IrExprStmt(Lambda([_f]))).SetName("a lambda that captures it");
  }

  private static IrLambda Lambda(IReadOnlyList<IrLocal> captures, params IrStmt[] body) => new(IrType.Function(IrType.Void), captures, [], [], Block(body));

  [TestCaseSource(nameof(Naming))]
  public void WhatIsNamedOutsideOfItsBlock_IsInScopeEverywhere(IrStmt statement) => Assert.Multiple(() => {
    Assert.That(Names([_i, _f], Block(Of(_i)), Block(Of(_f)), statement), Is.EqualTo("i i_2"));
    Assert.That(Names([_i, _f], Block(Of(_i)), Block(Of(_f), statement)), Is.EqualTo("i i"));
  });

  [Test]
  public void TheBodyOfALambda_IsABlock()
    => Assert.That(Names([_i, _f], new IrExprStmt(Lambda([], Of(_i))), new IrExprStmt(Lambda([], Of(_f)))), Is.EqualTo("i i"));

  [Test]
  public void ALambda_TakesNoNameFromAroundIt() {
    var names = CppLocalNames.Of([_i], [_f], Block(Of(_f)), ["i", "i_2", "i"]);
    Assert.That((names[_i], names[_f]), Is.EqualTo(("i_3", "i_4")));
  }

  // ---- In the C++ -----------------------------------------------------------------------------

  private static string Cpp(string source)
    => CppEmitter.Emit(Legalize(ImportCSharp(source), CppProfile.Cpp20)).Single(file => file.Path.EndsWith(".cpp", StringComparison.Ordinal)).Content;

  [Test]
  public void AClosure_NamesByScopeAndHidesNothing() {
    var source = Cpp("""
      public static class C {
        public static System.Func<int, int> F(int n) {
          var i = n * 3;
          return m => { var s = i; for (var k = 0; k < m; ++k) s += k; for (var k = 2L; k < m; ++k) s ^= (int)k; for (var n2 = 0; n2 < 2; ++n2) s += n; return s; };
        }
      }
      """);
    Assert.That(source, Does.Contain("std::int64_t k = 2").And.Not.Contain("k_2"));
  }

  [Test]
  public void EveryKindOfFunction_NamesByScope() {
    var source = Cpp("""
      public static class C {
      public sealed class Own {
        public int Made;
        public Own(int n) { for (var i = 0; i < n; ++i) this.Made += i; for (var i = 2L; i < n; ++i) this.Made ^= (int)i; }
        public int Of(int n) { var s = 0; for (var i = 0; i < n; ++i) s += i; for (var i = 2L; i < n; ++i) s ^= (int)i; return s + this.Made; }
      }
      public static int F(int n) { var s = new Own(n).Of(n); for (var i = 0; i < n; ++i) s += i; for (var i = 2L; i < n; ++i) s ^= (int)i; return s; }
      }
      """);
    Assert.Multiple(() => {
      Assert.That(Regex.Count(source, @"std::int64_t i = 2"), Is.EqualTo(3), source);
      Assert.That(source, Does.Not.Contain("i_2"));
    });
  }

}
