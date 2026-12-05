using System;
using System.Drawing;
using System.IO;
using System.Windows.Forms;

namespace SqlTools.Dialogs
{
    /// <summary>Chooses what to compare for the schema drift report: a baseline schema file and either the live database or another file.</summary>
    internal sealed class SchemaCompareDialog : Form
    {
        private readonly RadioButton _baselineCode = new RadioButton { AutoSize = true };
        private readonly RadioButton _baselinePrevious = new RadioButton { AutoSize = true };
        private readonly RadioButton _baselineOther = new RadioButton { AutoSize = true, Text = "Another schema file:" };
        private readonly TextBox _baselineFile = new TextBox { Width = 330 };
        private readonly RadioButton _currentLive = new RadioButton { AutoSize = true, Text = "The live database (read now)", Checked = true };
        private readonly RadioButton _currentOther = new RadioButton { AutoSize = true, Text = "Another schema file:" };
        private readonly TextBox _currentFile = new TextBox { Width = 330 };

        public SchemaCompareDialog(string schemaFileNextToCode, string previousCache, string startFolder)
        {
            Text = "Compare SQL schema";
            FormBorderStyle = FormBorderStyle.FixedDialog;
            StartPosition = FormStartPosition.CenterParent;
            MinimizeBox = MaximizeBox = false;
            ShowInTaskbar = false;
            ClientSize = new Size(560, 330);

            _baselineCode.Text = "Schema file next to the code" + (schemaFileNextToCode == null ? " (none found)" : ":  " + schemaFileNextToCode);
            _baselineCode.Enabled = schemaFileNextToCode != null;
            _baselinePrevious.Text = "Cached schema from before its last change" + (previousCache == null ? " (none yet)" : "");
            _baselinePrevious.Enabled = previousCache != null;
            _baselineCode.Tag = schemaFileNextToCode;
            _baselinePrevious.Tag = previousCache;

            if (schemaFileNextToCode != null) _baselineCode.Checked = true;
            else if (previousCache != null) _baselinePrevious.Checked = true;
            else _baselineOther.Checked = true;

            // radio buttons are grouped by their container, so each group gets its own panel
            var baselinePanel = new Panel { Left = 0, Top = 8, Width = 560, Height = 140 };
            var currentPanel = new Panel { Left = 0, Top = 156, Width = 560, Height = 110 };
            Controls.Add(baselinePanel);
            Controls.Add(currentPanel);

            int y = 0;
            Add(baselinePanel, new Label { Text = "Baseline (what the code was written against):", AutoSize = true, Font = new Font(Font, FontStyle.Bold) }, 12, ref y, 4);
            Add(baselinePanel, _baselineCode, 24, ref y, 2);
            Add(baselinePanel, _baselinePrevious, 24, ref y, 2);
            AddFileRow(baselinePanel, _baselineOther, _baselineFile, startFolder, ref y);

            y = 0;
            Add(currentPanel, new Label { Text = "Compare with:", AutoSize = true, Font = new Font(Font, FontStyle.Bold) }, 12, ref y, 4);
            Add(currentPanel, _currentLive, 24, ref y, 2);
            AddFileRow(currentPanel, _currentOther, _currentFile, startFolder, ref y);

            var ok = new Button { Text = "Compare", Left = 380, Top = 290, Width = 80 };
            var cancel = new Button { Text = "Cancel", DialogResult = DialogResult.Cancel, Left = 468, Top = 290, Width = 80 };
            ok.Click += (s, e) => { if (Validate_()) DialogResult = DialogResult.OK; };
            Controls.Add(ok);
            Controls.Add(cancel);
            AcceptButton = ok;
            CancelButton = cancel;
        }

        /// <summary>The baseline schema file.</summary>
        public string BaselinePath { get; private set; }
        /// <summary>The schema file to compare with, or null for the live database.</summary>
        public string CurrentPath { get; private set; }

        private static void Add(Control parent, Control control, int left, ref int y, int gap)
        {
            control.Left = left;
            control.Top = y;
            parent.Controls.Add(control);
            y += control.PreferredSize.Height + gap;
        }

        private void AddFileRow(Control parent, RadioButton radio, TextBox box, string startFolder, ref int y)
        {
            radio.Left = 24; radio.Top = y;
            parent.Controls.Add(radio);
            y += radio.PreferredSize.Height + 2;

            box.Left = 44; box.Top = y;
            box.TextChanged += (s, e) => { if (box.Text.Length > 0) radio.Checked = true; };
            var browse = new Button { Text = "Browse...", Left = 384, Top = y - 1, Width = 80 };
            browse.Click += (s, e) =>
            {
                using (var dialog = new OpenFileDialog { Title = "Schema file", Filter = "Schema (*.json)|*.json|All files (*.*)|*.*", CheckFileExists = true })
                {
                    if (!string.IsNullOrEmpty(startFolder) && Directory.Exists(startFolder)) dialog.InitialDirectory = startFolder;
                    if (dialog.ShowDialog(this) == DialogResult.OK) { box.Text = dialog.FileName; radio.Checked = true; }
                }
            };
            parent.Controls.Add(box);
            parent.Controls.Add(browse);
            y += 30;
        }

        private bool Validate_()
        {
            string baseline = _baselineOther.Checked ? _baselineFile.Text.Trim()
                            : _baselinePrevious.Checked ? (string)_baselinePrevious.Tag
                            : (string)_baselineCode.Tag;
            string current = _currentOther.Checked ? _currentFile.Text.Trim() : null;

            if (string.IsNullOrEmpty(baseline) || !File.Exists(baseline)) { Warn("Choose an existing baseline schema file."); return false; }
            if (_currentOther.Checked && (string.IsNullOrEmpty(current) || !File.Exists(current))) { Warn("Choose an existing schema file to compare with."); return false; }
            if (current != null && string.Equals(Path.GetFullPath(baseline), Path.GetFullPath(current), StringComparison.OrdinalIgnoreCase)) { Warn("Both files are the same."); return false; }

            BaselinePath = baseline;
            CurrentPath = current;
            return true;
        }

        private void Warn(string message) => MessageBox.Show(this, message, Text, MessageBoxButtons.OK, MessageBoxIcon.Information);
    }
}
