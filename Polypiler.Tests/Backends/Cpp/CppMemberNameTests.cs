using System;
using System.Linq;
using System.Text.RegularExpressions;
using NUnit.Framework;
using Polypiler.Core.Backends.Cpp;
using static Polypiler.Tests.Backends.Cpp.CppTestHarness;

namespace Polypiler.Tests.Backends.Cpp;

/// <summary>
/// The names of the members of a class (#3210): names that differ in case alone in the source meet in
/// <c>snake_case</c>, and C++ has one scope for the fields and the methods of a class, in which a name
/// hides that of a base class. A field or a new method gives way to a name the class inherits,
/// overrides or implements; the name of an override and of an implementation stays.
/// </summary>
[TestFixture]
public sealed class CppMemberNameTests {

  private const string Source = """
    public interface ISized {
      int Size();
    }

    public abstract class Base {
      public int count;

      protected Base(int count) {
        this.count = count;
      }

      public abstract int Result();

      public int Run() => this.count + this.Result();
    }

    public class Sum : Base, ISized {
      private int result;
      private int result_2;
      private int run;
      private int size;
      public static int Seen = 0;

      public Sum(int start) : base(1) {
        this.result = start;
        this.result_2 = 2;
        this.run = 3;
        this.size = 4;
        Seen += 1;
      }

      public override int Result() => this.result + this.result_2 + this.run;

      public int Size() => this.size;

      public int Count() => this.count * 100;

      public int seen() => Seen;
    }

    public class Total : Base {
      private int total;

      public Total(int total) : base(0) {
        this.total = total;
      }

      public override int Result() => this.total;
    }

    public static class Runner {
      public static int Sum() {
        var sum = new Sum(37);
        ISized sized = sum;
        Base above = sum;
        return above.Result() * 1000000 + sum.Run() * 10000 + sized.Size() * 1000 + sum.Count() + sum.seen();
      }

      public static int Total() => new Total(42).Run();
    }
    """;

  /// <summary>The names a class of the header declares: its fields and its methods.</summary>
  private static string[] Members(string header, string name) {
    var body = Regex.Match(header, $@"^class {name} [^;{{]*\{{(?<body>.*?)^\}};", RegexOptions.Multiline | RegexOptions.Singleline).Groups["body"].Value;
    return [.. Regex.Matches(body, @"^  (?!virtual ~|explicit )[^(\n]*?[ >](?<name>\w+)(?:\{\}| = |\()", RegexOptions.Multiline).Select(match => match.Groups["name"].Value)];
  }

  private static string Header() => CppEmitter.Emit(Legalize(ImportCSharp(Source), CppProfile.Cpp20), CppProfile.Cpp20).Single(file => file.Path.EndsWith(".hpp", StringComparison.Ordinal)).Content;

  [Test]
  public void MembersThatMeetANameTheClassInheritsOverridesOrImplements_GetASuffix() {
    var members = Members(Header(), "Sum");
    Assert.That(members, Is.EquivalentTo(new[] { "result", "size", "result_2", "result_2_2", "run_2", "size_2", "count_2", "seen" }), string.Join(' ', members));
  }

  [Test]
  public void MembersThatMeetNoOther_KeepTheirNames()
    => Assert.That(Members(Header(), "Total"), Is.EquivalentTo(new[] { "total", "result" }));

  [Test, Category("Slow")]
  public void Classes_CompileAndGiveWhatTheSourceDoes() {
    var module = ImportCSharp(Source);
    Assert.That((Eval(module, "Sum"), Eval(module, "Total")), Is.EqualTo(((object)42434101, (object)42)));
    var driver = """
      #include "runner.hpp"
      #include <iostream>

      int main() {
        std::cout << runner::sum() << ' ' << runner::total();
      }
      """;
    CompileAndRunAllStandards(module, driver, output => Assert.That(output.Trim(), Is.EqualTo("42434101 42")));
  }

}
