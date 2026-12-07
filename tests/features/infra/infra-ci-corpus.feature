@Layer.corpus @EndToEnd
Feature: Full cross-corpus CI layer
  The job layer-corpus checks the pinned corpus as a whole: it imports and verifies the corpus, scans its
  licences and the golden files, then runs every entry of tooling/corpus/matrix.yaml - the fixture's own
  vectors on the pinned runtime first, then each registered translation pair, which counts only with a
  verified manifest that reproduces.

  Scenario: The pinned Cipher Adler fixture passes its own vectors on the pinned Node
    Given the corpus fixture "cipher.checksum.adler32" imported at commit "b3a8a8e92cbca83475986391c3cac56f0b185d29"
    When its source harness "run-cipher-vectors.mjs" is run with "node" in the sandbox
    Then the last output line is "11 vectors, 0 failed"
    And the output contains a line with "Adler-32", "pass", "024d0127" and "024d0127"
    And the exit code is 0

  Scenario: A tampered corpus file stops the job before anything runs
    Given the imported file "Cipher/algorithms/checksum/adler.js" with one byte changed
    When I run "polypiler-tooling corpus verify"
    Then stderr contains "PLY0023"
    And the exit code is 1
    And the test step is not reached

  Scenario: A failing source vector is reported as a source failure
    Given a matrix entry whose harness prints "Demo\t0\tfail\t01\t02" and "1 vectors, 1 failed" and exits with 1
    When the corpus matrix tests run
    Then the test for that entry fails with "source vectors failed: 1 of 1"
    And no pair of that entry is attempted

  Scenario: A pair that is not verified fails the layer
    Given a matrix entry with the pair "fake-pair" whose translation exits with 4 and writes no manifest
    When the corpus matrix tests run
    Then the test for that pair fails with "pair javascript -> fake-pair ended with exit code 4"
    And no gate evidence is recorded for that pair

  Scenario: A harness that runs no vectors does not pass
    Given a matrix entry whose harness prints "0 vectors, 0 failed" and exits with 0
    When the corpus matrix tests run
    Then the test for that entry fails with "source harness ran no vectors"

  Scenario: The matrix must name known fixtures
    Given the matrix file "matrix-unknown-fixture.yaml" naming fixture "cipher.checksum.adler33"
    When I run "polypiler-tooling ci audit"
    Then stderr contains "error PLY0026"
    And stderr contains "unknown fixture 'cipher.checksum.adler33'"
