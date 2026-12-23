# Identities over the values the runner carries exactly: an integer of 100 bits, a Float and a
# binary String.
module Wide
  def self.big(n) = n
  def self.float(x) = x
  def self.bytes(s) = s
end
