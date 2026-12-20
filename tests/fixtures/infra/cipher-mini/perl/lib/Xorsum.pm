# A stand-in for the translation of algorithms/checksum/xorsum.js to Perl, in the form the backend
# writes: the registry a package variable, every class a package of blessed hashes with its methods in
# snake_case. The harness of #1365 runs its known-answer tests against it.
package Xorsum;
use strict;
use warnings;

our $_g_algorithms = [];

sub _register_algorithm {
    my ($algorithm) = @_;
    push @{$_g_algorithms}, $algorithm;
    return;
}

{
    package Xorsum::IAlgorithmInstance;
    use strict;
    use warnings;

    sub new {
        my ($class) = @_;
        return bless { input => [], key => 0, passes => 1, is_inverse => 0 }, $class;
    }

    sub feed {
        my ($this, $data) = @_;
        push @{$this->{input}}, @{$data};
        return;
    }

    sub set_key {
        my ($this, $key) = @_;
        $this->{key} = $key & 0xFF;
        return;
    }

    sub explode {
        die "User: boom\n";
    }

    sub _expect {
        my ($condition, $what) = @_;
        die "User: $what\n" unless $condition;
        return;
    }

    sub take_numbers {
        my ($this, $integer, $fraction, $flag, $text, $small, $large, $undefined, $null) = @_;
        _expect($integer == 3 && $fraction == 1.5 && $flag eq '1' && $text eq 'abc', 'a number, a flag or a text');
        _expect(ref($small) eq 'Math::BigInt' && $small == 258, 'a BigInt in 64 bits');
        _expect(ref($large) eq 'Math::BigInt' && "$large" eq '18446744073709551616', 'a BigInt beyond 64 bits');
        _expect(!defined($undefined) && !defined($null) && @_ == 9, 'undefined and null');
        return;
    }

    sub take_specials {
        my ($this, $infinity, $negative, $nan, $zero) = @_;
        _expect($infinity == 9**9**9 && $negative == -9**9**9 && $nan != $nan && $zero == 0, 'the numbers JSON has no form for');
        return;
    }

    sub take_sequences {
        my ($this, $bytes, $typed, $array) = @_;
        _expect(ref($bytes) eq 'ARRAY' && "@$bytes" eq '5 6', 'bytes');
        _expect(ref($typed) eq 'ARRAY' && $typed->[0] == 7 && $typed->[1] == 0.5 && $typed->[2] != $typed->[2], 'a typed array');
        _expect(ref($array) eq 'ARRAY' && ref($array->[0]) eq 'ARRAY' && $array->[0][0] == 9 && $array->[1] == 4, 'an array');
        return;
    }

    sub set_mask {
        my ($this, $mask) = @_;
        $this->{mask} = $mask;
        return;
    }

    sub check_properties {
        my ($this) = @_;
        _expect(ref($this->{mask}) eq 'ARRAY' && $this->{mask}[0] == 16 && $this->{passes} == 2, 'the properties');
        return;
    }

    sub check_inverse {
        my ($this) = @_;
        _expect($this->{is_inverse}, 'the inverse');
        return;
    }
}

{
    package Xorsum::XorSum;
    use strict;
    use warnings;

    sub new {
        my ($class, $name, $seed) = @_;
        return bless { name => $name, seed => $seed }, $class;
    }

    sub create_instance {
        my ($this, $is_inverse) = @_;
        my $instance = Xorsum::XorSumInstance->new($this);
        $instance->{is_inverse} = $is_inverse;
        return $instance;
    }
}

{
    package Xorsum::XorSumInstance;
    use strict;
    use warnings;
    our @ISA = ('Xorsum::IAlgorithmInstance');

    sub new {
        my ($class, $algorithm) = @_;
        my $this = Xorsum::IAlgorithmInstance::new($class);
        $this->{seed} = $algorithm->{seed};
        return $this;
    }

    sub result {
        my ($this) = @_;
        my $sum = $this->{seed} ^ $this->{key};
        $sum = ($sum ^ $_) & 0xFF for @{$this->{input}};
        return [$sum];
    }
}

_register_algorithm(Xorsum::XorSum->new('XorSum-0', 0));
_register_algorithm(Xorsum::XorSum->new('XorSum-7', 7));

1;
