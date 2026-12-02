package com.tether.phone

import org.junit.Assert.assertArrayEquals
import org.junit.Assert.assertThrows
import org.junit.Test
import java.security.SecureRandom
import javax.crypto.AEADBadTagException

class HybridSessionCipherTest {
    @Test
    fun failedAuthenticationDoesNotConsumeReceiveSequence() {
        val sendKey = ByteArray(32).also { SecureRandom().nextBytes(it) }
        val receiveKey = ByteArray(32).also { SecureRandom().nextBytes(it) }
        val sender = HybridSessionCipher(sendKey, receiveKey)
        val receiver = HybridSessionCipher(receiveKey, sendKey)

        try {
            val message = "authenticated frame".toByteArray(Charsets.UTF_8)
            val validFrame = sender.encryptFrame(message)
            val tamperedFrame = validFrame.copyOf().also {
                it[it.lastIndex] = (it.last().toInt() xor 1).toByte()
            }

            assertThrows(AEADBadTagException::class.java) {
                receiver.decryptFrame(tamperedFrame)
            }
            assertArrayEquals(message, receiver.decryptFrame(validFrame))

            val nextMessage = "next frame".toByteArray(Charsets.UTF_8)
            assertArrayEquals(nextMessage, receiver.decryptFrame(sender.encryptFrame(nextMessage)))
        } finally {
            sender.close()
            receiver.close()
            sendKey.fill(0)
            receiveKey.fill(0)
        }
    }

    @Test
    fun closedCipherRejectsFurtherOperations() {
        val keyA = ByteArray(32).also { SecureRandom().nextBytes(it) }
        val keyB = ByteArray(32).also { SecureRandom().nextBytes(it) }
        val cipher = HybridSessionCipher(keyA, keyB)
        cipher.close()

        assertThrows(IllegalStateException::class.java) {
            cipher.encryptFrame(byteArrayOf(1))
        }
        assertThrows(IllegalStateException::class.java) {
            cipher.decryptFrame(ByteArray(28))
        }
        keyA.fill(0)
        keyB.fill(0)
    }
}
