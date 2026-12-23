DECLARE FUNCTION Safe%(a%, b%)
PRINT Safe%(10, 2); Safe%(1, 0); Safe%(9, 3)
END
FUNCTION Safe%(a%, b%)
  ON ERROR GOTO Bad
  Safe% = a% \ b%
  EXIT FUNCTION
Bad:
  Safe% = -1
  RESUME Done
Done:
END FUNCTION
