# The expected text of every case of cases.txt, as perl writes it: one line per case, in brackets.
use strict;
use File::Basename qw(dirname);
open(my $cases, '<', dirname(__FILE__) . '/cases.txt') or die "cases.txt: $!";
while (my $case = <$cases>) {
  chomp $case;
  next if $case eq '';
  my $text = eval "sprintf($case)";
  die "$case: $@" if $@;
  print "[$text]\n";
}
