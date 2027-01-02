using System;
using System.Diagnostics;
using System.IO;
using System.Linq;
using System.Text.RegularExpressions;
using NUnit.Framework;
using Polypiler.Backends.Testing;
using Polypiler.Cli;
using Polypiler.Core.Backends.Perl;
using Polypiler.Core.IR;
using Polypiler.Prototype.Testing;
using static Polypiler.Tests.Backends.Perl.PerlIr;

namespace Polypiler.Tests.Backends.Perl;

/// <summary>
/// The order of maps and sets in Perl (#4430, #4271, #3298): a hash the module walks has a record of its keys by slot, so that
/// a loop gives .NET's order of a <c>Dictionary</c> and ECMAScript's of a <c>Map</c>, and the keys as they were put in. The
/// values are .NET's and node's, of the same source.
/// </summary>
[TestFixture]
public sealed class PerlKeyedOrderTests {

  private const string Source = """
    using System;
    using System.Collections.Generic;
    public static class Order {
      private sealed class Node { public int N; public Node(int n) { N = n; } }
      private static Dictionary<int, int> _shared = new Dictionary<int, int>();
      private static void Grow(int k) { _shared[k] = k; }
      private static int Walked(Dictionary<int, int> d) { int r = 7; foreach (var e in d) r = r * 31 + e.Key * 3 + e.Value; return r; }
      private static int Listed(HashSet<int> s) { int r = 7; foreach (var x in s) r = r * 31 + x; return r; }
      public static int Inserted(int k) { var s = new HashSet<int>(); s.Add(10); s.Add(9); s.Add(k); s.Add(10); return Listed(s); }
      public static int SlotsUsedAgain(int k) { var s = new HashSet<int>(); s.Add(1); s.Add(2); s.Add(3); s.Remove(1); s.Remove(3); s.Add(4); s.Add(5); s.Add(k); return Listed(s); }
      public static int Cleared(int k) { var s = new HashSet<int>(); s.Add(30); s.Add(4); s.Remove(30); s.Clear(); s.Add(k); s.Add(3); s.Add(20); return Listed(s) + s.Count; }
      public static int Empty(int k) { return Listed(new HashSet<int>()) + k; }
      public static int Entries(int k) { var d = new Dictionary<int, int>(); d[k] = 5; d[100] = 6; d[20] = 7; d[k] = 8; d.Remove(100); d[3] = 1; return Walked(d); }
      public static int KeysAndValues(int k) { var d = new Dictionary<int, int>(); d.Add(k, 5); d.Add(2, 6); d.TryAdd(2, 9); d.TryAdd(1, 7); int r = 0; foreach (var x in d.Keys) r = r * 10 + x % 10; foreach (var v in d.Values) r = r * 10 + v; return r; }
      public static int KeysAreNumbers(int k) { var s = new HashSet<int>(); s.Add(k); s.Add(12); int r = 0; foreach (var x in s) r = (r ^ x) | (x & 9); return r; }
      public static int RemovedWhileWalked(int k) { var s = new HashSet<int>(); for (int i = 0; i < 6; i++) s.Add(i * 7 % 11); int r = 0; foreach (var x in s) { r = r * 10 + x; s.Remove(x); s.Remove(k); } return r * 10 + s.Count; }
      public static int AddedWhileWalked(int k) { var s = new HashSet<int>(); s.Add(1); s.Add(2); int r = 0; foreach (var x in s) { r += x; if (x == 2) s.Add(k); } return r; }
      public static int AddedByACall(int k) { _shared = new Dictionary<int, int>(); _shared[1] = 2; int r = 0; foreach (var e in _shared) { r += e.Value; Grow(k); } return r; }
      public static int LeftAfterAnInsertion(int k) { var s = new HashSet<int>(); s.Add(1); s.Add(2); int r = 0; foreach (var x in s) { s.Add(k); r = x; break; } return r * 10 + s.Count; }
      public static int Duplicate(int k) { var d = new Dictionary<int, int>(); d.Add(k, 1); d.Add(k, 2); return Walked(d); }
      public static int Missing(int k) { var d = new Dictionary<int, int>(); d.Add(k, 1); return d[k + 1] + Walked(d); }
      public static int Reals(int k) { var s = new HashSet<double>(); s.Add(0.1 + 0.2); s.Add(0.3); s.Add(double.NaN); s.Add(-double.NaN); s.Add(0.0); s.Add(-0.0); s.Add(1e300 * k); double r = 0; foreach (var x in s) r = r * 3 + (!double.IsNaN(x) && x < 1e9 ? Math.Round(x * 10) : 1); return (int)r * 10 + s.Count; }
      public static int RealsNotWalked(int k) { var d = new Dictionary<double, int>(); d[0.1 + 0.2] = k; d[0.3] = 5; d[double.NaN] = 6; d[-0.0] = 7; return d[0.1 + 0.2] * 1000 + d[double.NaN] * 100 + d[0.0] * 10 + d.Count; }
      public static int Truths(int k) { var s = new HashSet<bool>(); s.Add(k > 5); s.Add(k > 0); s.Add(k != 1); int r = 0; foreach (var b in s) r = r * 2 + (b ? 1 : 0); return r * 10 + s.Count + (s.Contains(k == 9) ? 100 : 0); }
      public static int Objects(int k) { var d = new Dictionary<Node, int>(); var a = new Node(k); d[a] = 1; for (int i = 0; i < 20; i++) d[new Node(i)] = i; int r = 0; foreach (var e in d) r = r * 3 + e.Key.N + e.Value; return r + d[a] + d.Count; }
      public static int ObjectsNotWalked(int k) { var s = new HashSet<Node>(); for (int i = 0; i < 50; i++) s.Add(new Node(i + k)); return s.Count; }
      public static int Nested(int k) { var d = new Dictionary<int, HashSet<int>>(); d[9] = new HashSet<int>(); d[k] = new HashSet<int>(); d[9].Add(8); d[9].Add(3); int r = 0; foreach (var e in d) { r = r * 10 + e.Key; foreach (var x in e.Value) { if (x == 3) continue; r = r * 10 + x; } } return r; }
    }
    """;

  private const string Script = """
    function walked(m) { let t = ""; for (const [k, v] of m) t += k + "=" + v + ";"; return t; }
    function listed(s) { let t = ""; for (const x of s) t += x + ";"; return t; }
    export function inserted() { const m = new Map(); m.set("z", 1); m.set("b", 2); m.set("a", 3); m.set("z", 4); return walked(m); }
    export function removed() { const m = new Map(); m.set("z", 1); m.set("b", 2); m.delete("z"); m.set("c", 3); m.set("z", 5); return walked(m); }
    export function keyOrder() { const m = new Map(); m.set("10", 1); m.set("9", 2); let t = ""; for (const k of m.keys()) t += k + ","; for (const v of m.values()) t += v + ","; return t; }
    export function numbers() { const s = new Set(); s.add(10); s.add(9); s.add(0.5); s.add(-0); s.add(NaN); s.add(NaN); s.add(9); return listed(s) + s.size; }
    export function addedWhileWalked() { const s = new Set(); s.add(1); let t = ""; for (const x of s) { t += x + ","; if (x < 5) s.add(x + 2); } return t; }
    export function removedWhileWalked() { const s = new Set(); for (let i = 0; i < 6; i++) s.add(i * 7 % 11); let t = ""; for (const x of s) { t += x + ","; s.delete(x + 3); } return t; }
    export function clearedWhileWalked() { const s = new Set(); s.add(1); s.add(2); let t = ""; for (const x of s) { t += x + ","; if (x === 1) { s.clear(); s.add(7); s.add(8); } } return t; }
    export function assigned() { const s = new Set(); s.add(3); s.add(1); let t = ""; for (let x of s) { x = x + 1; t += x + ","; } for (const x of s) t += x + ","; return t; }
    """;

  private static readonly Lazy<IrModule> _module = new(() => PrototypeFixture.Import("Order.cs", Source));

  private static readonly Lazy<GeneratedCSharp> _compiled = new(() => GeneratedCSharp.CompileSource(Source));

  private static readonly string[] _functions = [.. Regex.Matches(Source, @"public static int (\w+)\(int k\)").Select(match => match.Groups[1].Value)];

  private static readonly PrototypeCall[] _calls = [.. _functions.Select(name => new PrototypeCall(name, [6]))];

  /// <summary>What .NET gives, computed once: the functions share a static field, which the profiles' tests, run side by side, would write at the same time.</summary>
  private static readonly Lazy<string[]> _expected = new(() => [.. _calls.Select(call => $"{call.Method}: {PrototypeFixture.InvokedOutcome(_compiled.Value.Method(call.Method), call)}")]);

  /// <summary>Test design, happy path, equivalence, boundary and error path: every walk and every kind of key, in each profile, as .NET has them.</summary>
  [TestCase("perl/5"), TestCase("perl/5.8"), TestCase("perl/5.6")]
  public void CSharpCollections_AreWalkedAsDotNetWalksThem(string profile) {
    var names = PerlEmitter.FunctionNames(_module.Value);
    var output = Run(_module.Value, string.Concat(_calls.Select(call => $$"""
      { my $r = eval { Order::{{names[call.Method]}}(6) }; my $e = $@ =~ /^(\w+): / ? "trap $1" : $@; print "{{call.Method}}: ", $e || $r, "\n"; }

      """)), Parsed(profile));
    Assert.That(output.TrimEnd('\n').Split('\n').Select(Trapped), Is.EqualTo(_expected.Value));
  }

  private static string Trapped(string line) => line
    .Replace("trap InvalidOperation", PrototypeFixture.Trap(IrTrap.CollectionModified), StringComparison.Ordinal)
    .Replace("trap KeyNotFound", PrototypeFixture.Trap(IrTrap.KeyNotFound), StringComparison.Ordinal)
    .Replace("trap ContractViolation", PrototypeFixture.Trap(IrTrap.DuplicateKey), StringComparison.Ordinal);

  private static PerlProfile Parsed(string profile) => PerlProfile.Parse(profile);

  /// <summary>Test design, happy path and boundary: the maps and the sets of a script, changed before and while they are walked, as node walks them.</summary>
  [Test, Category("EndToEnd")]
  public void JavaScriptCollections_AreWalkedAsNodeWalksThem() {
    var directory = Directory.CreateTempSubdirectory("polypiler-perl-keyed-").FullName;
    try {
      File.WriteAllText(Path.Combine(directory, "m.mjs"), Script);
      var names = Regex.Matches(Script, @"export function (\w+)").Select(match => match.Groups[1].Value).ToList();
      File.WriteAllText(Path.Combine(directory, "oracle.mjs"), "import * as m from './m.mjs';\n" + string.Concat(names.Select(name => $"console.log('{name}', m.{name}());\n")));
      using var written = new StringWriter();
      Assert.That(Program.Run(["translate", Path.Combine(directory, "m.mjs"), "--from", "javascript", "--to", "perl", "--output", directory], written, written), Is.Zero, written.ToString());
      var file = Directory.EnumerateFiles(directory, "*.pm", SearchOption.AllDirectories).Single();
      var package = Regex.Match(File.ReadAllText(file), @"^package ([\w:]+);", RegexOptions.Multiline).Groups[1].Value;
      File.WriteAllText(Path.Combine(directory, "run.pl"), $"use strict; use warnings;\nrequire '{file.Replace('\\', '/')}';\n"
        + string.Concat(names.Select(name => $"print '{name} ', {package}::{Regex.Replace(name, "[A-Z]", match => "_" + match.Value.ToLowerInvariant())}(), \"\\n\";\n")));
      Assert.That(Output(PerlTool.Executable, directory, "run.pl"), Is.EqualTo(Output("node", directory, "oracle.mjs")));
    } finally {
      Directory.Delete(directory, true);
    }
  }

  private static string Emitted(string members) => Emit(PrototypeFixture.Import("Order.cs", $"using System;\nusing System.Collections.Generic;\npublic static class Order {{ {members} }}"));

  /// <summary>Test design, boundary: a map nothing walks is a hash alone, also beside one of another type that is walked.</summary>
  [Test]
  public void AMapNothingWalks_IsAHashAlone() {
    var text = Emitted("public static int F(int k) { var d = new Dictionary<int, int>(); d[k] = 1; d.Remove(3); d.Clear(); var s = new HashSet<string>(); s.Add(\"a\"); int n = 0; foreach (var x in s) n += x.Length; return d.Count + n; }");
    Assert.Multiple(() => {
      Assert.That(text, Does.Match(@"my \$d_?\w* = \{\};"));
      Assert.That(text, Does.Match(@"my \$s_?\w* = _ply_keyed\(\{\}\);"));
    });
    Assert.That(Emitted("public static int F(int k) { var d = new Dictionary<int, int>(); d[k] = 1; return d[k]; }"), Does.Not.Contain("Ply::Keyed"));
  }

  /// <summary>Test design, boundary: a walk whose body changes nothing is a loop over the keys themselves, without a copy or a test.</summary>
  [Test]
  public void AWalkThatChangesNothing_IsALoopOverTheKeys() {
    var text = Emitted("public static int F(int k) { var s = new HashSet<int>(); s.Add(k); int n = 0; foreach (var x in s) n += x; return n; }");
    Assert.Multiple(() => {
      Assert.That(text, Does.Match(@"for my \$x\w* \(@\{\$_order\d+->\[0\]\}\) \{\n\s+\$n"));
      Assert.That(text, Does.Not.Contain("'SCALAR'"));
    });
  }

  /// <summary>Test design, equivalence: a hash the caller made is walked in the order of its sorted keys, and one the caller changed beside its record still has every key.</summary>
  [Test]
  public void AHashOfTheCaller_IsWalkedWithEveryKey() {
    var module = PrototypeFixture.Import("Order.cs", """
      using System.Collections.Generic;
      public static class Order {
        public static Dictionary<string, int> Make() { var d = new Dictionary<string, int>(); d["z"] = 1; d["b"] = 2; return d; }
        public static int Walk(Dictionary<string, int> d) { int r = 0; foreach (var e in d) r = r * 10 + e.Value; return r; }
        public static void Drop(Dictionary<string, int> d, string k) { d.Remove(k); }
      }
      """);
    Assert.That(Run(module, """
      print Order::walk({ b => 2, a => 1, c => 3 }), "\n";
      my $map = Order::make();
      print Order::walk($map), ' ', join(',', sort keys %$map), "\n";
      $map->{x} = 4; $map->{a} = 3;
      print Order::walk($map), "\n";
      delete $map->{z};
      Order::drop($map, 'b');
      print Order::walk($map), "\n";
      undef $map;
      print scalar(keys %{$Ply::Keyed::{order}}), "\n";
      """), Is.EqualTo("123\n12 b,z\n1234\n34\n0\n"));
  }

  /// <summary>Test design, error path: a library exception is a text in perl, which does not tell one key from another.</summary>
  [Test]
  public void AnExceptionAsAKey_IsRefusedByName() {
    var key = IrType.Object(IrExceptionClass.Exception);
    var type = IrType.Set(key, MapOrder.Insertion);
    var (set, value) = (L("set", type), L("value", key));
    var module = new IrModule("M", [
      Function("Has", IrType.Bool, [set, value], new IrReturn(new IrCollection(IrCollectionOp.SetContains, IrType.Bool, [R(set), R(value)]))),
      Function("Walk", IrType.Void, [set], new IrForEachCollection(R(set), EnumerationMode.Checked, L("each", key), null, Block()))
    ]);

    Assert.That(Problems(module), Has.Exactly(1).Contains($"SetContains with a key of {key}").And.Exactly(1).Contains($"a loop over keys of {key}"));
  }

  private static string Run(IrModule module, string script, PerlProfile? profile = null) {
    Assert.That(IrVerifier.Verify(module), Is.Empty);
    var lowered = PerlEmitter.Legalize(module, () => PrecomputedImplementations.Module, profile ?? PerlProfile.Default, FloatMode.Accurate);
    Assert.That(Problems(lowered, profile), Is.Empty);
    var file = PerlEmitter.Emit(lowered, profile)[0];
    var directory = Directory.CreateTempSubdirectory("polypiler-perl-keyed-").FullName;
    try {
      var path = Path.Combine(directory, file.Path);
      Directory.CreateDirectory(Path.GetDirectoryName(path)!);
      File.WriteAllText(path, file.Content);
      File.WriteAllText(Path.Combine(directory, "run.pl"), $"use strict; use warnings;\nrequire './{file.Path}';\n{script}\n");
      return Output(PerlTool.Executable, directory, "run.pl");
    } finally {
      Directory.Delete(directory, true);
    }
  }

  /// <summary>What a program prints; a warning or a failure of it fails the test.</summary>
  private static string Output(string program, string directory, string script) {
    var start = new ProcessStartInfo(program) { WorkingDirectory = directory, RedirectStandardOutput = true, RedirectStandardError = true, UseShellExecute = false };
    start.ArgumentList.Add(script);
    using var process = Process.Start(start)!;
    var error = process.StandardError.ReadToEndAsync();
    var output = process.StandardOutput.ReadToEnd().Replace("\r\n", "\n", StringComparison.Ordinal);
    process.WaitForExit();
    Assert.That((process.ExitCode, error.Result), Is.EqualTo((0, "")));
    return output;
  }

}
