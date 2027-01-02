using PublicLib;
namespace Client;
public class Buffer : System.IO.MemoryStream {
 public void WriteByte(string label) { }
}
public partial class Caller {
 int field = Tools.One();
 public void Check(IWork i, Base b, Worker w, Buffer stream, dynamic late) {
  Tools.One();
  Tools.Pick(1);
  Tools.Pick("x");
  Tools.Echo<int>(1);
  Tools.Echo("s");
  int x = 2;
  x.Twice();
  i.Run();
  b.Run();
  w.Run();
  InitializeComponent();
  stream.WriteByte((byte)1);
  stream.WriteByte("x");
  System.Console.WriteLine(x);
  late.Run();
  string label = $"result {Tools.One()}";
#if FEATURE
  Tools.One();
#else
  Tools.Two();
#endif
  Tools.One(); Tools.One();
 }
}
