package Types;

# The identity for every image type the runner carries; the image of the result is the image of the
# argument when the value reaches perl and comes back unchanged.
sub id { $_[0] }

# Writes its argument back: an inout scalar through the alias perl gives @_.
sub bump { $_[0] += 1; return }

# Reverses an array reference in place: an inout sequence.
sub reverse_in_place { @{ $_[0] } = reverse @{ $_[0] }; return }

# A list of two values: a tuple result in list context.
sub pair { return ($_[0], $_[0] * 2) }

# Whether perl was asked for a list.
sub wanted { wantarray ? 1 : 0 }

1;
