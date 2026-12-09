using System; using System.Linq; using Mono.Cecil; using Mono.Cecil.Cil;
// Patch <UnityEngine.dll> <UnityShim.dll> <out.dll>: each UnityShim.Type__Method replaces the engine method's body.
var resolver = new DefaultAssemblyResolver(); resolver.AddSearchDirectory(System.IO.Path.GetDirectoryName(args[0])); resolver.AddSearchDirectory(System.IO.Path.GetDirectoryName(args[1]));
var unity = AssemblyDefinition.ReadAssembly(args[0], new ReaderParameters { AssemblyResolver = resolver });
var shim = AssemblyDefinition.ReadAssembly(args[1], new ReaderParameters { AssemblyResolver = resolver });
int n = 0;
foreach (var m in shim.MainModule.GetType("UnityShim").Methods.Where(m => m.IsPublic && m.Name.Contains("__"))) {
  var parts = m.Name.Split("__"); var type = unity.MainModule.Types.FirstOrDefault(t => t.Name == parts[0] && t.Namespace.StartsWith("Unity")); if (type == null) continue;
  foreach (var target in type.Methods.Where(t => t.Name == parts[1])) {
    int self = target.IsStatic ? 0 : 1;
    if (target.Parameters.Count + self != m.Parameters.Count) continue;
    bool same = true; for (int i = 0; i < target.Parameters.Count; i++) same &= target.Parameters[i].ParameterType.Name == m.Parameters[i + self].ParameterType.Name;
    if (!same) continue;
    target.ImplAttributes = MethodImplAttributes.IL | MethodImplAttributes.Managed; target.IsInternalCall = false; target.IsPInvokeImpl = false;
    target.Body = new MethodBody(target); var il = target.Body.GetILProcessor();
    for (int i = 0; i < m.Parameters.Count; i++) il.Emit(OpCodes.Ldarg, i);
    il.Emit(OpCodes.Call, unity.MainModule.ImportReference(m)); il.Emit(OpCodes.Ret); n++;
    Console.WriteLine("patched " + target.FullName);
  }
}
unity.Write(args[2]); Console.WriteLine(n + " methods");
