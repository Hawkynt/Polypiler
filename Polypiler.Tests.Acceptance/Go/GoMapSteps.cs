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
using Polypiler.Tests.Acceptance.Prototype;
using Polypiler.Tooling.Toolchains;
using Reqnroll;

namespace Polypiler.Tests.Acceptance.Go;

/// <summary>
/// The steps of <c>tests/features/lang/go/be-go-maps.feature</c> (#3088): maps and sets of JavaScript and
/// C# translated as <c>translate</c> does it, vetted, built and run by the pinned go, and compared with
/// what node and .NET give of the source and with the interpreter.
/// </summary>
[Binding, Scope(Feature = "Go backend: maps and sets")]
public sealed class GoMapSteps {

  private const string Script = """
    export function table(n) {
      const m = new Map();
      for (let i = 0; i < n; ++i)
        m.set(i % 7, i);
      let hits = 0;
      for (let i = 0; i < 10; ++i)
        if (m.has(i))
          hits += m.get(i);
      const gone = m.delete(3);
      const twice = m.delete(3);
      return hits * 1000 + m.size * 10 + (gone ? 2 : 0) + (twice ? 1 : 0);
    }

    export function order(remove) {
      const m = new Map();
      for (let i = 1; i <= 4; ++i)
        m.set(i, i * 2);
      m.delete(remove);
      m.set(remove, 5);
      m.set(2, 9);
      let out = 0;
      for (const [k, v] of m)
        out = out * 100 + k * 10 + v;
      return out;
    }

    export function edited(at, victim, added) {
      const m = new Map();
      for (let i = 1; i <= 4; ++i)
        m.set(i, i);
      let out = 0;
      for (const k of m.keys()) {
        out = out * 10 + k;
        if (k === at) {
          m.delete(victim);
          if (added > 0)
            m.set(added, 0);
        }
      }
      return out * 10 + m.size;
    }

    export function emptied(again) {
      const s = new Set();
      s.add(1);
      s.add(2);
      let out = 0;
      for (const x of s) {
        out = out * 10 + x;
        if (x === 1) {
          s.clear();
          if (again)
            s.add(7);
        }
      }
      return out * 10 + s.size;
    }

    export function numbers() {
      const m = new Map();
      m.set(NaN, 1);
      m.set(NaN, 2);
      m.set(-0, 3);
      m.set(0, 4);
      m.set(1.5, 5);
      let sign = 0;
      for (const k of m.keys())
        if (k === 0 && 1 / k < 0)
          sign = 1;
      const size = m.size;
      m.delete(NaN);
      return size * 1000 + sign * 100 + (m.has(NaN) ? 10 : 0) + m.size;
    }

    export function words(text) {
      const counts = new Map();
      for (const word of text.split(" ")) {
        if (!counts.has(word))
          counts.set(word, 0);
        counts.set(word, counts.get(word) + 1);
      }
      let out = 0;
      for (const [word, count] of counts)
        out = out * 100 + count * 10 + word.length;
      return out;
    }

    export function distinct(n) {
      const s = new Set();
      for (let i = 0; i < n; ++i)
        s.add((i * i) % 10);
      return s.size * 10 + (s.has(9) ? 1 : 0);
    }
    """;

  /// <summary>Every call of <see cref="Script"/> with the value node gives of the source itself.</summary>
  private static readonly (PrototypeCall Call, string Value)[] _scriptCalls = [
    (new("table", [0.0]), "0"), (new("table", [1.0]), "10"), (new("table", [4.0]), "6032"), (new("table", [30.0]), "182062"),
    (new("order", [1.0]), "29364815"), (new("order", [2.0]), "12364829"), (new("order", [4.0]), "12293645"), (new("order", [6.0]), "1229364865"),
    (new("edited", [1.0, 1.0, 0.0]), "12343"), (new("edited", [2.0, 1.0, 0.0]), "12343"), (new("edited", [2.0, 3.0, 0.0]), "1243"),
    (new("edited", [4.0, 4.0, 5.0]), "123454"), (new("edited", [4.0, 2.0, 4.0]), "12343"), (new("edited", [2.0, 1.0, 1.0]), "123414"),
    (new("edited", [2.0, 2.0, 6.0]), "123464"), (new("edited", [1.0, 9.0, 2.0]), "12344"),
    (new("emptied", [0.0]), "10"), (new("emptied", [1.0]), "171"),
    (new("numbers", []), "3002"),
    (new("words", ["bb a bb ccc a bb"]), "322113"), (new("words", [""]), "10"),
    (new("distinct", [0.0]), "0"), (new("distinct", [1.0]), "10"), (new("distinct", [10.0]), "61")
  ];

  private const string Methods = """
    using System.Collections.Generic;
    public static class Maps {
      public static int Order(int n) {
        var d = new Dictionary<int, int>();
        for (var i = 0; i < n; ++i)
          d[(i * 5) % 7] = i;
        var sum = 0;
        foreach (var pair in d)
          sum = sum * 10 + pair.Key + pair.Value;
        return sum;
      }
      public static int Get(int k) { var d = new Dictionary<int, int>(); d.Add(1, 10); d.Add(2, 20); return d[k]; }
      public static int Add(int k) { var d = new Dictionary<int, int>(); d.Add(1, 10); d.Add(k, 20); return d.Count; }
      public static int Try(int k) { var d = new Dictionary<int, int>(); d[1] = 10; return d.ContainsKey(k) ? d[k] : -1; }
      public static int Sets(int n) {
        var s = new HashSet<long>();
        var twice = 0;
        for (var i = 0; i < n; ++i)
          if (!s.Add((i * 3L) % 4))
            ++twice;
        return s.Count * 100 + twice * 10 + (s.Remove(3L) ? 1 : 0);
      }
    }
    """;

  /// <summary>Every call of <see cref="Methods"/> with the value .NET gives, or the trap of the exception it throws.</summary>
  private static readonly (PrototypeCall Call, string Value)[] _methodCalls = [
    (new("Order", [0]), "0"), (new("Order", [1]), "0"), (new("Order", [3]), "65"),
    (new("Get", [0]), "trap: key not found"), (new("Get", [1]), "10"), (new("Get", [2]), "20"),
    (new("Add", [1]), "trap: duplicate key"), (new("Add", [2]), "2"),
    (new("Try", [1]), "10"), (new("Try", [2]), "-1"),
    (new("Sets", [0]), "0"), (new("Sets", [1]), "100"), (new("Sets", [6]), "421")
  ];

  private IrModule? _module;
  private GoTranslation? _translation;
  private IReadOnlyList<string> _problems = [];

  [Given("^the JavaScript functions of the maps$")]
  public void TheScript() {
    var imported = JavaScriptFrontend.Import("maps.js", Script);
    this._module = imported.Module;
    Assert.That(this._module, Is.Not.Null, string.Join("; ", imported.Diagnostics));
  }

  [Given("^the C# methods of the maps$")]
  public void TheMethods() => this._module = PrototypeFixture.Import("Maps.cs", Methods);

  /// <summary>But for a loop in .NET's order after a removal, an optional struct and catches of one class of exception (#2960), which the backend refuses.</summary>
  [Given("^the module of every operation on maps$")]
  public void TheModule() {
    var whole = CollectionModules.Maps();
    this._module = whole with { Functions = [.. whole.Functions.Where(function => !IsRefused(function.Name))] };
  }

  private static bool IsRefused(string function) => function is "SlotsLive" or "StructValues" or "Lookups";

  [Given("^the C# source \"(.*)\"$")]
  public void TheSource(string source) => this._module = PrototypeFixture.Import("S.cs", source);

  [When("^they are translated to Go for \"(.*)\"$")]
  public void Translate(string profile) {
    this._translation = GoFixtures.Translate(this._module!, GoProfile.Parse(profile));
    Assert.That(this._translation.Problems, Is.Empty);
  }

  [When("^it is checked for Go$")]
  public void Check() => this._problems = GoFixtures.Translate(this._module!).Problems;

  private string Package => string.Join("\n", this._translation!.Files!.Select(file => file.Content));

  [Then("^the package contains \"(.*)\"$")]
  public void Contains(string text) => Assert.That(this.Package, Does.Contain(text));

  [Then("^the package does not contain \"(.*)\"$")]
  public void ContainsNot(string text) => Assert.That(this.Package, Does.Not.Contain(text));

  [Then("^every call gives what node gives$")]
  public void GivesNodes() => this.Runs([.. _scriptCalls.Select(entry => entry.Call)], [.. _scriptCalls.Select(entry => entry.Value)]);

  [Then("^every call gives what .NET gives$")]
  public void GivesDotNets() => this.Runs([.. _methodCalls.Select(entry => entry.Call)], [.. _methodCalls.Select(entry => entry.Value)]);

  [Then("^every call gives what the interpreter gives$")]
  public void GivesTheInterpreters() {
    PrototypeCall[] calls = [.. CollectionModules.MapCalls().Where(call => !IsRefused(call.Method))];
    this.Runs(calls, [.. calls.Select(call => PrototypeFixture.InterpretedOutcome(this._module!, call))]);
  }

  [Then("^it is refused with \"(.*)\"$")]
  public void Refused(string code) => Assert.That(this._problems, Has.Some.Contains(code));

  private void Runs(IReadOnlyList<PrototypeCall> calls, IReadOnlyList<string> values) {
    Assert.That(calls.Select(call => PrototypeFixture.InterpretedOutcome(this._module!, call)), Is.EqualTo(values), "the interpreter");
    new RequiresToolchainAttribute("go").Check(Environment.GetEnvironmentVariable(ToolchainLocator.RequireVariable));
    Assert.That(GoDriver.Outcomes(this._translation!.Files!, this._translation.Names!, calls), Is.EqualTo(values), "go");
  }

}
