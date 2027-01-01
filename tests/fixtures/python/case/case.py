"""str.lower, upper and casefold (#1835), each called on every int from -3 to 12.

text(n) picks an input: ASCII, Greek with a capital sigma at the end of a word, inside one, alone,
before and after a case-ignorable mark, the special mappings of one code point to several (sharp s,
ligatures, dotted capital I, n preceded by apostrophe), titlecase digraphs, Cherokee, which casefold
maps to upper case, Deseret beyond the BMP, and a lone surrogate.
"""


def text(n: int) -> str:
    if n == -3:
        return ""
    if n == -2:
        return "Hello, World! 123"
    if n == -1:
        return "ΟΔΟΣ ΣΑ Σ ΑΣ."
    if n == 0:
        return "ß ẞ ﬃ İ ŉ ǰ"
    if n == 1:
        return "ǅǄǆ ǈ"
    if n == 2:
        return "Straße ΣΑΣ"
    if n == 3:
        return "ᎠᎡ ꭰꭱ"
    if n == 4:
        return "\U00010400\U00010428x"
    if n == 5:
        return "AΣ́b AΣ́"
    if n == 6:
        return "aͅΣ ͅΣ"
    if n == 7:
        return "Σ' a'Σ' 1Σ"
    if n == 8:
        return "ΑΣ\U0001F600 \U0001D400Σ"
    if n == 9:
        return "a\ud800Σ"
    if n == 10:
        return "ﬀ ΐ ΰ ᾳ ᾼ"
    if n == 11:
        return "Ǆungla ǅ"
    return "ÀÉÎõü ĲĳŸÿ"


def lower(n: int) -> str:
    return text(n).lower()


def upper(n: int) -> str:
    return text(n).upper()


def casefold(n: int) -> str:
    return text(n).casefold()


def round_trip(n: int) -> str:
    return text(n).upper().lower()


def caseless_equal(n: int) -> bool:
    return text(n).casefold() == text(n).upper().casefold()


def lengths(n: int) -> int:
    s = text(n)
    return len(s.upper()) * 100 + len(s.lower()) * 10 + len(s.casefold()) - len(s) * 111


def literal(n: int) -> str:
    word = "ΣΊΣΥΦΟΣ"
    return word.lower() + str(n).upper() + "MASSE".casefold()
