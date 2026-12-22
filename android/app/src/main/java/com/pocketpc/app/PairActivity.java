package com.pocketpc.app;

import android.Manifest;
import android.app.Activity;
import android.app.AlertDialog;
import android.app.Service;
import android.content.ActivityNotFoundException;
import android.content.ComponentName;
import android.content.Intent;
import android.content.ServiceConnection;
import android.content.pm.PackageManager;
import android.graphics.Bitmap;
import android.graphics.BitmapFactory;
import android.net.Uri;
import android.os.Bundle;
import android.os.IBinder;
import android.view.View;
import android.widget.Button;
import android.widget.EditText;
import android.widget.TextView;
import android.widget.Toast;

import com.google.zxing.client.android.Intents;
import com.journeyapps.barcodescanner.CaptureActivity;
import com.limelight.AppView;
import com.limelight.LimeLog;
import com.limelight.R;
import com.limelight.computers.ComputerManagerService;
import com.limelight.nvstream.http.ComputerDetails;
import com.limelight.preferences.AddComputerManually;
import com.limelight.utils.UiHelper;
import com.pocketpc.core.CompanionClient;
import com.pocketpc.core.PairingCode;
import com.pocketpc.core.PairedPc;
import com.pocketpc.core.PairingSafety;
import com.pocketpc.core.PairingUri;
import com.pocketpc.core.QrImage;

import java.io.IOException;
import java.io.InputStream;
import java.util.concurrent.CountDownLatch;
import java.util.concurrent.ExecutorService;
import java.util.concurrent.Executors;

/**
 * "Pair with your PC": scan the QR code shown by the PC companion, read it from a photo or screenshot, or type its
 * address and code. Also opens for pocketpc://pair links, e.g. when the phone's own camera app scans the QR code.
 *
 * The camera scanner is ZXing's embedded CaptureActivity, started directly (not through IntentIntegrator, which also
 * references AndroidX fragments). PocketPC asks for the camera permission itself first, and anything that stops the
 * scanner (no permission, no camera, the scanner failing to open) is shown here with the two other ways to pair.
 */
public class PairActivity extends Activity {
    private static final int REQUEST_SCAN = 0x5051;
    private static final int REQUEST_PHOTO = 0x5052;
    private static final int REQUEST_CAMERA_PERMISSION = 0x5053;

    /** Pictures are scaled down to this many pixels on their long side before decoding (a QR on a PC screen stays sharp). */
    private static final int MAX_PHOTO_SIDE = 2400;

    private final ExecutorService worker = Executors.newSingleThreadExecutor();
    private static final int REQUEST_PASSKEY = 7301;
    /** The pairing thread waits on this while the passkey is set up. */
    private volatile CountDownLatch passkeyDone;
    private volatile boolean passkeyOk;
    private final CountDownLatch serviceReady = new CountDownLatch(1);
    private ComputerManagerService.ComputerManagerBinder managerBinder;
    private boolean busy;

    private Button scanButton;
    private Button photoButton;
    private Button pairButton;
    private EditText hostText;
    private EditText codeText;
    private View progressRow;
    private TextView progressText;
    private TextView resultText;

    private final ServiceConnection serviceConnection = new ServiceConnection() {
        @Override
        public void onServiceConnected(ComponentName name, IBinder binder) {
            managerBinder = (ComputerManagerService.ComputerManagerBinder) binder;
            serviceReady.countDown();
        }

        @Override
        public void onServiceDisconnected(ComponentName name) {
            managerBinder = null;
        }
    };

    @Override
    protected void onCreate(Bundle savedInstanceState) {
        super.onCreate(savedInstanceState);
        UiHelper.setLocale(this);
        setContentView(R.layout.activity_pocketpc_pair);
        UiHelper.notifyNewRootView(this);

        scanButton = findViewById(R.id.pocketpcScanButton);
        photoButton = findViewById(R.id.pocketpcPhotoButton);
        pairButton = findViewById(R.id.pocketpcPairButton);
        hostText = findViewById(R.id.pocketpcHost);
        codeText = findViewById(R.id.pocketpcCode);
        progressRow = findViewById(R.id.pocketpcProgressRow);
        progressText = findViewById(R.id.pocketpcProgressText);
        resultText = findViewById(R.id.pocketpcResult);

        scanButton.setOnClickListener(v -> startScan());
        photoButton.setOnClickListener(v -> pickPhoto());
        pairButton.setOnClickListener(v -> pairWithTypedCode());
        findViewById(R.id.pocketpcClassicAdd).setOnClickListener(v ->
                startActivity(new Intent(this, AddComputerManually.class)));

        bindService(new Intent(this, ComputerManagerService.class), serviceConnection, Service.BIND_AUTO_CREATE);

        handleLink(getIntent());
    }

    @Override
    protected void onNewIntent(Intent intent) {
        super.onNewIntent(intent);
        handleLink(intent);
    }

    @Override
    protected void onDestroy() {
        super.onDestroy();
        CountDownLatch waiting = passkeyDone;
        if (waiting != null) {
            waiting.countDown(); // the pairing thread stops waiting: no passkey
        }
        worker.shutdownNow();
        unbindService(serviceConnection);
    }

    @Override
    protected void onActivityResult(int requestCode, int resultCode, Intent data) {
        if (requestCode == REQUEST_PASSKEY) {
            passkeyOk = resultCode == RESULT_OK;
            CountDownLatch waiting = passkeyDone;
            if (waiting != null) {
                waiting.countDown();
            }
        } else if (requestCode == REQUEST_SCAN) {
            onScanResult(resultCode, data);
        } else if (requestCode == REQUEST_PHOTO) {
            if (resultCode == RESULT_OK && data != null && data.getData() != null) {
                readPhoto(data.getData());
            }
        } else {
            super.onActivityResult(requestCode, resultCode, data);
        }
    }

    @Override
    public void onRequestPermissionsResult(int requestCode, String[] permissions, int[] grantResults) {
        if (requestCode != REQUEST_CAMERA_PERMISSION) {
            super.onRequestPermissionsResult(requestCode, permissions, grantResults);
            return;
        }
        if (grantResults.length > 0 && grantResults[0] == PackageManager.PERMISSION_GRANTED) {
            openScanner();
        } else {
            showResult(getString(R.string.pocketpc_camera_denied), true);
        }
    }

    // ---- Camera ----

    private void startScan() {
        resultText.setVisibility(View.GONE);
        if (!getPackageManager().hasSystemFeature(PackageManager.FEATURE_CAMERA_ANY)) {
            showResult(getString(R.string.pocketpc_no_camera), true);
            return;
        }
        if (checkSelfPermission(Manifest.permission.CAMERA) != PackageManager.PERMISSION_GRANTED) {
            requestPermissions(new String[] {Manifest.permission.CAMERA}, REQUEST_CAMERA_PERMISSION);
            return;
        }
        openScanner();
    }

    private void openScanner() {
        try {
            // The scanner needs AndroidX core at run time; its library doesn't declare it (the cause of the old
            // crash). Check before opening it, so a broken build says so here instead of closing the app.
            Class.forName("androidx.core.content.ContextCompat");

            Intent intent = new Intent(this, CaptureActivity.class);
            intent.setAction(Intents.Scan.ACTION);
            intent.putExtra(Intents.Scan.FORMATS, "QR_CODE");
            intent.putExtra(Intents.Scan.PROMPT_MESSAGE, getString(R.string.pocketpc_scan_prompt));
            intent.putExtra(Intents.Scan.BEEP_ENABLED, false);
            intent.putExtra(Intents.Scan.ORIENTATION_LOCKED, false);
            startActivityForResult(intent, REQUEST_SCAN);
        } catch (ClassNotFoundException | RuntimeException | LinkageError e) {
            LimeLog.warning("PocketPC: the QR scanner couldn't open: " + e);
            showResult(getString(R.string.pocketpc_scanner_failed, e.getClass().getSimpleName()), true);
        }
    }

    private void onScanResult(int resultCode, Intent data) {
        if (data != null && data.getBooleanExtra(Intents.Scan.MISSING_CAMERA_PERMISSION, false)) {
            showResult(getString(R.string.pocketpc_camera_denied), true);
            return;
        }
        String text = resultCode == RESULT_OK && data != null ? data.getStringExtra(Intents.Scan.RESULT) : null;
        if (text == null) {
            return; // cancelled
        }

        PairingUri uri = PairingUri.parse(text.trim());
        if (uri == null) {
            showResult(getString(R.string.pocketpc_not_a_pairing_qr), true);
            return;
        }
        // The user just scanned the QR on their own PC screen: no extra confirmation needed.
        startFlow(flow -> flow.runWithQr(uri));
    }

    // ---- Photo or screenshot ----

    private void pickPhoto() {
        resultText.setVisibility(View.GONE);
        Intent intent = new Intent(Intent.ACTION_GET_CONTENT);
        intent.setType("image/*");
        intent.addCategory(Intent.CATEGORY_OPENABLE);
        try {
            startActivityForResult(Intent.createChooser(intent, getString(R.string.pocketpc_scan_photo)), REQUEST_PHOTO);
        } catch (ActivityNotFoundException e) {
            showResult(getString(R.string.pocketpc_no_picker), true);
        }
    }

    private void readPhoto(Uri picture) {
        if (busy) {
            return;
        }
        setBusy(true, getString(R.string.pocketpc_photo_reading));
        worker.execute(() -> {
            String text;
            boolean unreadable = false;
            try {
                text = decodePicture(picture);
            } catch (IOException | SecurityException | OutOfMemoryError e) {
                LimeLog.warning("PocketPC: couldn't read the picture: " + e);
                text = null;
                unreadable = true;
            }

            final String found = text;
            final boolean failed = unreadable;
            runOnUiThread(() -> {
                setBusy(false, null);
                if (failed) {
                    showResult(getString(R.string.pocketpc_photo_unreadable), true);
                    return;
                }
                if (found == null) {
                    showResult(getString(R.string.pocketpc_photo_no_qr), true);
                    return;
                }
                PairingUri uri = PairingUri.parse(found.trim());
                if (uri == null) {
                    showResult(getString(R.string.pocketpc_not_a_pairing_qr), true);
                    return;
                }
                // A picture can come from anywhere (a chat, a download), so ask first, like a link.
                confirmAndPair(uri);
            });
        });
    }

    /** The QR code's text in a picture, or null when there is none. Throws when it isn't a picture PocketPC can open. */
    private String decodePicture(Uri picture) throws IOException {
        BitmapFactory.Options bounds = new BitmapFactory.Options();
        bounds.inJustDecodeBounds = true;
        try (InputStream in = open(picture)) {
            BitmapFactory.decodeStream(in, null, bounds);
        }
        if (bounds.outWidth <= 0 || bounds.outHeight <= 0) {
            throw new IOException("not a picture");
        }

        BitmapFactory.Options options = new BitmapFactory.Options();
        options.inSampleSize = 1;
        while (Math.max(bounds.outWidth, bounds.outHeight) / options.inSampleSize > MAX_PHOTO_SIDE) {
            options.inSampleSize *= 2;
        }
        Bitmap bitmap;
        try (InputStream in = open(picture)) {
            bitmap = BitmapFactory.decodeStream(in, null, options);
        }
        if (bitmap == null) {
            throw new IOException("not a picture");
        }

        int width = bitmap.getWidth();
        int height = bitmap.getHeight();
        int[] pixels = new int[width * height];
        bitmap.getPixels(pixels, 0, width, 0, 0, width, height);
        bitmap.recycle();
        return QrImage.decode(pixels, width, height);
    }

    private InputStream open(Uri picture) throws IOException {
        InputStream in = getContentResolver().openInputStream(picture);
        if (in == null) {
            throw new IOException("no data");
        }
        return in;
    }

    // ---- Links and typed codes ----

    private void handleLink(Intent intent) {
        Uri data = intent == null ? null : intent.getData();
        if (data == null || !PairingUri.SCHEME.equals(data.getScheme())) {
            return;
        }

        PairingUri uri = PairingUri.parse(data.toString());
        if (uri == null) {
            Toast.makeText(this, R.string.pocketpc_not_a_pairing_qr, Toast.LENGTH_LONG).show();
            return;
        }

        // Links can come from anywhere (another app, a web page), so ask first.
        confirmAndPair(uri);
    }

    /**
     * Links and pictures can come from anywhere, and the name in them is whatever the sender chose: show where it
     * leads, refuse public addresses and PCs that would replace a saved one, and ask.
     */
    private void confirmAndPair(PairingUri uri) {
        boolean anyLocal = false;
        for (String host : uri.hosts) {
            anyLocal |= PairingSafety.classify(host) != PairingSafety.HostKind.PUBLIC;
        }
        if (!anyLocal) {
            showResult(getString(R.string.pocketpc_error_not_local, String.join(", ", uri.hosts)), true);
            return;
        }
        PairedPc known = PairingSafety.conflictingPc(PairedPcStore.all(this), uri.pcId, uri.serverFingerprint);
        if (known != null) {
            showResult(getString(R.string.pocketpc_error_pc_changed, known.name), true);
            return;
        }

        new AlertDialog.Builder(this)
                .setTitle(getString(R.string.pocketpc_confirm_title, uri.pcName))
                .setMessage(getString(R.string.pocketpc_confirm_message_address, uri.pcName,
                        PairingSafety.describe(uri.hosts, uri.port)))
                .setPositiveButton(R.string.pocketpc_pair_button, (d, w) -> startFlow(flow -> flow.runWithQr(uri)))
                .setNegativeButton(android.R.string.cancel, null)
                .show();
    }

    private void pairWithTypedCode() {
        String rawHost = hostText.getText().toString().trim();
        String code = PairingCode.normalize(codeText.getText().toString());
        if (rawHost.isEmpty() || code == null) {
            Toast.makeText(this, R.string.pocketpc_enter_host_and_code, Toast.LENGTH_LONG).show();
            return;
        }

        String host = rawHost;
        int port = CompanionClient.DEFAULT_PORT;
        // "host:port" (but not a bare IPv6 address, which has several colons)
        int colon = rawHost.lastIndexOf(':');
        if (colon > 0 && rawHost.indexOf(':') == colon) {
            try {
                port = Integer.parseInt(rawHost.substring(colon + 1));
                host = rawHost.substring(0, colon);
            } catch (NumberFormatException ignored) {
                // Not a port; treat the whole input as the host name.
            }
        }
        if (host.startsWith("[") && host.endsWith("]")) {
            host = host.substring(1, host.length() - 1);
        }

        final String finalHost = host;
        final int finalPort = port;
        startFlow(flow -> flow.runWithCode(finalHost, finalPort, code));
    }

    // ---- Pairing ----

    private interface FlowStarter {
        void start(PairingFlow flow);
    }

    private void startFlow(FlowStarter starter) {
        if (busy) {
            return;
        }
        setBusy(true, getString(R.string.pocketpc_progress_connecting));
        resultText.setVisibility(View.GONE);

        worker.execute(() -> {
            try {
                serviceReady.await();
            } catch (InterruptedException e) {
                return;
            }
            starter.start(new PairingFlow(this, managerBinder, new PairingFlow.Listener() {
                @Override
                public void onProgress(String message) {
                    runOnUiThread(() -> progressText.setText(message));
                }

                @Override
                public void onSuccess(ComputerDetails computer) {
                    runOnUiThread(() -> {
                        setBusy(false, null);
                        Toast.makeText(PairActivity.this, getString(R.string.pocketpc_paired_toast, computer.name), Toast.LENGTH_LONG).show();
                        Intent i = new Intent(PairActivity.this, AppView.class);
                        i.putExtra(AppView.NAME_EXTRA, computer.name);
                        i.putExtra(AppView.UUID_EXTRA, computer.uuid);
                        i.putExtra(AppView.NEW_PAIR_EXTRA, true);
                        i.putExtra(AppView.SHOW_HIDDEN_APPS_EXTRA, false);
                        startActivity(i);
                        finish();
                    });
                }

                @Override
                public void onPartialSuccess(String message) {
                    runOnUiThread(() -> showResult(message, false));
                }

                @Override
                public void onFailure(String message) {
                    runOnUiThread(() -> showResult(message, true));
                }

                @Override
                public boolean registerPasskey(PairedPc pc) {
                    CountDownLatch done = new CountDownLatch(1);
                    passkeyOk = false;
                    passkeyDone = done;
                    runOnUiThread(() -> startActivityForResult(UnlockActivity.register(PairActivity.this, pc.pcId), REQUEST_PASSKEY));
                    try {
                        done.await();
                    } catch (InterruptedException e) {
                        Thread.currentThread().interrupt();
                        return false;
                    } finally {
                        passkeyDone = null;
                    }
                    return passkeyOk;
                }
            }));
        });
    }

    private void showResult(String message, boolean error) {
        setBusy(false, null);
        resultText.setText(message);
        resultText.setTextColor(error ? 0xFFE57373 : 0xFFFFB74D);
        resultText.setVisibility(View.VISIBLE);
    }

    private void setBusy(boolean isBusy, String message) {
        busy = isBusy;
        scanButton.setEnabled(!isBusy);
        photoButton.setEnabled(!isBusy);
        pairButton.setEnabled(!isBusy);
        hostText.setEnabled(!isBusy);
        codeText.setEnabled(!isBusy);
        progressRow.setVisibility(isBusy ? View.VISIBLE : View.GONE);
        if (message != null) {
            progressText.setText(message);
        }
    }
}
