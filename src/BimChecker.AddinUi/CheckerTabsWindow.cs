using System;
using System.Collections.Generic;
using System.Drawing;
using System.Linq;
using System.Windows.Forms;
using System.IO;
using BimChecker.Core;
using BimChecker.Core.Engine;
using BimChecker.Core.Review;

namespace BimChecker.AddinUi
{
    /// <summary>
    /// The Civil 3D checker: one window, one tab per check (splash screen, model, graphical and
    /// non-graphical elements) and a Summary tab with each check's score. Each tab is the normal checker window for
    /// that check, with its own rule set, report and findings JSON, so every tab stays a separate tool (and a separate
    /// MCP tool later). Read-only: nothing in the drawing is changed.
    /// </summary>
    public sealed class CheckerTabsWindow : Form
    {
        /// <summary>The tabs, in order, with what each one is for (shown on the Summary tab).</summary>
        public static readonly IReadOnlyList<(string Tool, string Tab, string About, string? Note)> Checks = new (string, string, string, string?)[]
        {
            ("splash", "Splash screen", "Models: the splash screen against the MIDP and the BEP.", null),
            ("model", "Model", "Set-up and naming: file name, units, coordinates, purging, file size, layers, object names.", null),
            ("graphical", "Graphical elements", "Geometry: modelling that is wrong to the eye, duplicates, pipe and structure connections.",
                "The false geometry checks look inside this model only, and never at design values such as cover or spacing. Minor findings have a Justification column you can type in."),
            ("nongraphical", "Non-graphical elements", "Information: Uniclass codes against the project LOIN Matrix, LOI parameters.", null),
        };

        private readonly TabControl _tabs = new TabControl { Dock = DockStyle.Fill, Padding = new Point(14, 5) };
        private readonly DrawingsPanel? _drawingsTab;
        private readonly List<CheckerWindow> _windows = new List<CheckerWindow>();
        private readonly DataGridView _summary = new DataGridView
        {
            Dock = DockStyle.Fill,
            ReadOnly = true,
            AllowUserToAddRows = false,
            AllowUserToDeleteRows = false,
            AllowUserToResizeRows = false,
            RowHeadersVisible = false,
            SelectionMode = DataGridViewSelectionMode.FullRowSelect,
            MultiSelect = false,
            ColumnHeadersHeightSizeMode = DataGridViewColumnHeadersHeightSizeMode.AutoSize,
            BackgroundColor = SystemColors.Window,
            BorderStyle = BorderStyle.FixedSingle,
        };
        private readonly Button _runAll = new Button { Text = "Run all checks", Width = 150, Height = 32 };
        private readonly Button _collect = new Button { Text = "Collect reference model...", Width = 190, Height = 32, Visible = false };
        private readonly Button _collectFolder = new Button { Text = "Collect from a folder...", Width = 170, Height = 32, Visible = false };
        private readonly Button _checkFolder = new Button { Text = "Check a folder, with NWC / IFC...", Width = 230, Height = 32, Visible = false };
        private readonly Button _acc = new Button { Text = "ACC summary", Width = 140, Height = 32 };
        private readonly TextBox _accText = new TextBox { Multiline = true, ReadOnly = true, ScrollBars = ScrollBars.Vertical, Dock = DockStyle.Fill, BackColor = SystemColors.Window };
        private readonly Button _accCopy = new Button { Text = "Copy text", Width = 110, Height = 28, Enabled = false };
        private readonly Button _accExcel = new Button { Text = "Save Excel for the team...", Width = 190, Height = 28, Enabled = false };
        private readonly Label _accStatus = new Label { AutoSize = true, Padding = new Padding(8, 7, 0, 0), ForeColor = Color.FromArgb(0x52, 0x60, 0x6D) };
        private readonly IModelHost _host;
        private AccSummary? _summaryOf;
        private readonly Label _summaryStatus = new Label { AutoSize = true, ForeColor = Color.FromArgb(0x52, 0x60, 0x6D) };
        private readonly Button _close = new Button { Text = "Close", Width = 90, Height = 28, DialogResult = DialogResult.Cancel };

        /// <summary>Element ids to show in the drawing after the window closes (from whichever tab asked).</summary>
        public List<string> ShowRequest { get; } = new List<string>();

        /// <summary>
        /// "Collect from a folder" was pressed. The window closes first: drawings can only be opened and closed with no
        /// window over Civil 3D, so the add-in starts it afterwards.
        /// </summary>
        public bool FolderCollectRequested { get; private set; }

        /// <summary>"Check a folder" was pressed: started by the add-in after the window closes, for the same reason.</summary>
        public bool FolderCheckRequested { get; private set; }

        /// <param name="sessionFor">The last check per tool in this Civil 3D session, so reopening shows it again.</param>
        /// <param name="startTool">The tab to open on (null: Summary when a check has run, else Splash screen).</param>
        public CheckerTabsWindow(IModelHost host, Func<string, CheckSession> sessionFor, string? startTool = null)
        {
            _host = host;
            Text = $"BIM compliance checker {ToolVersion.Number} - {host.ModelName} ({host.ProductName})";
            StartPosition = FormStartPosition.CenterScreen;
            Size = new Size(1280, 840);
            MinimumSize = new Size(960, 600);
            Font = SystemFonts.MessageBoxFont ?? Font;
            ShowIcon = false;
            CancelButton = _close;

            _runAll.Font = new Font(Font, FontStyle.Bold);
            var summaryPage = new TabPage("Summary") { Padding = new Padding(12) };
            BuildSummary(summaryPage);
            if (host is IReferenceCollector collector)
            {
                _collect.Visible = true;
                _collectFolder.Visible = true;
                _checkFolder.Visible = true;
                _checkFolder.Click += (s, e) => { FolderCheckRequested = true; DialogResult = DialogResult.Cancel; Close(); };
                _collectFolder.Click += (s, e) => { FolderCollectRequested = true; DialogResult = DialogResult.Cancel; Close(); };
                _collect.Click += (s, e) => OpenCollect(collector, host.ModelName);
            }
            _tabs.TabPages.Add(summaryPage);

            foreach (var (tool, tab, _, note) in Checks)
            {
                var window = new CheckerWindow(host, sessionFor(tool), tool, embedded: true, note: note);
                window.ReportChanged += (s, e) => { DropSummary(); FillSummary(); };
                // One MIDP and one pictures switch for the whole window.
                window.SharedChoiceChanged += (s, e) => { foreach (var w in _windows) if (w != s) w.Follow((CheckerWindow)s!); };
                window.ShowRequested += (s, e) =>
                {
                    ShowRequest.Clear();
                    ShowRequest.AddRange(((CheckerWindow)s!).ShowRequest);
                    DialogResult = DialogResult.OK;
                    Close();
                };
                var page = new TabPage(tab) { Tag = tool };
                page.Controls.Add(window);
                window.Show();
                _tabs.TabPages.Add(page);
                _windows.Add(window);
            }

            if (host is IDrawingReader reader)
            {
                _drawingsTab = new DrawingsPanel(reader);
                var page = new TabPage("Drawings (DWG + PDF)") { Tag = "drawings" };
                page.Controls.Add(_drawingsTab);
                _tabs.TabPages.Add(page);
            }

            var bottom = new FlowLayoutPanel { Dock = DockStyle.Bottom, AutoSize = true, FlowDirection = FlowDirection.RightToLeft, Padding = new Padding(8) };
            bottom.Controls.Add(_close);
            bottom.Controls.Add(new Label
            {
                Text = $"Version {ToolVersion.Number}. Read-only: the checker never changes the drawing. Each tab has its own rule set, report and findings file.",
                AutoSize = true,
                ForeColor = Color.FromArgb(0x52, 0x60, 0x6D),
                Padding = new Padding(0, 7, 24, 0),
            });

            Controls.Add(_tabs);
            Controls.Add(bottom);

            FillSummary();
            _tabs.SelectedIndex = startTool == "drawings" && _drawingsTab is not null ? _tabs.TabPages.Count - 1 : startTool is null
                ? (_windows.Any(w => w.Report is not null) ? 0 : 1)
                : 1 + Math.Max(0, Checks.Select(c => c.Tool).ToList().FindIndex(t => string.Equals(t, startTool, StringComparison.OrdinalIgnoreCase)));
            _tabs.SelectedIndexChanged += (s, e) => { if (_tabs.SelectedIndex == 0) FillSummary(); };
            FormClosing += (s, e) => { foreach (var w in _windows) w.SaveChoices(); _drawingsTab?.CloseDown(); };
        }

        private void BuildSummary(TabPage page)
        {
            var intro = new Label
            {
                Text = "Press ACC summary to run the four checks and get the text for ACC, with the Excel for the team. Double-click a row to open its tab. These check the open model. To check all files of an ACC review and pick the comments, press Check a folder. Title blocks are checked in the Drawings tab, on a folder of DWGs and PDFs.",
                AutoSize = true,
                Padding = new Padding(0, 0, 0, 8),
            };
            var actions = new FlowLayoutPanel { Dock = DockStyle.Top, AutoSize = true, Padding = new Padding(0, 0, 0, 10) };
            _acc.Font = _runAll.Font;
            actions.Controls.Add(_acc);
            actions.Controls.Add(_runAll);
            actions.Controls.Add(_checkFolder);
            actions.Controls.Add(_collect);
            actions.Controls.Add(_collectFolder);
            _summaryStatus.Padding = new Padding(10, 9, 0, 0);
            actions.Controls.Add(_summaryStatus);

            _summary.Columns.Add("Check", "Check");
            _summary.Columns.Add("About", "What it checks");
            _summary.Columns.Add("Score", "Score");
            _summary.Columns.Add("Pass", "Pass");
            _summary.Columns.Add("Fail", "Fail");
            _summary.Columns.Add("Review", "Review");
            _summary.Columns.Add("NotChecked", "Not checked");
            _summary.Columns.Add("Manual", "By eye");
            _summary.Columns.Add("Run", "Last run");
            _summary.Columns["Check"].Width = 170;
            _summary.Columns["About"].AutoSizeMode = DataGridViewAutoSizeColumnMode.Fill;
            foreach (var c in new[] { "Score", "Pass", "Fail", "Review", "NotChecked", "Manual" })
            {
                _summary.Columns[c].Width = c == "NotChecked" ? 95 : 70;
                _summary.Columns[c].DefaultCellStyle.Alignment = DataGridViewContentAlignment.MiddleRight;
            }
            _summary.Columns["Run"].Width = 90;
            _summary.CellDoubleClick += (s, e) => { if (e.RowIndex >= 0) _tabs.SelectedIndex = e.RowIndex + 1; };
            _runAll.Click += (s, e) => RunAll();
            _acc.Click += (s, e) => MakeSummary();
            _accCopy.Click += (s, e) => CopySummary();
            _accExcel.Click += (s, e) => SaveSummary();

            var accHeader = new Label { Text = "Summary for ACC", Dock = DockStyle.Top, Height = 24, TextAlign = ContentAlignment.MiddleLeft };
            var accButtons = new FlowLayoutPanel { Dock = DockStyle.Bottom, AutoSize = true, Padding = new Padding(0, 6, 0, 0) };
            accButtons.Controls.Add(_accCopy);
            accButtons.Controls.Add(_accExcel);
            accButtons.Controls.Add(_accStatus);
            var acc = new Panel { Dock = DockStyle.Fill, Padding = new Padding(0, 10, 0, 0) };
            acc.Controls.Add(_accText);
            acc.Controls.Add(accButtons);
            acc.Controls.Add(accHeader);
            // The four rows need little height: the rest is for the text.
            _summary.Dock = DockStyle.Top;
            _summary.Height = 170;

            var top = new Panel { Dock = DockStyle.Top, Height = 0, AutoSize = true };
            top.Controls.Add(actions);
            top.Controls.Add(intro);
            intro.Dock = DockStyle.Top;
            page.Controls.Add(acc);
            page.Controls.Add(_summary);
            page.Controls.Add(top);
        }

        private void FillSummary()
        {
            _summary.Rows.Clear();
            for (int i = 0; i < Checks.Count; i++)
            {
                var r = i < _windows.Count ? _windows[i].Report : null;
                string N(ResultStatus s) => r is null ? "" : r.Count(s).ToString();
                int row = _summary.Rows.Add(
                    Checks[i].Tab, Checks[i].About,
                    r is null ? "Not run" : r.Score is double score ? score.ToString("0.#") + "%" : "-",
                    N(ResultStatus.Pass), N(ResultStatus.Fail), N(ResultStatus.Review), N(ResultStatus.NotChecked), N(ResultStatus.Manual),
                    r is null ? "" : r.RunAt.ToString("HH:mm"));
                var cells = _summary.Rows[row].Cells;
                cells["Score"].Style.ForeColor = r is null ? Color.FromArgb(0x7B, 0x87, 0x94) : SystemColors.WindowText;
                if (r is not null && r.Count(ResultStatus.Fail) > 0) cells["Fail"].Style.ForeColor = Color.FromArgb(0xB4, 0x23, 0x18);
                if (r is not null && r.Count(ResultStatus.Review) > 0) cells["Review"].Style.ForeColor = Color.FromArgb(0xB5, 0x47, 0x08);
            }
            _summary.ClearSelection();
            var ran = _windows.Count(w => w.Report is not null);
            _summaryStatus.Text = ran == 0 ? "No check has run on this drawing yet." : $"{ran} of {_windows.Count} checks have run on this drawing.";
        }

        /// <summary>Opens "Collect reference model" over this window.</summary>
        public static void OpenCollect(IReferenceCollector collector, string modelName, IWin32Window? owner = null)
        {
            using var window = new ReferenceWindow(collector, modelName);
            if (owner is null) window.ShowDialog(); else window.ShowDialog(owner);
        }

        private void OpenCollect(IReferenceCollector collector, string modelName) => OpenCollect(collector, modelName, this);

        /// <summary>The checks changed: a summary made before is out of date.</summary>
        private void DropSummary()
        {
            if (_summaryOf is null) return;
            _summaryOf = null;
            _accText.Text = "";
            _accCopy.Enabled = _accExcel.Enabled = false;
            _accStatus.Text = "The checks changed. Press ACC summary again.";
        }

        /// <summary>One press: runs the four checks, shows and copies the text, and offers the Excel.</summary>
        private void MakeSummary()
        {
            RunAll();
            try
            {
                // A check that stopped with an error is "not checked", never an older result.
                var reports = _windows.ToDictionary(w => w.Tool ?? "", w => w.LastRunWorked ? w.Report : null, StringComparer.OrdinalIgnoreCase);
                _summaryOf = AccSummary.From(reports, _host.ModelName, _windows.Where(w => w.LastRunWorked).Select(w => w.Stage).FirstOrDefault(s => s is not null));
                _accText.Text = _summaryOf.ToText().Replace("\r\n", "\n").Replace("\n", Environment.NewLine);
                _accCopy.Enabled = _accExcel.Enabled = true;
                CopySummary();
                AddinSettings.Log($"ACC summary | {_host.ModelName} | checker version {ToolVersion.Number}");
            }
            catch (Exception ex)
            {
                AddinSettings.Log("ACC summary: " + ex);
                MessageBox.Show(this, "The ACC summary could not be made: " + ex.Message + "\n\nDetails are in " + Path.Combine(AddinSettings.Folder, "log.txt") + ".", "ACC summary", MessageBoxButtons.OK, MessageBoxIcon.Warning);
                return;
            }
            SaveSummary();
        }

        private void CopySummary()
        {
            if (_accText.TextLength == 0) return;
            try { Clipboard.SetText(_accText.Text); _accStatus.Text = "Copied. Paste it in ACC."; }
            catch (Exception) { _accText.SelectAll(); _accText.Focus(); _accStatus.Text = "Press Ctrl+C to copy."; }
        }

        private void SaveSummary()
        {
            if (_summaryOf is null) return;
            using var dlg = new SaveFileDialog
            {
                Title = "Save the Excel with all findings, for the team",
                Filter = "Excel (*.xlsx)|*.xlsx",
                FileName = $"{Path.GetFileNameWithoutExtension(_host.ModelName)} - ACC summary {DateTime.Now:yyyy-MM-dd HHmm}.xlsx",
                InitialDirectory = _windows[0].ReportFolder(),
            };
            if (dlg.ShowDialog(this) != DialogResult.OK) return;
            try
            {
                _summaryOf.SaveExcel(dlg.FileName);
                _accStatus.Text = "Excel saved: " + dlg.FileName;
            }
            catch (Exception ex)
            {
                AddinSettings.Log("ACC summary, Excel: " + ex);
                MessageBox.Show(this, "The Excel could not be saved: " + ex.Message, "ACC summary", MessageBoxButtons.OK, MessageBoxIcon.Warning);
            }
        }

        /// <summary>Runs every tab in turn with its own rule set (the drawing is read once for all of them), then shows the summary.</summary>
        private void RunAll()
        {
            _runAll.Enabled = _acc.Enabled = false;
            var shared = _host as ISharedReader;
            if (shared is not null) { shared.GeometryNeeded = true; shared.KeepRead = true; }
            try
            {
                for (int i = 0; i < _windows.Count; i++)
                {
                    _summaryStatus.Text = $"Running {Checks[i].Tab} ({i + 1} of {_windows.Count})...";
                    _summaryStatus.Refresh();
                    _windows[i].RunNow();
                }
            }
            finally
            {
                if (shared is not null) shared.KeepRead = false;
                _runAll.Enabled = _acc.Enabled = true;
                FillSummary();
                _tabs.SelectedIndex = 0;
            }
        }
    }
}
