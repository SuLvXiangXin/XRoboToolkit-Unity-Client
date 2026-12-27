package com.xrobotoolkit.video;

import android.graphics.Bitmap;
import android.graphics.BitmapFactory;
import android.graphics.Canvas;
import android.graphics.Rect;
import android.os.Process;
import android.view.Surface;
import com.picoxr.fbolibrary.FBOPlugin;
import org.json.JSONObject;
import java.io.DataInputStream;
import java.io.DataOutputStream;
import java.io.IOException;
import java.net.InetSocketAddress;
import java.net.Socket;

/** JPEG v2: independent network/decode workers, one pending frame, no pose SDK calls. */
public final class GenericVideoReceiver {
    private static final int MAX_PACKET = 16 * 1024 * 1024;
    private final Object surfaceLock = new Object();
    private final Object frameLock = new Object();
    private volatile boolean running;
    private volatile boolean stopped = true;
    private volatile Socket socket;
    private volatile int formatGeneration;
    private volatile String pendingFormat = "";
    private volatile String state = "stopped";
    private volatile String error = "";
    private volatile long receivedFrames, decodedFrames, displayedFrames, lastDisplayNs;
    private volatile float unityHz;
    private volatile double mainThreadMaxMs;
    private Surface surface;
    private volatile int surfaceGeneration;
    private FBOPlugin plugin; // Only touched on Unity's graphics-owning thread.
    private final java.util.concurrent.atomic.AtomicBoolean frameReady = new java.util.concurrent.atomic.AtomicBoolean();
    private Thread worker;
    private byte[] pendingFrame;
    private long pendingReceivedNs;
    private volatile long decodedReceivedNs;
    private volatile long droppedFrames;
    private boolean surfaceFramePending;
    private String cameraId;
    private int requestedFps = 30;

    public void start(String host, int port) {
        startCamera(host, port, "", 30);
    }

    public void startCamera(String host, int port, String selectedCamera, int fps) {
        if (!stopped) throw new IllegalStateException("previous video receiver is still stopping");
        if (selectedCamera == null || !selectedCamera.matches("[A-Za-z0-9_.-]*") || fps < 1 || fps > 60)
            throw new IllegalArgumentException("invalid camera or frame rate");
        cameraId = selectedCamera;
        requestedFps = fps;
        running = true;
        stopped = false;
        worker = new Thread(() -> run(host, port), "generic-video-network");
        worker.start();
    }

    public void requestStop() {
        running = false;
        Socket current = socket;
        if (current != null) try { current.close(); } catch (IOException ignored) {}
        synchronized (surfaceLock) { surfaceLock.notifyAll(); }
        synchronized (frameLock) { frameLock.notifyAll(); }
    }

    public boolean isStopped() { return stopped; }
    public int getFormatGeneration() { return formatGeneration; }
    public String getFormat() { return pendingFormat; }
    public String getState() { return state; }
    public String getError() { return error; }
    public long getDisplayedFrames() { return displayedFrames; }
    public long getDisplayAgeMs() {
        return lastDisplayNs == 0 ? -1 : (System.nanoTime() - lastDisplayNs) / 1000000;
    }

    /** Called only by Unity, after the previous decode worker has stopped. */
    public void prepareTexture(int textureId, int width, int height, int generation) {
        synchronized (surfaceLock) {
            if (!running || generation != formatGeneration) return;
            releaseTexture();
            plugin = new FBOPlugin();
            plugin.init();
            plugin.BuildTexture(textureId, width, height);
            surface = plugin.getSurface();
            surfaceGeneration = generation;
            synchronized (frameLock) { surfaceFramePending = false; }
            frameReady.set(false);
            // The legacy plugin drains a callback counter in an unbounded GL loop.
            // Coalesce callbacks ourselves so Unity performs at most one blit per poll.
            plugin.getSurfaceTexture().setOnFrameAvailableListener(texture -> {
                if (running && generation == surfaceGeneration) frameReady.set(true);
            });
            surfaceLock.notifyAll();
        }
    }

    public boolean updateTexture() {
        if (plugin != null && frameReady.getAndSet(false)) {
            plugin.onFrameAvailable(plugin.getSurfaceTexture());
            plugin.updateTexture();
            displayedFrames++;
            lastDisplayNs = decodedReceivedNs;
            synchronized (frameLock) { surfaceFramePending = false; frameLock.notifyAll(); }
            return true;
        }
        return false;
    }

    /** Caller ensures stopped, or a new format with no decoder using this surface. */
    public void releaseTexture() {
        if (plugin != null) { plugin.release(); plugin = null; }
        frameReady.set(false);
        surface = null;
    }

    public void reportUnity(float hz, double maxMs) { unityHz = hz; mainThreadMaxMs = maxMs; }

    private void run(String host, int port) {
        Process.setThreadPriority(Process.THREAD_PRIORITY_BACKGROUND);
        try {
            while (running) {
                try {
                    state = "connecting";
                    Socket connection = new Socket();
                    socket = connection;
                    connection.connect(new InetSocketAddress(host, port), 1500);
                    connection.setTcpNoDelay(true);
                    connection.setSoTimeout(6000); // Initial source discovery.
                    stream(connection);
                } catch (Exception exception) {
                    if (running) { error = exception.toString(); state = "reconnecting"; }
                } finally {
                    Socket old = socket; socket = null;
                    if (old != null) try { old.close(); } catch (IOException ignored) {}
                }
                if (running) try { Thread.sleep(300); } catch (InterruptedException ignored) {}
            }
        } finally { state = "stopped"; stopped = true; }
    }

    private void stream(Socket connection) throws Exception {
        DataInputStream input = new DataInputStream(connection.getInputStream());
        DataOutputStream output = new DataOutputStream(connection.getOutputStream());
        JSONObject request = new JSONObject().put("protocol", 2).put("codec", "jpeg").put("fps", requestedFps);
        if (!cameraId.isEmpty()) request.put("camera_id", cameraId);
        sendStatus(output, request);
        JSONObject config = new JSONObject(new String(readPacket(input, 1), "UTF-8"));
        if (!cameraId.isEmpty() && !config.optString("camera_id", "").equals(cameraId))
            throw new IOException("Sender does not support requested camera " + cameraId);
        String layout = config.getString("layout"), view = config.optString("view", "full");
        if (config.getInt("protocol") != 2 || !config.getString("codec").equals("jpeg") ||
            !(layout.equals("mono") || layout.equals("side_by_side")) ||
            !(view.equals("full") || view.equals("left_half") || view.equals("right_half")) ||
            (layout.equals("mono") && !view.equals("full"))) throw new IOException("Unsupported JPEG format");
        String session = config.getString("session");
        int width = config.getInt("width"), height = config.getInt("height"), fps = config.getInt("fps");
        if (width < 16 || height < 16 || width > 4096 || height > 4096 ||
            fps < 1 || fps > 60) throw new IOException("Invalid dimensions/rate");
        // Crop only on PICO. Unity receives the displayed size; wire dimensions stay unchanged.
        boolean half = layout.equals("side_by_side") && !view.equals("full");
        int displayWidth = half ? width / 2 : width;
        if (displayWidth < 16 || (half && (width & 1) != 0)) throw new IOException("Invalid stereo crop width");
        int left = half && view.equals("right_half") ? width / 2 : 0;
        final Rect sourceRect = new Rect(left, 0, left + displayWidth, height);
        final Rect displayRect = new Rect(0, 0, displayWidth, height);
        java.util.concurrent.atomic.AtomicBoolean decoding = new java.util.concurrent.atomic.AtomicBoolean(true);
        java.util.concurrent.atomic.AtomicReference<String> decodeError = new java.util.concurrent.atomic.AtomicReference<>();
        Thread decoder = null;
        try {
            state = "configuring";
            receivedFrames = decodedFrames = displayedFrames = lastDisplayNs = droppedFrames = 0;
            synchronized (frameLock) { pendingFrame = null; }
            synchronized (surfaceLock) {
                pendingFormat = new JSONObject(config.toString()).put("width", displayWidth)
                    .put("layout", "mono").put("view", "full").toString();
                int generation = ++formatGeneration;
                long deadline = System.nanoTime() + 2500000000L;
                while (running && surfaceGeneration != generation && System.nanoTime() < deadline) surfaceLock.wait(50);
                if (!running || surfaceGeneration != generation || surface == null) throw new IOException("Unity surface not ready");
            }
            final Surface targetSurface = surface;
            decoder = new Thread(() -> {
                Process.setThreadPriority(Process.THREAD_PRIORITY_BACKGROUND);
                Bitmap bitmap = null;
                BitmapFactory.Options options = new BitmapFactory.Options();
                options.inMutable = true;
                options.inPreferredConfig = Bitmap.Config.ARGB_8888;
                try {
                    while (running && decoding.get()) {
                        byte[] jpeg;
                        long receivedNs;
                        synchronized (frameLock) {
                            while (running && decoding.get() && (pendingFrame == null || surfaceFramePending))
                                frameLock.wait(100);
                            if (!running || !decoding.get()) break;
                            jpeg = pendingFrame; receivedNs = pendingReceivedNs; pendingFrame = null;
                        }
                        if (System.nanoTime() - receivedNs > 500000000L) { droppedFrames++; continue; }
                        // Check dimensions before allocating pixels for untrusted network input.
                        options.inJustDecodeBounds = true;
                        options.inBitmap = null;
                        BitmapFactory.decodeByteArray(jpeg, 0, jpeg.length, options);
                        if (options.outWidth != width || options.outHeight != height)
                            throw new IOException("JPEG dimensions differ from negotiated format");
                        options.inJustDecodeBounds = false;
                        options.inBitmap = bitmap;
                        bitmap = BitmapFactory.decodeByteArray(jpeg, 0, jpeg.length, options);
                        if (bitmap == null) throw new IOException("Invalid JPEG frame");
                        decodedFrames++;
                        if (!running || !decoding.get()) break;
                        if (System.nanoTime() - receivedNs > 500000000L) { droppedFrames++; continue; }
                        synchronized (frameLock) { surfaceFramePending = true; }
                        Canvas canvas = targetSurface.lockCanvas(null);
                        try { canvas.drawBitmap(bitmap, sourceRect, displayRect, null); }
                        finally {
                            decodedReceivedNs = receivedNs;
                            targetSurface.unlockCanvasAndPost(canvas);
                        }
                    }
                } catch (Exception e) {
                    decodeError.set(e.toString());
                    try { connection.close(); } catch (IOException ignored) {}
                } finally { if (bitmap != null) bitmap.recycle(); }
            }, "generic-jpeg-decode");
            decoder.start();
            sendStatus(output, new JSONObject().put("session", session).put("ready", true));
            state = "playing"; error = "";
            long nextStatus = 0;
            while (running) {
                byte[] jpeg = readPacket(input, 2);
                if (receivedFrames == 0) connection.setSoTimeout(1500);
                if (decodeError.get() != null) throw new IOException(decodeError.get());
                if (jpeg.length < 4 || jpeg[0] != (byte)0xff || jpeg[1] != (byte)0xd8)
                    throw new IOException("Expected a complete JPEG frame");
                synchronized (frameLock) {
                    if (pendingFrame != null) droppedFrames++;
                    pendingFrame = jpeg;
                    pendingReceivedNs = System.nanoTime();
                    frameLock.notifyAll();
                }
                receivedFrames++;
                long now = System.nanoTime();
                if (now >= nextStatus) {
                    sendStatus(output, new JSONObject().put("session", session).put("received", receivedFrames)
                        .put("decoded", decodedFrames).put("displayed", displayedFrames)
                        .put("dropped", droppedFrames)
                        .put("display_age_ms", getDisplayAgeMs()).put("unity_hz", unityHz)
                        .put("unity_max_frame_ms", mainThreadMaxMs));
                    nextStatus = now + 1000000000L;
                }
            }
        } finally {
            decoding.set(false);
            synchronized (frameLock) { pendingFrame = null; frameLock.notifyAll(); }
            // Background worker waits; Unity never blocks on decode/network teardown.
            if (decoder != null) decoder.join();
            if (decodeError.get() != null) error = decodeError.get();
        }
    }

    /** A separate short-lived socket. Never blocks Unity or starts a decoder. */
    public static final class Discovery {
        private final Socket connection = new Socket();
        private volatile String result;

        public Discovery(String host, int port) {
            new Thread(() -> {
                try (Socket socket = connection) {
                    socket.connect(new InetSocketAddress(host, port), 1500);
                    socket.setSoTimeout(6000);
                    // Older v2 servers ignore list_cameras and send a normal default CONFIG.
                    byte[] query = "{\"protocol\":2,\"codec\":\"jpeg\",\"list_cameras\":true,\"include_topics\":true}".getBytes("UTF-8");
                    DataOutputStream output = new DataOutputStream(socket.getOutputStream());
                    output.writeByte(3);
                    output.writeInt(query.length);
                    output.write(query);
                    output.flush();
                    result = new String(readPacket(new DataInputStream(socket.getInputStream()), 1), "UTF-8");
                } catch (IOException | RuntimeException error) {
                    result = "";
                }
            }, "video-catalog").start();
        }

        public String poll() { return result; }
        public void cancel() {
            try { connection.close(); } catch (IOException ignored) {}
        }
    }

    private static byte[] readPacket(DataInputStream input, int expected) throws IOException {
        int type = input.readUnsignedByte(), length = input.readInt();
        if (type != expected || length <= 0 || length > MAX_PACKET || (type != 2 && length > 1024 * 1024))
            throw new IOException("Invalid video packet");
        byte[] payload = new byte[length];
        input.readFully(payload);
        return payload;
    }

    private static void sendStatus(DataOutputStream output, JSONObject value) throws IOException {
        byte[] payload = value.toString().getBytes("UTF-8");
        output.writeByte(3); output.writeInt(payload.length); output.write(payload); output.flush();
    }
}
