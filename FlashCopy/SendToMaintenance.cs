using System; using System.Collections.Generic; using System.IO; using System.Linq;
namespace FlashCopy {
public static class SendToMaintenance {
  // Explorer enumerates unknown extensions too: no backups may remain in SendTo.
  public static void NativeDocuments(string menu, string backup, bool on) {
    Directory.CreateDirectory(menu); Directory.CreateDirectory(backup);
    if (on) {
      foreach (var file in Directory.GetFiles(menu).Where(p => Path.GetFileName(p).IndexOf(".mydocs", StringComparison.OrdinalIgnoreCase) >= 0)) {
        var name = Path.GetFileName(file).Replace(".flashcopy", "");
        var saved = Path.Combine(backup, name);
        if (!File.Exists(saved)) File.Move(file, saved); else File.Delete(file);
      }
    } else {
      foreach (var file in Directory.GetFiles(backup, "*.mydocs")) {
        var restored = Path.Combine(menu, Path.GetFileName(file));
        if (!File.Exists(restored)) File.Move(file, restored);
      }
    }
  }
  public static List<string> ObsoleteLinks(IEnumerable<string> owned, IEnumerable<string> current) {
    var keep = new HashSet<string>(current, StringComparer.OrdinalIgnoreCase);
    return owned.Distinct(StringComparer.OrdinalIgnoreCase).Where(n => !keep.Contains(n) && Path.GetFileName(n) == n).ToList();
  }
}
}