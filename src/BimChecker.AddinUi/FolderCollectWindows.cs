using System;
using System.Collections.Generic;
using System.Drawing;
using System.IO;
using System.Linq;
using System.Threading;
using System.Windows.Forms;
using BimChecker.Core.Reference;

namespace BimChecker.AddinUi
{
    /// <summary>"Collect from a folder", step 1: the folder and which of its models to read.</summary>
    public sealed class FolderPickWindow : Form
    {
        private readonly TextBox _folder = new TextBox { Dock = DockStyle.Fill };
        private readonly CheckBox _sub = new CheckBox { Text = "Include subfolders", AutoSize = true, Anchor = AnchorStyles.Left };
        private readonly CheckedListBox _list = new CheckedListBox { Dock = DockStyle.Fill, CheckOnClick = true, IntegralHeight = false, HorizontalScrollbar = true };
        private readonly Label _status = new Label { Dock = DockStyle.Fill, AutoEllipsis = true, TextAlign = ContentAlignment.MiddleLeft, ForeColor = Color.FromArgb(0x52, 0x60, 0x6D) };
        private readonly Button _start = new Button { Text = "Collect", Width = 130, Height = 32, Enabled = false };
        private readonly Button _close = new Button { Text = "Cancel", Width = 90, Height = 32, DialogResult = DialogResult.Cancel };
        private List<string> _files = new List<string>();
        private string _listed = "";

        /// <summary>Where the runs are kept: never in the models' own folder.</summary>
        public static string RunsFolder => Path.Combine(Environment.GetFolderPath(Environment.SpecialFolder.MyDocuments), "BIM Checker", "Reference models");

        /// <summary>The run to do, set when the window closes with OK.</summary>
        public ReferenceRun? Run { get; private set; }

        public FolderPickWindow()
        {
            Text = "Collect reference models from a folder - version " + BimChecker.Core.ToolVersion.Number;
            StartPosition = FormStartPosition.CenterParent;
            Size = new Size(900, 600);
            MinimumSize = new Size(700, 420);
            Font = SystemFonts.MessageBoxFont ?? Font;
            ShowIcon = false;
            CancelButton = _close;
            _start.Font = new Font(Font, FontStyle.Bold);

            var intro = new Label
            {
                Dock = DockStyle.Top, Height = 54,
                Text = "Civil 3D opens each ticked model read-only, one after the other, reads it and closes it without saving. Civil 3D is busy " +
                       "while this runs; you can stop at any time and go on later. Afterwards one table shows what was read, and you confirm the network types.",
            };
            var browse = new Button { Text = "Browse...", Width = 90, Height = 27 };
            var top = new TableLayoutPanel { Dock = DockStyle.Top, Height = 38, ColumnCount = 4 };
            top.ColumnStyles.Add(new ColumnStyle(SizeType.AutoSize));
            top.ColumnStyles.Add(new ColumnStyle(SizeType.Percent, 100));
            top.ColumnStyles.Add(new ColumnStyle(SizeType.AutoSize));
            top.ColumnStyles.Add(new ColumnStyle(SizeType.AutoSize));
            top.Controls.Add(new Label { Text = "Folder with the models:", AutoSize = true, Anchor = AnchorStyles.Left }, 0, 0);
            top.Controls.Add(_folder, 1, 0);
            top.Controls.Add(browse, 2, 0);
            top.Controls.Add(_sub, 3, 0);
            var bottom = new TableLayoutPanel { Dock = DockStyle.Bottom, Height = 46, ColumnCount = 3, Padding = new Padding(0, 6, 0, 0) };
            bottom.ColumnStyles.Add(new ColumnStyle(SizeType.Percent, 100));
            bottom.ColumnStyles.Add(new ColumnStyle(SizeType.AutoSize));
            bottom.ColumnStyles.Add(new ColumnStyle(SizeType.AutoSize));
            bottom.Controls.Add(_status, 0, 0);
            bottom.Controls.Add(_start, 1, 0);
            bottom.Controls.Add(_close, 2, 0);
            var body = new Panel { Dock = DockStyle.Fill, Padding = new Padding(14) };
            body.Controls.Add(_list);
            body.Controls.Add(top);
            body.Controls.Add(intro);
            body.Controls.Add(bottom);
            Controls.Add(body);

            var s = AddinSettings.Load();
            _folder.Text = s.CollectFolder ?? "";
            _sub.Checked = s.CollectSubfolders;
            browse.Click += (o, e) =>
            {
                using var dlg = new FolderBrowserDialog { Description = "Folder with the Civil 3D models", ShowNewFolderButton = false };
                if (Directory.Exists(_folder.Text)) dlg.SelectedPath = _folder.Text;
                if (dlg.ShowDialog(this) == DialogResult.OK) { _folder.Text = dlg.SelectedPath; Fill(); }
            };
            _folder.Leave += (o, e) => { if (Folder != _listed) Fill(); };
            _sub.CheckedChanged += (o, e) => Fill();
            _list.ItemCheck += (o, e) => { if (IsHandleCreated) BeginInvoke(new Action(Count)); };
            _start.Click += (o, e) => Go();
            Shown += (o, e) => { if (Folder.Length > 0) Fill(); else _status.Text = "Browse to the folder with the models."; };
        }

        private string Folder => _folder.Text.Trim().Trim('"');

        private void Fill()
        {
            _listed = Folder;
            _list.Items.Clear();
            _files = new List<string>();
            if (!Directory.Exists(_listed)) { _status.Text = "This folder was not found."; _start.Enabled = false; return; }
            Cursor = Cursors.WaitCursor;
            try
            {
                _files = ReferenceRun.FindModels(_listed, _sub.Checked, text => AddinSettings.Log("Collect from folder, not opened: " + text));
                var root = _listed.TrimEnd('\\', '/');
                foreach (var f in _files) _list.Items.Add(f.Length > root.Length ? f.Substring(root.Length).TrimStart('\\', '/') : f, true);
            }
            finally { Cursor = Cursors.Default; }
            Count();
        }

        private void Count()
        {
            var n = _list.CheckedIndices.Count;
            _start.Enabled = n > 0;
            _status.Text = _files.Count == 0 ? "There is no DWG in this folder." : $"{n} of {_files.Count} model(s) ticked. Untick any plain drawings.";
        }

        private void Go()
        {
            if (Folder != _listed) { Fill(); return; }
            var files = _list.CheckedIndices.Cast<int>().Select(i => _files[i]).ToList();
            if (files.Count == 0) return;
            var s = AddinSettings.Load();
            s.CollectFolder = _listed;
            s.CollectSubfolders = _sub.Checked;
            s.Save();
            try
            {
                var old = ReferenceRun.FindUnfinished(RunsFolder, _listed);
                var read = old?.Models.Count(m => m.State != ReferenceRunItem.WaitingState) ?? 0;
                if (old is not null && read > 0)
                {
                    var answer = MessageBox.Show(this, $"You started on this folder on {old.StartedAt:d MMMM HH:mm} and {read} model(s) were already done.\n\n" +
                        "Yes: go on from there (models changed since are read again).\nNo: read everything again.", Text, MessageBoxButtons.YesNoCancel, MessageBoxIcon.Question);
                    if (answer == DialogResult.Cancel) return;
                    if (answer == DialogResult.Yes) { old.Continue(files); Run = old; }
                }
                Run ??= ReferenceRun.Start(RunsFolder, _listed, files);
            }
            catch (Exception ex)
            {
                AddinSettings.Log("Collect from folder, start: " + ex);
                MessageBox.Show(this, "Could not start: " + ex.Message, Text, MessageBoxButtons.OK, MessageBoxIcon.Warning);
                return;
            }
            DialogResult = DialogResult.OK;
            Close();
        }
    }

    /// <summary>
    /// Step 2: a small window with the progress and a Stop button. It runs on its own thread, so Stop works while
    /// Civil 3D is busy opening a file.
    /// </summary>
    public sealed class RunProgress : IDisposable
    {
        private readonly Thread _thread;
        private readonly ManualResetEventSlim _ready = new ManualResetEventSlim();
        private Form? _form;
        private Label? _head, _text;
        private ProgressBar? _bar;
        private volatile bool _stop;

        public bool StopPressed => _stop;

        private readonly string _title, _unit;
        private readonly bool _taskbar;

        /// <param name="unit">What one step is: "Model" or "File".</param>
        /// <param name="taskbar">Show it in the taskbar: for the app, which has no other window while it checks.</param>
        public RunProgress(string title = "Collecting reference models", string unit = "Model", bool taskbar = false)
        {
            _taskbar = taskbar;
            _title = title;
            _unit = unit;
            _thread = new Thread(Loop) { IsBackground = true, Name = "BIM checker progress" };
            _thread.SetApartmentState(ApartmentState.STA);
            _thread.Start();
            _ready.Wait(5000);
        }

        private void Loop()
        {
            try
            {
                var form = new Form
                {
                    Text = _title, FormBorderStyle = FormBorderStyle.FixedDialog, ControlBox = false, ShowInTaskbar = _taskbar,
                    TopMost = true, StartPosition = FormStartPosition.Manual, ClientSize = new Size(440, 136), Font = SystemFonts.MessageBoxFont,
                };
                // Bottom right, so that a message from Civil 3D in the middle of the screen is not covered.
                var area = Screen.PrimaryScreen?.WorkingArea ?? new Rectangle(0, 0, 1280, 720);
                form.Location = new Point(area.Right - form.Width - 16, area.Bottom - form.Height - 16);
                _head = new Label { Left = 14, Top = 12, Width = 412, Height = 20, AutoEllipsis = true, Font = new Font(form.Font!, FontStyle.Bold) };
                _text = new Label { Left = 14, Top = 34, Width = 412, Height = 20, AutoEllipsis = true };
                _bar = new ProgressBar { Left = 14, Top = 60, Width = 412, Height = 16 };
                var stop = new Button { Left = 326, Top = 92, Width = 100, Height = 30, Text = "Stop" };
                stop.Click += (s, e) => { _stop = true; stop.Enabled = false; stop.Text = "Stopping..."; };
                form.Controls.AddRange(new Control[] { _head, _text, _bar, stop });
                form.Shown += (s, e) => _ready.Set();
                _form = form;
                Application.Run(form);
            }
            catch (Exception ex) { AddinSettings.Log("Progress window: " + ex); }
            finally { _ready.Set(); }
        }

        public void Tell(int number, int of, string model, string text) => Do(() =>
        {
            _head!.Text = $"{_unit} {number} of {of}: {model}";
            _text!.Text = text;
            _bar!.Maximum = Math.Max(1, of);
            _bar.Value = Math.Min(_bar.Maximum, number - 1);
        });

        private void Do(Action action)
        {
            try { if (_form is { IsHandleCreated: true, IsDisposed: false }) _form.BeginInvoke(action); }
            catch (Exception) { /* the window is closing */ }
        }

        public void Dispose()
        {
            Do(() => _form!.Close());
            _thread.Join(3000);
        }
    }

    /// <summary>
    /// Step 3: one table with every model (what was read, approved or with problems) and one with all their networks
    /// (the type to confirm), and one file to save.
    /// </summary>
    public sealed class FolderResultWindow : Form
    {
        private static readonly Color Muted = Color.FromArgb(0x52, 0x60, 0x6D);
        private static readonly Color Bad = Color.FromArgb(0xB4, 0x23, 0x18);
        private static readonly Color Warn = Color.FromArgb(0xB5, 0x47, 0x08);
        private static readonly Color Pick = Color.FromArgb(0xFF, 0xF4, 0xD6);
        private static readonly string[] Choices = { "", "Approved", "With problems", "Leave out" };
        private static readonly string[] ChoiceIds = { "", "approved", "problems", ReferenceRunItem.LeftOut };

        private readonly ReferenceRun _run;
        private readonly DataGridView _models = Grid();
        private readonly DataGridView _networks = Grid();
        private readonly TextBox _notes = new TextBox { Dock = DockStyle.Bottom, Height = 62, Multiline = true, ReadOnly = true, ScrollBars = ScrollBars.Vertical, BackColor = SystemColors.Window };
        private readonly Label _status = new Label { Dock = DockStyle.Top, Height = 44, ForeColor = Muted };
        private readonly Button _save = new Button { Text = "Save all in one file...", Width = 180, Height = 32 };
        private readonly Button _approve = new Button { Text = "Mark the rest as approved", Width = 190, Height = 32 };
        private readonly Button _close = new Button { Text = "Close", Width = 90, Height = 32, DialogResult = DialogResult.Cancel };

        public FolderResultWindow(ReferenceRun run)
        {
            _run = run;
            Text = "Collect reference models - " + run.SourceFolder;
            StartPosition = FormStartPosition.CenterScreen;
            Size = new Size(1240, 780);
            MinimumSize = new Size(960, 560);
            Font = SystemFonts.MessageBoxFont ?? Font;
            ShowIcon = false;
            CancelButton = _close;
            _save.Font = new Font(Font, FontStyle.Bold);

            Column(_models, "Model", "Model", 250);
            Column(_models, "Result", "Result", 150);
            foreach (var (n, h) in new[] { ("Pipes", "Pipes"), ("Structures", "Structures"), ("Pressure", "Pressure parts"), ("Alignments", "Alignments"), ("Surfaces", "Surfaces"), ("Refs", "Data refs") })
            {
                Column(_models, n, h, 80);
                _models.Columns[n]!.DefaultCellStyle.Alignment = DataGridViewContentAlignment.MiddleRight;
            }
            var choice = new DataGridViewComboBoxColumn { Name = "Status", HeaderText = "This model is", Width = 130, FlatStyle = FlatStyle.Flat };
            foreach (var c in Choices) choice.Items.Add(c);
            _models.Columns.Add(choice);
            _models.Columns.Add(new DataGridViewTextBoxColumn { Name = "Comment", HeaderText = "Comment (optional)", AutoSizeMode = DataGridViewAutoSizeColumnMode.Fill });

            Column(_networks, "Model", "Model", 230);
            Column(_networks, "Network", "Network", 230);
            Column(_networks, "Kind", "Kind", 75);
            Column(_networks, "Parts", "Parts", 60);
            _networks.Columns["Parts"]!.DefaultCellStyle.Alignment = DataGridViewContentAlignment.MiddleRight;
            var type = new DataGridViewComboBoxColumn { Name = "Type", HeaderText = "Network type (check this)", Width = 190, FlatStyle = FlatStyle.Flat };
            type.Items.Add("");
            foreach (var t in NetworkTypes.All) type.Items.Add(t.Name);
            _networks.Columns.Add(type);
            _networks.Columns.Add(new DataGridViewTextBoxColumn { Name = "Why", HeaderText = "Why this type was suggested", ReadOnly = true, AutoSizeMode = DataGridViewAutoSizeColumnMode.Fill });

            var split = new SplitContainer { Dock = DockStyle.Fill, Orientation = Orientation.Horizontal, SplitterWidth = 8 };
            split.Panel1.Controls.Add(_models);
            split.Panel1.Controls.Add(_notes);
            split.Panel1.Controls.Add(Head("Models: what was read, and whether each one is a good example"));
            split.Panel2.Controls.Add(_networks);
            split.Panel2.Controls.Add(Head("Networks of all models: check the type, and pick it in the yellow cells"));
            bool set = false;
            split.SizeChanged += (s, e) => { if (!set && split.Height > 300) { set = true; try { split.SplitterDistance = split.Height / 2; } catch (Exception) { } } };

            var bottom = new FlowLayoutPanel { Dock = DockStyle.Bottom, AutoSize = true, FlowDirection = FlowDirection.RightToLeft, Padding = new Padding(0, 10, 0, 0) };
            bottom.Controls.Add(_close);
            bottom.Controls.Add(_save);
            bottom.Controls.Add(_approve);
            var body = new Panel { Dock = DockStyle.Fill, Padding = new Padding(14) };
            body.Controls.Add(split);
            body.Controls.Add(_status);
            body.Controls.Add(bottom);
            Controls.Add(body);

            FillTables();
            _models.SelectionChanged += (s, e) => ShowNotes();
            _approve.Click += (s, e) =>
            {
                _models.EndEdit();
                foreach (DataGridViewRow r in _models.Rows)
                    if (((ReferenceRunItem)r.Tag!).State == ReferenceRunItem.ReadState && string.IsNullOrEmpty(r.Cells["Status"].Value as string)) r.Cells["Status"].Value = "Approved";
            };
            _save.Click += (s, e) => Save();
            Shown += (s, e) => ShowNotes();
            FormClosing += (s, e) => { try { Take(); _run.Write(); } catch (Exception ex) { AddinSettings.Log("Collect from folder, keep choices: " + ex); } };
        }

        private static DataGridView Grid()
        {
            var g = new DataGridView
            {
                Dock = DockStyle.Fill, AllowUserToAddRows = false, AllowUserToDeleteRows = false, AllowUserToResizeRows = false, RowHeadersVisible = false,
                SelectionMode = DataGridViewSelectionMode.CellSelect, MultiSelect = false, BackgroundColor = SystemColors.Window, BorderStyle = BorderStyle.FixedSingle,
                EditMode = DataGridViewEditMode.EditOnEnter,
            };
            g.DataError += (s, e) => e.ThrowException = false;
            return g;
        }

        private static void Column(DataGridView g, string name, string header, int width) =>
            g.Columns.Add(new DataGridViewTextBoxColumn { Name = name, HeaderText = header, Width = width, ReadOnly = true });

        private Label Head(string text) => new Label { Text = text, Dock = DockStyle.Top, Height = 24, Font = new Font(Font, FontStyle.Bold) };

        private void FillTables()
        {
            foreach (var m in _run.Models)
            {
                bool read = m.State == ReferenceRunItem.ReadState;
                object N(int n) => read ? n.ToString() : "";
                int i = _models.Rows.Add(m.Name, m.ResultText, N(m.Pipes), N(m.Structures), N(m.PressureParts), N(m.Alignments), N(m.Surfaces),
                    read ? (m.BrokenReferences > 0 ? $"{m.References} ({m.BrokenReferences} broken)" : m.References.ToString()) : "",
                    Choices[Math.Max(0, Array.IndexOf(ChoiceIds, m.Status))], m.Comment ?? "");
                var row = _models.Rows[i];
                row.Tag = m;
                row.Cells["Result"].Style.ForeColor = m.State == ReferenceRunItem.FailedState ? Bad : m.ResultText == "Read" ? SystemColors.WindowText : Warn;
                if (!read) { row.Cells["Status"].ReadOnly = true; row.Cells["Comment"].ReadOnly = true; continue; }
                foreach (var n in m.Networks)
                {
                    int k = _networks.Rows.Add(m.Name, n.Name, n.Kind == "pressure" ? "Pressure" : "Pipe", n.PartCount, n.Type is null ? "" : NetworkTypes.NameOf(n.Type),
                        n.SuggestedReason + (n.Voltage is null ? "" : $" Voltage: {n.Voltage}."));
                    _networks.Rows[k].Tag = n;
                    if (n.Type is null) _networks.Rows[k].Cells["Type"].Style.BackColor = Pick;
                }
            }
            int done = _run.Models.Count(m => m.State == ReferenceRunItem.ReadState), failed = _run.Models.Count(m => m.State == ReferenceRunItem.FailedState);
            int empty = _run.Models.Sum(m => m.Networks.Count(n => n.Type is null));
            _status.Text = $"{done} of {_run.Models.Count} model(s) read." + (failed > 0 ? $" {failed} could not be read (red)." : "") +
                           (_run.Waiting > 0 ? $" {_run.Waiting} not read yet: close this window and collect the same folder again to go on." : "") +
                           (empty > 0 ? $" {empty} network(s) need a type." : "") + "\nClick a model to see its notes below the table.";
            _save.Enabled = _approve.Enabled = done > 0;
        }

        private void ShowNotes()
        {
            if (_models.CurrentRow?.Tag is not ReferenceRunItem m) return;
            _notes.Text = m.Name + ": " + (m.Error ?? (m.Notes.Count > 0 ? string.Join("\r\n", m.Notes) : m.State == ReferenceRunItem.ReadState ? "read without notes." : "not read yet."));
        }

        /// <summary>Takes the choices in the tables into the run.</summary>
        private void Take()
        {
            _models.EndEdit();
            _networks.EndEdit();
            foreach (DataGridViewRow r in _models.Rows)
            {
                var m = (ReferenceRunItem)r.Tag!;
                m.Status = ChoiceIds[Math.Max(0, Array.IndexOf(Choices, r.Cells["Status"].Value as string ?? ""))];
                m.Comment = r.Cells["Comment"].Value as string;
            }
            foreach (DataGridViewRow r in _networks.Rows)
                ((RefNetwork)r.Tag!).Type = NetworkTypes.All.FirstOrDefault(t => t.Name == r.Cells["Type"].Value as string)?.Id;
        }

        private void Save()
        {
            Take();
            var use = _run.Models.Where(m => m.State == ReferenceRunItem.ReadState && m.Status != ReferenceRunItem.LeftOut).ToList();
            if (use.Count == 0) { MessageBox.Show(this, "Every model is left out, so there is nothing to save.", "Collect reference models", MessageBoxButtons.OK, MessageBoxIcon.Information); return; }
            int unsaid = use.Count(m => m.Status.Length == 0), types = use.Sum(m => m.Networks.Count(n => n.Type is null));
            var open = new List<string>();
            if (unsaid > 0) open.Add($"{unsaid} model(s) are not marked as approved or with problems");
            if (types > 0) open.Add($"{types} network(s) have no type");
            if (_run.Waiting > 0) open.Add($"{_run.Waiting} model(s) are not read yet");
            if (open.Count > 0 && MessageBox.Show(this, string.Join(", ", open) + ".\n\nSave anyway? What is not marked is not used for learning.",
                    "Collect reference models", MessageBoxButtons.YesNo, MessageBoxIcon.Question) != DialogResult.Yes) return;
            using var dialog = new SaveFileDialog
            {
                Title = "Save the reference models", Filter = "Reference models (*.zip)|*.zip",
                FileName = ReferencePackage.SafeFileName(new DirectoryInfo(_run.SourceFolder).Name) + " - reference models.zip",
                InitialDirectory = FolderPickWindow.RunsFolder,
            };
            if (dialog.ShowDialog(this) != DialogResult.OK) return;
            Cursor = Cursors.WaitCursor;
            try
            {
                var n = _run.SaveAll(dialog.FileName);
                _status.ForeColor = SystemColors.WindowText;
                _status.Text = $"Saved {n} model(s) in one file: {dialog.FileName}\nSend this file. The drawings themselves are not in it.";
            }
            catch (Exception ex)
            {
                AddinSettings.Log("Save reference models: " + ex);
                MessageBox.Show(this, "Could not save the file: " + ex.Message, "Collect reference models", MessageBoxButtons.OK, MessageBoxIcon.Warning);
            }
            finally { Cursor = Cursors.Default; }
        }
    }
}
