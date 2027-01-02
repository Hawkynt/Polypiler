package Traps;

# One sub per row of the trap table.
sub kind { die "$_[0]: from the fixture\n" }
sub plain { die "custom failure" }
sub object { die bless {}, 'Traps::Error' }
sub modulus { use integer; $_[0] % $_[1] }
sub undefined { use strict; my $none; scalar(@{$none}) }
sub leave { exit 3 }
sub prints { print "stray\n"; return 1 }
sub float { return 0.5 }
sub nothing { return undef }

1;
