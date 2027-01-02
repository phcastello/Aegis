package com.aegis.node

import org.junit.Assert.*
import org.junit.Test

class NodeVaultRecordMemoTest {
    @Test fun missWhenEmptyAndHitOnlyForTheIdenticalCiphertext() {
        val memo=NodeVaultRecordMemo()
        assertNull(memo.get("cipher-A"))
        memo.put("cipher-A","record-A")
        assertEquals("record-A",memo.get("cipher-A"))
    }

    @Test fun differentCiphertextMissesAndDropsTheStaleRecord() {
        val memo=NodeVaultRecordMemo()
        memo.put("cipher-A","record-A")
        assertNull(memo.get("cipher-B"))
        assertNull(memo.get("cipher-A"))
    }

    @Test fun clearDropsTheRecord() {
        val memo=NodeVaultRecordMemo()
        memo.put("cipher-A","record-A")
        memo.clear()
        assertNull(memo.get("cipher-A"))
    }
}
