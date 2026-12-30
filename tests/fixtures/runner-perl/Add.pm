package Add;

# Integer addition: perl keeps the sum an integer up to UV_MAX and continues in floating point beyond.
sub add { $_[0] + $_[1] }

1;
