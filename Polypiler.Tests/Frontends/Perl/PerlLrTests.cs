using System;
using System.Collections.Generic;
using System.Diagnostics;
using System.IO;
using System.Linq;
using System.Text;
using NUnit.Framework;
using Polypiler.Core.Frontends.Perl.Syntax;
using Polypiler.Prototype.Testing;

namespace Polypiler.Tests.Frontends.Perl;

/// <summary>
/// The LR reading of Perl (#1676, <c>perl.y</c>) against the frontend's parser (<c>PerlGrammarParser</c>): the recorded trees of the
/// fixtures, and the tree of every file of a corpus read by both.
/// </summary>
[TestFixture]
public sealed class PerlLrTests {

  private static readonly string Fixtures = Path.Combine(PrototypeFixture.RepositoryRoot, "tests", "fixtures");

  private static readonly string Trees = Path.Combine(Fixtures, "perl", "golden", "trees");

  private static IEnumerable<string> FixtureNames()
    => Directory.EnumerateFiles(Path.Combine(Fixtures, "perl", "frontend"), "*", SearchOption.AllDirectories)
      .Where(file => Path.GetExtension(file) is ".pl" or ".pm")
      .Select(path => Path.GetRelativePath(Fixtures, path).Replace('\\', '/')).Order(StringComparer.Ordinal);

  /// <summary>The tree and the constants of a source on text form, or the error that refuses it.</summary>
  internal static string Outcome(Func<string, string, (Core.Frontends.Perl.Ast.PerlDocument, IReadOnlyDictionary<string, Core.Frontends.Perl.Ast.PerlExpr?>)> parse, string file, string source) {
    try {
      var (document, constants) = parse(file, source);
      var text = new StringBuilder(PerlTreeText.Of(document));
      foreach (var (name, value) in constants.OrderBy(pair => pair.Key, StringComparer.Ordinal))
        text.Append("constant ").Append(name).Append(": ").Append(PerlTreeText.Shape(value!)).Append('\n');

      return text.ToString();
    } catch (PerlSyntaxException exception) {
      return $"line {exception.Line}: {exception.Message}\n";
    } catch (PerlUnsupportedException exception) {
      return $"line {exception.Line}: unsupported: {exception.Construct}\n";
    }
  }

  /// <summary>Scenario: every fixture parses to the tree the frontend recorded.</summary>
  [TestCaseSource(nameof(FixtureNames))]
  public void EveryFixture_ParsesToTheRecordedTree(string name) {
    var tree = Outcome(PerlLrParser.ParseWithConstants, Path.Combine(Fixtures, name), File.ReadAllText(Path.Combine(Fixtures, name)));
    var recorded = File.ReadAllText(Path.Combine(Trees, name.Replace('/', '_') + ".tree.golden")).ReplaceLineEndings("\n");
    Assert.That(tree, Is.EqualTo(recorded));
  }

  /// <summary>
  /// Every path of the LR engine's lexer and reductions: valid sources build the frontend's tree,
  /// invalid ones get its verdict (invalid or unsupported).
  /// </summary>
  [TestCase("use feature 'signatures'; sub f ($x = g(1, [2], {a => 1}), , $y, @) { $x }")]
  [TestCase("use feature 'signatures'; sub f ($, $ = 1, %) { 1 } sub h ($x //= 2, $y ||= 3) { }")]
  [TestCase("use feature 'signatures'; sub f (@a, $b) { }")]
  [TestCase("use feature 'signatures'; sub f ($x :) { }")]
  [TestCase("use feature 'signatures'; sub f ($x) :lvalue { $x } sub g :prototype($) { }")]
  [TestCase("sub f ($$) :method { } sub g; sub h : lvalue;")]
  [TestCase("for my ($a, $b) (1, 2) { } for my (, $c,) (3) { } for our $d (1) { } for my () (1) { }")]
  [TestCase("for $x (1) { } for $$r (1) { } foreach (@a) { } for (my $i = 0; $i < 3; $i++) { } for (;;) { last }")]
  [TestCase("for my @x (1) { }")]
  [TestCase("for \\my $x (1) { }")]
  [TestCase("my $r; $r->@*; $r->%*; $r->$#*; $r->@[0, 1]; $r->@{qw(a b)}; $r->%[0]; $r->%{a}; $r->&*; $r->**;")]
  [TestCase("my ($o, $m); $o->$m; $o->$m(1); $o->${\\ 'm'}; $o->${\\ 'm'}(2); $o->m; $o->m(3); $o->(4); $o->[5]; $o->{k}")]
  [TestCase("$o->$1")]
  [TestCase("$o->+")]
  [TestCase("$x foo => 1")]
  [TestCase("if ($x) { } elsif ($y) { } else { } unless ($z) { } else { }")]
  [TestCase("while ($x) { } continue { } until ($y) { } { } continue { } L: { } M: while (1) { next M }")]
  [TestCase("use feature 'try'; try { } catch ($e) { } finally { } try { } finally { } try { }")]
  [TestCase("use feature 'try'; try { } catch ($1) { }")]
  [TestCase("use feature 'defer'; { defer { 1 } }")]
  [TestCase("AUTOLOAD { } DESTROY { } BEGIN { require 't/test.pl' } END { } sub INIT { } sub CHECK { 1 }")]
  [TestCase("package Foo; package Bar 1.2; package Baz v1.2.3 { } package Qux { __PACKAGE__ } __PACKAGE__")]
  [TestCase("package")]
  [TestCase("use Foo 1.2, 3; use Foo 1.2; use Foo (); use Foo; no strict; no Bar 'x'; use 5.010; no 5.010; use v5.36; use integer; use utf8;")]
  [TestCase("use")]
  [TestCase("use Filter::Simple;")]
  [TestCase("my $c = sub :const { 1 }; my $d = sub { 1 }; my $e = sub :const { $x }; sub;")]
  [TestCase("$a < $b < $c; $a == $b != $c; $a < $b <=> $c")]
  [TestCase("$a <=> $b == $c")]
  [TestCase("$a == $b == $c <=> $d")]
  [TestCase("&::foo; &foo(1); &$f(1); &$f; &{$f}(2)")]
  [TestCase("my ($x, $h, $g); @{$x}[1]; @$x[1, 2]; %$h{a}; %{$h}[0]; @{$h}{qw(a b)}; ${$x}[0]; $$h{a}; *$g{CODE}; *{$g}; $#{$x}; $#$x; $$$x; ${$x}")]
  [TestCase("$#{$x}[0]")]
  [TestCase("@$x(1)")]
  [TestCase("$@$x")]
  [TestCase("*$g[0]")]
  [TestCase("${$x}{a}[0]{b}(1)(2)[3]; $x[0][1]; @x[0]{a}; (1, 2)[0]; ()[0]; qw(a b)[1]; @x[0][1]")]
  [TestCase("foo()[0]")]
  [TestCase("$x->m[0]")]
  [TestCase("$x(1)")]
  [TestCase("do('f'); do 'g'; eval 'h'; eval; eval { 1 }; do { 2 }; require Foo; require 'x.pl'; require; do")]
  [TestCase("do()")]
  [TestCase("do;")]
  [TestCase("print {$fh} 1; print({$fh} 1); print STDERR 1; print(STDERR 1); print $fh 1; printf STDOUT '%s', 1; say 1; print; print()")]
  [TestCase("print STDOUT, 1")]
  [TestCase("sort { $a <=> $b } @x; sort({ $a <=> $b } @x); sort by @x; sort $by @x; sort(by @x); sort @x; sort(); map { $_ } @x; map({ $_ } @x); map { $_ => 1 } @x; map +{ a => 1 }, @x; map(f($_), @x); grep { 1 } @x; grep(/x/, @x)")]
  [TestCase("use feature 'keyword_any'; any { $_ } @x; use feature 'keyword_all'; all { $_ } @x")]
  [TestCase("sort by, @x")]
  [TestCase("map { 1 } , 2")]
  [TestCase("foo, 1; Foo::; Foo->new; new Foo(1); new Foo 1, 2; new Foo; my $c; new $c(1); new $c 1; new $c; -bar; -e _; -e; -e $f; -s $f > 1")]
  [TestCase("sub foo { } foo 1, 2; foo(1); foo; foo->bar; sub one($) { } one 1, 2; one; sub none() { 1 } none + 1; sub blk(&@) { } blk { 1 } 2, 3; blk { 2 }")]
  [TestCase("use List::Util qw(first); first { 1 } @x; use POSIX; floor(1)")]
  [TestCase("use Foo; foo { 1 }")]
  [TestCase("use Foo; foo $x")]
  [TestCase("bar $x")]
  [TestCase("bar [1]")]
  [TestCase("bar 1")]
  [TestCase("last; next L; redo; last L if 1; last 1 + 1; goto L; goto &f; goto $x; goto; dump")]
  [TestCase("not 1; not; not 1, 2; 1 and 2 or 3 xor 4; return; return 1, 2; return if 1")]
  [TestCase("my $x = if")]
  [TestCase("CORE::print 1; CORE::my $x; CORE::nothing; CORE::given; time; time(); wantarray; __FILE__; __LINE__; shift // 1; undef // 2; scalar(keys %h); defined $x; defined($x); split /,/, $s; local $x = 1; local $_")]
  [TestCase("my Foo $x; my ($a, undef, @b) = @_; our $o; state $s; my $h : shared; my ($p => $q)")]
  [TestCase("use feature 'state'; state $s = 1; state ($t, $u)")]
  [TestCase("my sub f { }")]
  [TestCase("my \\$x")]
  [TestCase("my $x = 1 ? 2 : 3 ? 4 : 5; $x = 1 .. 2; 1 .. 2 .. 3")]
  [TestCase("$x =~ /a/; $x !~ /b/; $x =~ $y; $x =~ s/a/b/r . 'c'; $x isa Foo; use feature 'isa'; $x isa Foo; $x isa Foo::; $x isa $y")]
  [TestCase("<$fh>; <STDIN>; <<>>; <*.c>; print <<EOT;\nbody $x\nEOT\n1")]
  [TestCase("\"@{[ $x + 1 ]} ${\\ $y} $h{a}[0] @x[1,2] $o->{a}\"; qq{${\\ join ',', map { $_ } @x}}; `ls`; qw(a b); q(c)")]
  [TestCase("\"@{[ 1 + ]}\"")]
  [TestCase("$x++ ++")]
  [TestCase("++$x++; ++$x ** 2; ++$x; --$x; $x--; !$x; ~$x; \\$x; -$x; +$x; $x ** -2; 2 ** 3 ** 4")]
  [TestCase("...; L: }")]
  [TestCase("{ L: }")]
  [TestCase("}")]
  [TestCase("{")]
  [TestCase("1 +")]
  [TestCase("$x $y")]
  [TestCase("format STDOUT =\n.\n")]
  [TestCase("use feature 'switch'; given ($x) { }")]
  [TestCase("use feature 'class'; class Foo { }")]
  [TestCase("$h{-bare}; $h{ bare }; $h{-}; @h{a}; %h{a}; %h; @h; $#h; $#{h}; *g{CODE}; *g")]
  [TestCase("my %h = (a => 1,); my @a = (1,,2); my @b = [1, 2]; my $c = {}; my $d = {a => 1}; {a => 1}; +{}; {}")]
  [TestCase("1 for 1; 1 foreach 1; 1 while 0; 1 until 1; 1 unless 1; print while <>; s/^/#/gm, print for @x")]
  [TestCase("#!/usr/bin/perl -w\nprint 1")]
  [TestCase("#!/usr/bin/perl -n\nprint")]
  [TestCase("#!/usr/bin/perl")]
  [TestCase("#!/bin/sh -n\n1")]
  [TestCase("use 5.005; use v5.10; say 1")]
  [TestCase("use 5.044;")]
  [TestCase("use 4;")]
  [TestCase("use v5.40; true; inf; trim 1")]
  [TestCase("use builtin qw(true :5.40 :x 1 trim weaken), ''; trim 1; weaken $x")]
  [TestCase("use subs qw(foo); foo 1, 2; no subs;")]
  [TestCase("use feature ':5.10'; no feature ':5.10'; no feature; say 1")]
  [TestCase("use feature ':nope'")]
  [TestCase("use feature 'nope'")]
  [TestCase("no feature 'say', 'state'; use experimental 'nope'; use feature 'postderef', 'lexical_subs', 'array_base'")]
  [TestCase("use constant { A => 1, B => [2], 3 => 4 }; use constant C => 1, 2; use constant D; use constant; use constant $x => 1; use constant E => 5; A + C + E")]
  [TestCase("use constant ('F', 1); F")]
  [TestCase("use Foo qw(:all); foo 1")]
  [TestCase("use Foo qw($x @y %z *w &bar baz), ''; bar 1; baz 2")]
  [TestCase("use Foo $x; foo 1")]
  [TestCase("use Foo qw(-x !y /z/ 1); foo")]
  [TestCase("use POSIX qw(floor ceil); floor 1.5; use List::Util qw(max); max 1, 2")]
  [TestCase("BEGIN { require 't/test.pl' } BEGIN { plan(1) } f 1")]
  [TestCase("BEGIN { *f = sub { } } f 1")]
  [TestCase("BEGIN { *{'f'} = sub { } } f 1")]
  [TestCase("BEGIN { Foo->x } f 1")]
  [TestCase("BEGIN { eval 'x' } f 1")]
  [TestCase("BEGIN { g() } f 1")]
  [TestCase("BEGIN { do 'x.pl' } f 1")]
  [TestCase("BEGIN { use strict; } f 1")]
  [TestCase("BEGIN { require 'test.pl'; } skip 1")]
  [TestCase("use feature 'apostrophe_as_package_separator'; sub Foo'bar { } package Foo'Baz; Foo'bar(1); sub 'quux { }")]
  [TestCase("sub c () { 1 + 2 } sub d () { (3) } sub e () { undef } sub g () { !1 } sub h () { 1 .. 2 } sub i () { -1 } sub j () { 1 x 2 } sub k () { $x } c + d")]
  [TestCase("sub l () { 1 = 2 } sub m () { (1, 2) } sub n () { 'a' . 'b' } l")]
  [TestCase("new Foo 'x'; new Foo $x, 1; new Foo bar; new Foo x 3; new Foo (1); new Foo::Bar")]
  [TestCase("foo $x 'a'; foo $x (1); foo $x 1; foo $x $y; foo $x bar; foo $x x 2; foo $x")]
  [TestCase("bar Baz qq(x); bar Baz q{y} => 1; bar Baz \"s\"; bar Baz 'a', 1; bar Baz")]
  [TestCase("bar baz ~~ 1; bar baz != 1; bar baz <= 1; bar baz << 1; bar baz < 1; bar baz <=> 1; bar baz !~ 1")]
  [TestCase("bar baz q; bar baz q =; bar baz q(; bar baz qq,")]
  [TestCase("bar Baz 'unterminated")]
  [TestCase("Foo::Bar->new; Foo::Bar::->new; Foo::Bar 1; Foo 'a'; Foo $x; FOO; FOO $x; STDERR")]
  [TestCase("print STDERR; print STDERR $x; print FOO 'a'; print $fh; print $fh, 1; print $fh 'a'; print {$fh}; printf STDERR")]
  [TestCase("open FH, '<', 'x'; print FH 1; close FH; open(my $fh, '<', 'x'); print $fh <<\"E\";\nx\nE\n")]
  [TestCase("sort subname @x; sort $sub @x; sort SUBNAME @x; sort subname; sort $x")]
  [TestCase("my $x; $x->$#*; $x -> [0]; $x->@[0]; $x->$y; $x->SUPER::m(); $x->Foo::Bar::m; $x->m 1")]
  [TestCase("sub f; f $x->{a}; f $x [0]; f ($x)[0]")]
  [TestCase("local $x; local @x; local %x; local $x{a}; local ($x, $y) = (1, 2); local *x")]
  [TestCase("our ($x, @y); our $z = 1; my ($a, $b) = @_; state ($s); my $u :shared = 1")]
  [TestCase("$x = <<~EOT;\n  a\n  EOT\n$y = <<'E' . <<\"F\";\na\nE\nb\nF\n")]
  [TestCase("goto &$x; goto &{$x}; goto L1; goto ('L'); last if 1; next unless 0; redo L")]
  [TestCase("__END__\nbody")]
  [TestCase("__DATA__\nbody")]
  [TestCase("1;\n=pod\n\nx\n\n=cut\n2")]
  [TestCase("print \"a\" x 3, 'b' x 2; my @a = (1) x 3; $x x= 2")]
  [TestCase("-f $x && -d _; -e 'x' || -s $y; -t; -t STDIN; - f; -foo; -$x")]
  public void TheEngine_ReadsAsTheFrontend(string source) {
    var reference = Outcome(PerlGrammarParser.ParseWithConstants, "case.pl", source);
    var lr = Outcome(PerlLrParser.ParseWithConstants, "case.pl", source);
    Assert.That((Verdict(lr), Verdict(lr) == "valid" ? lr : ""), Is.EqualTo((Verdict(reference), Verdict(reference) == "valid" ? reference : "")), $"reference: {FirstDifference(reference, lr).Reference}\nlr: {FirstDifference(reference, lr).Lr}");
  }

  /// <summary>The Perl test classes whose test cases hold Perl sources: every string argument of their cases.</summary>
  private static IEnumerable<string> CaseClasses()
    => typeof(PerlLrTests).Assembly.GetTypes()
      .Where(type => type.Namespace == typeof(PerlLrTests).Namespace && type != typeof(PerlLrTests))
      .Where(type => Sources(type).Any())
      .Select(type => type.Name).Order(StringComparer.Ordinal);

  private static IEnumerable<string> Sources(Type type)
    => type.GetMethods()
      .SelectMany(method => method.GetCustomAttributes(typeof(TestCaseAttribute), false).Cast<TestCaseAttribute>())
      .SelectMany(testCase => testCase.Arguments.OfType<string>())
      .Distinct(StringComparer.Ordinal);

  /// <summary>
  /// Scenario: every source the other Perl tests hand the frontend - read as a program and as the
  /// expression of an assignment, as the frontend reads an expression - gets the same verdict from the
  /// LR engine, and where it is accepted the same tree, every node and line.
  /// </summary>
  [TestCaseSource(nameof(CaseClasses))]
  public void TheCasesOfTheOtherTests_ReadAsTheFrontendReadsThem(string name) {
    var failures = new List<string>();
    foreach (var source in Sources(typeof(PerlLrTests).Assembly.GetTypes().Single(type => type.Name == name && type.Namespace == typeof(PerlLrTests).Namespace))) {
      foreach (var text in new[] { source, "$Polypiler::Oracle::result = (" + source + "\n);" }) {
        var reference = Outcome(PerlGrammarParser.ParseWithConstants, "case.pl", text);
        var lr = Outcome(PerlLrParser.ParseWithConstants, "case.pl", text);
        if (Verdict(reference) != Verdict(lr) || Verdict(reference) == "valid" && reference != lr)
          failures.Add($"{text.ReplaceLineEndings("\\n")}\n  reference {FirstDifference(reference, lr).Reference}\n  lr   {FirstDifference(reference, lr).Lr}");
      }
    }

    Assert.That(failures, Is.Empty, string.Join("\n", failures));
  }

  /// <summary>
  /// The measurement of ADR 1001 on Perl: the frontend's parser and the LR engine read every file of a corpus,
  /// the folder <c>POLYPILER_PERL_CORPUS</c> names or else the Perl fixtures, and the verdicts, the trees,
  /// the time of a cold and of warm rounds and the bytes allocated are written to the test output.
  /// </summary>
  [Test]
  [Category("Performance")]
  public void OnACorpus_TheLrEngineIsMeasured() {
    var folder = Environment.GetEnvironmentVariable("POLYPILER_PERL_CORPUS") is { Length: > 0 } corpus ? corpus : Path.Combine(Fixtures, "perl");
    var files = Directory.EnumerateFiles(folder, "*", SearchOption.AllDirectories)
      .Where(file => Path.GetExtension(file) is ".pl" or ".pm" or ".t").Order(StringComparer.Ordinal).ToList();
    var sources = files.Select(File.ReadAllText).ToList();
    var parsers = new (string Name, Func<string, string, (Core.Frontends.Perl.Ast.PerlDocument, IReadOnlyDictionary<string, Core.Frontends.Perl.Ast.PerlExpr?>)> Parse)[] {
      ("reference", PerlGrammarParser.ParseWithConstants), ("lr", PerlLrParser.ParseWithConstants)
    };
    var outcomes = parsers.Select(_ => new string[files.Count]).ToArray();
    for (var p = 0; p < parsers.Length; p++)
      for (var i = 0; i < files.Count; i++)
        outcomes[p][i] = Outcome(parsers[p].Parse, "corpus.pl", sources[i]);

    var verdicts = 0;
    var trees = 0;
    var messages = 0;
    var report = new StringBuilder();
    for (var i = 0; i < files.Count; i++) {
      if (outcomes[0][i] == outcomes[1][i])
        continue;

      var (referenceFails, lrFails) = (Verdict(outcomes[0][i]), Verdict(outcomes[1][i]));
      var kind = referenceFails != lrFails ? "verdict" : referenceFails != "valid" ? "message" : "tree";
      if (kind == "verdict")
        ++verdicts;
      else if (kind == "tree")
        ++trees;
      else
        ++messages;

      if (Environment.GetEnvironmentVariable("POLYPILER_PERL_DUMP") is { Length: > 0 } dump) {
        File.WriteAllText(Path.Combine(dump, Path.GetFileName(files[i]) + ".reference"), outcomes[0][i]);
        File.WriteAllText(Path.Combine(dump, Path.GetFileName(files[i]) + ".lr"), outcomes[1][i]);
      }

      var (reference, lr) = FirstDifference(outcomes[0][i], outcomes[1][i]);
      report.Append(kind).Append(' ').Append(Path.GetRelativePath(folder, files[i])).Append(": reference ").Append(reference).Append(" | lr ").Append(lr).Append('\n');
    }

    TestContext.Out.WriteLine($"{files.Count} files: {verdicts} verdict differences, {trees} tree differences, {messages} message differences");
    foreach (var (name, parse) in parsers) {
      var times = new List<double>();
      var cpu = new List<double>();
      long allocated = 0;
      using var process = Process.GetCurrentProcess();
      for (var round = 0; round < 4; round++) {
        var before = GC.GetAllocatedBytesForCurrentThread();
        process.Refresh();
        var processor = process.TotalProcessorTime;
        var clock = Stopwatch.StartNew();
        foreach (var source in sources)
          Outcome(parse, "corpus.pl", source);

        clock.Stop();
        process.Refresh();
        cpu.Add((process.TotalProcessorTime - processor).TotalMilliseconds);
        allocated = GC.GetAllocatedBytesForCurrentThread() - before;
        times.Add(clock.Elapsed.TotalMilliseconds);
      }

      // The process's CPU time, not the wall clock alone: on a loaded machine the wall clock measures the load.
      TestContext.Out.WriteLine($"{name}: first {times[0]:F0} ms ({cpu[0]:F0} ms CPU), warm min {times.Skip(1).Min():F0} ms ({cpu.Skip(1).Min():F0}-{cpu.Skip(1).Max():F0} ms CPU), {allocated / 1048576.0:F1} MiB a round (with the tree text)");
    }

    TestContext.Out.Write(report.ToString());
    Assert.That(files, Is.Not.Empty);
  }

  /// <summary>Whether an outcome is a tree, a refusal as invalid or a refusal as unsupported.</summary>
  private static string Verdict(string outcome)
    => !outcome.StartsWith("line ", StringComparison.Ordinal) ? "valid" : outcome.Contains(": unsupported: ", StringComparison.Ordinal) ? "unsupported" : "invalid";

  /// <summary>The first line on which two outcomes differ, each cut to a readable length.</summary>
  private static (string Reference, string Lr) FirstDifference(string reference, string lr) {
    var a = reference.Split('\n');
    var b = lr.Split('\n');
    var i = 0;
    while (i < a.Length - 1 && i < b.Length - 1 && a[i] == b[i])
      ++i;

    static string Cut(string line) => line.Length > 160 ? line[..160] : line;
    return ($"{i}: {Cut(a[i].Trim())}", Cut(b[i].Trim()));
  }

}
