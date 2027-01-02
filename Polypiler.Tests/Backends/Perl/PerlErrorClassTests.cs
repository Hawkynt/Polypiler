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
/// The exception classes of a module in Perl (#4096, #4558, #4258): blessed hashes that run their constructors, keep their
/// fields and have their methods, caught by every class they derive from, and the classes of the library told apart. The
/// values are .NET's, node's and kotlinc's, of the same source.
/// </summary>
[TestFixture]
public sealed class PerlErrorClassTests {

  private const string Source = """
    using System;
    public static class Errors {
      private interface ICoded { int Code(); }
      private class Low : Exception, ICoded {
        public int _code; public readonly int Kind; public int Message2;
        public Low(string text, int code) : base(text) { _code = code; Kind = code * 2; Message2 = 9; }
        public virtual int Code() { return _code + Message.Length; }
        public int Twice() { return Code() * 2; }
      }
      private sealed class High : Low {
        private int _extra;
        public High(int extra) : base("high", 40) { _extra = extra; _code = _code + 1; }
        public High() : this(5) { }
        public override int Code() { return base.Code() + _extra; }
      }
      private sealed class Plain : Exception { }
      private sealed class Range : ArgumentOutOfRangeException { public int At; public Range(int at) : base() { At = at; } }
      private sealed class Divided : DivideByZeroException { public Divided() : base("by nothing") { } }
      private sealed class Wrapped : Exception { public Wrapped(string text, Exception inner) : base(text, inner) { } }
      private static int Throw(int k) {
        switch (k) {
          case 0: throw new Low("low", 3);
          case 1: throw new High(7);
          case 2: throw new Plain();
          case 3: throw new Range(8);
          case 4: throw new Divided();
          case 5: throw new ArgumentException("argument");
          case 6: throw new ArgumentOutOfRangeException("x");
          case 7: throw new NotSupportedException("no");
          case 8: throw new OverflowException("over");
          case 9: throw new InvalidOperationException("state");
          default: return k;
        }
      }
      public static int Fields(int k) { var e = new Low("abc", k); return e.Kind * 1000 + e.Message2 * 100 + e.Code() * 10 + e.Message.Length; }
      public static int Derived(int k) { var e = new High(k); Low b = e; return b.Code() * 1000 + e.Twice() + new High().Code(); }
      public static int OfTheClass(int k) { int r = 0; for (int i = 0; i < 11; i++) { try { Throw(i); r = r * 2; } catch (Low) { r = r * 2 + 1; } catch (Exception) { r = r * 2; } } return r + k; }
      public static int OfTheDerived(int k) { int r = 0; for (int i = 0; i < 11; i++) { try { Throw(i); r = r * 2; } catch (High e) { r = r * 2 + 1 + e.Code() * 4096; } catch (Exception) { r = r * 2; } } return r + k; }
      public static int OfArguments(int k) { int r = 0; for (int i = 0; i < 11; i++) { try { Throw(i); r = r * 3; } catch (ArgumentOutOfRangeException) { r = r * 3 + 1; } catch (ArgumentException) { r = r * 3 + 2; } catch (Exception) { r = r * 3; } } return r + k; }
      public static int OfAnyArgument(int k) { int r = 0; for (int i = 0; i < 11; i++) { try { Throw(i); r = r * 2; } catch (ArgumentException) { r = r * 2 + 1; } catch (Exception) { r = r * 2; } } return r + k; }
      public static int OfArithmetic(int k) { int r = 0; for (int i = 0; i < 11; i++) { try { Throw(i); r = r * 3; } catch (DivideByZeroException) { r = r * 3 + 1; } catch (ArithmeticException) { r = r * 3 + 2; } catch (Exception) { r = r * 3; } } return r + k; }
      public static int Filtered(int k) { try { return Throw(0); } catch (Low e) when (e.Kind == k) { return 1; } catch (Low e) when (e.Kind == 6) { return 2; } }
      public static int Tested(int k) { int r = 0; for (int i = 0; i < 10; i++) { try { Throw(i); } catch (Exception e) { r = r * 2 + (e is Low ? 1 : 0); r = r * 2 + (e is ArgumentException ? 1 : 0); r = r ^ ((e is ICoded ? 1 : 0) << 25); if (e is Exception) r = r + 1; if (e as Plain != null) r = r + 5; } } return r + k; }
      public static int Cast(int k) { try { Throw(1); return 0; } catch (Exception e) { return ((Low)e).Code() * 100 + ((ICoded)e).Code() + k; } }
      public static int BadCast(int k) { try { Throw(2); return 0; } catch (Exception e) { return ((Low)e).Code() + k; } }
      public static int Inner(int k) { var e = new Wrapped("outer", new ArgumentException("in" + k)); var none = new Plain(); return e.InnerException!.Message.Length * 10 + (none.InnerException == null ? 1 : 0) + (new Exception("a", e).InnerException == e ? 2 : 0) + (new Exception("b").InnerException == null ? 4 : 0); }
      public static int Messages(int k) { return new Divided().Message.Length * 100 + new Wrapped("four", new Plain()).Message.Length + k; }
      public static int ThrownAgain(int k) { try { try { return Throw(1); } catch (Low e) { e.Message2 = k; throw; } } catch (High e) { return e.Message2 * 100 + e.Code(); } }
      private static int Step(ref int place) { place = place + 1; return place * 2; }
      public static int Referenced(int k) { try { return Throw(1); } catch (Low e) { int r = Step(ref e._code) * 100 + Step(ref e.Message2); return r * 100 + e._code + e.Message2 + k; } }
      public static int OfAList(int k) { var l = new System.Collections.Generic.List<int>(); try { return l[k]; } catch (ArgumentOutOfRangeException) { return 1; } catch (ArgumentException) { return 2; } }
      public static int OfAKey(int k) { var d = new System.Collections.Generic.Dictionary<int, int>(); d.Add(k, 1); try { d.Add(k, 2); return 0; } catch (ArgumentOutOfRangeException) { return 1; } catch (ArgumentException) { return 2; } }
      public static int OfASpan(int k) { var a = new int[2]; try { return a.AsSpan().Slice(k).Length; } catch (ArgumentOutOfRangeException) { return 1; } catch (ArgumentException) { return 2; } }
      public static int OfACopy(int k) { var a = new int[k]; var b = new int[2]; try { a.AsSpan().CopyTo(b.AsSpan()); return 0; } catch (ArgumentOutOfRangeException) { return 1; } catch (ArgumentException) { return 2; } }
    }
    """;

  private const string Script = """
    class Above extends Error { constructor(m) { super(m); this.code = 7; } }
    class Higher extends Above { constructor(m, tag) { super(m + "!"); this.tag = tag; } label() { return this.tag + this.code; } }
    class Bare extends Error { }
    /** @param {number} k @returns {number} */
    function raise(k) { if (k === 0) throw new Above("a"); if (k === 1) throw new Higher("b", "t"); if (k === 2) throw new Bare("c"); if (k === 3) throw new RangeError("d"); return k; }
    /** @returns {string} */
    export function field() { const e = new Above("b"); return e.code + ":" + e.message; }
    /** @returns {string} */
    export function below() { const e = new Higher("b", "x"); return e.code + ":" + e.message + ":" + e.tag + ":" + e.label(); }
    /** @returns {string} */
    export function caught() {
      let t = "";
      for (let i = 0; i < 5; i++)
        try { t += raise(i) + ";"; } catch (e) {
          if (e instanceof Higher) t += "H" + e.label() + e.message; else if (e instanceof Above) t += "A" + e.code + e.message; else if (e instanceof Bare) t += "B" + e.message; else t += "E" + (e instanceof Error);
        }
      return t;
    }
    """;

  private static readonly Lazy<IrModule> _module = new(() => PrototypeFixture.Import("Errors.cs", Source));

  private static readonly Lazy<GeneratedCSharp> _compiled = new(() => GeneratedCSharp.CompileSource(Source));

  private static readonly string[] _functions = [.. Regex.Matches(Source, @"public static int (\w+)\(int k\)").Select(match => match.Groups[1].Value)];

  /// <summary>Test design, happy path, equivalence, boundary and error path: every use of an exception class, in each profile and object model, as .NET has it.</summary>
  [TestCase("perl/5", PerlObjectModel.Blessed), TestCase("perl/5.8", PerlObjectModel.Blessed), TestCase("perl/5.6", PerlObjectModel.Blessed)]
  [TestCase("perl/5", PerlObjectModel.InsideOut), TestCase("perl/5.6", PerlObjectModel.InsideOut)]
  public void CSharpErrors_AreWhatDotNetMakesOfThem(string profile, PerlObjectModel model) {
    PrototypeCall[] calls = [.. _functions.Select(name => new PrototypeCall(name, [6]))];
    var expected = calls.Select(call => $"{call.Method}: {PrototypeFixture.InvokedOutcome(_compiled.Value.Method(call.Method), call)}");
    var names = PerlEmitter.FunctionNames(_module.Value);
    var output = Run(_module.Value, string.Concat(calls.Select(call => $$"""
      { my $r = eval { Errors::{{names[call.Method]}}(6) }; my $e = $@ =~ /^(\w+): / ? "trap $1" : $@; print "{{call.Method}}: ", $e || $r, "\n"; }

      """)), PerlProfile.Parse(profile) with { ObjectModel = model });
    Assert.That(output.TrimEnd('\n').Split('\n').Select(line => line.Replace("trap InvalidCast", PrototypeFixture.Trap(IrTrap.InvalidCast), StringComparison.Ordinal)), Is.EqualTo(expected));
  }

  /// <summary>Test design, equivalence: under Moose an exception class is a blessed hash as well, which answers the roles it has.</summary>
  [Test]
  public void AnErrorUnderMoose_IsABlessedHashWithItsRoles() {
    var text = Emit(_module.Value, PerlProfile.Default with { ObjectModel = PerlObjectModel.Moose });
    Assert.Multiple(() => {
      Assert.That(text, Does.Contain("package Errors::High;\n    use strict;\n    use warnings;\n    our @ISA = ('Errors::Low');"));
      Assert.That(text, Does.Contain("sub does { return scalar grep { $_[1] eq $_ } ('Errors::ICoded'); }"));
      Assert.That(text, Does.Not.Contain("use Moose;"));
    });
  }

  /// <summary>Test design, happy path and equivalence: the error classes of a script, made, read, thrown and told apart, as node does.</summary>
  [Test, Category("EndToEnd")]
  public void JavaScriptErrors_AreWhatNodeMakesOfThem() {
    var names = Regex.Matches(Script, @"export function (\w+)").Select(match => match.Groups[1].Value).ToList();
    InDirectory(directory => {
      File.WriteAllText(Path.Combine(directory, "oracle.mjs"), "import * as m from './m.mjs';\n" + string.Concat(names.Select(name => $"console.log(m.{name}());\n")));
      Assert.That(Translated(directory, "m.mjs", Script, "javascript", names), Is.EqualTo(Output("node", directory, "oracle.mjs")));
    });
  }

  /// <summary>Test design, happy path and equivalence: kotlinc 2.4.21's values of the two Kotlin issues.</summary>
  [Test]
  public void KotlinErrors_AreWhatKotlincMakesOfThem() => InDirectory(directory => Assert.That(Translated(directory, "E.kt", """
    class Er(val a: Int) : Exception("z") { fun n() = a }
    open class Base(val a: Int) : Exception("b") { open fun n() = a }
    class Below(val b: Int) : Base(b + 1) { override fun n() = super.n() * 10 + b }
    fun g(n: Int): Int { if (n <= 0) throw IllegalArgumentException("low"); return n }
    fun made(): String = "${Er(1).n()}"
    fun caught(): String { try { throw Below(4) } catch (e: Base) { return "${e.n()} ${e.a} ${e.message}" } }
    fun argument(): String { val e = try { g(-1) } catch (x: IllegalArgumentException) { -7 }; return "$e" }
    fun required(): String = try { require(g(1) == 2); "no" } catch (x: IllegalArgumentException) { "yes" }
    fun outside(): String = try { try { "${listOf(1)[g(3)]}" } catch (x: IllegalArgumentException) { "argument" } } catch (x: IndexOutOfBoundsException) { "index" }
    """, "kotlin", ["made", "caught", "argument", "required", "outside"]), Is.EqualTo("1\n54 5 b\n-7\nyes\nindex\n")));

  private static string Translated(string directory, string name, string source, string language, System.Collections.Generic.IEnumerable<string> functions) {
    File.WriteAllText(Path.Combine(directory, name), source);
    using var written = new StringWriter();
    Assert.That(Program.Run(["translate", Path.Combine(directory, name), "--from", language, "--to", "perl", "--output", directory], written, written), Is.Zero, written.ToString());
    var file = Directory.EnumerateFiles(directory, "*.pm", SearchOption.AllDirectories).Single();
    var package = Regex.Match(File.ReadAllText(file), @"^package ([\w:]+);", RegexOptions.Multiline).Groups[1].Value;
    File.WriteAllText(Path.Combine(directory, "run.pl"), $"use strict; use warnings;\nrequire '{file.Replace('\\', '/')}';\n" + string.Concat(functions.Select(function => $"print {package}::{function}(), \"\\n\";\n")));
    return Output(PerlTool.Executable, directory, "run.pl");
  }

  private static string Run(IrModule module, string script, PerlProfile profile) {
    Assert.That(IrVerifier.Verify(module), Is.Empty);
    var lowered = PerlEmitter.Legalize(module, () => PrecomputedImplementations.Module, profile, FloatMode.Accurate);
    Assert.That(Problems(lowered, profile), Is.Empty);
    var file = PerlEmitter.Emit(lowered, profile)[0];
    var output = "";
    InDirectory(directory => {
      var path = Path.Combine(directory, file.Path);
      Directory.CreateDirectory(Path.GetDirectoryName(path)!);
      File.WriteAllText(path, file.Content);
      File.WriteAllText(Path.Combine(directory, "run.pl"), $"use strict; use warnings;\nrequire './{file.Path}';\n{script}\n");
      output = Output(PerlTool.Executable, directory, "run.pl");
    });
    return output;
  }

  private static void InDirectory(Action<string> action) {
    var directory = Directory.CreateTempSubdirectory("polypiler-perl-errors-").FullName;
    try {
      action(directory);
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
