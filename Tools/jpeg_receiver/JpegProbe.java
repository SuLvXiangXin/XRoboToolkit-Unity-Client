import android.opengl.*;
import com.xrobotoolkit.video.GenericVideoReceiver;
import org.json.JSONObject;
import java.nio.ByteBuffer;
public class JpegProbe {
 public static void main(String[] args) throws Exception {
  android.os.Looper.prepareMainLooper();
  // FBOPlugin registers callbacks on the thread's Looper. Run graphics on a non-Looper worker
  // so Android selects the process main Looper, pumped below.
  Thread graphics = new Thread(() -> {try {run(args);} catch(Exception e){e.printStackTrace();System.exit(1);}}, "probe-graphics");
  graphics.start(); android.os.Looper.loop();
 }
 static void run(String[] args) throws Exception {
  EGLDisplay d=EGL14.eglGetDisplay(EGL14.EGL_DEFAULT_DISPLAY); int[] v=new int[2];
  if(!EGL14.eglInitialize(d,v,0,v,1)) throw new Exception("EGL init");
  EGLConfig[] configs=new EGLConfig[1]; int[] count=new int[1];
  EGL14.eglChooseConfig(d,new int[]{EGL14.EGL_RENDERABLE_TYPE,0x40,EGL14.EGL_SURFACE_TYPE,EGL14.EGL_PBUFFER_BIT,EGL14.EGL_RED_SIZE,8,EGL14.EGL_GREEN_SIZE,8,EGL14.EGL_BLUE_SIZE,8,EGL14.EGL_ALPHA_SIZE,8,EGL14.EGL_NONE},0,configs,0,1,count,0);
  EGLContext ctx=EGL14.eglCreateContext(d,configs[0],EGL14.EGL_NO_CONTEXT,new int[]{EGL14.EGL_CONTEXT_CLIENT_VERSION,3,EGL14.EGL_NONE},0);
  EGLSurface s=EGL14.eglCreatePbufferSurface(d,configs[0],new int[]{EGL14.EGL_WIDTH,16,EGL14.EGL_HEIGHT,16,EGL14.EGL_NONE},0);
  EGL14.eglMakeCurrent(d,s,s,ctx);
  GenericVideoReceiver r=new GenericVideoReceiver();r.start(args[0],Integer.parseInt(args[1]));
  long end=System.nanoTime()+Long.parseLong(args[2])*1000000000L, next=0;int gen=0,tex=0,w=0,h=0;
  while(System.nanoTime()<end){
   int g=r.getFormatGeneration();
   if(g!=gen){
    JSONObject f=new JSONObject(r.getFormat());w=f.getInt("width");h=f.getInt("height");
    if(tex!=0){r.releaseTexture();GLES30.glDeleteTextures(1,new int[]{tex},0);}
    int[] ids=new int[1];GLES30.glGenTextures(1,ids,0);tex=ids[0];GLES30.glBindTexture(GLES30.GL_TEXTURE_2D,tex);
    GLES30.glTexParameteri(GLES30.GL_TEXTURE_2D,GLES30.GL_TEXTURE_MIN_FILTER,GLES30.GL_LINEAR);GLES30.glTexParameteri(GLES30.GL_TEXTURE_2D,GLES30.GL_TEXTURE_MAG_FILTER,GLES30.GL_LINEAR);
    GLES30.glTexImage2D(GLES30.GL_TEXTURE_2D,0,GLES30.GL_RGBA,w,h,0,GLES30.GL_RGBA,GLES30.GL_UNSIGNED_BYTE,null);
    r.prepareTexture(tex,w,h,g);gen=g;System.out.println("FORMAT "+f);
   }
   r.updateTexture();
   if(System.nanoTime()>next){System.out.println("PROBE state="+r.getState()+" displayed="+r.getDisplayedFrames()+" age="+r.getDisplayAgeMs()+" error="+r.getError());next=System.nanoTime()+1000000000L;}
   Thread.sleep(10);
  }
  if(r.getDisplayedFrames()<5)throw new Exception("No displayed JPEG frames: "+r.getError());
  int[] fb=new int[1];GLES30.glGenFramebuffers(1,fb,0);GLES30.glBindFramebuffer(GLES30.GL_FRAMEBUFFER,fb[0]);GLES30.glFramebufferTexture2D(GLES30.GL_FRAMEBUFFER,GLES30.GL_COLOR_ATTACHMENT0,GLES30.GL_TEXTURE_2D,tex,0);
  for(int x:new int[]{w/4,3*w/4}) for(int y:new int[]{h/4,3*h/4}) {
   ByteBuffer b=ByteBuffer.allocateDirect(4);
   GLES30.glReadPixels(x,y,1,1,GLES30.GL_RGBA,GLES30.GL_UNSIGNED_BYTE,b);
   int red=b.get(0)&255,green=b.get(1)&255,blue=b.get(2)&255;
   System.out.println("PIXEL x="+x+" y="+y+" rgb="+red+","+green+","+blue);
   if(args.length>3) {
    boolean right=args[3].equals("right_half") || (args[3].equals("full") && x>w/2);
    boolean top=y>h/2;
    int[] expected=right ? (top?new int[]{0,255,0}:new int[]{255,255,0})
                         : (top?new int[]{255,0,0}:new int[]{0,0,255});
    if(Math.abs(red-expected[0])>12 || Math.abs(green-expected[1])>12 || Math.abs(blue-expected[2])>12)
     throw new Exception("Crop/orientation pixel mismatch for "+args[3]);
   }
  }
  r.requestStop();long deadline=System.nanoTime()+3000000000L;while(!r.isStopped()&&System.nanoTime()<deadline)Thread.sleep(10);
  if(!r.isStopped())throw new Exception("Stop did not complete");r.releaseTexture();System.out.println("PASS stopped=true");System.exit(0);
 }
}
