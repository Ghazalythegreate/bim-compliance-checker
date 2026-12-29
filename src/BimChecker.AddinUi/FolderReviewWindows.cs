using System;
using System.Collections.Generic;
using System.Diagnostics;
using System.Drawing;
using System.IO;
using System.Linq;
using System.Windows.Forms;
using BimChecker.Core;
using BimChecker.Core.Drawings;
using BimChecker.Core.Profiles;
using BimChecker.Core.Review;

namespace BimChecker.AddinUi
{
    /// <summary>What the person asked for with one of the other buttons of the BIM Check window; the add-in opens it after the window closes.</summary>
    public enum BimCheckNext { None, OpenModel, CollectModel, CollectFolder }

    /// <summary>
    /// The BIM Check window, the only one to start from: the folder with the files of the review, the MIDP, and which files
    /// to check. Its other buttons lead to the check of the open model and to collecting data.
    /// </summary>
    public sealed class FolderReviewPickWindow : Form
    {
        private const string Model = "Model", Drawing = "Drawing";
        private readonly string _product;
        private readonly string[] _extensions;
        private readonly TextBox _folder = new TextBox { Dock = DockStyle.Fill };
        private readonly TextBox _midp = new TextBox { Dock = DockStyle.Fill };
        private readonly CheckBox _sub = new CheckBox { Text = "Include subfolders", AutoSize = true, Anchor = AnchorStyles.Left };
        private readonly DataGridView _list = new DataGridView
        {
            Dock = DockStyle.Fill, AllowUserToAddRows = false, AllowUserToDeleteRows = false, AllowUserToResizeRows = false, RowHeadersVisible = false,
            BackgroundColor = SystemColors.Window, BorderStyle = BorderStyle.FixedSingle, EditMode = DataGridViewEditMode.EditOnEnter, MultiSelect = true,
        };
        private readonly Label _status = new Label { Dock = DockStyle.Fill, AutoEllipsis = true, TextAlign = ContentAlignment.MiddleLeft, ForeColor = Color.FromArgb(0x52, 0x60, 0x6D) };
        private readonly Button _start = new Button { Text = "Check files", Width = 130, Height = 32, Enabled = false };
        private readonly Button _close = new Button { Text = "Cancel", Width = 90, Height = 32, DialogResult = DialogResult.Cancel };
        private readonly Button _openModel = new Button { Text = "Check the open model...", Width = 180, Height = 30, Visible = false };
        private readonly Button _collect = new Button { Text = "Collect data...", Width = 130, Height = 30, Visible = false };
        private readonly Button _leftOut = new Button { Text = "Try left-out steps again", Width = 180, Height = 30, Visible = false };
        private string _listed = "";

        /// <summary>Another button than "Check files" was pressed: the add-in opens that after this window closes.</summary>
        public BimCheckNext Next { get; private set; }

        /// <summary>Where the runs and their Excels are kept: never in the folder with the files.</summary>
        public static string RunsFolder => Path.Combine(Environment.GetFolderPath(Environment.SpecialFolder.MyDocuments), "BIM Checker", "Reviews");
        public static string JustificationsFolder => Path.Combine(AddinSettings.Folder, "Justifications");

        /// <summary>The run and its checks, set when the window closes with OK.</summary>
        public FolderReview? Run { get; private set; }
        public ModelCheckSet? Checks { get; private set; }
        /// <summary>The extra drawing checks switched off in the Drawings tab.</summary>
        public List<string> DrawingChecksOff { get; } = AddinSettings.Load().DrawingChecksOff ?? new List<string>();

        /// <param name="product">"Civil 3D" or "Revit", for the texts.</param>
        /// <param name="extensions">What this product can check: ".dwg" and ".pdf", or ".rvt".</param>
        /// <param name="openModel">Show the buttons "Check the open model" and "Collect data" (Civil 3D).</param>
        /// <param name="modelIsOpen">A model is open now: without one, those buttons only offer what works on a folder.</param>
        public FolderReviewPickWindow(string product, string[] extensions, bool openModel = false, bool modelIsOpen = true)
        {
            void Leave(BimCheckNext next) { Next = next; DialogResult = DialogResult.Cancel; Close(); }
            _openModel.Visible = openModel;
            _openModel.Enabled = modelIsOpen;
            _openModel.Click += (o, e) => Leave(BimCheckNext.OpenModel);
            _collect.Visible = openModel;
            var collectMenu = new ContextMenuStrip();
            var fromModel = collectMenu.Items.Add("From the open model...");
            fromModel.Enabled = modelIsOpen;
            fromModel.Click += (o, e) => Leave(BimCheckNext.CollectModel);
            collectMenu.Items.Add("From a folder of models...").Click += (o, e) => Leave(BimCheckNext.CollectFolder);
            _collect.Click += (o, e) => collectMenu.Show(_collect, new Point(0, _collect.Height));
            ShowLeftOut();
            _leftOut.Click += (o, e) => ForgetLeftOut(product);
            _product = product;
            _extensions = extensions;
            Text = "BIM compliance checker - version " + ToolVersion.Number;
            StartPosition = FormStartPosition.CenterScreen;
            Size = new Size(940, 640);
            MinimumSize = new Size(720, 460);
            Font = SystemFonts.MessageBoxFont ?? Font;
            ShowIcon = false;
            CancelButton = _close;
            _start.Font = new Font(Font, FontStyle.Bold);
            // The exports are compared for Civil 3D models only.
            bool exports = extensions.Contains(".dwg");

            var intro = new Label
            {
                Dock = DockStyle.Top, Height = exports ? 104 : 84,
                Text = "1.  Pick the folder with the files to check" + (exports ? " (models, drawings, and each model's NWC and IFC with the same file name)." : ".") + "\n" +
                       "2.  Press \"Check files\". " + product + " opens each model read-only, checks it and closes it without saving.\n" +
                       "3.  Read the results per file" + (exports ? ": splash screen, model, graphical, non-graphical, exports." : ": splash screen, model, graphical, non-graphical.") + " Tick what goes into the comment.\n" +
                       (exports ? "The column \"NWC / IFC\" shows which models will also be compared with their exports." : ""),
            };
            Button Browse(EventHandler click) { var b = new Button { Text = "Browse...", Width = 90, Height = 27 }; b.Click += click; return b; }
            var top = new TableLayoutPanel { Dock = DockStyle.Top, Height = 74, ColumnCount = 4, RowCount = 2 };
            top.ColumnStyles.Add(new ColumnStyle(SizeType.AutoSize));
            top.ColumnStyles.Add(new ColumnStyle(SizeType.Percent, 100));
            top.ColumnStyles.Add(new ColumnStyle(SizeType.AutoSize));
            top.ColumnStyles.Add(new ColumnStyle(SizeType.AutoSize));
            top.Controls.Add(new Label { Text = "Folder with the files:", AutoSize = true, Anchor = AnchorStyles.Left }, 0, 0);
            top.Controls.Add(_folder, 1, 0);
            top.Controls.Add(Browse((o, e) => PickFolder()), 2, 0);
            top.Controls.Add(_sub, 3, 0);
            top.Controls.Add(new Label { Text = "MIDP export:", AutoSize = true, Anchor = AnchorStyles.Left }, 0, 1);
            top.Controls.Add(_midp, 1, 1);
            top.Controls.Add(Browse((o, e) => PickMidp()), 2, 1);

            _list.Columns.Add(new DataGridViewCheckBoxColumn { Name = "Use", HeaderText = "Check", Width = 55 });
            _list.Columns.Add(new DataGridViewTextBoxColumn { Name = "File", HeaderText = "File", ReadOnly = true, AutoSizeMode = DataGridViewAutoSizeColumnMode.Fill });
            var type = new DataGridViewComboBoxColumn { Name = "Type", HeaderText = "Checked as", Width = 130, FlatStyle = FlatStyle.Flat };
            type.Items.AddRange(Model, Drawing);
            _list.Columns.Add(type);
            _list.Columns.Add(new DataGridViewTextBoxColumn { Name = "Exports", HeaderText = "NWC / IFC", ReadOnly = true, Width = 150, Visible = exports });
            _list.DataError += (s, e) => e.ThrowException = false;

            // Two rows: what the window says, then the other things it can open (left) and the main button (right).
            var bottom = new TableLayoutPanel { Dock = DockStyle.Bottom, Height = 84, ColumnCount = 2, RowCount = 2, Padding = new Padding(0, 6, 0, 0) };
            bottom.ColumnStyles.Add(new ColumnStyle(SizeType.Percent, 100));
            bottom.ColumnStyles.Add(new ColumnStyle(SizeType.AutoSize));
            bottom.RowStyles.Add(new RowStyle(SizeType.Percent, 100));
            bottom.RowStyles.Add(new RowStyle(SizeType.Absolute, 40));
            bottom.Controls.Add(_status, 0, 0);
            bottom.SetColumnSpan(_status, 2);
            var others = new FlowLayoutPanel { Dock = DockStyle.Fill, FlowDirection = FlowDirection.LeftToRight, WrapContents = false, Margin = new Padding(0) };
            others.Controls.Add(_openModel);
            others.Controls.Add(_collect);
            others.Controls.Add(_leftOut);
            var main = new FlowLayoutPanel { Dock = DockStyle.Fill, FlowDirection = FlowDirection.LeftToRight, WrapContents = false, AutoSize = true, Margin = new Padding(0) };
            main.Controls.Add(_start);
            main.Controls.Add(_close);
            bottom.Controls.Add(others, 0, 1);
            bottom.Controls.Add(main, 1, 1);
            var tips = new ToolTip();
            tips.SetToolTip(_openModel, "Checks only the model that is open now, with a tab per check, so you can zoom to a problem while fixing it.");
            tips.SetToolTip(_collect, "Saves the geometry and network types of the open model, or of every model in a folder, as reference data. Read-only.");
            tips.SetToolTip(_leftOut, "Some steps are left out on some files because " + product + " closed by itself during them. This lists them and lets you try them again.");
            // Above the list: tick or untick every file at once, or only the models or only the drawings.
            var ticks = new FlowLayoutPanel { Dock = DockStyle.Top, Height = 34, FlowDirection = FlowDirection.LeftToRight, WrapContents = false, Padding = new Padding(0, 0, 0, 4) };
            Button Tick(string text, int width, Func<bool, bool> use, string tip)
            {
                var b = new Button { Text = text, Width = width, Height = 26, Margin = new Padding(0, 0, 6, 0) };
                b.Click += (o, e) => TickRows(use);
                tips.SetToolTip(b, tip);
                ticks.Controls.Add(b);
                return b;
            }
            Tick("Tick all", 80, drawing => true, "Ticks every file in the list.");
            Tick("Untick all", 90, drawing => false, "Unticks every file in the list. Then tick the ones you want.");
            if (_extensions.Contains(".dwg") || _extensions.Contains(".pdf"))
            {
                Tick("Models only", 100, drawing => !drawing, "Ticks the files checked as a model and unticks the drawings.");
                Tick("Drawings only", 105, drawing => drawing, "Ticks the files checked as a drawing and unticks the models.");
            }
            ticks.Controls.Add(new Label { Text = "Several rows: select them (Shift or Ctrl + click on the file names) and press the space bar.", AutoSize = true, ForeColor = Color.FromArgb(0x52, 0x60, 0x6D), Margin = new Padding(8, 6, 0, 0) });
            var body = new Panel { Dock = DockStyle.Fill, Padding = new Padding(14) };
            body.Controls.Add(_list);
            body.Controls.Add(ticks);
            body.Controls.Add(top);
            body.Controls.Add(intro);
            body.Controls.Add(bottom);
            Controls.Add(body);

            var s0 = AddinSettings.Load();
            _folder.Text = s0.ReviewFolder ?? "";
            _sub.Checked = s0.ReviewSubfolders;
            _midp.Text = s0.RegisterPath ?? "";
            _folder.Leave += (o, e) => { if (Folder != _listed) Fill(); };
            _sub.CheckedChanged += (o, e) => Fill();
            _list.CurrentCellDirtyStateChanged += (o, e) => { if (_list.IsCurrentCellDirty) _list.CommitEdit(DataGridViewDataErrorContexts.Commit); };
            _list.CellValueChanged += (o, e) => Count();
            // Space bar on several selected rows: all of them get the opposite of the first one's tick.
            _list.KeyDown += (o, e) =>
            {
                if (e.KeyCode != Keys.Space) return;
                var rows = _list.SelectedCells.Cast<DataGridViewCell>().Select(c => c.OwningRow).Distinct().ToList();
                if (rows.Count < 2) return;
                bool to = !(rows[0].Cells["Use"].Value is true);
                _list.EndEdit();
                foreach (var r in rows) r.Cells["Use"].Value = to;
                e.Handled = e.SuppressKeyPress = true;
                Count();
            };
            _start.Click += (o, e) => Go();
            Shown += (o, e) => { if (Folder.Length > 0) Fill(); else _status.Text = "Browse to the folder with the files."; };
        }

        private void ShowLeftOut()
        {
            int n = StepTrace.Memory.All().Count;
            _leftOut.Visible = n > 0;
            _leftOut.Text = $"Try left-out steps again ({n})";
        }

        private void ForgetLeftOut(string product)
        {
            var all = StepTrace.Memory.All();
            if (all.Count == 0) { ShowLeftOut(); return; }
            var lines = all.Take(12).Select(e => $"{e.File}: {e.Step} ({e.When:d MMM yyyy})").ToList();
            if (all.Count > 12) lines.Add($"and {all.Count - 12} more");
            var answer = MessageBox.Show(this, product + " closed by itself during these steps, so the checker leaves them out on these files:\n\n" + string.Join("\n", lines) +
                "\n\nTry them again from now on? If " + product + " closes again at the same step, it is left out again.", Text, MessageBoxButtons.YesNo, MessageBoxIcon.Question);
            if (answer != DialogResult.Yes) return;
            StepTrace.Memory.Forget();
            AddinSettings.Log("Left-out steps: the person asked to try them again.");
            ShowLeftOut();
        }

        private string Folder => _folder.Text.Trim().Trim('"');
        private string Midp => _midp.Text.Trim().Trim('"');

        private void PickFolder()
        {
            using var dlg = new FolderBrowserDialog { Description = "Folder with the files of the review", ShowNewFolderButton = false };
            if (Directory.Exists(Folder)) dlg.SelectedPath = Folder;
            if (dlg.ShowDialog(this) == DialogResult.OK) { _folder.Text = dlg.SelectedPath; Fill(); }
        }

        private void PickMidp()
        {
            using var dlg = new OpenFileDialog { Filter = "MIDP export (*.xlsx;*.csv)|*.xlsx;*.csv" };
            if (dlg.ShowDialog(this) == DialogResult.OK) _midp.Text = dlg.FileName;
        }

        private void Fill()
        {
            _listed = Folder;
            _list.Rows.Clear();
            if (!Directory.Exists(_listed)) { _status.Text = "This folder was not found."; _start.Enabled = false; return; }
            Cursor = Cursors.WaitCursor;
            try
            {
                ProjectProfile? profile = null;
                try { profile = ModelCheckSet.Load(AddinSettings.RulesFolder, null, AddinSettings.Load().ProfilePath).Profile; }
                catch (Exception ex) { AddinSettings.Log("Check a folder, profile: " + ex.Message); }
                var root = _listed.TrimEnd('\\', '/');
                var exportNames = _extensions.Contains(".dwg") ? FolderReview.ExportNames(_listed) : new HashSet<string>();
                foreach (var f in FolderReview.Find(_listed, _sub.Checked, _extensions, text => AddinSettings.Log("Check a folder, not opened: " + text)))
                {
                    int i = _list.Rows.Add(true, f.Length > root.Length ? f.Substring(root.Length).TrimStart('\\', '/') : f, FolderReview.LooksLikeDrawing(f, profile) ? Drawing : Model);
                    _list.Rows[i].Tag = f;
                    if (f.EndsWith(".dwg", StringComparison.OrdinalIgnoreCase))
                        _list.Rows[i].Cells["Exports"].Value = FolderReview.ExportsFound(f, exportNames) is { Length: > 0 } found ? found + " found" : "none with this name";
                    // Only a DWG can be either; a PDF is always a drawing and an RVT always a model.
                    _list.Rows[i].Cells["Type"].ReadOnly = !f.EndsWith(".dwg", StringComparison.OrdinalIgnoreCase);
                }
            }
            finally { Cursor = Cursors.Default; }
            Count();
        }

        /// <summary>Ticks each file by what it is checked as: <paramref name="use"/> gets "is a drawing" and says ticked or not.</summary>
        private void TickRows(Func<bool, bool> use)
        {
            _list.EndEdit();
            foreach (DataGridViewRow r in _list.Rows) r.Cells["Use"].Value = use((string?)r.Cells["Type"].Value == Drawing);
            Count();
        }

        private List<(string Path, bool Drawing)> Ticked() => _list.Rows.Cast<DataGridViewRow>().Where(r => r.Cells["Use"].Value is true)
            .Select(r => ((string)r.Tag!, (string?)r.Cells["Type"].Value == Drawing)).ToList();

        private void Count()
        {
            var files = Ticked();
            _start.Enabled = files.Count > 0;
            int drawings = files.Count(f => f.Drawing);
            _status.Text = _list.Rows.Count == 0 ? $"There is no {string.Join(" or ", _extensions.Select(e => e.TrimStart('.').ToUpperInvariant()))} file in this folder."
                : $"{files.Count - drawings} model(s) and {drawings} drawing file(s) ticked." + (_extensions.Contains(".dwg") ? " Untick xrefs, and correct 'Checked as' where it is wrong." : "")
                  + (_extensions.Contains(".dwg") && _list.Rows.Count > 0 ? $" NWC / IFC found for {_list.Rows.Cast<DataGridViewRow>().Count(r => (r.Cells["Exports"].Value as string)?.EndsWith("found", StringComparison.Ordinal) == true)} model(s)." : "");
        }

        private void Go()
        {
            _list.EndEdit();
            if (Folder != _listed) { Fill(); return; }
            var files = Ticked();
            if (files.Count == 0) return;
            if (Midp.Length > 0 && !File.Exists(Midp)) { _status.Text = "The MIDP export was not found. Pick it again, or clear the box to check without it."; return; }
            if (Midp.Length == 0 && MessageBox.Show(this, "No MIDP export is picked. The splash screens and title blocks will not be compared with it, and the design stage is not known.\n\nCheck without it?",
                    Text, MessageBoxButtons.YesNo, MessageBoxIcon.Question) != DialogResult.Yes) return;
            Cursor = Cursors.WaitCursor;
            try
            {
                var s = AddinSettings.Load();
                Checks = ModelCheckSet.Load(AddinSettings.RulesFolder, Midp.Length == 0 ? null : Midp, s.ProfilePath);
                Checks.IncludeProposed = s.IncludeProposed;
                s.ReviewFolder = _listed;
                s.ReviewSubfolders = _sub.Checked;
                if (Midp.Length > 0) s.RegisterPath = Midp;
                s.Save();

                var old = FolderReview.FindLast(RunsFolder, _listed, Midp.Length == 0 ? null : Midp);
                if (old is not null && old.Files.Any(f => f.State != ReviewFile.Waiting))
                {
                    var answer = MessageBox.Show(this, $"This folder was already checked on {old.StartedAt:d MMMM HH:mm}.\n\n" +
                        "Yes: open it again with your ticks. Only files that are new, changed or not done yet are checked.\nNo: check everything again.", Text, MessageBoxButtons.YesNoCancel, MessageBoxIcon.Question);
                    if (answer == DialogResult.Cancel) return;
                    if (answer == DialogResult.Yes) { old.Continue(files, path => StepTrace.Memory.Knows(path)); Run = old; }
                }
                Run ??= FolderReview.Start(RunsFolder, _listed, files, Midp.Length == 0 ? null : Midp);
            }
            catch (Exception ex)
            {
                AddinSettings.Log("Check a folder, start: " + ex);
                MessageBox.Show(this, "Could not start: " + ex.Message, Text, MessageBoxButtons.OK, MessageBoxIcon.Warning);
                return;
            }
            finally { Cursor = Cursors.Default; }
            DialogResult = DialogResult.OK;
            Close();
        }

        /// <summary>Reads a drawing: the PDF here, the DWG with the product's own reader.</summary>
        public static DrawingFile ReadDrawing(string path, ProjectProfile profile, Func<string, DrawingFile> readDwg) =>
            path.EndsWith(".pdf", StringComparison.OrdinalIgnoreCase) ? DrawingsPanel.ReadPdf(path, profile) : readDwg(path);
    }

    /// <summary>
    /// Step 2: the tick list. Files on the left; on the right the findings of the picked file, each with a tick and a text
    /// that can be reworded, and the comment made from the ticked ones, with a Copy button. Nothing is sent anywhere.
    /// </summary>
    public sealed class FolderReviewWindow : Form
    {
        private static readonly Color Muted = Color.FromArgb(0x52, 0x60, 0x6D);
        private static readonly Color Bad = Color.FromArgb(0xB4, 0x23, 0x18);
        private static readonly Color Good = Color.FromArgb(0x1E, 0x7B, 0x34);

        private readonly FolderReview _run;
        private readonly DataGridView _files = Grid();
        private readonly DataGridView _lines = Grid();
        private readonly TextBox _comment = new TextBox { Multiline = true, ReadOnly = true, ScrollBars = ScrollBars.Vertical, Dock = DockStyle.Fill, BackColor = SystemColors.Window };
        private readonly TextBox _notes = new TextBox { Multiline = true, ReadOnly = true, ScrollBars = ScrollBars.Vertical, Dock = DockStyle.Bottom, Height = 64, ForeColor = Muted, BackColor = SystemColors.Control };
        private readonly Label _head = new Label { Dock = DockStyle.Top, Height = 26, AutoEllipsis = true, TextAlign = ContentAlignment.MiddleLeft };
        private readonly Label _status = new Label { Dock = DockStyle.Top, AutoSize = false, Height = 40, ForeColor = Muted };
        private readonly Label _copied = new Label { AutoSize = true, ForeColor = Muted, Padding = new Padding(8, 8, 0, 0) };
        private readonly Button _copy = new Button { Text = "Copy comment", Width = 140, Height = 32, Enabled = false };
        private readonly Button _next = new Button { Text = "Next file", Width = 100, Height = 32 };
        private readonly Button _all = new Button { Text = "Tick all findings", Width = 140, Height = 32 };
        private readonly Button _none = new Button { Text = "Untick all", Width = 100, Height = 32 };
        private readonly Button _excel = new Button { Text = "Open Excel", Width = 110, Height = 32 };
        private readonly Button _picture = new Button { Text = "Open exports plan", Width = 150, Height = 32, Enabled = false };
        private readonly Button _save = new Button { Text = "Save all comments...", Width = 160, Height = 32 };
        private readonly Button _close = new Button { Text = "Close", Width = 90, Height = 32, DialogResult = DialogResult.Cancel };
        private bool _filling;

        public FolderReviewWindow(FolderReview run)
        {
            _run = run;
            Text = $"Comments for ACC - {new DirectoryInfo(run.SourceFolder).Name} - version {ToolVersion.Number}";
            StartPosition = FormStartPosition.CenterScreen;
            Size = new Size(1280, 820);
            MinimumSize = new Size(980, 600);
            Font = SystemFonts.MessageBoxFont ?? Font;
            ShowIcon = false;
            CancelButton = _close;
            _copy.Font = _head.Font = new Font(Font, FontStyle.Bold);

            _files.MultiSelect = false;
            _files.ReadOnly = true;
            _files.SelectionMode = DataGridViewSelectionMode.FullRowSelect;
            _files.Columns.Add(new DataGridViewTextBoxColumn { Name = "File", HeaderText = "File", AutoSizeMode = DataGridViewAutoSizeColumnMode.Fill });
            foreach (var (n, h, w) in new[] { ("Kind", "Type", 78), ("Found", "Findings", 64), ("Ticked", "Ticked", 54), ("Done", "Comment", 82) })
                _files.Columns.Add(new DataGridViewTextBoxColumn { Name = n, HeaderText = h, Width = w });
            foreach (var n in new[] { "Found", "Ticked" }) _files.Columns[n]!.DefaultCellStyle.Alignment = DataGridViewContentAlignment.MiddleRight;

            _lines.EditMode = DataGridViewEditMode.EditOnKeystrokeOrF2;
            _lines.SelectionMode = DataGridViewSelectionMode.FullRowSelect;
            _lines.MultiSelect = false;
            _lines.Columns.Add(new DataGridViewCheckBoxColumn { Name = "On", HeaderText = "Send", Width = 50 });
            _lines.Columns.Add(new DataGridViewTextBoxColumn { Name = "Part", HeaderText = "Check", Width = 110, ReadOnly = true });
            _lines.Columns.Add(new DataGridViewTextBoxColumn { Name = "Text", HeaderText = "Finding (double-click to change the words)", AutoSizeMode = DataGridViewAutoSizeColumnMode.Fill });
            _lines.Columns["Text"]!.DefaultCellStyle.WrapMode = DataGridViewTriState.True;
            _lines.AutoSizeRowsMode = DataGridViewAutoSizeRowsMode.AllCells;

            var ticks = new FlowLayoutPanel { Dock = DockStyle.Bottom, AutoSize = true, Padding = new Padding(0, 6, 0, 0) };
            ticks.Controls.AddRange(new Control[] { _all, _none, _excel, _picture });
            var commentButtons = new FlowLayoutPanel { Dock = DockStyle.Bottom, AutoSize = true, Padding = new Padding(0, 6, 0, 0) };
            commentButtons.Controls.AddRange(new Control[] { _copy, _next, _copied });

            var right = new SplitContainer { Dock = DockStyle.Fill, Orientation = Orientation.Horizontal, SplitterWidth = 8 };
            right.Panel1.Controls.Add(_lines);
            right.Panel1.Controls.Add(_notes);
            right.Panel1.Controls.Add(ticks);
            right.Panel1.Controls.Add(_head);
            right.Panel2.Controls.Add(_comment);
            right.Panel2.Controls.Add(commentButtons);
            right.Panel2.Controls.Add(new Label { Text = "Comment for this file, made from what you ticked", Dock = DockStyle.Top, Height = 26, TextAlign = ContentAlignment.MiddleLeft });
            var split = new SplitContainer { Dock = DockStyle.Fill, Orientation = Orientation.Vertical, SplitterWidth = 8 };
            split.Panel1.Controls.Add(_files);
            split.Panel2.Controls.Add(right);
            bool a = false, b = false;
            split.SizeChanged += (s, e) => { if (!a && split.Width > 700) { a = true; try { split.SplitterDistance = (int)(split.Width * 0.42); } catch (Exception) { } } };
            right.SizeChanged += (s, e) => { if (!b && right.Height > 300) { b = true; try { right.SplitterDistance = (int)(right.Height * 0.62); } catch (Exception) { } } };

            var bottom = new FlowLayoutPanel { Dock = DockStyle.Bottom, AutoSize = true, FlowDirection = FlowDirection.RightToLeft, Padding = new Padding(0, 10, 0, 0) };
            bottom.Controls.Add(_close);
            bottom.Controls.Add(_save);
            bottom.Controls.Add(new Label { Text = "Your ticks are kept. Nothing is sent to ACC: you paste each comment yourself.", AutoSize = true, ForeColor = Muted, Padding = new Padding(0, 9, 20, 0) });
            var body = new Panel { Dock = DockStyle.Fill, Padding = new Padding(14) };
            body.Controls.Add(split);
            body.Controls.Add(_status);
            body.Controls.Add(bottom);
            Controls.Add(body);

            FillFiles();
            _files.SelectionChanged += (s, e) => ShowFile();
            _lines.CurrentCellDirtyStateChanged += (s, e) => { if (_lines.IsCurrentCellDirty && _lines.CurrentCell is DataGridViewCheckBoxCell) _lines.CommitEdit(DataGridViewDataErrorContexts.Commit); };
            _lines.CellValueChanged += (s, e) => Take(e.RowIndex);
            _all.Click += (s, e) => TickAll(true);
            _none.Click += (s, e) => TickAll(false);
            _copy.Click += (s, e) => Copy();
            _next.Click += (s, e) => Next();
            _excel.Click += (s, e) => OpenExcel();
            _picture.Click += (s, e) => OpenPicture();
            _save.Click += (s, e) => SaveAll();
            Shown += (s, e) => ShowFile();
            FormClosing += (s, e) => { _lines.EndEdit(); Keep(); };
        }

        private static DataGridView Grid() => new DataGridView
        {
            Dock = DockStyle.Fill, AllowUserToAddRows = false, AllowUserToDeleteRows = false, AllowUserToResizeRows = false, RowHeadersVisible = false,
            BackgroundColor = SystemColors.Window, BorderStyle = BorderStyle.FixedSingle, ColumnHeadersHeightSizeMode = DataGridViewColumnHeadersHeightSizeMode.AutoSize,
        };

        private ReviewEntry? Current => _files.SelectedRows.Count == 1 ? _files.SelectedRows[0].Tag as ReviewEntry : null;

        private void FillFiles()
        {
            foreach (var e in _run.Entries.OrderBy(e => e.Drawing).ThenBy(e => e.Name, StringComparer.OrdinalIgnoreCase))
            {
                int i = _files.Rows.Add(e.Name, e.Drawing ? e.FileKinds : "Model", e.Findings, "", "");
                _files.Rows[i].Tag = e;
                Refresh(_files.Rows[i]);
            }
            // What could not be checked is listed too, so no file of the review is forgotten.
            foreach (var f in _run.Files.Where(f => f.State != ReviewFile.Done))
            {
                bool failed = f.State == ReviewFile.Failed;
                int i = _files.Rows.Add(f.Name, f.Drawing ? "Drawing" : "Model", "", "", failed ? "Not checked" : "Not yet");
                _files.Rows[i].Tag = f;
                _files.Rows[i].DefaultCellStyle.ForeColor = failed ? Bad : Muted;
            }
            int bad = _run.Files.Count(f => f.State == ReviewFile.Failed);
            _status.Text = $"{_run.Files.Count(f => f.State == ReviewFile.Done)} of {_run.Files.Count} files checked." + (bad > 0 ? $" {bad} could not be opened or checked (red): pick one to see why and what to do." : "") +
                (_run.Left > 0 ? $" {_run.Left} not checked yet: close this window and check the same folder again to go on." : "") +
                (_run.Skipped.Count > 0 ? $" {_run.Skipped.Count} DWG without a title block left out." : "") +
                "\nPick a file, tick what goes to ACC, press Copy comment and paste it in the Comments column of the review.";
            if (_files.Rows.Count > 0) { _files.ClearSelection(); _files.Rows[0].Selected = true; }
        }

        private static void Refresh(DataGridViewRow row)
        {
            if (row.Tag is not ReviewEntry e) return;
            row.Cells["Ticked"].Value = e.Ticked == 0 ? "" : e.Ticked.ToString();
            row.Cells["Done"].Value = e.IsCopied ? "Copied" : e.Ticked > 0 ? "To copy" : "";
            row.Cells["Done"].Style.ForeColor = e.IsCopied ? Good : SystemColors.WindowText;
        }

        private void ShowFile()
        {
            _filling = true;
            try
            {
                _lines.Rows.Clear();
                var e = Current;
                var file = _files.SelectedRows.Count == 1 ? _files.SelectedRows[0].Tag as ReviewFile : null;
                _head.Text = e?.Name ?? file?.Name ?? "";
                foreach (var l in e?.Lines ?? new List<ReviewLine>())
                {
                    int i = _lines.Rows.Add(l.Ticked, l.Part, l.Shown);
                    _lines.Rows[i].Tag = l;
                    if (!l.Finding) _lines.Rows[i].DefaultCellStyle.ForeColor = Muted;
                }
                _lines.ClearSelection();
                var notes = file is not null ? new List<string> { file.Error ?? "Not checked yet." } : e?.Notes ?? new List<string>();
                _notes.Text = string.Join("\r\n", notes);
                _notes.Visible = notes.Count > 0;
                _all.Enabled = _none.Enabled = e is not null;
                _excel.Enabled = e?.Excel is not null;
                _picture.Enabled = e?.Picture is not null;
                _picture.Text = e?.Drawing == true ? "Open marked PDF" : "Open exports plan";
            }
            finally { _filling = false; }
            ShowComment();
            _copied.Text = "";
        }

        private void ShowComment()
        {
            _comment.Text = Current?.Comment() ?? "";
            _copy.Enabled = _comment.TextLength > 0;
            if (_files.SelectedRows.Count == 1) Refresh(_files.SelectedRows[0]);
        }

        /// <summary>A tick or a text changed.</summary>
        private void Take(int row)
        {
            if (_filling || row < 0 || _lines.Rows[row].Tag is not ReviewLine l) return;
            l.Ticked = _lines.Rows[row].Cells["On"].Value is true;
            var text = (_lines.Rows[row].Cells["Text"].Value as string ?? "").Trim();
            l.Edited = text.Length == 0 || text == l.Text ? null : text;
            if (text.Length == 0) { _filling = true; _lines.Rows[row].Cells["Text"].Value = l.Text; _filling = false; }
            _copied.Text = "";
            ShowComment();
        }

        private void TickAll(bool on)
        {
            if (Current is not { } e) return;
            _lines.EndEdit();
            foreach (var l in e.Lines) l.Ticked = on && l.Finding;
            ShowFile();
        }

        private void Copy()
        {
            _lines.EndEdit();
            if (Current is not { } e || e.Comment() is not { Length: > 0 } text) return;
            try
            {
                Clipboard.SetText(text.Replace("\r\n", "\n").Replace("\n", Environment.NewLine));
                e.Copied = text;
                _copied.Text = "Copied. Paste it on " + e.Name + ".";
                Keep();
            }
            catch (Exception) { _comment.SelectAll(); _comment.Focus(); _copied.Text = "Press Ctrl+C to copy."; }
            Refresh(_files.SelectedRows[0]);
        }

        private void Next()
        {
            _lines.EndEdit();
            int i = _files.SelectedRows.Count == 1 ? _files.SelectedRows[0].Index + 1 : 0;
            if (i >= _files.Rows.Count) { _copied.Text = "This is the last file."; return; }
            _files.CurrentCell = _files.Rows[i].Cells[0];
            _files.Rows[i].Selected = true;
        }

        private void OpenExcel()
        {
            if (Current?.Excel is not { } name) return;
            var path = Path.Combine(_run.Folder, name);
            try { Process.Start(new ProcessStartInfo(path) { UseShellExecute = true }); }
            catch (Exception ex) { MessageBox.Show(this, "The Excel could not be opened: " + ex.Message + "\n\n" + path, "Check a folder", MessageBoxButtons.OK, MessageBoxIcon.Warning); }
        }

        /// <summary>The page with the plan of the NWC and IFC findings of this model, in the browser.</summary>
        private void OpenPicture()
        {
            if (Current?.Picture is not { } name) return;
            var path = Path.Combine(_run.Folder, name);
            try { Process.Start(new ProcessStartInfo(path) { UseShellExecute = true }); }
            catch (Exception ex) { MessageBox.Show(this, "The page could not be opened: " + ex.Message + "\n\n" + path, "Check a folder", MessageBoxButtons.OK, MessageBoxIcon.Warning); }
        }

        private void SaveAll()
        {
            _lines.EndEdit();
            if (!_run.Entries.Any(e => e.Ticked > 0)) { MessageBox.Show(this, "Nothing is ticked yet.", "Check a folder", MessageBoxButtons.OK, MessageBoxIcon.Information); return; }
            using var dlg = new SaveFileDialog { Filter = "Text (*.txt)|*.txt", FileName = "ACC comments " + DateTime.Now.ToString("yyyy-MM-dd") + ".txt", InitialDirectory = _run.Folder };
            if (dlg.ShowDialog(this) != DialogResult.OK) return;
            try { File.WriteAllText(dlg.FileName, _run.AllComments(), new System.Text.UTF8Encoding(true)); _copied.Text = "Saved " + Path.GetFileName(dlg.FileName) + "."; }
            catch (Exception ex) { MessageBox.Show(this, "The file could not be saved: " + ex.Message, "Check a folder", MessageBoxButtons.OK, MessageBoxIcon.Warning); }
        }

        private void Keep()
        {
            try { _run.Write(); } catch (Exception ex) { AddinSettings.Log("Check a folder, keep the ticks: " + ex); }
        }
    }
}
