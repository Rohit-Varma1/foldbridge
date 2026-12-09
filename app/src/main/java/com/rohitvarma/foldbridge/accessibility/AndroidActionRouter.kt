package com.rohitvarma.foldbridge.accessibility

import com.rohitvarma.foldbridge.transport.AndroidAction
import com.rohitvarma.foldbridge.transport.AndroidActionInput
import java.util.concurrent.atomic.AtomicReference

object AndroidActionRouter : AndroidActionInput {
    private val target = AtomicReference<AndroidActionInput?>()

    fun attach(actionInput: AndroidActionInput) {
        target.set(actionInput)
    }

    fun detach(actionInput: AndroidActionInput) {
        target.compareAndSet(actionInput, null)
    }

    override fun perform(action: AndroidAction) {
        target.get()?.perform(action)
    }
}
