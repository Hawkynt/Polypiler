using System.Linq;
using NUnit.Framework;
using Polypiler.Backends.Testing;
using Polypiler.Core.Backends.PowerBasic;
using Polypiler.Prototype.Testing;
using static Polypiler.Tests.Backends.PowerBasic.PowerBasicEmitterTests;

namespace Polypiler.Tests.Backends.PowerBasic;

/// <summary>
/// Exceptions in PowerBASIC (#2414): a throw writes the exception in flight and raises its error; a
/// procedure with a try arms one handler for its whole run, which resumes at the dispatch of the region
/// the error comes from; a finally block is a subroutine every way out runs; what a procedure does not
/// catch its wrapper raises again into the caller's handler.
/// </summary>
[TestFixture]
public sealed class PowerBasicExceptionTests {

  private const string Thrower = "private static int Check(int k) { if (k < 0) throw new System.ArgumentException(\"neg\"); return k; } ";

  [Test]
  public void Throw_InAModuleThatCatchesNothing_RaisesOnlyItsError() {
    var text = Emitted("public static int F(int a) { if (a < 0) throw new System.ArgumentException(\"a\"); return a; }");
    Assert.That(text, Does.Contain("ERROR 5").And.Not.Contain("PlyErrText").And.Not.Contain("ON ERROR"));
  }

  [Test]
  public void Throw_OfAComputedMessage_WritesTheExceptionInFlight() {
    var text = Emitted("public static int F(int a, string s) { if (a < 0) throw new System.InvalidOperationException(\"bad\" + s); return a; }");
    Assert.That(text, Does.Contain("PlyErrText = \"bad\" + ").And.Contain($"PlyErrCode = {PowerBasicEmitter.UserErrorNumber}\n").And.Contain("PlyThrown = -1\n    ERROR PlyErrCode")
      .And.Contain("DIM PlyErrText AS SHARED STRING").And.Not.Contain("PlyPending"));
  }

  [Test]
  public void Try_ArmsOneHandler_AndResumesAtTheDispatchOfItsRegion() {
    var text = Emitted(Thrower + "public static int F(int k) { try { return Check(k); } catch (System.ArgumentException e) { return e.Message.Length; } }");
    Assert.That(text, Does.Contain("FUNCTION FBody&(BYVAL k AS LONG)\n  LOCAL e AS STRING, PlyState AS INTEGER\n  ON ERROR GOTO PlyHandler\n  PlyState = 1"));
    Assert.That(text, Does.Contain("PlyHandler:\n  CALL PlyCaught(ERR)\n  IF PlyState = 1 THEN\n    RESUME PlyCatch\n  END IF\n  RESUME PlyPass\nPlyPass:\n  PlyPending = -1\nEND FUNCTION"));
    Assert.That(text, Does.Contain("e = PlyErrText").And.Contain("FBody& = LEN(e)").And.Not.Contain("ON ERROR GOTO 0"));
    Assert.That(text, Does.Contain("FUNCTION F&(BYVAL k AS LONG)\n  F& = FBody&(k)\n  IF PlyPending THEN\n    PlyPending = 0\n    PlyThrown = -1\n    ERROR PlyErrCode\n  END IF\nEND FUNCTION"));
    Assert.That(text, Does.Contain("SUB PlyCaught(BYVAL number AS INTEGER)").And.Contain("CASE 11\n      PlyErrClass = 3\n      PlyErrText = \"Attempted to divide by zero.\""));
  }

  [Test]
  public void Clause_TestsEveryClassDerivedFromItsOwn() {
    var text = Emitted(Thrower + "public static int F(int k) { try { return Check(k); } catch (System.ArithmeticException) { return 1; } catch (System.Exception) { return 2; } }");
    Assert.That(text, Does.Contain("IF PlyErrClass <> 2 AND PlyErrClass <> 3 AND PlyErrClass <> 4 THEN\n    GOTO PlyNext"));
    Assert.That(text, Does.Contain("PlyNext:\n  FBody& = 2"), "a catch of Exception tests no class");
  }

  [Test]
  public void Finally_IsASubroutine_ThatEveryWayOutRuns() {
    var text = Emitted(Thrower + "public static int F(int n) { var s = 0; for (var i = 0; i < n; ++i) { try { if (i == 5) break; if (i == 2) continue; if (i == 7) return s; s += Check(i); } finally { s += 100; } } return s; }");
    Assert.That(text, Does.Contain("PlyState = 0\n      GOSUB PlyFinally\n      EXIT DO"));
    Assert.That(text, Does.Contain("PlyState = 0\n      GOSUB PlyFinally\n      GOTO Continue"));
    Assert.That(text, Does.Contain("FBody& = s\n      PlyState = 0\n      GOSUB PlyFinally\n      EXIT FUNCTION"));
    Assert.That(text, Does.Contain("PlyCatch:\n    PlyState = 0\n    GOSUB PlyFinally\n    PlyThrown = -1\n    ERROR PlyErrCode"));
    Assert.That(text, Does.Contain("EXIT FUNCTION\nPlyFinally:\n  s = s + 100\n  RETURN\nEND FUNCTION"));
  }

  [Test]
  public void Finally_ThatMayCatch_HoldsTheExceptionInFlight() {
    var text = Emitted(Thrower + "public static int F(int k) { var s = 0; try { s = Check(k); } finally { s += Check(-k); } return s; }");
    Assert.That(text, Does.Contain("PlyClass = PlyErrClass\n  PlyCode = PlyErrCode\n  PlyText = PlyErrText\n  PlyState = 0\n  GOSUB PlyFinally\n  PlyErrClass = PlyClass"));
  }

  /// <summary>A method, a constructor or a function value a finally block calls may catch too (#3744): the exception in flight is held across it.</summary>
  [TestCase("private sealed class Quiet { public int Get(int k) => Check(k); } private static readonly Quiet _quiet = new Quiet();", "s += _quiet.Get(-k);")]
  [TestCase("private sealed class Made { public Made(int k) { Check(k); } }", "new Made(-k);")]
  [TestCase("private static System.Func<int, int> Quiet(int k) => x => x + k;", "s += Quiet(k)(-k);")]
  public void Finally_ThatCallsWhatMayCatch_HoldsTheExceptionInFlight(string members, string call) {
    var text = Emitted(Thrower + members + "public static int F(int k) { var s = 0; try { s = Check(k); } finally { " + call + " } return s; }");
    Assert.That(text, Does.Contain("PlyClass = PlyErrClass\n  PlyCode = PlyErrCode\n  PlyText = PlyErrText\n  PlyState = 0\n  GOSUB PlyFinally\n  PlyErrClass = PlyClass"));
  }

  [Test]
  public void Finally_WithATryOfItsOwn_IsWrittenInPlace() {
    var text = Emitted(Thrower + "public static int F(int k) { var s = 0; try { s = Check(k); } finally { try { s += Check(-k); } catch (System.ArgumentException) { s = -1; } } return s; }");
    Assert.That(text, Does.Not.Contain("GOSUB").And.Not.Contain("RETURN"));
    Assert.That(text.Split('\n').Count(line => line.Trim() == "s = -1"), Is.EqualTo(2), "once for the way out of the body, once for the exception");
  }

  [Test]
  public void CatchBodies_UnderAFinally_AreARegionOfTheirOwn() {
    var text = Emitted(Thrower + "public static int F(int k) { var s = 0; try { s = Check(k); } catch (System.ArgumentException) { s = Check(k + 1); } finally { s += 100; } return s; }");
    Assert.That(text, Does.Contain("PlyCatch:\n  PlyState = 2").And.Contain("IF PlyState = 2 THEN\n    RESUME PlyCatch2"));
  }

  [Test]
  public void Rethrow_RaisesAgainTheExceptionItsClauseHeld() {
    var text = Emitted(Thrower + "public static int F(int k) { try { try { return Check(k); } catch (System.Exception) { throw; } } catch (System.ArgumentException) { return 1; } }");
    Assert.That(text, Does.Contain("PlyClass = PlyErrClass").And.Contain("PlyErrClass = PlyClass\n  PlyErrCode = PlyCode\n  PlyErrText = PlyText\n  PlyThrown = -1\n  ERROR PlyErrCode"));
  }

  [Test]
  public void ExceptionClassOfTheModule_IsItsNumberAndItsMessage() {
    var text = Emitted("public class Boom : System.Exception { public Boom(string m) : base(m) { } public Boom() { } } public sealed class Bang : Boom { public Bang(string m) : base(m) { } public Bang() : base(\"bang\") { } } "
      + "public static string F(int k) { try { if (k == 0) throw new Bang(\"x\"); if (k == 2) throw new Bang(); if (k == 1) throw new Boom(); return new Boom(\"m\").Message; } catch (Boom e) { return e.Message; } }");
    Assert.That(text, Does.Contain("PlyErrText = \"x\"").And.Contain("PlyErrText = \"bang\"").And.Contain("PlyErrText = \"Exception of type 'Boom' was thrown.\"").And.Contain("FBody$ = \"m\""));
    Assert.That(text, Does.Not.Contain("Boom.ctor").And.Not.Contain("SUB Boom"));
  }

  [Test]
  public void FilterThatCannotRunLate_IsRefused()
    => Assert.That(Refused("private static int _n; private static bool Log() { _n++; return true; } public static int F() { try { try { throw new System.Exception(); } finally { _n = 5; } } catch (System.Exception) when (Log()) { return 1; } }"),
      Does.Contain("PLY1251: the exception filter of a catch of Exception runs before finally blocks"));

  [Test]
  public void FilterThatMayRunLate_IsTestedAfterTheClass() {
    var text = Emitted("public static int F(string m) { try { throw new System.Exception(m); } catch (System.Exception e) when (e.Message == \"x\") { return 1; } catch (System.Exception) { return 2; } }");
    Assert.That(text, Does.Contain("e = PlyErrText\n  IF NOT e = \"x\" THEN\n    GOTO PlyNext").Or.Contain("e = PlyErrText\n  IF e <> \"x\" THEN\n    GOTO PlyNext"));
  }

  [TestCase("public class E : System.Exception { public E(string m, System.Exception i) : base(m, i) { } } public static int F() { try { throw new E(\"a\", new System.Exception()); } catch (E) { return 1; } }", "an exception with an inner exception")]
  [TestCase("public static System.Exception F() { try { return null; } catch (System.Exception e) { return e; } }", "'an exception as a value'")]
  [TestCase("public static int F() { var e = new System.Exception(); throw e; }", "the throw of an exception other than a new one")]
  [TestCase("public class E : System.Exception { public int Code; } public static int F() { try { throw new E(); } catch (E) { return 1; } }", "the type 'E' (ClassType) has no PowerBASIC representation")]
  public void ExceptionPowerBasicCannotCarry_IsRefused(string methods, string message)
    => Assert.That(Refused(methods), Does.Contain(message));

  [TestCase("public class E : System.Exception { public int Size() => 1; } public static int F() { try { throw new E(); } catch (E) { return 1; } }")]
  [TestCase("private static string _t = \"t\"; public class E : System.Exception { public E() : base(_t) { } } public static int F() { try { throw new E(); } catch (E) { return 1; } }")]
  [TestCase("private static int _n; public class E : System.Exception { public E() { _n = 1; } } public static int F() { try { throw new E(); } catch (E) { return 1; } }")]
  public void ExceptionClass_ThatIsMoreThanItsMessage_IsRefused(string methods)
    => Assert.That(Refused(methods), Does.Contain("PLY1250: the type 'E' (ClassType)"));

  [Test]
  public void Finally_WithATryButNoCall_IsWrittenInPlace_HoldingTheException() {
    var text = Emitted("public static int F(int k) { var s = k; try { s = 2; } finally { try { throw new System.Exception(\"x\"); } catch (System.Exception) { s = -1; } } return s; }");
    Assert.That(text, Does.Not.Contain("GOSUB").And.Contain("PlyClass = PlyErrClass"));
  }

  [Test]
  public void ProcedureWithATry_ThatReturnsNothing_AndTakesAnArray_IsCalledByItsWrapper() {
    var text = Emitted("public static void F(int[] a) { try { a[0] = 1; } catch (System.IndexOutOfRangeException) { } }");
    Assert.That(text, Does.Contain("SUB F(a() AS LONG)\n  CALL FBody(a())\n  IF PlyPending THEN"));
  }

  [Test]
  public void MessageOfANewException_WithoutOne_IsItsDefault()
    => Assert.That(Emitted("public class E : System.Exception { } public static string F() { try { return new E().Message; } catch (E) { return \"\"; } }"), Does.Contain("FBody$ = \"Exception of type 'E' was thrown.\""));

  [Test]
  public void ClassOfTheModule_WithItsConstructors_IsAPool_BesideTheExceptions()
    => Assert.That(Emitted("public sealed class Box { public int V; public Box(int v) { V = v; } } public static int F(int v) { try { return new Box(v).V; } catch (System.Exception) { return 0; } }"),
      Does.Contain("FUNCTION PlyNewBox&(BYVAL tag AS INTEGER)").And.Contain("CALL BoxCtor("));

  [TestCase("Regions", "Nested", "Declined")]
  [TestCase("Classes", "Chain", "DefaultMessage")]
  public void ExceptionFixture_IsWritten_SaveTheFunctionsItRefuses(string file, string first, string second) {
    var module = ExceptionFixtures.Imported(file);
    var refused = PowerBasicFixtures.Translate(module);
    Assert.That(refused.Files, Is.Null);
    Assert.That(refused.Problems, Has.Some.Contain($"'{first}'").And.All.Match("^error PLY12[5-8][0-9]: "));
    var kept = PowerBasicFixtures.Translate(module with { Functions = [.. module.Functions.Where(function => function.Name != first && function.Name != second)] });
    Assert.That(kept.Problems, Is.Empty, string.Join("\n", kept.Problems));
  }

}
