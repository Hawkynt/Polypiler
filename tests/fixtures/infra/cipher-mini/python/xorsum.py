# A stand-in translation of algorithms/checksum/xorsum.js to Python, of the form the harness of
# polypiler-tooling cipher kat reaches a translation through: a list of the module that holds the
# registered algorithms, create_instance, feed and result, and the members in snake_case. The methods
# take_* check that the driver gives each recorded value as the type the annotation states.
# Written for the tests of #2433.
from __future__ import annotations


def _expect(value: object, kind: type, name: str) -> None:
    if type(value) is not kind:
        raise TypeError(name + " is " + type(value).__name__ + ", not " + kind.__name__)


class Algorithm:
    def __init__(self) -> None:
        self.name = ""

    def create_instance(self, is_inverse: bool) -> IAlgorithmInstance:
        raise Exception("CreateInstance() not implemented")


class IAlgorithmInstance:
    def __init__(self) -> None:
        self.input = []
        self.offset = 0

    def feed(self, data: list[int]) -> None:
        for i in range(len(data)):
            self.input.append(data[i])

    def result(self) -> list[int]:
        raise Exception("Result() not implemented")


class XorSum(Algorithm):
    def __init__(self, name: str, seed: int) -> None:
        super().__init__()
        self.name = name
        self.seed = seed

    def create_instance(self, is_inverse: bool) -> XorSumInstance:
        _expect(is_inverse, bool, "is_inverse")
        return XorSumInstance(self)


class XorSumInstance(IAlgorithmInstance):
    def __init__(self, algorithm: XorSum) -> None:
        super().__init__()
        self.seed = algorithm.seed
        self.key = 0
        self.turns = 0.0
        self.width = 0
        self.flag = False
        self._mask = None
        self._offset = 0

    def set_key(self, key: int) -> None:
        self.key = key & 0xFF

    def explode(self) -> None:
        raise Exception("boom")

    @property
    def mask(self) -> list[int]:
        return self._mask

    @mask.setter
    def mask(self, mask: list[int] | None) -> None:
        self._mask = mask

    @property
    def offset_2(self) -> int:
        return self._offset

    @offset_2.setter
    def offset_2(self, offset: int) -> None:
        _expect(offset, int, "offset")
        self._offset = offset

    @property
    def size(self) -> int:
        return 0

    def take_numbers(self, whole: int, fraction: float, flag: bool, text: str, big: int, nothing: list[int] | None) -> None:
        _expect(whole, int, "whole")
        _expect(fraction, float, "fraction")
        _expect(flag, bool, "flag")
        _expect(text, str, "text")
        _expect(big, int, "big")
        if nothing is not None:
            raise TypeError("nothing is not None")
        self.key ^= whole ^ int(fraction * 2) ^ len(text) ^ (big & 0xFF)

    def take_sequences(self, data: bytes, buffer: bytearray, words: tuple[int, ...], rows: list[list[int]], reals: list[float]) -> None:
        _expect(data, bytes, "data")
        _expect(buffer, bytearray, "buffer")
        _expect(words, tuple, "words")
        _expect(rows[0], list, "rows[0]")
        _expect(rows[0][0], int, "rows[0][0]")
        _expect(reals[0], float, "reals[0]")
        self.key ^= data[0] ^ buffer[0] ^ words[0] ^ rows[0][0] ^ int(reals[0])

    def take_anything(self, value, other: object) -> None:
        self.key ^= int(value) ^ int(other)

    def take_cipher(self, cipher: XorSumInstance) -> None:
        _expect(cipher, XorSumInstance, "cipher")
        self.key ^= cipher.key

    def result(self) -> list[int]:
        _expect(self.turns, float, "turns")
        _expect(self.width, int, "width")
        _expect(self.flag, bool, "flag")
        total = self.seed ^ self.key ^ int(self.turns) ^ self.width ^ (1 if self.flag else 0) ^ self._offset
        if self._mask is not None:
            _expect(self._mask, list, "mask")
            total ^= self._mask[0]
        for i in range(len(self.input)):
            total = (total ^ self.input[i]) & 0xFF
        return [total]


_algorithms: list[Algorithm] = []
_algorithms.append(XorSum("XorSum-0", 0))
_algorithms.append(XorSum("XorSum-7", 7))
