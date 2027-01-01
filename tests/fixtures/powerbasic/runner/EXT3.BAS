' Ext3##: a third of an integer in the 80-bit extended precision of the x87.
DECLARE FUNCTION Ext3##(BYVAL a AS INTEGER)

FUNCTION Ext3##(BYVAL a AS INTEGER)
  Ext3## = a / 3
END FUNCTION
