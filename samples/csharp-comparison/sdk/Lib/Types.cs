namespace PublicLib;
public interface IWork { int Run(); }
public class Base { public virtual int Run() => 1; }
public class Worker : Base, IWork { public override int Run() => 2; }
public static class Tools {
 public static int Pick(int i) => 1;
 public static int Pick(string s) => 2;
 public static T Echo<T>(T x) => x;
 public static int Twice(this int i) => i+i;
 public static int One() => 1;
 public static int Two() => 2;
}
