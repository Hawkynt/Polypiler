@EndToEnd @Layer.go
Feature: Go backend: digests
  The digests of the host (#4865, docs/adr/0010-ir-host-layer.md) are those of Go's library: a hash.Hash of
  crypto/md5, crypto/sha1, crypto/sha256 or crypto/sha512.

  Scenario Outline: The vectors of the standards
    Given the functions that hash
    When they are translated to Go for "<profile>"
    Then every hash is the one of the standard, and a range outside the bytes is out of range

    Examples:
      | profile |
      | go1.18  |
      | go1.27  |
