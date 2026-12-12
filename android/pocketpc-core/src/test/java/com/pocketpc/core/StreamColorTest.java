package com.pocketpc.core;

import static org.junit.jupiter.api.Assertions.assertEquals;
import static org.junit.jupiter.api.Assertions.assertFalse;
import static org.junit.jupiter.api.Assertions.assertTrue;

import org.junit.jupiter.api.Test;

/** HDR or SDR: the stream setting, the phone's screen and decoder, and what the PC really sends. */
class StreamColorTest {

    @Test
    void auto_streams_HDR_only_when_the_phone_can_show_it() {
        assertEquals(StreamColor.Reason.HDR, StreamColor.request(StreamColor.AUTO, true, true));
        assertEquals(StreamColor.Reason.PHONE_SCREEN, StreamColor.request(StreamColor.AUTO, false, true));
        assertEquals(StreamColor.Reason.PHONE_DECODER, StreamColor.request(StreamColor.AUTO, true, false));
    }

    @Test
    void a_phone_without_an_HDR10_screen_like_the_Redmi_Note_14_4G_streams_SDR_and_asks_for_clean_SDR() {
        StreamColor.Reason requested = StreamColor.request(StreamColor.AUTO, false, true);
        StreamColor.Reason result = StreamColor.result(requested, false, null);
        assertEquals(StreamColor.Reason.PHONE_SCREEN, result);
        assertFalse(StreamColor.wantsTenBitDecoder(StreamColor.AUTO, false));
        assertTrue(StreamColor.cleanSdr(result, true));
        assertFalse(StreamColor.cleanSdr(result, false));
        assertEquals("SDR · HEVC Main · 8-bit", StreamColor.modeLine(result, "HEVC", false));
    }

    @Test
    void off_is_always_SDR_and_on_skips_only_the_screen_check() {
        assertEquals(StreamColor.Reason.OFF_CHOSEN, StreamColor.request(StreamColor.OFF, true, true));
        assertEquals(StreamColor.Reason.HDR, StreamColor.request(StreamColor.ON, false, true));
        assertEquals(StreamColor.Reason.PHONE_DECODER, StreamColor.request(StreamColor.ON, false, false));
        assertTrue(StreamColor.wantsTenBitDecoder(StreamColor.ON, false));
        assertFalse(StreamColor.wantsTenBitDecoder(StreamColor.OFF, true));
    }

    @Test
    void unknown_or_missing_settings_count_as_auto() {
        assertEquals(StreamColor.AUTO, StreamColor.normalize(null));
        assertEquals(StreamColor.AUTO, StreamColor.normalize("true"));
        assertEquals(StreamColor.Reason.PHONE_SCREEN, StreamColor.request(null, false, true));
    }

    @Test
    void the_PC_decides_in_the_end() {
        // Asked for HDR, but the PC's graphics card sends 8-bit (the RX 580 has no 10-bit HEVC encoder).
        assertEquals(StreamColor.Reason.PC_ENCODER, StreamColor.result(StreamColor.Reason.HDR, false, null));
        // 10-bit, but Windows HDR is off on the PC: SDR picture.
        assertEquals(StreamColor.Reason.PC_DESKTOP_SDR, StreamColor.result(StreamColor.Reason.HDR, true, false));
        // 10-bit HDR: until the PC says otherwise, it counts as HDR.
        assertEquals(StreamColor.Reason.HDR, StreamColor.result(StreamColor.Reason.HDR, true, null));
        assertEquals(StreamColor.Reason.HDR, StreamColor.result(StreamColor.Reason.HDR, true, true));
        assertFalse(StreamColor.cleanSdr(StreamColor.Reason.HDR, true));
        assertEquals("HDR10 · HEVC Main10 · 10-bit", StreamColor.modeLine(StreamColor.Reason.HDR, "HEVC", true));
        assertEquals("HDR10 · AV1 10-bit · 10-bit", StreamColor.modeLine(StreamColor.Reason.HDR, "AV1", true));
        assertEquals("SDR · H.264 · 8-bit", StreamColor.modeLine(StreamColor.Reason.OFF_CHOSEN, "H.264", false));
    }
}
