import android.opengl.*;
import com.xrobotoolkit.video.GenericVideoReceiver;
import org.json.JSONObject;
import java.nio.ByteBuffer;

public class MultiCameraProbe {
    private static final String[] CAMERAS = {"head_rgb", "left_wrist_rgb", "right_wrist_rgb"};
    private static final boolean[][] MODES = {{true,true,true},{true,false,false},{false,true,false},{false,false,true},{true,true,true}};
    private static final String[] LABELS = {"all","head","left","right","all-reconnect"};

    public static void main(String[] args) throws Exception {
        android.os.Looper.prepareMainLooper();
        Thread graphics = new Thread(() -> {
            try { run(args); }
            catch (Exception error) { error.printStackTrace(); System.exit(1); }
        }, "multicamera-probe-graphics");
        graphics.start();
        android.os.Looper.loop();
    }

    private static void stop(GenericVideoReceiver receiver, int texture) throws Exception {
        if (receiver == null) return;
        receiver.requestStop();
        long deadline = System.nanoTime() + 3000000000L;
        while (!receiver.isStopped() && System.nanoTime() < deadline) Thread.sleep(10);
        if (!receiver.isStopped()) throw new Exception("Receiver stop timed out");
        receiver.releaseTexture();
        if (texture != 0) GLES30.glDeleteTextures(1, new int[]{texture}, 0);
    }

    private static void run(String[] args) throws Exception {
        EGLDisplay display = EGL14.eglGetDisplay(EGL14.EGL_DEFAULT_DISPLAY);
        int[] version = new int[2];
        if (!EGL14.eglInitialize(display, version, 0, version, 1)) throw new Exception("EGL init failed");
        EGLConfig[] configurations = new EGLConfig[1]; int[] count = new int[1];
        EGL14.eglChooseConfig(display, new int[]{EGL14.EGL_RENDERABLE_TYPE,0x40,EGL14.EGL_SURFACE_TYPE,EGL14.EGL_PBUFFER_BIT,
            EGL14.EGL_RED_SIZE,8,EGL14.EGL_GREEN_SIZE,8,EGL14.EGL_BLUE_SIZE,8,EGL14.EGL_ALPHA_SIZE,8,EGL14.EGL_NONE},
            0, configurations, 0, 1, count, 0);
        EGLContext context = EGL14.eglCreateContext(display, configurations[0], EGL14.EGL_NO_CONTEXT,
            new int[]{EGL14.EGL_CONTEXT_CLIENT_VERSION,3,EGL14.EGL_NONE}, 0);
        EGLSurface surface = EGL14.eglCreatePbufferSurface(display, configurations[0],
            new int[]{EGL14.EGL_WIDTH,16,EGL14.EGL_HEIGHT,16,EGL14.EGL_NONE}, 0);
        if (!EGL14.eglMakeCurrent(display, surface, surface, context)) throw new Exception("EGL context failed");
        GenericVideoReceiver[] receivers = new GenericVideoReceiver[3];
        int[] textures = new int[3], generations = new int[3], widths = new int[3], heights = new int[3];
        for (int mode = 0; mode < MODES.length; mode++) {
            long[] before = new long[3];
            for (int camera = 0; camera < 3; camera++) {
                if (!MODES[mode][camera]) {
                    stop(receivers[camera], textures[camera]);
                    receivers[camera] = null; textures[camera] = generations[camera] = 0;
                } else {
                    if (receivers[camera] == null) {
                        receivers[camera] = new GenericVideoReceiver();
                        receivers[camera].startCamera(args[0], Integer.parseInt(args[1]), CAMERAS[camera], camera == 0 ? 30 : 15);
                    }
                    before[camera] = receivers[camera].getDisplayedFrames();
                }
            }
            long started = System.nanoTime(), end = started + 4000000000L;
            while (System.nanoTime() < end) {
                for (int camera = 0; camera < 3; camera++) {
                    GenericVideoReceiver receiver = receivers[camera];
                    if (receiver == null) continue;
                    int generation = receiver.getFormatGeneration();
                    if (generation != generations[camera]) {
                        JSONObject format = new JSONObject(receiver.getFormat());
                        if (!format.getString("camera_id").equals(CAMERAS[camera])) throw new Exception("Wrong camera identity");
                        widths[camera] = format.getInt("width"); heights[camera] = format.getInt("height");
                        if (textures[camera] != 0) { receiver.releaseTexture(); GLES30.glDeleteTextures(1, new int[]{textures[camera]}, 0); }
                        int[] created = new int[1]; GLES30.glGenTextures(1, created, 0); textures[camera] = created[0];
                        GLES30.glBindTexture(GLES30.GL_TEXTURE_2D, created[0]);
                        GLES30.glTexParameteri(GLES30.GL_TEXTURE_2D,GLES30.GL_TEXTURE_MIN_FILTER,GLES30.GL_LINEAR);
                        GLES30.glTexParameteri(GLES30.GL_TEXTURE_2D,GLES30.GL_TEXTURE_MAG_FILTER,GLES30.GL_LINEAR);
                        GLES30.glTexImage2D(GLES30.GL_TEXTURE_2D,0,GLES30.GL_RGBA,widths[camera],heights[camera],0,GLES30.GL_RGBA,GLES30.GL_UNSIGNED_BYTE,null);
                        receiver.prepareTexture(created[0], widths[camera], heights[camera], generation);
                        generations[camera] = generation;
                    }
                    receiver.updateTexture();
                }
                Thread.sleep(10);
            }
            double elapsed = (System.nanoTime() - started) / 1e9;
            for (int camera = 0; camera < 3; camera++) {
                GenericVideoReceiver receiver = receivers[camera];
                if (receiver == null) continue;
                long frames = receiver.getDisplayedFrames() - before[camera];
                long age = receiver.getDisplayAgeMs();
                System.out.println("MULTICAMERA " + new JSONObject().put("mode", LABELS[mode]).put("camera", CAMERAS[camera])
                    .put("frames", frames).put("fps", frames / elapsed).put("age_ms", age).put("error", receiver.getError()));
                if (frames < 5 || age < 0 || age >= 500) throw new Exception("Camera did not remain fresh: " + CAMERAS[camera]);
                int[] framebuffer = new int[1]; GLES30.glGenFramebuffers(1, framebuffer, 0);
                GLES30.glBindFramebuffer(GLES30.GL_FRAMEBUFFER, framebuffer[0]);
                GLES30.glFramebufferTexture2D(GLES30.GL_FRAMEBUFFER,GLES30.GL_COLOR_ATTACHMENT0,GLES30.GL_TEXTURE_2D,textures[camera],0);
                ByteBuffer pixel = ByteBuffer.allocateDirect(4);
                GLES30.glReadPixels(widths[camera]/2,heights[camera]/2,1,1,GLES30.GL_RGBA,GLES30.GL_UNSIGNED_BYTE,pixel);
                if (args.length > 2 && args[2].equals("fixture")) {
                    for (int channel = 0; channel < 3; channel++) {
                        int expected = channel == camera ? 240 : 15;
                        if (Math.abs((pixel.get(channel) & 255) - expected) > 20)
                            throw new Exception("Independent texture color mismatch: " + CAMERAS[camera]);
                    }
                }
                GLES30.glBindFramebuffer(GLES30.GL_FRAMEBUFFER, 0); GLES30.glDeleteFramebuffers(1, framebuffer, 0);
            }
        }
        for (int camera = 0; camera < 3; camera++) stop(receivers[camera], textures[camera]);
        System.out.println("PASS independent textures, all/single modes and reconnect");
        System.exit(0);
    }
}
