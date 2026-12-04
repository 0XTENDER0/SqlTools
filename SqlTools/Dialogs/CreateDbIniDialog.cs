using SqlTools.Parsing;
using System;
using System.Drawing;
using System.IO;
using System.Windows.Forms;

namespace SqlTools.Dialogs
{
    /// <summary>
    /// Asks for the values of a db.ini. Only collects and validates input (see <see cref="ConnectionIniWriter"/>);
    /// the caller encrypts and writes the file.
    /// </summary>
    internal sealed class CreateDbIniDialog : Form
    {
        private readonly TextBox _folder = new TextBox();
        private readonly RadioButton _main = new RadioButton { Text = "Main database (db.ini)", AutoSize = true, Checked = true };
        private readonly RadioButton _extra = new RadioButton { Text = "Additional database (db.<name>.ini):", AutoSize = true };
        private readonly TextBox _name = new TextBox { Enabled = false };
        private readonly TextBox _server = new TextBox();
        private readonly TextBox _database = new TextBox();
        private readonly CheckBox _sqlLogin = new CheckBox { Text = "Use SQL Server login (otherwise Windows authentication)", AutoSize = true };
        private readonly TextBox _user = new TextBox { Enabled = false };
        private readonly TextBox _password = new TextBox { Enabled = false, UseSystemPasswordChar = true };
        private readonly TextBox _confirm = new TextBox { Enabled = false, UseSystemPasswordChar = true };
        private readonly CheckBox _userOnly = new CheckBox { Text = "Only my Windows account can decrypt the password (other tools and accounts cannot read it)", AutoSize = true, Enabled = false };

        /// <summary>The folder and the connection, valid once the dialog returned OK.</summary>
        public string Folder { get; private set; }
        public NewIniConnection Connection { get; private set; }

        public CreateDbIniDialog(string suggestedFolder)
        {
            Text = "Create SQL Tools db.ini";
            FormBorderStyle = FormBorderStyle.Sizable;
            StartPosition = FormStartPosition.CenterParent;
            MaximizeBox = false;
            MinimizeBox = false;
            ShowInTaskbar = false;
            AutoScaleMode = AutoScaleMode.Dpi;
            Font = SystemFonts.MessageBoxFont;
            ClientSize = new Size(700, 520);

            _folder.Text = string.IsNullOrWhiteSpace(suggestedFolder)
                ? Path.Combine(Environment.GetFolderPath(Environment.SpecialFolder.UserProfile), "SqlTools")
                : suggestedFolder.Trim();

            var browse = new Button { Text = "Browse...", AutoSize = true };
            browse.Click += (s, e) =>
            {
                using (var picker = new FolderBrowserDialog { Description = "Folder for the db.ini file", SelectedPath = Directory.Exists(_folder.Text) ? _folder.Text : "" })
                    if (picker.ShowDialog(this) == DialogResult.OK) _folder.Text = picker.SelectedPath;
            };

            _extra.CheckedChanged += (s, e) => _name.Enabled = _extra.Checked;
            _sqlLogin.CheckedChanged += (s, e) =>
            {
                _user.Enabled = _password.Enabled = _confirm.Enabled = _userOnly.Enabled = _sqlLogin.Checked;
                if (!_sqlLogin.Checked) { _user.Text = ""; _password.Text = ""; _confirm.Text = ""; _userOnly.Checked = false; }
            };

            var table = new TableLayoutPanel { Dock = DockStyle.Top, ColumnCount = 3, AutoSize = true, Padding = new Padding(12, 12, 12, 0) };
            table.ColumnStyles.Add(new ColumnStyle(SizeType.AutoSize));
            table.ColumnStyles.Add(new ColumnStyle(SizeType.Percent, 100));
            table.ColumnStyles.Add(new ColumnStyle(SizeType.AutoSize));

            void Row(string label, Control field, Control extra = null)
            {
                int row = table.RowCount++;
                table.Controls.Add(new Label { Text = label, AutoSize = true, Anchor = AnchorStyles.Left, Margin = new Padding(0, 6, 8, 6) }, 0, row);
                field.Dock = DockStyle.Fill;
                field.Margin = new Padding(0, 3, 0, 3);
                table.Controls.Add(field, 1, row);
                if (extra != null) table.Controls.Add(extra, 2, row);
            }
            void Wide(Control control)
            {
                int row = table.RowCount++;
                control.Margin = new Padding(0, 6, 0, 3);
                table.Controls.Add(control, 0, row);
                table.SetColumnSpan(control, 3);
            }

            Row("Folder:", _folder, browse);
            Wide(_main);
            Wide(_extra);
            Row("Name:", _name);
            Row("Server:", _server);
            Row("Database:", _database);
            Wide(_sqlLogin);
            Row("User:", _user);
            Row("Password:", _password);
            Row("Repeat password:", _confirm);
            Wide(_userOnly);
            Wide(new Label
            {
                Text = "The password is encrypted with Windows DPAPI (machine scope unless you tick the box above), the same as our other tooling, so the file works there too. " +
                       "It cannot be used on another machine, and plain-text passwords are never written. " +
                       "Use a login that can only read metadata (VIEW DEFINITION), not sa; see docs/read-only-login.md.",
                AutoSize = true,
                MaximumSize = new Size(530, 0),
                ForeColor = SystemColors.GrayText
            });
            Controls.Add(table);

            var ok = new Button { Text = "Create", DialogResult = DialogResult.None, Size = new Size(90, 28) };
            var cancel = new Button { Text = "Cancel", DialogResult = DialogResult.Cancel, Size = new Size(90, 28) };
            ok.Click += (s, e) => TryAccept();
            var buttons = new FlowLayoutPanel { Dock = DockStyle.Bottom, FlowDirection = FlowDirection.RightToLeft, Height = 48, Padding = new Padding(12, 8, 12, 8) };
            buttons.Controls.Add(cancel);
            buttons.Controls.Add(ok);
            Controls.Add(buttons);
            AcceptButton = ok;
            CancelButton = cancel;
        }

        private void TryAccept()
        {
            if (string.IsNullOrWhiteSpace(_folder.Text)) { Complain("Choose the folder for the file."); return; }
            if (_sqlLogin.Checked && _password.Text != _confirm.Text) { Complain("The two passwords are not the same."); return; }

            var connection = new NewIniConnection
            {
                Server = _server.Text.Trim(),
                Database = _database.Text.Trim(),
                User = _sqlLogin.Checked ? _user.Text.Trim() : "",
                Password = _sqlLogin.Checked ? _password.Text : "",
                Name = _extra.Checked ? _name.Text.Trim() : "",
                CurrentUserOnly = _sqlLogin.Checked && _userOnly.Checked
            };
            if (_extra.Checked && connection.Name.Length == 0) { Complain("Enter a name for the additional database."); return; }
            if (_sqlLogin.Checked && connection.User.Length == 0) { Complain("Enter the SQL Server user, or untick the SQL Server login."); return; }

            string problem = ConnectionIniWriter.Validate(connection);
            if (problem != null) { Complain(problem); return; }

            Folder = _folder.Text.Trim();
            Connection = connection;
            _password.Text = "";
            _confirm.Text = "";
            DialogResult = DialogResult.OK;
            Close();
        }

        private void Complain(string text) =>
            MessageBox.Show(this, text, "Create SQL Tools db.ini", MessageBoxButtons.OK, MessageBoxIcon.Warning);
    }
}
