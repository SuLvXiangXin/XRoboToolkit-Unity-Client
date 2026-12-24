import argparse,io,json,socket,struct,threading,time
from PIL import Image,ImageDraw
parser=argparse.ArgumentParser(description='JPEG color-quadrant hardware test source')
parser.add_argument('--frames',type=int,default=300)
parser.add_argument('--port',type=int,default=24579)
options=parser.parse_args()
im=Image.new('RGB',(640,480));d=ImageDraw.Draw(im)
for box,color in [((0,0,319,239),'red'),((320,0,639,239),'lime'),((0,240,319,479),'blue'),((320,240,639,479),'yellow')]:d.rectangle(box,fill=color)
buf=io.BytesIO();im.save(buf,format='JPEG',quality=90);jpeg=buf.getvalue()
def exact(s,n):
 b=b''
 while len(b)<n:
  p=s.recv(n-len(b))
  if not p:raise EOFError()
  b+=p
 return b
def recv(s):
 k,n=struct.unpack('!BI',exact(s,5));return k,exact(s,n)
def send(s,k,p):
 if isinstance(p,dict):p=json.dumps(p).encode()
 s.sendall(struct.pack('!BI',k,len(p))+p)
listener=socket.socket();listener.setsockopt(socket.SOL_SOCKET,socket.SO_REUSEADDR,1);listener.bind(('0.0.0.0',options.port));listener.listen(1)
for view in ['left_half','right_half','full']:
 s,addr=listener.accept();s.settimeout(3);print('CLIENT',view,addr,recv(s),flush=True)
 send(s,1,dict(protocol=2,session=view,codec='jpeg',layout='side_by_side',view=view,width=640,height=480,fps=30,source='quadrants'))
 print('READY',recv(s),flush=True)
 def statuses():
  try:
   while True:print('STATUS',recv(s),flush=True)
  except Exception:pass
 threading.Thread(target=statuses,daemon=True).start()
 try:
  for _ in range(options.frames):send(s,2,jpeg);time.sleep(1/30)
 except (OSError,EOFError):pass
 s.close()
