#!/usr/bin/perl
# Records what perl computes for every operator of Perl's semantics table (#1595) on every pair of
# the sample values, in the format of golden/operators.golden:
#   <operator> TAB <left label> TAB <right label, "-" for a unary operator> TAB <outcome>
# An outcome is U for undef, <kind>:<the text as a JSON string> for a defined value, or
# E:<the message perl dies with, without its location>. The kind is i for an integer (IV), u for an
# unsigned integer above the IV range (UV), n for a binary64 (NV), s for a string, as the flags of
# the result say.
#
#   perl tests/fixtures/perl/semantics/record.pl > tests/fixtures/perl/semantics/golden/operators.golden
#
# The binary operators take the scalar samples; the references are samples of the unary operators
# that convert nothing (truthy, defined, ref) only, as their text is an address. The labels and their
# order are the samples of Polypiler.Tests/Frontends/Perl/PerlSemanticsTests.cs.
use strict;
no warnings;
use B ();

# A binary64 sample is computed at run time from $half, so that no constant folding makes it an
# integer first.
my $half = 0.5;
my @scalars = (
  ['undef', sub { undef }],
  ['yes', sub { !!1 }],
  ['no', sub { !!0 }],
  ['0', sub { 0 }],
  ['1', sub { 1 }],
  ['-1', sub { -1 }],
  ['7', sub { 7 }],
  ['IV_MAX', sub { 9223372036854775807 }],
  ['IV_MIN', sub { -9223372036854775807 - 1 }],
  ['3037000500', sub { 3037000500 }],
  ['0.0', sub { $half - $half }],
  ['-0.0', sub { -$half * ($half - $half) }],
  ['1.5', sub { 1 + $half }],
  ['-1.5', sub { -1 - $half }],
  ['0.1', sub { 0.2 * $half }],
  ['3.0', sub { 3.5 - $half }],
  ['2**53', sub { 18014398509481984 * $half }],
  ['2**53-1', sub { 4503599627370495.5 / $half }],
  ['9.5e18', sub { 19e18 * $half }],
  ['1e20', sub { 2e20 * $half }],
  ['1e300', sub { 2e300 * $half }],
  ['Inf', sub { 9**9**9 * $half }],
  ['-Inf', sub { -9**9**9 * $half }],
  ['NaN', sub { my $i = 9**9**9; $i - $i }],
  ["''", sub { '' }],
  ["'0'", sub { '0' }],
  ["'0.0'", sub { '0.0' }],
  ["'00'", sub { '00' }],
  ["'0E0'", sub { '0E0' }],
  ["'-0'", sub { '-0' }],
  ["'a'", sub { 'a' }],
  ["'b'", sub { 'b' }],
  ["'abc'", sub { 'abc' }],
  ["'-abc'", sub { '-abc' }],
  ["'+abc'", sub { '+abc' }],
  ["'3abc'", sub { '3abc' }],
  ["' 12 '", sub { ' 12 ' }],
  ["'\\n12'", sub { "\n12" }],
  ["'0x10'", sub { '0x10' }],
  ["'1e3'", sub { '1e3' }],
  ["'1e'", sub { '1e' }],
  ["'1.'", sub { '1.' }],
  ["'.5'", sub { '.5' }],
  ["'.'", sub { '.' }],
  ["'+3'", sub { '+3' }],
  ["'-'", sub { '-' }],
  ["'1_000'", sub { '1_000' }],
  ["'1.0'", sub { '1.0' }],
  ["'3.0'", sub { '3.0' }],
  ["'0.1'", sub { '0.1' }],
  ["'inf'", sub { 'inf' }],
  ["'-Infinity'", sub { '-Infinity' }],
  ["'infx'", sub { 'infx' }],
  ["'in'", sub { 'in' }],
  ["'nan'", sub { 'nan' }],
  ["'NaNq'", sub { 'NaNq' }],
  ["'IV_MAX'", sub { '9223372036854775807' }],
  ["'IV_MAX+1'", sub { '9223372036854775808' }],
  ["'IV_MIN'", sub { '-9223372036854775808' }],
  ["'IV_MIN-1'", sub { '-9223372036854775809' }],
  ["'2**64'", sub { '18446744073709551616' }],
  ["'2**53+1'", sub { '9007199254740993' }],
  ["'1e400'", sub { '1e400' }],
  ["'0.1e-400'", sub { '0.1e-400' }],
);

my @references = (
  ['[]', sub { [] }],
  ['{}', sub { {} }],
  ['sub', sub { sub { 1 } }],
);

my @binary = (
  ['+', sub { $_[0] + $_[1] }],
  ['-', sub { $_[0] - $_[1] }],
  ['*', sub { $_[0] * $_[1] }],
  ['/', sub { $_[0] / $_[1] }],
  ['%', sub { $_[0] % $_[1] }],
  ['**', sub { $_[0] ** $_[1] }],
  ['.', sub { $_[0] . $_[1] }],
  ['==', sub { $_[0] == $_[1] }],
  ['!=', sub { $_[0] != $_[1] }],
  ['<', sub { $_[0] < $_[1] }],
  ['<=', sub { $_[0] <= $_[1] }],
  ['>', sub { $_[0] > $_[1] }],
  ['>=', sub { $_[0] >= $_[1] }],
  ['<=>', sub { $_[0] <=> $_[1] }],
  ['eq', sub { $_[0] eq $_[1] }],
  ['ne', sub { $_[0] ne $_[1] }],
  ['lt', sub { $_[0] lt $_[1] }],
  ['le', sub { $_[0] le $_[1] }],
  ['gt', sub { $_[0] gt $_[1] }],
  ['ge', sub { $_[0] ge $_[1] }],
  ['cmp', sub { $_[0] cmp $_[1] }],
);

my @converting = (
  ['neg', sub { -$_[0] }],
  ['ToNumber', sub { $_[0] + 0 }],
  ['ToString', sub { "$_[0]" }],
);

my @inspecting = (
  ['truthy', sub { !!$_[0] }],
  ['defined', sub { defined $_[0] }],
  ['ref', sub { ref $_[0] }],
);

sub json {
  my ($text) = @_;
  $text =~ s/(["\\])/\\$1/g;
  $text =~ s/([\x00-\x1f])/sprintf('\\u%04x', ord $1)/ge;
  return qq("$text");
}

sub outcome {
  my ($run) = @_;
  my $value;
  my $ok = eval { $value = $run->(); 1 };
  unless ($ok) {
    my $message = $@;
    $message =~ s/ at .+ line \d+\.\n\z//;
    return 'E:' . $message;
  }
  return 'U' unless defined $value;
  my $flags = B::svref_2object(\$value)->FLAGS;
  my $kind = ($flags & B::SVf_IOK) ? (($flags & B::SVf_IVisUV) ? 'u' : 'i')
    : ($flags & B::SVf_NOK) ? 'n'
    : 's';
  return $kind . ':' . json("$value");
}

my @lines;
for my $op (@binary) {
  for my $left (@scalars) {
    for my $right (@scalars) {
      push @lines, join("\t", $op->[0], $left->[0], $right->[0], outcome(sub { $op->[1]->($left->[1]->(), $right->[1]->()) }));
    }
  }
}
for my $op (@converting) {
  for my $sample (@scalars) {
    push @lines, join("\t", $op->[0], $sample->[0], '-', outcome(sub { $op->[1]->($sample->[1]->()) }));
  }
}
for my $op (@inspecting) {
  for my $sample (@scalars, @references) {
    push @lines, join("\t", $op->[0], $sample->[0], '-', outcome(sub { $op->[1]->($sample->[1]->()) }));
  }
}
print map { "$_\n" } @lines;
