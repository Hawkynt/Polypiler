// The calls the corpus test makes of Secrets.kt of MediaDroyd (tooling/corpus/corpus.yaml,
// mediadroid.kotlin.player), compiled together with it: two implementations of the functional
// interface, called through it. Written for this repository.
package com.hawkynt.mediadroyd.sources

private class Vault(private val salt: Int) : Secrets {
    override fun secretFor(sourceId: String): String? = if (sourceId.length % 3 == 0) null else sourceId + "#" + (salt + sourceId.length)
}

private class Empty : Secrets {
    override fun secretFor(sourceId: String): String? = null
}

private fun ask(secrets: Secrets, sourceId: String): String = secrets.secretFor(sourceId) ?: "-"

fun probeSecrets(salt: Int, length: Int): String {
    val id = "sssssss".substring(0, length and 7)
    val secrets: Secrets = if (salt % 2 == 0) Vault(salt) else Empty()
    return ask(secrets, id) + " " + ask(Vault(salt + 1), id + "x")
}
