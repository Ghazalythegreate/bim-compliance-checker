using System.Diagnostics;
using System.Drawing;
using System.Windows.Forms;
using Autodesk.AutoCAD.ApplicationServices;
using BimChecker.Core.Fixes;
using Application = System.Windows.Forms.Application;

namespace BimFix.Civil3D
{
    /// <summary>One window: the Excel, the list of what will change and what is skipped, and one button to apply it.</summary>
    internal sealed class FixWindow : Form
    {
        private static readonly Color Muted = Color.FromArgb(0x52, 0x60, 0x6D), Bad = Color.FromArgb(0xB4, 0x23, 0x18), Good = Color.FromArgb(0x1E, 0x7B, 0x34);

        private readonly Document _doc;
        private readonly TextBox _file = new TextBox { ReadOnly = true, Dock = DockStyle.Fill, BackColor = SystemColors.Window };
        private readonly Button _browse = new Button { Text = "Choose the Excel...", AutoSize = true };
        private readonly Label _head = new Label { AutoSize = true, Margin = new Padding(3, 10, 3, 2) };
        private readonly Label _notes = new Label { AutoSize = true, ForeColor = Muted, Margin = new Padding(3, 0, 3, 8) };
        private readonly DataGridView _grid = new DataGridView
        {
            Dock = DockStyle.Fill, ReadOnly = true, AllowUserToAddRows = false, AllowUserToDeleteRows = false, AllowUserToResizeRows = false, RowHeadersVisible = false,
            SelectionMode = DataGridViewSelectionMode.FullRowSelect, BackgroundColor = SystemColors.Window, BorderStyle = BorderStyle.FixedSingle,
            AutoSizeColumnsMode = DataGridViewAutoSizeColumnsMode.Fill, CellBorderStyle = DataGridViewCellBorderStyle.SingleHorizontal,
        };
        private readonly CheckBox _onlySkipped = new CheckBox { Text = "Show only what is skipped or failed", AutoSize = true, Margin = new Padding(3, 8, 20, 3) };
        private readonly Button _results = new Button { Text = "Open the results", AutoSize = true, Visible = false };
        private readonly Button _apply = new Button { Text = "Apply", AutoSize = true, Enabled = false };
        private readonly Button _close = new Button { Text = "Close", AutoSize = true, DialogResult = DialogResult.Cancel };
        private FixPlan? _plan;
        private string? _saved;

        /// <summary>Something in the drawing was changed.</summary>
        public bool Changed { get; private set; }

        public FixWindow(Document doc)
        {
            _doc = doc;
            Text = $"{Plugin.Tool} - {Path.GetFileName(doc.Name)}";
            Font = SystemFonts.MessageBoxFont;
            AutoScaleMode = AutoScaleMode.Font;
            StartPosition = FormStartPosition.CenterParent;
            Size = new Size(1180, 700);
            MinimumSize = new Size(760, 420);
            ShowInTaskbar = false;
            MinimizeBox = false;
            _head.Font = _apply.Font = new Font(Font, FontStyle.Bold);
            foreach (var (name, weight) in new[] { ("Result", 9), ("What", 9), ("Object", 9), ("Name", 18), ("Field", 14), ("Value now", 20), ("New value", 20), ("Note", 32) })
                _grid.Columns.Add(new DataGridViewTextBoxColumn { HeaderText = name, FillWeight = weight, SortMode = DataGridViewColumnSortMode.Automatic });

            var top = new TableLayoutPanel { Dock = DockStyle.Top, AutoSize = true, ColumnCount = 2 };
            top.ColumnStyles.Add(new ColumnStyle(SizeType.Percent, 100));
            top.ColumnStyles.Add(new ColumnStyle(SizeType.AutoSize));
            top.Controls.Add(_file, 0, 0);
            top.Controls.Add(_browse, 1, 0);
            var bottom = new FlowLayoutPanel { Dock = DockStyle.Fill, AutoSize = true, FlowDirection = FlowDirection.RightToLeft };
            bottom.Controls.AddRange(new Control[] { _close, _apply, _results, _onlySkipped });
            var all = new TableLayoutPanel { Dock = DockStyle.Fill, ColumnCount = 1, Padding = new Padding(12) };
            all.RowStyles.Add(new RowStyle(SizeType.AutoSize));
            all.RowStyles.Add(new RowStyle(SizeType.AutoSize));
            all.RowStyles.Add(new RowStyle(SizeType.AutoSize));
            all.RowStyles.Add(new RowStyle(SizeType.Percent, 100));
            all.RowStyles.Add(new RowStyle(SizeType.AutoSize));
            foreach (var c in new Control[] { top, _head, _notes, _grid, bottom }) all.Controls.Add(c);
            Controls.Add(all);
            CancelButton = _close;
            Resize += (s, e) => Wrap();
            Wrap();

            _head.Text = "Choose the findings Excel that was ticked for this model.";
            _notes.Text = "Nothing changes until you press Apply. You see every change first.";
            _browse.Click += (s, e) => Choose();
            _apply.Click += (s, e) => Apply();
            _onlySkipped.CheckedChanged += (s, e) => Fill();
            _results.Click += (s, e) => { try { Process.Start(new ProcessStartInfo(_saved!) { UseShellExecute = true }); } catch (Exception ex) { MessageBox.Show(this, ex.Message, "BIM Fix"); } };
        }

        private void Wrap() => _head.MaximumSize = _notes.MaximumSize = new Size(Math.Max(200, ClientSize.Width - 40), 0);

        private void Choose()
        {
            using var dlg = new OpenFileDialog { Title = "The findings Excel, ticked by the modeler", Filter = "Excel (*.xlsx)|*.xlsx" };
            try { dlg.InitialDirectory = _file.Text.Length > 0 ? Path.GetDirectoryName(_file.Text) : Path.GetDirectoryName(_doc.Name); } catch (ArgumentException) { }
            if (dlg.ShowDialog(this) != DialogResult.OK) return;
            _file.Text = dlg.FileName;
            _plan = null;
            _saved = null;
            _results.Visible = false;
            try
            {
                UseWaitCursor = true;
                Application.DoEvents();
                var excel = FixWorkbook.Read(dlg.FileName);
                using var tr = _doc.Database.TransactionManager.StartTransaction();
                // Another Excel than this model's is refused before the drawing is read.
                var name = Path.GetFileName(_doc.Name);
                _plan = FixPlan.Make(excel, excel.IsFor(name) ? new Drawing(_doc.Database, tr).Read(excel, name) : new FixModel { FileName = name });
                tr.Commit();
                // Excel keeps this little file while the workbook is open: ticks that are not saved cannot be read.
                if (File.Exists(Path.Combine(Path.GetDirectoryName(dlg.FileName) ?? "", "~$" + Path.GetFileName(dlg.FileName))))
                    _plan.Notes.Insert(0, "The Excel is still open: only what was saved in it is read. Save it and choose it again if a tick is missing.");
                if (_doc.IsReadOnly) _plan.Notes.Insert(0, "The model is open read-only: changes can only be saved under another name.");
            }
            catch (Exception ex)
            {
                Plugin.Log("Reading: " + ex);
                _plan = null;
                Show(ex.Message, "", Bad);
            }
            finally { UseWaitCursor = false; }
            if (_plan is not null) Before();
            Fill();
        }

        private void Show(string head, string notes, Color? color = null) { _head.Text = head; _head.ForeColor = color ?? SystemColors.ControlText; _notes.Text = notes; }

        private void Before()
        {
            int ready = _plan!.Ready, skipped = _plan.Steps.Count - ready;
            _apply.Enabled = ready > 0;
            _apply.Text = ready > 0 ? $"Apply {ready} change{(ready == 1 ? "" : "s")}" : "Apply";
            if (_plan.Stop is not null) Show(_plan.Stop, "", Bad);
            else if (_plan.Steps.Count == 0) Show("No row of this Excel has Yes under 'Apply?'.", string.Join("\n", _plan.Notes));
            else Show($"{ready} will change, {skipped} skipped, {_plan.NotTicked} not ticked.", string.Join("\n", _plan.Notes.Concat(new[] { "The model is not saved by this tool." })));
        }

        private void Fill()
        {
            _grid.Rows.Clear();
            if (_plan is null) { _apply.Enabled = false; return; }
            var rows = new List<DataGridViewRow>();
            foreach (var s in _plan.Steps.OrderBy(s => s.Row.No))
            {
                bool off = s.State is FixState.Skipped or FixState.Failed;
                if (_onlySkipped.Checked && !off) continue;
                var row = new DataGridViewRow();
                row.CreateCells(_grid, FixRun.Word(s), s.Row.What, s.Row.Object, s.Row.Name, s.Row.Field, s.Row.Now.Length == 0 ? FixWorkbook.Empty : s.Row.Now, s.Row.New, s.Note);
                row.Cells[0].Style.ForeColor = off ? Bad : s.State == FixState.Done ? Good : SystemColors.ControlText;
                foreach (DataGridViewCell c in row.Cells) c.ToolTipText = c.Value?.ToString();
                rows.Add(row);
            }
            _grid.Rows.AddRange(rows.ToArray());
        }

        private void Apply()
        {
            if (_plan is null || _plan.Ready == 0) return;
            _apply.Enabled = _browse.Enabled = _close.Enabled = false;
            UseWaitCursor = true;
            try
            {
                int all = _plan.Ready;
                using (_doc.LockDocument())
                using (var tr = _doc.Database.TransactionManager.StartTransaction())
                {
                    FixRun.Apply(_plan, new Drawing(_doc.Database, tr), n => { if (n % 25 == 0) { _head.Text = $"{n} of {all}..."; _head.Refresh(); } });
                    tr.Commit();
                }
                Changed = _plan.Steps.Any(s => s.State == FixState.Done);
            }
            catch (Exception ex)
            {
                // The one transaction was not committed: the drawing is as it was.
                Plugin.Log("Applying: " + ex);
                foreach (var s in _plan.Steps.Where(s => s.State is FixState.Done or FixState.Ready)) { s.State = FixState.Failed; s.Note = "Nothing was changed: " + ex.Message; }
            }
            finally { UseWaitCursor = false; _browse.Enabled = _close.Enabled = true; }
            int done = _plan.Steps.Count(s => s.State == FixState.Done), failed = _plan.Steps.Count(s => s.State == FixState.Failed);
            var notes = new List<string>(_plan.Notes);
            if (done > 0) notes.Add("Check the model, then save it. One Undo (Ctrl+Z) after closing this window takes everything back.");
            notes.Add(SaveResults());
            _apply.Text = "Applied";
            Show($"{done} done, {failed} failed, {_plan.Steps.Count - done - failed} skipped.", string.Join("\n", notes), failed > 0 ? Bad : done > 0 ? Good : (Color?)null);
            _results.Visible = _saved is not null;
            Fill();
        }

        /// <summary>Beside the Excel; in Documents when that folder cannot be written.</summary>
        private string SaveResults()
        {
            var at = DateTime.Now;
            var name = $"{Path.GetFileNameWithoutExtension(_file.Text)} - applied {at:yyyy-MM-dd HHmmss}.xlsx";
            foreach (var folder in new[] { Path.GetDirectoryName(_file.Text), Environment.GetFolderPath(Environment.SpecialFolder.MyDocuments) })
            {
                if (string.IsNullOrEmpty(folder)) continue;
                try
                {
                    var path = Path.Combine(folder!, name);
                    FixRun.SaveResults(path, _plan!, Path.GetFileNameWithoutExtension(_doc.Name), Path.GetFileName(_file.Text), Environment.UserName, at, Plugin.Tool);
                    _saved = path;
                    return "The result of each row is in " + path;
                }
                catch (Exception ex) { Plugin.Log("Results: " + ex.Message); }
            }
            return "The results could not be written to an Excel. They are only in this list.";
        }
    }
}
