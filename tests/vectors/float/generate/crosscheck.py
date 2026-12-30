#!/usr/bin/env python3
"""Re-derives the reference vectors of tests/vectors/float with mpmath, an oracle that shares no code with
GNU MPFR, which computed them.

Usage: crosscheck.py [--sample N] [--jobs N] [--self-test] [file ...]

For every record of a finite result whose operands are finite, the exact value is evaluated twice,
with 400 and with 800 bits of working precision, and rounded to the format in integer arithmetic (ties
to even, subnormals included). The two evaluations must agree on the rounded result, on the neighbour
towards zero and on the first 12 digits of the position of the exact value between the neighbours;
otherwise the input is reported as "precision check failed for <function>(<input>)". The agreed value
must then reproduce the record: the same correctly rounded result, and the committed position <frac>
within 1e-12 of the one mpmath places the exact value at. A zero is checked without its sign, and a NaN
as a NaN. Records of an infinite or NaN operand, and inputs mpmath does not evaluate (logbase of base 1),
follow IEEE 754-2019 section 9.2 and are counted as not re-derived, as are atan2 of a zero y, whose result the sign of zero decides. An exact value both
runs place on a midpoint, which only MPFR's ternary value can resolve, must have the same neighbours. Exit status 0 when every record
agrees, 1 otherwise.

--self-test replaces the 800-bit evaluation by one of 60 bits on the hard cases of exp.f64.txt: the
check must then fail and name the input, so a precision check that cannot fail is caught.

mpmath is BSD-3-Clause, pinned as the toolchain key mpmath of tooling/toolchains.lock; it is used as a
tool and not shipped.
"""
import argparse
import fractions
import multiprocessing
import os
import struct
import sys

import mpmath
from mpmath import mpf

HERE = os.path.dirname(os.path.abspath(__file__))
FOLDER = os.path.dirname(HERE)
PRECISIONS = (400, 800)
DIGITS = 1e-12


class Format:
    def __init__(self, width, p, emin, emax):
        self.width, self.p, self.emin, self.emax = width, p, emin, emax
        self.qmin = emin - p + 1
        self.sign = 1 << (width - 1)
        self.infinity = ((1 << (width - p)) - 1) << (p - 1)

    def value(self, bits):
        if self.width == 64:
            return struct.unpack('<d', struct.pack('<Q', bits))[0]
        return struct.unpack('<f', struct.pack('<I', bits))[0]

    def bits(self, steps, q):
        """The bits of steps * 2^q, steps < 2^p, q >= qmin; steps = 2^p carries into the next binade."""
        if steps < (1 << (self.p - 1)):
            return steps
        return ((q - self.qmin) << (self.p - 1)) + steps


F32 = Format(32, 24, -126, 127)
F64 = Format(64, 53, -1022, 1023)


def place(fmt, negative, man, exp):
    """Rounds the finite non-zero value (-1)^negative * man * 2^exp: ('inexact', result, lo, frac) with lo the
    neighbour towards zero and frac the position of the value above it, or ('exact', bits) or ('inf', bits)."""
    sign = fmt.sign if negative else 0
    exponent = exp + man.bit_length()                 # the magnitude is in [2^(exponent-1), 2^exponent)
    if exponent > fmt.emax + 1:
        return ('inf', sign | fmt.infinity)
    q = max(exponent - fmt.p, fmt.qmin)
    shift = q - exp                                   # value / 2^q = man / 2^shift
    if shift <= 0:
        return ('exact', sign | fmt.bits(man << -shift, q))
    if shift > man.bit_length() + 200:                # below 2^-200 of the smallest subnormal
        steps, frac = 0, fractions.Fraction(0)
        tiny = True
    else:
        steps = man >> shift
        frac = fractions.Fraction(man - (steps << shift), 1 << shift)
        tiny = False
    if frac == 0 and not tiny:
        return ('exact', sign | fmt.bits(steps, q))
    lo = fmt.bits(steps, q)
    hi = fmt.bits(steps + 1, q)
    up = frac > fractions.Fraction(1, 2) or (frac == fractions.Fraction(1, 2) and steps % 2 == 1)
    return ('inexact', sign | (hi if up else lo), sign | lo, float(frac))


def place_mpf(fmt, x):
    sign, man, exp, _ = x._mpf_
    return place(fmt, bool(sign), int(man), int(exp))


def place_rational(fmt, value):
    """A rational whose denominator is a power of two, as fma and remainder of binary operands give."""
    negative = value < 0
    value = -value if negative else value
    denominator = value.denominator
    return place(fmt, negative, value.numerator, -(denominator.bit_length() - 1))


def nan_or_real(x):
    if isinstance(x, mpmath.mpc):
        if x.imag != 0:
            return None
        x = x.real
    if mpmath.isnan(x):
        return None
    return x


def real_root(x, n):
    if n == 0:
        return mpf('nan')
    if x < 0 and n % 2 == 0:
        return mpf('nan')
    r = mpmath.root(abs(x), abs(n))
    r = -r if x < 0 else r
    return 1 / r if n < 0 else r


def signed_zero():
    """atan2(+-0, x) is +-0 or +-pi by the sign of x's zero (IEEE 754-2019 9.2.1); mpmath has no signed zero."""
    raise ValueError('signed zero')


FUNCTIONS = {
    'sin': mpmath.sin, 'cos': mpmath.cos, 'tan': mpmath.tan,
    'asin': mpmath.asin, 'acos': mpmath.acos, 'atan': mpmath.atan,
    'atan2': lambda y, x: signed_zero() if y == 0 else mpmath.atan2(y, x),
    'sinh': mpmath.sinh, 'cosh': mpmath.cosh, 'tanh': mpmath.tanh,
    'asinh': mpmath.asinh, 'acosh': mpmath.acosh, 'atanh': mpmath.atanh,
    'exp': mpmath.exp, 'exp2': lambda x: mpmath.power(2, x), 'exp10': lambda x: mpmath.power(10, x), 'expm1': mpmath.expm1,
    'log': mpmath.log, 'log2': lambda x: mpmath.log(x, 2), 'log10': mpmath.log10, 'log1p': mpmath.log1p,
    'logbase': lambda x, b: mpf('nan') if x < 0 or b < 0 else mpmath.log(x) / mpmath.log(b),
    'pow': mpmath.power,
    'cbrt': lambda x: -mpmath.cbrt(-x) if x < 0 else mpmath.cbrt(x),
    'hypot': mpmath.hypot,
    'rsqrt': lambda x: 1 / mpmath.sqrt(x),
    'rootn': real_root,
    'sqrt': mpmath.sqrt,
}


def exact_rational(function, operands):
    """fma and remainder in exact rational arithmetic; None for the others."""
    if function == 'fma':
        a, b, c = operands
        return a * b + c
    if function == 'remainder':
        x, y = operands
        if y == 0:
            return None
        n = round(x / y)                                # ties to even
        return x - n * y
    return None


def canonical(fmt, placed):
    """('value', bits, d, lo) with d the signed position of the exact value from the rounded result, in units
    of the spacing of the interval it lies in; a zero without its sign."""
    if placed[0] == 'inexact':
        _, result, lo, frac = placed
        d = frac if result == lo else frac - 1
    else:
        result, lo, d = placed[1], placed[1], 0.0
    if result & ~fmt.sign == 0:
        result = 0
    return ('value', result, d, lo)


def evaluate(function, fmt, operands, precision):
    """The rounded value at a working precision: ('nan',) or ('value', bits, d, lo)."""
    if function in ('fma', 'remainder'):
        value = exact_rational(function, [fractions.Fraction(fmt.value(b)) for b in operands])
        if value is None:
            return ('nan',)
        return ('value', 0, 0.0, 0) if value == 0 else canonical(fmt, place_rational(fmt, value))
    with mpmath.workprec(precision):
        args = [mpf(fmt.value(b)) for b in operands] if function != 'rootn' else [mpf(fmt.value(operands[0])), operands[1]]
        x = nan_or_real(FUNCTIONS[function](*args))
        if x is None:
            return ('nan',)
        if mpmath.isinf(x):
            infinity = (fmt.sign if x < 0 else 0) | fmt.infinity
            return ('value', infinity, 0.0, infinity)
        if x == 0:
            return ('value', 0, 0.0, 0)
        return canonical(fmt, place_mpf(fmt, x))


def committed(fmt, record):
    """The record in the form of evaluate."""
    if record['kind'] == 'nan':
        return ('nan',)
    if record['kind'] == 'exact':
        return canonical(fmt, ('exact', record['result']))
    return canonical(fmt, ('inexact', record['result'], record['lo'], record['frac']))


def agree(a, b):
    """The same rounded value and position; on a midpoint, where the working precision cannot tell the side
    of the exact value and the rounding of the tie decides, the same neighbours."""
    if a[0] != b[0] or a[0] == 'nan':
        return a[0] == b[0]
    if abs(abs(a[2]) - 0.5) < DIGITS and abs(abs(b[2]) - 0.5) < DIGITS:
        return a[3] == b[3]
    return a[1] == b[1] and abs(a[2] - b[2]) < DIGITS


def parse(path):
    name = os.path.basename(path)
    function, width = name.split('.')[0], name.split('.')[1]
    fmt = F64 if width == 'f64' else F32
    records = []
    with open(path, encoding='utf-8') as handle:
        for number, line in enumerate(handle, 1):
            if line.startswith('#'):
                continue
            fields = line.split()
            k = next(i for i, f in enumerate(fields) if f in ('exact', 'nan', 'inexact'))
            operands = [int(f) if function == 'rootn' and i == 1 else int(f, 16) for i, f in enumerate(fields[1:k - 1])]
            record = {'line': number, 'group': fields[0], 'operands': operands, 'result': int(fields[k - 1], 16), 'kind': fields[k]}
            if fields[k] == 'inexact':
                record['lo'] = int(fields[k + 1], 16)
                record['frac'] = float(fields[k + 2])
            records.append(record)
    return function, fmt, records


def finite_operands(function, fmt, operands):
    floats = operands if function != 'rootn' else operands[:1]
    return all((b & ~fmt.sign) < fmt.infinity for b in floats)


def describe(function, fmt, operands):
    digits = fmt.width // 4
    return '%s(%s)' % (function, ', '.join(str(b) if function == 'rootn' and i == 1 else '0x%0*x' % (digits, b) for i, b in enumerate(operands)))


def check_file(arguments):
    path, sample, precisions, only = arguments
    function, fmt, records = parse(path)
    if only:
        records = [r for r in records if r['group'] == only]
    if sample:
        records = [r for i, r in enumerate(records) if r['group'] in ('special', 'edge') or i % max(1, len(records) // sample) == 0]
    checked = skipped = 0
    failures = []
    for record in records:
        operands = record['operands']
        if not finite_operands(function, fmt, operands):
            skipped += 1
            continue
        try:
            low = evaluate(function, fmt, operands, precisions[0])
            high = evaluate(function, fmt, operands, precisions[1])
        except (ZeroDivisionError, ValueError):
            skipped += 1
            continue
        if not agree(low, high):
            failures.append('precision check failed for %s' % describe(function, fmt, operands))
            continue
        checked += 1
        if not agree(committed(fmt, record), high):
            failures.append('%s line %d: mpmath gives %s for %s' % (os.path.basename(path), record['line'], format_value(fmt, high), describe(function, fmt, operands)))
    return os.path.basename(path), checked, skipped, failures


def format_value(fmt, value):
    if value[0] == 'nan':
        return 'a NaN'
    return '0x%0*x at %+.15f ULP from the exact value' % (fmt.width // 4, value[1], -value[2])


def main():
    parser = argparse.ArgumentParser(description=__doc__.split('\n')[0])
    parser.add_argument('files', nargs='*', help='vector files; all of tests/vectors/float when none')
    parser.add_argument('--sample', type=int, default=0, help='about N records per file, every special and edge record included')
    parser.add_argument('--jobs', type=int, default=os.cpu_count() or 1)
    parser.add_argument('--self-test', action='store_true', help='evaluate the hard cases of exp.f64.txt at 400 and 60 bits; must fail')
    options = parser.parse_args()

    precisions, only = PRECISIONS, None
    files = options.files or sorted(os.path.join(FOLDER, f) for f in os.listdir(FOLDER) if f.endswith(('.f32.txt', '.f64.txt')))
    if options.self_test:
        precisions, only = (400, 60), 'worst'
        files = [os.path.join(FOLDER, 'exp.f64.txt')]

    print('mpmath %s, python %s, precisions %d and %d bits' % (mpmath.__version__, sys.version.split()[0], precisions[0], precisions[1]))
    work = [(path, options.sample, precisions, only) for path in files]
    if options.jobs > 1 and len(work) > 1:
        with multiprocessing.Pool(options.jobs) as pool:
            results = pool.map(check_file, work, chunksize=1)
    else:
        results = [check_file(item) for item in work]

    failed = 0
    for name, checked, skipped, failures in results:
        print('%s: %d re-derived, %d not re-derived, %d disagree' % (name, checked, skipped, len(failures)))
        for failure in failures[:20]:
            print('  ' + failure)
        failed += len(failures)
    print('total: %d re-derived, %d not re-derived, %d disagree' % (sum(r[1] for r in results), sum(r[2] for r in results), failed))
    return 1 if failed else 0


if __name__ == '__main__':
    sys.exit(main())
