using System; using System.Collections.Generic; using System.IO; using System.Linq; using System.Security.Cryptography; using System.Text; using System.Threading; using System.Threading.Tasks;
namespace FlashCopy {
public enum Mode { Copy, Move, Test, Delete }
public enum FState { Pending, Working, OK, Verified, Failed, Mismatch, Skipped }
public enum Conflict { Ask, Overwrite, Skip, Older, Size, Rename, RenameOld }
public enum SpaceChoice { Fit, Retry, Cancel }
  public class FItem { public string Src, Rel, Dst, SrcHash, DstHash, Error; public long Size; public bool IsDir; public DateTime MTime; public FState State; public long PartialBytes, CurBytes; public volatile bool Skip; public FItem Real; public string Target; public Mode? OwnMode; public bool Closed; }
  public class Opts {
    public Conflict Conflict = Conflict.Ask; public string Hash = "CRC32"; public int Buffer = 4 << 20;
    public bool Verify = true, Data = true, Times = true, Attrs = true, Acl, Unattended, SysCache = true, FreeSpace = true, SaveChecksum, ExportHtml, Recycle = true, Multi = true;
  public Opts Clone() => (Opts)MemberwiseClone();
}
public class Job {
  static int seq; public int Id = ++seq; public int RunId;
  public List<string> Sources = new List<string>(); public List<FItem> Files = new List<FItem>();
  public string Target; public Mode Mode; public bool Running, Done, Stopped, Started; public Opts O = new Opts();
  public long Total, DoneBytes, CurDone, LastBytes; public FItem Cur; public int Processed; public string Phase = "";
  public List<double> Speed = new List<double>(); public double LastSpeed; public StringBuilder Log = new StringBuilder();
  public DateTime Start, End; public ManualResetEventSlim Gate = new ManualResetEventSlim(true);
    public volatile bool Cancel, SkipCur; public int CurIndex = -1; public HashSet<string> Made = new HashSet<string>(StringComparer.OrdinalIgnoreCase);
    public readonly List<FItem> Active = new List<FItem>();
    public readonly Dictionary<string, FItem> Dirs = new Dictionary<string, FItem>(StringComparer.OrdinalIgnoreCase); // carpeta de origen → su fila
  public bool Paused => !Gate.IsSet;
  public void L(string s) { lock (Log) Log.AppendLine($"[{DateTime.Now:HH:mm:ss}] {s}"); }
  public int Count(params FState[] s) => Files.Count(f => !f.IsDir && s.Contains(f.State));
  public string ModeName => Mode == Mode.Move ? "Moviendo" : Mode == Mode.Test ? "Probando" : Mode == Mode.Delete ? "Eliminando" : "Copiando";
  public string Title {
    get {
      if (Files.Count == 0) return "Sin archivos añadidos";
      if (Running) return Paused ? $"En pausa ({Pct:0.0} %)" : $"{ModeName} ({Pct:0.0} %)";
      if (Done) return (Mode == Mode.Move ? "Mover" : Mode == Mode.Test ? "Prueba" : Mode == Mode.Delete ? "Eliminar" : "Copia") + (Stopped ? " - Detenido" : Count(FState.Failed, FState.Mismatch) > 0 ? " - Con errores" : " - Hecho");
      return "Listo para copiar";
    }
  }
  public double Pct => Total > 0 ? Math.Min(100, DoneBytes * 100.0 / Total) : (Done ? 100 : 0);
}
public class Crc32 : HashAlgorithm {
  static readonly uint[][] T = Make();
  static uint[][] Make() { var t = new uint[8][]; for (int k = 0; k < 8; k++) t[k] = new uint[256]; for (uint i = 0; i < 256; i++) { uint c = i; for (int k = 0; k < 8; k++) c = (c & 1) != 0 ? 0xEDB88320 ^ (c >> 1) : c >> 1; t[0][i] = c; } for (int k = 1; k < 8; k++) for (int i = 0; i < 256; i++) t[k][i] = (t[k - 1][i] >> 8) ^ t[0][t[k - 1][i] & 0xFF]; return t; }
  uint h = 0xFFFFFFFF; public override void Initialize() { h = 0xFFFFFFFF; }
  protected override void HashCore(byte[] a, int o, int n) {
    uint c = h; int i = o, end = o + n; uint[] t0 = T[0], t1 = T[1], t2 = T[2], t3 = T[3], t4 = T[4], t5 = T[5], t6 = T[6], t7 = T[7];
    while (end - i >= 8) {
      c ^= (uint)(a[i] | a[i + 1] << 8 | a[i + 2] << 16 | a[i + 3] << 24); uint hi = (uint)(a[i + 4] | a[i + 5] << 8 | a[i + 6] << 16 | a[i + 7] << 24);
      c = t7[c & 0xFF] ^ t6[(c >> 8) & 0xFF] ^ t5[(c >> 16) & 0xFF] ^ t4[c >> 24] ^ t3[hi & 0xFF] ^ t2[(hi >> 8) & 0xFF] ^ t1[(hi >> 16) & 0xFF] ^ t0[hi >> 24]; i += 8;
    }
    for (; i < end; i++) c = t0[(c ^ a[i]) & 0xFF] ^ (c >> 8); h = c;
  }
  protected override byte[] HashFinal() { var v = ~h; return new[] { (byte)(v >> 24), (byte)(v >> 16), (byte)(v >> 8), (byte)v }; }
  public override int HashSize => 32;
}
public static class Engine {
  public static readonly string[] Algos = { "CRC32", "MD5", "SHA1", "SHA256", "SHA512" };
  public static HashAlgorithm MakeHash(string n) => n == "CRC32" ? new Crc32() : n == "MD5" ? MD5.Create() : n == "SHA1" ? (HashAlgorithm)SHA1.Create() : n == "SHA512" ? SHA512.Create() : SHA256.Create();
  static string Hex(byte[] b) => string.Concat(b.Select(x => x.ToString("X2")));
  public static string Short(string h) => string.IsNullOrEmpty(h) ? "" : h.Length <= 8 ? h.Insert(4, ":") : h.Substring(0, 4) + ":" + h.Substring(4, 4);
  public static string Fmt(double b) { if (b < 1024) return $"{b:0} B"; string[] u = { "KB", "MB", "GB", "TB" }; int i = -1; do { b /= 1024; i++; } while (b >= 1024 && i < 3); return $"{b:0.0} {u[i]}"; }
  public static void SortFiles<TKey>(List<FItem> files, Func<FItem, TKey> key, bool descending = false) {
    var items = descending ? files.Where(x => !x.IsDir).OrderByDescending(key).ToList() : files.Where(x => !x.IsDir).OrderBy(key).ToList();
    var dirs = files.Where(x => x.IsDir).OrderBy(x => x.Rel.Length).ToList(); files.Clear(); files.AddRange(dirs); files.AddRange(items);
  }

  // Ordena los archivos de cada carpeta entre sí, sin mover carpetas ni sacar archivos de su carpeta
  public static void SortWithinFolders<TKey>(List<FItem> files, Func<FItem, TKey> key, bool descending = false) {
    string Parent(FItem f) { var r = f.Rel ?? ""; int k = r.LastIndexOfAny(new[] { '\\', '/' }); return k < 0 ? "" : r.Substring(0, k); }
    var groups = files.Where(x => !x.IsDir).GroupBy(Parent, StringComparer.OrdinalIgnoreCase)
      .ToDictionary(g => g.Key, g => new Queue<FItem>(descending ? g.OrderByDescending(key) : g.OrderBy(key)), StringComparer.OrdinalIgnoreCase);
    for (int i = 0; i < files.Count; i++) if (!files[i].IsDir) files[i] = groups[Parent(files[i])].Dequeue();
  }

  // Subir/bajar (d = -1/+1) o llevar al principio/final (d = -2/+2) solo entre archivos: las carpetas se saltan
  public static void MoveFiles(List<FItem> L, ICollection<FItem> set, int d, int floor, bool busy) {
    var movable = new HashSet<FItem>(set.Where(f => !f.IsDir));
    var ordered = L.Where(movable.Contains).ToList();
    if (d == -2 || d == 2) { L.RemoveAll(movable.Contains); L.InsertRange(d < 0 ? 0 : L.Count, ordered); return; }
    var idx = Enumerable.Range(0, L.Count).Where(i => movable.Contains(L[i])).ToList(); if (d > 0) idx.Reverse();
    foreach (var i in idx) {
      int k = i + d; while (k >= 0 && k < L.Count && L[k].IsDir) k += d;
      if (k < 0 || k >= L.Count || movable.Contains(L[k])) continue;
      var t = L[k]; L[k] = L[i]; L[i] = t;
    }
  }

  static string ParentPath(string p) { p = (p ?? "").TrimEnd('\\', '/'); int k = p.LastIndexOfAny(new[] { '\\', '/' }); return k <= 0 ? null : p.Substring(0, k); }

  // Vista agrupada: cada archivo aparece bajo la ruta de carpetas real de su origen. Si el orden
  // salta a otra carpeta se repite solo la parte de la ruta que cambia (cabeceras con Real = carpeta real)
  public static List<FItem> GroupView(List<FItem> flat) {
    var dirs = new Dictionary<string, FItem>(StringComparer.OrdinalIgnoreCase);
    foreach (var d in flat.Where(x => x.IsDir)) dirs[d.Src.TrimEnd('\\', '/')] = d;
    var shown = new HashSet<FItem>(); var outp = new List<FItem>(); var chain = new List<FItem>();
    foreach (var f in flat.Where(x => !x.IsDir)) {
      var nc = new List<FItem>(); var p = ParentPath(f.Src);
      while (p != null && dirs.TryGetValue(p, out var d)) { nc.Insert(0, d); p = ParentPath(p); }
      int common = 0; while (common < chain.Count && common < nc.Count && chain[common] == nc[common]) common++;
      if (common == nc.Count && nc.Count > 0 && chain.Count > nc.Count) common--; // vuelve a una carpeta superior: se repite solo su cabecera
      for (int i = common; i < nc.Count; i++) { var d = nc[i]; outp.Add(shown.Add(d) ? d : new FItem { Src = d.Src, Rel = d.Rel, IsDir = true, State = d.State, Real = d }); }
      chain = nc; outp.Add(f);
    }
    foreach (var d in flat.Where(x => x.IsDir && !shown.Contains(x))) outp.Add(d);
    return outp;
  }

  // Soltar archivos arrastrados: detrás del archivo de encima (after) o, si encima hay una cabecera, delante del de debajo (before)
  public static void MoveTo(List<FItem> L, List<FItem> items, FItem after, FItem before, int floor) {
    var set = new HashSet<FItem>(items.Where(f => !f.IsDir)); if ((after != null && set.Contains(after)) || (before != null && set.Contains(before))) return;
    var ordered = L.Where(set.Contains).ToList(); L.RemoveAll(set.Contains);
    int at = after != null ? L.IndexOf(after) + 1 : before != null ? L.IndexOf(before) : L.Count;
    L.InsertRange(Math.Min(L.Count, Math.Max(0, at)), ordered);
  }

  public static List<Job> AdditionChoices(IEnumerable<Job> jobs) => jobs.Where(j => j.Files.Count > 0 && (!j.Done || j.Running)).ToList();
  public static List<Job> TrayJobs(IEnumerable<Job> jobs) => jobs.Where(j => j.Running).ToList();
  public static Mode ModeOf(Job j, FItem f) => f.OwnMode ?? j.Mode;
  public static string TargetOf(Job j, FItem f) => f.Target ?? j.Target;
  static bool SameDir(string a, string b) => string.Equals((a ?? "").TrimEnd('\\', '/'), (b ?? "").TrimEnd('\\', '/'), StringComparison.OrdinalIgnoreCase);
  // Lo añadido a una lista que ya tiene destino conserva el destino (y copiar/mover) con que se pegó
  public static void AppendSources(Job j, IEnumerable<string> paths, string target = null, Mode? mode = null) {
    lock (j.Files) {
      int first = j.Files.Count; AddSources(j, paths);
      if (target != null && (j.Started || j.Target != null) && (!SameDir(target, j.Target) || (mode ?? Mode.Copy) != j.Mode))
        for (int i = first; i < j.Files.Count; i++) { j.Files[i].Target = target; j.Files[i].OwnMode = mode ?? Mode.Copy; }
      if (j.Done && j.Files.Any(f => f.State == FState.Pending)) { j.Done = false; j.Stopped = true; }
    }
  }

  public static void AddSources(Job j, IEnumerable<string> paths) {
    foreach (var p0 in paths) {
      var p = p0.TrimEnd('\\'); if (p.Length == 2 && p[1] == ':') p += "\\";
      if (j.Sources.Contains(p)) continue;
      try {
        if (Directory.Exists(p)) {
          j.Sources.Add(p); var baseDir = Path.GetDirectoryName(p) ?? p; Walk(j, p, baseDir);
        } else if (File.Exists(p)) {
          j.Sources.Add(p); var fi = new FileInfo(p);
          j.Files.Add(new FItem { Src = p, Rel = fi.Name, Size = fi.Length, MTime = fi.LastWriteTimeUtc }); j.Total += fi.Length;
        }
      } catch (Exception e) { j.L("Error al leer " + p + ": " + e.Message); }
    }
  }
  static void Walk(Job j, string dir, string baseDir) {
    string rel(string x) => baseDir.Length == 0 || x.Length <= baseDir.Length ? Path.GetFileName(x) : x.Substring(baseDir.Length).TrimStart('\\', '/');
    var item = new FItem { Src = dir, Rel = rel(dir) == "" ? new DirectoryInfo(dir).Name.TrimEnd(':', '\\') : rel(dir), IsDir = true };
    j.Files.Add(item); lock (j.Made) j.Dirs[dir.TrimEnd('\\', '/')] = item;
    string[] files = new string[0], dirs = new string[0];
    try { files = Directory.GetFiles(dir); dirs = Directory.GetDirectories(dir); } catch (Exception e) { j.L("Sin acceso: " + dir + " - " + e.Message); }
    foreach (var f in files) { try { var fi = new FileInfo(f); j.Files.Add(new FItem { Src = f, Rel = rel(f), Size = fi.Length, MTime = fi.LastWriteTimeUtc }); j.Total += fi.Length; } catch { } }
    foreach (var d in dirs) { try { if ((File.GetAttributes(d) & FileAttributes.ReparsePoint) != 0) continue; } catch { continue; } Walk(j, d, baseDir); }
  }

  public static Func<Job, FItem, Tuple<Conflict, bool>> Ask;

  public static void Run(Job j, bool resume = false) {
    lock (j.Files) {
    j.Running = true; j.Started = true; j.Done = false; j.Stopped = false; j.Cancel = false; j.Start = DateTime.Now; j.DoneBytes = 0; j.LastBytes = 0; j.Processed = 0; j.Speed.Clear(); j.Made.Clear(); j.Active.Clear(); j.Cur = null;
    foreach (var f in j.Files) {
      if (resume && (f.State == FState.OK || f.State == FState.Verified || f.State == FState.Skipped)) { j.DoneBytes += f.Size; continue; }
      if (!resume) f.PartialBytes = 0; f.Closed = false; f.State = FState.Pending; f.Error = null; f.DstHash = null; if (j.Mode != Mode.Test) f.SrcHash = null;
    }
    }
    if (resume) j.L("Reanudando: se saltan los archivos ya terminados");
    var policy = j.O.Conflict; if (j.O.Unattended && policy == Conflict.Ask) policy = Conflict.Skip;
    j.L($"{j.ModeName} {j.Files.Count(x => !x.IsDir)} archivos ({Fmt(j.Total)}) → {j.Target ?? "(sin destino)"} · hash {j.O.Hash} · búfer {Fmt(j.O.Buffer)}");
    try {
      while (j.O.FreeSpace) {
        var s = Shortfall(j); if (s == null) break;
        j.L($"Espacio insuficiente en {s.Item1}: hacen falta {Fmt(s.Item2)} y hay {Fmt(s.Item3)} libres");
        var c = j.O.Unattended ? SpaceChoice.Fit : AskSpace != null ? AskSpace(j, s.Item1, s.Item2, s.Item3) : SpaceChoice.Cancel;
        if (c == SpaceChoice.Retry) continue;
        if (c == SpaceChoice.Fit) { j.L("Se copia lo que quepa; lo que no quepa quedará como fallido"); break; }
        j.Stopped = true; throw new OperationCanceledException();
      }
      int workers = j.O.Multi ? Math.Min(4, Math.Max(2, Environment.ProcessorCount / 2)) : 1;
      while (true) {
        if (workers == 1) Work(j, policy);
        else Parallel.For(0, workers, new ParallelOptions { MaxDegreeOfParallelism = workers }, w => Work(j, policy));
        if (!j.Cancel) CloseDirs(j);
        lock (j.Files) {
          if (!j.Cancel && j.Files.Any(f => f.State == FState.Pending)) continue;
          // Se termina bajo el mismo bloqueo: añadir archivos no puede cruzarse con el cierre.
          foreach (var d in j.Files.Where(x => x.IsDir).Reverse()) { var dm = ModeOf(j, d); if (dm != Mode.Move && dm != Mode.Delete) continue; try { if (Directory.Exists(d.Src) && !Directory.EnumerateFileSystemEntries(d.Src).Any()) { if (dm == Mode.Delete) Del(j, d.Src, true); else Directory.Delete(d.Src); } } catch { } }
          if (j.O.SaveChecksum && !j.Cancel) try { SaveChecksum(j); } catch (Exception e) { j.L("No se pudo guardar el archivo de checksums: " + e.Message); }
          Finish(j); return;
        }
      }
    } catch (OperationCanceledException) { }
    catch (Exception e) { j.Stopped = true; j.L("No se pudo continuar: " + e.Message); }
    lock (j.Files) Finish(j);
  }
  static void Finish(Job j) {
    j.Stopped |= j.Cancel; j.Cur = null; j.CurIndex = -1; j.Running = false; j.Done = true; j.End = DateTime.Now; j.Phase = "";
    j.L(j.Stopped ? "Detenido" : $"Terminado en {(j.End - j.Start):hh\\:mm\\:ss} · OK {j.Count(FState.OK, FState.Verified)} · fallidos {j.Count(FState.Failed, FState.Mismatch)}");
    if (j.O.ExportHtml) try { ExportHtml(j, null); } catch { }
  }

  // Espacio libre de una unidad; las pruebas lo sustituyen
  public static Func<string, long> FreeBytes = root => new DriveInfo(root).AvailableFreeSpace;
  // Pregunta qué hacer cuando lo pendiente no cabe: (lista, unidad, hace falta, libre)
  public static Func<Job, string, long, long, SpaceChoice> AskSpace;
  // Primera unidad de destino donde lo que falta por copiar no cabe, o null si cabe todo
  public static Tuple<string, long, long> Shortfall(Job j) {
    var need = new Dictionary<string, long>(StringComparer.OrdinalIgnoreCase);
    lock (j.Files) foreach (var f in j.Files) {
      if (f.IsDir || f.State != FState.Pending) continue; var m = ModeOf(j, f); var t = TargetOf(j, f);
      if ((m != Mode.Copy && m != Mode.Move) || t == null) continue; var root = Path.GetPathRoot(Path.GetFullPath(t));
      if (m == Mode.Move && string.Equals(Path.GetPathRoot(f.Src), root, StringComparison.OrdinalIgnoreCase)) continue;
      need.TryGetValue(root, out var n); need[root] = n + Math.Max(0, f.Size - f.PartialBytes);
    }
    foreach (var kv in need) { long free; try { free = FreeBytes(kv.Key); } catch { continue; } if (free < kv.Value) return Tuple.Create(kv.Key, kv.Value, free); }
    return null;
  }

  // Las carpetas se crean a medida que se copian sus archivos; al final solo quedan las vacías y las fechas
  static void CloseDirs(Job j) {
    List<FItem> dirs; lock (j.Files) dirs = j.Files.Where(x => x.IsDir && !x.Closed).ToList();
    foreach (var d in dirs) {
      if (j.Cancel) return; var m = ModeOf(j, d);
      try {
        if (m == Mode.Copy || m == Mode.Move) {
          d.Dst = Path.Combine(TargetOf(j, d), d.Rel); if (!Directory.Exists(d.Dst)) Directory.CreateDirectory(d.Dst);
          if (j.O.Times) try { Directory.SetLastWriteTimeUtc(d.Dst, Directory.GetLastWriteTimeUtc(d.Src)); } catch { }
        }
        d.State = FState.OK;
      } catch (Exception e) { d.State = FState.Failed; d.Error = e.Message; j.L("Fallo: " + d.Src + " - " + e.Message); }
      d.Closed = true;
    }
  }
  static void MarkDirs(Job j, FItem f) {
    var p = ParentPath(f.Src);
    lock (j.Made) while (p != null && j.Dirs.TryGetValue(p, out var d) && d.State == FState.Pending) { d.State = FState.OK; p = ParentPath(p); }
  }

  static void Work(Job j, Conflict policy) {
    while (true) {
      if (j.Cancel) break; j.Gate.Wait(); if (j.Cancel) break;
      FItem f = null;
      lock (j.Files) {
        for (int idx = 0; idx < j.Files.Count; idx++) if (j.Files[idx].State == FState.Pending && !j.Files[idx].IsDir) {
          f = j.Files[idx]; f.State = FState.Working; f.Skip = false; f.CurBytes = 0; j.Active.Add(f);
          if (j.Cur == null) { j.Cur = f; j.CurIndex = idx; }
          break;
        }
      }
      if (f == null) break;
      try {
        switch (ModeOf(j, f)) {
          case Mode.Test: j.Phase = "Probando"; f.SrcHash = HashFile(j, f, f.Src, true); f.State = f.Skip ? FState.Skipped : FState.OK; break;
          case Mode.Delete: Del(j, f.Src); Interlocked.Add(ref j.DoneBytes, f.Size); f.State = FState.OK; break;
          default: CopyItem(j, f, ref policy); break;
        }
      } catch (OperationCanceledException) { if (f.State == FState.Working) f.State = FState.Pending; }
      catch (Exception e) { f.State = FState.Failed; f.Error = e.Message; j.L("Fallo: " + f.Src + " - " + e.Message); }
      if (f.State == FState.Mismatch) j.L("Hashes no coinciden: " + f.Src);
      lock (j.Files) {
        j.Active.Remove(f);
        if (j.Cur == f) { j.Cur = j.Active.FirstOrDefault(); j.CurIndex = j.Cur == null ? -1 : j.Files.IndexOf(j.Cur); }
      }
      Interlocked.Increment(ref j.Processed);
      if (j.Cancel) break;
    }
  }

  static void Del(Job j, string p, bool dir = false) {
    if (j.O.Recycle) { if (dir) Microsoft.VisualBasic.FileIO.FileSystem.DeleteDirectory(p, Microsoft.VisualBasic.FileIO.UIOption.OnlyErrorDialogs, Microsoft.VisualBasic.FileIO.RecycleOption.SendToRecycleBin); else Microsoft.VisualBasic.FileIO.FileSystem.DeleteFile(p, Microsoft.VisualBasic.FileIO.UIOption.OnlyErrorDialogs, Microsoft.VisualBasic.FileIO.RecycleOption.SendToRecycleBin); }
    else { if (dir) Directory.Delete(p); else { File.SetAttributes(p, FileAttributes.Normal); File.Delete(p); } }
  }

  static string Unique(string p) { var d = Path.GetDirectoryName(p); var n = Path.GetFileNameWithoutExtension(p); var e = Path.GetExtension(p); int i = 2; string r; do r = Path.Combine(d, $"{n} ({i++}){e}"); while (File.Exists(r)); return r; }

  static void CopyItem(Job j, FItem f, ref Conflict policy) {
    var mode = ModeOf(j, f); var dst = Path.Combine(TargetOf(j, f), f.Rel); f.Dst = dst;
    if (string.Equals(Path.GetFullPath(f.Src), Path.GetFullPath(dst), StringComparison.OrdinalIgnoreCase)) { dst = Unique(dst); f.Dst = dst; }
    var dd = Path.GetDirectoryName(dst); lock (j.Made) if (j.Made.Add(dd)) Directory.CreateDirectory(dd);
    MarkDirs(j, f);
    if (f.PartialBytes == 0 && File.Exists(dst)) {
      var c = policy;
      if (c == Conflict.Ask) { var r = Ask(j, f); c = r.Item1; if (r.Item2) policy = c; }
      var di = new FileInfo(dst);
      if (c == Conflict.Skip || (c == Conflict.Older && di.LastWriteTimeUtc >= f.MTime) || (c == Conflict.Size && di.Length == f.Size)) { f.State = FState.Skipped; Interlocked.Add(ref j.DoneBytes, f.Size); return; }
      if (c == Conflict.Rename) { dst = Unique(dst); f.Dst = dst; }
      else if (c == Conflict.RenameOld) File.Move(dst, Unique(dst));
      else File.SetAttributes(dst, FileAttributes.Normal);
    }
    if (mode == Mode.Move && f.PartialBytes == 0 && string.Equals(Path.GetPathRoot(f.Src), Path.GetPathRoot(dst), StringComparison.OrdinalIgnoreCase)) {
      if (File.Exists(dst)) File.Delete(dst); File.Move(f.Src, dst); Interlocked.Add(ref j.DoneBytes, f.Size); f.State = FState.OK; return;
    }
    if (j.O.FreeSpace) {
      long free = -1, old = 0; try { free = FreeBytes(Path.GetPathRoot(dst)); if (File.Exists(dst)) old = new FileInfo(dst).Length; } catch { }
      if (free >= 0 && free + old < f.Size) throw new IOException($"No cabe en el destino: ocupa {Fmt(f.Size)} y quedan {Fmt(free)} libres");
      if (f.Size > uint.MaxValue && Fat32(dst)) throw new IOException("El destino tiene formato FAT32 y no admite archivos de 4 GB o más");
    }
    j.Phase = mode == Mode.Move ? "Moviendo" : "Copiando";
    f.SrcHash = CopyData(j, f, dst);
    if (f.SrcHash == null) { f.State = FState.Skipped; j.L("Saltado: " + f.Src); return; }
    if (j.O.Times) { File.SetCreationTimeUtc(dst, File.GetCreationTimeUtc(f.Src)); File.SetLastWriteTimeUtc(dst, f.MTime); }
    if (j.O.Acl) try { File.SetAccessControl(dst, File.GetAccessControl(f.Src)); } catch (Exception e) { j.L("ACL: " + e.Message); }
    if (j.O.Attrs) File.SetAttributes(dst, File.GetAttributes(f.Src));
    f.State = FState.OK;
    if (j.O.Verify) {
      j.Phase = "Verificando"; f.DstHash = HashFile(j, f, dst, false);
      if (f.Skip) j.L("Verificación saltada: " + f.Src); else f.State = f.DstHash == f.SrcHash ? FState.Verified : FState.Mismatch;
    }
    if (mode == Mode.Move && f.State != FState.Mismatch) { File.SetAttributes(f.Src, FileAttributes.Normal); File.Delete(f.Src); }
  }

  static bool Fat32(string path) { try { return new DriveInfo(Path.GetPathRoot(path)).DriveFormat == "FAT32"; } catch { return false; } }

  static string CopyData(Job j, FItem f, string dst) {
    int bs = j.O.Buffer; bool aborted = false, touched = false; string hash; long written = 0;
    try {
    using (var h = MakeHash(j.O.Hash)) {
      var wo = j.O.SysCache ? FileOptions.SequentialScan : FileOptions.WriteThrough;
      using (var src = new FileStream(f.Src, FileMode.Open, FileAccess.Read, FileShare.ReadWrite | FileShare.Delete, 1, FileOptions.SequentialScan))
      using (var ds = new FileStream(dst, f.PartialBytes > 0 ? FileMode.OpenOrCreate : FileMode.Create, FileAccess.Write, FileShare.None, 1, wo)) {
        touched = true;
        var b = new[] { new byte[bs], new byte[bs] }; int i = 0; Task w = Task.FromResult(0); int n;
        // Reanudar un archivo a medias: rehash del tramo ya copiado y continuar desde ahí
        long start = Math.Min(f.PartialBytes, Math.Min(ds.Length, src.Length)); start -= start % bs;
        if (start > 0) {
          j.L($"Reanudando {f.Rel} desde {Fmt(start)}");
          while (src.Position < start && (n = src.Read(b[0], 0, (int)Math.Min(bs, start - src.Position))) > 0) { if (j.Cancel) throw new OperationCanceledException(); h.TransformBlock(b[0], 0, n, null, 0); Interlocked.Add(ref j.DoneBytes, n); Interlocked.Add(ref f.CurBytes, n); }
          ds.Position = start; written = start;
        } else if (f.Size > 0) ds.SetLength(f.Size);
        f.PartialBytes = 0;
        while ((n = src.Read(b[i], 0, bs)) > 0) {
          if (j.Cancel || f.Skip) { aborted = true; break; }
          // en pausa también se atiende Saltar/Detener al momento
          while (!j.Gate.Wait(100)) if (j.Cancel || f.Skip) break;
          if (j.Cancel || f.Skip) { aborted = true; break; }
          w.Wait(); if (w != null) written = ds.Position;
          var buf = b[i]; var len = n;
          // hash y escritura en paralelo mientras se lee el siguiente bloque
          w = Task.WhenAll(Task.Run(() => h.TransformBlock(buf, 0, len, null, 0)), ds.WriteAsync(buf, 0, len));
          Interlocked.Add(ref j.DoneBytes, n); Interlocked.Add(ref f.CurBytes, n); i ^= 1;
        }
        w.Wait(); written = ds.Position;
        if (!aborted) ds.SetLength(src.Length);
        else if (!j.Cancel) try { ds.SetLength(0); } catch { } // saltado: no esperar a vaciar al disco lo que ya no sirve
        h.TransformFinalBlock(new byte[0], 0, 0); hash = Hex(h.Hash);
      }
    }
    } catch (OperationCanceledException) { throw; }
    catch { if (touched) try { File.Delete(dst); } catch { } throw; }
    if (aborted) {
      if (j.Cancel) { f.PartialBytes = written; f.State = FState.Pending; Interlocked.Add(ref j.DoneBytes, -f.CurBytes); throw new OperationCanceledException(); }
      try { File.Delete(dst); } catch { } Interlocked.Add(ref j.DoneBytes, f.Size - f.CurBytes); return null;
    }
    return hash;
  }

  public static string HashFile(Job j, FItem f, string p, bool count) {
    using (var h = MakeHash(j.O.Hash))
    using (var s = new FileStream(p, FileMode.Open, FileAccess.Read, FileShare.ReadWrite, 4096, FileOptions.SequentialScan)) {
      var b = new byte[j.O.Buffer]; int n; f.CurBytes = 0;
      while ((n = s.Read(b, 0, b.Length)) > 0) {
        if (j.Cancel) throw new OperationCanceledException(); if (f.Skip) { if (count) Interlocked.Add(ref j.DoneBytes, s.Length - s.Position); break; }
        while (!j.Gate.Wait(100)) if (j.Cancel || f.Skip) break;
        if (j.Cancel) throw new OperationCanceledException(); if (f.Skip) { if (count) Interlocked.Add(ref j.DoneBytes, s.Length - s.Position + n); break; }
        h.TransformBlock(b, 0, n, null, 0); Interlocked.Add(ref f.CurBytes, n); if (count) Interlocked.Add(ref j.DoneBytes, n);
      }
      h.TransformFinalBlock(new byte[0], 0, 0); return Hex(h.Hash);
    }
  }

  public static string SaveChecksum(Job j) {
    var dir = j.Target ?? Path.GetDirectoryName(j.Sources.First());
    var p = Path.Combine(dir, $"FlashCopy_{DateTime.Now:yyyyMMdd_HHmmss}.{j.O.Hash.ToLower()}");
    File.WriteAllLines(p, j.Files.Where(f => !f.IsDir && f.SrcHash != null).Select(f => $"{f.SrcHash.ToLower()} *{f.Rel}"));
    j.L("Checksums guardados en " + p); return p;
  }

  public static string ExportHtml(Job j, string path) {
    path = path ?? Path.Combine(Environment.GetFolderPath(Environment.SpecialFolder.MyDocuments), $"FlashCopy_informe_{DateTime.Now:yyyyMMdd_HHmmss}.html");
    var sb = new StringBuilder("<!doctype html><meta charset=utf-8><title>Informe FlashCopy</title><style>body{font:13px Segoe UI;background:#202020;color:#ddd}td,th{padding:4px 10px;text-align:left}tr:nth-child(even){background:#2a2a2a}.bad{color:#f66}.ok{color:#6d6}</style>");
    sb.Append($"<h2>{j.Title}</h2><p>Origen: {string.Join(", ", j.Sources)}<br>Destino: {j.Target}<br>Inicio: {j.Start} · Fin: {j.End} · Hash: {j.O.Hash}</p><table><tr><th>Estado</th><th>Archivo</th><th>Tamaño</th><th>Hash origen</th><th>Hash destino</th></tr>");
    foreach (var f in j.Files.Where(x => !x.IsDir)) sb.Append($"<tr><td class={(f.State == FState.Failed || f.State == FState.Mismatch ? "bad" : "ok")}>{f.State}</td><td>{System.Net.WebUtility.HtmlEncode(f.Src)}</td><td>{Fmt(f.Size)}</td><td>{f.SrcHash}</td><td>{f.DstHash}</td></tr>");
    File.WriteAllText(path, sb.Append("</table>").ToString()); j.L("Informe guardado en " + path); return path;
  }
}
}
