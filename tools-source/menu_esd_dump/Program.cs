// Dumps DSR menu ESDs (common/ingame.menuesdbnd.dcx): per-ESD state graphs,
// every command call (bank:id + decoded args) and condition function usage.
// Research tool for the native custom-UI work — see DS1Mod.BossTracker.
using SoulsFormats;
using System.Text;

string gameDir = @"Z:\SteamLibrary\steamapps\common\DARK SOULS REMASTERED";

// --fmg <msgbnd> <id...>: find which FMGs contain the given text ids.
if (args.Length >= 3 && args[0] == "--fmg")
{
    var bnd0 = BND3.Read(args[1]);
    int[] ids = args.Skip(2).Select(int.Parse).ToArray();
    foreach (var f in bnd0.Files)
    {
        FMG fmg;
        try { fmg = FMG.Read(f.Bytes); } catch { continue; }
        foreach (int id in ids)
        {
            string? t = fmg.Entries.FirstOrDefault(e => e.ID == id)?.Text;
            if (!string.IsNullOrEmpty(t))
                Console.WriteLine($"{Path.GetFileName(f.Name)} [{id}]: {t.Replace("\n", "\\n")}");
        }
    }
    return;
}

// --fmgcat <msgbnd> <fmgNameContains> [maxlen]: dump ALL entries of matching FMG(s).
if (args.Length >= 3 && args[0] == "--fmgcat")
{
    var bnd0 = BND3.Read(args[1]);
    string want = args[2];
    foreach (var f in bnd0.Files)
    {
        string leaf = Path.GetFileName(f.Name);
        if (!leaf.Contains(want)) continue;
        FMG fmg;
        try { fmg = FMG.Read(f.Bytes); } catch { continue; }
        Console.WriteLine($"=== {leaf} ({fmg.Entries.Count} entries) ===");
        foreach (var e in fmg.Entries.OrderBy(x => x.ID))
            if (!string.IsNullOrEmpty(e.Text))
                Console.WriteLine($"[{e.ID}] {e.Text.Replace("\n", "\\n")}");
        break;
    }
    return;
}

// --fmgset <msgbnd> <fmgNameContains> <id> <text>: set entry in ALL matching FMGs, save in place.
if (args.Length >= 5 && args[0] == "--fmgset")
{
    string path = args[1];
    string want = args[2];
    int id = int.Parse(args[3]);
    string text = args[4].Replace("\\n", "\n");
    byte[] raw = DCX.Decompress(path, out DCX.Type dcxType);
    var bnd0 = BND3.Read(raw);
    int n = 0;
    foreach (var f in bnd0.Files)
    {
        if (!Path.GetFileName(f.Name).Contains(want)) continue;
        FMG fmg; try { fmg = FMG.Read(f.Bytes); } catch { continue; }
        fmg.Entries.RemoveAll(e => e.ID == id);
        fmg.Entries.Add(new FMG.Entry(id, text));
        fmg.Entries.Sort((a, b) => a.ID.CompareTo(b.ID));
        f.Bytes = fmg.Write();
        n++;
    }
    byte[] outRaw = bnd0.Write();
    File.WriteAllBytes(path, DCX.Compress(outRaw, dcxType));
    Console.WriteLine($"Set [{id}] in {n} FMG(s) matching '{want}', dcx={dcxType}, saved {path}");
    return;
}

// --fmgnames <msgbnd>: list all FMG names + BND entry ids.
if (args.Length >= 2 && args[0] == "--fmgnames")
{
    byte[] raw0 = args[1].EndsWith(".dcx") || args[1].EndsWith(".bak")
        ? DCX.Decompress(args[1]) : File.ReadAllBytes(args[1]);
    var bnd0 = BND3.Read(raw0);
    foreach (var f in bnd0.Files)
    {
        FMG fmg; try { fmg = FMG.Read(f.Bytes); } catch { continue; }
        Console.WriteLine($"bndId={f.ID,-5} {Path.GetFileName(f.Name)}  ({fmg.Entries.Count} entries)");
    }
    return;
}

// --msb <path>: dump Message events from an MSB instead of ESD bnds.
if (args.Length >= 2 && args[0] == "--msb")
{
    var msb = MSB1.Read(args[1]);
    foreach (var ev in msb.Events.Messages)
        Console.WriteLine($"  msg id={ev.MessageID} unk02={ev.UnkT02} hidden={ev.Hidden} " +
                          $"entity={ev.EntityID} part={ev.PartName} region={ev.RegionName}");
    Console.WriteLine($"total {msb.Events.Messages.Count}");
    return;
}

string[] bnds = args.Length > 0 ? args
    : new[] { Path.Combine(gameDir, "menu", "common.menuesdbnd.dcx"),
              Path.Combine(gameDir, "menu", "ingame.menuesdbnd.dcx") };

foreach (string bndPath in bnds)
{
    string bndName = Path.GetFileName(bndPath);
    string path = bndPath;
    var bnd = BND3.Read(path);
    var sb = new StringBuilder();
    var cmdFreq = new Dictionary<(int Bank, int Id), int>();
    var fnFreq = new Dictionary<int, int>();

    string Expr(byte[] ev)
    {
        var parts = new List<string>();
        for (int i = 0; i < ev.Length; i++)
        {
            byte op = ev[i];
            if (op == 0xA5)
            {
                // inline UTF-16LE string, double-null terminated
                int j = i + 1;
                var chars = new StringBuilder();
                while (j + 1 < ev.Length)
                {
                    char c = (char)(ev[j] | ev[j + 1] << 8);
                    j += 2;
                    if (c == '\0') break;
                    chars.Append(c);
                }
                parts.Add($"\"{chars}\"");
                i = j - 1;
                continue;
            }
            if (op <= 0x7F) parts.Add((op - 64).ToString());
            else if (op == 0x82) { parts.Add("i" + BitConverter.ToInt32(ev, i + 1)); i += 4; }
            else if (op == 0x80) { parts.Add("f" + BitConverter.ToSingle(ev, i + 1)); i += 4; }
            else if (op == 0x81) { parts.Add("d" + BitConverter.ToDouble(ev, i + 1)); i += 8; }
            else if (op >= 0x84 && op <= 0x8A)
            {
                parts.Add($"CALL{op - 0x84}");
                if (parts.Count >= 2 && int.TryParse(parts[^2], out int fn))
                    fnFreq[fn] = fnFreq.GetValueOrDefault(fn) + 1;
            }
            else if (op == 0x91) parts.Add("==");
            else if (op == 0x92) parts.Add("!=");
            else if (op == 0x93) parts.Add(">");
            else if (op == 0x94) parts.Add("<");
            else if (op == 0x95) parts.Add(">=");
            else if (op == 0x96) parts.Add("<=");
            else if (op == 0x98) parts.Add("&&");
            else if (op == 0x99) parts.Add("||");
            else if (op == 0x9A) parts.Add("!");
            else if (op == 0xA6) parts.Add("REG");
            else if (op == 0xA1) parts.Add(";");
            else parts.Add($"op{op:X2}");
        }
        return string.Join(" ", parts);
    }

    foreach (var file in bnd.Files)
    {
        sb.AppendLine($"==== {file.Name} (id {file.ID}, {file.Bytes.Length} bytes) ====");
        ESD esd;
        try { esd = ESD.Read(file.Bytes); }
        catch (Exception ex) { sb.AppendLine($"  !! parse failed: {ex.Message}"); continue; }

        foreach (var (groupId, group) in esd.StateGroups)
        {
            sb.AppendLine($"  -- state group {groupId}: {group.Count} states");
            foreach (var (stateId, st) in group)
            {
                sb.AppendLine($"    state {stateId}:");
                void DumpCmds(string label, IEnumerable<ESD.CommandCall> cmds)
                {
                    foreach (var c in cmds)
                    {
                        cmdFreq[(c.CommandBank, c.CommandID)] =
                            cmdFreq.GetValueOrDefault((c.CommandBank, c.CommandID)) + 1;
                        sb.AppendLine($"      {label} {c.CommandBank}:{c.CommandID} ({string.Join(" | ", c.Arguments.Select(Expr))})");
                    }
                }
                DumpCmds("entry", st.EntryCommands);
                DumpCmds("exit ", st.ExitCommands);
                DumpCmds("while", st.WhileCommands);

                void DumpCond(ESD.Condition cond, string indent)
                {
                    sb.AppendLine($"{indent}cond -> {(cond.TargetState?.ToString() ?? "(sub)")}: {Expr(cond.Evaluator)}");
                    foreach (var c in cond.PassCommands)
                        sb.AppendLine($"{indent}  pass {c.CommandBank}:{c.CommandID} ({string.Join(" | ", c.Arguments.Select(Expr))})");
                    foreach (var sub in cond.Subconditions)
                        DumpCond(sub, indent + "  ");
                }
                foreach (var cond in st.Conditions)
                    DumpCond(cond, "      ");
            }
        }
    }

    sb.AppendLine("\n==== command frequency ====");
    foreach (var kv in cmdFreq.OrderByDescending(k => k.Value))
        sb.AppendLine($"  {kv.Key.Bank}:{kv.Key.Id}  x{kv.Value}");
    sb.AppendLine("\n==== condition function frequency ====");
    foreach (var kv in fnFreq.OrderByDescending(k => k.Value))
        sb.AppendLine($"  fn{kv.Key}  x{kv.Value}");

    string outPath = bndName.Replace(".dcx", "").Replace(".", "_") + "_dump.txt";
    File.WriteAllText(outPath, sb.ToString());
    Console.WriteLine($"{bndName}: {bnd.Files.Count} files -> {Path.GetFullPath(outPath)}");
    foreach (var f in bnd.Files) Console.WriteLine($"  {f.ID}  {f.Name}");
}
