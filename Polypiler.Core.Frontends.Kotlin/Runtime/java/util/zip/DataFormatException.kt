// java.util.zip.DataFormatException (ADR 1002, #3512): what Inflater throws for data that is no deflate stream.
package polypiler.runtime.java.util.zip

class DataFormatException(message: String) : Exception(message)
