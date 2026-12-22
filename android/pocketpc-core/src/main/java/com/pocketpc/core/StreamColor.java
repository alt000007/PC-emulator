package com.pocketpc.core;

/**
 * HDR or SDR for a stream: the "HDR" stream setting against what this phone's screen and video decoder can show,
 * then what the PC really sent. Plain Java, so it's tested without a phone (see README, "HDR streaming").
 * <ul>
 * <li><b>Auto</b> (the default): HDR only when the phone's screen shows HDR10 and its decoder plays 10-bit video, and
 * then only if the PC sends 10-bit HDR. Otherwise SDR, with the reason.</li>
 * <li><b>On</b>: asks for HDR even when the screen doesn't report HDR10 (some phones under-report it); still needs a
 * 10-bit decoder. On a screen without HDR the picture looks wrong, so Auto is better for almost everyone.</li>
 * <li><b>Off</b>: always SDR.</li>
 * </ul>
 * <b>Clean SDR</b> ({@link #PREF_CLEAN_SDR}, on by default): while a stream is SDR, PocketPC on the PC switches Windows
 * HDR off and back on afterwards, because an HDR desktop sent as SDR looks washed out (grey blacks, flat colours).
 */
public final class StreamColor {
    /** The stream setting: {@link #AUTO}, {@link #ON} or {@link #OFF}. */
    public static final String PREF_MODE = "pocketpc_hdr_mode";
    /** Switch Windows HDR off on the PC while the stream is SDR (default on). */
    public static final String PREF_CLEAN_SDR = "pocketpc_clean_sdr";
    public static final String AUTO = "auto";
    public static final String ON = "on";
    public static final String OFF = "off";

    /** Whether the stream is HDR, or why not. */
    public enum Reason {
        /** HDR10. */
        HDR,
        /** The HDR setting is Off. */
        OFF_CHOSEN,
        /** This phone's screen doesn't show HDR10 (the Redmi Note 14 4G's doesn't). */
        PHONE_SCREEN,
        /** This phone's video decoder can't play 10-bit HEVC or AV1. */
        PHONE_DECODER,
        /** The PC didn't send 10-bit video: its graphics card can't encode it, or Sunshine has it off. */
        PC_ENCODER,
        /** The PC sends 10-bit video but its desktop isn't in HDR (Windows HDR is off on the streamed screen). */
        PC_DESKTOP_SDR,
    }

    private StreamColor() {
    }

    /** A stored setting, or Auto for anything unknown. */
    public static String normalize(String mode) {
        return ON.equals(mode) || OFF.equals(mode) ? mode : AUTO;
    }

    /**
     * Before the stream: whether to ask the PC for HDR ({@link Reason#HDR}) or why not.
     *
     * @param screenHdr10   the phone's screen reports HDR10
     * @param decoderMain10 the phone's decoder plays HEVC Main10 or AV1 10-bit
     */
    public static Reason request(String mode, boolean screenHdr10, boolean decoderMain10) {
        mode = normalize(mode);
        if (OFF.equals(mode)) {
            return Reason.OFF_CHOSEN;
        }
        if (!screenHdr10 && !ON.equals(mode)) {
            return Reason.PHONE_SCREEN;
        }
        if (!decoderMain10) {
            return Reason.PHONE_DECODER;
        }
        return Reason.HDR;
    }

    /** Whether the decoder should be picked for 10-bit HDR (before it's known whether it can). */
    public static boolean wantsTenBitDecoder(String mode, boolean screenHdr10) {
        mode = normalize(mode);
        return ON.equals(mode) || (AUTO.equals(mode) && screenHdr10);
    }

    /**
     * Once the stream runs: what it really is.
     *
     * @param requested what {@link #request} said
     * @param tenBit    the video the PC sends is 10-bit
     * @param pcHdr     the PC says its picture is HDR (null: it hasn't said yet)
     */
    public static Reason result(Reason requested, boolean tenBit, Boolean pcHdr) {
        if (requested != Reason.HDR) {
            return requested;
        }
        if (!tenBit) {
            return Reason.PC_ENCODER;
        }
        if (Boolean.FALSE.equals(pcHdr)) {
            return Reason.PC_DESKTOP_SDR;
        }
        return Reason.HDR;
    }

    /** Whether to ask the PC to switch Windows HDR off for this stream. */
    public static boolean cleanSdr(Reason result, boolean cleanSdrSetting) {
        return cleanSdrSetting && result != Reason.HDR;
    }

    /** The codec as shown: "H.264", "HEVC Main", "HEVC Main10", "AV1", "AV1 10-bit"; null codec: "video". */
    public static String codecName(String codec, boolean tenBit) {
        if (codec == null) {
            return "video";
        }
        switch (codec) {
            case "HEVC":
                return tenBit ? "HEVC Main10" : "HEVC Main";
            case "AV1":
                return tenBit ? "AV1 10-bit" : "AV1";
            default:
                return codec;
        }
    }

    /** The mode line of the stream overlay: "HDR10 · HEVC Main10 · 10-bit" or "SDR · HEVC Main · 8-bit". */
    public static String modeLine(Reason result, String codec, boolean tenBit) {
        return (result == Reason.HDR ? "HDR10" : "SDR") + " · " + codecName(codec, tenBit) + " · " + (tenBit ? "10-bit" : "8-bit");
    }
}
