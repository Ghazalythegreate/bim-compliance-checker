using System;
using System.Collections.Generic;
using System.Diagnostics;
using System.Drawing;
using System.IO;
using System.Linq;
using System.Text.Json.Nodes;
using System.Windows.Forms;
using BimChecker.Core;
using BimChecker.Core.Engine;
using BimChecker.Core.Registers;
using BimChecker.Core.Review;
using BimChecker.Core.Packages;
using BimChecker.Core.Profiles;
using BimChecker.Core.Reference;
using BimChecker.Core.Rules;

namespace BimChecker.AddinUi
{
    /// <summary>
    /// The checker window: pick a rule set and project profile, run, review results and findings,
    /// save the report, or pick findings to show in the model. Read-only: it never changes the model.
    /// </summary>
    public sealed class CheckerWindow : Form
    {
        private readonly IModelHost _host;
        private readonly CheckSession _session;
        private readonly AddinSettings _settings;

        private readonly ComboBox _rules = new ComboBox { DropDownStyle = ComboBoxStyle.DropDownList, Width = 420 };
        private readonly ComboBox _profile = new ComboBox { DropDownStyle = ComboBoxStyle.DropDownList, Width = 420 };
        private readonly ComboBox _register = new ComboBox { DropDownStyle = ComboBoxStyle.DropDownList, Width = 420 };
        private readonly CheckBox _proposed = new CheckBox { Text = "Include rules not yet approved", AutoSize = true };
        private readonly CheckBox _geometry = new CheckBox { Text = "Include geometry and connection checks", AutoSize = true, Checked = true };
        private readonly CheckBox _hidePassed = new CheckBox { Text = "Hide passed and not applicable", AutoSize = true };
        private readonly CheckBox _pictures = new CheckBox { Text = "Pictures in reports", AutoSize = true };
        private readonly Button _run = new Button { Text = "Run check", Width = 110, Height = 30 };
        private readonly Label _summary = new Label { AutoSize = true, Font = new Font(SystemFonts.MessageBoxFont?.FontFamily ?? FontFamily.GenericSansSerif, 10f, FontStyle.Bold) };
        private readonly Label _status = new Label { AutoSize = true, ForeColor = Color.DimGray };
        private readonly DataGridView _results = NewGrid();
        private readonly DataGridView _findings = NewGrid();
        private readonly TextBox _detail = new TextBox { Multiline = true, ReadOnly = true, ScrollBars = ScrollBars.Vertical, Dock = DockStyle.Fill, BackColor = SystemColors.Window };
        private readonly Button _show = new Button { Text = "Show in model", Width = 120, Height = 28 };
        private readonly Button _saveReport = new Button { Text = "Save report...", Width = 120, Height = 28 };
        private readonly Button _saveData = new Button { Text = "Save model data...", Width = 130, Height = 28 };
        private readonly Button _export = new Button { Text = "Export package for BIM Agent...", Width = 210, Height = 28 };
        private readonly Button _review = new Button { Text = "Review comments for ACC...", Width = 190, Height = 28 };
        private readonly Button _close = new Button { Text = "Close", Width = 90, Height = 28, DialogResult = DialogResult.Cancel };

        private readonly PicturePanel _picture = new PicturePanel { Dock = DockStyle.Top, Visible = false };

        private CheckReport? _report;
        private Justifications? _justifications;

        /// <summary>Element ids the user asked to see; the add-in selects and zooms to them after the window closes.</summary>
        public List<string> ShowRequest { get; } = new List<string>();

        private readonly string? _tool;
        private readonly bool _embedded;
        private readonly Label _note = new Label { AutoSize = true, ForeColor = Color.FromArgb(0x52, 0x60, 0x6D), Visible = false };

        /// <summary>The checking tool this window runs (null: any rule set).</summary>
        public string? Tool => _tool;

        /// <summary>The last check run in this window (or shown again from the session).</summary>
        public CheckReport? Report => _report;

        /// <summary>Raised after each check, so the Civil 3D tabbed window can update its summary.</summary>
        public event EventHandler? ReportChanged;

        /// <summary>Raised when the user picks another MIDP or switches pictures: the other tabs follow (see <see cref="Follow"/>).</summary>
        public event EventHandler? SharedChoiceChanged;

        /// <summary>The model's design stage from the last check, e.g. "DCP2 (MIDP, Current Design Stage)"; null when it did not run.</summary>
        public string? Stage
        {
            get
            {
                if (_report is null || _session.Profile is null) return null;
                return _report.Stage ?? ModelStage.Info(_report.Model, _session.Profile, new CheckOptions { Register = _session.Register }).Text;
            }
        }

        /// <summary>The last press of Run check ended with a result (false: it stopped with an error or was not started).</summary>
        public bool LastRunWorked { get; private set; }

        /// <summary>Takes over the MIDP and the pictures switch from another tab.</summary>
        public void Follow(CheckerWindow other)
        {
            _following = true;
            try
            {
                if (other.RegisterPath is null) _register.SelectedIndex = 0; else Pick(_register, other.RegisterPath);
                _pictures.Checked = other._pictures.Checked;
            }
            finally { _following = false; }
        }
        private bool _following;

        /// <summary>Embedded in a tab: raised instead of closing when the user asks to see findings in the model.</summary>
        public event EventHandler? ShowRequested;

        /// <param name="tool">The checking tool to open on ("splash", "titleblocks", "model", "graphical", "nongraphical"):
        /// its rule set is picked. Null: the last rule set used.</param>
        /// <param name="embedded">True when the window is a tab of <see cref="CheckerTabsWindow"/>: no frame and no Close button.</param>
        /// <param name="note">A plain line shown under the summary, e.g. the checks still to come on this tab.</param>
        public CheckerWindow(IModelHost host, CheckSession session, string? tool = null, bool embedded = false, string? note = null)
        {
            _host = host;
            _session = session;
            _tool = tool;
            _embedded = embedded;
            _settings = AddinSettings.Load();
            if (!string.IsNullOrWhiteSpace(note)) { _note.Text = note; _note.Visible = true; }

            Text = $"BIM compliance checker - {(tool is null ? "" : BuiltInRules.ToolName(tool) + " - ")}{host.ModelName} ({host.ProductName}) - version {ToolVersion.Number}";
            StartPosition = FormStartPosition.CenterScreen;
            Size = new Size(1250, 800);
            MinimumSize = new Size(900, 560);
            Font = SystemFonts.MessageBoxFont ?? Font;
            CancelButton = _close;
            ShowIcon = false;

            BuildLayout();
            FillPickers();
            if (embedded)
            {
                TopLevel = false;
                FormBorderStyle = FormBorderStyle.None;
                Dock = DockStyle.Fill;
                _close.Visible = false;
                CancelButton = null; // Esc belongs to the tabbed window around it
            }
            // The primary action stands out from Browse and the other buttons.
            _run.Font = new Font(Font, FontStyle.Bold);
            // Geometry and connection checks run only with the graphical elements check (or a rule set that holds everything).
            if (tool is not null && !string.Equals(tool, "graphical", StringComparison.OrdinalIgnoreCase)) _geometry.Visible = false;

            _proposed.Checked = _settings.IncludeProposed;
            _geometry.Checked = _settings.IncludeGeometry;
            _hidePassed.Checked = _settings.HidePassed;
            _pictures.Checked = _settings.Pictures;
            _pictures.CheckedChanged += (s, e) => { if (!_following) SharedChoiceChanged?.Invoke(this, EventArgs.Empty); };
            _register.SelectedIndexChanged += (s, e) => { if (!_following) SharedChoiceChanged?.Invoke(this, EventArgs.Empty); };
            _run.Click += (s, e) => RunCheck();
            _hidePassed.CheckedChanged += (s, e) => FillResults();
            _results.SelectionChanged += (s, e) => FillFindings();
            _show.Click += (s, e) => ShowSelected();
            _saveReport.Click += (s, e) => SaveReport();
            _saveData.Click += (s, e) => SaveModelData();
            _export.Click += (s, e) => ExportPackage();
            _review.Click += (s, e) => SaveReviewComments();
            _findings.CellDoubleClick += (s, e) =>
            {
                if (e.RowIndex < 0) return;
                if (e.ColumnIndex >= 0 && _findings.Columns[e.ColumnIndex].Name == "Justification") { if (!_findings.Rows[e.RowIndex].Cells[e.ColumnIndex].ReadOnly) _findings.BeginEdit(true); }
                else ShowSelected();
            };
            _findings.CellEndEdit += (s, e) => KeepJustification(e.RowIndex);
            _findings.SelectionChanged += (s, e) => ShowDetail();
            FormClosing += (s, e) => RememberChoices();

            // Reopening the window on the same model shows the last check again.
            if (session.Report is not null && string.Equals(session.ModelPath, host.ModelPath, StringComparison.OrdinalIgnoreCase))
            {
                _report = session.Report;
                LoadJustifications();
                FillResults();
                _status.Text = $"Last check: {_report.RunAt:HH:mm}. Press Run check to check again.";
            }
            else
                _status.Text = "Not run yet. Check the rule set and project profile, then press Run check.";
            UpdateButtons();
        }

        /// <summary>Runs the check now (the summary tab's "Run all checks").</summary>
        public void RunNow() => RunCheck();

        /// <summary>Saves the picked files and options (the tabbed window calls this for each tab when it closes).</summary>
        public void SaveChoices() => RememberChoices();

        // ---------------- layout ----------------

        private static DataGridView NewGrid()
        {
            var g = new DataGridView
            {
                Dock = DockStyle.Fill,
                ReadOnly = true,
                AllowUserToAddRows = false,
                AllowUserToDeleteRows = false,
                AllowUserToResizeRows = false,
                RowHeadersVisible = false,
                // The header grows with the Windows text size, so its words are never cut.
                ColumnHeadersHeightSizeMode = DataGridViewColumnHeadersHeightSizeMode.AutoSize,
                SelectionMode = DataGridViewSelectionMode.FullRowSelect,
                AutoSizeRowsMode = DataGridViewAutoSizeRowsMode.None,
                BackgroundColor = SystemColors.Window,
                BorderStyle = BorderStyle.FixedSingle,
            };
            g.DefaultCellStyle.WrapMode = DataGridViewTriState.False;
            return g;
        }

        private bool _lowerSet, _splitSet;

        private void BuildLayout()
        {
            var top = new TableLayoutPanel { Dock = DockStyle.Top, AutoSize = true, ColumnCount = 4, Padding = new Padding(8, 8, 8, 0) };
            top.ColumnStyles.Add(new ColumnStyle(SizeType.AutoSize));
            top.ColumnStyles.Add(new ColumnStyle(SizeType.AutoSize));
            top.ColumnStyles.Add(new ColumnStyle(SizeType.AutoSize));
            top.ColumnStyles.Add(new ColumnStyle(SizeType.Percent, 100));

            var browseRules = new Button { Text = "Browse...", Width = 80 };
            var browseProfile = new Button { Text = "Browse...", Width = 80 };
            var browseRegister = new Button { Text = "Browse...", Width = 80 };
            browseRegister.Click += (s, e) => Browse(_register, "MIDP / register export (*.xlsx;*.csv)|*.xlsx;*.csv");
            browseRules.Click += (s, e) => Browse(_rules, "Rule sets (*.rules.json)|*.rules.json|JSON files (*.json)|*.json");
            browseProfile.Click += (s, e) => Browse(_profile, "Project profiles (*.json)|*.json");

            top.Controls.Add(new Label { Text = "Rule set:", AutoSize = true, Anchor = AnchorStyles.Left }, 0, 0);
            top.Controls.Add(_rules, 1, 0);
            top.Controls.Add(browseRules, 2, 0);
            top.Controls.Add(_run, 3, 0);
            top.Controls.Add(new Label { Text = "Project profile:", AutoSize = true, Anchor = AnchorStyles.Left }, 0, 1);
            top.Controls.Add(_profile, 1, 1);
            top.Controls.Add(browseProfile, 2, 1);
            var toggles = new FlowLayoutPanel { AutoSize = true, Dock = DockStyle.Fill, WrapContents = true };
            toggles.Controls.Add(_geometry);
            toggles.Controls.Add(_proposed);
            toggles.Controls.Add(_hidePassed);
            toggles.Controls.Add(_pictures);
            top.Controls.Add(toggles, 3, 1);
            top.Controls.Add(new Label { Text = "MIDP (register):", AutoSize = true, Anchor = AnchorStyles.Left }, 0, 2);
            top.Controls.Add(_register, 1, 2);
            top.Controls.Add(browseRegister, 2, 2);
            top.Controls.Add(new Label { Text = "The full MIDP Manager Excel export: for the splash screen checks and for the model's design stage (DCP2, DCP3).", AutoSize = true, ForeColor = Color.DimGray, Anchor = AnchorStyles.Left }, 3, 2);

            var summaryRow = new FlowLayoutPanel { Dock = DockStyle.Top, AutoSize = true, Padding = new Padding(8, 6, 8, 4), FlowDirection = FlowDirection.TopDown };
            summaryRow.Controls.Add(_summary);
            summaryRow.Controls.Add(_status);
            summaryRow.Controls.Add(_note);

            _results.Columns.Add("Status", "Result");
            _results.Columns.Add("Id", "Rule");
            _results.Columns.Add("Title", "Check");
            _results.Columns.Add("Message", "Outcome");
            _results.Columns.Add("Count", "Issues");
            _results.Columns["Status"].Width = 95;
            _results.Columns["Id"].Width = 170;
            _results.Columns["Title"].Width = 380;
            _results.Columns["Message"].AutoSizeMode = DataGridViewAutoSizeColumnMode.Fill;
            _results.Columns["Count"].Width = 60;

            _findings.MultiSelect = true;
            _findings.Columns.Add("Element", "Element");
            _findings.Columns.Add("Category", "Category");
            _findings.Columns.Add("Problem", "Problem");
            _findings.Columns.Add("Found", "Found");
            _findings.Columns.Add("Suggested", "Suggested fix");
            _findings.Columns.Add("Confirm", "Team to confirm");
            _findings.Columns.Add("Level", "Level");
            _findings.Columns.Add("Justification", "Justification");
            _findings.Columns.Add("Id", "Id");
            // Only the justification of a minor finding can be typed in.
            _findings.ReadOnly = false;
            foreach (DataGridViewColumn c in _findings.Columns) c.ReadOnly = c.Name != "Justification";
            _findings.Columns["Confirm"].Width = 190;
            _findings.Columns["Confirm"].Visible = false;
            _findings.Columns["Level"].Width = 100;
            _findings.Columns["Level"].Visible = false;
            _findings.Columns["Justification"].Width = 230;
            _findings.Columns["Justification"].Visible = false;
            _findings.Columns["Element"].Width = 230;
            _findings.Columns["Category"].Width = 120;
            _findings.Columns["Problem"].AutoSizeMode = DataGridViewAutoSizeColumnMode.Fill;
            _findings.Columns["Found"].Width = 200;
            _findings.Columns["Suggested"].Width = 230;
            _findings.Columns["Id"].Width = 80;

            var lower = new SplitContainer { Dock = DockStyle.Fill, Orientation = Orientation.Vertical };
            lower.Panel1.Controls.Add(_findings);
            lower.Panel2.Controls.Add(_detail);
            lower.Panel2.Controls.Add(_picture);
            Shown += (s, e) => { try { lower.SplitterDistance = (int)(lower.Width * 0.72); } catch (Exception) { } };
            lower.SizeChanged += (s, e) => { if (_embedded && !_lowerSet && lower.Width > 200) { _lowerSet = true; try { lower.SplitterDistance = (int)(lower.Width * 0.72); } catch (Exception) { } } };

            var split = new SplitContainer { Dock = DockStyle.Fill, Orientation = Orientation.Horizontal };
            split.Panel1.Controls.Add(_results);
            split.Panel2.Controls.Add(lower);
            Shown += (s, e) => { try { split.SplitterDistance = (int)(split.Height * 0.55); } catch (Exception) { } };
            split.SizeChanged += (s, e) => { if (_embedded && !_splitSet && split.Height > 200) { _splitSet = true; try { split.SplitterDistance = (int)(split.Height * 0.55); } catch (Exception) { } } };

            var buttons = new FlowLayoutPanel { Dock = DockStyle.Bottom, AutoSize = true, FlowDirection = FlowDirection.RightToLeft, Padding = new Padding(8) };
            buttons.Controls.Add(_close);
            buttons.Controls.Add(_saveData);
            buttons.Controls.Add(_export);
            buttons.Controls.Add(_review);
            buttons.Controls.Add(_saveReport);
            buttons.Controls.Add(_show);
            var note = new Label
            {
                Text = "Read-only: the checker never changes the model. Double-click a finding to show it.",
                AutoSize = true,
                ForeColor = Color.DimGray,
                Padding = new Padding(0, 7, 30, 0),
            };
            buttons.Controls.Add(note);

            var body = new Panel { Dock = DockStyle.Fill, Padding = new Padding(8, 0, 8, 0) };
            body.Controls.Add(split);

            Controls.Add(body);
            Controls.Add(buttons);
            Controls.Add(summaryRow);
            Controls.Add(top);
        }

        // ---------------- rule set and profile pickers ----------------

        private sealed class FileChoice
        {
            public FileChoice(string path) { Path = path; }
            public string Path { get; }
            public override string ToString() => System.IO.Path.GetFileName(Path);
        }

        private void FillPickers()
        {
            var folder = AddinSettings.RulesFolder;
            // Install backups ("backup-..." folders) and retired rule sets are never offered.
            var files = RuleSetLoader.FilesIn(folder, "*.json")
                .Where(f => !RuleSetLoader.RetiredFiles.Contains(Path.GetFileName(f), StringComparer.OrdinalIgnoreCase)).ToList();
            foreach (var f in files.Where(IsRuleSet)) _rules.Items.Add(new FileChoice(f));
            _profile.Items.Add("(none)");
            foreach (var f in files.Where(f => !IsRuleSet(f) && !f.EndsWith(".proposals.json", StringComparison.OrdinalIgnoreCase) && !f.EndsWith(".corrections.json", StringComparison.OrdinalIgnoreCase))) _profile.Items.Add(new FileChoice(f));

            _register.Items.Add("(none)");
            foreach (var f in RuleSetLoader.FilesIn(folder)
                         .Where(f => f.EndsWith(".xlsx", StringComparison.OrdinalIgnoreCase) || f.EndsWith(".csv", StringComparison.OrdinalIgnoreCase))
                         .Where(f => !f.EndsWith(".review.xlsx", StringComparison.OrdinalIgnoreCase) && !f.EndsWith(".scope.xlsx", StringComparison.OrdinalIgnoreCase)))
                _register.Items.Add(new FileChoice(f));
            Pick(_register, _session.RegisterPath ?? _settings.RegisterPath);
            if (_register.SelectedIndex < 0) _register.SelectedIndex = 0;

            if (_tool is not null)
            {
                // The rule set of the tool asked for; the last one used for that tool wins when there are several.
                var last = _session.RulesPath ?? _settings.RulesPath;
                int first = -1;
                for (int i = 0; i < _rules.Items.Count; i++)
                {
                    if (_rules.Items[i] is not FileChoice c || !string.Equals(ToolOf(c.Path), _tool, StringComparison.OrdinalIgnoreCase)) continue;
                    if (first < 0) first = i;
                    if (string.Equals(c.Path, last, StringComparison.OrdinalIgnoreCase)) { first = i; break; }
                }
                if (first >= 0) _rules.SelectedIndex = first;
            }
            if (_rules.SelectedIndex < 0) Pick(_rules, _session.RulesPath ?? _settings.RulesPath);
            if (_rules.SelectedIndex < 0 && _rules.Items.Count > 0) _rules.SelectedIndex = 0;
            Pick(_profile, _session.ProfilePath ?? _settings.ProfilePath);
            if (_profile.SelectedIndex < 0) PickMatchingProfile();
            _rules.SelectedIndexChanged += (s, e) => PickMatchingProfile();

            if (_rules.Items.Count == 0)
                _status.Text = $"No rule sets found in {folder}. Use Browse to pick a .rules.json file.";
        }

        private static string? ToolOf(string path)
        {
            try { return RuleSetLoader.Load(path).Tool; } catch (Exception) { return null; }
        }

        private static bool IsRuleSet(string path) => path.EndsWith(".rules.json", StringComparison.OrdinalIgnoreCase);

        private static void Pick(ComboBox box, string? path)
        {
            if (string.IsNullOrEmpty(path) || !File.Exists(path)) return;
            for (int i = 0; i < box.Items.Count; i++)
                if (box.Items[i] is FileChoice c && string.Equals(c.Path, path, StringComparison.OrdinalIgnoreCase)) { box.SelectedIndex = i; return; }
            box.SelectedIndex = box.Items.Add(new FileChoice(path!));
        }

        /// <summary>"ksia-qa.rules.json" goes with "ksia.project-profile.json": same first word.</summary>
        private void PickMatchingProfile()
        {
            if (_rules.SelectedItem is not FileChoice r) { if (_profile.Items.Count > 0) _profile.SelectedIndex = 0; return; }
            var word = FirstWord(Path.GetFileName(r.Path));
            for (int i = 0; i < _profile.Items.Count; i++)
                if (_profile.Items[i] is FileChoice c && FirstWord(Path.GetFileName(c.Path)) == word) { _profile.SelectedIndex = i; return; }
            if (_profile.SelectedIndex < 0) _profile.SelectedIndex = 0;
        }

        private static string FirstWord(string name) =>
            new string(name.TakeWhile(char.IsLetterOrDigit).ToArray()).ToLowerInvariant();

        private void Browse(ComboBox box, string filter)
        {
            using var dlg = new OpenFileDialog { Filter = filter, InitialDirectory = Directory.Exists(AddinSettings.RulesFolder) ? AddinSettings.RulesFolder : "" };
            if (dlg.ShowDialog(this) == DialogResult.OK) Pick(box, dlg.FileName);
        }

        private string? RulesPath => (_rules.SelectedItem as FileChoice)?.Path;
        private string? ProfilePath => (_profile.SelectedItem as FileChoice)?.Path;
        private string? RegisterPath => (_register.SelectedItem as FileChoice)?.Path;

        private void RememberChoices()
        {
            // Read again first: another tab may have saved its choices meanwhile.
            var _settings = AddinSettings.Load();
            _settings.RulesPath = RulesPath;
            _settings.ProfilePath = ProfilePath;
            _settings.RegisterPath = RegisterPath;
            _settings.IncludeProposed = _proposed.Checked;
            _settings.IncludeGeometry = _geometry.Checked;
            _settings.HidePassed = _hidePassed.Checked;
            _settings.Pictures = _pictures.Checked;
            _settings.Save();
        }

        // ---------------- running ----------------

        private void RunCheck()
        {
            // The work is in its own method so that a load problem (a missing or mismatched DLL, found when that method
            // is compiled) is caught and explained here instead of crashing Revit / Civil 3D's message loop.
            try { RunCheckCore(); }
            catch (Exception ex)
            {
                AddinSettings.Log($"ERROR (load) {_host.ProductName} | {_host.ModelName} | {ex}");
                MessageBox.Show(this,
                    "The checker could not start:\n\n" + ex.Message +
                    "\n\nClose " + _host.ProductName + ", run Install.cmd again from the latest zip, then reopen." +
                    "\nDetails are in " + Path.Combine(AddinSettings.Folder, "log.txt") + ".",
                    Text, MessageBoxButtons.OK, MessageBoxIcon.Warning);
                Cursor = Cursors.Default;
                _run.Enabled = true;
            }
        }

        [System.Runtime.CompilerServices.MethodImpl(System.Runtime.CompilerServices.MethodImplOptions.NoInlining)]
        private void RunCheckCore()
        {
            if (RulesPath is null) { MessageBox.Show(this, "Pick a rule set first.", Text, MessageBoxButtons.OK, MessageBoxIcon.Information); return; }
            // A retired or backup rule set (picked with Browse) gives old results: say so before running it.
            if (RuleSetLoader.RetiredReason(RulesPath) is { } retired &&
                MessageBox.Show(this, retired + "\n\nRun it anyway?", Text, MessageBoxButtons.YesNo, MessageBoxIcon.Warning) != DialogResult.Yes)
                return;
            var started = DateTime.Now;
            LastRunWorked = false;
            using var work = StepTrace.Work($"{_host.ProductName} | check | {_host.ModelName} | {Path.GetFileName(RulesPath)}");
            Cursor = Cursors.WaitCursor;
            _run.Enabled = false;
            try
            {
                SetStatus("Loading the rule set and project profile...");
                var rules = RuleSetLoader.Load(RulesPath);
                if (_geometry.Checked && BuiltInRules.TakesGeometry(rules)) rules = BuiltInRules.WithGeometry(rules);
                var profile = ProfilePath is null ? new ProjectProfile(new JsonObject()) : ProjectProfile.Load(ProfilePath);
                DocumentRegister? register = null;
                if (RegisterPath is not null)
                {
                    SetStatus("Reading the MIDP export...");
                    try { register = DocumentRegister.Load(RegisterPath, Setting(profile, "$profile.register.sheet"), Setting(profile, "$profile.register.keyColumn")); }
                    catch (Exception ex)
                    {
                        AddinSettings.Log("MIDP: " + ex);
                        MessageBox.Show(this, "The MIDP file could not be read, so the checks that need it will show as not checked:\n\n" + ex.Message,
                            Text, MessageBoxButtons.OK, MessageBoxIcon.Warning);
                    }
                }
                var parameters = RuleNeeds.ParameterNames(rules, profile);
                var tolerances = GeometryTolerances.From(profile);

                SetStatus("Reading the model...");
                if (_host is ISharedReader shared && !shared.KeepRead)
                    shared.GeometryNeeded = rules.Tool is null || string.Equals(rules.Tool, "graphical", StringComparison.OrdinalIgnoreCase);
                var model = _host.ReadModel(parameters, tolerances, SetStatus);
                model.Tolerances = new Dictionary<string, double>(tolerances);
                var readSeconds = (DateTime.Now - started).TotalSeconds;

                SetStatus("Checking...");
                StepTrace.Step("checking what was read");
                var runner = new CheckRunner(rules, profile, new CheckOptions { IncludeProposed = _proposed.Checked, Register = register, MaxFindingsPerRule = MaxFindings });
                _session.Register = register;
                _session.Profile = profile;
                _report = runner.Run(model, ProfilePath is null ? null : Path.GetFileNameWithoutExtension(ProfilePath));

                LoadJustifications();
                _session.Report = _report;
                _session.ModelPath = _host.ModelPath;
                _session.RulesPath = RulesPath;
                _session.ProfilePath = ProfilePath;
                _session.RegisterPath = RegisterPath;
                RememberChoices();

                LastRunWorked = true;
                FillResults();
                ReportChanged?.Invoke(this, EventArgs.Empty);
                var total = (DateTime.Now - started).TotalSeconds;
                // First of all: the splash screen and the MIDP do not give the same design stage.
                SetStatus((_report.StageWarning is { } stageWarning ? "WARNING, design stage: " + stageWarning + "  " : "") + $"Checked {model.Elements.Count:N0} elements in {total:0.#} s (reading the model {readSeconds:0.#} s)."
                          + (model.ReadNotes.Count > 0 ? $"  {model.ReadNotes.Count} note(s) on what could not be read: see the report." : ""));
                AddinSettings.Log($"{_host.ProductName} | {_host.ModelName} | {Path.GetFileName(RulesPath)} | {model.Elements.Count} elements | {total:0.0}s | checker version {ToolVersion.Number}");
            }
            catch (Exception ex)
            {
                AddinSettings.Log($"ERROR {_host.ProductName} | {_host.ModelName} | {ex}");
                SetStatus("The check stopped with an error.");
                MessageBox.Show(this,
                    "The check stopped with an error:\n\n" + ex.Message +
                    "\n\nThe details are in " + Path.Combine(AddinSettings.Folder, "log.txt") + ". Please send that file to support.",
                    Text, MessageBoxButtons.OK, MessageBoxIcon.Warning);
            }
            finally
            {
                Cursor = Cursors.Default;
                _run.Enabled = true;
                UpdateButtons();
            }
        }

        /// <summary>Every finding goes into the reports and the Excel; this only stops a runaway list.</summary>
        private const int MaxFindings = 5000;

        // Kept with the session, so the review comments and the ACC summary still have them when the window is opened again.
        private DocumentRegister? _registerUsed => _session.Register;
        private ProjectProfile? _profileUsed => _session.Profile;

        private static string? Setting(ProjectProfile profile, string key) =>
            profile.HasValue(key) ? profile.ResolveString(key) : null;

        private void SetStatus(string text)
        {
            _status.Text = text;
            _status.Refresh();
        }

        // ---------------- results ----------------

        private static Color Colour(ResultStatus s) => s switch
        {
            ResultStatus.Pass => Color.FromArgb(220, 242, 222),
            ResultStatus.Fail => Color.FromArgb(250, 214, 210),
            ResultStatus.Review => Color.FromArgb(255, 236, 196),
            ResultStatus.NotChecked => Color.FromArgb(232, 232, 232),
            ResultStatus.Manual => Color.FromArgb(222, 232, 250),
            _ => SystemColors.Window,
        };

        private void FillResults()
        {
            _results.Rows.Clear();
            _findings.Rows.Clear();
            _detail.Text = "";
            if (_report is null) { _summary.Text = ""; return; }

            var r = _report;
            var score = r.Score is { } sc ? $"Score {sc:0.#}%   " : "";
            _summary.Text = $"{score}Pass {r.Count(ResultStatus.Pass)}   Fail {r.Count(ResultStatus.Fail)}   Review {r.Count(ResultStatus.Review)}   " +
                            $"Not checked {r.Count(ResultStatus.NotChecked)}   Manual {r.Count(ResultStatus.Manual)}   Not applicable {r.Count(ResultStatus.NotApplicable)}" +
                            (r.SkippedNote is { } skipped ? "   ·   " + skipped : "");

            foreach (var res in HtmlReport.Order(r.Results))
            {
                if (_hidePassed.Checked && res.Status is ResultStatus.Pass or ResultStatus.NotApplicable) continue;
                var title = res.Rule.Title + (res.Rule.Status == RuleStatus.Proposed ? "  (not yet approved)" : "");
                var issues = res.FailCount > 0 ? res.FailCount.ToString() : res.Findings.Count > 0 ? res.Findings.Count.ToString() : "";
                int i = _results.Rows.Add(HtmlReport.Label(res.Status), res.Rule.Id, title, res.Message, issues);
                _results.Rows[i].Tag = res;
                _results.Rows[i].Cells[0].Style.BackColor = Colour(res.Status);
            }
            if (_results.Rows.Count > 0) _results.Rows[0].Selected = true;
            FillFindings();
        }

        private RuleResult? SelectedResult =>
            _results.SelectedRows.Count > 0 ? _results.SelectedRows[0].Tag as RuleResult : null;

        private void FillFindings()
        {
            _findings.Rows.Clear();
            var res = SelectedResult;
            if (res is null) { _detail.Text = ""; _picture.Picture = null; UpdateButtons(); return; }
            // The geometry checks have a level and room for a justification; the other checks do not need the columns.
            _findings.Columns["Level"].Visible = res.Findings.Any(f => f.Level is not null);
            _findings.Columns["Confirm"].Visible = res.Findings.Any(f => !string.IsNullOrEmpty(f.Confirm));
            _findings.Columns["Justification"].Visible = res.Findings.Any(f => f.Level == FindingLevels.Minor);
            _findings.Columns["Found"].Visible = !_findings.Columns["Level"].Visible;
            foreach (var f in res.Findings)
            {
                int i = _findings.Rows.Add(f.ElementName ?? "(model)", f.Category ?? "", f.Problem, f.Found ?? "", f.SuggestedShown, f.Confirm ?? "",
                    FindingLevels.NameOf(f.Level), f.Justification ?? "", f.ElementId ?? "");
                _findings.Rows[i].Tag = f;
                if (f.Level != FindingLevels.Minor) _findings.Rows[i].Cells["Justification"].ReadOnly = true;
            }
            _findings.ClearSelection();

            ShowDetail();
            UpdateButtons();
        }

        /// <summary>
        /// The box at the bottom right. With one finding selected: what is there, what it should be and what to do, with
        /// the model's real values. With none: the check's outcome and its first findings (see FindingText).
        /// </summary>
        private void ShowDetail()
        {
            var res = SelectedResult;
            if (res is null) { _detail.Text = ""; _picture.Picture = null; return; }
            var picked = _findings.SelectedRows.Cast<DataGridViewRow>().Select(r => r.Tag).OfType<Finding>().ToList();
            _picture.Picture = picked.Count == 1 ? picked[0].Picture : null;
            var lines = FindingText.Panel(res, picked.Count == 1 ? picked[0] : null);
            _detail.Text = string.Join(Environment.NewLine, lines);
            _detail.SelectionStart = 0; _detail.ScrollToCaret();
        }

        private void LoadJustifications()
        {
            if (_report is null) return;
            try
            {
                _justifications = Justifications.Load(Path.Combine(AddinSettings.Folder, "Justifications"), _report.Model.FileName);
                _justifications.Apply(_report);
            }
            catch (Exception ex) { AddinSettings.Log("Justifications: " + ex); SetStatus("The saved justifications could not be read: " + ex.Message); }
        }

        private void KeepJustification(int row)
        {
            if (row < 0 || SelectedResult is not { } res || _findings.Rows[row].Tag is not Finding f || f.Level != FindingLevels.Minor) return;
            var text = _findings.Rows[row].Cells["Justification"].Value as string;
            if (string.Equals(text ?? "", f.Justification ?? "", StringComparison.Ordinal)) return;
            try
            {
                if (_justifications is null) { f.Justification = text; SetStatus("This justification is kept only until the window closes."); return; }
                _justifications.Set(res.Rule.Id, f, text);
                SetStatus("Justification saved. It goes into the report and comes back on the next check of this model.");
                ReportChanged?.Invoke(this, EventArgs.Empty);
            }
            catch (Exception ex) { AddinSettings.Log("Justification: " + ex); SetStatus("The justification could not be saved: " + ex.Message); }
        }

        private void UpdateButtons()
        {
            _saveReport.Enabled = _report is not null;
            _saveData.Enabled = _report is not null;
            _export.Enabled = _report is not null;
            _review.Enabled = _report is not null;
            _show.Enabled = SelectedResult?.Findings.Any(f => !string.IsNullOrEmpty(f.ElementId)) ?? false;
        }

        // ---------------- actions ----------------

        private void ShowSelected()
        {
            var res = SelectedResult;
            if (res is null) return;
            var picked = _findings.SelectedRows.Cast<DataGridViewRow>().Select(r => r.Tag).OfType<Finding>().ToList();
            var source = picked.Count > 0 ? picked : res.Findings;
            ShowRequest.Clear();
            // Both parts of a clash, or all the parts of one finding, are shown together.
            ShowRequest.AddRange(source.SelectMany(f => new[] { f.ElementId ?? "" }.Concat(f.OtherIds ?? new List<string>())).Where(id => id.Length > 0).Distinct());
            if (ShowRequest.Count == 0) return;
            if (_embedded) { ShowRequested?.Invoke(this, EventArgs.Empty); return; }
            DialogResult = DialogResult.OK;
            Close();
        }

        private string DefaultName(string what) =>
            $"{Path.GetFileNameWithoutExtension(_host.ModelName)} - {what} {DateTime.Now:yyyy-MM-dd HHmm}";

        private void SaveReport()
        {
            if (_report is null) return;
            using var dlg = new SaveFileDialog
            {
                Filter = "Web page report (*.html)|*.html|Spreadsheet (*.csv)|*.csv|Findings for the BIM Agent (*.json)|*.json",
                FileName = Safe(DefaultName("check")),
                InitialDirectory = ReportFolder(),
            };
            if (dlg.ShowDialog(this) != DialogResult.OK) return;
            try
            {
                if (dlg.FileName.EndsWith(".json", StringComparison.OrdinalIgnoreCase))
                {
                    // The same findings JSON as the command line's --json and the agent's tools.
                    File.WriteAllText(dlg.FileName, ReportJson.Write(_report, _tool ?? (_rules.SelectedItem is FileChoice fc ? ToolOf(fc.Path) : null)), new System.Text.UTF8Encoding(false));
                    SetStatus("Findings saved: " + dlg.FileName);
                    return;
                }
                var csv = dlg.FileName.EndsWith(".csv", StringComparison.OrdinalIgnoreCase);
                if (!csv) AddSnapshots();
                File.WriteAllText(dlg.FileName, csv ? HtmlReport.Csv(_report) : HtmlReport.Build(_report), new System.Text.UTF8Encoding(true));
                if (!csv) Process.Start(new ProcessStartInfo(dlg.FileName) { UseShellExecute = true });
                SetStatus("Report saved: " + dlg.FileName);
            }
            catch (Exception ex)
            {
                MessageBox.Show(this, "Could not save the report: " + ex.Message, Text, MessageBoxButtons.OK, MessageBoxIcon.Warning);
            }
        }

        /// <summary>Most pictures put in one report (each takes a moment to make).</summary>
        private const int MaxSnapshots = 60;

        /// <summary>Adds a picture to each finding whose rule asks for one (geometry problems), up to <see cref="MaxSnapshots"/>.</summary>
        private void AddSnapshots()
        {
            if (_report is null || !_pictures.Checked) return;
            var wanted = _report.Results
                .Where(r => r.Rule.Fix?.Snapshot == true && r.Status is ResultStatus.Fail or ResultStatus.Review)
                .SelectMany(r => r.Findings)
                .Where(f => !string.IsNullOrEmpty(f.ElementId) && f.Image is null)
                .Take(MaxSnapshots)
                .ToList();
            if (wanted.Count == 0) return;
            Cursor = Cursors.WaitCursor;
            try
            {
                SetStatus($"Making {wanted.Count} snapshot picture(s) for the report...");
                var pictures = _host.Snapshots(wanted.Select(f => f.ElementId!).Distinct().ToList(), SetStatus);
                foreach (var f in wanted)
                    if (pictures.TryGetValue(f.ElementId!, out var png) && png.Length > 0)
                        f.Image = "data:image/png;base64," + Convert.ToBase64String(png);
            }
            catch (Exception ex)
            {
                AddinSettings.Log("Snapshots: " + ex);
                SetStatus("Snapshots could not be made: " + ex.Message);
            }
            finally { Cursor = Cursors.Default; }
        }

        private void SaveModelData()
        {
            if (_report is null) return;
            using var dlg = new SaveFileDialog
            {
                Filter = "Model data (*.json)|*.json",
                FileName = Safe(DefaultName("model data")),
                InitialDirectory = ReportFolder(),
            };
            if (dlg.ShowDialog(this) != DialogResult.OK) return;
            try
            {
                File.WriteAllText(dlg.FileName, _report.Model.ToJson());
                SetStatus("Model data saved: " + dlg.FileName);
            }
            catch (Exception ex)
            {
                MessageBox.Show(this, "Could not save the model data: " + ex.Message, Text, MessageBoxButtons.OK, MessageBoxIcon.Warning);
            }
        }

        /// <summary>
        /// Saves a model package (.bimpkg) to carry to the computer that runs the BIM Agent:
        /// the model data, pictures of geometry problems, and the rule set and profile used here.
        /// Nothing is sent anywhere: it is only a file.
        /// </summary>
        private void ExportPackage()
        {
            if (_report is null) return;
            using var dlg = new SaveFileDialog
            {
                Filter = "BIM Agent model package (*.bimpkg)|*.bimpkg",
                FileName = Safe(DefaultName("package")),
                InitialDirectory = ReportFolder(),
            };
            if (dlg.ShowDialog(this) != DialogResult.OK) return;
            try
            {
                AddSnapshots();
                var pkg = new ModelPackage { Model = _report.Model };
                foreach (var f in _report.Results.SelectMany(r => r.Findings))
                    if (!string.IsNullOrEmpty(f.ElementId) && f.Image is { } img && img.StartsWith("data:image/png;base64,", StringComparison.Ordinal))
                        pkg.Pictures[f.ElementId!] = Convert.FromBase64String(img.Substring("data:image/png;base64,".Length));
                if (RulesPath is not null && File.Exists(RulesPath)) pkg.RuleFiles[Path.GetFileName(RulesPath)] = File.ReadAllText(RulesPath);
                if (ProfilePath is not null && File.Exists(ProfilePath)) pkg.RuleFiles[Path.GetFileName(ProfilePath)] = File.ReadAllText(ProfilePath);
                if (_registerUsed is not null) pkg.RuleFiles[ModelPackage.RegisterFileName] = _registerUsed.ToCsv();
                pkg.Manifest.ReadBy = _host.ProductName;
                pkg.Manifest.Platform = _host.Platform;
                pkg.Manifest.ModelFile = _host.ModelName;
                pkg.Manifest.RuleSet = RulesPath is null ? null : Path.GetFileName(RulesPath);
                pkg.Manifest.Profile = ProfilePath is null ? null : Path.GetFileName(ProfilePath);
                pkg.Manifest.CheckSummary = Enum.GetValues(typeof(ResultStatus)).Cast<ResultStatus>()
                    .ToDictionary(s => s.ToString(), s => _report.Count(s));
                pkg.Save(dlg.FileName);
                var mb = new FileInfo(dlg.FileName).Length / 1024.0 / 1024.0;
                SetStatus($"Package saved ({mb:0.0} MB, {pkg.Pictures.Count} pictures): {dlg.FileName}");
                AddinSettings.Log($"Package | {_host.ModelName} | {pkg.Model.Elements.Count} elements | {pkg.Pictures.Count} pictures | {dlg.FileName}");
                MessageBox.Show(this,
                    "Package saved:\n" + dlg.FileName +
                    "\n\nCopy this file to the computer that runs the BIM Agent and drop it into the chat." +
                    "\nIt holds the model data (names, values, findings) and pictures, not the model file itself.",
                    Text, MessageBoxButtons.OK, MessageBoxIcon.Information);
            }
            catch (Exception ex)
            {
                AddinSettings.Log("Package: " + ex);
                MessageBox.Show(this, "Could not save the package: " + ex.Message, Text, MessageBoxButtons.OK, MessageBoxIcon.Warning);
            }
        }

        /// <summary>
        /// Saves the failed checks as review comments for an ACC review: ready-to-paste text, the splash screen picture
        /// with each wrong field circled and its correct value, a findings file, and instructions for Claude in Chrome.
        /// Nothing is posted anywhere.
        /// </summary>
        private void SaveReviewComments()
        {
            if (_report is null) return;
            using var dlg = new SaveFileDialog
            {
                Filter = "Review comments (*.txt)|*.txt",
                FileName = Safe(DefaultName("review comments")),
                InitialDirectory = ReportFolder(),
            };
            if (dlg.ShowDialog(this) != DialogResult.OK) return;
            Cursor = Cursors.WaitCursor;
            try
            {
                var basePath = Path.Combine(Path.GetDirectoryName(dlg.FileName) ?? "", Path.GetFileNameWithoutExtension(dlg.FileName));
                var row = _registerUsed?.Find(_report.Model.FileName);
                var docNumber = row is null ? null : row[_registerUsed!.KeyColumn];
                var registerName = _profileUsed?.HasValue("$profile.register.name") == true ? _profileUsed.ResolveString("$profile.register.name") : (_registerUsed is null ? null : "register");
                var rc = ReviewComments.From(_report, _profileUsed, docNumber, registerName);

                // Pictures of the title blocks with problems: the plain picture and one with the markups drawn on it.
                var ids = rc.Comments.Where(c => c.Markup is not null && !string.IsNullOrEmpty(c.ElementId)).Select(c => c.ElementId!).Distinct().ToList();
                if (ids.Count > 0 && _pictures.Checked)
                {
                    SetStatus("Making the splash screen picture...");
                    var pictures = _host.Snapshots(ids, SetStatus);
                    int k = 0;
                    foreach (var id in ids)
                    {
                        if (!pictures.TryGetValue(id, out var png) || png.Length == 0) continue;
                        var el = _report.Model.Elements.FirstOrDefault(e => e.Id == id);
                        var name = el?.Get("Layout") ?? el?.Get("SheetName") ?? el?.Name ?? "sheet";
                        var suffix = ids.Count > 1 ? $" {++k}" : "";
                        var plain = $"{basePath} - {Safe(name)}{suffix}.png";
                        var marked = $"{basePath} - {Safe(name)}{suffix} marked up.png";
                        File.WriteAllBytes(plain, png);
                        File.WriteAllBytes(marked, MarkupPicture.Draw(png, rc.Comments.Where(c => c.ElementId == id)));
                        rc.Sheets[id] = new ReviewSheet { Name = name, Image = Path.GetFileName(plain), MarkedUpImage = Path.GetFileName(marked) };
                    }
                }

                var txt = basePath + ".txt";
                var json = basePath + ".json";
                var md = basePath + " - for Claude in Chrome.md";
                var utf8 = new System.Text.UTF8Encoding(true);
                File.WriteAllText(txt, rc.ToText(), utf8);
                File.WriteAllText(json, rc.ToJson(), new System.Text.UTF8Encoding(false));
                File.WriteAllText(md, rc.AgentInstructions(Path.GetFileName(json), Path.GetFileName(txt)), new System.Text.UTF8Encoding(false));
                try { Clipboard.SetText(rc.ToText()); } catch (Exception) { }
                SetStatus($"{rc.Comments.Count} review comment(s) saved and copied to the clipboard: {txt}");
                AddinSettings.Log($"Review comments | {_host.ModelName} | {rc.Comments.Count} | {txt}");
                Process.Start(new ProcessStartInfo("explorer.exe", "/select,\"" + txt + "\"") { UseShellExecute = true });
            }
            catch (Exception ex)
            {
                AddinSettings.Log("Review comments: " + ex);
                MessageBox.Show(this, "Could not save the review comments: " + ex.Message, Text, MessageBoxButtons.OK, MessageBoxIcon.Warning);
            }
            finally { Cursor = Cursors.Default; }
        }

        /// <summary>Where reports of this model go by default: next to the model, or Documents.</summary>
        public string ReportFolder()
        {
            var dir = string.IsNullOrEmpty(_host.ModelPath) ? null : Path.GetDirectoryName(_host.ModelPath);
            return dir is not null && Directory.Exists(dir) ? dir : Environment.GetFolderPath(Environment.SpecialFolder.MyDocuments);
        }

        private static string Safe(string name) =>
            new string(name.Select(c => Path.GetInvalidFileNameChars().Contains(c) ? '_' : c).ToArray());
    }
}
