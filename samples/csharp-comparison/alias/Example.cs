class Example {
 public bool Same(string s) {
  bool a = string.IsNullOrEmpty(s);
  bool b = System.String.IsNullOrEmpty(s);
  return a == b;
 }
}
