using System;
using System.Collections.Generic;
using System.Drawing;
using System.Linq;
using System.Windows.Forms;
using BimChecker.Navisworks.Core;

namespace BimChecker.Navisworks
{
    /// <summary>One question for the user: which groups are the finished road and ground?</summary>
    internal sealed class GroupsWindow : Form
    {
        private readonly DataGridView _grid = new DataGridView();
        private readonly TextBox _filter = new TextBox();
        private readonly Label _count = new Label();
        private readonly TreeReader _tree;

        public GroupsWindow(TreeReader tree)
        {
            _tree = tree;
            Text = "Read federated model";
            Font = new Font("Segoe UI", 9f);
            AutoScaleMode = AutoScaleMode.Font;
            Size = new Size(1000, 640);
            MinimumSize = new Size(640, 400);
            StartPosition = FormStartPosition.CenterParent;
            ShowInTaskbar = false;

            var layout = new TableLayoutPanel { Dock = DockStyle.Fill, ColumnCount = 1, RowCount = 4, Padding = new Padding(12) };
            layout.RowStyles.Add(new RowStyle(SizeType.AutoSize));
            layout.RowStyles.Add(new RowStyle(SizeType.AutoSize));
            layout.RowStyles.Add(new RowStyle(SizeType.Percent, 100));
            layout.RowStyles.Add(new RowStyle(SizeType.AutoSize));

            layout.Controls.Add(new Label
            {
                AutoSize = true, MaximumSize = new Size(940, 0), Margin = new Padding(0, 0, 0, 8),
                Text = "Tick the finished road and finished ground. The tool ticked what looks like ground or road by its name. " +
                       "Untick existing ground if the finished ground is there too. Everything else is saved with its name and position."
            });

            var bar = new FlowLayoutPanel { AutoSize = true, Dock = DockStyle.Fill, Margin = new Padding(0, 0, 0, 6) };
            bar.Controls.Add(new Label { Text = "Find:", AutoSize = true, Margin = new Padding(0, 6, 4, 0) });
            _filter.Width = 280;
            _filter.TextChanged += (s, e) => Fill();
            bar.Controls.Add(_filter);
            _count.AutoSize = true;
            _count.Margin = new Padding(12, 6, 0, 0);
            bar.Controls.Add(_count);
            layout.Controls.Add(bar);

            _grid.Dock = DockStyle.Fill;
            _grid.AllowUserToAddRows = _grid.AllowUserToDeleteRows = _grid.AllowUserToResizeRows = false;
            _grid.RowHeadersVisible = false;
            _grid.BackgroundColor = SystemColors.Window;
            _grid.SelectionMode = DataGridViewSelectionMode.FullRowSelect;
            _grid.AutoSizeColumnsMode = DataGridViewAutoSizeColumnsMode.Fill;
            _grid.Columns.Add(new DataGridViewCheckBoxColumn { HeaderText = "Road / ground", FillWeight = 12, SortMode = DataGridViewColumnSortMode.Automatic });
            foreach (var (head, weight) in new[] { ("File", 26), ("Layer or category", 38), ("Type", 16), ("Looks like", 16), ("Objects", 8) })
                _grid.Columns.Add(new DataGridViewTextBoxColumn { HeaderText = head, FillWeight = weight, ReadOnly = true });
            _grid.CurrentCellDirtyStateChanged += (s, e) => { if (_grid.IsCurrentCellDirty) _grid.CommitEdit(DataGridViewDataErrorContexts.Commit); };
            _grid.CellValueChanged += (s, e) =>
            {
                if (e.RowIndex < 0 || e.ColumnIndex != 0) return;
                ((ObjectGroup)_grid.Rows[e.RowIndex].Tag).ReadShape = (bool)_grid.Rows[e.RowIndex].Cells[0].Value;
                Count();
            };
            layout.Controls.Add(_grid);

            var buttons = new FlowLayoutPanel { AutoSize = true, Dock = DockStyle.Fill, FlowDirection = FlowDirection.RightToLeft, Margin = new Padding(0, 8, 0, 0) };
            var cancel = new Button { Text = "Cancel", DialogResult = DialogResult.Cancel, AutoSize = true };
            var ok = new Button { Text = "Read and save...", DialogResult = DialogResult.OK, AutoSize = true };
            buttons.Controls.Add(cancel);
            buttons.Controls.Add(ok);
            layout.Controls.Add(buttons);
            Controls.Add(layout);
            AcceptButton = ok;
            CancelButton = cancel;
            Fill();
        }

        private void Fill()
        {
            var words = _filter.Text.Split(new[] { ' ' }, StringSplitOptions.RemoveEmptyEntries);
            var rows = new List<DataGridViewRow>();
            foreach (var g in _tree.Groups.OrderByDescending(g => g.ReadShape).ThenBy(g => g.File).ThenBy(g => g.Path))
            {
                var all = g.File + " " + g.Path + " " + g.TypeName + " " + g.Kind;
                if (!words.All(w => all.IndexOf(w, StringComparison.OrdinalIgnoreCase) >= 0)) continue;
                var r = new DataGridViewRow { Tag = g };
                r.CreateCells(_grid, g.ReadShape, g.File, g.Path, g.TypeName, g.Kind, g.Objects.Count);
                rows.Add(r);
            }
            _grid.Rows.Clear();
            _grid.Rows.AddRange(rows.ToArray());
            Count();
        }

        private void Count() => _count.Text = $"{_tree.Groups.Count(g => g.ReadShape):N0} of {_tree.Groups.Count:N0} groups ticked";
    }
}
