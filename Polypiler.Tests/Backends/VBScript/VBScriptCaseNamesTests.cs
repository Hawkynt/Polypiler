using System.Linq;
using NUnit.Framework;
using Polypiler.Core.Backends.VBScript;
using Polypiler.Core.Frontends.JavaScript;
using Polypiler.Core.IR;
using static Polypiler.Tests.Backends.VBScript.VBScriptTestHost;

namespace Polypiler.Tests.Backends.VBScript;

/// <summary>
/// Names that differ by case alone, which VBScript takes for one (#3387): the members of a class and its
/// base classes and interfaces, and a local beside the constant, global or function it is used with.
/// </summary>
[TestFixture]
public sealed class VBScriptCaseNamesTests {

  private const string Members = """
    using System;
    public interface IA { int Result(); int Count(); }
    public interface IB { int Value(); }
    public interface IC { int value(); }
    public class Bas { public int result = 3; public virtual int Result() { return result + 1; } public int Other() { return 7; } }
    public class Der : Bas, IA, IB { public int other = 5; public int value = 6; public int count = 8; public override int Result() { return result + 10; } public int Count() { return count; } public int Value() { return value * 2; } }
    public class Late : Bas { public int RESULT = 9; public int Late1() { return RESULT + result; } }
    public class Both : IB, IC { int IB.Value() { return 1; } int IC.value() { return 2; } }
    public class Failed : Exception { public int message = 4; public int Code() { return message; } }
    public static class T {
      public static int Hierarchy() { var d = new Der(); Bas b = d; IA a = d; IB i = d; return b.Result() * 1000000 + a.Result() * 10000 + a.Count() * 1000 + i.Value() * 10 + d.other + b.Other(); }
      public static int OfBase() { var b = new Bas(); return b.Result() * 10 + b.result; }
      public static int LateField() { var l = new Late(); return l.Late1() * 100 + l.Result() * 10 + l.result; }
      public static int OfError() { try { throw new Failed(); } catch (Failed e) { return e.Code() + e.Message.Length * 0; } }
    }
    """;

  /// <summary>The calls, with what .NET gives.</summary>
  private static readonly (string Function, object Expected)[] _members = [("Hierarchy", 13138132), ("OfBase", 43), ("LateField", 1243), ("OfError", 4)];

  [Test]
  public void EveryMember_IsWrittenAndTheInterpreterAgreesWithDotNet() {
    var module = ImportCSharpRaw(Members);
    Assert.That(VBScriptEmitter.Check(module), Is.Empty);
    Assert.That(_members.Select(call => IrInterpreter.Call(module, call.Function, [])), Is.EqualTo(_members.Select(call => call.Expected)));
  }

  [Test]
  [Category("EndToEnd")]
  public void EveryMember_LoadsAndRunsAsDotNet() {
    var lines = RunLines(LegalizedEmit(ImportCSharpRaw(Members)), string.Join('\n', _members.Select(call => $"WScript.Echo {call.Function}()")));
    Assert.That(lines, Is.EqualTo(_members.Select(call => FormatExpected(call.Expected))));
  }

  [Test]
  public void AMemberThatMeetsNoOther_KeepsItsName() {
    var script = Emit(ImportCSharpRaw("public class A { public int size = 1; public int Total() { return size; } } public class B { public int total = 2; } public static class T { public static int F() { return new A().Total() + new B().total; } }"));
    Assert.That(script, Does.Contain("Public Function Total()").And.Contain("Public total\n").And.Not.Contain("_2"));
  }

  private static IrModule Script(string source) {
    var imported = JavaScriptFrontend.Import("names.js", source);
    Assert.That(imported.Module, Is.Not.Null, string.Join("\n", imported.Diagnostics));
    return imported.Module!;
  }

  private const string Locals = """
    const LIMIT = 9;
    let TOTAL = 4;
    function Hash(x) { return (x * 2) | 0; }
    export function constant() { const limit = LIMIT; return (limit + 1) | 0; }
    export function global(x) { let total = TOTAL; TOTAL = (total + x) | 0; return (TOTAL * 10 + total) | 0; }
    export function called(x) { const hash = Hash(x | 0); return hash; }
    export function inLambda(x) { const f = (y) => { const hash = Hash(y | 0); return hash; }; return f(x | 0); }
    """;

  [Test]
  [Category("EndToEnd")]
  public void ALocalBesideAModuleNameOfAnotherCase_IsItsOwn() {
    var lines = RunLines(LegalizedEmit(Script(Locals)), "WScript.Echo constant()\nWScript.Echo global_v(3)\nWScript.Echo called(4)\nWScript.Echo inLambda(5)");
    Assert.That(lines, Is.EqualTo(new[] { "10", "74", "8", "10" }));
  }

  [Test]
  public void ALocal_KeepsItsNameWhereTheModuleNameIsNotUsed() {
    var script = LegalizedEmit(Script("const LIMIT = 9;\nexport function f() { return LIMIT; }\nexport function g(limit) { return (limit + 1) | 0; }"));
    Assert.That(script, Does.Contain("Function g(ByVal limit)"));
  }

  /// <summary>An iterator's locals live in a class of their own, which uses the module's names as well.</summary>
  [Test]
  [Category("EndToEnd")]
  public void ALocalOfAnIterator_IsItsOwn() {
    var script = LegalizedEmit(ImportCSharpRaw("""
      using System.Collections.Generic;
      public static class T {
        static int Total = 4;
        static IEnumerable<int> Items() { var total = Total + 1; yield return total; }
        public static int F() { var s = 0; foreach (var x in Items()) s += x; return s; }
      }
      """));
    Assert.That(RunLines(script, "WScript.Echo F()"), Is.EqualTo(new[] { "5" }));
  }

}
