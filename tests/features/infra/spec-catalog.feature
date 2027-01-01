@Layer.core
Feature: Schema and validator for spec/catalog/

  Scenario: The valid document passes
    Given the spec tree "tests/fixtures/spec/catalog/valid"
    When I run "polypiler-tooling spec validate --root tests/fixtures/spec/catalog/valid --family catalog"
    Then the exit code is 0
    And the last output line is "1 documents, 0 errors"

  Scenario: An entry with blocked redistribution cannot ship artefacts
    Given the seed entry with redistribution changed to "blocked" and its artifacts list unchanged
    When I run "polypiler-tooling spec validate --family catalog"
    Then stderr contains "error PLY0046: redistribution is blocked but 1 artifact is listed (rule: blocked-has-no-artifacts)"
    And the exit code is 1

  Scenario Outline: A document that breaks a rule is refused with the rule's name
    Given the spec fixture "tests/fixtures/spec/catalog/invalid/<fixture>"
    When I run "polypiler-tooling spec validate" on a tree containing only that fixture and the valid documents it refers to
    Then stderr contains "error <code>: <message>"
    And the exit code is 1

    Examples:
      | fixture                 | code    | message                                                                                                                                  |
      | pin-matches-corpus.yaml | PLY0046 | commit 0000000000000000000000000000000000000000 is not the pin of Hawkynt/Hawkynt.github.io in tooling/corpus/corpus.yaml (rule: pin-matches-corpus) |
      | notice-listed.yaml      | PLY0046 | redistribution 'notice-required' needs an artifact of kind 'notice' (rule: notice-listed)                                               |
      | vector-export-known.yaml | PLY0046 | vectors[0] names export 'adler', declared exports are adler32 (rule: vector-export-known)                                              |
      | odd-hex.yaml            | PLY0040 | /spec/vectors/0/output:                                                                                                                  |
      | short-commit.yaml       | PLY0040 | /spec/source/commit:                                                                                                                     |
