using System;
using System.Collections.Generic;
using System.Drawing;
using System.IO;
using System.Linq;
using System.Windows.Forms;
using BimChecker.Core.Drawings;
using BimChecker.Core.Profiles;
using BimChecker.Core.Registers;
using BimChecker.Core.Rules;

namespace BimChecker.AddinUi
{
    /// <summary>
    /// The Drawings tab: browse to the folder with the DWGs and PDFs, check them all, and copy a comment per drawing for
    /// ACC. Title blocks and layers only (no Uniclass, no 3D). Files are only read; nothing is opened on screen or sent.
    /// </summary>
    public sealed class DrawingsPanel : UserControl
    {
        private static readonly Color Muted = Color.FromArgb(0x52, 0x60, 0x6D);
        private static readonly Color Bad = Color.FromArgb(0xB4, 0x23, 0x18);
        private static readonly Color Warn = Color.FromArgb(0xB5, 0x47, 0x08);

        private readonly IDrawingReader _reader;
        private readonly TextBox _folder = new TextBox { Width = 560 };
        private readonly CheckBox _sub = new CheckBox { Text = "Include subfolders", AutoSize = true, Checked = true };
        private readonly TextBox _midp = new TextBox { Width = 560 };
        private readonly Button _run = new Button { Text = "Check drawings", Width = 140, Height = 30 };
        private readonly Button _stop = new Button { Text = "Stop", Width = 70, Height = 30, Enabled = false };
        private readonly List<CheckBox> _extras = new List<CheckBox>();
        private readonly Label _status = new Label { AutoSize = true, Text = "Browse to the folder with the DWGs and PDFs, then press Check drawings." };
        private readonly DataGridView _drawings = Grid();
        private readonly DataGridView _findings = Grid();
        private readonly TextBox _comment = new TextBox { Multiline = true, ScrollBars = ScrollBars.Vertical, Dock = DockStyle.Fill, AcceptsReturn = true };
        private readonly Button _copy = new Button { Text = "Copy comment", Width = 130, Height = 30, Enabled = false };
        private readonly Button _save = new Button { Text = "Save results...", Width = 120, Height = 30, Enabled = false };
        private readonly Label _copied = new Label { AutoSize = true, ForeColor = Muted, Padding = new Padding(6, 8, 0, 0) };
        private DrawingCheckReport? _report;
        private bool _stopped, _filling;

        public DrawingsPanel(IDrawingReader reader)
        {
            _reader = reader;
            Dock = DockStyle.Fill;
            var s = AddinSettings.Load();
            _folder.Text = s.DrawingsFolder ?? "";
            _midp.Text = s.RegisterPath ?? "";
            _sub.Checked = s.DrawingsSubfolders;
            foreach (var (id, name) in DrawingCheck.Extras)
                _extras.Add(new CheckBox { Text = name, Tag = id, AutoSize = true, Checked = !(s.DrawingChecksOff ?? new List<string>()).Contains(id), Margin = new Padding(0, 2, 18, 2) });
            Build();
            _run.Click += (o, e) => RunSafe();
            _stop.Click += (o, e) => _stopped = true;
            _drawings.SelectionChanged += (o, e) => ShowDrawing();
            _comment.TextChanged += (o, e) => { if (!_filling && Current is { } d) d.Comment = _comment.Text; _copy.Enabled = _comment.TextLength > 0; _copied.Text = ""; };
            _copy.Click += (o, e) => Copy();
            _save.Click += (o, e) => Save();
        }

        private DrawingResult? Current => _drawings.SelectedRows.Count == 1 ? _drawings.SelectedRows[0].Tag as DrawingResult : null;

        private static DataGridView Grid() => new DataGridView
        {
            Dock = DockStyle.Fill, ReadOnly = true, AllowUserToAddRows = false, AllowUserToDeleteRows = false, AllowUserToResizeRows = false,
            RowHeadersVisible = false, SelectionMode = DataGridViewSelectionMode.FullRowSelect, MultiSelect = false,
            BackgroundColor = SystemColors.Window, BorderStyle = BorderStyle.FixedSingle,
        };

        private void Build()
        {
            _run.Font = new Font(Font, FontStyle.Bold);
            var top = new TableLayoutPanel { Dock = DockStyle.Top, AutoSize = true, ColumnCount = 4, Padding = new Padding(8, 8, 8, 0) };
            for (int i = 0; i < 4; i++) top.ColumnStyles.Add(new ColumnStyle(SizeType.AutoSize));
            Label L(string t) => new Label { Text = t, AutoSize = true, Anchor = AnchorStyles.Left };
            var browse = new Button { Text = "Browse...", Width = 90, Height = 26 };
            browse.Click += (o, e) =>
            {
                using var dlg = new FolderBrowserDialog { Description = "Folder with the DWGs and PDFs", ShowNewFolderButton = false };
                if (Directory.Exists(_folder.Text)) dlg.SelectedPath = _folder.Text;
                if (dlg.ShowDialog(this) == DialogResult.OK) { _folder.Text = dlg.SelectedPath; CountFiles(); }
            };
            var browseMidp = new Button { Text = "Browse...", Width = 90, Height = 26 };
            browseMidp.Click += (o, e) =>
            {
                using var dlg = new OpenFileDialog { Filter = "MIDP export (*.xlsx;*.csv)|*.xlsx;*.csv" };
                if (dlg.ShowDialog(this) == DialogResult.OK) _midp.Text = dlg.FileName;
            };
            top.Controls.Add(L("DWG and PDF folder:"), 0, 0); top.Controls.Add(_folder, 1, 0); top.Controls.Add(browse, 2, 0); top.Controls.Add(_sub, 3, 0);
            top.Controls.Add(L("MIDP export:"), 0, 1); top.Controls.Add(_midp, 1, 1); top.Controls.Add(browseMidp, 2, 1);
            _sub.Anchor = AnchorStyles.Left;

            var extras = new FlowLayoutPanel { Dock = DockStyle.Top, AutoSize = true, Padding = new Padding(8, 6, 8, 0) };
            extras.Controls.Add(new Label { Text = "Also check:", AutoSize = true, Margin = new Padding(3, 4, 10, 0) });
            foreach (var x in _extras) extras.Controls.Add(x);
            var actions = new FlowLayoutPanel { Dock = DockStyle.Top, AutoSize = true, Padding = new Padding(8, 6, 8, 6) };
            _status.Padding = new Padding(8, 8, 0, 0);
            actions.Controls.Add(_run); actions.Controls.Add(_stop); actions.Controls.Add(_status);

            foreach (var (n, h, w) in new[] { ("Number", "Drawing", 200), ("Files", "Files", 85), ("Result", "Result", 95), ("Wrong", "To fix", 55), ("Check", "To check", 65) })
            { _drawings.Columns.Add(n, h); _drawings.Columns[n].Width = w; }
            _drawings.Columns.Add("Title", "Title"); _drawings.Columns["Title"].AutoSizeMode = DataGridViewAutoSizeColumnMode.Fill;
            foreach (var (n, h, w) in new[] { ("Result", "Result", 75), ("Source", "In", 95) }) { _findings.Columns.Add(n, h); _findings.Columns[n].Width = w; }
            _findings.Columns.Add("Problem", "What was found"); _findings.Columns["Problem"].AutoSizeMode = DataGridViewAutoSizeColumnMode.Fill;
            _findings.DefaultCellStyle.WrapMode = DataGridViewTriState.True;
            _findings.AutoSizeRowsMode = DataGridViewAutoSizeRowsMode.AllCells;

            var commentTop = new Label { Dock = DockStyle.Top, AutoSize = false, Height = 24, Text = "Comment for ACC (edit it as you like, then copy)", TextAlign = ContentAlignment.MiddleLeft };
            var commentButtons = new FlowLayoutPanel { Dock = DockStyle.Bottom, AutoSize = true, Padding = new Padding(0, 6, 0, 0) };
            commentButtons.Controls.Add(_copy); commentButtons.Controls.Add(_save); commentButtons.Controls.Add(_copied);
            var lower = new SplitContainer { Dock = DockStyle.Fill, Orientation = Orientation.Vertical };
            lower.Panel1.Controls.Add(_findings);
            lower.Panel2.Controls.Add(_comment); lower.Panel2.Controls.Add(commentButtons); lower.Panel2.Controls.Add(commentTop);
            var split = new SplitContainer { Dock = DockStyle.Fill, Orientation = Orientation.Horizontal };
            split.Panel1.Controls.Add(_drawings); split.Panel2.Controls.Add(lower);
            bool a = false, b = false;
            lower.SizeChanged += (o, e) => { if (!a && lower.Width > 300) { a = true; try { lower.SplitterDistance = (int)(lower.Width * 0.55); } catch (Exception) { } } };
            split.SizeChanged += (o, e) => { if (!b && split.Height > 200) { b = true; try { split.SplitterDistance = (int)(split.Height * 0.45); } catch (Exception) { } } };
            var body = new Panel { Dock = DockStyle.Fill, Padding = new Padding(8, 0, 8, 8) };
            body.Controls.Add(split);
            Controls.Add(body); Controls.Add(actions); Controls.Add(extras); Controls.Add(top);
        }

        /// <summary>The window is closing: stop reading files and remember the choices.</summary>
        public void CloseDown() { _stopped = true; SaveChoices(); }

        /// <summary>Remembers the folder, MIDP and switches.</summary>
        public void SaveChoices()
        {
            var s = AddinSettings.Load();
            s.DrawingsFolder = _folder.Text.Trim();
            s.DrawingsSubfolders = _sub.Checked;
            s.DrawingChecksOff = Off();
            if (File.Exists(MidpPath)) s.RegisterPath = MidpPath;
            s.Save();
        }

        private string MidpPath => _midp.Text.Trim().Trim('"');
        private List<string> Off() => _extras.Where(x => !x.Checked).Select(x => (string)x.Tag!).ToList();

        private List<string> FindFiles()
        {
            var folder = _folder.Text.Trim().Trim('"');
            if (!Directory.Exists(folder)) return new List<string>();
            var list = new List<string>();
            var todo = new Stack<string>(); todo.Push(folder);
            while (todo.Count > 0)
            {
                var at = todo.Pop();
                try
                {
                    // One folder that cannot be opened must not stop the rest.
                    list.AddRange(Directory.GetFiles(at).Where(f => f.EndsWith(".dwg", StringComparison.OrdinalIgnoreCase) || f.EndsWith(".pdf", StringComparison.OrdinalIgnoreCase)));
                    if (_sub.Checked) foreach (var d in Directory.GetDirectories(at)) todo.Push(d);
                }
                catch (Exception ex) { AddinSettings.Log("Drawing check, folder: " + ex.Message); }
            }
            return list.OrderBy(f => f, StringComparer.OrdinalIgnoreCase).ToList();
        }

        private void CountFiles()
        {
            var files = FindFiles();
            int dwg = files.Count(f => f.EndsWith(".dwg", StringComparison.OrdinalIgnoreCase));
            _status.Text = files.Count == 0 ? "No DWG or PDF in this folder." : $"{dwg} DWG and {files.Count - dwg} PDF files. Press Check drawings.";
        }

        // ---------------- running ----------------

        private void RunSafe()
        {
            _run.Enabled = false; _stop.Enabled = true; _stopped = false;
            Cursor = Cursors.WaitCursor;
            try { Run(); }
            catch (Exception ex)
            {
                AddinSettings.Log("Drawing check: " + ex);
                _status.Text = "The check stopped with an error.";
                MessageBox.Show(this, "The drawing check stopped:\n\n" + ex.Message + "\n\nDetails are in " + Path.Combine(AddinSettings.Folder, "log.txt") + ".", "Drawing check", MessageBoxButtons.OK, MessageBoxIcon.Warning);
            }
            finally { _run.Enabled = true; _stop.Enabled = false; Cursor = Cursors.Default; }
        }

        private void Run()
        {
            var files = FindFiles();
            if (files.Count == 0)
            {
                _status.Text = Directory.Exists(_folder.Text.Trim().Trim('"')) ? "No DWG or PDF in this folder." : "This folder was not found. Browse to the folder with the DWGs and PDFs.";
                return;
            }
            var (titleBlocks, layers, profile) = Rules();
            DocumentRegister? register = null;
            if (MidpPath.Length > 0)
            {
                if (!File.Exists(MidpPath)) { _status.Text = "The MIDP export was not found. Pick it again, or clear the box to check without it."; return; }
                string? Setting(string key) => profile.HasValue(key) ? profile.ResolveString(key) : null;
                register = DocumentRegister.Load(MidpPath, MidpPath.EndsWith(".csv", StringComparison.OrdinalIgnoreCase) ? null : Setting("$profile.register.sheet"), Setting("$profile.register.keyColumn"));
            }
            SaveChoices();

            var read = new List<DrawingFile>();
            using var background = new BackgroundDrawings(() => files, profile, _reader.ReadDwg);
            foreach (var f in files)
            {
                _status.Text = $"Reading {read.Count + 1} of {files.Count}: {Path.GetFileName(f)}";
                Application.DoEvents(); // keeps the window alive and lets Stop work
                if (_stopped || IsDisposed) break;
                try
                {
                    read.Add(background.Read(f, text =>
                    {
                        _status.Text = $"{read.Count + 1} of {files.Count}: {Path.GetFileName(f)}. {text}";
                        Application.DoEvents();
                        if (_stopped || IsDisposed) throw new OperationCanceledException();
                    }));
                }
                catch (OperationCanceledException) { break; }
            }
            if (IsDisposed) return;
            // After Stop, a drawing or file "missing" from the folder may only be unread.
            var off = Off();
            if (_stopped) off.AddRange(new[] { "register", "pairs" });
            _report = new DrawingCheck(titleBlocks, layers, profile, register, off).Run(read, _folder.Text.Trim());
            Fill(read.Count, files.Count, register is null);
        }

        // In its own method, so a problem loading the PDF library is caught per file and the DWGs are still checked.
        internal static DrawingFile ReadPdf(string path, ProjectProfile profile)
        {
            try { return ReadPdfCore(path, profile); }
            catch (Exception ex)
            {
                AddinSettings.Log("Drawing check, PDF reader: " + ex);
                return new DrawingFile { Path = path, IsPdf = true, Error = "The PDF reader could not start: " + ex.Message };
            }
        }

        [System.Runtime.CompilerServices.MethodImpl(System.Runtime.CompilerServices.MethodImplOptions.NoInlining)]
        private static DrawingFile ReadPdfCore(string path, ProjectProfile profile) => BimChecker.Pdf.PdfDrawingReader.Read(path, profile);

        /// <summary>The installed title block and layer rules, and the project profile that goes with them.</summary>
        private static (RuleSet TitleBlocks, RuleSet? Layers, ProjectProfile Profile) Rules()
        {
            var files = RuleSetLoader.FilesIn(AddinSettings.RulesFolder, "*.json")
                .Where(f => !RuleSetLoader.RetiredFiles.Contains(Path.GetFileName(f), StringComparer.OrdinalIgnoreCase)).ToList();
            string? Tool(string tool) => files.Where(f => f.EndsWith(".rules.json", StringComparison.OrdinalIgnoreCase)).FirstOrDefault(f =>
            {
                try { return string.Equals(RuleSetLoader.Load(f).Tool, tool, StringComparison.OrdinalIgnoreCase); } catch (Exception) { return false; }
            });
            string Word(string f) => new string(Path.GetFileName(f).TakeWhile(char.IsLetterOrDigit).ToArray());
            var title = Tool("titleblocks") ?? throw new InvalidDataException("No title block rules were found in " + AddinSettings.RulesFolder + ". Run Install.cmd again from the latest zip.");
            var profile = files.FirstOrDefault(f => !f.EndsWith(".rules.json", StringComparison.OrdinalIgnoreCase) && Path.GetFileName(f).IndexOf("profile", StringComparison.OrdinalIgnoreCase) >= 0
                    && string.Equals(Word(f), Word(title), StringComparison.OrdinalIgnoreCase))
                ?? throw new InvalidDataException("No project profile was found for " + Path.GetFileName(title) + ".");
            var layers = Tool("model");
            return (RuleSetLoader.Load(title), layers is null ? null : RuleSetLoader.Load(layers), ProjectProfile.Load(profile));
        }

        // ---------------- results ----------------

        private void Fill(int read, int total, bool noMidp)
        {
            _drawings.Rows.Clear();
            foreach (var d in _report!.Drawings)
            {
                int i = _drawings.Rows.Add(d.Number, d.Files, d.Status, d.Wrong == 0 ? "" : d.Wrong.ToString(), d.ToCheck == 0 ? "" : d.ToCheck.ToString(), d.Title);
                _drawings.Rows[i].Tag = d;
                _drawings.Rows[i].Cells["Result"].Style.ForeColor = d.Status == "Fail" ? Bad : d.Status == "Review" ? Warn : SystemColors.WindowText;
            }
            var checkedOnes = _report.Drawings.Where(d => !d.OnlyInRegister).ToList();
            var text = $"{checkedOnes.Count} drawings: {checkedOnes.Count(d => d.Wrong > 0)} to fix, {checkedOnes.Count(d => d.Status == "Review")} to check, {checkedOnes.Count(d => d.Status == "OK")} OK.";
            var missing = _report.Drawings.Count(d => d.OnlyInRegister);
            if (missing > 0) text += $" {missing} more in the MIDP but not in the folder.";
            if (_report.Skipped.Count > 0) text += $" {_report.Skipped.Count} DWG without a title block skipped.";
            if (noMidp) text += " Not compared with the MIDP: no export picked.";
            if (_stopped) text = $"Stopped after {read} of {total} files. " + text;
            _status.Text = text;
            _save.Enabled = _report.Drawings.Count > 0;
            if (_drawings.Rows.Count > 0) { _drawings.ClearSelection(); _drawings.Rows[0].Selected = true; }
            ShowDrawing();
        }

        private void ShowDrawing()
        {
            _findings.Rows.Clear();
            var d = Current;
            foreach (var f in d?.Findings ?? new List<DrawingFinding>())
            {
                int i = _findings.Rows.Add(f.ForReview ? "Check" : "Fix", f.Source, f.Problem);
                _findings.Rows[i].Cells["Result"].Style.ForeColor = f.ForReview ? Warn : Bad;
            }
            foreach (var n in d?.Notes ?? new List<string>()) { int i = _findings.Rows.Add("Note", "", n); _findings.Rows[i].DefaultCellStyle.ForeColor = Muted; }
            _findings.ClearSelection();
            _filling = true;
            _comment.Text = d?.Comment ?? "";
            _filling = false;
            _copy.Enabled = _comment.TextLength > 0;
            _copied.Text = d is not null && _comment.TextLength == 0 ? "Nothing found, but not everything could be checked (see the notes)." : "";
        }

        private void Copy()
        {
            try { Clipboard.SetText(_comment.Text); _copied.Text = "Copied. Paste it in ACC."; }
            catch (Exception) { _comment.SelectAll(); _comment.Focus(); _copied.Text = "Press Ctrl+C to copy."; }
        }

        private void Save()
        {
            if (_report is null) return;
            using var dlg = new SaveFileDialog { Filter = "All comments (*.txt)|*.txt|Findings (*.json)|*.json", FileName = "Drawing check " + _report.RunAt.ToString("yyyy-MM-dd") };
            if (dlg.ShowDialog(this) != DialogResult.OK) return;
            try
            {
                File.WriteAllText(dlg.FileName, dlg.FileName.EndsWith(".json", StringComparison.OrdinalIgnoreCase) ? _report.ToJson() : _report.AllComments());
                _copied.Text = "Saved " + Path.GetFileName(dlg.FileName) + ".";
            }
            catch (Exception ex) { MessageBox.Show(this, "The file could not be saved: " + ex.Message, "Drawing check", MessageBoxButtons.OK, MessageBoxIcon.Warning); }
        }
    }
}
