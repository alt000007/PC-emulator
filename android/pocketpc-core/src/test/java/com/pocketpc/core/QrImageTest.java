package com.pocketpc.core;

import static org.junit.jupiter.api.Assertions.assertEquals;
import static org.junit.jupiter.api.Assertions.assertNull;

import com.google.zxing.BarcodeFormat;
import com.google.zxing.WriterException;
import com.google.zxing.common.BitMatrix;
import com.google.zxing.qrcode.QRCodeWriter;

import java.util.Arrays;

import org.junit.jupiter.api.Test;

class QrImageTest {
    private static final String LINK = "pocketpc://pair?v=1&id=0123456789abcdef&n=DESKTOP&h=192.168.1.20&p=47990&fp="
            + "a".repeat(64) + "&c=7K3MQ9XRT2HB";

    /** A "screenshot": grey background with the QR code somewhere in it. */
    private static int[] screenshot(int width, int height, boolean darkMode) throws WriterException {
        BitMatrix qr = new QRCodeWriter().encode(LINK, BarcodeFormat.QR_CODE, 300, 300);
        int[] pixels = new int[width * height];
        Arrays.fill(pixels, 0xFF808080);
        for (int y = 0; y < qr.getHeight(); y++) {
            for (int x = 0; x < qr.getWidth(); x++) {
                boolean black = qr.get(x, y) != darkMode;
                pixels[(y + 150) * width + x + 400] = black ? 0xFF000000 : 0xFFFFFFFF;
            }
        }
        return pixels;
    }

    @Test
    void readsThePairingLinkFromAScreenshot() throws WriterException {
        assertEquals(LINK, QrImage.decode(screenshot(1000, 600, false), 1000, 600));
    }

    @Test
    void readsAnInvertedCode() throws WriterException {
        assertEquals(LINK, QrImage.decode(screenshot(1000, 600, true), 1000, 600));
    }

    @Test
    void aPictureWithoutACodeIsNull() {
        int[] grey = new int[200 * 100];
        Arrays.fill(grey, 0xFF808080);
        assertNull(QrImage.decode(grey, 200, 100));
        assertNull(QrImage.decode(null, 10, 10));
        assertNull(QrImage.decode(new int[5], 10, 10));
    }
}
