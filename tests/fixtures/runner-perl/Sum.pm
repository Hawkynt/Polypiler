package Sum;

# The sum of the elements of an array reference.
sub sum { my $s = 0; $s += $_ for @{ $_[0] }; $s }

1;
