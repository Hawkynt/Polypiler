using System.Collections.Generic;
using System.Linq;
using NUnit.Framework;
using Polypiler.Backends.Testing;
using Polypiler.Core.Backends.Rust;
using Polypiler.Core.Frontends.CSharp;
using Polypiler.Core.IR;
using Polypiler.Prototype.Testing;

namespace Polypiler.Tests.Backends.Rust;

/// <summary>
/// A variable a <c>try</c> and its clauses give its first value is the value of the <c>try</c> where each gives it last, and starts
/// as the empty value of its type where rustc could not tell otherwise (#4963); a value of an interface is converted to the one it
/// extends wherever it goes (#4944).
/// </summary>
[TestFixture]
public sealed class GivenByTryEmitTests {

  private static IEnumerable<string> Programs => RustGivenByTryCases.Given.Keys.Concat(RustGivenByTryCases.Extended.Keys);

  private static string Source(string name) => RustGivenByTryCases.Given.GetValueOrDefault(name) ?? RustGivenByTryCases.Extended[name];

  private static IrModule Import(string source) => CSharpFrontend.Import("given.cs", source).Module!;

  private static string Text(string source) => RustCrates.ModuleText(RustCrates.Emit(Import(source)));

  private static string Program(string name) => Text(Source(name));

  /// <summary>A program whose <c>F</c> has a body, beside <c>H</c>, which throws for more than 5.</summary>
  private static string Body(string body) => $$"""
    using System;
    public class E : Exception { public E(string m) : base(m) { } }
    public static class S {
      static int H(int n) { if (n > 5) throw new E("n"); return n; }
      public static int F(int n) { {{body}} }
    }
    """;

  [TestCaseSource(nameof(Programs))]
  public void Interpreter_GivesWhatDotNetGives(string program) {
    var module = Import(Source(program));
    Assert.That(new[] { 0, 3, 7 }.Select(n => PrototypeFixture.InterpretedOutcome(module, new PrototypeCall("F", [n]))), Is.EqualTo(RustGivenByTryCases.Expected[program]));
  }

  [TestCaseSource(nameof(Programs))]
  public void EveryProgram_IsExpressible(string program)
    => Assert.That(RustCrates.Check(RustCrates.Prepared(Import(Source(program)), RustProfile.Default), RustProfile.Default), Is.Empty);

  [Test]
  public void ACallOrAConstant_IsAMatchOfTheCall()
    => Assert.That(Program("changed afterwards"), Does.Match(@"let mut r: i32 = match h\(n\) \{\s+Ok\(value\) => value,\s+Err\(error\) => \{").And.Not.Contain("outcome"));

  [Test]
  public void AConstantForEveryException_IsAnUnwrapOr() {
    var module = Import(Body("int r; try { r = H(n); } catch (Exception) { r = -3; } return n > 1 ? r : 1;"));
    Assert.That(RustCrates.ModuleText(RustCrates.Emit(module, RustProfile.Default.WithTrapPolicy(RustTrapPolicy.Result))), Does.Contain("let r: i32 = h(n).unwrap_or(-3);"));
  }

  [Test]
  public void AVariableATrappingBodyGivesAValue_StartsAsTheEmptyValueAndIsSetInTheClosure()
    => Assert.That(Program("a trap or a constant"), Does.Contain("let mut r: i32 = 0;").And.Contain("catch_unwind"));

  [Test]
  public void AClauseThatLeaves_LeavesInTheMatch()
    => Assert.That(Program("a clause that leaves"), Does.Match(@"let r: i32 = match h\(n\) \{[^$]*return -9;").And.Not.Contain("let mut r"));

  [Test]
  public void BranchesOfAChoiceInsideAClause_AreTheValue()
    => Assert.That(Program("both branches of a choice"), Does.Not.Contain("let mut r").And.Not.Contain("r = 70"));

  /// <summary>A <c>match</c> of the call would hold the field's cell borrowed while the clause writes it.</summary>
  [Test]
  public void ACallThatBorrowsAField_IsBoundBeforeItsOutcomeIsAsked()
    => Assert.That(Program("a call that holds a field the clause writes"), Does.Match(@"let outcome: Result<i32, Rc<PlyError>> = sum\([^;]*borrow_mut\(\), n\);\s+let r: i32 = match outcome"));

  [TestCase("a switch")]
  [TestCase("two clauses that leave")]
  public void AValueOfEveryBranch_NeedsNoFirstValue(string program) => Assert.That(Program(program), Does.Not.Contain("let mut r"));

  [Test]
  public void AnArrayWrittenAfterwards_IsMutable() {
    Assert.That(Program("an array written afterwards"), Does.Contain("let mut r: Vec<i32> = match a(n)"));
    Assert.That(Program("an array"), Does.Contain("let r: Vec<i32> = match a(n)"));
  }

  [Test]
  public void AValueThatIsNotLast_StartsAsTheEmptyValue()
    => Assert.That(Program("not the last statement"), Does.Contain("let mut r: i32 = 0;"));

  [TestCase("an object before a finally", "let mut r: Option<Rc<Held>> = None;")]
  [TestCase("a view", "let mut r: &[i32] = &[];")]
  [TestCase("a view written afterwards", "let mut r: &mut [i32] = &mut [];")]
  [TestCase("an enumeration", "let mut r: Tone = Tone::default();")]
  [TestCase("a struct", "let mut r: Point = Point::default();")]
  [TestCase("a truth value and a fraction", "let mut d: f64 = 0.0;")]
  public void AValueOfAnotherType_StartsAsTheEmptyValueOfItsType(string program, string expected)
    => Assert.That(Program(program), Does.Contain(expected));

  [TestCase("bool r; try { r = H(n) > 2; H(n + 1); } catch (E) { r = true; } return r ? 1 : 0;", "let mut r: bool = false;")]
  [TestCase("int[] r; try { r = new int[] { H(n) }; H(n + 1); } catch (E) { r = new int[] { 4, 5 }; } return r.Length;", "let mut r: Vec<i32> = Vec::new();")]
  [TestCase("string r; try { r = H(n) > 2 ? \"a\" : \"bc\"; H(n + 1); } catch (E) { r = \"abc\"; } return r.Length;", "let mut r: Vec<u16> = Vec::new();")]
  public void AValueThatIsNotLastOfAnyType_StartsEmpty(string body, string expected)
    => Assert.That(Text(Body(body)), Does.Contain(expected));

  /// <summary>A number of any size, which C# does not write here, has no value that costs nothing: the program is made by hand.</summary>
  [Test]
  public void AValueOfATypeWithoutAnEmptyOne_IsRefusedByName() {
    var module = Import(Body("try { H(n); } catch (E) { return 1; } return 0;"));
    var function = module.Functions.Single(candidate => candidate.Name == "F");
    var attempt = IrClosures.Within(function.Body).OfType<IrTry>().Single();
    var r = new IrLocal("r", IrType.BigInt);
    var body = new IrBlock([
      new IrDeclare(r, null),
      attempt with {
        Body = new IrBlock([.. attempt.Body.Statements, new IrAssign(r, new IrBigConst(1)), .. attempt.Body.Statements]),
        Catches = [attempt.Catches[0] with { Body = new IrBlock([new IrAssign(r, new IrBigConst(2))]) }]
      },
      new IrReturn(new IrLocalRef(r))
    ]);
    module = module with { Functions = [.. module.Functions.Select(candidate => candidate == function ? function with { ReturnType = IrType.BigInt, Locals = [r], Body = body } : candidate)] };
    Assert.That(RustCrates.Check(module, RustProfile.Default).Select(problem => problem.Message), Has.Some.Contains("'a variable of the type PlyBigInt that a try gives its first value'"));
  }

  [Test]
  public void AVariableGivenAValueBeforeTheTry_HasNoOther()
    => Assert.That(Text(Body("int r; r = n; try { r = H(n); H(n + 1); } catch (E) { } return r;")), Does.Contain("let mut r: i32 = n;"));

  [Test]
  public void ALoopLeftByABreakThatGivesAValue_NeedsNoFirstValue()
    => Assert.That(Text(Body("int r; while (true) { if (n > 3) { r = n; break; } n += 2; } return r;")), Does.Not.Contain("r: i32 = 0;"));

  [Test]
  public void AReturnThatMayLeaveTheBody_BindsItsValueFirst()
    => Assert.That(Program("returned from the body"), Does.Match(@"let value = match h\(n\) \{[^;]*\};\s+return value;"));

  [TestCase("an interface declared", "let t: Rc<dyn ISource> = Rc::clone(&s).into_i_source()")]
  [TestCase("an interface assigned", "t = Rc::clone(&s).into_i_source()")]
  [TestCase("a class declared", "let r: Rc<dyn Root> = Rc::clone(&m).into_root()")]
  public void AValueOfAnExtendedType_IsConverted(string program, string expected)
    => Assert.That(Program(program), Does.Contain(expected));

  [Test]
  public void AValueOfTheSameInterface_IsNotConverted()
    => Assert.That(Text("""
      public interface I { int A(int n); } public class X : I { public int A(int n) => n; } public class Y : I { public int A(int n) => n + 1; }
      public static class S { static I Make(int n) { if (n > 0) return new X(); return new Y(); } public static int F(int n) { I a = Make(n); I b = a; return b.A(n) + a.A(n); } }
      """), Does.Contain("Rc::clone(&a)").And.Not.Contain("into_i"));

}
