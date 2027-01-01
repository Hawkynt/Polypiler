using System;
using System.Collections.Generic;
using System.Globalization;
using System.Linq;
using System.Text.RegularExpressions;
using NUnit.Framework;
using Polypiler.Core.Backends.Cpp;
using static Polypiler.Tests.Backends.Cpp.CppFrameArrayTests;

namespace Polypiler.Tests.Backends.Cpp;

/// <summary>
/// A member of a cast object is read through a reference (#4655). Every function gives the values and the traps of the
/// interpreter; the address sanitizer sees an object that is let go while its member is read.
/// </summary>
[TestFixture]
public sealed class CppObjectCastTests {

  private const string Types = """
    using System;
    public interface ISide { int Side(int n); }
    public class Base { public int N; public Base Next; public int[] Data; public Base(int n) { N = n; Data = new int[] { n, 2, 3 }; } public virtual int Kind() => 1; public int Own() => this is Low ? ((Low)this).K : -1; }
    public class Mid : Base { public int M; public Mid(int n) : base(n) { M = n + 10; } public override int Kind() => 2; }
    public class Low : Mid, ISide {
      public int K; public Low(int n) : base(n) { K = n + 100; }
      public int Side(int n) => K - n;
      public int Drop(Base holder) { Casts.Let(); holder.Next = null; return K; }
    }
    public class Other : Base { public int O; public Other(int n) : base(n) { O = n; } }
    public static class Casts {
      private static Base Shared;
      public static void Let() { Shared = null; }
      private static Base Make(int n) { if (n < 0) return null; if (n < 2) return new Base(n); if (n < 5) return new Mid(n); if (n < 8) return new Low(n); return new Other(n); }
      private static int Clear() { Shared = new Base(1); return 1; }
      private static int Sum(int[] a, int n) { Shared = null; return a[0] + a[1] + n; }
      private static int Pass(Low l) => l.K;
      private static int Step(ref int k) { Shared = null; k += 1; return k; }
    """;

  /// <summary>The body of a function and how many casts of each kind it has: static, tested, counted, static and counted; <see langword="null"/> where any number will do.</summary>
  private sealed record Case(string Body, int? Known, int? Tested, int? Counted, int? Shared);

  private static readonly Case[] _cases = [
    // Test design 1 and 7: each member, without a test of the type.
    new("return ((Low)a).K;", 0, 1, 0, 0),
    new("((Low)a).K = n; return ((Low)a).K;", 1, 1, 0, 0),
    new("((Low)a).K += 2; return ((Low)a).K++;", 0, 0, 1, 1),
    new("return ((Low)a).Side(n);", 0, 1, 0, 0),
    new("return ((Low)(Mid)a).K;", 0, 2, 0, 0),
    new("return ((Low)Make(n)).K;", 0, 1, 0, 0),
    // Test design 2: the class is known.
    new("if (a is Low) return ((Low)a).K; return 0;", 1, 0, 0, 0),
    new("if (!(a is Low)) return 0; return ((Low)a).K;", 1, 0, 0, 0),
    new("if (a is Low) return ((Mid)a).M; return 0;", 1, 0, 0, 0),
    new("return a is Low && ((Low)a).K > 105 ? ((Low)a).K : 0;", 2, 0, 0, 0),
    new("a.Next = b; if (a.Next is Low) return ((Low)a.Next).K; return 0;", 1, 0, 0, 0),
    new("Shared = a; if (Shared is Low) return ((Low)Shared).K; return 0;", 1, 0, 0, 0),
    new("if (a is Low) { int s = 0; for (int i = 0; i < 3; ++i) s += ((Low)a).K; return s; } return 0;", 1, 0, 0, 0),
    new("if (a is Mid) return ((Low)(Mid)a).K; return 0;", 0, 1, 0, 0),
    new("return Pass(new Low(n)) + ((Base)new Low(n)).N;", null, 0, 0, null),
    // Test design 3: the class is not known.
    new("if (a is Mid) return ((Low)a).K; return 0;", 0, 1, 0, 0),
    new("if (a is Low) return 0; return ((Low)a).K;", 0, 1, 0, 0),
    new("if (a is Low || n > 3) return ((Low)a).K; return 0;", 0, 1, 0, 0),
    new("if (b is Low) return ((Low)a).K; return 0;", 0, 1, 0, 0),
    new("if (a is Low) { a = b; return ((Low)a).K; } return 0;", 0, 1, 0, 0),
    new("a.Next = b; if (a.Next is Low) { a.Next = Make(0); return ((Low)a.Next).K; } return 0;", 0, 1, 0, 0),
    new("Shared = a; if (Shared is Low) { Clear(); return ((Low)Shared).K; } return 0;", 0, 1, 0, 0),
    new("int s = 0; if (a is Low) for (int i = 0; i < 2; ++i) { s += ((Low)a).K; a = b; } return s;", 0, 1, 0, 0),
    // Test design 4: the base of an interface is virtual.
    new("if (a is ISide) return ((ISide)a).Side(1); return 0;", 0, 1, 0, 0),
    new("ISide s = a as ISide; if (s is Low) return ((Low)s).K; return 0;", 0, 1, 0, 0),
    // Test design 5: kept or passed on.
    new("var l = (Low)a; return l == null ? 0 : l.K;", 0, 0, 1, 0),
    new("return a is Low ? Pass((Low)a) : 0;", 0, 0, 0, 1),
    // Test design 6: the call lets the object go, whose pointer is copied then.
    new("Shared = a; a = null; return ((Low)Shared).Drop(new Base(1));", 0, 0, null, null),
    new("b = new Base(1); b.Next = a; a = null; return ((Low)b.Next).Drop(b);", 0, 0, null, null),
    new("Shared = a; a = null; if (Shared is Low) return ((Low)Shared).Drop(new Base(1)); return 0;", 0, 0, null, null),
    new("Shared = a; a = null; return Step(ref ((Low)Shared).K);", 0, 0, null, null),
    new("Shared = a; a = null; if (Shared is Low) return Step(ref ((Low)Shared).K); return 0;", 0, 0, null, null),
    // Test design 6: what an argument or a later operand takes away is not read through the reference.
    new("Shared = a; a = null; return Sum(((Low)Shared).Data, n);", null, null, null, null),
    new("Shared = a; a = null; return ((Low)Shared).K + Clear();", null, null, null, null),
    new("Shared = a; a = null; return ((Low)Shared).Side(Clear());", null, null, null, null),
    new("return ((Low)a).Side((a = b) == null ? 1 : 2);", null, null, null, null),
    new("Shared = a; a = null; ((Low)Shared).K = Clear(); return Shared.N;", null, null, null, null),
    new("a.Next = b; b = null; if (n > 9) return 0; a = ((Base)a).Next; return a.N;", null, null, null, null),
    new("return a == null ? 0 : a.Own() + a.Kind();", null, null, null, null),
  ];

  private static string Program(IEnumerable<string> bodies)
    => Types + string.Concat(bodies.Select((body, index) => string.Create(CultureInfo.InvariantCulture, $"\n  public static int F{index}(int n) {{ var a = Make(n); var b = Make(9 - n); {body} }}"))) + "\n}\n";

  /// <summary>MinGW has no AddressSanitizer: there the checks of undefined behaviour that <c>Check</c> sets by itself remain.</summary>
  private static readonly string[]? Sanitizers = OperatingSystem.IsLinux() ? ["-fsanitize=address,undefined", "-fno-sanitize-recover=all"] : null;

  /// <summary>Test design 1 to 7: the values, the traps and the form of each cast.</summary>
  [Test, Category("Slow")]
  public void ACast_IsOneOfTheObjectWhereOnlyAMemberIsRead([Values] CppStandard standard) {
    var source = Check(Program(_cases.Select(item => item.Body)), standard, Sanitizers);
    Assert.Multiple(() => {
      foreach (var (item, index) in _cases.Select((item, index) => (item, index))) {
        var text = Regex.Match(source, $@"^std::int32_t f{index}\(.*?^}}", RegexOptions.Multiline | RegexOptions.Singleline).Value;
        Assert.That(text, Is.Not.Empty);
        foreach (var (form, count) in new[] { (@"static_cast<\w+&>", item.Known), (@"dynamic_cast<\w+&>", item.Tested), ("ply_cast<", item.Counted), ("static_pointer_cast<", item.Shared) })
          if (count is { } expected)
            Assert.That(Regex.Count(text, form), Is.EqualTo(expected), $"{form} in {item.Body}\n{text}");
      }
    });
  }

}
