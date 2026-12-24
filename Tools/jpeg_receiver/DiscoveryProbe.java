import com.xrobotoolkit.video.GenericVideoReceiver;
import org.json.JSONObject;
import org.json.JSONArray;
import java.net.*;
import java.io.*;
import java.nio.charset.StandardCharsets;

public class DiscoveryProbe {
  public static void main(String[] args) throws Exception {
    String host=args[0];
    int port=Integer.parseInt(args[1]);
    GenericVideoReceiver.Discovery probe=new GenericVideoReceiver.Discovery(host,port);
    String catalog=null;
    for(int attempt=0;attempt<100 && (catalog=probe.poll())==null;attempt++) Thread.sleep(90);
    if(catalog==null || catalog.isEmpty()) throw new IOException("no discovery reply");
    System.out.println(catalog);
    JSONObject info = new JSONObject(catalog);
    JSONArray ids=info.getJSONArray("available_cameras");
    if (ids.length()<1) throw new IOException("no streams");
    for (int i=0;i<ids.length();i++) {
      String id=ids.getString(i);
      try (Socket s = new Socket()) {
        s.connect(new InetSocketAddress(host,port),2000);s.setSoTimeout(6000);
        DataOutputStream output=new DataOutputStream(s.getOutputStream());
        DataInputStream input=new DataInputStream(s.getInputStream());
        send(output,new JSONObject().put("protocol",2).put("codec","jpeg").put("camera_id",id).put("fps",60));
        JSONObject config = new JSONObject(new String(read(input,1),StandardCharsets.UTF_8));
        if (!id.equals(config.getString("camera_id"))) throw new IOException("wrong id");
        send(output,new JSONObject().put("session",config.getString("session")).put("ready",true));
        for(int frame=0;frame<3;frame++) {
          byte[] b=read(input,2);
          if ((b[0]&255)!=255 || (b[1]&255)!=216 || (b[b.length-1]&255)!=217) throw new IOException("invalid frame");
        }
        System.out.println(id+" "+config.getString("source")+" 3 frames");
      }
    }
  }
  static void send(DataOutputStream out,JSONObject o)throws Exception{
    byte[] b=o.toString().getBytes(StandardCharsets.UTF_8);
    out.writeByte(3);out.writeInt(b.length);out.write(b);out.flush();
  }
  static byte[] read(DataInputStream in,int kind)throws Exception{
    if (in.readUnsignedByte()!=kind)throw new IOException("unexpected packet");
    int n=in.readInt();
    if (n<2 || n>16777216)throw new IOException("invalid length");
    byte[] b=new byte[n];in.readFully(b);return b;
  }
}
