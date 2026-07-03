using System;
using System.Reflection;
using System.IO;
using System.Linq;

class Program
{
    static void Main(string[] args)
    {
        var scottplotPath = @"C:\Users\skirkpatrick\.nuget\packages\scottplot\5.1.59\lib\net10.0\ScottPlot.dll";
        var scottplotAssembly = Assembly.LoadFrom(scottplotPath);
        
        var multiplotType = scottplotAssembly.GetTypes().FirstOrDefault(t => t.Name == "Multiplot");
        if (multiplotType != null)
        {
            Console.WriteLine($"=== {multiplotType.FullName} ===");
            foreach (var p in multiplotType.GetProperties(BindingFlags.Public | BindingFlags.Instance))
            {
                if (!p.Name.StartsWith("get_") && !p.Name.StartsWith("set_") && 
                    !p.Name.StartsWith("add_") && !p.Name.StartsWith("remove_"))
                {
                    Console.WriteLine($"  Property: {p.Name} (Type: {p.PropertyType.Name})");
                }
            }
            foreach (var m in multiplotType.GetMethods(BindingFlags.Public | BindingFlags.Instance | BindingFlags.DeclaredOnly))
            {
                if (!m.Name.StartsWith("get_") && !m.Name.StartsWith("set_") && 
                    !m.Name.StartsWith("add_") && !m.Name.StartsWith("remove_"))
                {
                    Console.WriteLine($"  Method: {m.Name}() -> {m.ReturnType.Name}");
                }
            }
        }
        else
        {
            Console.WriteLine("Multiplot not found in ScottPlot.dll");
        }
    }
}
