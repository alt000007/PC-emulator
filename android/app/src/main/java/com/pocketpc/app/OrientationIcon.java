package com.pocketpc.app;

import android.graphics.Canvas;
import android.graphics.ColorFilter;
import android.graphics.Paint;
import android.graphics.Path;
import android.graphics.PixelFormat;
import android.graphics.RectF;
import android.graphics.drawable.Drawable;

import com.pocketpc.core.StreamOrientation;

/**
 * The Orientation button's icon (see README, "Orientation button"): a phone lying down (Landscape, locked), standing
 * up (Portrait, locked), or standing up with a turning arrow around it (Auto). Drawn, not a font glyph, so it looks
 * the same on every phone.
 */
final class OrientationIcon extends Drawable {
    private final Paint paint = new Paint(Paint.ANTI_ALIAS_FLAG);
    private final float size;
    /** One unit of the 18 × 18 drawing grid, in pixels. */
    private final float density;
    private StreamOrientation.Mode mode = StreamOrientation.Mode.AUTO;

    /** @param sizePx the icon's width and height (the button's text line height, so every pill is as tall) */
    OrientationIcon(float sizePx) {
        this.size = Math.max(1, sizePx);
        this.density = size / 18f;
        paint.setColor(0xFFFFFFFF);
        paint.setStyle(Paint.Style.STROKE);
        paint.setStrokeWidth(1.8f * density);
        paint.setStrokeCap(Paint.Cap.ROUND);
        paint.setStrokeJoin(Paint.Join.ROUND);
    }

    void setMode(StreamOrientation.Mode value) {
        mode = value;
        invalidateSelf();
    }

    void setColor(int color) {
        paint.setColor(color);
        invalidateSelf();
    }

    @Override
    public void draw(Canvas canvas) {
        float left = getBounds().left;
        float top = getBounds().top;
        float cx = left + size / 2;
        float cy = top + size / 2;
        float corner = 1.6f * density;
        paint.setStyle(Paint.Style.STROKE);
        switch (mode) {
            case LANDSCAPE:
                canvas.drawRoundRect(new RectF(cx - 8 * density, cy - 4.5f * density, cx + 8 * density, cy + 4.5f * density),
                        corner, corner, paint);
                canvas.drawLine(cx + 5.5f * density, cy - 2 * density, cx + 5.5f * density, cy + 2 * density, paint);
                break;
            case PORTRAIT:
                canvas.drawRoundRect(new RectF(cx - 4.5f * density, cy - 8 * density, cx + 4.5f * density, cy + 8 * density),
                        corner, corner, paint);
                canvas.drawLine(cx - 2 * density, cy + 5.5f * density, cx + 2 * density, cy + 5.5f * density, paint);
                break;
            default: {
                // A small phone with an arrow turning around it.
                canvas.drawRoundRect(new RectF(cx - 3 * density, cy - 5 * density, cx + 3 * density, cy + 5 * density),
                        corner, corner, paint);
                RectF ring = new RectF(cx - 8 * density, cy - 8 * density, cx + 8 * density, cy + 8 * density);
                canvas.drawArc(ring, 200, 110, false, paint);
                canvas.drawArc(ring, 20, 110, false, paint);
                arrowHead(canvas, ring, 310);
                arrowHead(canvas, ring, 130);
                break;
            }
        }
    }

    /** A small filled arrowhead at the end of an arc (at {@code angle} degrees, pointing clockwise). */
    private void arrowHead(Canvas canvas, RectF ring, float angle) {
        double a = Math.toRadians(angle);
        float r = ring.width() / 2;
        float x = (float) (ring.centerX() + r * Math.cos(a));
        float y = (float) (ring.centerY() + r * Math.sin(a));
        // Clockwise tangent.
        float tx = (float) -Math.sin(a);
        float ty = (float) Math.cos(a);
        float nx = (float) Math.cos(a);
        float ny = (float) Math.sin(a);
        float len = 3.2f * density;
        Path head = new Path();
        head.moveTo(x + tx * len, y + ty * len);
        head.lineTo(x + nx * len * 0.8f, y + ny * len * 0.8f);
        head.lineTo(x - nx * len * 0.8f, y - ny * len * 0.8f);
        head.close();
        paint.setStyle(Paint.Style.FILL);
        canvas.drawPath(head, paint);
        paint.setStyle(Paint.Style.STROKE);
    }

    @Override
    public int getIntrinsicWidth() {
        return (int) size;
    }

    @Override
    public int getIntrinsicHeight() {
        return (int) size;
    }

    @Override
    public void setAlpha(int alpha) {
        paint.setAlpha(alpha);
        invalidateSelf();
    }

    @Override
    public void setColorFilter(ColorFilter colorFilter) {
        paint.setColorFilter(colorFilter);
        invalidateSelf();
    }

    @Override
    public int getOpacity() {
        return PixelFormat.TRANSLUCENT;
    }
}
