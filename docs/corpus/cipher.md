# Cipher corpus

Every algorithm file of `Cipher/algorithms` of `Hawkynt/Hawkynt.github.io` at `48928fc1013dc7d3d42f76b05d0f200dbae23dd1`, translated from
JavaScript and checked on the known-answer tests the file itself carries (#1365). Written by
`polypiler-tooling cipher kat --all --targets csharp,rust,python,perl --report docs/corpus/cipher.md` from the golden files of
`tests/fixtures/corpus/cipher`, which node records with `tooling/cipher/record-kats.mjs`.

## Summary

| Target | Files | Translated | Built and run | Every checked KAT passes | KATs failing in translated files |
| --- | ---: | ---: | ---: | ---: | ---: |
| csharp | 933 | 813 | 806 | 804 | 5 |
| rust | 933 | 739 | 713 | 702 | 77 |
| python | 933 | 813 | 805 | 804 | 2 |
| perl | 933 | 805 | 797 | 794 | 16 |

4958 known-answer tests in 933 files, 4928 of them checkable on a translation (node passes it, every value is data and the result is bytes; without an expected result node's own, where it is the same on every run).

## Refusal reasons

The first diagnostic of every refused file, the quoted names left out, by how many files it blocks.

### csharp

| Files | First diagnostic |
| ---: | --- |
| 7 | PLY1102: 'typeof of globalThis, whose kind is not known' is not supported yet |
| 6 | PLY1101: parameter '…' of '…' has no supported JSDoc type |
| 5 | PLY1102: 'the accessor key of the type uint8 list over a field of the type float64' is not supported yet |
| 3 | PLY1102: 'a call of ….push' is not supported yet |
| 3 | PLY1102: 'float64[] list where float64 list list is expected' is not supported yet |
| 3 | PLY1105: 'test' holds both { text, uri, key, nonce, input, associatedData, expected } and { text, uri, key, nonce, input, associatedData, expected } |
| 2 | PLY1102: 'ML_DSA_44' is not supported yet |
| 2 | PLY1102: 'null' is not supported yet |
| 2 | PLY1102: 'split with a regular expression' is not supported yet |
| 2 | PLY1102: 'uint8 view where uint8[] is expected' is not supported yet |
| 2 | PLY1105: '_subKeys' holds both TripleDESSubKeys and { k1, k2, k3 } |
| 1 | PLY0100: ill-typed IR in '…': ListGet is applied to a value of the type list<f64>[], which is no list |
| 1 | PLY1102: '& on bigint and number' is not supported yet |
| 1 | PLY1102: '&& on uint8[] and boolean' is not supported yet |
| 1 | PLY1102: ''redoc2Tables', a { perm, sub, inv, encl } that may be null' is not supported yet |
| 79 | 79 other reasons |

### rust

| Files | First diagnostic |
| ---: | --- |
| 20 | PLY1560: exception region in the function '…' cannot be emitted under the trap policy '…': 'a catch of a class a trap belongs to, around code that may trap' is not supported by the Rust backend |
| 12 | PLY1550: 'a collection held by two variables' cannot be expressed in Rust profile '…' (in the function '…') |
| 7 | PLY1102: 'typeof of globalThis, whose kind is not known' is not supported yet |
| 7 | PLY1550: 'a global array used as a whole' cannot be expressed in Rust profile '…' (in the function '…') |
| 6 | PLY1101: parameter '…' of '…' has no supported JSDoc type |
| 5 | PLY1102: 'the accessor key of the type uint8 list over a field of the type float64' is not supported yet |
| 5 | PLY1550: 'Host' cannot be expressed in Rust profile '…' (in the function '…') |
| 5 | PLY1550: 'a global array of the type i16[] without a first value of a known length' cannot be expressed in Rust profile '…' (in the global '…') |
| 3 | PLY1102: 'a call of ….push' is not supported yet |
| 3 | PLY1102: 'float64[] list where float64 list list is expected' is not supported yet |
| 3 | PLY1105: 'test' holds both { text, uri, key, nonce, input, associatedData, expected } and { text, uri, key, nonce, input, associatedData, expected } |
| 3 | PLY1550: 'a list of arrays other places hold, whose rows are written' cannot be expressed in Rust profile '…' (in the function '…') |
| 3 | PLY1550: 'a variable that names a field's array where the function touches the field otherwise while it lives' cannot be expressed in Rust profile '…' (in the function '…') |
| 2 | PLY1102: 'ML_DSA_44' is not supported yet |
| 2 | PLY1102: 'null' is not supported yet |
| 108 | 102 other reasons |

### python

| Files | First diagnostic |
| ---: | --- |
| 7 | PLY1102: 'typeof of globalThis, whose kind is not known' is not supported yet |
| 6 | PLY1101: parameter '…' of '…' has no supported JSDoc type |
| 5 | PLY1102: 'the accessor key of the type uint8 list over a field of the type float64' is not supported yet |
| 3 | PLY1102: 'a call of ….push' is not supported yet |
| 3 | PLY1102: 'float64[] list where float64 list list is expected' is not supported yet |
| 3 | PLY1105: 'test' holds both { text, uri, key, nonce, input, associatedData, expected } and { text, uri, key, nonce, input, associatedData, expected } |
| 2 | PLY1102: 'ML_DSA_44' is not supported yet |
| 2 | PLY1102: 'null' is not supported yet |
| 2 | PLY1102: 'split with a regular expression' is not supported yet |
| 2 | PLY1102: 'uint8 view where uint8[] is expected' is not supported yet |
| 2 | PLY1105: '_subKeys' holds both TripleDESSubKeys and { k1, k2, k3 } |
| 1 | PLY0100: ill-typed IR in '…': ListGet is applied to a value of the type list<f64>[], which is no list |
| 1 | PLY1102: '& on bigint and number' is not supported yet |
| 1 | PLY1102: '&& on uint8[] and boolean' is not supported yet |
| 1 | PLY1102: ''redoc2Tables', a { perm, sub, inv, encl } that may be null' is not supported yet |
| 79 | 79 other reasons |

### perl

| Files | First diagnostic |
| ---: | --- |
| 8 | PLY1751: operation '…' cannot be emitted as Perl |
| 7 | PLY1102: 'typeof of globalThis, whose kind is not known' is not supported yet |
| 6 | PLY1101: parameter '…' of '…' has no supported JSDoc type |
| 5 | PLY1102: 'the accessor key of the type uint8 list over a field of the type float64' is not supported yet |
| 3 | PLY1102: 'a call of ….push' is not supported yet |
| 3 | PLY1102: 'float64[] list where float64 list list is expected' is not supported yet |
| 3 | PLY1105: 'test' holds both { text, uri, key, nonce, input, associatedData, expected } and { text, uri, key, nonce, input, associatedData, expected } |
| 2 | PLY1102: 'ML_DSA_44' is not supported yet |
| 2 | PLY1102: 'null' is not supported yet |
| 2 | PLY1102: 'split with a regular expression' is not supported yet |
| 2 | PLY1102: 'uint8 view where uint8[] is expected' is not supported yet |
| 2 | PLY1105: '_subKeys' holds both TripleDESSubKeys and { k1, k2, k3 } |
| 1 | PLY0100: ill-typed IR in '…': ListGet is applied to a value of the type list<f64>[], which is no list |
| 1 | PLY1102: '& on bigint and number' is not supported yet |
| 1 | PLY1102: '&& on uint8[] and boolean' is not supported yet |
| 80 | 80 other reasons |

## Files

| File | KATs checkable / all | csharp | rust | python | perl |
| --- | ---: | --- | --- | --- | --- |
| `aead/ace.js` | 8 / 8 | 8 / 8 pass | 8 / 8 pass | 8 / 8 pass | 8 / 8 pass |
| `aead/aes-ccm.js` | 4 / 4 | refused: PLY1102: 'the accessor key of the type float64 list over a field of the type float64' is not supported yet | refused: PLY1102: 'the accessor key of the type float64 list over a field of the type float64' is not supported yet | refused: PLY1102: 'the accessor key of the type float64 list over a field of the type float64' is not supported yet | refused: PLY1102: 'the accessor key of the type float64 list over a field of the type float64' is not supported yet |
| `aead/ascon.js` | 10 / 10 | 10 / 10 pass | 10 / 10 pass | 10 / 10 pass | 10 / 10 pass |
| `aead/chacha20-poly1305.js` | 3 / 3 | 3 / 3 pass | 3 / 3 pass | 3 / 3 pass | 3 / 3 pass |
| `aead/comet-cham.js` | 7 / 7 | refused: PLY1105: 'test' holds both { text, uri, key, nonce, input, associatedData, expected } and { text, uri, key, nonce, input, associatedData, expected } | refused: PLY1105: 'test' holds both { text, uri, key, nonce, input, associatedData, expected } and { text, uri, key, nonce, input, associatedData, expected } | refused: PLY1105: 'test' holds both { text, uri, key, nonce, input, associatedData, expected } and { text, uri, key, nonce, input, associatedData, expected } | refused: PLY1105: 'test' holds both { text, uri, key, nonce, input, associatedData, expected } and { text, uri, key, nonce, input, associatedData, expected } |
| `aead/comet64-cham.js` | 10 / 10 | refused: PLY1105: 'test' holds both { text, uri, key, nonce, input, associatedData, expected } and { text, uri, key, nonce, input, associatedData, expected } | refused: PLY1105: 'test' holds both { text, uri, key, nonce, input, associatedData, expected } and { text, uri, key, nonce, input, associatedData, expected } | refused: PLY1105: 'test' holds both { text, uri, key, nonce, input, associatedData, expected } and { text, uri, key, nonce, input, associatedData, expected } | refused: PLY1105: 'test' holds both { text, uri, key, nonce, input, associatedData, expected } and { text, uri, key, nonce, input, associatedData, expected } |
| `aead/comet64-speck.js` | 10 / 10 | refused: PLY1105: 'test' holds both { text, uri, key, nonce, input, associatedData, expected } and { text, uri, key, nonce, input, associatedData, expected } | refused: PLY1105: 'test' holds both { text, uri, key, nonce, input, associatedData, expected } and { text, uri, key, nonce, input, associatedData, expected } | refused: PLY1105: 'test' holds both { text, uri, key, nonce, input, associatedData, expected } and { text, uri, key, nonce, input, associatedData, expected } | refused: PLY1105: 'test' holds both { text, uri, key, nonce, input, associatedData, expected } and { text, uri, key, nonce, input, associatedData, expected } |
| `aead/deoxys-ii.js` | 14 / 14 | refused: PLY1102: 'the property SupportedKeySizes of AeadAlgorithm, which it does not have' is not supported yet | refused: PLY1102: 'the property SupportedKeySizes of AeadAlgorithm, which it does not have' is not supported yet | refused: PLY1102: 'the property SupportedKeySizes of AeadAlgorithm, which it does not have' is not supported yet | refused: PLY1102: 'the property SupportedKeySizes of AeadAlgorithm, which it does not have' is not supported yet |
| `aead/elephant.js` | 8 / 8 | refused: PLY1102: 'i' is not supported yet | refused: PLY1102: 'i' is not supported yet | refused: PLY1102: 'i' is not supported yet | refused: PLY1102: 'i' is not supported yet |
| `aead/estate-twegift.js` | 7 / 7 | 7 / 7 pass | 7 / 7 pass | 7 / 7 pass | 7 / 7 pass |
| `aead/forkae.js` | 3 / 3 | refused: PLY1102: 'a spread argument' is not supported yet | refused: PLY1102: 'a spread argument' is not supported yet | refused: PLY1102: 'a spread argument' is not supported yet | refused: PLY1102: 'a spread argument' is not supported yet |
| `aead/gascon.js` | 10 / 10 | 10 / 10 pass | 10 / 10 pass | 10 / 10 pass | 10 / 10 pass |
| `aead/gift-cofb.js` | 7 / 7 | 7 / 7 pass | refused: PLY1550: 'an array of the form Invoke' cannot be expressed in Rust profile 'rust2024' (in the function 'GiftCofbInstance.get_key') | 7 / 7 pass | 7 / 7 pass |
| `aead/gimli24.js` | 12 / 12 | 12 / 12 pass | refused: PLY1550: 'a variable that names a field's array where the function touches the field otherwise while it lives' cannot be expressed in Rust profile 'rust2024' (in the function 'Gimli24Instance.absorbAD') | 12 / 12 pass | 12 / 12 pass |
| `aead/grain128aead.js` | 5 / 5 | 5 / 5 pass | 5 / 5 pass | 5 / 5 pass | 5 / 5 pass |
| `aead/hyena.js` | 6 / 6 | 6 / 6 pass | 6 / 6 pass | 6 / 6 pass | 6 / 6 pass |
| `aead/isap.js` | 5 / 5 | 5 / 5 pass | 5 / 5 pass | 5 / 5 pass | 5 / 5 pass |
| `aead/ketje.js` | 6 / 6 | 6 / 6 pass | 6 / 6 pass | 6 / 6 pass | 6 / 6 pass |
| `aead/keyak.js` | 5 / 5 | 5 / 5 pass | 5 / 5 pass | 5 / 5 pass | 5 / 5 pass |
| `aead/knot-aead.js` | 16 / 16 | 16 / 16 pass | 16 / 16 pass | 16 / 16 pass | 16 / 16 pass |
| `aead/locus-aead.js` | 5 / 5 | 5 / 5 pass | 5 / 5 pass | 5 / 5 pass | 5 / 5 pass |
| `aead/lotus-aead.js` | 3 / 3 | 3 / 3 pass | 3 / 3 pass | 3 / 3 pass | 3 / 3 pass |
| `aead/orange.js` | 8 / 8 | refused: PLY1102: 'uint8 view where uint8[] is expected' is not supported yet | refused: PLY1102: 'uint8 view where uint8[] is expected' is not supported yet | refused: PLY1102: 'uint8 view where uint8[] is expected' is not supported yet | refused: PLY1102: 'uint8 view where uint8[] is expected' is not supported yet |
| `aead/oribatida.js` | 10 / 10 | 10 / 10 pass | 10 / 10 pass | 10 / 10 pass | 10 / 10 pass |
| `aead/paef-forkskinny.js` | 8 / 8 | 8 / 8 pass | 8 / 8 pass | 8 / 8 pass | 8 / 8 pass |
| `aead/photon-beetle.js` | 10 / 10 | 10 / 10 pass | refused: PLY1550: 'an array that is both owned and borrowed' cannot be expressed in Rust profile 'rust2024' (in the function 'PHOTON_Permutation') | 10 / 10 pass | 10 / 10 pass |
| `aead/pyjamask96.js` | 5 / 5 | 5 / 5 pass | 5 / 5 pass | 5 / 5 pass | 5 / 5 pass |
| `aead/romulus.js` | 7 / 7 | 7 / 7 pass | 7 / 7 pass | 7 / 7 pass | 7 / 7 pass |
| `aead/saturnin.js` | 7 / 7 | 7 / 7 pass | 7 / 7 pass | 7 / 7 pass | 7 / 7 pass |
| `aead/skinny-aead.js` | 8 / 8 | 8 / 8 pass | 8 / 8 pass | 8 / 8 pass | 8 / 8 pass |
| `aead/sparkle.js` | 20 / 20 | 20 / 20 pass | 20 / 20 pass | 20 / 20 pass | 20 / 20 pass |
| `aead/spix.js` | 4 / 4 | 4 / 4 pass | 4 / 4 pass | 4 / 4 pass | 4 / 4 pass |
| `aead/spoc.js` | 11 / 11 | 11 / 11 pass | 11 / 11 pass | 11 / 11 pass | 11 / 11 pass |
| `aead/spook.js` | 24 / 24 | 24 / 24 pass | 24 / 24 pass | 24 / 24 pass | 24 / 24 pass |
| `aead/subterranean.js` | 6 / 6 | 6 / 6 pass | 6 / 6 pass | 6 / 6 pass | 6 / 6 pass |
| `aead/sundae-gift.js` | 8 / 8 | refused: PLY1102: 'uint8 view where uint8[] is expected' is not supported yet | refused: PLY1102: 'uint8 view where uint8[] is expected' is not supported yet | refused: PLY1102: 'uint8 view where uint8[] is expected' is not supported yet | refused: PLY1102: 'uint8 view where uint8[] is expected' is not supported yet |
| `aead/tiaoxin.js` | 9 / 9 | 9 / 9 pass | refused: PLY1550: 'an array a shared list holds written in place' cannot be expressed in Rust profile 'rust2024' (in the function 'TiaoxinInstance._round') | 9 / 9 pass | 9 / 9 pass |
| `aead/tinyjambu.js` | 21 / 21 | 21 / 21 pass | 21 / 21 pass | 21 / 21 pass | 21 / 21 pass |
| `aead/wage.js` | 8 / 8 | 8 / 8 pass | 8 / 8 pass | 8 / 8 pass | 8 / 8 pass |
| `aead/xoodyak.js` | 6 / 6 | 6 / 6 pass | 6 / 6 pass | 6 / 6 pass | 6 / 6 pass |
| `asymmetric/bike.js` | 15 / 15 | refused: PLY1102: 'the accessor key of the type uint32[] over a field of the type float64' is not supported yet | refused: PLY1102: 'the accessor key of the type uint32[] over a field of the type float64' is not supported yet | refused: PLY1102: 'the accessor key of the type uint32[] over a field of the type float64' is not supported yet | refused: PLY1102: 'the accessor key of the type uint32[] over a field of the type float64' is not supported yet |
| `asymmetric/classic-mceliece.js` | 12 / 12 | refused: PLY1102: 'the accessor key of the type uint8 list over a field of the type float64' is not supported yet | refused: PLY1102: 'the accessor key of the type uint8 list over a field of the type float64' is not supported yet | refused: PLY1102: 'the accessor key of the type uint8 list over a field of the type float64' is not supported yet | refused: PLY1102: 'the accessor key of the type uint8 list over a field of the type float64' is not supported yet |
| `asymmetric/cross.js` | 30 / 30 | refused: PLY1102: 'the accessor key of the type uint8 list over a field of the type float64' is not supported yet | refused: PLY1102: 'the accessor key of the type uint8 list over a field of the type float64' is not supported yet | refused: PLY1102: 'the accessor key of the type uint8 list over a field of the type float64' is not supported yet | refused: PLY1102: 'the accessor key of the type uint8 list over a field of the type float64' is not supported yet |
| `asymmetric/diffie-hellman.js` | 12 / 12 | refused: PLY1102: 'typeof of globalThis, whose kind is not known' is not supported yet | refused: PLY1102: 'typeof of globalThis, whose kind is not known' is not supported yet | refused: PLY1102: 'typeof of globalThis, whose kind is not known' is not supported yet | refused: PLY1102: 'typeof of globalThis, whose kind is not known' is not supported yet |
| `asymmetric/dilithium.js` | 14 / 14 | refused: PLY1102: 'ML_DSA_44' is not supported yet | refused: PLY1102: 'ML_DSA_44' is not supported yet | refused: PLY1102: 'ML_DSA_44' is not supported yet | refused: PLY1102: 'ML_DSA_44' is not supported yet |
| `asymmetric/dsa.js` | 11 / 11 | refused: PLY1102: 'bigint\|null as the value of a variable' is not supported yet | refused: PLY1102: 'bigint\|null as the value of a variable' is not supported yet | refused: PLY1102: 'bigint\|null as the value of a variable' is not supported yet | refused: PLY1102: 'bigint\|null as the value of a variable' is not supported yet |
| `asymmetric/ecdsa.js` | 12 / 12 | refused: PLY1102: 'SECP256K1' is not supported yet | refused: PLY1102: 'SECP256K1' is not supported yet | refused: PLY1102: 'SECP256K1' is not supported yet | refused: PLY1102: 'SECP256K1' is not supported yet |
| `asymmetric/ed25519.js` | 3 / 3 | refused: PLY1102: 'uint8[] where float64[] is expected' is not supported yet | refused: PLY1102: 'uint8[] where float64[] is expected' is not supported yet | refused: PLY1102: 'uint8[] where float64[] is expected' is not supported yet | refused: PLY1102: 'uint8[] where float64[] is expected' is not supported yet |
| `asymmetric/elgamal.js` | 0 / 3 | refused: PLY1102: 'typeof of globalThis, whose kind is not known' is not supported yet | refused: PLY1102: 'typeof of globalThis, whose kind is not known' is not supported yet | refused: PLY1102: 'typeof of globalThis, whose kind is not known' is not supported yet | refused: PLY1102: 'typeof of globalThis, whose kind is not known' is not supported yet |
| `asymmetric/esign.js` | 4 / 4 | refused: PLY1101: parameter 'data' of 'ESIGNInstance.Feed' has no supported JSDoc type | refused: PLY1101: parameter 'data' of 'ESIGNInstance.Feed' has no supported JSDoc type | refused: PLY1101: parameter 'data' of 'ESIGNInstance.Feed' has no supported JSDoc type | refused: PLY1101: parameter 'data' of 'ESIGNInstance.Feed' has no supported JSDoc type |
| `asymmetric/faest.js` | 40 / 40 | refused: PLY1102: 'a call of Prg with 6 arguments for 8 parameters' is not supported yet | refused: PLY1102: 'a call of Prg with 6 arguments for 8 parameters' is not supported yet | refused: PLY1102: 'a call of Prg with 6 arguments for 8 parameters' is not supported yet | refused: PLY1102: 'a call of Prg with 6 arguments for 8 parameters' is not supported yet |
| `asymmetric/falcon.js` | 9 / 9 | refused: PLY1105: the elements of 'input' hold both number and uint8[] | refused: PLY1105: the elements of 'input' hold both number and uint8[] | refused: PLY1105: the elements of 'input' hold both number and uint8[] | refused: PLY1105: the elements of 'input' hold both number and uint8[] |
| `asymmetric/frodokem.js` | 0 / 3 | translated; no known-answer test a translation can be checked on | translated; no known-answer test a translation can be checked on | translated; no known-answer test a translation can be checked on | translated; no known-answer test a translation can be checked on |
| `asymmetric/hawk.js` | 27 / 27 | refused: PLY1102: 'uint8 list where uint8[] is expected' is not supported yet | refused: PLY1102: 'uint8 list where uint8[] is expected' is not supported yet | refused: PLY1102: 'uint8 list where uint8[] is expected' is not supported yet | refused: PLY1102: 'uint8 list where uint8[] is expected' is not supported yet |
| `asymmetric/hqc.js` | 15 / 15 | refused: PLY1102: 'HQC_128' is not supported yet | refused: PLY1102: 'HQC_128' is not supported yet | refused: PLY1102: 'HQC_128' is not supported yet | refused: PLY1102: 'HQC_128' is not supported yet |
| `asymmetric/luc.js` | 0 / 2 | refused: PLY1102: 'typeof of globalThis, whose kind is not known' is not supported yet | refused: PLY1102: 'typeof of globalThis, whose kind is not known' is not supported yet | refused: PLY1102: 'typeof of globalThis, whose kind is not known' is not supported yet | refused: PLY1102: 'typeof of globalThis, whose kind is not known' is not supported yet |
| `asymmetric/lwe-signature.js` | 0 / 3 | refused: PLY1105: '_keyPair' holds both LWEKeyPair and number | refused: PLY1105: '_keyPair' holds both LWEKeyPair and number | refused: PLY1105: '_keyPair' holds both LWEKeyPair and number | refused: PLY1105: '_keyPair' holds both LWEKeyPair and number |
| `asymmetric/mayo.js` | 8 / 8 | refused: PLY1102: 'the accessor key of the type uint8 list over a field of the type float64' is not supported yet | refused: PLY1102: 'the accessor key of the type uint8 list over a field of the type float64' is not supported yet | refused: PLY1102: 'the accessor key of the type uint8 list over a field of the type float64' is not supported yet | refused: PLY1102: 'the accessor key of the type uint8 list over a field of the type float64' is not supported yet |
| `asymmetric/ml-dsa.js` | 16 / 16 | refused: PLY1102: 'ML_DSA_44' is not supported yet | refused: PLY1102: 'ML_DSA_44' is not supported yet | refused: PLY1102: 'ML_DSA_44' is not supported yet | refused: PLY1102: 'ML_DSA_44' is not supported yet |
| `asymmetric/ntru.js` | 12 / 12 | refused: PLY1102: 'NTRU_HPS_2048_509' is not supported yet | refused: PLY1102: 'NTRU_HPS_2048_509' is not supported yet | refused: PLY1102: 'NTRU_HPS_2048_509' is not supported yet | refused: PLY1102: 'NTRU_HPS_2048_509' is not supported yet |
| `asymmetric/perk.js` | 20 / 20 | refused: PLY1105: 'findHash' holds both Algorithm and number | refused: PLY1105: 'findHash' holds both Algorithm and number | refused: PLY1105: 'findHash' holds both Algorithm and number | refused: PLY1105: 'findHash' holds both Algorithm and number |
| `asymmetric/rabin-williams.js` | 0 / 2 | refused: PLY1102: 'typeof of globalThis, whose kind is not known' is not supported yet | refused: PLY1102: 'typeof of globalThis, whose kind is not known' is not supported yet | refused: PLY1102: 'typeof of globalThis, whose kind is not known' is not supported yet | refused: PLY1102: 'typeof of globalThis, whose kind is not known' is not supported yet |
| `asymmetric/rabin.js` | 0 / 2 | refused: PLY1102: 'a call of seedMaterial.join' is not supported yet | refused: PLY1102: 'a call of seedMaterial.join' is not supported yet | refused: PLY1102: 'a call of seedMaterial.join' is not supported yet | refused: PLY1102: 'a call of seedMaterial.join' is not supported yet |
| `asymmetric/rainbow.js` | 7 / 7 | refused: PLY1102: 'the accessor key of the type uint8 list over a field of the type float64' is not supported yet | refused: PLY1102: 'the accessor key of the type uint8 list over a field of the type float64' is not supported yet | refused: PLY1102: 'the accessor key of the type uint8 list over a field of the type float64' is not supported yet | refused: PLY1102: 'the accessor key of the type uint8 list over a field of the type float64' is not supported yet |
| `asymmetric/rsa.js` | 0 / 2 | refused: PLY1102: 'typeof of globalThis, whose kind is not known' is not supported yet | refused: PLY1102: 'typeof of globalThis, whose kind is not known' is not supported yet | refused: PLY1102: 'typeof of globalThis, whose kind is not known' is not supported yet | refused: PLY1102: 'typeof of globalThis, whose kind is not known' is not supported yet |
| `asymmetric/schnorr.js` | 4 / 4 | 4 / 4 pass | 4 / 4 pass | 4 / 4 pass | 4 / 4 pass |
| `asymmetric/sike.js` | 18 / 18 | refused: PLY1102: 'SIKE_P434' is not supported yet | refused: PLY1102: 'SIKE_P434' is not supported yet | refused: PLY1102: 'SIKE_P434' is not supported yet | refused: PLY1102: 'SIKE_P434' is not supported yet |
| `asymmetric/slh-dsa.js` | 12 / 12 | refused: PLY1102: 'SLH_DSA_SHA2_128S' is not supported yet | refused: PLY1102: 'SLH_DSA_SHA2_128S' is not supported yet | refused: PLY1102: 'SLH_DSA_SHA2_128S' is not supported yet | refused: PLY1102: 'SLH_DSA_SHA2_128S' is not supported yet |
| `asymmetric/sphincs-plus.js` | 12 / 12 | refused: PLY1102: 'the name 'DeriveParameters', which 'slh-dsa.js' declares as well' is not supported yet | refused: PLY1102: 'the name 'DeriveParameters', which 'slh-dsa.js' declares as well' is not supported yet | refused: PLY1102: 'the name 'DeriveParameters', which 'slh-dsa.js' declares as well' is not supported yet | refused: PLY1102: 'the name 'DeriveParameters', which 'slh-dsa.js' declares as well' is not supported yet |
| `asymmetric/sqisign.js` | 26 / 26 | refused: PLY1106: 'z' may be read before it is assigned | refused: PLY1106: 'z' may be read before it is assigned | refused: PLY1106: 'z' may be read before it is assigned | refused: PLY1106: 'z' may be read before it is assigned |
| `asymmetric/x25519.js` | 18 / 18 | 18 / 18 pass | refused: PLY1550: 'a global with a computed first value' cannot be expressed in Rust profile 'rust2024' (in the global 'P_MINUS_2') | 18 / 18 pass | 18 / 18 pass |
| `block/3des.js` | 8 / 8 | refused: PLY1105: '_subKeys' holds both TripleDESSubKeys and { k1, k2, k3 } | refused: PLY1105: '_subKeys' holds both TripleDESSubKeys and { k1, k2, k3 } | refused: PLY1105: '_subKeys' holds both TripleDESSubKeys and { k1, k2, k3 } | refused: PLY1105: '_subKeys' holds both TripleDESSubKeys and { k1, k2, k3 } |
| `block/anubis.js` | 10 / 10 | 10 / 10 pass | 10 / 10 pass | 10 / 10 pass | 10 / 10 pass |
| `block/aria.js` | 6 / 6 | 6 / 6 pass | 6 / 6 pass | 6 / 6 pass | 6 / 6 pass |
| `block/baseking.js` | 3 / 3 | 3 / 3 pass | does not build: E0308: mismatched types | 3 / 3 pass | 3 / 3 pass |
| `block/bassomatic.js` | 4 / 4 | 4 / 4 pass | 4 / 4 pass | 4 / 4 pass | 4 / 4 pass |
| `block/blowfish.js` | 8 / 8 | 8 / 8 pass | refused: PLY1550: 'a list of arrays other places hold, whose rows are written' cannot be expressed in Rust profile 'rust2024' (in the function 'BlowfishInstance._initializeWithKey') | 8 / 8 pass | 8 / 8 pass |
| `block/camellia.js` | 6 / 6 | 6 / 6 pass | 6 / 6 pass | 6 / 6 pass | 6 / 6 pass |
| `block/cascade.js` | 6 / 6 | refused: PLY1102: 'Algorithm where BlockCipherAlgorithm is expected' is not supported yet | refused: PLY1102: 'Algorithm where BlockCipherAlgorithm is expected' is not supported yet | refused: PLY1102: 'Algorithm where BlockCipherAlgorithm is expected' is not supported yet | refused: PLY1102: 'Algorithm where BlockCipherAlgorithm is expected' is not supported yet |
| `block/cast.js` | 9 / 9 | 9 / 9 pass | 9 / 9 pass | 9 / 9 pass | 9 / 9 pass |
| `block/cham.js` | 1 / 1 | 1 / 1 pass | 1 / 1 pass | 1 / 1 pass | 1 / 1 pass |
| `block/clefia.js` | 6 / 6 | 6 / 6 pass | 6 / 6 pass | 6 / 6 pass | 6 / 6 pass |
| `block/crypton.js` | 6 / 6 | 6 / 6 pass | 6 / 6 pass | 6 / 6 pass | 6 / 6 pass |
| `block/darkcrypt-3newde.js` | 3 / 3 | 3 / 3 pass | 3 / 3 pass | 3 / 3 pass | 3 / 3 pass |
| `block/darkcrypt-anubis256.js` | 4 / 4 | 4 / 4 pass | 4 / 4 pass | 4 / 4 pass | 4 / 4 pass |
| `block/darkcrypt-anubis320.js` | 4 / 4 | 4 / 4 pass | 4 / 4 pass | 4 / 4 pass | 4 / 4 pass |
| `block/darkcrypt-bbc.js` | 2 / 2 | 2 / 2 pass | 2 / 2 pass | 2 / 2 pass | 2 / 2 pass |
| `block/darkcrypt-bj256.js` | 6 / 6 | 6 / 6 pass | 6 / 6 pass | 6 / 6 pass | 6 / 6 pass |
| `block/darkcrypt-breakme.js` | 3 / 3 | 3 / 3 pass | 3 / 3 pass | 3 / 3 pass | 3 / 3 pass |
| `block/darkcrypt-c2.js` | 3 / 3 | 3 / 3 pass | 3 / 3 pass | 3 / 3 pass | 3 / 3 pass |
| `block/darkcrypt-cartman2x.js` | 3 / 3 | refused: PLY1105: 'IBlockCipherInstance.get_key' holds both uint8[] and boolean | refused: PLY1105: 'IBlockCipherInstance.get_key' holds both uint8[] and boolean | refused: PLY1105: 'IBlockCipherInstance.get_key' holds both uint8[] and boolean | refused: PLY1105: 'IBlockCipherInstance.get_key' holds both uint8[] and boolean |
| `block/darkcrypt-cast256.js` | 4 / 4 | 4 / 4 pass | 4 / 4 pass | 4 / 4 pass | 4 / 4 pass |
| `block/darkcrypt-chaos.js` | 3 / 3 | 3 / 3 pass | 3 / 3 pass | 3 / 3 pass | 3 / 3 pass |
| `block/darkcrypt-cobra.js` | 3 / 3 | 3 / 3 pass | 3 / 3 pass | 3 / 3 pass | 3 / 3 pass |
| `block/darkcrypt-cobra128576.js` | 5 / 5 | 5 / 5 pass | refused: PLY1550: 'a global array used as a whole' cannot be expressed in Rust profile 'rust2024' (in the function 'initialize') | 5 / 5 pass | 5 / 5 pass |
| `block/darkcrypt-crypton.js` | 3 / 3 | 3 / 3 pass | 3 / 3 pass | 3 / 3 pass | 3 / 3 pass |
| `block/darkcrypt-cscipher.js` | 4 / 4 | 4 / 4 pass | refused: PLY1550: 'a global array used as a whole' cannot be expressed in Rust profile 'rust2024' (in the function 'DarkCryptCSCipherInstance._expandKey') | 4 / 4 pass | 4 / 4 pass |
| `block/darkcrypt-curupira1.js` | 3 / 3 | 3 / 3 pass | 3 / 3 pass | 3 / 3 pass | 3 / 3 pass |
| `block/darkcrypt-curupira2.js` | 3 / 3 | 3 / 3 pass | 3 / 3 pass | 3 / 3 pass | 3 / 3 pass |
| `block/darkcrypt-daginda.js` | 3 / 3 | 3 / 3 pass | 3 / 3 pass | 3 / 3 pass | 3 / 3 pass |
| `block/darkcrypt-deal.js` | 3 / 3 | refused: PLY0100: ill-typed IR in 'DarkCryptDEALInstance._decryptBlock': ListGet is applied to a value of the type list<f64>[], which is no list | refused: PLY0100: ill-typed IR in 'DarkCryptDEALInstance._decryptBlock': ListGet is applied to a value of the type list<f64>[], which is no list | refused: PLY0100: ill-typed IR in 'DarkCryptDEALInstance._decryptBlock': ListGet is applied to a value of the type list<f64>[], which is no list | refused: PLY0100: ill-typed IR in 'DarkCryptDEALInstance._decryptBlock': ListGet is applied to a value of the type list<f64>[], which is no list |
| `block/darkcrypt-desx.js` | 3 / 3 | 3 / 3 pass | 3 / 3 pass | 3 / 3 pass | 3 / 3 pass |
| `block/darkcrypt-dfc.js` | 4 / 4 | 4 / 4 pass | refused: PLY1550: 'a global array used as a whole' cannot be expressed in Rust profile 'rust2024' (in the function 'CP') | 4 / 4 pass | 4 / 4 pass |
| `block/darkcrypt-diamond2.js` | 3 / 3 | 3 / 3 pass | 3 / 3 pass | 3 / 3 pass | 3 / 3 pass |
| `block/darkcrypt-e2.js` | 4 / 4 | 4 / 4 pass | 4 / 4 pass | 4 / 4 pass | 4 / 4 pass |
| `block/darkcrypt-eksloki89.js` | 3 / 3 | refused: PLY1102: 'an initializer that calls buildS12, which reads or writes a variable of the module' is not supported yet | refused: PLY1102: 'an initializer that calls buildS12, which reads or writes a variable of the module' is not supported yet | refused: PLY1102: 'an initializer that calls buildS12, which reads or writes a variable of the module' is not supported yet | refused: PLY1102: 'an initializer that calls buildS12, which reads or writes a variable of the module' is not supported yet |
| `block/darkcrypt-enrupt.js` | 3 / 3 | 3 / 3 pass | 3 / 3 pass | 3 / 3 pass | 3 / 3 pass |
| `block/darkcrypt-fcrypt.js` | 3 / 3 | 3 / 3 pass | 3 / 3 pass | 3 / 3 pass | 3 / 3 pass |
| `block/darkcrypt-fnam2.js` | 6 / 6 | 6 / 6 pass | 6 / 6 pass | 6 / 6 pass | 6 / 6 pass |
| `block/darkcrypt-frog.js` | 4 / 4 | 4 / 4 pass | 4 / 4 pass | 4 / 4 pass | 4 / 4 pass |
| `block/darkcrypt-gost-ede.js` | 3 / 3 | 3 / 3 pass | 3 / 3 pass | 3 / 3 pass | 3 / 3 pass |
| `block/darkcrypt-gost.js` | 3 / 3 | 3 / 3 pass | 3 / 3 pass | 3 / 3 pass | 3 / 3 pass |
| `block/darkcrypt-gtea.js` | 3 / 3 | 3 / 3 pass | 3 / 3 pass | 3 / 3 pass | 3 / 3 pass |
| `block/darkcrypt-gtea21.js` | 3 / 3 | 3 / 3 pass | 3 / 3 pass | 3 / 3 pass | 3 / 3 pass |
| `block/darkcrypt-gtea21ks.js` | 3 / 3 | 3 / 3 pass | 3 / 3 pass | 3 / 3 pass | 3 / 3 pass |
| `block/darkcrypt-hierocrypt-l1.js` | 3 / 3 | 3 / 3 pass | 3 / 3 pass | 3 / 3 pass | 3 / 3 pass |
| `block/darkcrypt-hierocrypt3.js` | 4 / 4 | 4 / 4 pass | 4 / 4 pass | 4 / 4 pass | 4 / 4 pass |
| `block/darkcrypt-hpc.js` | 3 / 3 | 3 / 3 pass | 3 / 3 pass | 3 / 3 pass | 3 / 3 pass |
| `block/darkcrypt-idea.js` | 4 / 4 | 4 / 4 pass | 4 / 4 pass | 4 / 4 pass | 4 / 4 pass |
| `block/darkcrypt-ideanxt.js` | 3 / 3 | 3 / 3 pass | refused: PLY1550: 'a global array used as a whole' cannot be expressed in Rust profile 'rust2024' (in the function 'initialize') | 3 / 3 pass | 3 / 3 pass |
| `block/darkcrypt-iraqi.js` | 3 / 3 | 3 / 3 pass | 3 / 3 pass | 3 / 3 pass | 3 / 3 pass |
| `block/darkcrypt-ixchel.js` | 3 / 3 | 3 / 3 pass | 3 / 3 pass | 3 / 3 pass | 3 / 3 pass |
| `block/darkcrypt-kairakan.js` | 3 / 3 | 3 / 3 pass | 3 / 3 pass | 3 / 3 pass | 3 / 3 pass |
| `block/darkcrypt-kameko.js` | 3 / 3 | 3 / 3 pass | 3 / 3 pass | 3 / 3 pass | 3 / 3 pass |
| `block/darkcrypt-karla.js` | 3 / 3 | 3 / 3 pass | 3 / 3 pass | 3 / 3 pass | 3 / 3 pass |
| `block/darkcrypt-keeloq.js` | 3 / 3 | 3 / 3 pass | 3 / 3 pass | 3 / 3 pass | 3 / 3 pass |
| `block/darkcrypt-khufu512.js` | 3 / 3 | 3 / 3 pass | refused: PLY1550: 'the variable 'table' given a field's array or another one, and written' cannot be expressed in Rust profile 'rust2024' (in the function 'buildTables') | 3 / 3 pass | 3 / 3 pass |
| `block/darkcrypt-kinebick.js` | 3 / 3 | 3 / 3 pass | 3 / 3 pass | 3 / 3 pass | 3 / 3 pass |
| `block/darkcrypt-lamecrypt.js` | 3 / 3 | refused: PLY1102: 'an initializer that calls buildTable2, which reads or writes a variable of the module' is not supported yet | refused: PLY1102: 'an initializer that calls buildTable2, which reads or writes a variable of the module' is not supported yet | refused: PLY1102: 'an initializer that calls buildTable2, which reads or writes a variable of the module' is not supported yet | refused: PLY1102: 'an initializer that calls buildTable2, which reads or writes a variable of the module' is not supported yet |
| `block/darkcrypt-letsief3.js` | 6 / 6 | 6 / 6 pass | 6 / 6 pass | 6 / 6 pass | 6 / 6 pass |
| `block/darkcrypt-leviathan.js` | 3 / 3 | 3 / 3 pass | 3 / 3 pass | 3 / 3 pass | 3 / 3 pass |
| `block/darkcrypt-lja1.js` | 6 / 6 | 6 / 6 pass | 6 / 6 pass | 6 / 6 pass | 6 / 6 pass |
| `block/darkcrypt-loki91.js` | 3 / 3 | 3 / 3 pass | 3 / 3 pass | 3 / 3 pass | 3 / 3 pass |
| `block/darkcrypt-loki97.js` | 4 / 4 | 4 / 4 pass | 4 / 4 pass | 4 / 4 pass | 4 / 4 pass |
| `block/darkcrypt-lucifer.js` | 3 / 3 | 3 / 3 pass | 3 / 3 pass | 3 / 3 pass | 3 / 3 pass |
| `block/darkcrypt-macguffin.js` | 3 / 3 | 3 / 3 pass | 3 / 3 pass | 3 / 3 pass | 3 / 3 pass |
| `block/darkcrypt-magenta.js` | 4 / 4 | 4 / 4 pass | 4 / 4 pass | 4 / 4 pass | 4 / 4 pass |
| `block/darkcrypt-mars-1248.js` | 4 / 4 | 4 / 4 pass | 4 / 4 pass | 4 / 4 pass | 4 / 4 pass |
| `block/darkcrypt-mars-256.js` | 4 / 4 | 4 / 4 pass | 4 / 4 pass | 4 / 4 pass | 4 / 4 pass |
| `block/darkcrypt-mars-512.js` | 4 / 4 | 4 / 4 pass | 4 / 4 pass | 4 / 4 pass | 4 / 4 pass |
| `block/darkcrypt-maskenoza.js` | 3 / 3 | 3 / 3 pass | 3 / 3 pass | 3 / 3 pass | 3 / 3 pass |
| `block/darkcrypt-mbc2.js` | 3 / 3 | 3 / 3 pass | 3 / 3 pass | 3 / 3 pass | 3 / 3 pass |
| `block/darkcrypt-md4.js` | 3 / 3 | 3 / 3 pass | 3 / 3 pass | 3 / 3 pass | 3 / 3 pass |
| `block/darkcrypt-md5.js` | 3 / 3 | 3 / 3 pass | 3 / 3 pass | 3 / 3 pass | 3 / 3 pass |
| `block/darkcrypt-mdckarn.js` | 3 / 3 | 3 / 3 pass | 3 / 3 pass | 3 / 3 pass | 3 / 3 pass |
| `block/darkcrypt-mercy.js` | 3 / 3 | 3 / 3 pass | 3 / 3 pass | 3 / 3 pass | 3 / 3 pass |
| `block/darkcrypt-messa.js` | 3 / 3 | 3 / 3 pass | 3 / 3 pass | 3 / 3 pass | 3 / 3 pass |
| `block/darkcrypt-misty1.js` | 4 / 4 | 4 / 4 pass | 4 / 4 pass | 4 / 4 pass | 4 / 4 pass |
| `block/darkcrypt-mmb.js` | 4 / 4 | 4 / 4 pass | 4 / 4 pass | 4 / 4 pass | 4 / 4 pass |
| `block/darkcrypt-mmb2.js` | 3 / 3 | 3 / 3 pass | 3 / 3 pass | 3 / 3 pass | 3 / 3 pass |
| `block/darkcrypt-mpj2.js` | 3 / 3 | 3 / 3 pass | 3 / 3 pass | 3 / 3 pass | 3 / 3 pass |
| `block/darkcrypt-multiswap.js` | 3 / 3 | 3 / 3 pass | 3 / 3 pass | 3 / 3 pass | 3 / 3 pass |
| `block/darkcrypt-newdes.js` | 3 / 3 | 3 / 3 pass | 3 / 3 pass | 3 / 3 pass | 3 / 3 pass |
| `block/darkcrypt-newdes96.js` | 3 / 3 | 3 / 3 pass | 3 / 3 pass | 3 / 3 pass | 3 / 3 pass |
| `block/darkcrypt-newtea.js` | 3 / 3 | 3 / 3 pass | 3 / 3 pass | 3 / 3 pass | 3 / 3 pass |
| `block/darkcrypt-noekeon-indirect.js` | 4 / 4 | 4 / 4 pass | 4 / 4 pass | 4 / 4 pass | 4 / 4 pass |
| `block/darkcrypt-nsea.js` | 3 / 3 | 3 / 3 pass | 3 / 3 pass | 3 / 3 pass | 3 / 3 pass |
| `block/darkcrypt-nush.js` | 4 / 4 | 4 / 4 pass | 4 / 4 pass | 4 / 4 pass | 4 / 4 pass |
| `block/darkcrypt-paranoia.js` | 3 / 3 | 3 / 3 pass | 3 / 3 pass | 3 / 3 pass | 3 / 3 pass |
| `block/darkcrypt-pes.js` | 3 / 3 | 3 / 3 pass | 3 / 3 pass | 3 / 3 pass | 3 / 3 pass |
| `block/darkcrypt-phantom.js` | 3 / 3 | 3 / 3 pass | 3 / 3 pass | 3 / 3 pass | 3 / 3 pass |
| `block/darkcrypt-pikachu.js` | 3 / 3 | 3 / 3 pass | 3 / 3 pass | 3 / 3 pass | 3 / 3 pass |
| `block/darkcrypt-q128.js` | 3 / 3 | 3 / 3 pass | 3 / 3 pass | 3 / 3 pass | 3 / 3 pass |
| `block/darkcrypt-raiden.js` | 4 / 4 | 4 / 4 pass | 4 / 4 pass | 4 / 4 pass | 4 / 4 pass |
| `block/darkcrypt-raiden32.js` | 4 / 4 | 4 / 4 pass | 4 / 4 pass | 4 / 4 pass | 4 / 4 pass |
| `block/darkcrypt-rainbow.js` | 3 / 3 | 3 / 3 pass | 3 / 3 pass | 3 / 3 pass | 3 / 3 pass |
| `block/darkcrypt-rc2.js` | 3 / 3 | 3 / 3 pass | 3 / 3 pass | 3 / 3 pass | 3 / 3 pass |
| `block/darkcrypt-rc5.js` | 3 / 3 | 3 / 3 pass | 3 / 3 pass | 3 / 3 pass | 3 / 3 pass |
| `block/darkcrypt-rc6-512.js` | 3 / 3 | 3 / 3 pass | 3 / 3 pass | 3 / 3 pass | 3 / 3 pass |
| `block/darkcrypt-redoc2.js` | 3 / 3 | 3 / 3 pass | does not build: E0596: cannot borrow `t1` as mutable, as it is not declared as mutable | 3 / 3 pass | 3 / 3 pass |
| `block/darkcrypt-redoc3.js` | 4 / 4 | 4 / 4 pass | 4 / 4 pass | 4 / 4 pass | 4 / 4 pass |
| `block/darkcrypt-rijndael256.js` | 4 / 4 | 4 / 4 pass | does not build: E0506: cannot assign to `temp` because it is borrowed | 4 / 4 pass | 4 / 4 pass |
| `block/darkcrypt-rtea.js` | 3 / 3 | 3 / 3 pass | 3 / 3 pass | 3 / 3 pass | 3 / 3 pass |
| `block/darkcrypt-safer-sk128.js` | 3 / 3 | 3 / 3 pass | 3 / 3 pass | 3 / 3 pass | 3 / 3 pass |
| `block/darkcrypt-saferpp.js` | 3 / 3 | 3 / 3 pass | 3 / 3 pass | 3 / 3 pass | 3 / 3 pass |
| `block/darkcrypt-sc2000.js` | 3 / 3 | 3 / 3 pass | 3 / 3 pass | 3 / 3 pass | 3 / 3 pass |
| `block/darkcrypt-sc6b.js` | 3 / 3 | 3 / 3 pass | 3 / 3 pass | 3 / 3 pass | 3 / 3 pass |
| `block/darkcrypt-seed.js` | 4 / 4 | 4 / 4 pass | 4 / 4 pass | 4 / 4 pass | 4 / 4 pass |
| `block/darkcrypt-serpent.js` | 4 / 4 | 4 / 4 pass | 4 / 4 pass | 4 / 4 pass | 4 / 4 pass |
| `block/darkcrypt-sha1.js` | 3 / 3 | 3 / 3 pass | 3 / 3 pass | 3 / 3 pass | 3 / 3 pass |
| `block/darkcrypt-shark-a.js` | 3 / 3 | 3 / 3 pass | 3 / 3 pass | 3 / 3 pass | 3 / 3 pass |
| `block/darkcrypt-shark-e.js` | 3 / 3 | refused: PLY1102: 'void where float64 list list is expected' is not supported yet | refused: PLY1102: 'void where float64 list list is expected' is not supported yet | refused: PLY1102: 'void where float64 list list is expected' is not supported yet | refused: PLY1102: 'void where float64 list list is expected' is not supported yet |
| `block/darkcrypt-shebamik.js` | 3 / 3 | 3 / 3 pass | 3 / 3 pass | 3 / 3 pass | 3 / 3 pass |
| `block/darkcrypt-shogashi.js` | 3 / 3 | refused: PLY1102: 'an initializer that calls shiftedSBox, which reads or writes a variable of the module' is not supported yet | refused: PLY1102: 'an initializer that calls shiftedSBox, which reads or writes a variable of the module' is not supported yet | refused: PLY1102: 'an initializer that calls shiftedSBox, which reads or writes a variable of the module' is not supported yet | refused: PLY1102: 'an initializer that calls shiftedSBox, which reads or writes a variable of the module' is not supported yet |
| `block/darkcrypt-simplicity.js` | 3 / 3 | 3 / 3 pass | 3 / 3 pass | 3 / 3 pass | 3 / 3 pass |
| `block/darkcrypt-sinople.js` | 3 / 3 | 3 / 3 pass | 3 / 3 pass | 3 / 3 pass | 3 / 3 pass |
| `block/darkcrypt-snappy.js` | 3 / 3 | 3 / 3 pass | 3 / 3 pass | 3 / 3 pass | 3 / 3 pass |
| `block/darkcrypt-sobbikashi.js` | 3 / 3 | 3 / 3 pass | 3 / 3 pass | 3 / 3 pass | 3 / 3 pass |
| `block/darkcrypt-sonjitege.js` | 3 / 3 | 3 / 3 pass | 3 / 3 pass | 3 / 3 pass | 3 / 3 pass |
| `block/darkcrypt-speed.js` | 3 / 3 | 3 / 3 pass | 3 / 3 pass | 3 / 3 pass | 3 / 3 pass |
| `block/darkcrypt-tc18.js` | 3 / 3 | 3 / 3 pass | 3 / 3 pass | 3 / 3 pass | 3 / 3 pass |
| `block/darkcrypt-threefish1024.js` | 3 / 3 | 3 / 3 pass | 3 / 3 pass | 3 / 3 pass | 3 / 3 pass |
| `block/darkcrypt-threefish512tw.js` | 3 / 3 | refused: PLY1102: 'int64 where uint64 is expected' is not supported yet | refused: PLY1102: 'int64 where uint64 is expected' is not supported yet | refused: PLY1102: 'int64 where uint64 is expected' is not supported yet | refused: PLY1102: 'int64 where uint64 is expected' is not supported yet |
| `block/darkcrypt-twopes.js` | 3 / 3 | 3 / 3 pass | 3 / 3 pass | 3 / 3 pass | 3 / 3 pass |
| `block/darkcrypt-umchak.js` | 3 / 3 | 3 / 3 pass | 3 / 3 pass | 3 / 3 pass | 3 / 3 pass |
| `block/darkcrypt-unicorn-a.js` | 3 / 3 | 3 / 3 pass | 3 / 3 pass | 3 / 3 pass | 3 / 3 pass |
| `block/darkcrypt-unicorn-e.js` | 3 / 3 | 3 / 3 pass | 3 / 3 pass | 3 / 3 pass | 3 / 3 pass |
| `block/darkcrypt-vemokwana.js` | 3 / 3 | 3 / 3 pass | 3 / 3 pass | 3 / 3 pass | 3 / 3 pass |
| `block/darkcrypt-vsen.js` | 3 / 3 | 3 / 3 pass | 3 / 3 pass | 3 / 3 pass | 3 / 3 pass |
| `block/darkcrypt-vsen10.js` | 3 / 3 | 3 / 3 pass | 3 / 3 pass | 3 / 3 pass | 3 / 3 pass |
| `block/darkcrypt-wabasso.js` | 3 / 3 | 3 / 3 pass | 3 / 3 pass | 3 / 3 pass | 3 / 3 pass |
| `block/darkcrypt-webino.js` | 3 / 3 | 3 / 3 pass | 3 / 3 pass | 3 / 3 pass | 3 / 3 pass |
| `block/darkcrypt-wicker98.js` | 6 / 6 | 6 / 6 pass | 6 / 6 pass | 6 / 6 pass | 6 / 6 pass |
| `block/darkcrypt-xtea-tw.js` | 3 / 3 | 3 / 3 pass | 3 / 3 pass | 3 / 3 pass | 3 / 3 pass |
| `block/darkcrypt-xtea.js` | 3 / 3 | 3 / 3 pass | 3 / 3 pass | 3 / 3 pass | 3 / 3 pass |
| `block/darkcrypt-xtea1.js` | 3 / 3 | 3 / 3 pass | 3 / 3 pass | 3 / 3 pass | 3 / 3 pass |
| `block/darkcrypt-xtea3.js` | 3 / 3 | 3 / 3 pass | 3 / 3 pass | 3 / 3 pass | 3 / 3 pass |
| `block/darkcrypt-xxtea-tw.js` | 3 / 3 | 3 / 3 pass | 3 / 3 pass | 3 / 3 pass | 3 / 3 pass |
| `block/darkcrypt-xxtea.js` | 3 / 3 | 3 / 3 pass | 3 / 3 pass | 3 / 3 pass | 3 / 3 pass |
| `block/deal.js` | 3 / 3 | 3 / 3 pass | 3 / 3 pass | 3 / 3 pass | 3 / 3 pass |
| `block/des-x.js` | 5 / 5 | 5 / 5 pass | 5 / 5 pass | 5 / 5 pass | 5 / 5 pass |
| `block/des.js` | 5 / 5 | 5 / 5 pass | 5 / 5 pass | 5 / 5 pass | 5 / 5 pass |
| `block/dfc.js` | 1 / 1 | 1 / 1 pass | 1 / 1 pass | 1 / 1 pass | 1 / 1 pass |
| `block/diamond2.js` | 25 / 25 | 25 / 25 pass | 0 / 25 pass; Diamond2 #1: the instance of Diamond2Instance is none of the classes that have the step | 25 / 25 pass | 25 / 25 pass |
| `block/doubleking.js` | 3 / 3 | 3 / 3 pass | does not build: E0308: mismatched types | 3 / 3 pass | 3 / 3 pass |
| `block/enrupt.js` | 3 / 3 | 3 / 3 pass | 3 / 3 pass | 3 / 3 pass | 3 / 3 pass |
| `block/feal-nx.js` | 3 / 3 | 3 / 3 pass | 3 / 3 pass | 3 / 3 pass | 3 / 3 pass |
| `block/feal.js` | 1 / 1 | 1 / 1 pass | 1 / 1 pass | 1 / 1 pass | 1 / 1 pass |
| `block/ff.js` | 28 / 28 | refused: PLY1105: 'IAlgorithmInstance.Result' holds both a list of number and uint8[] | refused: PLY1105: 'IAlgorithmInstance.Result' holds both a list of number and uint8[] | refused: PLY1105: 'IAlgorithmInstance.Result' holds both a list of number and uint8[] | refused: PLY1105: 'IAlgorithmInstance.Result' holds both a list of number and uint8[] |
| `block/forkskinny.js` | 4 / 4 | 4 / 4 pass | 4 / 4 pass | 4 / 4 pass | 4 / 4 pass |
| `block/frog.js` | 10 / 10 | 10 / 10 pass | does not build: E0282: type annotations needed | 10 / 10 pass | 10 / 10 pass |
| `block/gift128.js` | 5 / 5 | 5 / 5 pass | 5 / 5 pass | 5 / 5 pass | 5 / 5 pass |
| `block/gost.js` | 5 / 5 | 5 / 5 pass | 5 / 5 pass | 5 / 5 pass | 5 / 5 pass |
| `block/grand-cru.js` | 4 / 4 | 4 / 4 pass | 4 / 4 pass | 4 / 4 pass | 4 / 4 pass |
| `block/hierocrypt-l1.js` | 1 / 1 | 1 / 1 pass | 1 / 1 pass | 1 / 1 pass | 1 / 1 pass |
| `block/hierocrypt3.js` | 1 / 1 | 1 / 1 pass | 1 / 1 pass | 1 / 1 pass | 1 / 1 pass |
| `block/hight.js` | 3 / 3 | 3 / 3 pass | 3 / 3 pass | 3 / 3 pass | 3 / 3 pass |
| `block/hpc.js` | 5 / 5 | 5 / 5 pass | refused: PLY1550: 'a global of the type bigint[]' cannot be expressed in Rust profile 'rust2024' (in the global 'Perma') | 5 / 5 pass | 5 / 5 pass |
| `block/hurricane.js` | 4 / 4 | 4 / 4 pass | 4 / 4 pass | 4 / 4 pass | 4 / 4 pass |
| `block/ice.js` | 3 / 3 | 3 / 3 pass | 3 / 3 pass | 3 / 3 pass | 3 / 3 pass |
| `block/idea.js` | 6 / 6 | 6 / 6 pass | 6 / 6 pass | 6 / 6 pass | 6 / 6 pass |
| `block/kalyna.js` | 2 / 2 | 2 / 2 pass | refused: PLY1550: 'a collection held by two variables' cannot be expressed in Rust profile 'rust2024' (in the function 'setKey22') | 2 / 2 pass | 2 / 2 pass |
| `block/kasumi.js` | 11 / 11 | 11 / 11 pass | 11 / 11 pass | 11 / 11 pass | 11 / 11 pass |
| `block/keeloq.js` | 3 / 3 | 3 / 3 pass | 3 / 3 pass | 3 / 3 pass | 3 / 3 pass |
| `block/khazad.js` | 9 / 9 | 9 / 9 pass | 9 / 9 pass | 9 / 9 pass | 9 / 9 pass |
| `block/khufu.js` | 8 / 8 | 8 / 8 pass | 8 / 8 pass | 8 / 8 pass | 8 / 8 pass |
| `block/kuznyechik.js` | 2 / 2 | 2 / 2 pass | 2 / 2 pass | 2 / 2 pass | 2 / 2 pass |
| `block/lblock.js` | 2 / 2 | 2 / 2 pass | 2 / 2 pass | 2 / 2 pass | 2 / 2 pass |
| `block/lea.js` | 3 / 3 | 3 / 3 pass | 3 / 3 pass | 3 / 3 pass | 3 / 3 pass |
| `block/lion.js` | 1 / 1 | 1 / 1 pass | refused: PLY1560: exception region in the function 'LIONInstance._hash' cannot be emitted under the trap policy 'panic': 'a catch of a class a trap belongs to, around code that may trap' is not supported by the Rust backend | 1 / 1 pass | 1 / 1 pass |
| `block/loki.js` | 4 / 4 | 4 / 4 pass | 4 / 4 pass | 4 / 4 pass | 4 / 4 pass |
| `block/lucifer.js` | 6 / 6 | refused: PLY1102: 'an initializer that calls buildTcb, which reads or writes a variable of the module' is not supported yet | refused: PLY1102: 'an initializer that calls buildTcb, which reads or writes a variable of the module' is not supported yet | refused: PLY1102: 'an initializer that calls buildTcb, which reads or writes a variable of the module' is not supported yet | refused: PLY1102: 'an initializer that calls buildTcb, which reads or writes a variable of the module' is not supported yet |
| `block/macguffin.js` | 5 / 5 | 5 / 5 pass | 5 / 5 pass | 5 / 5 pass | 5 / 5 pass |
| `block/magenta.js` | 9 / 9 | 9 / 9 pass | refused: PLY1550: 'a collection held by two variables' cannot be expressed in Rust profile 'rust2024' (in the function 'MagentaInstance._encryptBlock') | 9 / 9 pass | 9 / 9 pass |
| `block/magma.js` | 2 / 2 | 2 / 2 pass | refused: PLY1550: 'a closure that captures an array and may outlive the call it is made for' cannot be expressed in Rust profile 'rust2024' (in the function 'MagmaInstance.set_key') | 2 / 2 pass | 2 / 2 pass |
| `block/mantis.js` | 1 / 1 | 1 / 1 pass | 1 / 1 pass | 1 / 1 pass | 1 / 1 pass |
| `block/mars.js` | 10 / 10 | 10 / 10 pass | 10 / 10 pass | 10 / 10 pass | 10 / 10 pass |
| `block/mercy.js` | 3 / 3 | 3 / 3 pass | 3 / 3 pass | 3 / 3 pass | 3 / 3 pass |
| `block/midori.js` | 4 / 4 | refused: PLY1102: 'an initializer that calls buildSSB, which reads or writes a variable of the module' is not supported yet | refused: PLY1102: 'an initializer that calls buildSSB, which reads or writes a variable of the module' is not supported yet | refused: PLY1102: 'an initializer that calls buildSSB, which reads or writes a variable of the module' is not supported yet | refused: PLY1102: 'an initializer that calls buildSSB, which reads or writes a variable of the module' is not supported yet |
| `block/misty.js` | 8 / 8 | 8 / 8 pass | 8 / 8 pass | 8 / 8 pass | 8 / 8 pass |
| `block/multi2.js` | 2 / 2 | 2 / 2 pass | 2 / 2 pass | 2 / 2 pass | 2 / 2 pass |
| `block/newdes.js` | 3 / 3 | 3 / 3 pass | 3 / 3 pass | 3 / 3 pass | 3 / 3 pass |
| `block/noekeon.js` | 6 / 6 | 6 / 6 pass | 6 / 6 pass | 6 / 6 pass | 6 / 6 pass |
| `block/present.js` | 8 / 8 | 8 / 8 pass | 8 / 8 pass | 8 / 8 pass | 8 / 8 pass |
| `block/pride.js` | 5 / 5 | 5 / 5 pass | 5 / 5 pass | 5 / 5 pass | 5 / 5 pass |
| `block/pyjamask128.js` | 1 / 1 | 1 / 1 pass | 1 / 1 pass | 1 / 1 pass | 1 / 1 pass |
| `block/rc.js` | 11 / 11 | 11 / 11 pass | 11 / 11 pass | 11 / 11 pass | 11 / 11 pass |
| `block/redoc.js` | 13 / 13 | refused: PLY1102: ''redoc2Tables', a { perm, sub, inv, encl } that may be null' is not supported yet | refused: PLY1102: ''redoc2Tables', a { perm, sub, inv, encl } that may be null' is not supported yet | refused: PLY1102: ''redoc2Tables', a { perm, sub, inv, encl } that may be null' is not supported yet | refused: PLY1102: ''redoc2Tables', a { perm, sub, inv, encl } that may be null' is not supported yet |
| `block/rhx.js` | 3 / 3 | 3 / 3 pass | 3 / 3 pass | 3 / 3 pass | 3 / 3 pass |
| `block/rijndael.js` | 9 / 9 | 9 / 9 pass | 9 / 9 pass | 9 / 9 pass | 9 / 9 pass |
| `block/safer.js` | 8 / 8 | 8 / 8 pass | 8 / 8 pass | 8 / 8 pass | 8 / 8 pass |
| `block/saferp.js` | 6 / 6 | 6 / 6 pass | 6 / 6 pass | 6 / 6 pass | 6 / 6 pass |
| `block/sc2000.js` | 7 / 7 | 7 / 7 pass | 7 / 7 pass | 7 / 7 pass | 7 / 7 pass |
| `block/seed.js` | 5 / 5 | 5 / 5 pass | 5 / 5 pass | 5 / 5 pass | 5 / 5 pass |
| `block/serpent.js` | 6 / 6 | 6 / 6 pass | 6 / 6 pass | 6 / 6 pass | 6 / 6 pass |
| `block/shacal-1.js` | 3 / 3 | 3 / 3 pass | 3 / 3 pass | 3 / 3 pass | 3 / 3 pass |
| `block/shacal-2.js` | 1 / 1 | 1 / 1 pass | 1 / 1 pass | 1 / 1 pass | 1 / 1 pass |
| `block/shark-cboxes.data.js` | 0 / 0 (registers no algorithm) | refused: PLY1102: 'a file without a function' is not supported yet | refused: PLY1102: 'a file without a function' is not supported yet | refused: PLY1102: 'a file without a function' is not supported yet | refused: PLY1102: 'a file without a function' is not supported yet |
| `block/shark.js` | 7 / 7 | refused: PLY1102: 'a spread in a literal of a list of uint32[], of which the IR has no array' is not supported yet | refused: PLY1102: 'a spread in a literal of a list of uint32[], of which the IR has no array' is not supported yet | refused: PLY1102: 'a spread in a literal of a list of uint32[], of which the IR has no array' is not supported yet | refused: PLY1102: 'a spread in a literal of a list of uint32[], of which the IR has no array' is not supported yet |
| `block/shx.js` | 2 / 2 | 2 / 2 pass | 2 / 2 pass | 2 / 2 pass | 2 / 2 pass |
| `block/simeck.js` | 20 / 20 | 20 / 20 pass | 20 / 20 pass | 20 / 20 pass | 20 / 20 pass |
| `block/simon.js` | 4 / 4 | 4 / 4 pass | 4 / 4 pass | 4 / 4 pass | 4 / 4 pass |
| `block/skinny128.js` | 3 / 3 | 3 / 3 pass | 3 / 3 pass | 3 / 3 pass | 3 / 3 pass |
| `block/skip32.js` | 4 / 4 | 4 / 4 pass | 4 / 4 pass | 4 / 4 pass | 4 / 4 pass |
| `block/skipjack.js` | 5 / 5 | 5 / 5 pass | 5 / 5 pass | 5 / 5 pass | 5 / 5 pass |
| `block/sm4.js` | 3 / 3 | 3 / 3 pass | 3 / 3 pass | 3 / 3 pass | 3 / 3 pass |
| `block/speck.js` | 4 / 4 | 4 / 4 pass | 4 / 4 pass | 4 / 4 pass | 4 / 4 pass |
| `block/speed.js` | 3 / 3 | 3 / 3 pass | 3 / 3 pass | 3 / 3 pass | 3 / 3 pass |
| `block/square.js` | 9 / 9 | 9 / 9 pass | 9 / 9 pass | 9 / 9 pass | 9 / 9 pass |
| `block/tea.js` | 5 / 5 | 5 / 5 pass | does not build: E0384: cannot assign twice to immutable variable `t0` | 5 / 5 pass | 5 / 5 pass |
| `block/threefish.js` | 1 / 1 | 1 / 1 pass | 0 / 1 pass; Threefish #1: the translation panicked: RefCell already borrowed | 1 / 1 pass | 1 / 1 pass |
| `block/thx.js` | 2 / 2 | 2 / 2 pass | 2 / 2 pass | 2 / 2 pass | 2 / 2 pass |
| `block/tnepres.js` | 13 / 13 | 13 / 13 pass | 13 / 13 pass | 13 / 13 pass | 13 / 13 pass |
| `block/twine.js` | 2 / 2 | 2 / 2 pass | 2 / 2 pass | 2 / 2 pass | 2 / 2 pass |
| `block/twofish.js` | 7 / 7 | 7 / 7 pass | 7 / 7 pass | 7 / 7 pass | 7 / 7 pass |
| `block/unicorn-a.js` | 1 / 1 | refused: PLY1105: 'right' holds both uint8[] and a list of number | refused: PLY1105: 'right' holds both uint8[] and a list of number | refused: PLY1105: 'right' holds both uint8[] and a list of number | refused: PLY1105: 'right' holds both uint8[] and a list of number |
| `block/xtea.js` | 2 / 2 | 2 / 2 pass | refused: PLY1550: 'a variable that names a field's array where the function touches the field otherwise while it lives' cannot be expressed in Rust profile 'rust2024' (in the function 'XTEAInstance.set_key') | 2 / 2 pass | 2 / 2 pass |
| `block/xxtea.js` | 3 / 3 | 3 / 3 pass | 3 / 3 pass | 3 / 3 pass | 3 / 3 pass |
| `checksum/aba-routing.js` | 3 / 3 | 3 / 3 pass | 3 / 3 pass | 3 / 3 pass | 3 / 3 pass |
| `checksum/adler.js` | 11 / 11 | 11 / 11 pass | 11 / 11 pass | 11 / 11 pass | 11 / 11 pass |
| `checksum/bsd-checksum.js` | 3 / 3 | 3 / 3 pass | 3 / 3 pass | 3 / 3 pass | 3 / 3 pass |
| `checksum/check-digit.js` | 12 / 12 | 12 / 12 pass | 12 / 12 pass | 12 / 12 pass | 12 / 12 pass |
| `checksum/complement.js` | 8 / 8 | 8 / 8 pass | 8 / 8 pass | 8 / 8 pass | 8 / 8 pass |
| `checksum/constant-weight.js` | 4 / 4 | 4 / 4 pass | 4 / 4 pass | 4 / 4 pass | 4 / 4 pass |
| `checksum/crc.js` | 60 / 60 | 60 / 60 pass | 60 / 60 pass | 60 / 60 pass | 60 / 60 pass |
| `checksum/cusip-checksum.js` | 3 / 3 | 3 / 3 pass | 3 / 3 pass | 3 / 3 pass | 3 / 3 pass |
| `checksum/damm.js` | 3 / 3 | 3 / 3 pass | 3 / 3 pass | 3 / 3 pass | 3 / 3 pass |
| `checksum/ean13-checksum.js` | 3 / 3 | 3 / 3 pass | 3 / 3 pass | 3 / 3 pass | 3 / 3 pass |
| `checksum/ean8-checksum.js` | 3 / 3 | 3 / 3 pass | 3 / 3 pass | 3 / 3 pass | 3 / 3 pass |
| `checksum/fletcher.js` | 15 / 15 | 15 / 15 pass | 15 / 15 pass | 15 / 15 pass | 15 / 15 pass |
| `checksum/gtin-checksum.js` | 3 / 3 | 3 / 3 pass | 3 / 3 pass | 3 / 3 pass | 3 / 3 pass |
| `checksum/iban-checksum.js` | 3 / 3 | 3 / 3 pass | 3 / 3 pass | 3 / 3 pass | 3 / 3 pass |
| `checksum/iccid-checksum.js` | 3 / 3 | 3 / 3 pass | 3 / 3 pass | 3 / 3 pass | 3 / 3 pass |
| `checksum/imei-checksum.js` | 3 / 3 | 3 / 3 pass | 3 / 3 pass | 3 / 3 pass | 3 / 3 pass |
| `checksum/internet-checksum.js` | 4 / 4 | 4 / 4 pass | 4 / 4 pass | 4 / 4 pass | 4 / 4 pass |
| `checksum/isbn.js` | 6 / 6 | 6 / 6 pass | 6 / 6 pass | 6 / 6 pass | 6 / 6 pass |
| `checksum/isin-checksum.js` | 3 / 3 | 3 / 3 pass | 3 / 3 pass | 3 / 3 pass | 3 / 3 pass |
| `checksum/issn-checksum.js` | 3 / 3 | 3 / 3 pass | 3 / 3 pass | 3 / 3 pass | 3 / 3 pass |
| `checksum/lrc.js` | 2 / 2 | 2 / 2 pass | 2 / 2 pass | 2 / 2 pass | 2 / 2 pass |
| `checksum/luhn.js` | 3 / 3 | 3 / 3 pass | 3 / 3 pass | 3 / 3 pass | 3 / 3 pass |
| `checksum/modulo.js` | 9 / 9 | 9 / 9 pass | 9 / 9 pass | 9 / 9 pass | 9 / 9 pass |
| `checksum/nmea-0183.js` | 3 / 3 | refused: PLY1105: the elements of 'expected' hold both number and bigint | refused: PLY1105: the elements of 'expected' hold both number and bigint | refused: PLY1105: the elements of 'expected' hold both number and bigint | refused: PLY1105: the elements of 'expected' hold both number and bigint |
| `checksum/npi-checksum.js` | 3 / 3 | 3 / 3 pass | 3 / 3 pass | 3 / 3 pass | 3 / 3 pass |
| `checksum/parity.js` | 12 / 12 | 12 / 12 pass | 12 / 12 pass | 12 / 12 pass | 12 / 12 pass |
| `checksum/planet-checksum.js` | 3 / 3 | 3 / 3 pass | 3 / 3 pass | 3 / 3 pass | 3 / 3 pass |
| `checksum/postnet-checksum.js` | 3 / 3 | 3 / 3 pass | 3 / 3 pass | 3 / 3 pass | 3 / 3 pass |
| `checksum/sedol-checksum.js` | 3 / 3 | 3 / 3 pass | 3 / 3 pass | 3 / 3 pass | 3 / 3 pass |
| `checksum/sum-checksum.js` | 5 / 5 | 5 / 5 pass | 5 / 5 pass | 5 / 5 pass | 5 / 5 pass |
| `checksum/sysv-checksum.js` | 3 / 3 | 3 / 3 pass | 3 / 3 pass | 3 / 3 pass | 3 / 3 pass |
| `checksum/unix-sum.js` | 8 / 8 | 8 / 8 pass | 8 / 8 pass | 8 / 8 pass | 8 / 8 pass |
| `checksum/upc-ean.js` | 3 / 3 | 3 / 3 pass | 3 / 3 pass | 3 / 3 pass | 3 / 3 pass |
| `checksum/upca-checksum.js` | 3 / 3 | 3 / 3 pass | 3 / 3 pass | 3 / 3 pass | 3 / 3 pass |
| `checksum/verhoeff.js` | 3 / 3 | 3 / 3 pass | 3 / 3 pass | 3 / 3 pass | 3 / 3 pass |
| `checksum/vin-checksum.js` | 3 / 3 | 3 / 3 pass | 3 / 3 pass | 3 / 3 pass | 3 / 3 pass |
| `checksum/xor-checksum.js` | 3 / 3 | refused: PLY1102: 'int32 where bigint is expected' is not supported yet | refused: PLY1102: 'int32 where bigint is expected' is not supported yet | refused: PLY1102: 'int32 where bigint is expected' is not supported yet | refused: PLY1102: 'int32 where bigint is expected' is not supported yet |
| `classical/affine.js` | 3 / 3 | 3 / 3 pass | 3 / 3 pass | 3 / 3 pass | 3 / 3 pass |
| `classical/al-kindi-frequency.js` | 2 / 2 | 2 / 2 pass | does not build: E0282: type annotations needed | 2 / 2 pass | 2 / 2 pass |
| `classical/autokey.js` | 3 / 3 | 3 / 3 pass | 3 / 3 pass | 3 / 3 pass | 3 / 3 pass |
| `classical/bazeries.js` | 3 / 3 | 1 / 3 pass; Bazeries Cylinder Cipher #1: Result threw ArgumentOutOfRangeException: Index was out of range. Must be non-negative and less than the size of the collection. (Parameter 'index') | does not build: E0515: cannot return reference to temporary value | 1 / 3 pass; Bazeries Cylinder Cipher #1: the translation threw ArgumentOutOfRangeError: argument out of range (bazeries.py:455) | 1 / 3 pass; Bazeries Cylinder Cipher #1: the translation threw ContractViolation: index 4 |
| `classical/beaufort.js` | 3 / 3 | 3 / 3 pass | 3 / 3 pass | 3 / 3 pass | 3 / 3 pass |
| `classical/bifid.js` | 4 / 4 | 4 / 4 pass | refused: PLY1550: 'a list of str[]' cannot be expressed in Rust profile 'rust2024' (in the function 'BifidCipher.ctor') | 4 / 4 pass | 4 / 4 pass |
| `classical/cadaenus.js` | 3 / 3 | 0 / 3 pass; CADAENUS Cipher #1: System.Reflection.TargetInvocationException : Exception has been thrown by the target of an invocation. | 0 / 3 pass; CADAENUS Cipher #1: the translation panicked: ArgumentOutOfRange | does not build: cadaenus.ArgumentOutOfRangeError: argument out of range | does not build: ContractViolation: index 13 |
| `classical/caesar.js` | 5 / 5 | 5 / 5 pass | 5 / 5 pass | 5 / 5 pass | 5 / 5 pass |
| `classical/columnar.js` | 3 / 3 | refused: PLY1102: 'localeCompare, which depends on the locale' is not supported yet | refused: PLY1102: 'localeCompare, which depends on the locale' is not supported yet | refused: PLY1102: 'localeCompare, which depends on the locale' is not supported yet | refused: PLY1102: 'localeCompare, which depends on the locale' is not supported yet |
| `classical/enigma.js` | 4 / 4 | 4 / 4 pass | 4 / 4 pass | 4 / 4 pass | 4 / 4 pass |
| `classical/foursquare.js` | 3 / 3 | refused: PLY1101: parameter 'data' of 'FourSquareInstance.Feed' has no supported JSDoc type | refused: PLY1101: parameter 'data' of 'FourSquareInstance.Feed' has no supported JSDoc type | refused: PLY1101: parameter 'data' of 'FourSquareInstance.Feed' has no supported JSDoc type | refused: PLY1101: parameter 'data' of 'FourSquareInstance.Feed' has no supported JSDoc type |
| `classical/gronsfeld.js` | 5 / 5 | 5 / 5 pass | 5 / 5 pass | 5 / 5 pass | 5 / 5 pass |
| `classical/hill.js` | 4 / 4 | refused: PLY1102: 'split with a regular expression' is not supported yet | refused: PLY1102: 'split with a regular expression' is not supported yet | refused: PLY1102: 'split with a regular expression' is not supported yet | refused: PLY1102: 'split with a regular expression' is not supported yet |
| `classical/jefferson-wheel.js` | 2 / 2 | refused: PLY1105: the elements of 'arr' hold both string and number | refused: PLY1105: the elements of 'arr' hold both string and number | refused: PLY1105: the elements of 'arr' hold both string and number | refused: PLY1105: the elements of 'arr' hold both string and number |
| `classical/nihilist.js` | 4 / 4 | refused: PLY1101: parameter 'data' of 'NihilistInstance.Feed' has no supported JSDoc type | refused: PLY1101: parameter 'data' of 'NihilistInstance.Feed' has no supported JSDoc type | refused: PLY1101: parameter 'data' of 'NihilistInstance.Feed' has no supported JSDoc type | refused: PLY1101: parameter 'data' of 'NihilistInstance.Feed' has no supported JSDoc type |
| `classical/phillips.js` | 2 / 2 | refused: PLY1101: parameter 'data' of 'PhillipsInstance.Feed' has no supported JSDoc type | refused: PLY1101: parameter 'data' of 'PhillipsInstance.Feed' has no supported JSDoc type | refused: PLY1101: parameter 'data' of 'PhillipsInstance.Feed' has no supported JSDoc type | refused: PLY1101: parameter 'data' of 'PhillipsInstance.Feed' has no supported JSDoc type |
| `classical/pigpen.js` | 2 / 2 | 2 / 2 pass | 2 / 2 pass | 2 / 2 pass | 2 / 2 pass |
| `classical/playfair.js` | 3 / 3 | refused: PLY1102: 'string list list where string[] list is expected' is not supported yet | refused: PLY1102: 'string list list where string[] list is expected' is not supported yet | refused: PLY1102: 'string list list where string[] list is expected' is not supported yet | refused: PLY1102: 'string list list where string[] list is expected' is not supported yet |
| `classical/polybius.js` | 3 / 3 | refused: PLY1102: 'split with a regular expression' is not supported yet | refused: PLY1102: 'split with a regular expression' is not supported yet | refused: PLY1102: 'split with a regular expression' is not supported yet | refused: PLY1102: 'split with a regular expression' is not supported yet |
| `classical/porta.js` | 3 / 3 | 3 / 3 pass | 3 / 3 pass | 3 / 3 pass | 3 / 3 pass |
| `classical/railfence.js` | 5 / 5 | 5 / 5 pass | 5 / 5 pass | 5 / 5 pass | 5 / 5 pass |
| `classical/scytale.js` | 2 / 2 | 2 / 2 pass | 2 / 2 pass | 2 / 2 pass | 2 / 2 pass |
| `classical/solitaire.js` | 3 / 3 | 3 / 3 pass | 0 / 3 pass; Solitaire Cipher #1: the translation panicked: RefCell already borrowed | 3 / 3 pass | 3 / 3 pass |
| `classical/trifid.js` | 3 / 3 | refused: PLY1101: parameter 'data' of 'TrifidInstance.Feed' has no supported JSDoc type | refused: PLY1101: parameter 'data' of 'TrifidInstance.Feed' has no supported JSDoc type | refused: PLY1101: parameter 'data' of 'TrifidInstance.Feed' has no supported JSDoc type | refused: PLY1101: parameter 'data' of 'TrifidInstance.Feed' has no supported JSDoc type |
| `classical/twosquare.js` | 2 / 2 | refused: PLY1101: parameter 'data' of 'TwoSquareInstance.Feed' has no supported JSDoc type | refused: PLY1101: parameter 'data' of 'TwoSquareInstance.Feed' has no supported JSDoc type | refused: PLY1101: parameter 'data' of 'TwoSquareInstance.Feed' has no supported JSDoc type | refused: PLY1101: parameter 'data' of 'TwoSquareInstance.Feed' has no supported JSDoc type |
| `classical/vigenere.js` | 5 / 5 | 5 / 5 pass | 5 / 5 pass | 5 / 5 pass | 5 / 5 pass |
| `compression/ace-archiver.js` | 4 / 4 | 4 / 4 pass | 4 / 4 pass | 4 / 4 pass | 4 / 4 pass |
| `compression/adaptive-huffman.js` | 7 / 7 | 7 / 7 pass | does not build: E0506: cannot assign to `node` because it is borrowed | 7 / 7 pass | 7 / 7 pass |
| `compression/ans.js` | 9 / 9 | 9 / 9 pass | refused: PLY1550: 'a collection held by two variables' cannot be expressed in Rust profile 'rust2024' (in the function 'UABSInstance._compress') | 9 / 9 pass | 9 / 9 pass |
| `compression/aplib.js` | 5 / 5 | 5 / 5 pass | 5 / 5 pass | 5 / 5 pass | 5 / 5 pass |
| `compression/arithmetic.js` | 4 / 4 | 4 / 4 pass | 4 / 4 pass | 4 / 4 pass | 4 / 4 pass |
| `compression/arj.js` | 4 / 4 | 4 / 4 pass | refused: PLY1550: 'a captured variable of the type f64? that is assigned' cannot be expressed in Rust profile 'rust2024' (in the function 'makeTree') | 4 / 4 pass | 4 / 4 pass |
| `compression/balz.js` | 6 / 6 | 6 / 6 pass | 6 / 6 pass | 6 / 6 pass | 6 / 6 pass |
| `compression/bcj-arm-thumb.js` | 2 / 2 | 2 / 2 pass | 2 / 2 pass | 2 / 2 pass | 2 / 2 pass |
| `compression/bcj-arm.js` | 2 / 2 | 2 / 2 pass | 2 / 2 pass | 2 / 2 pass | 2 / 2 pass |
| `compression/bcj-arm64.js` | 3 / 3 | 3 / 3 pass | 3 / 3 pass | 3 / 3 pass | 3 / 3 pass |
| `compression/bcj-ia64.js` | 2 / 2 | 2 / 2 pass | 2 / 2 pass | 2 / 2 pass | 2 / 2 pass |
| `compression/bcj-powerpc.js` | 2 / 2 | 2 / 2 pass | 2 / 2 pass | 2 / 2 pass | 2 / 2 pass |
| `compression/bcj-riscv.js` | 5 / 5 | 5 / 5 pass | 5 / 5 pass | 5 / 5 pass | 5 / 5 pass |
| `compression/bcj-sparc.js` | 2 / 2 | 2 / 2 pass | 2 / 2 pass | 2 / 2 pass | 2 / 2 pass |
| `compression/bcj-x86.js` | 3 / 3 | 3 / 3 pass | 3 / 3 pass | 3 / 3 pass | 3 / 3 pass |
| `compression/bcm.js` | 6 / 6 | 6 / 6 pass | refused: PLY1550: 'a global array of the type i16[] without a first value of a known length' cannot be expressed in Rust profile 'rust2024' (in the global 'CM_SQUASH_TABLE') | 6 / 6 pass | 6 / 6 pass |
| `compression/bpe.js` | 3 / 3 | 3 / 3 pass | 3 / 3 pass | 3 / 3 pass | 3 / 3 pass |
| `compression/brieflz.js` | 8 / 8 | 8 / 8 pass | 8 / 8 pass | 8 / 8 pass | 8 / 8 pass |
| `compression/brotli-dictionary.data.js` | 0 / 0 (registers no algorithm) | refused: PLY1102: 'an array in the variable DOFFSET of the module that is computed when the module loads' is not supported yet | refused: PLY1102: 'an array in the variable DOFFSET of the module that is computed when the module loads' is not supported yet | refused: PLY1102: 'an array in the variable DOFFSET of the module that is computed when the module loads' is not supported yet | refused: PLY1102: 'an array in the variable DOFFSET of the module that is computed when the module loads' is not supported yet |
| `compression/brotli.js` | 8 / 8 | refused: PLY1102: 'the module 'BrotliDictionary' as a value' is not supported yet | refused: PLY1102: 'the module 'BrotliDictionary' as a value' is not supported yet | refused: PLY1102: 'the module 'BrotliDictionary' as a value' is not supported yet | refused: PLY1102: 'the module 'BrotliDictionary' as a value' is not supported yet |
| `compression/bsc.js` | 5 / 5 | 5 / 5 pass | refused: PLY1550: 'a collection held by two variables' cannot be expressed in Rust profile 'rust2024' (in the function 'sortRotations') | 5 / 5 pass | 5 / 5 pass |
| `compression/bwt-advanced.js` | 6 / 6 | 6 / 6 pass | 6 / 6 pass | 6 / 6 pass | 6 / 6 pass |
| `compression/bwt.js` | 6 / 6 | 6 / 6 pass | 6 / 6 pass | 6 / 6 pass | 6 / 6 pass |
| `compression/bzip2.js` | 6 / 6 | 6 / 6 pass | refused: PLY1550: 'the identity of an array or a list' cannot be expressed in Rust profile 'rust2024' (in the function 'stableSortByRankPairs') | 6 / 6 pass | 6 / 6 pass |
| `compression/cmix.js` | 4 / 4 | refused: PLY1102: 'a regular expression with the flag u' is not supported yet | refused: PLY1102: 'a regular expression with the flag u' is not supported yet | refused: PLY1102: 'a regular expression with the flag u' is not supported yet | refused: PLY1102: 'a regular expression with the flag u' is not supported yet |
| `compression/crush.js` | 6 / 6 | 6 / 6 pass | 6 / 6 pass | 6 / 6 pass | 6 / 6 pass |
| `compression/csc.js` | 4 / 4 | 4 / 4 pass | refused: PLY1550: 'a global array of the type i16[] without a first value of a known length' cannot be expressed in Rust profile 'rust2024' (in the global 'CM_SQUASH_TABLE') | 4 / 4 pass | 4 / 4 pass |
| `compression/ctw-willems.js` | 7 / 7 | 7 / 7 pass | does not build: E0506: cannot assign to `cur` because it is borrowed | 7 / 7 pass | 7 / 7 pass |
| `compression/ctw.js` | 8 / 8 | 8 / 8 pass | 8 / 8 pass | 8 / 8 pass | 8 / 8 pass |
| `compression/deflate-simple.js` | 7 / 7 | 7 / 7 pass | 7 / 7 pass | 7 / 7 pass | 7 / 7 pass |
| `compression/deflate.js` | 3 / 3 | 3 / 3 pass | 3 / 3 pass | 3 / 3 pass | 3 / 3 pass |
| `compression/deflate64.js` | 3 / 3 | 3 / 3 pass | 3 / 3 pass | 3 / 3 pass | 3 / 3 pass |
| `compression/delta-filter.js` | 4 / 4 | 4 / 4 pass | 4 / 4 pass | 4 / 4 pass | 4 / 4 pass |
| `compression/delta.js` | 3 / 3 | 3 / 3 pass | 3 / 3 pass | 3 / 3 pass | 3 / 3 pass |
| `compression/density.js` | 6 / 6 | 6 / 6 pass | 6 / 6 pass | 6 / 6 pass | 6 / 6 pass |
| `compression/dmc.js` | 3 / 3 | 3 / 3 pass | 3 / 3 pass | 3 / 3 pass | 3 / 3 pass |
| `compression/dna-compression.js` | 4 / 4 | 4 / 4 pass | 4 / 4 pass | 4 / 4 pass | 4 / 4 pass |
| `compression/doublespace.js` | 5 / 5 | 5 / 5 pass | 5 / 5 pass | 5 / 5 pass | 5 / 5 pass |
| `compression/dpcm.js` | 4 / 4 | 4 / 4 pass | 4 / 4 pass | 4 / 4 pass | 4 / 4 pass |
| `compression/drivespace.js` | 5 / 5 | 5 / 5 pass | 5 / 5 pass | 5 / 5 pass | 5 / 5 pass |
| `compression/ds-lz77-doublespace.js` | 7 / 7 | 7 / 7 pass | 7 / 7 pass | 7 / 7 pass | 7 / 7 pass |
| `compression/ds-lz77.js` | 3 / 3 | 3 / 3 pass | 3 / 3 pass | 3 / 3 pass | 3 / 3 pass |
| `compression/elias-delta.js` | 2 / 2 | 2 / 2 pass | 2 / 2 pass | 2 / 2 pass | 2 / 2 pass |
| `compression/elias-gamma.js` | 2 / 2 | 2 / 2 pass | 2 / 2 pass | 2 / 2 pass | 2 / 2 pass |
| `compression/exp-golomb.js` | 7 / 7 | 7 / 7 pass | 7 / 7 pass | 7 / 7 pass | 7 / 7 pass |
| `compression/fastlz.js` | 6 / 6 | 6 / 6 pass | 6 / 6 pass | 6 / 6 pass | 6 / 6 pass |
| `compression/fibonacci.js` | 8 / 8 | 8 / 8 pass | 8 / 8 pass | 8 / 8 pass | 8 / 8 pass |
| `compression/fse.js` | 10 / 10 | 10 / 10 pass | 10 / 10 pass | 10 / 10 pass | 10 / 10 pass |
| `compression/golomb-bitstream.js` | 5 / 5 | 5 / 5 pass | refused: PLY1550: 'a collection held by two variables' cannot be expressed in Rust profile 'rust2024' (in the function 'GolombBitStreamInstance._decode') | 5 / 5 pass | 5 / 5 pass |
| `compression/golomb.js` | 9 / 9 | 9 / 9 pass | 9 / 9 pass | 9 / 9 pass | 9 / 9 pass |
| `compression/huffman-code-lengths.data.js` | 0 / 0 (registers no algorithm) | translated; no known-answer test a translation can be checked on | translated; no known-answer test a translation can be checked on | translated; no known-answer test a translation can be checked on | translated; no known-answer test a translation can be checked on |
| `compression/huffman.js` | 2 / 2 | 2 / 2 pass | does not build: E0506: cannot assign to `node` because it is borrowed | 2 / 2 pass | 2 / 2 pass |
| `compression/ibm842.js` | 5 / 5 | 5 / 5 pass | 5 / 5 pass | 5 / 5 pass | 5 / 5 pass |
| `compression/implode.js` | 5 / 5 | 5 / 5 pass | does not build: E0506: cannot assign to `node` because it is borrowed | 5 / 5 pass | 5 / 5 pass |
| `compression/levenshtein-coding.js` | 4 / 4 | 4 / 4 pass | 4 / 4 pass | 4 / 4 pass | 4 / 4 pass |
| `compression/lizard.js` | 5 / 5 | 5 / 5 pass | 5 / 5 pass | 5 / 5 pass | 5 / 5 pass |
| `compression/lz4-frame.js` | 7 / 7 | 7 / 7 pass | 7 / 7 pass | 7 / 7 pass | 7 / 7 pass |
| `compression/lz4.js` | 5 / 5 | 5 / 5 pass | 5 / 5 pass | 5 / 5 pass | 5 / 5 pass |
| `compression/lz77-optimal.js` | 7 / 7 | 7 / 7 pass | refused: PLY1550: 'a collection held by two variables' cannot be expressed in Rust profile 'rust2024' (in the function 'optimalParse') | 7 / 7 pass | 7 / 7 pass |
| `compression/lz77.js` | 5 / 5 | 5 / 5 pass | 5 / 5 pass | 5 / 5 pass | 5 / 5 pass |
| `compression/lz78.js` | 7 / 7 | 7 / 7 pass | 7 / 7 pass | 7 / 7 pass | 7 / 7 pass |
| `compression/lzap.js` | 7 / 7 | 7 / 7 pass | 7 / 7 pass | 7 / 7 pass | 7 / 7 pass |
| `compression/lzav.js` | 5 / 5 | 5 / 5 pass | 5 / 5 pass | 5 / 5 pass | 5 / 5 pass |
| `compression/lzf.js` | 11 / 11 | 11 / 11 pass | 11 / 11 pass | 11 / 11 pass | 11 / 11 pass |
| `compression/lzfse.js` | 7 / 7 | 7 / 7 pass | 7 / 7 pass | 7 / 7 pass | 7 / 7 pass |
| `compression/lzfx.js` | 6 / 6 | 6 / 6 pass | 6 / 6 pass | 6 / 6 pass | 6 / 6 pass |
| `compression/lzg.js` | 9 / 9 | 9 / 9 pass | 9 / 9 pass | 9 / 9 pass | 9 / 9 pass |
| `compression/lzh.js` | 8 / 8 | 8 / 8 pass | 8 / 8 pass | 8 / 8 pass | 8 / 8 pass |
| `compression/lzham.js` | 5 / 5 | 5 / 5 pass | 5 / 5 pass | 5 / 5 pass | 5 / 5 pass |
| `compression/lzjb.js` | 6 / 6 | 6 / 6 pass | 6 / 6 pass | 6 / 6 pass | 6 / 6 pass |
| `compression/lzma.js` | 9 / 9 | 9 / 9 pass | 9 / 9 pass | 9 / 9 pass | 9 / 9 pass |
| `compression/lzmat.js` | 6 / 6 | 6 / 6 pass | 6 / 6 pass | 6 / 6 pass | 6 / 6 pass |
| `compression/lzms.js` | 6 / 6 | 6 / 6 pass | 6 / 6 pass | 6 / 6 pass | 6 / 6 pass |
| `compression/lzmw.js` | 7 / 7 | 7 / 7 pass | 7 / 7 pass | 7 / 7 pass | 7 / 7 pass |
| `compression/lzo.js` | 4 / 4 | 4 / 4 pass | 4 / 4 pass | 4 / 4 pass | 4 / 4 pass |
| `compression/lzp.js` | 5 / 5 | 5 / 5 pass | 5 / 5 pass | 5 / 5 pass | 5 / 5 pass |
| `compression/lzrle.js` | 3 / 3 | 3 / 3 pass | 3 / 3 pass | 3 / 3 pass | 3 / 3 pass |
| `compression/lzrw1.js` | 4 / 4 | 4 / 4 pass | 4 / 4 pass | 4 / 4 pass | 4 / 4 pass |
| `compression/lzrw3.js` | 8 / 8 | 8 / 8 pass | 8 / 8 pass | 8 / 8 pass | 8 / 8 pass |
| `compression/lzs.js` | 3 / 3 | 3 / 3 pass | 3 / 3 pass | 3 / 3 pass | 3 / 3 pass |
| `compression/lzss.js` | 6 / 6 | refused: PLY1105: 'body' holds both uint8[] and uint8 view | refused: PLY1105: 'body' holds both uint8[] and uint8 view | refused: PLY1105: 'body' holds both uint8[] and uint8 view | refused: PLY1105: 'body' holds both uint8[] and uint8 view |
| `compression/lzturbo.js` | 9 / 9 | 9 / 9 pass | 9 / 9 pass | 9 / 9 pass | 9 / 9 pass |
| `compression/lzvn.js` | 9 / 9 | 9 / 9 pass | 9 / 9 pass | 9 / 9 pass | 9 / 9 pass |
| `compression/lzw.js` | 6 / 6 | 6 / 6 pass | 6 / 6 pass | 6 / 6 pass | 6 / 6 pass |
| `compression/lzwl.js` | 6 / 6 | refused: PLY1102: 'sort() without a comparator, which orders the elements by their text' is not supported yet | refused: PLY1102: 'sort() without a comparator, which orders the elements by their text' is not supported yet | refused: PLY1102: 'sort() without a comparator, which orders the elements by their text' is not supported yet | refused: PLY1102: 'sort() without a comparator, which orders the elements by their text' is not supported yet |
| `compression/lzx.js` | 8 / 8 | 8 / 8 pass | 8 / 8 pass | 8 / 8 pass | 8 / 8 pass |
| `compression/mcm.js` | 4 / 4 | 4 / 4 pass | refused: PLY1550: 'a global array of the type i16[] without a first value of a known length' cannot be expressed in Rust profile 'rust2024' (in the global 'CM_SQUASH_TABLE') | 4 / 4 pass | 4 / 4 pass |
| `compression/ms-lzh.js` | 8 / 8 | refused: PLY1102: 'FIXED_LITLEN.codes' is not supported yet | refused: PLY1102: 'FIXED_LITLEN.codes' is not supported yet | refused: PLY1102: 'FIXED_LITLEN.codes' is not supported yet | refused: PLY1102: 'FIXED_LITLEN.codes' is not supported yet |
| `compression/mtf.js` | 7 / 7 | 7 / 7 pass | 7 / 7 pass | 7 / 7 pass | 7 / 7 pass |
| `compression/neural-compression.js` | 4 / 4 | refused: PLY1102: 'an initializer that calls buildSquashTable, which reads or writes a variable of the module' is not supported yet | refused: PLY1102: 'an initializer that calls buildSquashTable, which reads or writes a variable of the module' is not supported yet | refused: PLY1102: 'an initializer that calls buildSquashTable, which reads or writes a variable of the module' is not supported yet | refused: PLY1102: 'an initializer that calls buildSquashTable, which reads or writes a variable of the module' is not supported yet |
| `compression/nrv2d.js` | 3 / 3 | 3 / 3 pass | 3 / 3 pass | 3 / 3 pass | 3 / 3 pass |
| `compression/nrv2e.js` | 3 / 3 | 3 / 3 pass | 3 / 3 pass | 3 / 3 pass | 3 / 3 pass |
| `compression/omega.js` | 7 / 7 | 7 / 7 pass | 7 / 7 pass | 7 / 7 pass | 7 / 7 pass |
| `compression/packbits.js` | 8 / 8 | 8 / 8 pass | 8 / 8 pass | 8 / 8 pass | 8 / 8 pass |
| `compression/paq.js` | 5 / 5 | 5 / 5 pass | refused: PLY1550: 'a global array of the type i16[] without a first value of a known length' cannot be expressed in Rust profile 'rust2024' (in the global 'CM_SQUASH_TABLE') | 5 / 5 pass | 5 / 5 pass |
| `compression/paq8hp.js` | 4 / 4 | 4 / 4 pass | refused: PLY1550: 'a global array of the type i16[] without a first value of a known length' cannot be expressed in Rust profile 'rust2024' (in the global 'CM_SQUASH_TABLE') | 4 / 4 pass | 4 / 4 pass |
| `compression/pithy.js` | 8 / 8 | refused: PLY1105: 'result' holds both a list of number and uint8[] | refused: PLY1105: 'result' holds both a list of number and uint8[] | refused: PLY1105: 'result' holds both a list of number and uint8[] | refused: PLY1105: 'result' holds both a list of number and uint8[] |
| `compression/ppm.js` | 8 / 8 | 8 / 8 pass | 8 / 8 pass | 8 / 8 pass | 8 / 8 pass |
| `compression/ppmd.js` | 4 / 4 | 4 / 4 pass | refused: PLY1550: 'the parameter 'excluded' and a new array in one variable' cannot be expressed in Rust profile 'rust2024' (in the function 'PpmdModelH._exclude') | 4 / 4 pass | 4 / 4 pass |
| `compression/quantum.js` | 6 / 6 | 6 / 6 pass | 6 / 6 pass | 6 / 6 pass | 6 / 6 pass |
| `compression/quicklz.js` | 8 / 8 | 8 / 8 pass | 8 / 8 pass | 8 / 8 pass | 8 / 8 pass |
| `compression/range-coding.js` | 7 / 7 | 7 / 7 pass | 7 / 7 pass | 7 / 7 pass | 7 / 7 pass |
| `compression/rans.js` | 9 / 9 | 9 / 9 pass | refused: PLY1550: 'a collection held by two variables' cannot be expressed in Rust profile 'rust2024' (in the function 'encodeRans') | 9 / 9 pass | 9 / 9 pass |
| `compression/rar.js` | 4 / 4 | 4 / 4 pass | 4 / 4 pass | 4 / 4 pass | 4 / 4 pass |
| `compression/rar5.js` | 7 / 7 | 7 / 7 pass | 7 / 7 pass | 7 / 7 pass | 7 / 7 pass |
| `compression/reduce.js` | 5 / 5 | 5 / 5 pass | 5 / 5 pass | 5 / 5 pass | 5 / 5 pass |
| `compression/repair.js` | 4 / 4 | 4 / 4 pass | 2 / 4 pass; RePair #2: the translation panicked: index out of bounds: the len is 4 but the index is 18446744073709551615 | 4 / 4 pass | 4 / 4 pass |
| `compression/rle.js` | 3 / 3 | 3 / 3 pass | 3 / 3 pass | 3 / 3 pass | 3 / 3 pass |
| `compression/rolz.js` | 7 / 7 | 7 / 7 pass | 7 / 7 pass | 7 / 7 pass | 7 / 7 pass |
| `compression/rzip.js` | 7 / 7 | 7 / 7 pass | 7 / 7 pass | 7 / 7 pass | 7 / 7 pass |
| `compression/salvador.js` | 4 / 4 | 4 / 4 pass | 4 / 4 pass | 4 / 4 pass | 4 / 4 pass |
| `compression/sequitur.js` | 8 / 8 | refused: PLY1102: 'this.referrers.length = this.referrers.length - 1, a length other than 0' is not supported yet | refused: PLY1102: 'this.referrers.length = this.referrers.length - 1, a length other than 0' is not supported yet | refused: PLY1102: 'this.referrers.length = this.referrers.length - 1, a length other than 0' is not supported yet | refused: PLY1102: 'this.referrers.length = this.referrers.length - 1, a length other than 0' is not supported yet |
| `compression/shannon-fano.js` | 3 / 3 | 3 / 3 pass | does not build: E0506: cannot assign to `node` because it is borrowed | 3 / 3 pass | 3 / 3 pass |
| `compression/shoco.js` | 4 / 4 | 4 / 4 pass | 4 / 4 pass | 4 / 4 pass | 4 / 4 pass |
| `compression/shrink.js` | 5 / 5 | 5 / 5 pass | 5 / 5 pass | 5 / 5 pass | 5 / 5 pass |
| `compression/snappy.js` | 8 / 8 | 8 / 8 pass | does not build: E0596: cannot borrow `t2` as mutable, as it is not declared as mutable | 8 / 8 pass | 8 / 8 pass |
| `compression/sqx.js` | 4 / 4 | 4 / 4 pass | 4 / 4 pass | 4 / 4 pass | 4 / 4 pass |
| `compression/suffix-tree.js` | 3 / 3 | 3 / 3 pass | 3 / 3 pass | 3 / 3 pass | 3 / 3 pass |
| `compression/tans.js` | 8 / 8 | 8 / 8 pass | refused: PLY1550: 'a collection held by two variables' cannot be expressed in Rust profile 'rust2024' (in the function 'buildSpreadTable') | 8 / 8 pass | 8 / 8 pass |
| `compression/tunstall.js` | 4 / 4 | 4 / 4 pass | refused: PLY1550: 'a collection held by two variables' cannot be expressed in Rust profile 'rust2024' (in the function 'sortEntriesByPhrase') | 4 / 4 pass | 4 / 4 pass |
| `compression/ucl.js` | 6 / 6 | 6 / 6 pass | 6 / 6 pass | 6 / 6 pass | 6 / 6 pass |
| `compression/unary.js` | 4 / 4 | 4 / 4 pass | 4 / 4 pass | 4 / 4 pass | 4 / 4 pass |
| `compression/xpress.js` | 3 / 3 | 3 / 3 pass | 3 / 3 pass | 3 / 3 pass | 3 / 3 pass |
| `compression/xz-lzma2.js` | 7 / 7 | refused: PLY1102: '& on bigint and number' is not supported yet | refused: PLY1102: '& on bigint and number' is not supported yet | refused: PLY1102: '& on bigint and number' is not supported yet | refused: PLY1102: '& on bigint and number' is not supported yet |
| `compression/zling.js` | 6 / 6 | 6 / 6 pass | 6 / 6 pass | 6 / 6 pass | 6 / 6 pass |
| `compression/zopfli.js` | 3 / 3 | 3 / 3 pass | 3 / 3 pass | 3 / 3 pass | 3 / 3 pass |
| `compression/zpaq.js` | 7 / 7 | 7 / 7 pass | 7 / 7 pass | 7 / 7 pass | 7 / 7 pass |
| `compression/zstd.js` | 6 / 6 | refused: PLY1105: 'seed' holds both number and bigint | refused: PLY1105: 'seed' holds both number and bigint | refused: PLY1105: 'seed' holds both number and bigint | refused: PLY1105: 'seed' holds both number and bigint |
| `compression/zx0.js` | 4 / 4 | 4 / 4 pass | 4 / 4 pass | 4 / 4 pass | 4 / 4 pass |
| `crypto/aeswrap.js` | 6 / 6 | 6 / 6 pass | 6 / 6 pass | 6 / 6 pass | 6 / 6 pass |
| `crypto/aeswrappad.js` | 2 / 2 | 2 / 2 pass | 2 / 2 pass | 2 / 2 pass | 2 / 2 pass |
| `crypto/ariawrap.js` | 5 / 5 | 5 / 5 pass | 5 / 5 pass | 5 / 5 pass | 5 / 5 pass |
| `crypto/ariawrappad.js` | 2 / 2 | 2 / 2 pass | 2 / 2 pass | 2 / 2 pass | 2 / 2 pass |
| `crypto/camelliawrap.js` | 1 / 1 | 1 / 1 pass | 1 / 1 pass | 1 / 1 pass | 1 / 1 pass |
| `crypto/camelliawrappad.js` | 2 / 2 | 2 / 2 pass | 2 / 2 pass | 2 / 2 pass | 2 / 2 pass |
| `crypto/cryptoprowrap.js` | 1 / 1 | 1 / 1 pass | 1 / 1 pass | 1 / 1 pass | 1 / 1 pass |
| `crypto/desedewrap.js` | 1 / 1 | refused: PLY1105: '_subKeys' holds both TripleDESSubKeys and { k1, k2, k3 } | refused: PLY1105: '_subKeys' holds both TripleDESSubKeys and { k1, k2, k3 } | refused: PLY1105: '_subKeys' holds both TripleDESSubKeys and { k1, k2, k3 } | refused: PLY1105: '_subKeys' holds both TripleDESSubKeys and { k1, k2, k3 } |
| `crypto/gost28147wrap.js` | 1 / 1 | refused: PLY1102: 'new uint8 array of uint8[] or null or undefined' is not supported yet | refused: PLY1102: 'new uint8 array of uint8[] or null or undefined' is not supported yet | refused: PLY1102: 'new uint8 array of uint8[] or null or undefined' is not supported yet | refused: PLY1102: 'new uint8 array of uint8[] or null or undefined' is not supported yet |
| `crypto/kalynawrap.js` | 4 / 4 | 4 / 4 pass | refused: PLY1550: 'a collection held by two variables' cannot be expressed in Rust profile 'rust2024' (in the function 'setKey22') | 4 / 4 pass | 4 / 4 pass |
| `crypto/rfc3211wrap.js` | 2 / 2 | refused: PLY1102: 'the accessor key of the type uint32 list over a field of the type float64' is not supported yet | refused: PLY1102: 'the accessor key of the type uint32 list over a field of the type float64' is not supported yet | refused: PLY1102: 'the accessor key of the type uint32 list over a field of the type float64' is not supported yet | refused: PLY1102: 'the accessor key of the type uint32 list over a field of the type float64' is not supported yet |
| `crypto/seedwrap.js` | 3 / 3 | 3 / 3 pass | 3 / 3 pass | 3 / 3 pass | 3 / 3 pass |
| `crypto/seedwrappad.js` | 2 / 2 | 2 / 2 pass | 2 / 2 pass | 2 / 2 pass | 2 / 2 pass |
| `ecc/2d-parity.js` | 4 / 4 | 4 / 4 pass | 4 / 4 pass | 4 / 4 pass | 4 / 4 pass |
| `ecc/alamouti-code.js` | 8 / 8 | 8 / 8 pass | 8 / 8 pass | 8 / 8 pass | 8 / 8 pass |
| `ecc/algebraic-geometry-code.js` | 8 / 8 | 8 / 8 pass | 8 / 8 pass | 8 / 8 pass | 8 / 8 pass |
| `ecc/bacon-shor-code.js` | 3 / 3 | 3 / 3 pass | 3 / 3 pass | 3 / 3 pass | 3 / 3 pass |
| `ecc/batched-sparse-code.js` | 4 / 4 | refused: PLY1102: 'a call of row.push' is not supported yet | refused: PLY1102: 'a call of row.push' is not supported yet | refused: PLY1102: 'a call of row.push' is not supported yet | refused: PLY1102: 'a call of row.push' is not supported yet |
| `ecc/bch-code.js` | 3 / 3 | refused: PLY1102: 'syndrome.join of a list' is not supported yet | refused: PLY1102: 'syndrome.join of a list' is not supported yet | refused: PLY1102: 'syndrome.join of a list' is not supported yet | refused: PLY1102: 'syndrome.join of a list' is not supported yet |
| `ecc/bch.js` | 2 / 2 | 2 / 2 pass | 2 / 2 pass | 2 / 2 pass | 2 / 2 pass |
| `ecc/berger-code.js` | 8 / 8 | 8 / 8 pass | 8 / 8 pass | 8 / 8 pass | 8 / 8 pass |
| `ecc/bicycle-code.js` | 4 / 4 | 4 / 4 pass | 4 / 4 pass | 4 / 4 pass | 4 / 4 pass |
| `ecc/biorthogonal-code.js` | 4 / 4 | refused: PLY1102: 'Algorithm where BiorthogonalCodeAlgorithm is expected' is not supported yet | refused: PLY1102: 'Algorithm where BiorthogonalCodeAlgorithm is expected' is not supported yet | refused: PLY1102: 'Algorithm where BiorthogonalCodeAlgorithm is expected' is not supported yet | refused: PLY1102: 'Algorithm where BiorthogonalCodeAlgorithm is expected' is not supported yet |
| `ecc/cat-code.js` | 9 / 9 | 9 / 9 pass | 9 / 9 pass | 9 / 9 pass | 9 / 9 pass |
| `ecc/color-code.js` | 2 / 2 | 2 / 2 pass | 2 / 2 pass | 2 / 2 pass | 2 / 2 pass |
| `ecc/concatenated.js` | 2 / 2 | 2 / 2 pass | 2 / 2 pass | 2 / 2 pass | 2 / 2 pass |
| `ecc/constant-weight-balanced.js` | 4 / 4 | 4 / 4 pass | 4 / 4 pass | 4 / 4 pass | 4 / 4 pass |
| `ecc/convolutional-viterbi.js` | 4 / 4 | 4 / 4 pass | 4 / 4 pass | 4 / 4 pass | 4 / 4 pass |
| `ecc/cortex-code.js` | 3 / 3 | 3 / 3 pass | refused: PLY1560: exception region in the function 'CortexCodeInstance.DetectError' cannot be emitted under the trap policy 'panic': 'a catch of a class a trap belongs to, around code that may trap' is not supported by the Rust backend | 3 / 3 pass | 3 / 3 pass |
| `ecc/css-quantum-code.js` | 2 / 2 | 2 / 2 pass | 2 / 2 pass | 2 / 2 pass | 2 / 2 pass |
| `ecc/dna-storage-code.js` | 6 / 6 | 6 / 6 pass | 6 / 6 pass | 6 / 6 pass | 6 / 6 pass |
| `ecc/dual-hamming.js` | 4 / 4 | 4 / 4 pass | 4 / 4 pass | 4 / 4 pass | 4 / 4 pass |
| `ecc/even-weight-code.js` | 4 / 4 | 4 / 4 pass | 4 / 4 pass | 4 / 4 pass | 4 / 4 pass |
| `ecc/expander-code.js` | 4 / 4 | refused: PLY1102: 'a call of row.push' is not supported yet | refused: PLY1102: 'a call of row.push' is not supported yet | refused: PLY1102: 'a call of row.push' is not supported yet | refused: PLY1102: 'a call of row.push' is not supported yet |
| `ecc/extended-golay.js` | 3 / 3 | 3 / 3 pass | 3 / 3 pass | 3 / 3 pass | 3 / 3 pass |
| `ecc/extended-self-dual.js` | 4 / 4 | 4 / 4 pass | 4 / 4 pass | 4 / 4 pass | 4 / 4 pass |
| `ecc/fire-code.js` | 2 / 2 | 2 / 2 pass | 2 / 2 pass | 2 / 2 pass | 2 / 2 pass |
| `ecc/folded-reed-solomon.js` | 5 / 5 | 5 / 5 pass | 5 / 5 pass | 5 / 5 pass | 5 / 5 pass |
| `ecc/fountain-foundation.data.js` | 0 / 0 (registers no algorithm) | refused: PLY1102: 'a call of OpCodes.And32' is not supported yet | refused: PLY1102: 'a call of OpCodes.And32' is not supported yet | refused: PLY1102: 'a call of OpCodes.And32' is not supported yet | refused: PLY1102: 'a call of OpCodes.And32' is not supported yet |
| `ecc/gabidulin-code.js` | 6 / 6 | 6 / 6 pass | refused: PLY1560: exception region in the function 'GabidulinCodeInstance.DetectError' cannot be emitted under the trap policy 'panic': 'a catch of a class a trap belongs to, around code that may trap' is not supported by the Rust backend | 6 / 6 pass | 6 / 6 pass |
| `ecc/gkp-code.js` | 10 / 10 | 10 / 10 pass | 10 / 10 pass | 10 / 10 pass | 10 / 10 pass |
| `ecc/golay.js` | 4 / 4 | 4 / 4 pass | 4 / 4 pass | 4 / 4 pass | 4 / 4 pass |
| `ecc/goppa-code.js` | 4 / 4 | 4 / 4 pass | 4 / 4 pass | 4 / 4 pass | 4 / 4 pass |
| `ecc/hadamard-code.js` | 4 / 4 | refused: PLY1102: 'Algorithm where HadamardCodeAlgorithm is expected' is not supported yet | refused: PLY1102: 'Algorithm where HadamardCodeAlgorithm is expected' is not supported yet | refused: PLY1102: 'Algorithm where HadamardCodeAlgorithm is expected' is not supported yet | refused: PLY1102: 'Algorithm where HadamardCodeAlgorithm is expected' is not supported yet |
| `ecc/hamming.js` | 7 / 7 | refused: PLY1102: 'a call of received.push' is not supported yet | refused: PLY1102: 'a call of received.push' is not supported yet | refused: PLY1102: 'a call of received.push' is not supported yet | refused: PLY1102: 'a call of received.push' is not supported yet |
| `ecc/hermitian-code.js` | 6 / 6 | 6 / 6 pass | refused: PLY1560: exception region in the function 'HermitianCodeInstance.DetectError' cannot be emitted under the trap policy 'panic': 'a catch of a class a trap belongs to, around code that may trap' is not supported by the Rust backend | 6 / 6 pass | 6 / 6 pass |
| `ecc/hsiao-code.js` | 3 / 3 | 3 / 3 pass | 3 / 3 pass | 3 / 3 pass | 3 / 3 pass |
| `ecc/interleaver.js` | 3 / 3 | 3 / 3 pass | 3 / 3 pass | 3 / 3 pass | 3 / 3 pass |
| `ecc/justesen-code.js` | 4 / 4 | 4 / 4 pass | 4 / 4 pass | 4 / 4 pass | 4 / 4 pass |
| `ecc/kerdock-code.js` | 4 / 4 | 4 / 4 pass | refused: PLY1560: exception region in the function 'KerdockCodeInstance.DetectError' cannot be emitted under the trap policy 'panic': 'a catch of a class a trap belongs to, around code that may trap' is not supported by the Rust backend | 4 / 4 pass | 4 / 4 pass |
| `ecc/ldpc.js` | 2 / 2 | 2 / 2 pass | 2 / 2 pass | 2 / 2 pass | 2 / 2 pass |
| `ecc/levenshtein-code.js` | 4 / 4 | 4 / 4 pass | 4 / 4 pass | 4 / 4 pass | 4 / 4 pass |
| `ecc/lexicographic-code.js` | 4 / 4 | 4 / 4 pass | 4 / 4 pass | 4 / 4 pass | 4 / 4 pass |
| `ecc/locally-recoverable-code.js` | 4 / 4 | 4 / 4 pass | refused: PLY1560: exception region in the function 'LocallyRecoverableCodeInstance.DetectError' cannot be emitted under the trap policy 'panic': 'a catch of a class a trap belongs to, around code that may trap' is not supported by the Rust backend | 4 / 4 pass | 4 / 4 pass |
| `ecc/lrc-pyramid-code.js` | 6 / 6 | 6 / 6 pass | refused: PLY1560: exception region in the function 'LRCPyramidCodeInstance.DetectError' cannot be emitted under the trap policy 'panic': 'a catch of a class a trap belongs to, around code that may trap' is not supported by the Rust backend | 6 / 6 pass | 6 / 6 pass |
| `ecc/lt-codes.js` | 2 / 2 | refused: PLY1102: 'null' is not supported yet | refused: PLY1102: 'null' is not supported yet | refused: PLY1102: 'null' is not supported yet | refused: PLY1102: 'null' is not supported yet |
| `ecc/luby-transform-enhanced.js` | 3 / 3 | refused: PLY1102: 'null' is not supported yet | refused: PLY1102: 'null' is not supported yet | refused: PLY1102: 'null' is not supported yet | refused: PLY1102: 'null' is not supported yet |
| `ecc/multi-edge-ldpc.js` | 5 / 5 | 5 / 5 pass | 5 / 5 pass | 5 / 5 pass | 5 / 5 pass |
| `ecc/nordstrom-robinson.js` | 4 / 4 | 4 / 4 pass | 4 / 4 pass | 4 / 4 pass | 4 / 4 pass |
| `ecc/online-code.js` | 4 / 4 | 4 / 4 pass | refused: PLY1550: 'Host' cannot be expressed in Rust profile 'rust2024' (in the function 'DegreeDistribution.sampleDegree') | 4 / 4 pass | refused: PLY1751: operation 'HostRandom' cannot be emitted as Perl |
| `ecc/parvaresh-vardy-code.js` | 4 / 4 | 4 / 4 pass | refused: PLY1550: 'a variable that names a field's array given away as a whole' cannot be expressed in Rust profile 'rust2024' (in the function 'ParvareshVardyInstance.decode') | 4 / 4 pass | 4 / 4 pass |
| `ecc/plotkin-code.js` | 14 / 14 | refused: PLY1102: 'Algorithm where PlotkinCodeAlgorithm is expected' is not supported yet | refused: PLY1102: 'Algorithm where PlotkinCodeAlgorithm is expected' is not supported yet | refused: PLY1102: 'Algorithm where PlotkinCodeAlgorithm is expected' is not supported yet | refused: PLY1102: 'Algorithm where PlotkinCodeAlgorithm is expected' is not supported yet |
| `ecc/polar-code.js` | 5 / 5 | 5 / 5 pass | 5 / 5 pass | 5 / 5 pass | 5 / 5 pass |
| `ecc/preparata-code.js` | 4 / 4 | 4 / 4 pass | 4 / 4 pass | 4 / 4 pass | 4 / 4 pass |
| `ecc/product-code.js` | 3 / 3 | 3 / 3 pass | 3 / 3 pass | 3 / 3 pass | 3 / 3 pass |
| `ecc/protograph-ldpc.js` | 4 / 4 | 4 / 4 pass | 4 / 4 pass | 4 / 4 pass | 4 / 4 pass |
| `ecc/quadratic-residue-code.js` | 4 / 4 | refused: PLY1102: 'validPrimes.join of a list' is not supported yet | refused: PLY1102: 'validPrimes.join of a list' is not supported yet | refused: PLY1102: 'validPrimes.join of a list' is not supported yet | refused: PLY1102: 'validPrimes.join of a list' is not supported yet |
| `ecc/quantum-ldpc.js` | 2 / 2 | 2 / 2 pass | 2 / 2 pass | 2 / 2 pass | 2 / 2 pass |
| `ecc/raptor-codes.js` | 2 / 2 | 2 / 2 pass | refused: PLY1550: 'Host' cannot be expressed in Rust profile 'rust2024' (in the function 'DegreeDistribution.sampleDegree') | 2 / 2 pass | refused: PLY1751: operation 'HostRandom' cannot be emitted as Perl |
| `ecc/raptor-enhanced.js` | 3 / 3 | 3 / 3 pass | refused: PLY1550: 'a collection in the order of insertion (map<str, f64, insertion>)' cannot be expressed in Rust profile 'rust2024' (in the function 'PerformanceProfiler.ctor') | 3 / 3 pass | refused: PLY1751: operation 'HostMonotonicClock' cannot be emitted as Perl |
| `ecc/raptorq-codes.js` | 2 / 2 | 2 / 2 pass | refused: PLY1550: 'a collection in the order of insertion (map<str, f64, insertion>)' cannot be expressed in Rust profile 'rust2024' (in the function 'PerformanceProfiler.ctor') | 2 / 2 pass | refused: PLY1751: operation 'HostMonotonicClock' cannot be emitted as Perl |
| `ecc/reed-muller.js` | 3 / 3 | refused: PLY1102: 'Algorithm where ReedMullerAlgorithm is expected' is not supported yet | refused: PLY1102: 'Algorithm where ReedMullerAlgorithm is expected' is not supported yet | refused: PLY1102: 'Algorithm where ReedMullerAlgorithm is expected' is not supported yet | refused: PLY1102: 'Algorithm where ReedMullerAlgorithm is expected' is not supported yet |
| `ecc/reed-solomon.js` | 3 / 3 | 3 / 3 pass | 3 / 3 pass | 3 / 3 pass | 3 / 3 pass |
| `ecc/repeat-accumulate-code.js` | 5 / 5 | 5 / 5 pass | 5 / 5 pass | 5 / 5 pass | 5 / 5 pass |
| `ecc/repetition-code.js` | 4 / 4 | 4 / 4 pass | 4 / 4 pass | 4 / 4 pass | 4 / 4 pass |
| `ecc/repetition.js` | 4 / 4 | 4 / 4 pass | 4 / 4 pass | 4 / 4 pass | 4 / 4 pass |
| `ecc/secded.js` | 4 / 4 | 4 / 4 pass | 4 / 4 pass | 4 / 4 pass | 4 / 4 pass |
| `ecc/simplex-code.js` | 4 / 4 | refused: PLY1102: 'Algorithm where SimplexCodeAlgorithm is expected' is not supported yet | refused: PLY1102: 'Algorithm where SimplexCodeAlgorithm is expected' is not supported yet | refused: PLY1102: 'Algorithm where SimplexCodeAlgorithm is expected' is not supported yet | refused: PLY1102: 'Algorithm where SimplexCodeAlgorithm is expected' is not supported yet |
| `ecc/single-parity-check.js` | 4 / 4 | 4 / 4 pass | 4 / 4 pass | 4 / 4 pass | 4 / 4 pass |
| `ecc/singleton-bound-code.js` | 5 / 5 | refused: PLY1102: 'surviving.length = this.k, a length other than 0' is not supported yet | refused: PLY1102: 'surviving.length = this.k, a length other than 0' is not supported yet | refused: PLY1102: 'surviving.length = this.k, a length other than 0' is not supported yet | refused: PLY1102: 'surviving.length = this.k, a length other than 0' is not supported yet |
| `ecc/space-time-block-code.js` | 0 / 8 | translated; no known-answer test a translation can be checked on | translated; no known-answer test a translation can be checked on | translated; no known-answer test a translation can be checked on | translated; no known-answer test a translation can be checked on |
| `ecc/spatially-coupled-ldpc.js` | 4 / 4 | 4 / 4 pass | 4 / 4 pass | 4 / 4 pass | 4 / 4 pass |
| `ecc/spinal-code.js` | 4 / 4 | 4 / 4 pass | refused: PLY1560: exception region in the function 'SpinalCodeInstance.DetectError' cannot be emitted under the trap policy 'panic': 'a catch of a class a trap belongs to, around code that may trap' is not supported by the Rust backend | 4 / 4 pass | 4 / 4 pass |
| `ecc/stabilizer-quantum-code.js` | 3 / 3 | refused: PLY1102: 'NO_ERROR_5_1_3' is not supported yet | refused: PLY1102: 'NO_ERROR_5_1_3' is not supported yet | refused: PLY1102: 'NO_ERROR_5_1_3' is not supported yet | refused: PLY1102: 'NO_ERROR_5_1_3' is not supported yet |
| `ecc/surface-code.js` | 7 / 7 | 7 / 7 pass | 7 / 7 pass | 7 / 7 pass | 7 / 7 pass |
| `ecc/tail-biting-convolutional.js` | 4 / 4 | 4 / 4 pass | 4 / 4 pass | 4 / 4 pass | 4 / 4 pass |
| `ecc/ternary-golay.js` | 4 / 4 | 4 / 4 pass | 4 / 4 pass | 4 / 4 pass | 4 / 4 pass |
| `ecc/tornado-code.js` | 4 / 4 | refused: PLY1102: 'SecurityStatus where string is expected' is not supported yet | refused: PLY1102: 'SecurityStatus where string is expected' is not supported yet | refused: PLY1102: 'SecurityStatus where string is expected' is not supported yet | refused: PLY1102: 'SecurityStatus where string is expected' is not supported yet |
| `ecc/trellis-coded-modulation.js` | 4 / 4 | 4 / 4 pass | refused: PLY1560: exception region in the function 'TrellisCodedModulationInstance.DetectError' cannot be emitted under the trap policy 'panic': 'a catch of a class a trap belongs to, around code that may trap' is not supported by the Rust backend | 4 / 4 pass | 4 / 4 pass |
| `ecc/triple-modular-redundancy.js` | 4 / 4 | 4 / 4 pass | 4 / 4 pass | 4 / 4 pass | 4 / 4 pass |
| `ecc/turbo-code.js` | 4 / 4 | 4 / 4 pass | 4 / 4 pass | 4 / 4 pass | 4 / 4 pass |
| `ecc/varshamov-tenengolts.js` | 4 / 4 | 4 / 4 pass | 4 / 4 pass | 4 / 4 pass | 4 / 4 pass |
| `ecc/wozencraft-ensemble.js` | 4 / 4 | 4 / 4 pass | 4 / 4 pass | 4 / 4 pass | 4 / 4 pass |
| `ecc/zigzag-code.js` | 5 / 5 | 5 / 5 pass | 5 / 5 pass | 5 / 5 pass | 5 / 5 pass |
| `encoding/atbash.js` | 3 / 3 | 3 / 3 pass | 3 / 3 pass | 3 / 3 pass | 3 / 3 pass |
| `encoding/base16.js` | 7 / 7 | 7 / 7 pass | 7 / 7 pass | 7 / 7 pass | 7 / 7 pass |
| `encoding/base32.js` | 7 / 7 | refused: PLY1102: 'replace with a regular expression that matches more than one class of code units' is not supported yet | refused: PLY1102: 'replace with a regular expression that matches more than one class of code units' is not supported yet | refused: PLY1102: 'replace with a regular expression that matches more than one class of code units' is not supported yet | refused: PLY1102: 'replace with a regular expression that matches more than one class of code units' is not supported yet |
| `encoding/base58.js` | 7 / 7 | 7 / 7 pass | does not build: E0282: type annotations needed | 7 / 7 pass | 7 / 7 pass |
| `encoding/base62.js` | 6 / 6 | 6 / 6 pass | does not build: E0282: type annotations needed | 6 / 6 pass | 6 / 6 pass |
| `encoding/base64.js` | 7 / 7 | 7 / 7 pass | refused: PLY1550: 'a captured variable of the type str that is assigned' cannot be expressed in Rust profile 'rust2024' (in the function 'Base64Instance.decode') | 7 / 7 pass | 7 / 7 pass |
| `encoding/base85.js` | 9 / 9 | 9 / 9 pass | 9 / 9 pass | 9 / 9 pass | 9 / 9 pass |
| `encoding/base91.js` | 7 / 7 | 7 / 7 pass | 7 / 7 pass | 7 / 7 pass | 7 / 7 pass |
| `encoding/baudot.js` | 4 / 4 | 4 / 4 pass | 4 / 4 pass | 4 / 4 pass | 4 / 4 pass |
| `encoding/binhex.js` | 2 / 2 | 2 / 2 pass | 2 / 2 pass | 2 / 2 pass | 2 / 2 pass |
| `encoding/bubblebabble.js` | 6 / 6 | 6 / 6 pass | 6 / 6 pass | 6 / 6 pass | 6 / 6 pass |
| `encoding/koremutake.js` | 6 / 6 | 6 / 6 pass | 6 / 6 pass | 6 / 6 pass | 6 / 6 pass |
| `encoding/manchester.js` | 3 / 3 | 3 / 3 pass | 3 / 3 pass | 3 / 3 pass | 3 / 3 pass |
| `encoding/morse.js` | 5 / 5 | 5 / 5 pass | 5 / 5 pass | 5 / 5 pass | 5 / 5 pass |
| `encoding/pem.js` | 2 / 2 | 2 / 2 pass | refused: PLY1550: 'a captured variable of the type str that is assigned' cannot be expressed in Rust profile 'rust2024' (in the function 'PEMInstance.decodeBase64') | 2 / 2 pass | 2 / 2 pass |
| `encoding/rot.js` | 7 / 7 | 7 / 7 pass | 7 / 7 pass | 7 / 7 pass | 7 / 7 pass |
| `encoding/uuencode.js` | 7 / 7 | 7 / 7 pass | 7 / 7 pass | 7 / 7 pass | 7 / 7 pass |
| `encoding/xxencode.js` | 7 / 7 | 7 / 7 pass | 7 / 7 pass | 7 / 7 pass | 7 / 7 pass |
| `encoding/yenc.js` | 3 / 3 | 3 / 3 pass | 3 / 3 pass | 3 / 3 pass | 3 / 3 pass |
| `encoding/z85.js` | 4 / 4 | 4 / 4 pass | 4 / 4 pass | 4 / 4 pass | 4 / 4 pass |
| `hash/ascon-hash.js` | 21 / 21 | 21 / 21 pass | 21 / 21 pass | 21 / 21 pass | 21 / 21 pass |
| `hash/blake.js` | 11 / 11 | 11 / 11 pass | 11 / 11 pass | 11 / 11 pass | 11 / 11 pass |
| `hash/blake2.js` | 16 / 16 | 16 / 16 pass | 16 / 16 pass | 16 / 16 pass | 16 / 16 pass |
| `hash/blake3-enhanced.js` | 10 / 10 | 10 / 10 pass | 10 / 10 pass | 10 / 10 pass | 10 / 10 pass |
| `hash/blake3.js` | 11 / 11 | 11 / 11 pass | 11 / 11 pass | 11 / 11 pass | 11 / 11 pass |
| `hash/chc.js` | 1 / 1 | refused: PLY1102: 'a method taken from its object' is not supported yet | refused: PLY1102: 'a method taken from its object' is not supported yet | refused: PLY1102: 'a method taken from its object' is not supported yet | refused: PLY1102: 'a method taken from its object' is not supported yet |
| `hash/cityhash.js` | 13 / 13 | 13 / 13 pass | 13 / 13 pass | 13 / 13 pass | 13 / 13 pass |
| `hash/comb4p.js` | 2 / 2 | 2 / 2 pass | refused: PLY1560: exception region in the function 'ensureHashLoaded' cannot be emitted under the trap policy 'panic': 'a catch of a class a trap belongs to, around code that may trap' is not supported by the Rust backend | 2 / 2 pass | 2 / 2 pass |
| `hash/cshake.js` | 8 / 8 | refused: PLY1102: 'float64[] list where float64 list list is expected' is not supported yet | refused: PLY1102: 'float64[] list where float64 list list is expected' is not supported yet | refused: PLY1102: 'float64[] list where float64 list list is expected' is not supported yet | refused: PLY1102: 'float64[] list where float64 list list is expected' is not supported yet |
| `hash/cubehash.js` | 6 / 6 | 6 / 6 pass | 6 / 6 pass | 6 / 6 pass | 6 / 6 pass |
| `hash/darkcrypt-keccak.js` | 6 / 6 | 6 / 6 pass | 6 / 6 pass | 6 / 6 pass | 6 / 6 pass |
| `hash/darkcrypt-md6.js` | 5 / 5 | 5 / 5 pass | 5 / 5 pass | 5 / 5 pass | 5 / 5 pass |
| `hash/darkcrypt-skein.js` | 7 / 7 | 7 / 7 pass | 7 / 7 pass | 7 / 7 pass | 7 / 7 pass |
| `hash/drygascon-hash.js` | 12 / 12 | 12 / 12 pass | 12 / 12 pass | 12 / 12 pass | 12 / 12 pass |
| `hash/dstu7564.js` | 15 / 15 | 15 / 15 pass | 15 / 15 pass | 15 / 15 pass | 15 / 15 pass |
| `hash/echo.js` | 10 / 10 | 10 / 10 pass | refused: PLY1550: 'a global array used as a whole' cannot be expressed in Rust profile 'rust2024' (in the function 'ECHOHasher._aesRound') | 10 / 10 pass | 10 / 10 pass |
| `hash/esch256.js` | 6 / 6 | 6 / 6 pass | 6 / 6 pass | 6 / 6 pass | 6 / 6 pass |
| `hash/esch384.js` | 10 / 10 | 10 / 10 pass | 10 / 10 pass | 10 / 10 pass | 10 / 10 pass |
| `hash/fnv.js` | 3 / 3 | 3 / 3 pass | 3 / 3 pass | 3 / 3 pass | 3 / 3 pass |
| `hash/fugue.js` | 8 / 8 | 8 / 8 pass | refused: PLY1550: 'a global array used as a whole' cannot be expressed in Rust profile 'rust2024' (in the function 'FugueInstance._reset') | 8 / 8 pass | 8 / 8 pass |
| `hash/gimli24-hash.js` | 6 / 6 | 6 / 6 pass | 6 / 6 pass | 6 / 6 pass | 6 / 6 pass |
| `hash/gost3411.js` | 4 / 4 | 4 / 4 pass | 4 / 4 pass | 4 / 4 pass | 4 / 4 pass |
| `hash/groestl.js` | 6 / 6 | 6 / 6 pass | 6 / 6 pass | 6 / 6 pass | 6 / 6 pass |
| `hash/hamsi.js` | 24 / 24 | refused: PLY1105: 'test' holds both { text, uri, variant, input, expected } and { text, uri, variant, input, expected } | refused: PLY1105: 'test' holds both { text, uri, variant, input, expected } and { text, uri, variant, input, expected } | refused: PLY1105: 'test' holds both { text, uri, variant, input, expected } and { text, uri, variant, input, expected } | refused: PLY1105: 'test' holds both { text, uri, variant, input, expected } and { text, uri, variant, input, expected } |
| `hash/haraka.js` | 2 / 2 | 2 / 2 pass | 2 / 2 pass | 2 / 2 pass | 2 / 2 pass |
| `hash/haval.js` | 19 / 19 | 19 / 19 pass | 0 / 19 pass; HAVAL #1: the instance of HavalInstance is none of the classes that have the step | 19 / 19 pass | 19 / 19 pass |
| `hash/highway-hash.js` | 24 / 24 | 24 / 24 pass | 24 / 24 pass | 24 / 24 pass | 24 / 24 pass |
| `hash/isap-hash.js` | 6 / 6 | 6 / 6 pass | 6 / 6 pass | 6 / 6 pass | 6 / 6 pass |
| `hash/jh.js` | 28 / 28 | 28 / 28 pass | 28 / 28 pass | 28 / 28 pass | 28 / 28 pass |
| `hash/kangaroo.js` | 21 / 21 | 21 / 21 pass | 21 / 21 pass | 21 / 21 pass | 8 / 21 pass; KangarooTwelve #9: did not run: the tests timed out |
| `hash/keccak.js` | 16 / 16 | 16 / 16 pass | 16 / 16 pass | 16 / 16 pass | 16 / 16 pass |
| `hash/knot-hash.js` | 36 / 36 | 36 / 36 pass | 36 / 36 pass | 36 / 36 pass | 36 / 36 pass |
| `hash/kupyna.js` | 12 / 12 | 12 / 12 pass | 12 / 12 pass | 12 / 12 pass | 12 / 12 pass |
| `hash/lsh.js` | 20 / 20 | 20 / 20 pass | 20 / 20 pass | 20 / 20 pass | 20 / 20 pass |
| `hash/luffa.js` | 20 / 20 | 20 / 20 pass | 20 / 20 pass | 20 / 20 pass | 20 / 20 pass |
| `hash/md.js` | 13 / 13 | 13 / 13 pass | 13 / 13 pass | 13 / 13 pass | 13 / 13 pass |
| `hash/mdc2.js` | 2 / 2 | 2 / 2 pass | 2 / 2 pass | 2 / 2 pass | 2 / 2 pass |
| `hash/murmurhash3.js` | 3 / 3 | 3 / 3 pass | 3 / 3 pass | 3 / 3 pass | 3 / 3 pass |
| `hash/panama.js` | 12 / 12 | 12 / 12 pass | 12 / 12 pass | 12 / 12 pass | 12 / 12 pass |
| `hash/parallelhash.js` | 8 / 8 | refused: PLY1102: 'float64[] list where float64 list list is expected' is not supported yet | refused: PLY1102: 'float64[] list where float64 list list is expected' is not supported yet | refused: PLY1102: 'float64[] list where float64 list list is expected' is not supported yet | refused: PLY1102: 'float64[] list where float64 list list is expected' is not supported yet |
| `hash/photon-beetle-hash.js` | 7 / 7 | 7 / 7 pass | 7 / 7 pass | 7 / 7 pass | 7 / 7 pass |
| `hash/radiogatun.js` | 3 / 3 | 3 / 3 pass | 3 / 3 pass | 3 / 3 pass | 3 / 3 pass |
| `hash/ripemd.js` | 23 / 23 | 23 / 23 pass | 23 / 23 pass | 23 / 23 pass | 23 / 23 pass |
| `hash/sha1.js` | 5 / 5 | 5 / 5 pass | 5 / 5 pass | 5 / 5 pass | 5 / 5 pass |
| `hash/sha256.js` | 6 / 6 | 6 / 6 pass | 6 / 6 pass | 6 / 6 pass | 6 / 6 pass |
| `hash/sha3.js` | 15 / 15 | 15 / 15 pass | 15 / 15 pass | 15 / 15 pass | 15 / 15 pass |
| `hash/sha512.js` | 12 / 12 | 12 / 12 pass | 12 / 12 pass | 12 / 12 pass | 12 / 12 pass |
| `hash/shabal.js` | 29 / 29 | 29 / 29 pass | 29 / 29 pass | 29 / 29 pass | 29 / 29 pass |
| `hash/shake.js` | 7 / 7 | 7 / 7 pass | 7 / 7 pass | 7 / 7 pass | 7 / 7 pass |
| `hash/siphash.js` | 7 / 7 | 7 / 7 pass | 0 / 7 pass; SipHash-2-4 #1: the instance of SipHashInstance is none of the classes that have the step | 7 / 7 pass | 7 / 7 pass |
| `hash/skein.js` | 6 / 6 | 6 / 6 pass | 6 / 6 pass | 6 / 6 pass | 6 / 6 pass |
| `hash/skinny-hash.js` | 12 / 12 | 12 / 12 pass | 12 / 12 pass | 12 / 12 pass | 12 / 12 pass |
| `hash/sm3.js` | 6 / 6 | 6 / 6 pass | 6 / 6 pass | 6 / 6 pass | 6 / 6 pass |
| `hash/sparkle-hash.js` | 7 / 7 | 7 / 7 pass | 7 / 7 pass | 7 / 7 pass | 7 / 7 pass |
| `hash/streebog.js` | 16 / 16 | 16 / 16 pass | 16 / 16 pass | 16 / 16 pass | 16 / 16 pass |
| `hash/subterranean-hash.js` | 6 / 6 | 6 / 6 pass | 6 / 6 pass | 6 / 6 pass | 6 / 6 pass |
| `hash/tiger.js` | 14 / 14 | 14 / 14 pass | 14 / 14 pass | 14 / 14 pass | 14 / 14 pass |
| `hash/tuplehash.js` | 10 / 10 | refused: PLY1102: 'float64[] list where float64 list list is expected' is not supported yet | refused: PLY1102: 'float64[] list where float64 list list is expected' is not supported yet | refused: PLY1102: 'float64[] list where float64 list list is expected' is not supported yet | refused: PLY1102: 'float64[] list where float64 list list is expected' is not supported yet |
| `hash/whirlpool.js` | 10 / 10 | refused: PLY1105: the elements of 'arr' hold both bigint and number | refused: PLY1105: the elements of 'arr' hold both bigint and number | refused: PLY1105: the elements of 'arr' hold both bigint and number | refused: PLY1105: the elements of 'arr' hold both bigint and number |
| `hash/xoodyak-hash.js` | 10 / 10 | 10 / 10 pass | 10 / 10 pass | 10 / 10 pass | 10 / 10 pass |
| `hash/xxhash.js` | 17 / 17 | 17 / 17 pass | 17 / 17 pass | 17 / 17 pass | 17 / 17 pass |
| `hash/xxhash3.js` | 30 / 30 | 30 / 30 pass | 30 / 30 pass | 30 / 30 pass | 30 / 30 pass |
| `hash/xxhash32.js` | 16 / 16 | 16 / 16 pass | 16 / 16 pass | 16 / 16 pass | 16 / 16 pass |
| `kdf/argon2.js` | 9 / 9 | 9 / 9 pass | refused: PLY1550: 'a global array used as a whole' cannot be expressed in Rust profile 'rust2024' (in the function 'block') | 9 / 9 pass | 9 / 9 pass |
| `kdf/balloon.js` | 9 / 9 | 9 / 9 pass | 9 / 9 pass | 9 / 9 pass | 9 / 9 pass |
| `kdf/bcrypt-pbkdf.js` | 7 / 7 | 7 / 7 pass | refused: PLY1550: 'a list of arrays other places hold, whose rows are written' cannot be expressed in Rust profile 'rust2024' (in the function 'EksBlowfish._expandKeyWithSalt') | 7 / 7 pass | 7 / 7 pass |
| `kdf/bcrypt.js` | 15 / 15 | 15 / 15 pass | refused: PLY1550: 'a list of arrays other places hold, whose rows are written' cannot be expressed in Rust profile 'rust2024' (in the function 'Eksblowfish._keyExpansion') | 15 / 15 pass | 15 / 15 pass |
| `kdf/concat-kdf.js` | 6 / 6 | 6 / 6 pass | 6 / 6 pass | 6 / 6 pass | 6 / 6 pass |
| `kdf/hkdf.js` | 3 / 3 | 3 / 3 pass | 3 / 3 pass | 3 / 3 pass | 3 / 3 pass |
| `kdf/kdf1.js` | 10 / 10 | 10 / 10 pass | 10 / 10 pass | 10 / 10 pass | 10 / 10 pass |
| `kdf/kdf2.js` | 3 / 3 | 3 / 3 pass | 3 / 3 pass | 3 / 3 pass | 3 / 3 pass |
| `kdf/pbkdf1.js` | 11 / 11 | 11 / 11 pass | refused: PLY1550: 'a variable that names a field's array where the function touches the field otherwise while it lives' cannot be expressed in Rust profile 'rust2024' (in the function 'PBKDF1Instance.Result') | 11 / 11 pass | 11 / 11 pass |
| `kdf/pbkdf2.js` | 8 / 8 | 8 / 8 pass | refused: PLY1560: exception region in the function 'HMACInstance._hashBytes' cannot be emitted under the trap policy 'panic': 'a catch of a class a trap belongs to, around code that may trap' is not supported by the Rust backend | 8 / 8 pass | 7 / 8 pass; PBKDF2 #8: did not run: the tests timed out |
| `kdf/scrypt.js` | 3 / 3 | 3 / 3 pass | 3 / 3 pass | 3 / 3 pass | 3 / 3 pass |
| `kdf/sp800-108-counter.js` | 10 / 10 | 10 / 10 pass | refused: PLY1560: exception region in the function 'HMACInstance._hashBytes' cannot be emitted under the trap policy 'panic': 'a catch of a class a trap belongs to, around code that may trap' is not supported by the Rust backend | 10 / 10 pass | 10 / 10 pass |
| `kdf/sp800-108-feedback.js` | 6 / 6 | 6 / 6 pass | refused: PLY1560: exception region in the function 'HMACInstance._hashBytes' cannot be emitted under the trap policy 'panic': 'a catch of a class a trap belongs to, around code that may trap' is not supported by the Rust backend | 6 / 6 pass | 6 / 6 pass |
| `kdf/sp800-108-pipeline.js` | 6 / 6 | 6 / 6 pass | refused: PLY1560: exception region in the function 'HMACInstance._hashBytes' cannot be emitted under the trap policy 'panic': 'a catch of a class a trap belongs to, around code that may trap' is not supported by the Rust backend | 6 / 6 pass | 6 / 6 pass |
| `kdf/sp800-56a.js` | 15 / 15 | refused: PLY1102: '&& on uint8[] and boolean' is not supported yet | refused: PLY1102: '&& on uint8[] and boolean' is not supported yet | refused: PLY1102: '&& on uint8[] and boolean' is not supported yet | refused: PLY1102: '&& on uint8[] and boolean' is not supported yet |
| `kdf/sp800-56c.js` | 3 / 3 | 3 / 3 pass | refused: PLY1560: exception region in the function 'HMACInstance._hashBytes' cannot be emitted under the trap policy 'panic': 'a catch of a class a trap belongs to, around code that may trap' is not supported by the Rust backend | 3 / 3 pass | 3 / 3 pass |
| `kdf/tls-prf.js` | 18 / 18 | 18 / 18 pass | refused: PLY1560: exception region in the function 'HMACInstance._hashBytes' cannot be emitted under the trap policy 'panic': 'a catch of a class a trap belongs to, around code that may trap' is not supported by the Rust backend | 18 / 18 pass | 18 / 18 pass |
| `kdf/x963kdf.js` | 7 / 7 | 7 / 7 pass | 7 / 7 pass | 7 / 7 pass | 7 / 7 pass |
| `mac/blake2bmac.js` | 9 / 9 | 9 / 9 pass | 9 / 9 pass | 9 / 9 pass | 9 / 9 pass |
| `mac/blake3mac.js` | 9 / 9 | 9 / 9 pass | 9 / 9 pass | 9 / 9 pass | 9 / 9 pass |
| `mac/cbcmac.js` | 4 / 4 | 4 / 4 pass | 4 / 4 pass | 4 / 4 pass | 4 / 4 pass |
| `mac/cfbmac.js` | 2 / 2 | 2 / 2 pass | 2 / 2 pass | 2 / 2 pass | 2 / 2 pass |
| `mac/cmac.js` | 3 / 3 | 3 / 3 pass | 3 / 3 pass | 3 / 3 pass | 3 / 3 pass |
| `mac/dmac.js` | 1 / 1 | refused: PLY1102: 'IAlgorithmInstance where IBlockCipherInstance is expected' is not supported yet | refused: PLY1102: 'IAlgorithmInstance where IBlockCipherInstance is expected' is not supported yet | refused: PLY1102: 'IAlgorithmInstance where IBlockCipherInstance is expected' is not supported yet | refused: PLY1102: 'IAlgorithmInstance where IBlockCipherInstance is expected' is not supported yet |
| `mac/dstu7624mac.js` | 1 / 1 | 1 / 1 pass | refused: PLY1550: 'a collection held by two variables' cannot be expressed in Rust profile 'rust2024' (in the function 'setKey22') | 1 / 1 pass | 1 / 1 pass |
| `mac/f9.js` | 2 / 2 | 2 / 2 pass | 2 / 2 pass | 2 / 2 pass | 2 / 2 pass |
| `mac/gmac.js` | 5 / 5 | 5 / 5 pass | does not build: E0425: cannot find function `ply_big_compare` in this scope | 5 / 5 pass | 5 / 5 pass |
| `mac/gost28147mac.js` | 1 / 1 | 1 / 1 pass | 1 / 1 pass | 1 / 1 pass | 1 / 1 pass |
| `mac/hmac-sha256.js` | 6 / 6 | 6 / 6 pass | refused: PLY1560: exception region in the function 'HMACSHA256Instance._getSHA256Algorithm' cannot be emitted under the trap policy 'panic': 'a catch of a class a trap belongs to, around code that may trap' is not supported by the Rust backend | 6 / 6 pass | 6 / 6 pass |
| `mac/hmac.js` | 2 / 2 | 2 / 2 pass | refused: PLY1560: exception region in the function 'HMACInstance._hashBytes' cannot be emitted under the trap policy 'panic': 'a catch of a class a trap belongs to, around code that may trap' is not supported by the Rust backend | 2 / 2 pass | 2 / 2 pass |
| `mac/iso9797alg3.js` | 1 / 1 | 1 / 1 pass | 1 / 1 pass | 1 / 1 pass | 1 / 1 pass |
| `mac/kmac.js` | 8 / 8 | 8 / 8 pass | 8 / 8 pass | 8 / 8 pass | 8 / 8 pass |
| `mac/omac.js` | 3 / 3 | 3 / 3 pass | 3 / 3 pass | 3 / 3 pass | 3 / 3 pass |
| `mac/pelican.js` | 5 / 5 | 5 / 5 pass | 0 / 5 pass; Pelican #1: the translation panicked: RefCell already borrowed | 5 / 5 pass | 5 / 5 pass |
| `mac/pmac.js` | 6 / 6 | 6 / 6 pass | 6 / 6 pass | 6 / 6 pass | 6 / 6 pass |
| `mac/poly1305.js` | 1 / 1 | 1 / 1 pass | 1 / 1 pass | 1 / 1 pass | 1 / 1 pass |
| `mac/siphash128.js` | 7 / 7 | 7 / 7 pass | 7 / 7 pass | 7 / 7 pass | 7 / 7 pass |
| `mac/skeinmac512.js` | 9 / 9 | 9 / 9 pass | does not build: E0596: cannot borrow `t2` as mutable, as it is not declared as mutable | 9 / 9 pass | 9 / 9 pass |
| `mac/ttmac.js` | 8 / 8 | 8 / 8 pass | 8 / 8 pass | 8 / 8 pass | 8 / 8 pass |
| `mac/vmac.js` | 16 / 16 | 16 / 16 pass | 16 / 16 pass | 16 / 16 pass | 16 / 16 pass |
| `mac/vmpcmac.js` | 1 / 1 | 1 / 1 pass | 1 / 1 pass | 1 / 1 pass | 1 / 1 pass |
| `mac/x919-mac.js` | 6 / 6 | 6 / 6 pass | 6 / 6 pass | 6 / 6 pass | 6 / 6 pass |
| `mac/xcbc.js` | 5 / 5 | 5 / 5 pass | 5 / 5 pass | 5 / 5 pass | 5 / 5 pass |
| `mac/zuc128mac.js` | 4 / 4 | 4 / 4 pass | 4 / 4 pass | 4 / 4 pass | 4 / 4 pass |
| `modes/cbc.js` | 2 / 2 | 2 / 2 pass | 2 / 2 pass | 2 / 2 pass | 2 / 2 pass |
| `modes/ccm.js` | 3 / 3 | 3 / 3 pass | 3 / 3 pass | 3 / 3 pass | 3 / 3 pass |
| `modes/cfb.js` | 2 / 2 | 2 / 2 pass | 2 / 2 pass | 2 / 2 pass | 2 / 2 pass |
| `modes/cmc.js` | 1 / 1 | 1 / 1 pass | 1 / 1 pass | 1 / 1 pass | 1 / 1 pass |
| `modes/ctr.js` | 2 / 2 | 2 / 2 pass | 2 / 2 pass | 2 / 2 pass | 2 / 2 pass |
| `modes/cts.js` | 6 / 6 | 6 / 6 pass | 6 / 6 pass | 6 / 6 pass | 6 / 6 pass |
| `modes/eax.js` | 5 / 5 | 5 / 5 pass | 5 / 5 pass | 5 / 5 pass | 5 / 5 pass |
| `modes/ecb.js` | 2 / 2 | 2 / 2 pass | 2 / 2 pass | 2 / 2 pass | 2 / 2 pass |
| `modes/ede.js` | 2 / 2 | 2 / 2 pass | 2 / 2 pass | 2 / 2 pass | 2 / 2 pass |
| `modes/eee.js` | 3 / 3 | 3 / 3 pass | 3 / 3 pass | 3 / 3 pass | 3 / 3 pass |
| `modes/eme.js` | 0 / 1 | translated; no known-answer test a translation can be checked on | translated; no known-answer test a translation can be checked on | translated; no known-answer test a translation can be checked on | translated; no known-answer test a translation can be checked on |
| `modes/f8.js` | 1 / 1 | translated; translated alone; with the files of its instances refused: PLY1102: 'the accessor key of the type uint8 list over a field of the type float64' is not supported yet | translated; translated alone; with the files of its instances refused: PLY1102: 'the accessor key of the type uint8 list over a field of the type float64' is not supported yet | translated; translated alone; with the files of its instances refused: PLY1102: 'the accessor key of the type uint8 list over a field of the type float64' is not supported yet | translated; translated alone; with the files of its instances refused: PLY1102: 'the accessor key of the type uint8 list over a field of the type float64' is not supported yet |
| `modes/ffx.js` | 5 / 5 | 5 / 5 pass | refused: PLY1550: 'a collection held by two variables' cannot be expressed in Rust profile 'rust2024' (in the function 'FfxModeInstance._ff1') | 5 / 5 pass | 5 / 5 pass |
| `modes/fpe.js` | 5 / 5 | 5 / 5 pass | 5 / 5 pass | 5 / 5 pass | 5 / 5 pass |
| `modes/gcm-siv.js` | 8 / 8 | translated; translated alone; with the files of its instances refused: PLY1102: 'the accessor key of the type uint8 list over a field of the type float64' is not supported yet | translated; translated alone; with the files of its instances refused: PLY1102: 'the accessor key of the type uint8 list over a field of the type float64' is not supported yet | translated; translated alone; with the files of its instances refused: PLY1102: 'the accessor key of the type uint8 list over a field of the type float64' is not supported yet | translated; translated alone; with the files of its instances refused: PLY1102: 'the accessor key of the type uint8 list over a field of the type float64' is not supported yet |
| `modes/gcm.js` | 5 / 5 | 5 / 5 pass | 5 / 5 pass | 5 / 5 pass | 5 / 5 pass |
| `modes/ige.js` | 4 / 4 | 4 / 4 pass | 4 / 4 pass | 4 / 4 pass | 4 / 4 pass |
| `modes/kw.js` | 6 / 6 | 6 / 6 pass | 6 / 6 pass | 6 / 6 pass | 6 / 6 pass |
| `modes/kwp.js` | 2 / 2 | 2 / 2 pass | 2 / 2 pass | 2 / 2 pass | 2 / 2 pass |
| `modes/lrw.js` | 7 / 7 | 7 / 7 pass | 7 / 7 pass | 7 / 7 pass | 7 / 7 pass |
| `modes/ocb.js` | 6 / 9 | 6 / 6 pass | 6 / 6 pass | 6 / 6 pass | 6 / 6 pass |
| `modes/ofb.js` | 2 / 2 | 2 / 2 pass | 2 / 2 pass | 2 / 2 pass | 2 / 2 pass |
| `modes/pcbc.js` | 2 / 2 | 2 / 2 pass | 2 / 2 pass | 2 / 2 pass | 2 / 2 pass |
| `modes/siv.js` | 2 / 2 | refused: PLY1102: 'a spread in a literal of a list of a list of number, of which the IR has no array' is not supported yet | refused: PLY1102: 'a spread in a literal of a list of a list of number, of which the IR has no array' is not supported yet | refused: PLY1102: 'a spread in a literal of a list of a list of number, of which the IR has no array' is not supported yet | refused: PLY1102: 'a spread in a literal of a list of a list of number, of which the IR has no array' is not supported yet |
| `modes/xex.js` | 0 / 1 | translated; no known-answer test a translation can be checked on | translated; no known-answer test a translation can be checked on | translated; no known-answer test a translation can be checked on | translated; no known-answer test a translation can be checked on |
| `modes/xts.js` | 5 / 5 | 5 / 5 pass | does not build: E0596: cannot borrow `tweak` as mutable, as it is not declared as mutable | 5 / 5 pass | 5 / 5 pass |
| `padding/ansi-x923.js` | 3 / 3 | 3 / 3 pass | 3 / 3 pass | 3 / 3 pass | 3 / 3 pass |
| `padding/bit-padding.js` | 3 / 3 | 3 / 3 pass | 3 / 3 pass | 3 / 3 pass | 3 / 3 pass |
| `padding/iso10126.js` | 1 / 1 | refused: PLY1102: 'typeof of globalThis, whose kind is not known' is not supported yet | refused: PLY1102: 'typeof of globalThis, whose kind is not known' is not supported yet | refused: PLY1102: 'typeof of globalThis, whose kind is not known' is not supported yet | refused: PLY1102: 'typeof of globalThis, whose kind is not known' is not supported yet |
| `padding/iso7816-4.js` | 3 / 3 | 3 / 3 pass | 3 / 3 pass | 3 / 3 pass | 3 / 3 pass |
| `padding/no-padding.js` | 2 / 2 | 2 / 2 pass | 2 / 2 pass | 2 / 2 pass | 2 / 2 pass |
| `padding/oaep.js` | 1 / 1 | 1 / 1 pass | 1 / 1 pass | 1 / 1 pass | 1 / 1 pass |
| `padding/oneandzeros.js` | 3 / 3 | 3 / 3 pass | 3 / 3 pass | 3 / 3 pass | 3 / 3 pass |
| `padding/pkcs.js` | 8 / 8 | 8 / 8 pass | 8 / 8 pass | 8 / 8 pass | 8 / 8 pass |
| `padding/pss.js` | 2 / 2 | 2 / 2 pass | 2 / 2 pass | 2 / 2 pass | 2 / 2 pass |
| `padding/random.js` | 1 / 1 | refused: PLY1102: 'typeof of globalThis, whose kind is not known' is not supported yet | refused: PLY1102: 'typeof of globalThis, whose kind is not known' is not supported yet | refused: PLY1102: 'typeof of globalThis, whose kind is not known' is not supported yet | refused: PLY1102: 'typeof of globalThis, whose kind is not known' is not supported yet |
| `padding/zero.js` | 3 / 3 | 3 / 3 pass | 3 / 3 pass | 3 / 3 pass | 3 / 3 pass |
| `permutation/simpira-v2.js` | 6 / 6 | 6 / 6 pass | refused: PLY1550: 'the object of a method that is no Rc' cannot be expressed in Rust profile 'rust2024' (in the function 'SimpliraPermutationAlgorithm._computeTestVector') | 6 / 6 pass | 6 / 6 pass |
| `pqc/ml-kem.js` | 2 / 2 | refused: PLY1102: 'ML_KEM_512' is not supported yet | refused: PLY1102: 'ML_KEM_512' is not supported yet | refused: PLY1102: 'ML_KEM_512' is not supported yet | refused: PLY1102: 'ML_KEM_512' is not supported yet |
| `random/acrng.js` | 6 / 6 | 6 / 6 pass | 6 / 6 pass | 6 / 6 pass | 6 / 6 pass |
| `random/ars.js` | 3 / 3 | 3 / 3 pass | 3 / 3 pass | 3 / 3 pass | 3 / 3 pass |
| `random/biski64.js` | 4 / 4 | 4 / 4 pass | 4 / 4 pass | 4 / 4 pass | 4 / 4 pass |
| `random/blum-micali.js` | 3 / 3 | 3 / 3 pass | 3 / 3 pass | 3 / 3 pass | 3 / 3 pass |
| `random/blumblumshub.js` | 3 / 3 | 3 / 3 pass | 3 / 3 pass | 3 / 3 pass | 3 / 3 pass |
| `random/chacha.js` | 8 / 8 | 8 / 8 pass | 0 / 8 pass; ChaCha8 (PRNG) #1: the instance of ChaChaInstance is none of the classes that have the step | 8 / 8 pass | 8 / 8 pass |
| `random/cmwc.js` | 5 / 5 | 5 / 5 pass | 5 / 5 pass | 5 / 5 pass | 5 / 5 pass |
| `random/combined-lcg.js` | 5 / 5 | refused: PLY1102: 'Object.freeze of CombinationModes' is not supported yet | refused: PLY1102: 'Object.freeze of CombinationModes' is not supported yet | refused: PLY1102: 'Object.freeze of CombinationModes' is not supported yet | refused: PLY1102: 'Object.freeze of CombinationModes' is not supported yet |
| `random/dsfmt.js` | 3 / 3 | refused: PLY1102: 'new ArrayBuffer' is not supported yet | refused: PLY1102: 'new ArrayBuffer' is not supported yet | refused: PLY1102: 'new ArrayBuffer' is not supported yet | refused: PLY1102: 'new ArrayBuffer' is not supported yet |
| `random/fcsr.js` | 7 / 7 | 7 / 7 pass | 7 / 7 pass | 7 / 7 pass | 7 / 7 pass |
| `random/fortuna.js` | 2 / 2 | 2 / 2 pass | 2 / 2 pass | 2 / 2 pass | 2 / 2 pass |
| `random/gfsr.js` | 6 / 6 | 6 / 6 pass | 6 / 6 pass | 6 / 6 pass | 6 / 6 pass |
| `random/icg.js` | 3 / 3 | 3 / 3 pass | 3 / 3 pass | 3 / 3 pass | 3 / 3 pass |
| `random/isaac.js` | 4 / 4 | 4 / 4 pass | 4 / 4 pass | 4 / 4 pass | 4 / 4 pass |
| `random/jsf.js` | 5 / 5 | 5 / 5 pass | 5 / 5 pass | 5 / 5 pass | 5 / 5 pass |
| `random/kiss.js` | 5 / 5 | 5 / 5 pass | 5 / 5 pass | 5 / 5 pass | 5 / 5 pass |
| `random/knuth-b.js` | 3 / 3 | 3 / 3 pass | 3 / 3 pass | 3 / 3 pass | 3 / 3 pass |
| `random/lagged-fibonacci.js` | 5 / 5 | 5 / 5 pass | 5 / 5 pass | 5 / 5 pass | 5 / 5 pass |
| `random/lcg.js` | 4 / 4 | 4 / 4 pass | 4 / 4 pass | 4 / 4 pass | 4 / 4 pass |
| `random/lehmer.js` | 5 / 5 | 5 / 5 pass | 5 / 5 pass | 5 / 5 pass | 5 / 5 pass |
| `random/lehmer128.js` | 5 / 5 | 5 / 5 pass | 5 / 5 pass | 5 / 5 pass | 5 / 5 pass |
| `random/lehmer64.js` | 4 / 4 | 4 / 4 pass | 4 / 4 pass | 4 / 4 pass | 4 / 4 pass |
| `random/lfib4.js` | 5 / 5 | 5 / 5 pass | 5 / 5 pass | 5 / 5 pass | 5 / 5 pass |
| `random/lfsr.js` | 7 / 7 | 7 / 7 pass | 7 / 7 pass | 7 / 7 pass | 7 / 7 pass |
| `random/lfsr113.js` | 5 / 5 | 5 / 5 pass | 5 / 5 pass | 5 / 5 pass | 5 / 5 pass |
| `random/lfsr258.js` | 6 / 6 | 6 / 6 pass | 6 / 6 pass | 6 / 6 pass | 6 / 6 pass |
| `random/lfsr88.js` | 5 / 5 | 5 / 5 pass | 5 / 5 pass | 5 / 5 pass | 5 / 5 pass |
| `random/mersenne-twister-64.js` | 3 / 3 | 3 / 3 pass | 3 / 3 pass | 3 / 3 pass | 3 / 3 pass |
| `random/mersenne-twister.js` | 3 / 3 | 3 / 3 pass | 3 / 3 pass | 3 / 3 pass | 3 / 3 pass |
| `random/middle-square.js` | 4 / 4 | 4 / 4 pass | 4 / 4 pass | 4 / 4 pass | 4 / 4 pass |
| `random/mixmax.js` | 5 / 5 | 5 / 5 pass | 5 / 5 pass | 5 / 5 pass | 5 / 5 pass |
| `random/mlcg.js` | 4 / 4 | 4 / 4 pass | 4 / 4 pass | 4 / 4 pass | 4 / 4 pass |
| `random/mrg32k3a.js` | 3 / 3 | 3 / 3 pass | 3 / 3 pass | 3 / 3 pass | 3 / 3 pass |
| `random/msws.js` | 3 / 3 | 3 / 3 pass | 3 / 3 pass | 3 / 3 pass | 3 / 3 pass |
| `random/mulberry32.js` | 5 / 5 | 5 / 5 pass | 5 / 5 pass | 5 / 5 pass | 5 / 5 pass |
| `random/mwc.js` | 6 / 6 | 6 / 6 pass | 6 / 6 pass | 6 / 6 pass | 6 / 6 pass |
| `random/mwc256.js` | 5 / 5 | 5 / 5 pass | 5 / 5 pass | 5 / 5 pass | 5 / 5 pass |
| `random/mwc64x.js` | 5 / 5 | 5 / 5 pass | 5 / 5 pass | 5 / 5 pass | 5 / 5 pass |
| `random/pcg-rxs-m-xs.js` | 2 / 2 | 2 / 2 pass | 2 / 2 pass | 2 / 2 pass | 2 / 2 pass |
| `random/pcg-xsh-rs.js` | 2 / 2 | 2 / 2 pass | 2 / 2 pass | 2 / 2 pass | 2 / 2 pass |
| `random/pcg-xsl-rr.js` | 1 / 1 | 1 / 1 pass | 1 / 1 pass | 1 / 1 pass | 1 / 1 pass |
| `random/pcg.js` | 1 / 1 | 1 / 1 pass | 1 / 1 pass | 1 / 1 pass | 1 / 1 pass |
| `random/pcg64-dxsm.js` | 1 / 1 | 1 / 1 pass | 0 / 1 pass; PCG64-DXSM #1: the instance of Pcg64DxsmInstance is none of the classes that have the step | 1 / 1 pass | 1 / 1 pass |
| `random/philox.js` | 5 / 5 | 5 / 5 pass | 5 / 5 pass | 5 / 5 pass | 5 / 5 pass |
| `random/ran0.js` | 5 / 5 | 5 / 5 pass | 5 / 5 pass | 5 / 5 pass | 5 / 5 pass |
| `random/ran1.js` | 4 / 4 | 4 / 4 pass | 4 / 4 pass | 4 / 4 pass | 4 / 4 pass |
| `random/ran2.js` | 4 / 4 | 4 / 4 pass | 4 / 4 pass | 4 / 4 pass | 4 / 4 pass |
| `random/ran3.js` | 4 / 4 | 4 / 4 pass | 4 / 4 pass | 4 / 4 pass | 4 / 4 pass |
| `random/ranlux.js` | 4 / 4 | 4 / 4 pass | 4 / 4 pass | 4 / 4 pass | 4 / 4 pass |
| `random/ranlux24.js` | 4 / 4 | 4 / 4 pass | 4 / 4 pass | 4 / 4 pass | 4 / 4 pass |
| `random/ranlux48.js` | 4 / 4 | 4 / 4 pass | 4 / 4 pass | 4 / 4 pass | 4 / 4 pass |
| `random/ranshi.js` | 5 / 5 | 5 / 5 pass | 5 / 5 pass | 5 / 5 pass | 5 / 5 pass |
| `random/romu.js` | 4 / 4 | 4 / 4 pass | 4 / 4 pass | 4 / 4 pass | 4 / 4 pass |
| `random/romuduo.js` | 4 / 4 | 4 / 4 pass | 4 / 4 pass | 4 / 4 pass | 4 / 4 pass |
| `random/romumono.js` | 4 / 4 | 4 / 4 pass | 4 / 4 pass | 4 / 4 pass | 4 / 4 pass |
| `random/romuquad.js` | 4 / 4 | 4 / 4 pass | 4 / 4 pass | 4 / 4 pass | 4 / 4 pass |
| `random/self-shrinking-generator.js` | 5 / 5 | refused: PLY1105: '_state' holds both bigint and uint8[] | refused: PLY1105: '_state' holds both bigint and uint8[] | refused: PLY1105: '_state' holds both bigint and uint8[] | refused: PLY1105: '_state' holds both bigint and uint8[] |
| `random/sfc.js` | 5 / 5 | 5 / 5 pass | 5 / 5 pass | 5 / 5 pass | 5 / 5 pass |
| `random/sfc64.js` | 6 / 6 | 6 / 6 pass | 6 / 6 pass | 6 / 6 pass | 6 / 6 pass |
| `random/sfmt.js` | 2 / 2 | 2 / 2 pass | 2 / 2 pass | 2 / 2 pass | 2 / 2 pass |
| `random/shioi128.js` | 4 / 4 | 4 / 4 pass | 4 / 4 pass | 4 / 4 pass | 4 / 4 pass |
| `random/shishua.js` | 3 / 3 | 3 / 3 pass | 3 / 3 pass | 3 / 3 pass | 3 / 3 pass |
| `random/splitmix32.js` | 5 / 5 | 5 / 5 pass | 5 / 5 pass | 5 / 5 pass | 5 / 5 pass |
| `random/splitmix64.js` | 5 / 5 | 5 / 5 pass | 5 / 5 pass | 5 / 5 pass | 5 / 5 pass |
| `random/squares.js` | 6 / 6 | 6 / 6 pass | 6 / 6 pass | 6 / 6 pass | 6 / 6 pass |
| `random/swb.js` | 5 / 5 | 5 / 5 pass | 5 / 5 pass | 5 / 5 pass | 5 / 5 pass |
| `random/tea-prng.js` | 5 / 5 | 5 / 5 pass | 5 / 5 pass | 5 / 5 pass | 5 / 5 pass |
| `random/threefry.js` | 3 / 3 | 3 / 3 pass | 3 / 3 pass | 3 / 3 pass | 3 / 3 pass |
| `random/tinymt.js` | 3 / 3 | 3 / 3 pass | 3 / 3 pass | 3 / 3 pass | 3 / 3 pass |
| `random/well.js` | 4 / 4 | 4 / 4 pass | 4 / 4 pass | 4 / 4 pass | 4 / 4 pass |
| `random/wichmann-hill.js` | 5 / 5 | 5 / 5 pass | 5 / 5 pass | 5 / 5 pass | 5 / 5 pass |
| `random/wyrand.js` | 5 / 5 | 5 / 5 pass | 5 / 5 pass | 5 / 5 pass | 5 / 5 pass |
| `random/xor4096.js` | 5 / 5 | 5 / 5 pass | 5 / 5 pass | 5 / 5 pass | 5 / 5 pass |
| `random/xoroshiro128plus.js` | 4 / 4 | 4 / 4 pass | 4 / 4 pass | 4 / 4 pass | 4 / 4 pass |
| `random/xoroshiro128plusplus.js` | 4 / 4 | 4 / 4 pass | 4 / 4 pass | 4 / 4 pass | 4 / 4 pass |
| `random/xoroshiro128starstar.js` | 4 / 4 | 4 / 4 pass | 4 / 4 pass | 4 / 4 pass | 4 / 4 pass |
| `random/xoroshiro256plusplus.js` | 5 / 5 | 5 / 5 pass | 5 / 5 pass | 5 / 5 pass | 5 / 5 pass |
| `random/xoroshiro256starstar.js` | 4 / 4 | 4 / 4 pass | 4 / 4 pass | 4 / 4 pass | 4 / 4 pass |
| `random/xorshift-plus.js` | 5 / 5 | 5 / 5 pass | 5 / 5 pass | 5 / 5 pass | 5 / 5 pass |
| `random/xorshift-star.js` | 6 / 6 | 6 / 6 pass | 6 / 6 pass | 6 / 6 pass | 6 / 6 pass |
| `random/xorshift.js` | 5 / 5 | 5 / 5 pass | 5 / 5 pass | 5 / 5 pass | 5 / 5 pass |
| `random/xorshift1024star.js` | 6 / 6 | 6 / 6 pass | 6 / 6 pass | 6 / 6 pass | 6 / 6 pass |
| `random/xorshift32.js` | 6 / 6 | 6 / 6 pass | 6 / 6 pass | 6 / 6 pass | 6 / 6 pass |
| `random/xorshift64.js` | 5 / 5 | 5 / 5 pass | 5 / 5 pass | 5 / 5 pass | 5 / 5 pass |
| `random/xorwow.js` | 4 / 4 | 4 / 4 pass | 4 / 4 pass | 4 / 4 pass | 4 / 4 pass |
| `random/xoshiro-plusplus.js` | 7 / 7 | 7 / 7 pass | 7 / 7 pass | 7 / 7 pass | 7 / 7 pass |
| `random/xoshiro128starstar.js` | 4 / 4 | 4 / 4 pass | 4 / 4 pass | 4 / 4 pass | 4 / 4 pass |
| `random/xoshiro256plus.js` | 3 / 3 | 3 / 3 pass | 3 / 3 pass | 3 / 3 pass | 3 / 3 pass |
| `random/xoshiro256starstar.js` | 3 / 3 | 3 / 3 pass | 3 / 3 pass | 3 / 3 pass | 3 / 3 pass |
| `random/xxhash32.js` | 5 / 5 | 5 / 5 pass | 5 / 5 pass | 5 / 5 pass | 5 / 5 pass |
| `random/yarrow.js` | 1 / 1 | refused: PLY1102: 'the accessor key of the type uint8 list over a field of the type float64' is not supported yet | refused: PLY1102: 'the accessor key of the type uint8 list over a field of the type float64' is not supported yet | refused: PLY1102: 'the accessor key of the type uint8 list over a field of the type float64' is not supported yet | refused: PLY1102: 'the accessor key of the type uint8 list over a field of the type float64' is not supported yet |
| `special/3way.js` | 2 / 2 | 2 / 2 pass | 2 / 2 pass | 2 / 2 pass | 2 / 2 pass |
| `special/aes-siv.js` | 2 / 2 | refused: PLY1102: 'uint8[] list where uint8 list list is expected' is not supported yet | refused: PLY1102: 'uint8[] list where uint8 list list is expected' is not supported yet | refused: PLY1102: 'uint8[] list where uint8 list list is expected' is not supported yet | refused: PLY1102: 'uint8[] list where uint8 list list is expected' is not supported yet |
| `special/fiat-shamir.js` | 1 / 1 | 1 / 1 pass | refused: PLY1550: 'Host' cannot be expressed in Rust profile 'rust2024' (in the function 'FiatShamirInstance._random') | 1 / 1 pass | refused: PLY1751: operation 'HostRandom' cannot be emitted as Perl |
| `special/fish.js` | 3 / 3 | 3 / 3 pass | 3 / 3 pass | 3 / 3 pass | 3 / 3 pass |
| `special/gimli.js` | 2 / 2 | 2 / 2 pass | 2 / 2 pass | 2 / 2 pass | 2 / 2 pass |
| `special/hotp.js` | 5 / 5 | 5 / 5 pass | refused: PLY1560: exception region in the function 'HMACInstance._hashBytes' cannot be emitted under the trap policy 'panic': 'a catch of a class a trap belongs to, around code that may trap' is not supported by the Rust backend | 5 / 5 pass | 5 / 5 pass |
| `special/rc2wrap.js` | 1 / 1 | 1 / 1 pass | refused: PLY1550: 'a closure that captures an array and may outlive the call it is made for' cannot be expressed in Rust profile 'rust2024' (in the function 'RC2WrapInstance._wrap') | 1 / 1 pass | 1 / 1 pass |
| `special/shamir-secret-sharing.js` | 2 / 2 | 2 / 2 pass | refused: PLY1550: 'Host' cannot be expressed in Rust profile 'rust2024' (in the function 'ShamirSecretSharingInstance._randomByte') | 2 / 2 pass | refused: PLY1751: operation 'HostRandom' cannot be emitted as Perl |
| `special/time-lock-puzzle.js` | 1 / 1 | 1 / 1 pass | refused: PLY1550: 'Host' cannot be expressed in Rust profile 'rust2024' (in the function 'TimeLockPuzzleInstance._random') | 1 / 1 pass | refused: PLY1751: operation 'HostRandom' cannot be emitted as Perl |
| `special/totp.js` | 5 / 5 | 5 / 5 pass | refused: PLY1560: exception region in the function 'HMACInstance._hashBytes' cannot be emitted under the trap policy 'panic': 'a catch of a class a trap belongs to, around code that may trap' is not supported by the Rust backend | 5 / 5 pass | refused: PLY1751: operation 'HostWallClock' cannot be emitted as Perl |
| `special/xchacha20-poly1305.js` | 2 / 2 | 2 / 2 pass | 2 / 2 pass | 2 / 2 pass | 2 / 2 pass |
| `stream/a5.js` | 5 / 5 | 5 / 5 pass | 5 / 5 pass | 5 / 5 pass | 5 / 5 pass |
| `stream/achterbahn.js` | 3 / 3 | 3 / 3 pass | 3 / 3 pass | 3 / 3 pass | 3 / 3 pass |
| `stream/acorn.js` | 3 / 3 | 3 / 3 pass | 3 / 3 pass | 3 / 3 pass | 3 / 3 pass |
| `stream/aegis-128.js` | 2 / 2 | 2 / 2 pass | 2 / 2 pass | 2 / 2 pass | 2 / 2 pass |
| `stream/aes-gcm-siv.js` | 1 / 1 | 1 / 1 pass | 1 / 1 pass | 1 / 1 pass | 1 / 1 pass |
| `stream/beth-piper.js` | 1 / 1 | 1 / 1 pass | 1 / 1 pass | 1 / 1 pass | 1 / 1 pass |
| `stream/caracachs.js` | 5 / 5 | 5 / 5 pass | 5 / 5 pass | 5 / 5 pass | 5 / 5 pass |
| `stream/chacha20.js` | 2 / 2 | 2 / 2 pass | 2 / 2 pass | 2 / 2 pass | 2 / 2 pass |
| `stream/crypto1.js` | 1 / 1 | 1 / 1 pass | 1 / 1 pass | 1 / 1 pass | 1 / 1 pass |
| `stream/darkcrypt-a5.js` | 2 / 2 | 2 / 2 pass | 2 / 2 pass | 2 / 2 pass | 2 / 2 pass |
| `stream/darkcrypt-chacha8.js` | 3 / 3 | 3 / 3 pass | 3 / 3 pass | 3 / 3 pass | 3 / 3 pass |
| `stream/darkcrypt-cryptmt3.js` | 3 / 3 | 3 / 3 pass | 3 / 3 pass | 3 / 3 pass | 3 / 3 pass |
| `stream/darkcrypt-decim.js` | 3 / 3 | refused: PLY1102: 'this._queue.length = idx + 1, a length other than 0' is not supported yet | refused: PLY1102: 'this._queue.length = idx + 1, a length other than 0' is not supported yet | refused: PLY1102: 'this._queue.length = idx + 1, a length other than 0' is not supported yet | refused: PLY1102: 'this._queue.length = idx + 1, a length other than 0' is not supported yet |
| `stream/darkcrypt-dicing.js` | 3 / 3 | 3 / 3 pass | 0 / 3 pass; DICING (DarkCrypt) #1: the translation panicked: RefCell already mutably borrowed | 3 / 3 pass | 3 / 3 pass |
| `stream/darkcrypt-dragon.js` | 4 / 4 | 4 / 4 pass | 4 / 4 pass | 4 / 4 pass | 4 / 4 pass |
| `stream/darkcrypt-edon80.js` | 3 / 3 | 3 / 3 pass | 3 / 3 pass | 3 / 3 pass | 3 / 3 pass |
| `stream/darkcrypt-ffcsr.js` | 3 / 3 | 3 / 3 pass | 3 / 3 pass | 3 / 3 pass | 3 / 3 pass |
| `stream/darkcrypt-fubuki.js` | 3 / 3 | 3 / 3 pass | 3 / 3 pass | 3 / 3 pass | 3 / 3 pass |
| `stream/darkcrypt-hermes.js` | 3 / 3 | 3 / 3 pass | 3 / 3 pass | 3 / 3 pass | 3 / 3 pass |
| `stream/darkcrypt-isaac.js` | 2 / 2 | 2 / 2 pass | 2 / 2 pass | 2 / 2 pass | 2 / 2 pass |
| `stream/darkcrypt-konton.js` | 2 / 2 | 2 / 2 pass | 2 / 2 pass | 2 / 2 pass | 2 / 2 pass |
| `stream/darkcrypt-lex2.js` | 3 / 3 | 3 / 3 pass | 3 / 3 pass | 3 / 3 pass | 3 / 3 pass |
| `stream/darkcrypt-lili.js` | 2 / 2 | 2 / 2 pass | 2 / 2 pass | 2 / 2 pass | 2 / 2 pass |
| `stream/darkcrypt-lili2.js` | 3 / 3 | 3 / 3 pass | 3 / 3 pass | 3 / 3 pass | 3 / 3 pass |
| `stream/darkcrypt-mdc.js` | 3 / 3 | 3 / 3 pass | 3 / 3 pass | 3 / 3 pass | 3 / 3 pass |
| `stream/darkcrypt-mickey.js` | 3 / 3 | 3 / 3 pass | 3 / 3 pass | 3 / 3 pass | 3 / 3 pass |
| `stream/darkcrypt-mir.js` | 3 / 3 | 3 / 3 pass | 3 / 3 pass | 3 / 3 pass | 3 / 3 pass |
| `stream/darkcrypt-moustique.js` | 6 / 6 | 6 / 6 pass | 6 / 6 pass | 6 / 6 pass | 6 / 6 pass |
| `stream/darkcrypt-nls2.js` | 3 / 3 | 3 / 3 pass | 3 / 3 pass | 3 / 3 pass | 3 / 3 pass |
| `stream/darkcrypt-panama.js` | 3 / 3 | 3 / 3 pass | 3 / 3 pass | 3 / 3 pass | 3 / 3 pass |
| `stream/darkcrypt-pike.js` | 2 / 2 | 2 / 2 pass | 2 / 2 pass | 2 / 2 pass | 2 / 2 pass |
| `stream/darkcrypt-pomaranch.js` | 3 / 3 | 3 / 3 pass | 3 / 3 pass | 3 / 3 pass | 3 / 3 pass |
| `stream/darkcrypt-py.js` | 2 / 2 | 2 / 2 pass | 2 / 2 pass | 2 / 2 pass | 2 / 2 pass |
| `stream/darkcrypt-py6.js` | 2 / 2 | 2 / 2 pass | 2 / 2 pass | 2 / 2 pass | 2 / 2 pass |
| `stream/darkcrypt-pypy.js` | 2 / 2 | 2 / 2 pass | 2 / 2 pass | 2 / 2 pass | 2 / 2 pass |
| `stream/darkcrypt-qcypher.js` | 3 / 3 | 3 / 3 pass | 3 / 3 pass | 3 / 3 pass | 3 / 3 pass |
| `stream/darkcrypt-rabbit.js` | 4 / 4 | 4 / 4 pass | 4 / 4 pass | 4 / 4 pass | 4 / 4 pass |
| `stream/darkcrypt-rc4drop.js` | 2 / 2 | 2 / 2 pass | 2 / 2 pass | 2 / 2 pass | 2 / 2 pass |
| `stream/darkcrypt-scop.js` | 2 / 2 | 2 / 2 pass | 2 / 2 pass | 2 / 2 pass | 2 / 2 pass |
| `stream/darkcrypt-seal2.js` | 3 / 3 | 3 / 3 pass | 3 / 3 pass | 3 / 3 pass | 3 / 3 pass |
| `stream/darkcrypt-sfinks.js` | 3 / 3 | 3 / 3 pass | 3 / 3 pass | 3 / 3 pass | 3 / 3 pass |
| `stream/darkcrypt-shannon.js` | 3 / 3 | 3 / 3 pass | 3 / 3 pass | 3 / 3 pass | 3 / 3 pass |
| `stream/darkcrypt-sn3.js` | 2 / 2 | 2 / 2 pass | 2 / 2 pass | 2 / 2 pass | 2 / 2 pass |
| `stream/darkcrypt-snow2.js` | 3 / 3 | 3 / 3 pass | 3 / 3 pass | 3 / 3 pass | 3 / 3 pass |
| `stream/darkcrypt-sosemanuk.js` | 3 / 3 | 3 / 3 pass | 3 / 3 pass | 3 / 3 pass | 3 / 3 pass |
| `stream/darkcrypt-sss.js` | 3 / 3 | 3 / 3 pass | 3 / 3 pass | 3 / 3 pass | 3 / 3 pass |
| `stream/darkcrypt-tpy.js` | 2 / 2 | 2 / 2 pass | 2 / 2 pass | 2 / 2 pass | 2 / 2 pass |
| `stream/darkcrypt-tpy6.js` | 2 / 2 | 2 / 2 pass | 2 / 2 pass | 2 / 2 pass | 2 / 2 pass |
| `stream/darkcrypt-tpypy.js` | 2 / 2 | 2 / 2 pass | 2 / 2 pass | 2 / 2 pass | 2 / 2 pass |
| `stream/darkcrypt-trivium.js` | 3 / 3 | 3 / 3 pass | 3 / 3 pass | 3 / 3 pass | 3 / 3 pass |
| `stream/darkcrypt-turing.js` | 3 / 3 | 3 / 3 pass | 3 / 3 pass | 3 / 3 pass | 3 / 3 pass |
| `stream/darkcrypt-wake.js` | 2 / 2 | 2 / 2 pass | 2 / 2 pass | 2 / 2 pass | 2 / 2 pass |
| `stream/darkcrypt-wg.js` | 3 / 3 | 3 / 3 pass | 3 / 3 pass | 3 / 3 pass | 3 / 3 pass |
| `stream/darkcrypt-yamb.js` | 3 / 3 | 3 / 3 pass | 3 / 3 pass | 3 / 3 pass | 3 / 3 pass |
| `stream/darkcrypt-zkcrypt3.js` | 2 / 2 | 2 / 2 pass | 2 / 2 pass | 2 / 2 pass | 2 / 2 pass |
| `stream/dragon.js` | 2 / 2 | 2 / 2 pass | 2 / 2 pass | 2 / 2 pass | 2 / 2 pass |
| `stream/e0.js` | 1 / 1 | 1 / 1 pass | 1 / 1 pass | 1 / 1 pass | 1 / 1 pass |
| `stream/e2.js` | 1 / 1 | 1 / 1 pass | 1 / 1 pass | 1 / 1 pass | 1 / 1 pass |
| `stream/f-fcsr.js` | 2 / 2 | 2 / 2 pass | 2 / 2 pass | 2 / 2 pass | 2 / 2 pass |
| `stream/geffe.js` | 2 / 2 | 2 / 2 pass | 2 / 2 pass | 2 / 2 pass | 2 / 2 pass |
| `stream/grain.js` | 5 / 5 | 5 / 5 pass | 5 / 5 pass | 5 / 5 pass | 5 / 5 pass |
| `stream/hc.js` | 5 / 5 | 5 / 5 pass | 5 / 5 pass | 5 / 5 pass | 5 / 5 pass |
| `stream/leviathan.js` | 2 / 2 | 2 / 2 pass | 2 / 2 pass | 2 / 2 pass | 2 / 2 pass |
| `stream/mickey.js` | 2 / 2 | 2 / 2 pass | 2 / 2 pass | 2 / 2 pass | 2 / 2 pass |
| `stream/miller.js` | 1 / 1 | 1 / 1 pass | 1 / 1 pass | 1 / 1 pass | 1 / 1 pass |
| `stream/morus.js` | 2 / 2 | 2 / 2 pass | 2 / 2 pass | 2 / 2 pass | 2 / 2 pass |
| `stream/mugi.js` | 1 / 1 | 1 / 1 pass | 1 / 1 pass | 1 / 1 pass | 1 / 1 pass |
| `stream/norx.js` | 4 / 4 | 4 / 4 pass | 4 / 4 pass | 4 / 4 pass | 4 / 4 pass |
| `stream/phelix-simple.js` | 4 / 4 | 4 / 4 pass | 4 / 4 pass | 4 / 4 pass | 4 / 4 pass |
| `stream/pike.js` | 4 / 4 | 4 / 4 pass | 4 / 4 pass | 4 / 4 pass | 4 / 4 pass |
| `stream/pomaranch.js` | 4 / 4 | 4 / 4 pass | 4 / 4 pass | 4 / 4 pass | 4 / 4 pass |
| `stream/rabbit.js` | 6 / 6 | 6 / 6 pass | 6 / 6 pass | 6 / 6 pass | 6 / 6 pass |
| `stream/rc4.js` | 3 / 3 | 3 / 3 pass | 3 / 3 pass | 3 / 3 pass | 3 / 3 pass |
| `stream/rule30.js` | 2 / 2 | 2 / 2 pass | 2 / 2 pass | 2 / 2 pass | 2 / 2 pass |
| `stream/salsa20.js` | 2 / 2 | 2 / 2 pass | 2 / 2 pass | 2 / 2 pass | 2 / 2 pass |
| `stream/seal.js` | 3 / 3 | refused: PLY1102: 'concat of TestCaseLiteral[] where TestCase list is joined' is not supported yet | refused: PLY1102: 'concat of TestCaseLiteral[] where TestCase list is joined' is not supported yet | refused: PLY1102: 'concat of TestCaseLiteral[] where TestCase list is joined' is not supported yet | refused: PLY1102: 'concat of TestCaseLiteral[] where TestCase list is joined' is not supported yet |
| `stream/shrinking-generator.js` | 3 / 3 | refused: PLY1102: 'the method ClearData of IAlgorithmInstance, which it does not have' is not supported yet | refused: PLY1102: 'the method ClearData of IAlgorithmInstance, which it does not have' is not supported yet | refused: PLY1102: 'the method ClearData of IAlgorithmInstance, which it does not have' is not supported yet | refused: PLY1102: 'the method ClearData of IAlgorithmInstance, which it does not have' is not supported yet |
| `stream/snow3g.js` | 4 / 4 | refused: PLY1102: 'SNOW3GAlgorithm.S1' is not supported yet | refused: PLY1102: 'SNOW3GAlgorithm.S1' is not supported yet | refused: PLY1102: 'SNOW3GAlgorithm.S1' is not supported yet | refused: PLY1102: 'SNOW3GAlgorithm.S1' is not supported yet |
| `stream/sober128.js` | 4 / 4 | refused: PLY1105: 'iv' holds both a list of number and uint8[] | refused: PLY1105: 'iv' holds both a list of number and uint8[] | refused: PLY1105: 'iv' holds both a list of number and uint8[] | refused: PLY1105: 'iv' holds both a list of number and uint8[] |
| `stream/sosemanuk.js` | 1 / 1 | refused: PLY1102: 'SOSEMANUKAlgorithm.SBOX' is not supported yet | refused: PLY1102: 'SOSEMANUKAlgorithm.SBOX' is not supported yet | refused: PLY1102: 'SOSEMANUKAlgorithm.SBOX' is not supported yet | refused: PLY1102: 'SOSEMANUKAlgorithm.SBOX' is not supported yet |
| `stream/spritz.js` | 1 / 1 | 1 / 1 pass | 1 / 1 pass | 1 / 1 pass | 1 / 1 pass |
| `stream/trivium.js` | 2 / 2 | 2 / 2 pass | 2 / 2 pass | 2 / 2 pass | 2 / 2 pass |
| `stream/tsc-4.js` | 2 / 2 | 2 / 2 pass | refused: PLY1550: 'the variable 'lfsr' given a field's array or another one, and written' cannot be expressed in Rust profile 'rust2024' (in the function 'TSC4Instance.clockLFSR') | 2 / 2 pass | 2 / 2 pass |
| `stream/vest.js` | 27 / 27 | refused: PLY1102: 'VEST4' is not supported yet | refused: PLY1102: 'VEST4' is not supported yet | refused: PLY1102: 'VEST4' is not supported yet | refused: PLY1102: 'VEST4' is not supported yet |
| `stream/vmpc.js` | 5 / 5 | 5 / 5 pass | 5 / 5 pass | 5 / 5 pass | 5 / 5 pass |
| `stream/vmpcksa3.js` | 6 / 6 | 6 / 6 pass | 6 / 6 pass | 6 / 6 pass | 6 / 6 pass |
| `stream/wake.js` | 2 / 2 | 2 / 2 pass | 2 / 2 pass | 2 / 2 pass | 2 / 2 pass |
| `stream/xchacha20.js` | 5 / 5 | 5 / 5 pass | 5 / 5 pass | 5 / 5 pass | 5 / 5 pass |
| `stream/xsalsa20.js` | 5 / 5 | 5 / 5 pass | 5 / 5 pass | 5 / 5 pass | 5 / 5 pass |
| `stream/zuc.js` | 2 / 2 | 2 / 2 pass | 2 / 2 pass | 2 / 2 pass | 2 / 2 pass |
| `stream/zuc256.js` | 2 / 2 | 2 / 2 pass | 2 / 2 pass | 2 / 2 pass | 2 / 2 pass |
