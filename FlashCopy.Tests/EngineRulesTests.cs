using System;
using System.Collections.Generic;
using System.IO;
using System.Linq;
using System.Threading;
using FlashCopy;

static class EngineRulesTests {
  static void Assert(bool value, string message) { if (!value) throw new Exception(message); Console.WriteLine("OK: " + message); }

  static Job MakeJob(string root, bool multi) {
    string src = Path.Combine(root, "src"), dst = Path.Combine(root, "dst-" + multi);
    Directory.CreateDirectory(src); Directory.CreateDirectory(dst);
    var job = new Job { Target = dst, Mode = Mode.Copy, O = new Opts { Multi = multi, Verify = true, FreeSpace = false, Times = false, Attrs = false, Buffer = 64 * 1024 } };
    var data = new byte[4 * 1024 * 1024];
    for (int i = 0; i < 6; i++) {
      string path = Path.Combine(src, "archivo-" + i + ".bin");
      for (int k = 0; k < data.Length; k++) data[k] = (byte)(i * 31 + k);
      File.WriteAllBytes(path, data);
      job.Files.Add(new FItem { Src = path, Rel = Path.GetFileName(path), Size = data.Length, MTime = File.GetLastWriteTimeUtc(path) });
    }
    job.Total = job.Files.Sum(x => x.Size); return job;
  }

  static int CopyAndMeasure(Job job) {
    int maxActive = 0;
    var monitor = new Thread(() => { while (!job.Done) { lock (job.Files) maxActive = Math.Max(maxActive, job.Active.Count); Thread.Sleep(1); } });
    monitor.Start(); Engine.Run(job); monitor.Join();
    Assert(job.Count(FState.Failed, FState.Mismatch) == 0, "ningún archivo falla o cambia al copiar");
    Assert(job.Count(FState.Verified) == 6, "los seis archivos quedan verificados");
    foreach (var f in job.Files) {
      string target = Path.Combine(job.Target, f.Rel);
      Assert(File.Exists(target) && new FileInfo(target).Length == f.Size, f.Rel + " conserva su tamaño");
      Assert(File.ReadAllBytes(f.Src).SequenceEqual(File.ReadAllBytes(target)), f.Rel + " conserva todo su contenido");
    }
    return maxActive;
  }

  static void SortRules() {
    var files = new List<FItem> {
      new FItem { Src = @"C:\origen\z.txt", Rel = "z.txt", Dst = @"D:\z.txt", Size = 10, MTime = new DateTime(2025, 1, 1) },
      new FItem { Src = @"C:\origen\a.txt", Rel = "a.txt", Dst = @"D:\a.txt", Size = 2, MTime = new DateTime(2026, 1, 1) }
    };
    Engine.SortFiles(files, x => x.Size); Assert(files[0].Size == 2 && files[1].Size == 10, "tamaño ascendente es numérico: 2 antes que 10");
    Engine.SortFiles(files, x => x.Size, true); Assert(files[0].Size == 10, "tamaño descendente pone primero el archivo grande");
    Engine.SortFiles(files, x => x.MTime, true); Assert(files[0].MTime.Year == 2026, "fecha descendente pone primero el archivo reciente");
    Engine.SortFiles(files, x => x.Dst); Assert(files[0].Dst == @"D:\a.txt", "destino se ordena por su ruta completa");
    Engine.SortFiles(files, x => x.Src); Assert(files[0].Src == @"C:\origen\a.txt", "origen se ordena por su ruta completa");
  }

  static int Main() {
    string root = Path.Combine(Path.GetTempPath(), "FlashCopyTests-" + Guid.NewGuid().ToString("N")); Directory.CreateDirectory(root);
    try {
      Assert(new Opts().Multi, "multihilo está activado por defecto");
      SortRules();
      int one = CopyAndMeasure(MakeJob(Path.Combine(root, "single"), false));
      Assert(one == 1, "modo de un hilo procesa solo un archivo a la vez");
      int many = CopyAndMeasure(MakeJob(Path.Combine(root, "parallel"), true));
      Assert(many >= 2, "multihilo procesa realmente varios archivos a la vez (máximo observado: " + many + ")");
      Console.WriteLine("Todas las pruebas han pasado."); return 0;
    } catch (Exception ex) { Console.Error.WriteLine(ex); return 1; }
    finally { try { Directory.Delete(root, true); } catch { } }
  }
}
