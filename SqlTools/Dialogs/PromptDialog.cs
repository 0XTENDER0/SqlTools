using System;
using System.Drawing;
using System.Windows.Forms;

namespace SqlTools.Dialogs
{
    /// <summary>One line of text with OK / Cancel.</summary>
    internal sealed class PromptDialog : Form
    {
        private readonly TextBox _text = new TextBox { Dock = DockStyle.Top };

        public PromptDialog(string title, string prompt, string initial)
        {
            Text = title;
            FormBorderStyle = FormBorderStyle.FixedDialog;
            StartPosition = FormStartPosition.CenterParent;
            MinimizeBox = MaximizeBox = false;
            ShowInTaskbar = false;
            ClientSize = new Size(480, 112);

            var label = new Label { Text = prompt, AutoSize = false, Dock = DockStyle.Top, Height = 40, Padding = new Padding(0, 0, 0, 4) };
            _text.Text = initial ?? "";

            var ok = new Button { Text = "OK", DialogResult = DialogResult.OK, Width = 80 };
            var cancel = new Button { Text = "Cancel", DialogResult = DialogResult.Cancel, Width = 80 };
            var buttons = new FlowLayoutPanel { Dock = DockStyle.Bottom, FlowDirection = FlowDirection.RightToLeft, Height = 34 };
            buttons.Controls.Add(cancel);
            buttons.Controls.Add(ok);

            var body = new Panel { Dock = DockStyle.Fill, Padding = new Padding(12, 10, 12, 0) };
            body.Controls.Add(_text);
            body.Controls.Add(label);

            Padding = new Padding(0, 0, 12, 8);
            Controls.Add(body);
            Controls.Add(buttons);
            AcceptButton = ok;
            CancelButton = cancel;
            Shown += (s, e) => { _text.Focus(); _text.SelectAll(); };
        }

        public string Value => _text.Text.Trim();
    }
}
