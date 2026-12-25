package com.pocketpc.core;

import static org.junit.jupiter.api.Assertions.assertEquals;
import static org.junit.jupiter.api.Assertions.assertFalse;
import static org.junit.jupiter.api.Assertions.assertTrue;

import java.util.Random;

import org.junit.jupiter.api.Test;

/** Pinching the stream: told apart from scrolling, zooms around the fingers, and a tap still hits the right place. */
class PinchZoomTest {
    private static final int W = 2400;
    private static final int H = 1080;
    private static final double ASPECT = 16.0 / 9;

    private final StreamFit fit = new StreamFit();
    private int started;
    private final PinchZoom pinch = new PinchZoom(new PinchZoom.Output() {
        @Override
        public void pinchStarted() {
            started++;
        }

        @Override
        public void pinch(double factor, double x, double y, double dx, double dy) {
            fit.zoomBy(factor, x, y, dx, dy, ASPECT, 0);
            fit.place(W, H, ASPECT, 0);
        }
    }, 2f);

    private void fingers(float ax, float ay, float bx, float by) {
        pinch.move(0, ax, ay);
        pinch.move(1, bx, by);
        pinch.moved();
    }

    @Test
    void spreadingTwoFingersZoomsAroundThePointBetweenThem() {
        StreamFit.Placement before = fit.place(W, H, ASPECT, 0);
        double px = before.pictureX(1300);
        double py = before.pictureY(600);
        pinch.down(0, 1250, 600);
        pinch.down(1, 1350, 600);
        for (int i = 1; i <= 100; i++) {
            fingers(1250 - i * 2, 600, 1350 + i * 2, 600);
        }
        assertEquals(1, started);
        assertTrue(pinch.isActive());
        assertTrue(fit.factor() > 2 && fit.factor() <= StreamFit.MAX_FACTOR);
        StreamFit.Placement after = fit.place(W, H, ASPECT, 0);
        assertEquals(px, after.pictureX(1300), 0.01, "the point under the fingers stayed");
        assertEquals(py, after.pictureY(600), 0.01);
        assertFalse(fit.isFit());
        pinch.up(0);
        assertTrue(pinch.isActive(), "until both are up");
        pinch.up(1);
        assertFalse(pinch.isActive());
    }

    @Test
    void twoFingersMovingTogetherScrollAndDontZoom() {
        fit.place(W, H, ASPECT, 0);
        pinch.down(0, 1000, 800);
        pinch.down(1, 1200, 800);
        for (int i = 1; i <= 60; i++) {
            fingers(1000 - i * 0.5f, 800 - i * 8, 1200 + i * 0.5f, 800 - i * 8);
        }
        assertFalse(pinch.isActive());
        assertTrue(fit.isFit());
    }

    @Test
    void threeFingersAreNotAPinch() {
        pinch.down(0, 1000, 500);
        pinch.down(1, 1100, 500);
        pinch.down(2, 1200, 500);
        pinch.up(2);
        fingers(700, 500, 1500, 500);
        assertFalse(pinch.isActive());
    }

    @Test
    void whateverTheZoomATapLandsOnThePixelUnderTheFinger() {
        Random random = new Random(7);
        for (int i = 0; i < 2000; i++) {
            fit.setZoom(StreamFit.Zoom.FIT);
            fit.place(W, H, ASPECT, 0);
            for (int n = 0; n < 3; n++) {
                fit.zoomBy(0.6 + random.nextDouble() * 2, random.nextInt(W), random.nextInt(H),
                        random.nextInt(200) - 100, random.nextInt(200) - 100, ASPECT, 0);
                StreamFit.Placement p = fit.place(W, H, ASPECT, 0);
                assertTrue(p.width >= p.screenWidth ? p.x <= 0 && p.x + p.width >= W : p.x >= 0, "no gap at the side: " + p);
                assertTrue(p.height >= p.screenHeight ? p.y <= 0 && p.y + p.height >= H : p.y >= 0, "no gap above or below: " + p);
                // What the app does with a touch: view coordinates, sent with the view's size.
                double picX = random.nextDouble();
                double picY = random.nextDouble();
                int viewX = (int) Math.round(p.screenX(picX)) - p.x;
                int viewY = (int) Math.round(p.screenY(picY)) - p.y;
                assertEquals(picX * 1920, viewX * 1920.0 / p.width, 1.0);
                assertEquals(picY * 1080, viewY * 1080.0 / p.height, 1.0);
            }
        }
    }

    @Test
    void pinchingInGoesBackToFitAndTheMenuZoomTakesOver() {
        fit.setZoom(StreamFit.Zoom.ZOOM_200);
        fit.place(W, H, ASPECT, 0);
        assertEquals(2, fit.factor(), 0.001);
        fit.zoomBy(0.52, 1200, 500, 0, 0, ASPECT, 0);
        fit.place(W, H, ASPECT, 0);
        assertEquals(1.04, fit.factor(), 0.001);
        assertTrue(fit.settle());
        assertTrue(fit.isFit());
        fit.setZoom(StreamFit.Zoom.FILL);
        fit.place(W, H, ASPECT, 0);
        assertEquals(1.25, fit.factor(), 0.01);
        assertFalse(fit.settle());
        fit.zoomBy(100, 0, 0, 0, 0, ASPECT, 0);
        assertEquals(StreamFit.MAX_FACTOR, fit.factor());
    }
}
