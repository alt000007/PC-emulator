package com.pocketpc.core;

import com.google.zxing.BarcodeFormat;
import com.google.zxing.BinaryBitmap;
import com.google.zxing.DecodeHintType;
import com.google.zxing.LuminanceSource;
import com.google.zxing.RGBLuminanceSource;
import com.google.zxing.ReaderException;
import com.google.zxing.common.GlobalHistogramBinarizer;
import com.google.zxing.common.HybridBinarizer;
import com.google.zxing.qrcode.QRCodeReader;

import java.util.Collections;
import java.util.EnumMap;
import java.util.Map;

/**
 * Reads a QR code from a picture (a photo of the PC screen, or a screenshot): the fallback when the camera scanner
 * can't open. Pure Java (ZXing core), so it is tested off the phone.
 */
public final class QrImage {
    private QrImage() {
    }

    /** The QR code's text, or null when the picture has none or it can't be read. Pixels are ARGB, row by row. */
    public static String decode(int[] argb, int width, int height) {
        if (argb == null || width <= 0 || height <= 0 || argb.length < (long) width * height) {
            return null;
        }

        Map<DecodeHintType, Object> hints = new EnumMap<>(DecodeHintType.class);
        hints.put(DecodeHintType.POSSIBLE_FORMATS, Collections.singletonList(BarcodeFormat.QR_CODE));
        hints.put(DecodeHintType.TRY_HARDER, Boolean.TRUE);

        LuminanceSource source = new RGBLuminanceSource(width, height, argb);
        // Normal and inverted (dark mode), each with both of ZXing's ways of telling black from white.
        for (LuminanceSource s : new LuminanceSource[] {source, source.invert()}) {
            for (int way = 0; way < 2; way++) {
                BinaryBitmap bitmap = new BinaryBitmap(way == 0 ? new HybridBinarizer(s) : new GlobalHistogramBinarizer(s));
                try {
                    return new QRCodeReader().decode(bitmap, hints).getText();
                } catch (ReaderException e) {
                    // not found this way: try the next
                }
            }
        }
        return null;
    }
}
