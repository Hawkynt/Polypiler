use strict;
use warnings;
use Test::More tests => 2;
use Calc;

is(Calc::add(1, 1), 2, 'one and one is two');
is(Calc::add(1, 1), 1, 'one is two');
