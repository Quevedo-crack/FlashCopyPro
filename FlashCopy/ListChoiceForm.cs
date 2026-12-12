using System; using System.Collections.Generic; using System.Drawing; using System.Linq; using System.Windows.Forms;
namespace FlashCopy {
public class ListChoiceForm : DarkForm {
  public Job Choice; public bool NewList;
  public ListChoiceForm(List<Job> jobs, Job selected) {
    Text = "¿A qué lista añadir los archivos?"; StartPosition = FormStartPosition.CenterParent;
    ClientSize = new Size(T.S(620), T.S(190)); FormBorderStyle = FormBorderStyle.FixedDialog; MaximizeBox = false; MinimizeBox = false;
    var label = new Header("Lista existente") { Location = new Point(T.S(20), T.S(20)) }; Controls.Add(label);
    var combo = new FCombo(jobs.Select(j => $"Lista {j.Id} · {j.Title} · {j.ModeName} · {j.Target ?? "Sin destino"}").ToArray()) { Location = new Point(T.S(20), T.S(52)), Size = new Size(T.S(580), T.S(30)), DropDownWidth = T.S(900) };
    combo.SelectedIndex = Math.Max(0, jobs.IndexOf(selected)); Controls.Add(combo);
    var add = new FButton("Añadir a esta lista") { Primary = true, Bounds = new Rectangle(T.S(20), T.S(125), T.S(200), T.S(36)) };
    var create = new FButton("Crear lista nueva") { Bounds = new Rectangle(T.S(235), T.S(125), T.S(180), T.S(36)) };
    var cancel = new FButton("Cancelar") { Bounds = new Rectangle(T.S(430), T.S(125), T.S(170), T.S(36)) };
    add.Click += (s, e) => { if (combo.SelectedIndex < 0) return; Choice = jobs[combo.SelectedIndex]; DialogResult = DialogResult.OK; };
    create.Click += (s, e) => { NewList = true; DialogResult = DialogResult.OK; };
    cancel.Click += (s, e) => { DialogResult = DialogResult.Cancel; };
    Controls.AddRange(new Control[] { add, create, cancel });
  }
}
}