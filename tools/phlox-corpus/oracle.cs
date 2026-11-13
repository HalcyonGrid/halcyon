#:project ../../InWorldz/Halcyon.Phlox/Halcyon.Phlox.csproj
// Compiles LSL files with the current Phlox and prints OK/FAIL and every listener message.
// Build: mise exec -- dotnet build tools/phlox-corpus/oracle.cs -o artifacts/phlox-oracle
// Run:   artifacts/phlox-oracle/oracle [--asm] FILE...
using System;
using System.Collections.Generic;
using System.IO;
using System.Linq;
using Halcyon.Phlox.Glue;
using Halcyon.Phlox.Types;

bool asm = args.Length > 0 && args[0] == "--asm";
foreach (var path in args.Where(a => !a.StartsWith("--")))
{
    var l = new L();
    var c = new CompilerFrontend(l, null, true);
    var s = c.Compile(File.ReadAllText(path));
    Console.WriteLine($"## {path}: {(s == null ? "FAIL" : "OK")}");
    foreach (var m in l.M) Console.WriteLine("   " + m);
    if (asm) Console.WriteLine(c.GeneratedByteCode);
}
class L : ILSLListener
{
    public List<string> M = new();
    bool e;
    public void Info(string m) => M.Add("I " + m.TrimEnd());
    public void Error(string m) { e = true; M.Add("E " + m.TrimEnd()); }
    public bool HasErrors() => e;
    public void CompilationFinished() { }
}
