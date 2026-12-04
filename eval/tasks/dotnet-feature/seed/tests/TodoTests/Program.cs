using Todo;

var ok = List.Add([], "milk").Length == 1;
System.Console.WriteLine((ok ? "ok" : "not ok") + " 1 - add");
System.Console.WriteLine("1..1");
return ok ? 0 : 1;
