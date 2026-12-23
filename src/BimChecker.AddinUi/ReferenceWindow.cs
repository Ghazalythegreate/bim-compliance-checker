using System;
using System.Drawing;
using System.IO;
using System.Linq;
using System.Windows.Forms;
using BimChecker.Core.Reference;

namespace BimChecker.AddinUi
{
    /// <summary>
    /// "Collect reference model": reads the drawing's geometry, suggests the type of each network (the person confirms or
    /// changes it), asks whether the model is an approved example or one with problems, and saves one file to send for
    /// learning. Read-only: nothing in the drawing is changed. No AI.
    /// </summary>
    public sealed class ReferenceWindow : Form
    {
        private readonly IReferenceCollector _collector;
        private ReferenceModel? _model;

        private readonly Label _status = new Label { AutoSize = true, ForeColor = Color.FromArgb(0x52, 0x60, 0x6D), Padding = new Padding(0, 4, 0, 8) };
        private readonly DataGridView _grid = new DataGridView
        {
            Dock = DockStyle.Fill,
            AllowUserToAddRows = false,
            AllowUserToDeleteRows = false,
            AllowUserToResizeRows = false,
            RowHeadersVisible = false,
            SelectionMode = DataGridViewSelectionMode.CellSelect,
            BackgroundColor = SystemColors.Window,
            BorderStyle = BorderStyle.FixedSingle,
            EditMode = DataGridViewEditMode.EditOnEnter,
        };
        private readonly RadioButton _approved = new RadioButton { Text = "Approved example (good to learn from)", AutoSize = true, Checked = true };
        private readonly RadioButton _problems = new RadioButton { Text = "Example with problems", AutoSize = true };
        private readonly TextBox _comment = new TextBox { Multiline = true, Height = 54, Dock = DockStyle.Fill, ScrollBars = ScrollBars.Vertical };
        private readonly Button _save = new Button { Text = "Save reference file...", Width = 170, Height = 32, Enabled = false };
        private readonly Button _close = new Button { Text = "Close", Width = 90, Height = 28, DialogResult = DialogResult.Cancel };

        public ReferenceWindow(IReferenceCollector collector, string modelName)
        {
            _collector = collector;
            Text = $"Collect reference model - {modelName} - version {BimChecker.Core.ToolVersion.Number}";
            StartPosition = FormStartPosition.CenterParent;
            Size = new Size(1100, 640);
            MinimumSize = new Size(820, 480);
            Font = SystemFonts.MessageBoxFont ?? Font;
            ShowIcon = false;
            CancelButton = _close;
            _save.Font = new Font(Font, FontStyle.Bold);

            var intro = new Label
            {
                Text = "Saves this drawing's geometry in one file, to learn what good networks of each type look like: pipe and duct " +
                       "centrelines and outer sizes, structures, pressure parts, alignments, profiles, ground levels, blocks (poles) and linework. " +
                       "Check the type of each network, then save. The drawing is not changed and is not included in the file.",
                Dock = DockStyle.Top,
                Height = 48,
            };

            var typeColumn = new DataGridViewComboBoxColumn
            {
                Name = "Type", HeaderText = "Network type (check this)", Width = 210, FlatStyle = FlatStyle.Flat,
                DisplayStyle = DataGridViewComboBoxDisplayStyle.ComboBox,
            };
            typeColumn.Items.Add("");
            foreach (var t in NetworkTypes.All) typeColumn.Items.Add(t.Name);
            _grid.Columns.Add(new DataGridViewTextBoxColumn { Name = "Network", HeaderText = "Network", Width = 260, ReadOnly = true });
            _grid.Columns.Add(new DataGridViewTextBoxColumn { Name = "Kind", HeaderText = "Kind", Width = 80, ReadOnly = true });
            _grid.Columns.Add(new DataGridViewTextBoxColumn { Name = "Parts", HeaderText = "Parts", Width = 55, ReadOnly = true });
            _grid.Columns.Add(typeColumn);
            _grid.Columns.Add(new DataGridViewTextBoxColumn { Name = "Why", HeaderText = "Why this type was suggested", ReadOnly = true, AutoSizeMode = DataGridViewAutoSizeColumnMode.Fill });
            _grid.Columns["Parts"]!.DefaultCellStyle.Alignment = DataGridViewContentAlignment.MiddleRight;
            _grid.DataError += (s, e) => e.ThrowException = false;

            var example = new TableLayoutPanel { Dock = DockStyle.Bottom, Height = 120, ColumnCount = 2, Padding = new Padding(0, 10, 0, 0) };
            example.ColumnStyles.Add(new ColumnStyle(SizeType.Absolute, 300));
            example.ColumnStyles.Add(new ColumnStyle(SizeType.Percent, 100));
            var choice = new FlowLayoutPanel { FlowDirection = FlowDirection.TopDown, Dock = DockStyle.Fill, AutoSize = true };
            choice.Controls.Add(new Label { Text = "This model is:", AutoSize = true, Font = new Font(Font, FontStyle.Bold) });
            choice.Controls.Add(_approved);
            choice.Controls.Add(_problems);
            var note = new Panel { Dock = DockStyle.Fill };
            note.Controls.Add(_comment);
            note.Controls.Add(new Label { Text = "Comment (optional): what is good or wrong in it", Dock = DockStyle.Top, Height = 22, Font = new Font(Font, FontStyle.Bold) });
            example.Controls.Add(choice, 0, 0);
            example.Controls.Add(note, 1, 0);

            var bottom = new FlowLayoutPanel { Dock = DockStyle.Bottom, AutoSize = true, FlowDirection = FlowDirection.RightToLeft, Padding = new Padding(0, 10, 0, 0) };
            bottom.Controls.Add(_close);
            bottom.Controls.Add(_save);

            var body = new Panel { Dock = DockStyle.Fill, Padding = new Padding(14) };
            body.Controls.Add(_grid);
            body.Controls.Add(_status);
            body.Controls.Add(intro);
            body.Controls.Add(example);
            body.Controls.Add(bottom);
            _status.Dock = DockStyle.Top;
            Controls.Add(body);

            _save.Click += (s, e) => Save();
            Shown += (s, e) => Collect();
        }

        private void Collect()
        {
            UseWaitCursor = true;
            try
            {
                _model = _collector.CollectReference(text => { _status.Text = text; _status.Refresh(); });
                _grid.Rows.Clear();
                foreach (var n in _model.Networks)
                {
                    var row = _grid.Rows.Add(n.Name, n.Kind == "pressure" ? "Pressure" : "Pipe", n.PartCount,
                        n.Type is null ? "" : NetworkTypes.NameOf(n.Type),
                        n.SuggestedReason + (n.Voltage is null ? "" : $" Voltage: {n.Voltage}."));
                    if (n.SuggestedType is null) _grid.Rows[row].Cells["Type"].Style.BackColor = Color.FromArgb(0xFF, 0xF4, 0xD6);
                }
                var none = _model.Networks.Count(n => n.SuggestedType is null);
                _status.Text = $"{_model.Networks.Count} network(s), {_model.Parts.Count} parts, {_model.Alignments.Count} alignment(s), {_model.Surfaces.Count} surface(s), " +
                               $"{_model.Blocks.Count} block(s), {_model.Lines.Count} line(s)." +
                               (none > 0 ? $"  {none} network(s) need a type: pick it in the highlighted cells." : "") +
                               (_model.Notes.Count > 0 ? $"  Notes: {string.Join(" ", _model.Notes.Take(3))}" : "");
                if (_model.Networks.Count == 0) _status.Text += "  This drawing has no pipe or pressure network; the file still holds its alignments, blocks and linework.";
                _save.Enabled = true;
            }
            catch (Exception ex)
            {
                AddinSettings.Log("Collect reference model: " + ex);
                _status.Text = "Could not collect the geometry: " + ex.Message;
            }
            finally { UseWaitCursor = false; }
        }

        private void Save()
        {
            if (_model is null) return;
            _grid.EndEdit();
            for (int i = 0; i < _model.Networks.Count && i < _grid.Rows.Count; i++)
            {
                var name = _grid.Rows[i].Cells["Type"].Value as string;
                _model.Networks[i].Type = NetworkTypes.All.FirstOrDefault(t => t.Name == name)?.Id;
                if (_model.Networks[i].Type != "power") _model.Networks[i].Voltage = null;
            }
            var missing = _model.Networks.Count(n => n.Type is null);
            if (missing > 0 && MessageBox.Show(this, $"{missing} network(s) have no type. Save anyway? They will not be used for learning until they have one.",
                    "Collect reference model", MessageBoxButtons.YesNo, MessageBoxIcon.Question) != DialogResult.Yes) return;
            _model.Example.Status = _problems.Checked ? "problems" : "approved";
            _model.Example.Comment = string.IsNullOrWhiteSpace(_comment.Text) ? null : _comment.Text.Trim();

            var folder = Path.Combine(Environment.GetFolderPath(Environment.SpecialFolder.MyDocuments), "BIM Checker", "Reference models");
            try { Directory.CreateDirectory(folder); } catch (Exception) { }
            using var dialog = new SaveFileDialog
            {
                Title = "Save reference model",
                Filter = "Reference model (*.zip)|*.zip",
                FileName = ReferencePackage.DefaultFileName(_model),
                InitialDirectory = folder,
            };
            if (dialog.ShowDialog(this) != DialogResult.OK) return;
            try
            {
                ReferencePackage.Save(dialog.FileName, _model);
                _status.Text = "Saved: " + dialog.FileName + ". Send this file; it holds the geometry, the network types and plan pictures.";
            }
            catch (Exception ex)
            {
                AddinSettings.Log("Save reference model: " + ex);
                MessageBox.Show(this, "Could not save the file: " + ex.Message, "Collect reference model", MessageBoxButtons.OK, MessageBoxIcon.Warning);
            }
        }
    }
}
