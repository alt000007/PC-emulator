package com.pocketpc.app;

import android.content.Context;
import android.view.View;
import android.view.ViewGroup;

/** Buttons of the same size in as many columns as fit. */
final class ButtonGrid extends ViewGroup {
    private final int minColumn;
    private final int gap;
    private int columns = 1;
    private int cellWidth;
    private int cellHeight;

    ButtonGrid(Context context, int minColumnPx, int gapPx) {
        super(context);
        minColumn = Math.max(1, minColumnPx);
        gap = gapPx;
    }

    @Override
    protected void onMeasure(int widthMeasureSpec, int heightMeasureSpec) {
        int width = MeasureSpec.getSize(widthMeasureSpec);
        columns = Math.max(1, (width + gap) / (minColumn + gap));
        cellWidth = Math.max(1, (width - gap * (columns - 1)) / columns);
        cellHeight = 0;
        int shown = 0;
        for (int i = 0; i < getChildCount(); i++) {
            View child = getChildAt(i);
            if (child.getVisibility() != GONE) {
                shown++;
                child.measure(MeasureSpec.makeMeasureSpec(cellWidth, MeasureSpec.EXACTLY), MeasureSpec.makeMeasureSpec(0, MeasureSpec.UNSPECIFIED));
                cellHeight = Math.max(cellHeight, child.getMeasuredHeight());
            }
        }
        for (int i = 0; i < getChildCount(); i++) {
            View child = getChildAt(i);
            if (child.getVisibility() != GONE) {
                child.measure(MeasureSpec.makeMeasureSpec(cellWidth, MeasureSpec.EXACTLY), MeasureSpec.makeMeasureSpec(cellHeight, MeasureSpec.EXACTLY));
            }
        }
        int rows = (shown + columns - 1) / columns;
        setMeasuredDimension(width, rows == 0 ? 0 : rows * cellHeight + (rows - 1) * gap);
    }

    @Override
    protected void onLayout(boolean changed, int l, int t, int r, int b) {
        int at = 0;
        for (int i = 0; i < getChildCount(); i++) {
            View child = getChildAt(i);
            if (child.getVisibility() != GONE) {
                int x = (at % columns) * (cellWidth + gap);
                int y = (at / columns) * (cellHeight + gap);
                child.layout(x, y, x + cellWidth, y + cellHeight);
                at++;
            }
        }
    }
}
