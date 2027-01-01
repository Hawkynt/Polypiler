package Div;

# Truncating integer division under use integer; a zero divisor dies with "Illegal division by zero".
sub div { use integer; $_[0] / $_[1] }

1;
