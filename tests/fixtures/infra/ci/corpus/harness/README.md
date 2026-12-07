# Harnesses of the corpus layer's own tests

Stand-ins for a source harness (#30), each printing what the scenario of
`tests/features/infra/infra-ci-corpus.feature` or a case of `CorpusMatrixTests` needs, whatever file it is
given: `fails.mjs` one failing vector, `none.mjs` no vector, `one.mjs` one passing vector, `malformed.mjs`
no summary line, `endless.mjs` never ends. The real harness is `../run-cipher-vectors.mjs`.
