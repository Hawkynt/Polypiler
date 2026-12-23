@EndToEnd @Layer.core
Feature: Perl idioms over scalars of any kind
  unpack in scalar context gives the first value of its template, join prints elements of any kind
  as perl prints them, and a record hash holds scalars of any kind (#1789). Every expected value is
  what perl 5 gives for the same code.

  Scenario Outline: unpack in scalar context gives the first value
    Given the Perl subs "sub f { my ($s) = @_; my $v = unpack('C*', $s); return defined $v ? $v : -1; } sub g { return f('AB'); } sub h { return f(''); }" with contract "g.return: i64\nh.return: i64"
    When they are translated to <target>
    Then g() gives 65 and h() gives -1

    Examples:
      | target     |
      | csharp     |
      | javascript |

  Scenario: join converts elements of any kind as perl prints them
    Given the Perl subs "sub f { my ($a) = @_; return join(',', @$a); } sub g { my ($x, $y, $z) = @_; my @l = ($x, $y, $z); return f(\@l); }" with contract "g.return: str"
    When they are translated to csharp
    Then g(1, "x", 2.5) gives "1,x,2.5"

  Scenario: a record hash holds scalars of any kind
    Given the Perl subs "sub f { my ($w, $h) = @_; my $p = { width => $w, height => $h }; return $p->{width} * $p->{height}; } sub g { return f(3, '4'); }" with contract "g.return: i64"
    When they are translated to csharp
    Then g() gives 12

  Scenario: unpack of a template with only padding is still refused
    Given the Perl sub "sub f { my ($s) = @_; my $v = unpack('x', $s); return $v; }" with contract "f.s: str"
    When it is imported
    Then the frontend reports PLY1723
