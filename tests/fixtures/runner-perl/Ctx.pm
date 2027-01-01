package Ctx;

# An array returned in scalar context is its count, in list context its elements.
sub ctx { my @r = (4, 5, 6); return @r }

1;
