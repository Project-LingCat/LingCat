package lingcat;

import org.junit.Test;

import static org.junit.Assert.*;

public final class ReconnectPolicyTest {
    @Test public void backoffIsCappedAndOnlyTransientOpenFailuresAreRetried() {
        assertEquals(1, LingCatClientManager.retryDelaySeconds(0));
        assertEquals(8, LingCatClientManager.retryDelaySeconds(3));
        assertEquals(30, LingCatClientManager.retryDelaySeconds(100));
        assertTrue(LingCatClientManager.shouldRetryOpen(-3));
        assertTrue(LingCatClientManager.shouldRetryOpen(-4));
        for (long permanent : new long[] { -1, -2, -5, -6, -7 })
            assertFalse(LingCatClientManager.shouldRetryOpen(permanent));
    }
}
