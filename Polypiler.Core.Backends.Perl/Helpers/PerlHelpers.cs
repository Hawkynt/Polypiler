using System.Collections.Generic;
using Polypiler.Core;

namespace Polypiler.Core.Backends.Perl;

/// <summary>
/// Private runtime support subs emitted into a Perl module only when the emitted code references them.
/// All helpers rely solely on Perl 5 core modules and include Perl 5.6/5.8-compatible implementations.
/// </summary>
internal static class PerlHelpers {

  public const string OriginFolder = "Polypiler.Core.Backends.Perl/Helpers";

  public const string FloatZeroOfProduct = "_ply_zero_f64";
  public const string FloatDivide = "_ply_fdiv_f64";
  public const string FloatDivide56 = "_ply_fdiv_f64_56";
  public const string FloatRemainder = "_ply_frem_f64";
  public const string FloatRemainder56 = "_ply_frem_f64_56";
  public const string FloatSignBit = "_ply_signbit";
  public const string FloatTrunc = "_ply_trunc";
  public const string FloatRoundAway = "_ply_round";
  public const string FloatRoundEven = "_ply_rint";
  public const string FloatCopySign = "_ply_copysign";
  public const string FloatIsNormal = "_ply_isnormal";
  public const string SwapEndian = "_ply_endian_bytes";
  public const string RoundF32 = "_ply_round_f32";
  public const string IntToF32 = "_ply_int_to_f32";
  public const string ArrayCopy = "_ply_array_copy";
  public const string ArrayEq = "_ply_array_eq";
  public const string ViewSlice = "_ply_view_slice";
  public const string ViewCopy = "_ply_view_copy";
  public const string ViewEqual = "_ply_view_equal";
  public const string TrapKind = "_trap_kind";
  public const string TrapMessage = "_trap_message";
  public const string TrapMatches = "_trap_matches";
  public const string StrTrim = "_ply_str_trim";
  public const string StrPad = "_ply_str_pad";
  public const string TaskFromResult = "_ply_task_from_result";
  public const string TaskAwait = "_ply_await";
  public const string TaskWhenAll = "_ply_when_all";
  public const string FormatFloat = "_ply_format_float";
  public const string ParseNumberEcma = "_ply_parse_number_ecma";
  public const string FormatVisualBasic = "_ply_format_vb";
  public const string ToUint32 = "_ply_to_uint32";
  public const string ToInt32 = "_ply_to_int32";
  public const string ParseIntEcma = "_ply_parse_int_ecma";
  public const string ParseFloatEcma = "_ply_parse_float_ecma";
  public const string FormatRadix = "_ply_format_radix";
  public const string BigDivide = "_ply_big_divide";
  public const string BigShift = "_ply_big_shift";
  public const string BigToInteger = "_ply_big_to_integer";
  public const string FloatToBig = "_ply_float_to_big";
  public const string BigNormal = "_ply_bi_norm";
  public const string BigAdd = "_ply_bi_add";
  public const string BigSubtract = "_ply_bi_sub";
  public const string BigSubtractTwoTo64 = "_ply_bi_sub_2_64";
  public const string BigMultiply = "_ply_bi_mul";
  public const string BigOfMagnitude = "_ply_bi_of_mag";
  public const string BigParts = "_ply_bi_parts";
  public const string BigSum = "_ply_bi_sum";
  public const string BigAnd = "_ply_bi_and";
  public const string BigOr = "_ply_bi_or";
  public const string BigXor = "_ply_bi_xor";
  public const string BigNegate = "_ply_bi_neg";
  public const string BigNot = "_ply_bi_not";
  public const string BigText = "_ply_bi_str";
  public const string BigToFloat = "_ply_bi_to_f64";
  public const string BigWrapAdd = "_ply_bi_wrap_add";
  public const string BigWrapSubtract = "_ply_bi_wrap_sub";
  public const string BigWrapMultiply = "_ply_bi_wrap_mul";
  public const string BigShiftLow = "_ply_big_shift_low";
  public const string BigCompare = "_ply_bi_cmp";
  public const string Union = "_ply_union";
  public const string UnionEquals = "_ply_union_eq";
  public const string RoundHalfUp = "_ply_round_half_up";
  public const string FixedEcma = "_ply_fixed_ecma";
  public const string HostWrite = "_ply_host_write";
  public const string HostWriteBytes = "_ply_host_write_bytes";
  public const string HostPlatform = "_ply_host_platform";
  public const string HostSecure = "_ply_host_secure";
  public const string HostMonotonicClock = "_ply_host_monotonic_clock";
  public const string HostWallClock = "_ply_host_wall_clock";

  public const string FloatKey = "_ply_float_key";
  public const string ObjectKey = "_ply_object_key";
  public const string KeyedOrder = "_ply_keyed_order";
  public const string Keyed = "_ply_keyed";
  public const string KeyedAdd = "_ply_keyed_add";
  public const string KeyedRemove = "_ply_keyed_remove";
  public const string KeyedClear = "_ply_keyed_clear";

  public static IReadOnlyList<string> Order { get; } = [
    FloatSignBit, FloatZeroOfProduct, FloatDivide, FloatDivide56, FloatRemainder, FloatRemainder56,
    FloatTrunc, FloatRoundAway, FloatRoundEven, FloatCopySign, FloatIsNormal,
    SwapEndian, RoundF32, IntToF32, ArrayCopy, ArrayEq,
    ViewSlice, ViewCopy, ViewEqual, TrapKind, TrapMessage, TrapMatches,
    StrTrim, StrPad, TaskFromResult, TaskAwait, TaskWhenAll, FormatFloat, ParseNumberEcma, FormatVisualBasic,
    ToUint32, ToInt32, ParseIntEcma, ParseFloatEcma, FormatRadix, Union, UnionEquals,
    BigNormal, BigOfMagnitude, BigParts, BigSum, BigCompare, BigAdd, BigSubtract, BigSubtractTwoTo64, BigMultiply, BigAnd, BigOr, BigXor, BigNegate, BigNot, BigText, BigToFloat,
    BigWrapAdd, BigWrapSubtract, BigWrapMultiply,
    BigDivide, BigShift, BigShiftLow, BigToInteger, FloatToBig, RoundHalfUp, FixedEcma, HostWrite, HostWriteBytes, HostPlatform, HostSecure,
    HostMonotonicClock, HostWallClock,
    FloatKey, ObjectKey, KeyedOrder, Keyed, KeyedAdd, KeyedRemove, KeyedClear
  ];

  public static IReadOnlyDictionary<string, string> Bodies { get; } = new Dictionary<string, string> {
    [FloatSignBit] = """
      sub _ply_signbit {
          return (unpack('Q', pack('d', $_[0])) >> 63) & 1;
      }
      """,
    // The zero of a product: negative where one factor is (#4284).
    [FloatZeroOfProduct] = """
      sub _ply_zero_f64 {
          my ($left, $right) = @_;
          return _ply_signbit($left) != _ply_signbit($right) ? -0.0 : 0.0;
      }
      """,
    [FloatDivide] = """
      sub _ply_fdiv_f64 {
          my ($left, $right) = @_;
          return $left / $right if $right != 0;
          return $left if POSIX::isnan($left);
          return POSIX::NAN() if $left == 0;
          return POSIX::signbit($left) != POSIX::signbit($right) ? -POSIX::HUGE_VAL() : POSIX::HUGE_VAL();
      }
      """,
    [FloatDivide56] = """
      sub _ply_fdiv_f64_56 {
          my ($left, $right) = @_;
          return $left / $right if $right != 0;
          return $left if $left != $left;
          return unpack('d', pack('Q', 9221120237041090560)) if $left == 0;
          return _ply_signbit($left) != _ply_signbit($right) ? -(9**9**9) : (9**9**9);
      }
      """,
    [FloatRemainder] = """
      sub _ply_frem_f64 {
          my ($left, $right) = @_;
          # x - x is 0 for a finite x alone: finite operands and a divisor other than zero go to fmod at once (#4058).
          return POSIX::fmod($left, $right) if $right != 0 && $left - $left == 0 && $right - $right == 0;
          return POSIX::NAN() if POSIX::isnan($left) || POSIX::isnan($right) || $right == 0 || POSIX::isinf($left);
          return $left if POSIX::isinf($right);
          return POSIX::fmod($left, $right);
      }
      """,
    [FloatRemainder56] = """
      sub _ply_frem_f64_56 {
          my ($left, $right) = @_;
          return unpack('d', pack('Q', 9221120237041090560))
              if $left != $left || $right != $right || $right == 0 || $left == 9**9**9 || $left == -9**9**9;
          return $left if $right == 9**9**9 || $right == -9**9**9;
          return POSIX::fmod($left, $right);
      }
      """,
    [FloatTrunc] = """
      sub _ply_trunc {
          my ($v) = @_;
          return $v if $v != $v || $v == 9**9**9 || $v == -9**9**9 || $v == 0;
          return $v > 0 ? POSIX::floor($v) : POSIX::ceil($v);
      }
      """,
    [FloatRoundAway] = """
      sub _ply_round {
          my ($v) = @_;
          return $v if $v != $v || $v == 9**9**9 || $v == -9**9**9 || $v == 0;
          return $v > 0 ? POSIX::floor($v + 0.5) : POSIX::ceil($v - 0.5);
      }
      """,
    [FloatRoundEven] = """
      sub _ply_rint {
          my ($v) = @_;
          return $v if $v != $v || $v == 9**9**9 || $v == -9**9**9 || $v == 0;
          my $f = POSIX::floor($v);
          my $diff = $v - $f;
          return $f if $diff < 0.5;
          return $f + 1.0 if $diff > 0.5;
          return (POSIX::fmod($f, 2.0) == 0) ? $f : $f + 1.0;
      }
      """,
    [ParseNumberEcma] = """
      sub _ply_parse_number_ecma {
          my ($s) = @_;
          my $ws = "\t\n\x0B\f\r \x{A0}\x{1680}\x{2000}-\x{200A}\x{2028}\x{2029}\x{202F}\x{205F}\x{3000}\x{FEFF}";
          $s =~ s/\A[$ws]+//;
          $s =~ s/[$ws]+\z//;
          return 0 if $s eq '';
          if ($s =~ /\A0([xXoObB])(.+)\z/s) {
              my ($p, $d) = (lc $1, $2);
              my ($width, $class) = $p eq 'x' ? (4, '0-9a-fA-F') : $p eq 'o' ? (3, '0-7') : (1, '01');
              return 9**9**9 / 9**9**9 if $d !~ /\A[$class]+\z/;
              my $b = join '', map { sprintf('%0*b', $width, hex $_) } split //, $d;
              $b =~ s/\A0+//;
              return 0 if $b eq '';
              my $m = 0;
              $m = $m * 2 + $_ for split //, substr($b, 0, 53);
              return $m if length($b) <= 53;
              my $rest = substr($b, 54);
              $m += 1 if substr($b, 53, 1) && ($rest =~ /1/ || $m - 2 * int($m / 2));
              return $m * 2**(length($b) - 53);
          }
          return $1 eq '-' ? -9**9**9 : 9**9**9 if $s =~ /\A([+-]?)Infinity\z/;
          if ($s =~ /\A([+-]?)(?:[0-9]+(?:\.[0-9]*)?|\.[0-9]+)(?:[eE][+-]?[0-9]+)?\z/) {
              my $v = unpack('d', pack('d', 0 + $s));
              return $1 eq '-' && $v == 0 ? -0.0 : $v;
          }
          return 9**9**9 / 9**9**9;
      }
      """,
    [FormatVisualBasic] = """
      sub _ply_format_vb {
          my ($v, $precision, $point) = @_;
          return '-1.#IND' if $v != $v;
          return $v > 0 ? '1.#INF' : '-1.#INF' if $v == 9**9**9 || $v == -9**9**9;
          return '0' if $v == 0;
          my ($m, $e) = sprintf('%.' . ($precision - 1) . 'e', $v) =~ /^-?([\d.]+)e([-+]\d+)$/;
          (my $digits = $m) =~ s/\.//;
          $digits =~ s/0+$//;
          my $first = $e + 0;
          my $sign = $v < 0 ? '-' : '';
          my $n = length $digits;
          if ($first >= $precision || $n - 1 - $first > $precision) {
              return $sign . substr($digits, 0, 1) . ($n > 1 ? $point . substr($digits, 1) : '') . ($first < 0 ? 'E-' : 'E+') . sprintf('%02d', abs $first);
          }
          return $sign . '0' . $point . ('0' x (-$first - 1)) . $digits if $first < 0;
          return $sign . $digits . ('0' x ($first + 1 - $n)) if $n <= $first + 1;
          return $sign . substr($digits, 0, $first + 1) . $point . substr($digits, $first + 1);
      }
      """,
    [FloatCopySign] = """
      sub _ply_copysign {
          my ($mag, $sgn) = @_;
          my $mb = unpack('Q', pack('d', $mag)) & 9223372036854775807;
          my $sb = unpack('Q', pack('d', $sgn)) & 9223372036854775808;
          return unpack('d', pack('Q', $mb | $sb));
      }
      """,
    [FloatIsNormal] = """
      sub _ply_isnormal {
          my $e = (unpack('Q', pack('d', $_[0])) >> 52) & 0x7FF;
          return ($e > 0 && $e < 2047) ? 1 : 0;
      }
      """,
    [SwapEndian] = """
      sub _ply_endian_bytes {
          my ($bytes, $want_little) = @_;
          my $host_little = (unpack('C', pack('S', 1)) == 1) ? 1 : 0;
          return ($host_little == $want_little) ? $bytes : scalar reverse($bytes);
      }
      """,
    [RoundF32] = """
      sub _ply_round_f32 {
          return unpack('f', pack('f', $_[0]));
      }
      """,
    [IntToF32] = """
      sub _ply_int_to_f32 {
          my ($value) = @_;
          my $negative = $value < 0;
          my $magnitude = $negative ? -$value : $value;
          my $scale = 1;
          if ($magnitude >= 9007199254740992) {
              $magnitude = ($magnitude >> 11) | (($magnitude & 2047) != 0 ? 1 : 0);
              $scale = 2048;
          }
          my $rounded = unpack('f', pack('f', $magnitude)) * $scale;
          return unpack('f', pack('f', $negative ? -$rounded : $rounded));
      }
      """,
    [ArrayCopy] = """
      sub _ply_array_copy {
          my ($src, $si, $dst, $di, $len) = @_;
          die "IndexOutOfRange: invalid copy range\n"
              if $len < 0 || $si < 0 || $di < 0 || $si + $len > scalar(@$src) || $di + $len > scalar(@$dst);
          return if $len == 0;
          @$dst[$di .. $di + $len - 1] = @$src[$si .. $si + $len - 1];
          return;
      }
      """,
    [ArrayEq] = """
      sub _ply_array_eq {
          my ($left, $right) = @_;
          return 0 if scalar(@$left) != scalar(@$right);
          for my $i (0 .. $#$left) {
              return 0 if $left->[$i] != $right->[$i];
          }
          return 1;
      }
      """,
    [ViewSlice] = """
      sub _ply_view_slice {
          my ($view, $start, $len) = @_;
          my ($buf, $off, $vlen) = @$view;
          $len = $vlen - $start unless defined $len;
          die "ArgumentOutOfRange: slice out of range\n" if $start < 0 || $len < 0 || $start + $len > $vlen;
          return [$buf, $off + $start, $len];
      }
      """,
    [ViewCopy] = """
      sub _ply_view_copy {
          my ($src, $dst, $try_only) = @_;
          my ($sb, $so, $sl) = @$src;
          my ($db, $do, $dl) = @$dst;
          if ($sl > $dl) {
              return 0 if $try_only;
              die "ContractViolation: destination too short\n";
          }
          if ($sl > 0) {
              @$db[$do .. $do + $sl - 1] = @$sb[$so .. $so + $sl - 1];
          }
          return 1;
      }
      """,
    [ViewEqual] = """
      sub _ply_view_equal {
          my ($left, $right) = @_;
          my ($lb, $lo, $ll) = @$left;
          my ($rb, $ro, $rl) = @$right;
          return 0 if $ll != $rl;
          for my $i (0 .. $ll - 1) {
              my ($x, $y) = ($lb->[$lo + $i], $rb->[$ro + $i]);
              if ($x != $x && $y != $y) { next; }
              return 0 if $x != $y;
          }
          return 1;
      }
      """,
    [TrapKind] = """
      sub _trap_kind {
          my ($err) = @_;
          return $err->{kind} if ref($err) && UNIVERSAL::isa($err, 'HASH') && defined $err->{kind};
          return 'NullReference' if $err =~ /\ACan't use an undefined value as /;
          return 'DivideByZero' if $err =~ /\AIllegal (?:division|modulus) by zero\b/;
          return $1 if $err =~ /\A([A-Za-z_][A-Za-z0-9_]*):/;
          return 'User';
      }
      """,
    [TrapMessage] = """
      sub _trap_message {
          my ($err) = @_;
          return (defined $err->{message} ? $err->{message} : '') if ref($err) && UNIVERSAL::isa($err, 'HASH');
          if ($err =~ /\A[A-Za-z_][A-Za-z0-9_]*:\s*(.*)\z/s) {
              my $msg = $1;
              $msg =~ s/\r?\n\z//;
              return $msg;
          }
          my $msg = "$err";
          $msg =~ s/\r?\n\z//;
          return $msg;
      }
      """,
    [TrapMatches] = """
      sub _trap_matches {
          my ($err, $target) = @_;
          return 1 if $target eq 'Exception';
          my $kind = _trap_kind($err);
          return 1 if $kind eq $target;
          return 1 if $target eq 'ArithmeticException' && ($kind eq 'DivideByZero' || $kind eq 'Overflow');
          return 1 if $target eq 'ContractViolation' && $kind eq 'ArgumentOutOfRange';
          return 0;
      }
      """,
    [StrTrim] = """
      sub _ply_str_trim {
          my ($s, $mode) = @_;
          $s =~ s/\A\s+// if $mode == 0 || $mode == 1;
          $s =~ s/\s+\z// if $mode == 0 || $mode == 2;
          return $s;
      }
      """,
    [StrPad] = """
      sub _ply_str_pad {
          my ($s, $width, $fill, $at_start) = @_;
          my $need = $width - length($s);
          return $s if $need <= 0 || length($fill) == 0;
          my $pad = substr($fill x (int(($need + length($fill) - 1) / length($fill))), 0, $need);
          return $at_start ? $pad . $s : $s . $pad;
      }
      """,
    [TaskFromResult] = """
      sub _ply_task_from_result {
          my ($val) = @_;
          return { done => 1, value => $val };
      }
      """,
    [TaskAwait] = """
      sub _ply_await {
          my ($task) = @_;
          die $task->{error} if exists $task->{error};
          return $task->{value};
      }
      """,
    [TaskWhenAll] = """
      sub _ply_when_all {
          my ($is_void, @tasks) = @_;
          my @results;
          for my $t (@tasks) {
              return { done => 1, error => $t->{error} } if exists $t->{error};
              push @results, $t->{value} unless $is_void;
          }
          return $is_void ? { done => 1, value => undef } : { done => 1, value => \@results };
      }
      """,
    [RoundHalfUp] = """
      sub _ply_round_half_up {
          my ($v) = @_;
          return $v if $v != $v || $v == 9**9**9 || $v == -9**9**9;
          my $f = POSIX::floor($v);
          my $r = $v - $f >= 0.5 ? $f + 1 : $f;
          return $r == 0 && ($v < 0 || ($v == 0 && sprintf('%g', $v) eq '-0')) ? unpack('d', pack('Q', 9223372036854775808)) : $r;
      }
      """,
    [FixedEcma] = """
      sub _ply_fixed_ecma {
          my ($v, $digits) = @_;
          return _ply_format_float($v, 0, 0) if $v != $v || $v >= 1e21 || $v <= -1e21;
          my $sign = $v < 0 ? '-' : '';
          my $bits = unpack('Q', pack('d', abs($v)));
          my $exponent = $bits >> 52;
          my $mantissa = $bits & 4503599627370495;
          if ($exponent == 0) {
              $exponent = 1;
          } else {
              $mantissa += 4503599627370496;
          }
          my $shift = $exponent - 1075;
          my $n = Math::BigInt->new($mantissa)->bmul(Math::BigInt->new(10)->bpow($digits));
          if ($shift >= 0) {
              $n->blsft($shift);
          } else {
              my $q = $n->copy()->brsft(-$shift);
              my $r = $n->copy()->bsub($q->copy()->blsft(-$shift));
              $q->binc() if $r->blsft(1)->bcmp(Math::BigInt->new(1)->blsft(-$shift)) >= 0;
              $n = $q;
          }
          my $text = $n->bstr();
          $text = ('0' x ($digits + 1 - length($text))) . $text if length($text) <= $digits;
          return $sign . ($digits == 0 ? $text : substr($text, 0, length($text) - $digits) . '.' . substr($text, -$digits));
      }
      """,
    [FloatKey] = """
      sub _ply_float_key {
          my ($key) = @_;
          return 'NaN' if $key != $key;
          return '0' if $key == 0;
          return "$key" == $key ? "$key" : sprintf('%.17g', $key);
      }
      """,
    [ObjectKey] = """
      sub _ply_object_key {
          return defined $_[0] ? 0 + $_[0] : 0;
      }
      """,
    [KeyedOrder] = """
      # The order of a hash, kept until the hash is freed: the keys by slot, the slot of each key's text, the freed
      # slots and the number of insertions. A hash that comes from elsewhere starts in the order of its sorted keys.
      BEGIN {
          *Ply::Keyed::DESTROY = sub { delete $Ply::Keyed::order{0 + $_[0]}; } unless defined &Ply::Keyed::DESTROY;
      }
      sub _ply_keyed_order {
          my ($map) = @_;
          my $order = $Ply::Keyed::order{0 + $map};
          return $order if $order && keys(%{$order->[1]}) == keys(%$map);
          if (!$order) {
              bless $map, 'Ply::Keyed';
              $order = $Ply::Keyed::order{0 + $map} = [[], {}, [], 0];
          }
          my ($keys, $slots) = @$order;
          for my $text (grep { !exists $map->{$_} } keys %$slots) {
              $keys->[delete $slots->{$text}] = \0;
          }
          for my $text (sort grep { !exists $slots->{$_} } keys %$map) {
              $slots->{$text} = @$keys;
              push @$keys, $text;
          }
          return $order;
      }
      """,
    [Keyed] = """
      sub _ply_keyed {
          my ($map) = @_;
          _ply_keyed_order($map);
          return $map;
      }
      """,
    [KeyedAdd] = """
      sub _ply_keyed_add {
          my ($map, $key, $value, $text) = @_;
          my $order = _ply_keyed_order($map);
          my ($keys, $slots, $free) = @$order;
          my $slot = @$free ? pop @$free : @$keys;
          $keys->[$slot] = $key;
          $slots->{$text} = $slot;
          ++$order->[3];
          $map->{$text} = $value;
          return 1;
      }
      """,
    [KeyedRemove] = """
      sub _ply_keyed_remove {
          my ($map, $text, $reuse) = @_;
          return 0 unless exists $map->{$text};
          my ($keys, $slots, $free) = @{_ply_keyed_order($map)};
          my $slot = delete $slots->{$text};
          $keys->[$slot] = \0;
          push @$free, $slot if $reuse;
          delete $map->{$text};
          return 1;
      }
      """,
    [KeyedClear] = """
      sub _ply_keyed_clear {
          my ($map, $live) = @_;
          my ($keys, $slots, $free) = @{_ply_keyed_order($map)};
          @$keys = $live ? (\0) x @$keys : ();
          %$slots = ();
          @$free = ();
          %$map = ();
          return;
      }
      """,
    [HostWrite] = """
      sub _ply_host_write {
          my ($fh, $s) = @_;
          return unless defined $s;
          my $out = $s;
          if ($s =~ /[^\x00-\x7F]/) {
              my @units = map { ord } split //, $s;
              $out = '';
              for (my $i = 0; $i < @units; $i++) {
                  my $c = $units[$i];
                  if ($c >= 0xD800 && $c <= 0xDBFF && $i + 1 < @units && $units[$i + 1] >= 0xDC00 && $units[$i + 1] <= 0xDFFF) {
                      $c = 0x10000 + (($c - 0xD800) << 10) + ($units[++$i] - 0xDC00);
                  } elsif ($c >= 0xD800 && $c <= 0xDFFF) {
                      $c = 0xFFFD;
                  }
                  $out .= $c < 0x80 ? chr($c)
                      : $c < 0x800 ? chr(0xC0 | ($c >> 6)) . chr(0x80 | ($c & 0x3F))
                      : $c < 0x10000 ? chr(0xE0 | ($c >> 12)) . chr(0x80 | (($c >> 6) & 0x3F)) . chr(0x80 | ($c & 0x3F))
                      : chr(0xF0 | ($c >> 18)) . chr(0x80 | (($c >> 12) & 0x3F)) . chr(0x80 | (($c >> 6) & 0x3F)) . chr(0x80 | ($c & 0x3F));
              }
          }
          binmode $fh;
          print {$fh} $out;
          return;
      }
      """,
    // Standard streams of a byte per character (#3977).
    [HostWriteBytes] = """
      sub _ply_host_write_bytes {
          my ($fh, $s) = @_;
          return unless defined $s;
          die "codec can't encode a character above 255\n" if $s =~ /[^\x00-\xFF]/;
          binmode $fh;
          print {$fh} $s;
          return;
      }
      """,
    [HostPlatform] = """
      sub _ply_host_platform {
          return $^O eq 'MSWin32' ? 'windows' : $^O eq 'linux' ? 'linux' : $^O eq 'darwin' ? 'darwin' : 'other';
      }
      """,
    // The secure random bytes of the host (#2687) as a string, read from the system's /dev/urandom; a negative count overflows as an array's length does.
    [HostSecure] = """
      sub _ply_host_secure {
          my $n = $_[0];
          die "Overflow: negative array length\n" if $n < 0;
          return '' if $n == 0;
          open(my $fh, '<:raw', '/dev/urandom') or die "IoError: /dev/urandom: $!\n";
          my $data = '';
          while (length($data) < $n) {
              my $got = read($fh, $data, $n - length($data), length($data));
              die "IoError: /dev/urandom: $!\n" unless $got;
          }
          close($fh);
          return $data;
      }
      """,
    // The clocks of performance.now and Date.now (#2586) in nanoseconds, as the IR states them. The
    // monotonic clock is CLOCK_MONOTONIC where Time::HiRes has it and the wall clock where it has not;
    // the wall clock's seconds and microseconds stay integers, exact on a 64-bit perl.
    [HostMonotonicClock] = """
      sub _ply_host_monotonic_clock {
          require Time::HiRes;
          my $seconds = eval { Time::HiRes::clock_gettime(Time::HiRes::CLOCK_MONOTONIC()) };
          $seconds = Time::HiRes::time() unless defined $seconds;
          return int($seconds * 1000000000);
      }
      """,
    [HostWallClock] = """
      sub _ply_host_wall_clock {
          require Time::HiRes;
          my ($seconds, $microseconds) = Time::HiRes::gettimeofday();
          return $seconds * 1000000000 + $microseconds * 1000;
      }
      """,
    [ToUint32] = """
      sub _ply_to_uint32 {
          my $v = $_[0];
          return 0 if $v != $v || $v == 9**9**9 || $v == -9**9**9;
          $v = int($v);
          $v = POSIX::fmod($v, 4294967296) if $v >= 9223372036854775808 || $v <= -9223372036854775808;
          return $v & 0xFFFFFFFF;
      }
      """,
    [ToInt32] = """
      sub _ply_to_int32 {
          my $v = _ply_to_uint32($_[0]);
          return $v >= 2147483648 ? $v - 4294967296 : $v;
      }
      """,
    [ParseIntEcma] = """
      sub _ply_parse_int_ecma {
          my ($s, $radix) = @_;
          # 1 to 13 hex digits and nothing else at radix 16 are below 2^52, which hex() gives exactly (#3197); more than 8 are
          # "non-portable" to a perl of 32-bit integers, where hex() gives the double, exact below 2^53 as well.
          if (defined $radix && $radix == 16 && $s =~ /\A[0-9A-Fa-f]{1,13}\z/) {
              no warnings 'portable';
              return hex($s);
          }
          my $ws = "\t\n\x0B\f\r \x{A0}\x{1680}\x{2000}-\x{200A}\x{2028}\x{2029}\x{202F}\x{205F}\x{3000}\x{FEFF}";
          my $nan = unpack('d', pack('Q', 9221120237041090560));
          $s =~ s/\A[$ws]+//;
          my $negative = $s =~ s/\A([+-])// && $1 eq '-';
          my $strip = 1;
          if ($radix != 0) {
              return $nan if $radix < 2 || $radix > 36;
              $strip = $radix == 16;
          } else {
              $radix = 10;
          }
          $radix = 16 if $strip && $s =~ s/\A0[xX]//;
          my $class = $radix <= 10 ? '0-' . ($radix - 1)
              : '0-9a-' . chr(ord('a') + $radix - 11) . 'A-' . chr(ord('A') + $radix - 11);
          return $nan unless $s =~ /\A([$class]+)/;
          my $digits = $1;
          my $value;
          if ($radix == 10) {
              # perl's conversion of decimal digits rounds to the nearest double.
              $value = 0 + $digits;
          } else {
              $value = 0;
              for my $unit (split //, $digits) {
                  my $digit = $unit =~ /\d/ ? ord($unit) - 48 : ord(lc $unit) - 87;
                  if ($value >= 9007199254740992 / $radix) {
                      # Past 2^53 the digits are summed exactly and rounded once, as ECMA-262 asks for the radixes of powers of two.
                      require Math::BigInt;
                      my $big = Math::BigInt->new(0);
                      $big->bmul($radix)->badd($_ =~ /\d/ ? ord($_) - 48 : ord(lc $_) - 87) for split //, $digits;
                      $value = 0 + $big->bstr();
                      last;
                  }
                  $value = $value * $radix + $digit;
              }
          }
          # perl negates an integral zero to an integral zero: JavaScript's -0 is written out.
          return $value == 0 ? unpack('d', pack('Q', 9223372036854775808)) : -$value if $negative;
          return $value;
      }
      """,
    [ParseFloatEcma] = """
      sub _ply_parse_float_ecma {
          my ($s) = @_;
          my $ws = "\t\n\x0B\f\r \x{A0}\x{1680}\x{2000}-\x{200A}\x{2028}\x{2029}\x{202F}\x{205F}\x{3000}\x{FEFF}";
          $s =~ s/\A[$ws]+//;
          return $1 eq '-' ? -9**9**9 : 9**9**9 if $s =~ /\A([+-]?)Infinity/;
          return unpack('d', pack('Q', 9221120237041090560)) unless $s =~ /\A([+-]?(?:[0-9]+\.?[0-9]*|\.[0-9]+)(?:[eE][+-]?[0-9]+)?)/;
          my $text = $1;
          my $value = 0 + $text;
          return $text =~ /\A-/ && $value == 0 ? unpack('d', pack('Q', 9223372036854775808)) : $value;
      }
      """,
    [FormatRadix] = """
      sub _ply_format_radix {
          my ($v, $bits, $radix, $pad, $upper, $twos) = @_;
          my $negative = 0;
          if ($twos) {
              $v = $v & ((1 << $bits) - 1) if $bits < 64;
          } elsif ($v < 0) {
              $negative = 1;
              $v = ~$v + 1;
          }
          my $text;
          if ($radix == 16) {
              $text = sprintf('%x', $v);
          } elsif ($radix == 8) {
              $text = sprintf('%o', $v);
          } elsif ($radix == 2) {
              $text = sprintf('%b', $v);
          } else {
              $text = '';
              do {
                  my $digit = $v % $radix;
                  $text = substr('0123456789abcdefghijklmnopqrstuvwxyz', $digit, 1) . $text;
                  { use integer; $v = $v / $radix; }
              } while ($v > 0);
          }
          $text = ('0' x ($pad - length($text))) . $text if length($text) < $pad;
          $text = uc $text if $upper;
          return $negative ? '-' . $text : $text;
      }
      """,
    [BigNormal] = """
      sub _ply_bi_norm {
          my ($value) = @_;
          # The digits decide, as an overloaded comparison with a plain number would at many times the cost.
          my $digits = $value->length();
          return $value if $digits > 20;
          my $text = $value->bstr();
          if ($value->is_negative()) {
              return $value if $digits > 19 || ($digits == 19 && substr($text, 1) gt '9223372036854775807');
          } elsif ($digits == 20 && $text gt '18446744073709551615') {
              return $value;
          }
          return 0 + $text;
      }
      """,
    [Union] = """
      sub _ply_union {
          my ($value, $tag) = @_;
          die "InvalidCast: invalid cast\n" if $value->[0] != $tag;
          return $value->[1];
      }
      """,
    [UnionEquals] = """
      sub _ply_union_eq {
          my ($left, $right, @texts) = @_;
          my ($tag, $x, $y) = ($left->[0], $left->[1], $right->[1]);
          return 0 if $tag != $right->[0];
          return defined($x) || defined($y) ? 0 : 1 unless defined($x) && defined($y);
          return ((grep { $_ == $tag } @texts) ? $x eq $y : $x == $y) ? 1 : 0;
      }
      """,
    [BigCompare] = """
      sub _ply_bi_cmp {
          my ($left, $right) = @_;
          return $left <=> $right unless ref($left) || ref($right);
          # A Math::BigInt of more than 20 digits lies beyond every plain integer, so its sign decides.
          return $left->is_negative() ? -1 : 1 if !ref($right) && $left->length() > 20;
          return $right->is_negative() ? 1 : -1 if !ref($left) && $right->length() > 20;
          return (ref($left) ? $left : Math::BigInt->new($left))->bcmp(ref($right) ? $right : Math::BigInt->new($right));
      }
      """,
    [BigAdd] = """
      sub _ply_bi_add {
          my ($left, $right) = @_;
          unless (ref($left) || ref($right)) {
              my $sum = $left + $right;
              return $sum if $sum > -9223372036854775808 && $sum < 18446744073709549568;
          }
          return _ply_bi_sum($left, $right, 0);
      }
      """,
    [BigSubtract] = """
      sub _ply_bi_sub {
          my ($left, $right) = @_;
          unless (ref($left) || ref($right)) {
              my $difference = $left - $right;
              return $difference if $difference > -9223372036854775808 && $difference < 18446744073709549568;
          }
          return _ply_bi_sum($left, $right, 1);
      }
      """,
    [BigSubtractTwoTo64] = """
      sub _ply_bi_sub_2_64 {
          my ($value, $power) = @_;
          # x - 2^64, the second half of BigInt.asIntN(64, x) (#4027): of a plain integer at or above 2^63 the difference
          # is from -2^63 to -1, which two steps of perl's integer arithmetic compute exactly, with no Math::BigInt.
          return ($value - 9223372036854775808) - 9223372036854775808 if !ref($value) && $value >= 9223372036854775808;
          return _ply_bi_sub($value, $power);
      }
      """,
    [BigShiftLow] = """
      sub _ply_big_shift_low {
          my ($value, $count, $mask) = @_;
          # The low bits of a shift: perl's shift of a plain integer to the left keeps the low 64 of them, and one
          # of a value that is not negative to the right (a negative count) is exact.
          unless (ref($value)) {
              return ($value << $count) & $mask if $count >= 0 && $count < 64;
              return ($value >> -$count) & $mask if $count < 0 && $count > -64 && $value >= 0;
          }
          return _ply_bi_and(_ply_big_shift($value, $count), $mask);
      }
      """,
    [BigWrapAdd] = """
      sub _ply_bi_wrap_add {
          my ($left, $right, $mask) = @_;
          unless (ref($left) || ref($right)) {
              my $wrapped = do { use integer; $left + $right };
              return $wrapped & $mask;
          }
          return _ply_bi_and(_ply_bi_add($left, $right), $mask);
      }
      """,
    [BigWrapSubtract] = """
      sub _ply_bi_wrap_sub {
          my ($left, $right, $mask) = @_;
          unless (ref($left) || ref($right)) {
              my $wrapped = do { use integer; $left - $right };
              return $wrapped & $mask;
          }
          return _ply_bi_and(_ply_bi_sub($left, $right), $mask);
      }
      """,
    [BigWrapMultiply] = """
      sub _ply_bi_wrap_mul {
          my ($left, $right, $mask) = @_;
          unless (ref($left) || ref($right)) {
              my $wrapped = do { use integer; $left * $right };
              return $wrapped & $mask;
          }
          return _ply_bi_and(_ply_bi_mul($left, $right), $mask);
      }
      """,
    [BigMultiply] = """
      sub _ply_bi_mul {
          my ($left, $right) = @_;
          unless (ref($left) || ref($right)) {
              my $product = $left * $right;
              return $product if $product > -9223372036854775808 && $product < 18446744073709549568;
          }
          # The magnitudes are multiplied by the library itself: new, bmul and round cost several times its
          # multiply (#4057).
          our $_ply_bi_lib;
          my $lib = $_ply_bi_lib //= do { Math::BigInt->bzero(); Math::BigInt->config('lib') };
          my ($left_sign, $left_magnitude) = _ply_bi_parts($lib, $left);
          my ($right_sign, $right_magnitude) = _ply_bi_parts($lib, $right);
          return _ply_bi_of_mag($left_sign eq $right_sign ? '+' : '-', $lib->_mul($lib->_copy($left_magnitude), $right_magnitude));
      }
      """,
    [BigParts] = """
      sub _ply_bi_parts {
          my ($lib, $value) = @_;
          # The sign and the library magnitude of a value, a plain integer through _new (#4057, #4063). Math::BigInt
          # loads its library with its first value, which plain operands may not have made yet: the callers load it.
          # A plain operand that is no integer literal (an exponent) goes through new.
          return ($value->{sign}, $value->{value}) if ref($value);
          return ($1 ? '-' : '+', $lib->_new($2)) if "$value" =~ /^(-?)(\d+)\z/;
          my $big = Math::BigInt->new($value);
          return ($big->{sign}, $big->{value});
      }
      """,
    [BigSum] = """
      sub _ply_bi_sum {
          my ($left, $right, $negate) = @_;
          # A sum, or with $negate a difference, of the magnitudes in the library itself: new, badd, bsub and round
          # cost several times its add (#4063).
          our $_ply_bi_lib;
          my $lib = $_ply_bi_lib //= do { Math::BigInt->bzero(); Math::BigInt->config('lib') };
          my ($left_sign, $left_magnitude) = _ply_bi_parts($lib, $left);
          my ($right_sign, $right_magnitude) = _ply_bi_parts($lib, $right);
          $right_sign = $right_sign eq '+' ? '-' : '+' if $negate;
          return _ply_bi_of_mag($left_sign, $lib->_add($lib->_copy($left_magnitude), $right_magnitude)) if $left_sign eq $right_sign;
          my $order = $lib->_acmp($left_magnitude, $right_magnitude);
          return 0 if $order == 0;
          return $order > 0
              ? _ply_bi_of_mag($left_sign, $lib->_sub($lib->_copy($left_magnitude), $right_magnitude))
              : _ply_bi_of_mag($right_sign, $lib->_sub($lib->_copy($right_magnitude), $left_magnitude));
      }
      """,
    [BigOfMagnitude] = """
      sub _ply_bi_of_mag {
          my ($sign, $magnitude) = @_;
          # A sign and a magnitude of the library of Math::BigInt as a value, plain within the bounds of
          # _ply_bi_norm, which it reads off the digits of the magnitude (#4046, #4057).
          our $_ply_bi_lib;
          my $lib = $_ply_bi_lib //= Math::BigInt->config('lib');
          my $digits = $lib->_len($magnitude);
          if ($digits <= 20) {
              my $text = $lib->_str($magnitude);
              if ($sign eq '+' || $text eq '0') {
                  return 0 + $text if $digits < 20 || $text le '18446744073709551615';
              } elsif ($digits < 19 || ($digits == 19 && $text le '9223372036854775807')) {
                  return 0 + "-$text";
              }
          }
          return bless { sign => $sign, value => $magnitude }, 'Math::BigInt';
      }
      """,
    [BigAnd] = """
      sub _ply_bi_and {
          my ($left, $right) = @_;
          unless (ref($left) || ref($right)) {
              return $left & $right unless $left < 0 && $right < 0;
              use integer;
              return $left & $right;
          }
          return _ply_bi_norm(Math::BigInt->new($left) & $right);
      }
      """,
    [BigOr] = """
      sub _ply_bi_or {
          my ($left, $right) = @_;
          unless (ref($left) || ref($right)) {
              return $left | $right unless $left < 0 || $right < 0;
              use integer;
              return $left | $right;
          }
          return _ply_bi_norm(Math::BigInt->new($left) | $right);
      }
      """,
    [BigXor] = """
      sub _ply_bi_xor {
          my ($left, $right) = @_;
          unless (ref($left) || ref($right)) {
              return $left ^ $right unless ($left < 0) != ($right < 0);
              if ($left <= 9223372036854775807 && $right <= 9223372036854775807) {
                  use integer;
                  return $left ^ $right;
              }
          }
          return _ply_bi_norm(Math::BigInt->new($left) ^ $right);
      }
      """,
    [BigNegate] = """
      sub _ply_bi_neg {
          my ($value) = @_;
          return -$value if !ref($value) && $value > -9223372036854775808 && $value <= 9223372036854775807;
          return _ply_bi_norm(-Math::BigInt->new($value));
      }
      """,
    [BigNot] = """
      sub _ply_bi_not {
          my ($value) = @_;
          unless (ref($value) || $value > 9223372036854775807) {
              use integer;
              return ~$value;
          }
          return _ply_bi_norm(~Math::BigInt->new($value));
      }
      """,
    [BigText] = """
      sub _ply_bi_str {
          my ($value) = @_;
          return ref($value) ? $value->bstr() : "$value";
      }
      """,
    [BigToFloat] = """
      sub _ply_bi_to_f64 {
          my ($value) = @_;
          return unpack('d', pack('d', ref($value) ? $value->numify() : $value));
      }
      """,
    [BigDivide] = """
      sub _ply_big_divide {
          my ($left, $right, $remainder) = @_;
          die "DivideByZero: division by zero\n" if ref($right) ? $right->is_zero() : $right == 0;
          unless (ref($left) || ref($right) || $left > 9223372036854775807 || $right > 9223372036854775807
              || ($left == -9223372036854775808 && $right == -1)) {
              use integer;
              return $remainder ? $left % $right : $left / $right;
          }
          ($left, $right) = (ref($left) ? $left->copy() : Math::BigInt->new($left), ref($right) ? $right : Math::BigInt->new($right));
          # btdiv and btmod truncate towards zero, as the IR does, in place on the copy of the dividend (Math::BigInt 1.999717 on).
          return _ply_bi_norm($remainder ? $left->btmod($right) : $left->btdiv($right)) if $left->can('btmod');
          # An older Math::BigInt floors; the IR truncates towards zero, as the quotient of the magnitudes does.
          my ($quotient, $rest) = $left->copy()->babs()->bdiv($right->copy()->babs());
          if ($remainder) {
              return _ply_bi_norm($left->is_negative() ? $rest->bneg() : $rest);
          }
          return _ply_bi_norm($left->is_negative() != $right->is_negative() ? $quotient->bneg() : $quotient);
      }
      """,
    [BigShift] = """
      sub _ply_big_shift {
          my ($value, $count) = @_;
          unless (ref($value)) {
              if ($count < 0) {
                  return $value < 0 ? -1 : 0 if $count <= -64;
                  return $value >> -$count if $value >= 0;
                  use integer;
                  return $value >> -$count;
              }
              return $value << $count if $value >= 0 && $count < 64 && $value < (1 << (63 - $count)) * 2;
              if ($value < 0 && $count < 63 && $value >= -(1 << (62 - $count))) {
                  use integer;
                  return $value << $count;
              }
          }
          $value = Math::BigInt->new($value) unless ref($value);
          # The magnitude is shifted by the library itself: the methods of Math::BigInt check, copy and round
          # around one library call at several times its cost (#4046).
          our ($_ply_bi_lib, %_ply_bi_pow2);
          my $lib = $_ply_bi_lib //= Math::BigInt->config('lib');
          my $sign = $value->{sign};
          # The size of the value decides without any power of two: zero stays zero, and a magnitude of d digits is
          # below 2 ** (4 * d), so that a shift to the right by as many bits leaves 0 or -1.
          return 0 if $lib->_is_zero($value->{value});
          return $sign eq '+' ? 0 : -1 if $count < 0 && -$count >= 4 * $lib->_len($value->{value});
          my $magnitude = $lib->_copy($value->{value});
          # Math::BigInt::Calc keeps decimal limbs and works out 2 ** n for every binary shift: the power is
          # worked out once per count and the magnitude multiplied or divided by it (#4056). The powers of counts
          # beyond 4096 are not kept: a loop over ever larger counts would hold all of them.
          my $bits = abs $count;
          my $power = $_ply_bi_pow2{$bits};
          unless (defined $power) {
              $power = $lib->_pow($lib->_new(2), $lib->_new($bits));
              $_ply_bi_pow2{$bits} = $power if $bits <= 4096;
          }
          if ($count >= 0) {
              $magnitude = $lib->_mul($magnitude, $power);
          } elsif ($sign eq '+') {
              $magnitude = scalar $lib->_div($magnitude, $power);
          } else {
              # A shift of a negative value floors (#4028): x >> n is -(((-x - 1) >> n) + 1).
              $magnitude = $lib->_inc(scalar $lib->_div($lib->_dec($magnitude), $power));
          }
          return _ply_bi_of_mag($sign, $magnitude);
      }
      """,
    [BigToInteger] = """
      sub _ply_big_to_integer {
          my ($value, $bits, $signed, $trap, $type) = @_;
          if (!ref($value) && $bits == 64) {
              die "Overflow: conversion outside $type\n" if $trap && ($signed ? $value > 9223372036854775807 : $value < 0);
              return $value if $signed ? $value <= 9223372036854775807 : $value >= 0;
              return $signed ? unpack('q', pack('Q', $value)) : unpack('Q', pack('q', $value));
          }
          if (!ref($value)) {
              my $limit = 1 << $bits;
              my $low = $signed ? -($limit >> 1) : 0;
              die "Overflow: conversion outside $type\n" if $trap && ($value < $low || $value >= $low + $limit);
              my $bits_of = $value & ($limit - 1);
              return $signed && $bits_of >= ($limit >> 1) ? $bits_of - $limit : $bits_of;
          }
          my $limit = Math::BigInt->new(2)->bpow($bits);
          if ($trap) {
              my $low = $signed ? $limit->copy()->brsft(1)->bneg() : Math::BigInt->bzero();
              my $high = ($signed ? $limit->copy()->brsft(1) : $limit->copy())->bdec();
              die "Overflow: conversion outside $type\n" if $value < $low || $value > $high;
          }
          my $bits_of = $value->copy()->band($limit->copy()->bdec())->numify();
          return $bits_of unless $signed;
          return $bits == 64 ? unpack('q', pack('Q', $bits_of)) : $bits_of >= (1 << ($bits - 1)) ? $bits_of - (1 << $bits) : $bits_of;
      }
      """,
    [FloatToBig] = """
      sub _ply_float_to_big {
          my ($value) = @_;
          # Below 2^53 in magnitude int truncates exactly to a plain integer; NaN fails both comparisons.
          return int($value) if $value > -9007199254740992 && $value < 9007199254740992;
          die "Overflow: conversion outside bigint\n" if $value != $value || $value == 9**9**9 || $value == -9**9**9;
          my $whole = sprintf('%.0f', $value < 0 ? POSIX::ceil($value) : POSIX::floor($value));
          return $value > -9223372036854775808 && $value < 18446744073709551616 ? 0 + $whole : Math::BigInt->new($whole);
      }
      """,
    [FormatFloat] = """
      sub _ply_format_float {
          my ($v, $dotnet, $is_f32) = @_;
          return 'NaN' if $v != $v;
          return ($v < 0 ? '-Infinity' : 'Infinity') if $v == 9**9**9 || $v == -9**9**9;
          return (($dotnet && _ply_signbit($v)) ? '-0' : '0') if $v == 0;
          if ($dotnet || $is_f32) {
              my $s = sprintf($is_f32 ? '%.7g' : '%.15g', $v);
              if ($dotnet) {
                  $s =~ s/e/E/;
              } else {
                  $s =~ s/e([+-])0+(\d)/e$1$2/;
              }
              return $s;
          }
          # ECMA-262 Number::toString: the shortest digits that read back as the same double. Fifteen
          # digits read back whenever fewer do (DBL_DIG), except below the normal range.
          my $sign = $v < 0 ? '-' : '';
          my $a = abs($v);
          my $m;
          for my $p (($a < 2.2250738585072014e-308 ? 0 : 14) .. 16) {
              $m = sprintf('%.*e', $p, $a);
              last if $m == $a;
          }
          my ($lead, $rest, $e) = $m =~ /^(\d)\.?(\d*)e([-+]\d+)$/;
          my $digits = $lead . $rest;
          $digits =~ s/0+$//;
          my ($k, $n) = (length($digits), $e + 1);
          return $sign . $digits . ('0' x ($n - $k)) if $k <= $n && $n <= 21;
          return $sign . substr($digits, 0, $n) . '.' . substr($digits, $n) if 0 < $n && $n <= 21;
          return $sign . '0.' . ('0' x -$n) . $digits if -6 < $n && $n <= 0;
          return $sign . $lead . ($k > 1 ? '.' . substr($digits, 1) : '') . 'e' . ($n > 0 ? '+' : '-') . abs($n - 1);
      }
      """
  };

  public static HelperText Descriptor(string name)
    => new(name, name, EmittedHelper.OwnLicence, EmittedHelper.OriginOf(OriginFolder), Bodies[name]);

}
