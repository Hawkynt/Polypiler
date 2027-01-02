using System;
using System.Globalization;
using System.Linq;
using NUnit.Framework;
using Polypiler.Core.Backends.Cpp;
using Polypiler.Core.Frontends.JavaScript;
using Polypiler.Core.IR;
using static Polypiler.Tests.Backends.Cpp.CppTestHarness;

namespace Polypiler.Tests.Backends.Cpp;

/// <summary>
/// What a function with a list operation, or a method others stand below, may replace (#3751): the elements of the
/// containers it changes and what everything it runs writes, not every place of the module.
/// </summary>
[TestFixture]
public sealed class CppListCallTests {

  /// <summary>Methods that change a list while they read what they were passed; some let it go.</summary>
  private const string Script = """
    export class Box {
      /** @param {int32} start */
      constructor(start) {
        /** @type {int32[][]} */ this.rows = [[start, 2], [3, 4]];
        /** @type {int32[]} */ this.key = [start, 6];
        /** @type {string[]} */ this.names = ['a name longer than the buffer of a string'];
        /** @type {int32[]} */ this.log = [];
      }
      /** @param {int32[]} seen @returns {int32} */
      mix(seen) { const out = []; for (let i = 0; i < 2; i++) out.push(seen[i] + i); this.log.push(out[0]); return out[0] * 10 + out[1]; }
      /** @param {int32[]} seen @returns {int32} */
      shrink(seen) { this.rows.pop(); this.rows.pop(); this.rows.push([9, 9]); return seen[0] * 10 + seen[1]; }
      /** @param {int32[]} seen @returns {int32} */
      through(seen) { this.log.push(1); return this.shrink(seen); }
      /** @param {int32[]} seen @returns {int32} */
      rekey(seen) { this.log.push(1); this.key = [8, 8]; return seen[0] * 10 + seen[1]; }
      /** @param {string} seen @returns {int32} */
      grow(seen) { for (let i = 0; i < 40; i++) this.names.push('more'); return seen.length; }
      /** @param {int32[]} seen @returns {int32} */
      turn(seen) { this.log.push(2); return seen[0]; }
      /** @param {int32[]} seen @returns {int32} */
      peek(seen) { this.log.push(3); return seen[1]; }
      renew() { this.key = [7, 7]; this.rows[1] = [5, 5]; }
      /** @returns {int32} */
      mixed() { return this.mix(this.key); }
      /** @returns {int32} */
      shrunk() { return this.shrink(this.rows[0]); }
      /** @returns {int32} */
      handed() { return this.through(this.rows[1]); }
      /** @returns {int32} */
      rekeyed() { return this.rekey(this.key) + this.key[0]; }
      /** @returns {int32} */
      grown() { return this.grow(this.names[0]); }
      /** @returns {int32} */
      turned() { return this.turn(this.key) * 10 + this.key[0]; }
      /** @returns {int32} */
      peeked() { return this.peek(this.key) * 10 + this.log.length; }
    }
    export class Late extends Box {
      constructor() { super(4); }
      /** @param {int32[]} seen @returns {int32} */
      turn(seen) { this.log.push(2); this.key = [1, 1]; return seen[0]; }
      /** @param {int32[]} seen @returns {int32} */
      peek(seen) { this.log.push(3); this.log.push(4); return seen[0]; }
    }
    /** @returns {Box} */
    function made() { const box = new Box(5); box.renew(); return box; }
    /** @returns {int32} */
    export function mixed() { return made().mixed(); }
    /** @returns {int32} */
    export function shrunk() { return made().shrunk(); }
    /** @returns {int32} */
    export function handed() { return made().handed(); }
    /** @returns {int32} */
    export function rekeyed() { return made().rekeyed(); }
    /** @returns {int32} */
    export function grown() { return made().grown(); }
    /** @returns {int32} */
    export function turned() { return made().turned() * 1000 + new Late().turned(); }
    /** @returns {int32} */
    export function peeked() { return made().peeked() * 1000 + new Late().peeked(); }
    """;

  private static readonly string[] _names = ["mixed", "shrunk", "handed", "rekeyed", "grown", "turned", "peeked"];

  /// <summary>What node v22 gives for each of <see cref="_names"/>.</summary>
  private static readonly int[] _expected = [78, 52, 55, 85, 41, 77041, 71042];

  private static IrModule Import() {
    var result = JavaScriptFrontend.Import("snippet.js", Script);
    Assert.That(result.Diagnostics.Where(problem => problem.Severity == Polypiler.Core.DiagnosticSeverity.Error), Is.Empty);
    return result.Module!;
  }

  /// <summary>Test design 2 to 6: each function gives what node gives.</summary>
  [Test, Category("Slow")]
  public void AParameter_KeepsWhatItWasPassedWhileListsChange() {
    var module = Import();
    Assert.That(_names.Select(name => Convert.ToInt32(Eval(module, module.Functions.Single(function => function.IsPublic && function.Name.Split('.')[^1] == name).Name), CultureInfo.InvariantCulture)), Is.EqualTo(_expected));
    CompileAndRunAllStandards(module, $$"""
      #include "snippet.hpp"
      #include <iostream>
      int main() { std::cout << {{string.Join(" << ' ' << ", _names.Select(name => $"snippet::{name}()"))}}; }
      """, output => Assert.That(output, Is.EqualTo(string.Join(' ', _expected))));
  }

  // Test design 1: the lists the method changes hold no such array.
  [TestCase("double Box::mix(const std::vector<std::int32_t>& seen) {")]
  // Test design 2 and 3: the method, or one it calls, takes the array out of its list, or replaces the field.
  [TestCase("double Box::shrink(std::shared_ptr<std::vector<std::int32_t>> seen) {")]
  [TestCase("double Box::through(std::shared_ptr<std::vector<std::int32_t>> seen) {")]
  [TestCase("double Box::rekey(std::shared_ptr<std::vector<std::int32_t>> seen) {")]
  // Test design 4: a list that grows moves its elements.
  [TestCase("std::int32_t Box::grow(std::string seen) {")]
  // Test design 5 and 6: a method below replaces the field, or none does.
  [TestCase("std::int32_t Box::turn(std::shared_ptr<std::vector<std::int32_t>> seen) {")]
  [TestCase("std::int32_t Late::turn(std::shared_ptr<std::vector<std::int32_t>> seen) {")]
  [TestCase("std::int32_t Box::peek(const std::vector<std::int32_t>& seen) {")]
  [TestCase("std::int32_t Late::peek(const std::vector<std::int32_t>& seen) {")]
  public void AParameter_IsACopyOnlyWhereAListOrAFieldLetsItGo(string definition)
    => Assert.That(CppEmitter.Emit(Legalize(Import(), CppProfile.Cpp20), CppProfile.Cpp20).Single(file => file.Path.EndsWith(".cpp", StringComparison.Ordinal)).Content, Does.Contain(definition));

  /// <summary>Test design 10: a place under another name - the function writes through a reference to it, or the argument is a reference to an element of the list that changes.</summary>
  [TestCase("private static string _g = \"g\"; static int Use(string seen, List<int> l, ref string to) { l.Add(1); to = \"x\"; return seen.Length; } public static int F(List<int> l) => Use(_g, l, ref _g);", true, TestName = "written through a reference")]
  [TestCase("private static string _g = \"g\"; private static int _n; static int Use(string seen, List<int> l, ref int to) { l.Add(1); to = 2; return seen.Length; } public static int F(List<int> l) { _g = l.Count > 1 ? \"a\" : \"b\"; return Use(_g, l, ref _n); }", false, TestName = "a reference to another type")]
  [TestCase("static int Use(string seen, List<string> l) { l.Add(seen); return seen.Length; } static int Through(ref string r, List<string> l) => Use(r, l); public static int F(string[] a, List<string> l) => Through(ref a[0], l);", true, TestName = "a reference to what may be an element")]
  [TestCase("static int Use(string seen, List<int> l) { l.Add(1); return seen.Length; } static int Through(ref string r, List<int> l) => Use(r, l); public static int F(string[] a, List<int> l) => Through(ref a[0], l);", false, TestName = "a reference no element of the list is")]
  [TestCase("private static string _g = \"g\"; static int Use(string seen, List<int> l) { l.Add(1); _g = \"x\"; return seen.Length; } static int Through(ref string r, List<int> l) => Use(r, l); public static int F(List<int> l) => Through(ref _g, l);", true, TestName = "a reference to what may be a global")]
  public void AParameter_IsACopyWhereItsPlaceIsWrittenUnderAnotherName(string members, bool isCopied) {
    var module = Legalize(ImportCSharp("using System; using System.Collections.Generic; public static class C { " + members + " }"), CppProfile.Cpp20);
    Assert.That(CppEmitter.Emit(module, CppProfile.Cpp20).Single(file => file.Path.EndsWith(".cpp", StringComparison.Ordinal)).Content, Does.Contain(isCopied ? "use(std::string seen, " : "use(const std::string& seen, "));
  }

  private static string[]? Writes(IrModule module, string called, params (string First, string Second)[] slots)
    => new CppCallEffects(module, IrEffectQuery.Of(module), module.Functions.ToDictionary(function => function.Name), slots).Writes(called)?
      .Select(place => $"{place.Kind} {place.Name}").Order(StringComparer.Ordinal).ToArray();

  private static string[]? Writes(string members) {
    var module = ImportCSharp("using System; using System.Collections.Generic; public struct Pair { public int A; public int B; } public class Cell { public int Size; public Pair Both; } "
      + "public static class C { private static int _count; public static int One() => 1; " + members + " }");
    return Writes(module, module.Functions.Single(function => function.Name.EndsWith("F", StringComparison.Ordinal)).Name);
  }

  /// <summary>Test design 7: what each kind of write names.</summary>
  [TestCase("public static void F(List<int> a) { a.Add(1); }", new[] { "Elements i32" }, TestName = "a list that grows")]
  [TestCase("public static void F(int[] a) { Array.Fill(a, 1); Array.Clear(a); }", new[] { "Elements i32" }, TestName = "an array that is filled")]
  [TestCase("public static void F(Dictionary<int, string> a) { a[1] = \"x\"; }", new[] { "Elements str" }, TestName = "a map")]
  [TestCase("public static int F(List<int> a, Dictionary<int, string> b) => a.Count + a[0] + b.Count + (b.ContainsKey(1) ? 1 : 0) + (a.Contains(2) ? 1 : 0);", new string[0], TestName = "nothing where lists are only read")]
  [TestCase("public static int F(List<int> a) { _count = a[0]; return _count; }", new[] { "Global _count" }, TestName = "a global")]
  [TestCase("public static void F(List<int> a, Cell b) { b.Both.B = a[0]; ++b.Size; }", new[] { "Field Both", "Field Size" }, TestName = "a field of a struct in an object, a step")]
  [TestCase("public static int F(List<int> a) { Pair p; p.A = a[0]; p.B = 1; return p.A + p.B; }", new string[0], TestName = "nothing for a struct of its own")]
  [TestCase("public static void F(List<int> a, string[] b) { b[a[0]] = \"x\"; }", new[] { "Elements str" }, TestName = "an array")]
  [TestCase("static void Put(ref int x) { x = 2; } public static void F(List<int> a, int[] b, Cell c) { Put(ref b[a[0]]); Put(ref c.Size); Put(ref _count); }", new[] { "Elements i32", "Field Size", "Global _count" }, TestName = "what a reference is bound to")]
  [TestCase("public static void F(List<int> a, ref string b) { b = a.Count > 1 ? \"x\" : \"y\"; }", new[] { "Referent b" }, TestName = "its own parameter by reference")]
  [TestCase("public static int F(List<int> a, in int b) => a[0] + b;", new string[0], TestName = "nothing for a parameter passed in")]
  [TestCase("static void G(List<string> c, int n) { c.Add(\"x\"); if (n > 0) F(c, n - 1); } public static void F(List<string> c, int n) { G(c, n); }", new[] { "Elements str" }, TestName = "what functions that call each other write")]
  public void ACall_WritesWhatItsStatementsName(string members, string[] writes) => Assert.That(Writes(members), Is.EqualTo(writes));

  /// <summary>A line of a number writes no place, and a field of a struct is part of the global it is in.</summary>
  [Test]
  public void ACall_WritesTheGlobalAStructIsIn() {
    var pair = new IrStructType("Pair", [new IrField("A", IrType.I32, false)]);
    var global = new IrGlobal("pair", IrType.Struct(pair), new IrStructDefault(IrType.Struct(pair)));
    var module = new IrModule("M", [Function("Called", IrType.Void, [], new IrWriteLine(I(1)), new IrFieldStore(new IrGlobalRef(global), pair.Fields[0], I(1)))]) { Types = [pair], Globals = [global] };
    Assert.That(Writes(module, "Called"), Is.EqualTo(new[] { "Global pair" }));
  }

  /// <summary>Test design 8: what nobody can look through writes every place.</summary>
  [TestCase("public static void F(List<int> a, Action b) { a.Add(1); b(); }", TestName = "a function value")]
  [TestCase("public static int F(List<int> a) { var b = new int[4]; b.AsSpan(1).Fill(a[0]); return b[1]; }", TestName = "a span")]
  [TestCase("public static IEnumerable<int> F(List<int> a) { a.Add(1); yield return 1; }", TestName = "a sequence")]
  [TestCase("static int G(IEnumerable<int> a) { var s = 0; foreach (var x in a) s += x; return s; } public static int F(IEnumerable<int> a) => G(a);", TestName = "a sequence of the caller")]
  public void ACall_WritesEveryPlaceWhereItRunsWhatIsNotKnown(string members) => Assert.That(Writes(members), Is.Null);

  [TestCase("Text", TestName = "a line of an object")]
  [TestCase("Gone", TestName = "a function the module does not have")]
  [TestCase("Async", TestName = "an asynchronous function")]
  public void ACall_WritesEveryPlaceWhereItsCodeIsElsewhere(string what) {
    var value = L("value", IrType.Array(IrType.I32));
    var called = what switch {
      "Text" => Function("Called", IrType.Void, [value], new IrWriteLine(R(value))),
      "Gone" => Function("Called", IrType.Void, [], new IrExprStmt(new IrCall("Missing", IrType.I32, []))),
      _ => Function("Called", IrType.Async(IrType.I32), [], new IrReturn(I(1)))
    };
    Assert.That(Writes(new IrModule("M", [called]), "Called"), Is.Null);
  }

  /// <summary>Test design 9: every method of the slot counts, and one that takes references under other names is not looked through.</summary>
  [TestCase(IrLocalMode.Value, new[] { "Global first", "Global second" })]
  [TestCase(IrLocalMode.Ref, null)]
  public void ACallOfASlot_WritesWhatEveryMethodOfItWrites(IrLocalMode mode, string[]? writes) {
    var (first, second) = (new IrGlobal("first", IrType.I32, I(0)), new IrGlobal("second", IrType.I32, I(0)));
    var parameter = new IrLocal("x", IrType.I32) { Mode = mode };
    var module = new IrModule("M", [
      Function("Upper", IrType.Void, [parameter], new IrGlobalAssign(first, I(1))),
      Function("Lower", IrType.Void, [parameter], new IrGlobalAssign(second, I(1))),
      Function("Other", IrType.Void, [parameter], new IrGlobalAssign(second, I(1)))
    ]) { Globals = [first, second] };
    // The slot itself is a method of an interface, which has no body.
    Assert.That(Writes(module, "Slot", ("Slot", "Upper"), ("Upper", "Lower")), Is.EqualTo(writes));
  }

}
