using System;
using System.Reflection;
using System.Linq;

class Program
{
    static void Main(string[] args)
    {
        var path = args[0];
        var assembly = Assembly.LoadFrom(path);
        var types = assembly.GetExportedTypes();
        foreach (var t in types)
        {
            Console.WriteLine(t.Name);
        }
    }
}
