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

  // Lo que se añade a una lista con destino propio va a donde se pegó, no al destino de la lista
  static void OwnDestinationRules(string root) {
    string src = Path.Combine(root, "od-src"), d1 = Path.Combine(root, "od-lista"), d2 = Path.Combine(root, "od-pegado");
    foreach (var d in new[] { src, d1, d2 }) Directory.CreateDirectory(d);
    string a = Path.Combine(src, "a.bin"), b = Path.Combine(src, "b.bin"), c = Path.Combine(src, "c.bin");
    foreach (var f in new[] { a, b, c }) File.WriteAllBytes(f, new byte[100000]);
    var job = new Job { Target = d1, Mode = Mode.Copy, O = new Opts { Multi = false, FreeSpace = false, Times = false, Attrs = false } };
    Engine.AddSources(job, new[] { a }); Engine.Run(job);
    Engine.AppendSources(job, new[] { b }, d2, Mode.Copy);
    Engine.AppendSources(job, new[] { c }, d2, Mode.Move);
    Assert(!job.Done && job.Files.Count == 3, "añadir a una lista terminada la deja pendiente de continuar");
    Engine.Run(job, true);
    Assert(File.Exists(Path.Combine(d1, "a.bin")), "el archivo original de la lista va al destino de la lista");
    Assert(File.Exists(Path.Combine(d2, "b.bin")) && !File.Exists(Path.Combine(d1, "b.bin")), "el archivo añadido va a la carpeta donde se pegó, no al destino de la lista");
    Assert(File.Exists(b), "el archivo añadido como copia sigue en su origen");
    Assert(File.Exists(Path.Combine(d2, "c.bin")) && !File.Exists(c) && File.Exists(a), "el archivo cortado y pegado se mueve aunque la lista sea de copia, sin mover los demás");
    var same = new Job { Target = d1, Mode = Mode.Copy }; Engine.AppendSources(same, new[] { b }, d1 + "\\", Mode.Copy);
    Assert(same.Files[0].Target == null && same.Files[0].OwnMode == null, "si se pega en el mismo destino de la lista no cambia nada");
  }

  // Saltar responde enseguida aunque la lista esté en pausa, y no deja restos en el destino
  static void SkipWhilePaused(string root) {
    var job = MakeJob(Path.Combine(root, "skip"), false); job.O.Verify = false;
    var t = new Thread(() => Engine.Run(job)) { IsBackground = true }; t.Start();
    FItem cur = null;
    for (int i = 0; i < 2000 && cur == null && !job.Done; i++) {
      lock (job.Files) cur = job.Active.FirstOrDefault(); if (cur == null) { Thread.Sleep(1); continue; }
      job.Gate.Reset(); Thread.Sleep(250); if (cur.State != FState.Working) { cur = null; job.Gate.Set(); }
    }
    Assert(cur != null && job.Paused, "la lista en pausa tiene un archivo en curso");
    var sw = System.Diagnostics.Stopwatch.StartNew(); cur.Skip = true;
    while (cur.State == FState.Working && sw.ElapsedMilliseconds < 5000) Thread.Sleep(5);
    Assert(cur.State == FState.Skipped && sw.ElapsedMilliseconds < 1000, "saltar un archivo en pausa tarda menos de un segundo");
    Assert(!File.Exists(Path.Combine(job.Target, cur.Rel)), "el archivo saltado no deja un trozo en el destino");
    job.Gate.Set(); t.Join();
    Assert(job.Count(FState.OK) == 5 && job.Count(FState.Skipped) == 1, "al reanudar se copian los demás y solo falta el saltado");
  }

  // Si no cabe se pregunta; al cancelar no se copia nada y al copiar lo que quepa el resto queda como fallido sin restos
  static void SpaceRules(string root) {
    string src = Path.Combine(root, "sp-src"), dst = Path.Combine(root, "sp-dst"); Directory.CreateDirectory(src); Directory.CreateDirectory(dst);
    var names = new[] { "1.bin", "2.bin", "3.bin" }; foreach (var n in names) File.WriteAllBytes(Path.Combine(src, n), new byte[100000]);
    var job = new Job { Target = dst, Mode = Mode.Copy, O = new Opts { Multi = false, Times = false, Attrs = false } };
    Engine.AddSources(job, names.Select(n => Path.Combine(src, n)));
    Engine.FreeBytes = r => 250000 - Directory.GetFiles(dst).Sum(f => new FileInfo(f).Length);
    long need = 0, free = 0; int asked = 0; var answer = SpaceChoice.Cancel;
    Engine.AskSpace = (j, r, n, f) => { asked++; need = n; free = f; return answer; };
    try {
      Engine.Run(job);
      Assert(asked == 1 && need == 300000 && free == 250000, "si no cabe se avisa con lo que hace falta (300000) y lo libre (250000)");
      Assert(job.Stopped && Directory.GetFiles(dst).Length == 0 && job.Count(FState.Pending) == 3, "al cancelar no se copia nada y la lista queda lista para reanudar");
      answer = SpaceChoice.Fit; Engine.Run(job, true);
      Assert(asked == 2 && job.Count(FState.Verified) == 2 && job.Count(FState.Failed) == 1, "al copiar lo que quepa entran dos archivos y el tercero queda como fallido");
      var bad = job.Files.Single(f => f.State == FState.Failed);
      Assert(bad.Error.StartsWith("No cabe en el destino") && !File.Exists(Path.Combine(dst, bad.Rel)), "el archivo que no cabe lo dice en su fila y no deja restos en el destino");
      var ok = new Job { Target = dst, Mode = Mode.Copy, O = new Opts { Multi = false, Times = false, Attrs = false, Conflict = Conflict.Overwrite } }; Engine.AddSources(ok, new[] { Path.Combine(src, "1.bin") }); Engine.FreeBytes = r => 100000; Engine.Run(ok);
      Assert(asked == 2 && ok.Count(FState.Verified) == 1, "si cabe justo no se pregunta nada");
      string other = Path.Combine(root, "sp-other"); Directory.CreateDirectory(other);
      var changed = new Job { Target = dst, Mode = Mode.Copy, O = new Opts { Multi = false, Times = false, Attrs = false } };
      Engine.AddSources(changed, new[] { Path.Combine(src, "3.bin") }); Engine.FreeBytes = r => changed.Target == other ? 100000 : 0;
      Engine.AskSpace = (j, r, n, f) => { j.Target = other; return SpaceChoice.Retry; }; Engine.Run(changed);
      Assert(changed.Count(FState.Verified) == 1 && File.Exists(Path.Combine(other, "3.bin")), "elegir otro destino vuelve a comprobar el espacio y copia en la carpeta nueva");
      var own = new Job { Target = dst, Mode = Mode.Copy }; Engine.AddSources(own, new[] { Path.Combine(src, "1.bin") });
      Engine.AppendSources(own, new[] { Path.Combine(src, "2.bin") }, other, Mode.Copy); Engine.FreeBytes = r => 150000;
      var deficit = Engine.Shortfall(own);
      Assert(deficit != null && deficit.Item2 == 200000 && deficit.Item3 == 150000, "dos destinos en la misma unidad comparten el espacio libre, no se comprueban como unidades distintas");

    } finally { Engine.FreeBytes = r => new DriveInfo(r).AvailableFreeSpace; Engine.AskSpace = null; Engine.Ask = null; }
  }

  // Las carpetas se crean al copiar sus archivos, no todas por adelantado; las vacías se crean al final
  static void FolderCreationRules(string root) {
    string src = Path.Combine(root, "fc-src", "arbol"), dst = Path.Combine(root, "fc-dst");
    foreach (var d in new[] { Path.Combine(src, "a"), Path.Combine(src, "b", "c"), Path.Combine(src, "vacia"), Path.Combine(dst, "arbol", "a") }) Directory.CreateDirectory(d);
    File.WriteAllBytes(Path.Combine(src, "a", "1.bin"), new byte[1000]); File.WriteAllBytes(Path.Combine(src, "b", "c", "2.bin"), new byte[2000]);
    File.WriteAllText(Path.Combine(dst, "arbol", "a", "1.bin"), "ya estaba");
    var job = new Job { Target = dst, Mode = Mode.Copy, O = new Opts { Multi = false, FreeSpace = false, Times = false, Attrs = false } };
    Engine.AddSources(job, new[] { src }); Engine.SortFiles(job.Files, f => f.Size);
    Assert(job.Files.Take(5).All(f => f.IsDir), "tras ordenar por tamaño las cinco carpetas quedan al principio de la lista");
    bool early = true; FItem shown = null;
    Engine.Ask = (j, f) => { early = Directory.Exists(Path.Combine(dst, "arbol", "b")) || Directory.Exists(Path.Combine(dst, "arbol", "vacia")); shown = j.Cur; return Tuple.Create(Conflict.Overwrite, false); };
    try { Engine.Run(job); } finally { Engine.Ask = null; }
    Assert(!early && shown != null && !shown.IsDir, "al copiar el primer archivo aún no se han creado las demás carpetas y lo que se muestra es un archivo");
    Assert(File.Exists(Path.Combine(dst, "arbol", "b", "c", "2.bin")) && Directory.Exists(Path.Combine(dst, "arbol", "vacia")), "al terminar están todas las carpetas, también la vacía");
    Assert(job.Files.Where(f => f.IsDir).All(f => f.State == FState.OK) && job.Processed == 2 && job.Count(FState.Verified) == 2, "las carpetas quedan marcadas como hechas y solo se cuentan los dos archivos");
  }

  // Al pasar a otra subcarpeta de la misma carpeta no se repite la cabecera de la carpeta común
  static void HeaderRules() {
    FItem D(string n) => new FItem { Src = n, Rel = n, IsDir = true }; FItem F(string n) => new FItem { Src = n, Rel = n };
    var p = D(@"D:\P"); var e = D(@"D:\P\E"); var x = F(@"D:\P\E\x"); var dr = D(@"D:\P\Dr"); var y = F(@"D:\P\Dr\y"); var z = F(@"D:\P\z");
    var v = Engine.GroupView(new List<FItem> { p, e, dr, x, y, z });
    Assert(v.Select(i => i.Real ?? i).SequenceEqual(new[] { p, e, x, dr, y, p, z }) && v[5] != p, "entre dos subcarpetas hermanas no se repite la carpeta común; al volver a ella sí aparece su cabecera");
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

  static void MoveRules() {
    FItem D(string n) => new FItem { Src = n, Rel = n, IsDir = true }; FItem F(string n) => new FItem { Src = n, Rel = n };
    var c1 = D("c1"); var a = F("c1\\a"); var b = F("c1\\b"); var c2 = D("c2"); var x = F("c2\\x"); var y = F("c2\\y");
    var L = new List<FItem> { c1, a, b, c2, x, y };
    Engine.MoveFiles(L, new HashSet<FItem> { x }, -1, 0, false);
    Assert(L.IndexOf(x) < L.IndexOf(b) && L.IndexOf(x) > L.IndexOf(a), "subir un archivo salta la cabecera de carpeta y queda encima del último archivo de la carpeta anterior");
    Engine.MoveFiles(L, new HashSet<FItem> { x }, 1, 0, false);
    Assert(L.IndexOf(x) > L.IndexOf(b) && L.IndexOf(x) < L.IndexOf(y), "bajar ese archivo lo devuelve detrás del último archivo de la carpeta anterior");
    Engine.MoveFiles(L, new HashSet<FItem> { a, b }, 1, 0, false);
    Assert(L.IndexOf(a) < L.IndexOf(b) && L.IndexOf(a) > L.IndexOf(x), "varios archivos seleccionados bajan juntos sin cambiar su orden");
    var L2 = new List<FItem> { c1, a, b }; a.State = FState.OK;
    Engine.MoveFiles(L2, new HashSet<FItem> { b }, -1, 0, true);
    Assert(L2.IndexOf(b) == 1 && a.State == FState.OK, "durante la copia se puede reordenar por encima de un archivo terminado sin reiniciarlo");
    Engine.MoveFiles(L, new HashSet<FItem> { y }, -2, 0, false); Assert(L[0] == y, "mover al principio lo pone el primero");
  }

  static void FolderSizeRules() {
    FItem D(string n) => new FItem { Src = n, Rel = n, IsDir = true }; FItem F(string n, long z) => new FItem { Src = n, Rel = n, Size = z };
    var r1 = F("raiz.bin", 50); var c1 = D("c1"); var a = F("c1\\a", 30); var b = F("c1\\b", 5); var s1 = D("c1\\sub"); var sx = F("c1\\sub\\x", 99); var sy = F("c1\\sub\\y", 1);
    var c2 = D("c2"); var p = F("c2\\p", 7); var q = F("c2\\q", 2); var r2 = F("raiz2.bin", 3);
    var L = new List<FItem> { r1, c1, a, b, s1, sx, sy, c2, p, q, r2 };
    Engine.SortWithinFolders(L, x => x.Size);
    Assert(L.IndexOf(c1) == 1 && L.IndexOf(s1) == 4 && L.IndexOf(c2) == 7, "ordenar por tamaño deja cada carpeta y subcarpeta en su sitio");
    Assert(L[2] == b && L[3] == a, "dentro de la carpeta 1 el pequeño va primero");
    Assert(L[5] == sy && L[6] == sx, "dentro de la subcarpeta el pequeño va primero");
    Assert(L[8] == q && L[9] == p, "dentro de la carpeta 2 el pequeño va primero");
    Assert(L[0] == r2 && L[10] == r1, "los archivos sueltos se ordenan entre ellos sin entrar en carpetas");
    Engine.SortWithinFolders(L, x => x.Size, true);
    Assert(L[2] == a && L[5] == sx && L[8] == p && L[0] == r1, "grandes primero también respeta las carpetas");
    Assert(L.Count == 11 && L.Distinct().Count() == 11, "no se pierde ni se duplica ningún archivo");
    var e = new List<FItem>(); Engine.SortWithinFolders(e, x => x.Size); Assert(e.Count == 0, "una lista vacía no falla");
    var t1 = F("c\\t1", 4); var t2 = F("c\\t2", 4); var T2 = new List<FItem> { D("c"), t1, t2 }; Engine.SortWithinFolders(T2, x => x.Size);
    Assert(T2[1] == t1 && T2[2] == t2, "con tamaños iguales se mantiene el orden que había");
    var M = new List<FItem> { c1, a, b, c2, p, q }; Engine.MoveFiles(M, new HashSet<FItem> { p }, -1, 0, false); Engine.SortWithinFolders(M, x => x.Size);
    Assert(M[2].Rel.StartsWith("c2") && M[5].Rel.StartsWith("c2") && M[1].Rel.StartsWith("c1") && M[4].Rel.StartsWith("c1"), "tras mover un archivo de carpeta 2 entre los de carpeta 1, ordenar mantiene esa estructura");
    var B = new List<FItem> { c1, a, b, c2, p, q }; a.State = FState.OK; b.State = FState.Pending;
    Engine.MoveFiles(B, new HashSet<FItem> { q }, -2, 2, true); Assert(B[0] == q && a.State == FState.OK, "subir al principio durante la copia llega al principio sin cambiar lo ya copiado");
    a.State = FState.Pending;
  }

  static void GroupRules() {
    FItem D(string n) => new FItem { Src = n, Rel = n, IsDir = true }; FItem F(string n, long z = 1) => new FItem { Src = n, Rel = n, Size = z };
    var c1 = D(@"D:\juego"); var a = F(@"D:\juego\a", 30); var s1 = D(@"D:\juego\datos"); var x = F(@"D:\juego\datos\x", 5); var s2 = D(@"D:\juego\datos\coches"); var y = F(@"D:\juego\datos\coches\y", 50);
    var c2 = D(@"D:\otro"); var p = F(@"D:\otro\p", 10);
    var L = new List<FItem> { c1, a, s1, x, s2, y, c2, p };
    var v = Engine.GroupView(L);
    Assert(v.SequenceEqual(new[] { c1, a, s1, x, s2, y, c2, p }), "sin mover nada la vista agrupada es la lista normal, sin cabeceras repetidas");
    Engine.MoveTo(L, new List<FItem> { p }, a, null, 0); v = Engine.GroupView(L);
    Assert(v.Select(i => i.Real ?? i).SequenceEqual(new[] { c1, a, c2, p, c1, s1, x, s2, y }), "un archivo de la carpeta 2 soltado tras un archivo de la carpeta 1 sale bajo su carpeta y luego vuelve toda la ruta de la carpeta 1");
    Assert(v[4].Real == c1 && v[4] != c1, "la carpeta 1 repetida es una cabecera que no se puede mover");
    Engine.MoveTo(L, new List<FItem> { y }, null, a, 0); v = Engine.GroupView(L);
    Assert(v.Take(4).Select(i => i.Real ?? i).SequenceEqual(new[] { c1, s1, s2, y }), "un archivo de una subcarpeta llevado arriba muestra toda su ruta desde la carpeta de origen");
    Engine.SortFiles(L, i => i.Size); v = Engine.GroupView(L);
    var files = v.Where(i => !i.IsDir).ToList();
    Assert(files.SequenceEqual(new[] { x, p, a, y }), "ordenar por tamaño de cada archivo los pone de menor a mayor");
    for (int k = 0; k < v.Count; k++) if (!v[k].IsDir) {
      var parent = v[k].Src.Substring(0, v[k].Src.LastIndexOf('\\')); int h = k - 1; while (h >= 0 && v[h].IsDir && !string.Equals(v[h].Src, parent, StringComparison.OrdinalIgnoreCase)) h--;
      Assert(h >= 0 && v[h].IsDir, v[k].Src + " aparece justo debajo de su carpeta real");
    }
    var yAt = v.IndexOf(y); Assert(v[yAt - 3] == a && (v[yAt - 2].Real ?? v[yAt - 2]) == s1 && (v[yAt - 1].Real ?? v[yAt - 1]) == s2, "tras un archivo de juego, el de juego\\datos\\coches muestra debajo las carpetas datos y coches");
    Assert(L.Count == 8 && L.Distinct().Count() == 8, "mover y ordenar no pierden ni duplican nada");
    var B = new List<FItem> { c1, a, s1, x }; a.State = FState.OK; Engine.MoveTo(B, new List<FItem> { x }, null, a, 2);
    Assert(B.IndexOf(x) < B.IndexOf(a) && a.State == FState.OK, "durante la copia se puede soltar por encima de lo ya copiado sin repetirlo"); a.State = FState.Pending;
  }

  static void SendToRules(string root) {
    string menu = Path.Combine(root, "SendTo"), backup = Path.Combine(root, "backup"); Directory.CreateDirectory(menu);
    File.WriteAllText(Path.Combine(menu, "Documents.mydocs"), "original");
    File.WriteAllText(Path.Combine(menu, "Documents.mydocs.flashcopy"), "original");
    File.WriteAllText(Path.Combine(menu, "Bluetooth.lnk"), "unrelated");
    SendToMaintenance.NativeDocuments(menu, backup, true);
    Assert(Directory.GetFiles(menu).Select(Path.GetFileName).SequenceEqual(new[] { "Bluetooth.lnk" }), "Enviar a no muestra ni Documentos nativo ni su copia de seguridad duplicada");
    SendToMaintenance.NativeDocuments(menu, backup, true);
    Assert(Directory.GetFiles(backup).Length == 1, "repetir la instalación no duplica la copia de seguridad de Documentos");
    SendToMaintenance.NativeDocuments(menu, backup, false);
    Assert(File.ReadAllText(Path.Combine(menu, "Documents.mydocs")) == "original", "desactivar la sustitución restaura Documentos sin modificar su contenido");
    Assert(File.ReadAllText(Path.Combine(menu, "Bluetooth.lnk")) == "unrelated", "se conservan los accesos de otros programas en Enviar a");
    var obsolete = SendToMaintenance.ObsoleteLinks(new[] { "Disco (C).lnk", "Disco (C).lnk", "USB viejo.lnk", "../otro.lnk" }, new[] { "disco (c).lnk" });
    Assert(obsolete.SequenceEqual(new[] { "USB viejo.lnk" }), "se elimina solo el acceso propio obsoleto, sin duplicados ni rutas ajenas");
  }

  static void ChoiceAndTrayRules() {
    var idle = new Job(); var waiting = new Job(); waiting.Files.Add(new FItem());
    var copying = new Job { Running = true, Total = 100, DoneBytes = 25 }; copying.Files.Add(new FItem());
    var paused = new Job { Running = true, Total = 100, DoneBytes = 75 }; paused.Files.Add(new FItem()); paused.Gate.Reset();
    var done = new Job { Done = true }; done.Files.Add(new FItem());
    var jobs = new List<Job> { idle, waiting, copying, paused, done };
    Assert(Engine.AdditionChoices(jobs).SequenceEqual(new[] { waiting, copying, paused }), "al añadir se ofrecen las listas existentes sin iniciar, copiando y en pausa, no una lista nueva por defecto");
    Assert(jobs.Count == 5, "consultar dónde añadir no crea ninguna lista");
    Assert(Engine.TrayJobs(jobs).SequenceEqual(new[] { copying, paused }) && copying.Pct == 25 && paused.Pct == 75, "dos copias muestran sus porcentajes individuales 25 y 75, incluida la pausada");
    copying.Running = false; copying.Done = true;
    Assert(Engine.TrayJobs(jobs).SequenceEqual(new[] { paused }), "al terminar una copia solo queda el porcentaje de la otra");
    paused.Running = false; paused.Done = true;
    Assert(Engine.TrayJobs(jobs).Count == 0, "al terminar la última copia no quedan porcentajes y se restaura el icono normal");
  }

  static void ActiveReorderRules() {
    var complete = new FItem { Src = "completed", State = FState.Verified }; var active = new FItem { Src = "active", State = FState.Working, CurBytes = 123 };
    var next = new FItem { Src = "next" }; var dir = new FItem { IsDir = true };
    var files = new List<FItem> { dir, complete, active, next };
    Engine.MoveFiles(files, new HashSet<FItem> { active }, 2, 3, true);
    Assert(files.Last() == active && active.State == FState.Working && active.CurBytes == 123, "el archivo que se está copiando se puede mover al final sin perder su progreso");
    Engine.MoveFiles(files, new HashSet<FItem> { active }, -2, 3, true);
    Assert(files[0] == active && active.State == FState.Working, "el archivo activo se puede llevar también al principio");
    Engine.MoveTo(files, new List<FItem> { next }, null, complete, 3);
    Assert(files.IndexOf(next) < files.IndexOf(complete) && complete.State == FState.Verified, "arrastrar durante la copia respeta el destino elegido sin deshacer la verificación");
    Engine.MoveFiles(files, new HashSet<FItem> { dir }, -2, 0, true);
    Assert(files[0] == active, "las cabeceras no se mueven aunque se incluyan en la selección");
  }

  static void AppendDuringCopy(string root, bool multi) {
    var job = MakeJob(root, multi); job.Gate.Reset();
    Exception error = null; var worker = new Thread(() => { try { Engine.Run(job); } catch (Exception e) { error = e; } }); worker.Start();
    try {
      Assert(SpinWait.SpinUntil(() => job.Running, 5000), "la copia alcanza el estado en pausa");
      string extra = Path.Combine(root, "extra.bin"); File.WriteAllBytes(extra, Enumerable.Range(0, 500000).Select(i => (byte)(i % 251)).ToArray());
      Engine.AppendSources(job, new[] { extra, extra });
      Assert(job.Files.Count == 7 && job.Paused && job.Running, "añadir a una copia en pausa mantiene la misma lista y no duplica el archivo");
      FItem added = job.Files.Last();
      lock (job.Files) Engine.MoveFiles(job.Files, new HashSet<FItem> { added }, -2, 4, true);
      Assert(job.Files[0] == added, "el archivo añadido en pausa se puede llevar al principio");
      job.Gate.Set();
      Assert(worker.Join(30000), "la copia ampliada termina sin bloquearse");
      if (error != null) throw error;
      Assert(job.Count(FState.Verified) == 7 && job.Processed == 7 && job.DoneBytes == job.Total, "los siete archivos se copian y verifican exactamente una vez");
      foreach (var f in job.Files) Assert(File.ReadAllBytes(f.Src).SequenceEqual(File.ReadAllBytes(Path.Combine(job.Target, f.Rel))), "añadir y reordenar conserva el contenido de " + f.Rel);
    } finally { job.Cancel = true; job.Gate.Set(); worker.Join(30000); }
  }

  static void AppendAndReorderActive(string root) {
    var job = MakeJob(root, false); var active = job.Files[0];
    File.WriteAllText(Path.Combine(job.Target, active.Rel), "conflict");
    var entered = new ManualResetEventSlim(false); var release = new ManualResetEventSlim(false);
    Engine.Ask = (j, f) => { entered.Set(); if (!release.Wait(30000)) throw new Exception("Tiempo agotado"); return Tuple.Create(Conflict.Overwrite, false); };
    Exception error = null; var worker = new Thread(() => { try { Engine.Run(job); } catch (Exception e) { error = e; } }); worker.Start();
    try {
      Assert(entered.Wait(5000), "una copia real alcanza un archivo activo");
      string extra = Path.Combine(root, "extra-active.bin"); File.WriteAllBytes(extra, new byte[] { 1, 3, 5, 7 });
      Engine.AppendSources(job, new[] { extra });
      lock (job.Files) Engine.MoveFiles(job.Files, new HashSet<FItem> { active }, 2, 5, true);
      Assert(job.Running && !job.Paused && job.Files.Last() == active && active.State == FState.Working, "se añade y se mueve el archivo activo durante la copia, sin crear otra lista");
      job.Gate.Reset(); lock (job.Files) Engine.MoveTo(job.Files, new List<FItem> { active }, null, job.Files[0], 5);
      Assert(job.Paused && job.Files[0] == active && active.State == FState.Working, "el mismo archivo activo se puede arrastrar al principio en pausa");
      lock (job.Files) Engine.SortFiles(job.Files, f => f.Size);
      Assert(job.Files[0].Size == 4 && active.State == FState.Working, "ordenar por tamaño durante una copia conserva el archivo activo");
      release.Set(); job.Gate.Set(); Assert(worker.Join(30000), "la copia reordenada termina"); if (error != null) throw error;
      Assert(job.Count(FState.Verified) == 7 && job.Processed == 7, "mover el archivo activo no provoca copias repetidas ni archivos omitidos");
      foreach (var f in job.Files) Assert(File.ReadAllBytes(f.Src).SequenceEqual(File.ReadAllBytes(Path.Combine(job.Target, f.Rel))), "la copia activa conserva " + f.Rel);
      string late = Path.Combine(root, "late.bin"); File.WriteAllBytes(late, new byte[] { 9, 8, 7 });
      Engine.AppendSources(job, new[] { late });
      Assert(!job.Done && job.Stopped && job.Files.Count == 8, "si la lista termina mientras se elige añadir, queda preparada para continuar sin reiniciar los anteriores");
      Engine.Run(job, true);
      Assert(job.Count(FState.Verified) == 8 && job.Processed == 1, "continuar una lista recién terminada copia solo el archivo añadido");
    } finally { release.Set(); job.Cancel = true; job.Gate.Set(); worker.Join(30000); Engine.Ask = null; entered.Dispose(); release.Dispose(); }
  }

  static int Main() {
    string root = Path.Combine(Path.GetTempPath(), "FlashCopyTests-" + Guid.NewGuid().ToString("N")); Directory.CreateDirectory(root);
    try {
      Assert(new Opts().Multi, "multihilo está activado por defecto");
      SortRules();
      MoveRules();
      FolderSizeRules();
      GroupRules();
      HeaderRules();
      SpaceRules(root);
      FolderCreationRules(root);
      SendToRules(root);
      ChoiceAndTrayRules();
      ActiveReorderRules();
      OwnDestinationRules(root);
      SkipWhilePaused(root);
      AppendDuringCopy(Path.Combine(root, "append-single"), false);
      AppendDuringCopy(Path.Combine(root, "append-multi"), true);
      AppendAndReorderActive(Path.Combine(root, "append-active"));
      int one = CopyAndMeasure(MakeJob(Path.Combine(root, "single"), false));
      Assert(one == 1, "modo de un hilo procesa solo un archivo a la vez");
      int many = CopyAndMeasure(MakeJob(Path.Combine(root, "parallel"), true));
      Assert(many >= 2, "multihilo procesa realmente varios archivos a la vez (máximo observado: " + many + ")");
      Console.WriteLine("Todas las pruebas han pasado."); return 0;
    } catch (Exception ex) { Console.Error.WriteLine(ex); return 1; }
    finally { try { Directory.Delete(root, true); } catch { } }
  }
}
