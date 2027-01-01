using System.Security.Cryptography;
using System.Text.Json;
using Mono.Cecil;
using Mono.Cecil.Cil;

// Exact, build-time backport of AvaloniaUI/Avalonia c0183eaa88c16ba10890407ab143413006d312fb.
// Never writes the input NuGet assembly. No runtime detours or exception suppression.
if (args.Length != 3) throw new ArgumentException("Usage: input-dll output-dll manifest-json");
var input = Path.GetFullPath(args[0]); var output = Path.GetFullPath(args[1]); var manifest = Path.GetFullPath(args[2]);
if (input == output || input.Contains("avalonia-inputpane-backport", StringComparison.OrdinalIgnoreCase))
    throw new InvalidOperationException("Input must be the original NuGet assembly, never a patched output.");
string Hash(string path) => Convert.ToHexString(SHA256.HashData(File.ReadAllBytes(path))).ToLowerInvariant();
var inputSha = Hash(input);
const string ExpectedInput = "5e31cee7de1088a5e480769a1f2e9cef60fbbcc72981f234f746ca9e5d08b982";
if (inputSha != ExpectedInput) throw new InvalidDataException("Unrecognized Avalonia.Win32 11.3.7 DLL: " + inputSha);
Directory.CreateDirectory(Path.GetDirectoryName(output)!);
if (File.Exists(output) && File.Exists(manifest))
{
    using var prior = JsonDocument.Parse(File.ReadAllText(manifest));
    if (prior.RootElement.GetProperty("InputSha256").GetString() == inputSha && prior.RootElement.GetProperty("OutputSha256").GetString() == Hash(output))
    { Console.WriteLine("Verified cached Avalonia 11.3.7 input-pane backport."); return; }
}
using var assembly = AssemblyDefinition.ReadAssembly(input);
if (assembly.Name.Name != "Avalonia.Win32" || assembly.Name.Version != new Version(11, 3, 7, 0))
    throw new InvalidDataException("Assembly identity does not match the reviewed 11.3.7 input.");
var type = assembly.MainModule.GetType("Avalonia.Win32.Input.WindowsInputPane") ?? throw new InvalidDataException("Missing input pane");
var dispose = type.Methods.Single(m => m.Name == "Dispose");
var changed = type.Methods.Single(m => m.Name == "OnStateChanged");
var disposed = type.Fields.Single(f => f.Name == "_disposed");
var window = type.Fields.Single(f => f.Name == "_windowImpl");
if (dispose.Body.HasExceptionHandlers || changed.Body.HasExceptionHandlers) throw new InvalidDataException("Unexpected method structure");
var originalSemantics = Methods(assembly.MainModule.Types).Where(m => m.HasBody).ToDictionary(m => m.FullName, Semantics);
var originalMvid = assembly.MainModule.Mvid;
var instructions = dispose.Body.Instructions;
var clear = instructions.Single(i => i.OpCode == OpCodes.Stfld && ((FieldReference)i.Operand).FullName == window.FullName);
var nullValue = clear.Previous; var self = nullValue.Previous;
var unadvise = instructions.Single(i => i.OpCode == OpCodes.Callvirt && ((MethodReference)i.Operand).Name == "Unadvise");
var suppress = instructions.Single(i => i.OpCode == OpCodes.Call && ((MethodReference)i.Operand).Name == "SuppressFinalize");
var anchor = suppress.Previous;
if (self.OpCode != OpCodes.Ldarg_0 || nullValue.OpCode != OpCodes.Ldnull || instructions.IndexOf(clear) >= instructions.IndexOf(unadvise) || anchor.OpCode != OpCodes.Ldarg_0)
    throw new InvalidDataException("Original null-before-Unadvise pattern differs from reviewed source");
var il = dispose.Body.GetILProcessor();
il.Remove(self); il.Remove(nullValue); il.Remove(clear);
// The null-inputPane branch must also enter the relocated final cleanup block.
foreach (var i in instructions) if (ReferenceEquals(i.Operand, anchor)) i.Operand = self;
il.InsertBefore(anchor, self); il.InsertBefore(anchor, nullValue); il.InsertBefore(anchor, clear);
il = changed.Body.GetILProcessor(); var first = changed.Body.Instructions[0];
il.InsertBefore(first, il.Create(OpCodes.Ldarg_0));
il.InsertBefore(first, il.Create(OpCodes.Ldfld, disposed));
il.InsertBefore(first, il.Create(OpCodes.Brfalse, first));
il.InsertBefore(first, il.Create(OpCodes.Ret));
// Vendor-modified assembly keeps binding identity; never claims an original cryptographic signature.
assembly.MainModule.Attributes &= ~ModuleAttributes.StrongNameSigned;
assembly.Write(output, new WriterParameters { DeterministicMvid = true, Timestamp = 0 });
using var check = AssemblyDefinition.ReadAssembly(output);
var after = Methods(check.MainModule.Types).Where(m => m.HasBody).ToDictionary(m => m.FullName, Semantics);
var changedMethods = originalSemantics.Keys.Where(k => originalSemantics[k] != after[k]).ToArray();
if (changedMethods.Length != 2 || !changedMethods.Contains(dispose.FullName) || !changedMethods.Contains(changed.FullName))
    throw new InvalidDataException("Unexpected method changes: " + string.Join(", ", changedMethods));
if (check.Name.FullName != assembly.Name.FullName) throw new InvalidDataException("Binding identity changed");
File.WriteAllText(manifest, JsonSerializer.Serialize(new {
    Patch = "Yunting.Avalonia11.3.7.InputPaneLifecycle.1", Upstream = "c0183eaa88c16ba10890407ab143413006d312fb",
    InputSha256 = inputSha, OutputSha256 = Hash(output), Assembly = check.Name.FullName,
    OriginalMvid = originalMvid, PatchedMvid = check.MainModule.Mvid,
    ChangedMethods = changedMethods, UnchangedMethodBodies = originalSemantics.Count - 2,
    Signature = "Vendor backport, original strong-name signature not asserted; public-key binding identity retained",
    Tool = "Mono.Cecil 0.11.6; build only, not a client runtime dependency"
}, new JsonSerializerOptions { WriteIndented = true }));
Console.WriteLine("Backported only WindowsInputPane.Dispose and OnStateChanged: " + Hash(output));

static IEnumerable<MethodDefinition> Methods(IEnumerable<TypeDefinition> types) =>
    types.SelectMany(t => t.Methods.Concat(Methods(t.NestedTypes)));
static string Semantics(MethodDefinition method)
{
    var list = method.Body.Instructions;
    string Operand(object? value) => value switch {
        Instruction target => "branch:" + list.IndexOf(target),
        Instruction[] targets => string.Join(",", targets.Select(t => list.IndexOf(t))),
        MemberReference member => member.FullName,
        _ => Convert.ToString(value, System.Globalization.CultureInfo.InvariantCulture) ?? ""
    };
    return string.Join("\n", list.Select(i => i.OpCode.Name + " " + Operand(i.Operand)));
}

