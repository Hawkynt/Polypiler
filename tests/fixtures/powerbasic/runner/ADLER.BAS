' Adler&: Adler-32 of a string (RFC 1950, section 8.2), as a LONG with the bits of the DWORD.
DECLARE FUNCTION Adler&(s AS STRING)

FUNCTION Adler&(s AS STRING)
  DIM a AS LONG, b AS LONG, i AS LONG
  a = 1
  b = 0
  FOR i = 1 TO LEN(s)
    a = (a + ASC(MID$(s, i, 1))) MOD 65521
    b = (b + a) MOD 65521
  NEXT i
  IF b >= 32768 THEN
    Adler& = (b - 65536) * 65536 + a
  ELSE
    Adler& = b * 65536 + a
  END IF
END FUNCTION
