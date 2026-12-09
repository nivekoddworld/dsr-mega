using System.Reflection;
foreach (var path in Directory.GetFiles(AppContext.BaseDirectory, "Avalonia*.dll"))
{
 try { var a=Assembly.LoadFrom(path); foreach(var t in a.GetTypes()) foreach(var m in t.GetMethods(BindingFlags.Public|BindingFlags.Instance|BindingFlags.Static|BindingFlags.DeclaredOnly))
   if(m.Name.Contains("RenderLoop")||m.Name.Contains("AddClient")||m.Name=="Invalidate") Console.WriteLine(a.GetName().Name+" :: "+t.FullName+"."+m.Name+"("+string.Join(",",m.GetParameters().Select(p=>p.ParameterType.Name))+")"); }
 catch {}
}
