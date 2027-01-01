@Layer.core
Feature: Variant tags beyond Visual Basic's scalars

  The variant holds every value of a dynamic source: an object reference and a decimal of COM's
  numbers, and from 256 Polypiler's own tags for JavaScript's undefined, sequences, maps, functions
  and big integers.

  Scenario: A variant holds a sequence
    Given a variant of the tag Sequence holding one element
    When the interpreter reads the tag of the variant
    Then the variant tag is 257

  Scenario: An undefined is not a null
    Given a variant of the tag Undefined and a variant of the tag Null
    When the interpreter reads the tags of both variants
    Then the variant tags are 256 and 1

  Scenario: A payload of the wrong type is refused
    Given a variant of the tag Sequence holding the string "a"
    When the module of the variant is verified
    Then the verifier reports "a variant of the tag Sequence with a payload of the type str"
