using System;
using System.Collections.Generic;
using System.Linq;
using NUnit.Framework;
using Polypiler.Backends.Testing;
using Polypiler.Core.Backends.Go;
using Polypiler.Core.Frontends.JavaScript;
using Polypiler.Core.IR;
using Polypiler.Prototype.Testing;
using Polypiler.Tests.Acceptance.Infra;
using Polypiler.Tooling.Toolchains;
using Reqnroll;

namespace Polypiler.Tests.Acceptance.Go;

/// <summary>
/// The steps of <c>tests/features/lang/go/be-go-lists.feature</c> (#2890): lists of JavaScript and C#
/// translated as <c>translate</c> does it, vetted, built and run by the pinned go, and compared with
/// what node and .NET give and with the interpreter.
/// </summary>
[Binding, Scope(Feature = "Go backend: lists")]
public sealed class GoListSteps {

  private const string Script = """
    export function squares(n) {
      const l = [];
      for (let i = 0; i < n; ++i)
        l.push(i * i);
      let sum = 0;
      for (const x of l)
        sum = sum * 3 + x;
      return sum * 100 + l.length;
    }

    export function stack(n) {
      const l = [];
      for (let i = 0; i < n; ++i)
        l.push(i);
      let steps = 0;
      while (l.length > 1) {
        const top = l.pop();
        l[l.length - 1] += top * 7;
        steps++;
      }
      return l.length > 0 ? l[0] * 10 + steps : -1;
    }

    export function growWhileWalked(n) {
      const l = [n];
      let sum = 0;
      for (const x of l) {
        sum += x;
        if (x > 0)
          l.push(x - 1);
      }
      return sum * 100 + l.length;
    }

    /** @param {number[]} l @returns {number} */
    function append(l) {
      l.push(9);
      return l.length;
    }

    export function appendInValue() {
      const l = [1];
      l.push(append(l));
      l[0] = append(l);
      let out = 0;
      for (let i = 0; i < l.length; ++i)
        out = out * 10 + l[i];
      return out;
    }

    export function shared() {
      const a = [1, 2];
      const b = a;
      for (let i = 0; i < 20; ++i)
        b.push(i);
      b[0] = 5;
      return a.length * 10 + a[0];
    }

    export function searched(v) {
      const l = [3, 1, 4, NaN];
      l.push(1, -0);
      return l.indexOf(v) * 10 + (l.includes(v) ? 1 : 0);
    }

    export function emptied() {
      const l = [1, 2, 3];
      l.length = 0;
      l.push(4);
      return l.length * 10 + l[0];
    }
    """;

  /// <summary>Every call of <see cref="Script"/> with the value node gives.</summary>
  private static readonly (PrototypeCall Call, string Value)[] ScriptCalls = [
    (new("squares", [0.0]), "0"), (new("squares", [1.0]), "1"), (new("squares", [20.0]), "174339199020"),
    (new("stack", [0.0]), "-1"), (new("stack", [1.0]), "0"), (new("stack", [9.0]), "526838768"),
    (new("growWhileWalked", [0.0]), "1"), (new("growWhileWalked", [4.0]), "1005"),
    (new("appendInValue", []), "4929"), (new("shared", []), "225"),
    (new("searched", [1.0]), "11"), (new("searched", [double.NaN]), "-9"), (new("searched", [0.0]), "51"), (new("searched", [2.0]), "-10"),
    (new("emptied", []), "14")
  ];

  private const string Methods = """
    using System.Collections.Generic;
    public static class Lists {
      static List<int> Three() {
        var l = new List<int> { 10, 20 };
        l.Add(30);
        return l;
      }
      static int Digits(List<int> l) {
        var sum = 0;
        foreach (var x in l)
          sum = sum * 100 + x;
        return sum;
      }
      public static int Get(int i) => Three()[i];
      public static int Set(int i) { var l = Three(); l[i] = 5; return Digits(l); }
      public static int Insert(int i) { var l = Three(); l.Insert(i, 5); return Digits(l); }
      public static int RemoveAt(int i) { var l = Three(); l.RemoveAt(i); return Digits(l); }
      public static int EmptyCopy() { var l = Three(); l.Clear(); return l.ToArray().Length; }
      public static int Copied() { var a = new int[] { 1, 2 }; var l = new List<int>(a); a[0] = 9; l.Add(3); var b = l.ToArray(); b[1] = 8; return Digits(l); }
      public static int IndexOfNaN() { var l = new List<double> { -0.0, double.NaN, double.NaN }; return l.IndexOf(double.NaN) * 10 + l.IndexOf(0.0); }
      public static bool HasNaN(double v) { var l = new List<double> { 1.5, double.NaN }; return l.Contains(v); }
    }
    """;

  private const string Outside = "trap: index out of range";

  /// <summary>Every call of <see cref="Methods"/> with the value .NET gives, or <see cref="Outside"/> for an ArgumentOutOfRangeException.</summary>
  private static readonly (PrototypeCall Call, string Value)[] MethodCalls = [
    (new("Get", [-1]), Outside), (new("Get", [0]), "10"), (new("Get", [2]), "30"), (new("Get", [3]), Outside),
    (new("Set", [-1]), Outside), (new("Set", [0]), "52030"), (new("Set", [2]), "102005"), (new("Set", [3]), Outside),
    (new("Insert", [-1]), Outside), (new("Insert", [0]), "5102030"), (new("Insert", [2]), "10200530"), (new("Insert", [3]), "10203005"), (new("Insert", [4]), Outside),
    (new("RemoveAt", [-1]), Outside), (new("RemoveAt", [0]), "2030"), (new("RemoveAt", [1]), "1030"), (new("RemoveAt", [2]), "1020"), (new("RemoveAt", [3]), Outside),
    (new("EmptyCopy", []), "0"), (new("Copied", []), "10203"), (new("IndexOfNaN", []), "10"),
    (new("HasNaN", [double.NaN]), "true"), (new("HasNaN", [1.5]), "true"), (new("HasNaN", [2.5]), "false")
  ];

  private IrModule? _module;
  private GoTranslation? _translation;
  private IReadOnlyList<string> _problems = [];

  [Given("^the JavaScript functions of the lists$")]
  public void TheScript() {
    var imported = JavaScriptFrontend.Import("lists.js", Script);
    this._module = imported.Module;
    Assert.That(this._module, Is.Not.Null, string.Join("; ", imported.Diagnostics));
  }

  [Given("^the C# methods of the lists$")]
  public void TheMethods() => this._module = PrototypeFixture.Import("Lists.cs", Methods);

  [Given("^the C# source \"(.*)\"$")]
  public void TheSource(string source) => this._module = PrototypeFixture.Import("S.cs", source);

  [When("^they are translated to Go for \"(.*)\"$")]
  public void Translate(string profile) {
    this._translation = GoFixtures.Translate(this._module!, GoProfile.Parse(profile));
    Assert.That(this._translation.Problems, Is.Empty);
  }

  [When("^it is checked for Go$")]
  public void Check() => this._problems = GoFixtures.Translate(this._module!).Problems;

  [Then("^the package contains \"(.*)\"$")]
  public void Contains(string text)
    => Assert.That(string.Join("\n", this._translation!.Files!.Select(file => file.Content)), Does.Contain(text));

  [Then("^every call gives what node gives$")]
  public void GivesNodes() => this.Runs(ScriptCalls);

  [Then("^every call gives what .NET gives, an exception as the panic of an index out of range$")]
  public void GivesDotNets() => this.Runs(MethodCalls);

  [Then("^it is refused with \"(.*)\"$")]
  public void Refused(string code) => Assert.That(this._problems, Has.Some.Contains(code));

  private void Runs(IReadOnlyList<(PrototypeCall Call, string Value)> cases) {
    var calls = cases.Select(entry => entry.Call).ToList();
    var values = cases.Select(entry => entry.Value).ToList();
    Assert.That(calls.Select(call => PrototypeFixture.InterpretedOutcome(this._module!, call).Replace("argument out of range", "index out of range", StringComparison.Ordinal)), Is.EqualTo(values), "the interpreter");
    new RequiresToolchainAttribute("go").Check(Environment.GetEnvironmentVariable(ToolchainLocator.RequireVariable));
    Assert.That(GoDriver.Outcomes(this._translation!.Files!, this._translation.Names!, calls), Is.EqualTo(values), "go");
  }

}
