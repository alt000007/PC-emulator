package com.pocketpc.core;

import static org.junit.jupiter.api.Assertions.assertEquals;
import static org.junit.jupiter.api.Assertions.assertFalse;
import static org.junit.jupiter.api.Assertions.assertTrue;

import java.util.ArrayList;
import java.util.List;

import org.junit.jupiter.api.Test;

/**
 * Where the stream picture goes in portrait and landscape (Fit, zoom, Fill, pan), and that a tap lands on the PC pixel
 * under the finger in every case.
 */
class StreamFitTest {
    /** A 1080 x 2400 phone (Redmi Note 14) and a 1920 x 1080 stream. */
    private static final int SHORT = 1080;
    private static final int LONG = 2400;
    private static final int PC_W = 1920;
    private static final int PC_H = 1080;
    private static final double ASPECT = 16.0 / 9.0;
    private static final int TOOLBAR = 121; // 44 dp at 2.75 px per dp

    @Test
    void portraitFitShowsTheWholePictureAtTheTopUnstretched() {
        StreamFit.Placement p = StreamFit.place(SHORT, LONG, ASPECT, StreamFit.Zoom.FIT, 0.5, 0.5, TOOLBAR);
        assertEquals(0, p.x);
        assertEquals(TOOLBAR, p.y, "just below the quick buttons");
        assertEquals(SHORT, p.width);
        assertEquals(608, p.height);
        assertEquals(ASPECT, (double) p.width / p.height, 0.01, "not stretched");
        assertFalse(p.canPan());
    }

    @Test
    void landscapeFitIsCentredWithBarsAtTheSides() {
        StreamFit.Placement p = StreamFit.place(LONG, SHORT, ASPECT, StreamFit.Zoom.FIT, 0.5, 0.5, TOOLBAR);
        assertEquals(240, p.x);
        assertEquals(0, p.y, "the toolbar inset is for tall screens only");
        assertEquals(1920, p.width);
        assertEquals(1080, p.height);
    }

    @Test
    void aTallPictureOnATallScreenIsNeverPushedOffTheBottom() {
        // A portrait stream (the PC set to 1080 x 2400): it fills the height, so no inset.
        StreamFit.Placement p = StreamFit.place(SHORT, LONG, 1080.0 / 2400.0, StreamFit.Zoom.FIT, 0.5, 0.5, TOOLBAR);
        assertEquals(0, p.y);
        assertEquals(LONG, p.height);
    }

    @Test
    void zoomAndFillCanBePannedWithoutGapsAtTheEdges() {
        StreamFit fit = new StreamFit();
        fit.setZoom(StreamFit.Zoom.ZOOM_200);
        StreamFit.Placement p = fit.place(LONG, SHORT, ASPECT, TOOLBAR);
        assertEquals(3840, p.width);
        assertEquals(2160, p.height);
        assertEquals(-720, p.x, "centred");
        assertEquals(-540, p.y);
        assertTrue(fit.canPan());

        assertTrue(fit.panBy(100, 0));
        assertEquals(-620, fit.place(LONG, SHORT, ASPECT, TOOLBAR).x, "the picture follows the finger");
        fit.panBy(100_000, 100_000);
        p = fit.place(LONG, SHORT, ASPECT, TOOLBAR);
        assertEquals(0, p.x, "the left edge, no gap");
        assertEquals(0, p.y);
        fit.panBy(-100_000, -100_000);
        p = fit.place(LONG, SHORT, ASPECT, TOOLBAR);
        assertEquals(LONG - p.width, p.x, "the right edge, no gap");
        assertEquals(SHORT - p.height, p.y);
        assertFalse(fit.panBy(-5, -5), "nothing more to show");

        fit.setZoom(StreamFit.Zoom.FILL);
        p = fit.place(SHORT, LONG, ASPECT, TOOLBAR);
        assertEquals(LONG, p.height, "Fill covers the whole upright screen");
        assertEquals(0, p.y);
        assertTrue(p.width > SHORT);
        assertEquals(-(p.width - SHORT) / 2, p.x, 1);

        fit.setZoom(StreamFit.Zoom.FIT);
        assertFalse(fit.place(SHORT, LONG, ASPECT, TOOLBAR).canPan());
        assertFalse(fit.canPan());
        assertFalse(fit.panBy(50, 50), "Fit shows everything: nothing to pan");
    }

    @Test
    void zoom150InPortraitPansSidewaysOnly() {
        StreamFit fit = new StreamFit();
        fit.setZoom(StreamFit.Zoom.ZOOM_150);
        StreamFit.Placement p = fit.place(SHORT, LONG, ASPECT, TOOLBAR);
        assertEquals(1620, p.width);
        assertEquals(911, p.height, 1);
        assertEquals(TOOLBAR, p.y, "still at the top");
        assertTrue(p.canPan());
        fit.panBy(0, 500);
        assertEquals(TOOLBAR, fit.place(SHORT, LONG, ASPECT, TOOLBAR).y, "no vertical pan when it fits");
    }

    @Test
    void zoomNamesAreStable() {
        for (StreamFit.Zoom z : StreamFit.Zoom.values()) {
            assertEquals(z, StreamFit.Zoom.parse(z.value()));
        }
        assertEquals(StreamFit.Zoom.FIT, StreamFit.Zoom.parse("huge"));
        assertEquals(StreamFit.Zoom.FIT, StreamFit.Zoom.parse(null));
    }

    // ---- Taps land where they should ----

    private static final int[][] PC_POINTS = {
        {0, 0}, {1919, 0}, {0, 1079}, {1919, 1079}, {960, 540}, {1440, 270}, {37, 1001}, {1234, 567},
    };

    /** Taps the screen where a PC point shows, in direct mode, and returns the PC pixel the click went to. */
    private static int[] tapLandsAt(StreamFit.Placement p, int pcX, int pcY) {
        // The screen pixel that shows this PC pixel's middle.
        int sx = (int) Math.floor(p.screenX((pcX + 0.5) / PC_W));
        int sy = (int) Math.floor(p.screenY((pcY + 0.5) / PC_H));
        List<int[]> positions = new ArrayList<>();
        StreamTouch touch = new StreamTouch(new StreamTouch.Output() {
            @Override
            public void moveTo(int x, int y, int width, int height) {
                // What the PC does with Moonlight's absolute position: scale to its own screen.
                positions.add(new int[] {(int) ((long) x * PC_W / width), (int) ((long) y * PC_H / height)});
            }

            @Override
            public void move(int dx, int dy) {
            }

            @Override
            public void button(ClickMode.Button button, boolean down) {
            }

            @Override
            public void scroll(int amount) {
            }
        }, new ClickMode(ClickMode.Style.ONE_SHOT), false);
        // The stream screen passes touches relative to the picture, and the picture's size as shown.
        touch.setViewSize(p.width, p.height);
        touch.down(1000, 0, sx - p.x, sy - p.y);
        touch.up(1050, 0, sx - p.x, sy - p.y);
        touch.reset();
        assertEquals(1, positions.size());
        return positions.get(0);
    }

    private static void assertTapsLand(StreamFit.Placement p, String what) {
        // One screen pixel covers this many PC pixels (more when the picture is small on the phone).
        int tolerance = (int) Math.ceil((double) PC_W / p.width);
        for (int[] pc : PC_POINTS) {
            int[] got = tapLandsAt(p, pc[0], pc[1]);
            assertEquals(pc[0], got[0], tolerance, what + ": x of " + pc[0] + "," + pc[1]);
            assertEquals(pc[1], got[1], tolerance, what + ": y of " + pc[0] + "," + pc[1]);
        }
    }

    @Test
    void tapsLandOnTheRightPcPixelInPortraitAndLandscape() {
        for (StreamFit.Zoom zoom : StreamFit.Zoom.values()) {
            for (double pan : new double[] {0, 0.5, 1}) {
                StreamFit.Placement upright = StreamFit.place(SHORT, LONG, ASPECT, zoom, pan, pan, TOOLBAR);
                StreamFit.Placement sideways = StreamFit.place(LONG, SHORT, ASPECT, zoom, pan, pan, TOOLBAR);
                for (int[] pc : PC_POINTS) {
                    // Only points that are on the screen can be tapped.
                    if (onScreen(upright, pc)) {
                        int[] got = tapLandsAt(upright, pc[0], pc[1]);
                        int tol = (int) Math.ceil((double) PC_W / upright.width);
                        assertEquals(pc[0], got[0], tol, "portrait " + zoom + " pan " + pan);
                        assertEquals(pc[1], got[1], tol, "portrait " + zoom + " pan " + pan);
                    }
                    if (onScreen(sideways, pc)) {
                        int[] got = tapLandsAt(sideways, pc[0], pc[1]);
                        int tol = (int) Math.ceil((double) PC_W / sideways.width);
                        assertEquals(pc[0], got[0], tol, "landscape " + zoom + " pan " + pan);
                        assertEquals(pc[1], got[1], tol, "landscape " + zoom + " pan " + pan);
                    }
                }
            }
        }
        // At Fit every point of the PC's screen can be tapped, in both orientations.
        assertTapsLand(StreamFit.place(SHORT, LONG, ASPECT, StreamFit.Zoom.FIT, 0.5, 0.5, TOOLBAR), "portrait fit");
        assertTapsLand(StreamFit.place(LONG, SHORT, ASPECT, StreamFit.Zoom.FIT, 0.5, 0.5, TOOLBAR), "landscape fit");
    }

    @Test
    void theMiddleOfTheScreenIsTheMiddleOfThePcWhenZoomedAndCentred() {
        StreamFit.Placement p = StreamFit.place(LONG, SHORT, ASPECT, StreamFit.Zoom.ZOOM_200, 0.5, 0.5, TOOLBAR);
        assertEquals(0.5, p.pictureX(LONG / 2.0), 0.001);
        assertEquals(0.5, p.pictureY(SHORT / 2.0), 0.001);
        StreamFit.Placement upright = StreamFit.place(SHORT, LONG, ASPECT, StreamFit.Zoom.FIT, 0.5, 0.5, TOOLBAR);
        assertTrue(upright.pictureY(LONG - 10) > 1, "below the picture is the black bar");
    }

    private static boolean onScreen(StreamFit.Placement p, int[] pc) {
        double sx = p.screenX((pc[0] + 0.5) / PC_W);
        double sy = p.screenY((pc[1] + 0.5) / PC_H);
        return sx >= 0 && sy >= 0 && sx < p.screenWidth && sy < p.screenHeight;
    }
}
