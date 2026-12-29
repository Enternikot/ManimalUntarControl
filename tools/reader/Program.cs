using System.Text;
using AssetRipper.Primitives;
using Iced.Intel;
using LibCpp2IL;
using LibCpp2IL.Metadata;

// read-only look into the 5.0 game's own compiled code: dis | callers | fields
const string G = "D:/SPT50-Play/";
LibCpp2IL.Logging.LibLogger.ShowVerbose = false; LibCpp2IL.Logging.LibLogger.Writer = new Quiet();
var ctx = LibCpp2IlMain.LoadFromFileAsContext(G + "GameAssembly.dll", G + "EscapeFromTarkov_Data/il2cpp_data/Metadata/global-metadata.dat", UnityVersion.Parse("6000.5.7f1"));
var bin = ctx.Binary; var meta = ctx.Metadata;
var byPtr = new SortedDictionary<ulong, List<Il2CppMethodDefinition>>();
foreach (var kv in ctx.MethodsByPtr) byPtr[kv.Key] = kv.Value;
foreach (var kv in bin.ConcreteGenericImplementationsByAddress) if (!byPtr.ContainsKey(kv.Key)) byPtr[kv.Key] = kv.Value.Select(r => r.BaseMethod).ToList();
var keys = byPtr.Keys.ToArray();
string Name(Il2CppMethodDefinition m) => $"{m.DeclaringType?.FullName}::{m.Name}({string.Join(", ", m.Parameters?.Select(p => p.Type?.ToString()) ?? [])})";
string At(ulong a) => byPtr.TryGetValue(a, out var l) ? string.Join(" | ", l.Take(3).Select(Name)) + (l.Count > 3 ? $" +{l.Count - 3}" : "") : null;
string Global(ulong a) { try { var u = LibCpp2IlMain.GetAnyGlobalByAddress(a) ; return u == null ? null : u.Type + " " + (u.Type.ToString().Contains("String") ? "\"" + u.AsLiteral() + "\"" : u.Value?.ToString()); } catch { return null; } }
IEnumerable<Il2CppMethodDefinition> Find(string q)
{
    var p = q.Split("::");
    return meta.typeDefs.Where(t => t.FullName == p[0] || t.FullName.EndsWith("." + p[0]) || t.FullName.EndsWith("/" + p[0]) || t.FullName.EndsWith("+" + p[0])).SelectMany(t => t.Methods).Where(m => p.Length < 2 || m.Name == p[1]);
}
// game code sits in one section, so one offset maps it all
ulong first = keys.First(k => k != 0), last = keys[^1]; long raw0 = bin.MapVirtualAddressToRaw(first);
ReadOnlySpan<byte> Code() => bin.GetRawBinaryContent().Slice((int)raw0, (int)Math.Min((long)(last - first) + 0x2000, bin.RawLength - raw0));
ulong text = first;
var fmt = new NasmFormatter(); fmt.Options.FirstOperandCharIndex = 8;
foreach (string line in args)
{
    int cut = line.IndexOf(' '); string cmd = line[..cut], q = line[(cut + 1)..];
    if (cmd == "fields")
    {
        foreach (var t in meta.typeDefs.Where(t => t.FullName == q || t.FullName.EndsWith("." + q) || t.FullName.EndsWith("/" + q)))
        {
            Console.WriteLine($"== {t.FullName} : {t.BaseType}");
            var infos = t.FieldInfos;
            for (int i = 0; i < infos.Length; i++) Console.WriteLine($"  0x{infos[i].FieldOffset:x} {infos[i].Field.Name} {infos[i].Field.FieldType}");
        }
    }
    else if (cmd == "dis" || cmd == "calls") foreach (var m in Find(q))
    {
        ulong start = m.MethodPointer; if (start == 0) { Console.WriteLine($"== {Name(m)}: no code"); continue; }
        int i = Array.BinarySearch(keys, start); ulong end = i + 1 < keys.Length ? keys[i + 1] : start + 0x2000;
        end = Math.Min(end, start + 0x6000);
        if (bin.TryGetFunctionEnd(start, out ulong fe) && fe > start) end = Math.Max(fe, Math.Min(end, fe));
        Console.WriteLine($"== {Name(m)} @{start:x} size 0x{end - start:x}{(byPtr[start].Count > 1 ? $" shared by {byPtr[start].Count}" : "")}");
        var dec = Iced.Intel.Decoder.Create(64, new ByteArrayCodeReader(Code().Slice((int)(start - text), (int)(end - start)).ToArray())); dec.IP = start;
        while (dec.IP < end)
        {
            var ins = dec.Decode(); if (ins.Mnemonic == Mnemonic.Int3) break;
            string note = null;
            if (ins.IsCallNear || ins.IsJmpNear || ins.IsJmpShort) { note = At(ins.NearBranchTarget); }
            else if (ins.IsIPRelativeMemoryOperand) note = Global(ins.IPRelativeMemoryAddress);
            if (cmd == "calls" && note == null && !ins.IsCallNearIndirect) continue;
            var o = new StringOutput(); fmt.Format(ins, o);
            Console.WriteLine($"  {ins.IP - start:x4} {o.ToStringAndReset()}{(note != null ? "   ; " + note : "")}");
        }
    }
    else if (cmd == "callers") foreach (var m in Find(q))
    {
        ulong target = m.MethodPointer; var code = Code(); var seen = new SortedDictionary<ulong, int>();
        for (int i = 0; i + 5 <= code.Length; i++)
        {
            if (code[i] != 0xE8 && code[i] != 0xE9) continue;
            if (text + (ulong)i + 5 + (ulong)(long)BitConverter.ToInt32(code.Slice(i + 1, 4)) != target) continue;
            int k = Array.BinarySearch(keys, text + (ulong)i); if (k < 0) k = ~k - 1;
            if (k >= 0) seen[keys[k]] = seen.GetValueOrDefault(keys[k]) + 1;
        }
        Console.WriteLine($"== {Name(m)} slot {m.slot} shared {(target != 0 && byPtr.ContainsKey(target) ? byPtr[target].Count : 0)}: {seen.Count} direct callers");
        foreach (var s in seen.Take(12)) Console.WriteLine($"  {At(s.Key)}");
    }
}

sealed class Quiet : LibCpp2IL.Logging.LogWriter { public override void Info(string m) { } public override void Warn(string m) { } public override void Error(string m) => Console.Error.Write(m); public override void Verbose(string m) { } }
