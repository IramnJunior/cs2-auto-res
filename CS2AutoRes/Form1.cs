namespace CS2AutoRes;

public sealed class Form1 : Form
{
    private readonly GameSelection selection = new(SteamGameDetector.DetectInstalledGame(), File.Exists);
    private readonly Label status = new() { AutoSize = true, Dock = DockStyle.Fill };
    private readonly TextBox path = new() { ReadOnly = true, Dock = DockStyle.Fill, AccessibleName = "CS2 executable path" };
    private readonly Label error = new() { AutoSize = true, ForeColor = Color.DarkRed, Dock = DockStyle.Fill };

    public Form1()
    {
        Text = "CS2 AutoRes";
        StartPosition = FormStartPosition.CenterScreen;
        MinimumSize = new Size(500, 260);
        ClientSize = new Size(620, 260);
        AutoScaleMode = AutoScaleMode.Font;

        var layout = new TableLayoutPanel
        {
            Dock = DockStyle.Fill,
            Padding = new Padding(20),
            ColumnCount = 2,
            RowCount = 6
        };
        layout.ColumnStyles.Add(new ColumnStyle(SizeType.Percent, 100));
        layout.ColumnStyles.Add(new ColumnStyle(SizeType.AutoSize));
        var title = new Label { Text = "Counter-Strike 2", Font = new Font(Font, FontStyle.Bold), AutoSize = true, Dock = DockStyle.Fill };
        var choose = new Button { Text = "Choose CS2…", AutoSize = true, Anchor = AnchorStyles.Left, Margin = new Padding(8, 0, 0, 0) };
        choose.Click += ChooseGame;
        layout.Controls.Add(title, 0, 0);
        layout.SetColumnSpan(title, 2);
        layout.Controls.Add(status, 0, 1);
        layout.SetColumnSpan(status, 2);
        layout.Controls.Add(new Label { Text = "Executable path", AutoSize = true, Dock = DockStyle.Fill }, 0, 2);
        layout.Controls.Add(path, 0, 3);
        layout.Controls.Add(choose, 1, 3);
        layout.Controls.Add(error, 0, 4);
        layout.SetColumnSpan(error, 2);
        var note = new Label
        {
            Text = "Selection is a draft. Choosing a path does not install or update automation.",
            AutoSize = true,
            Dock = DockStyle.Fill,
            MaximumSize = new Size(540, 0)
        };
        layout.Controls.Add(note, 0, 5);
        layout.SetColumnSpan(note, 2);
        Controls.Add(layout);
        Activated += (_, _) => RefreshSelection();
        RefreshSelection();
    }

    private void ChooseGame(object? sender, EventArgs e)
    {
        using var dialog = new OpenFileDialog
        {
            Title = "Select cs2.exe",
            Filter = "CS2 executable (cs2.exe)|cs2.exe|All files (*.*)|*.*",
            CheckFileExists = true
        };
        if (dialog.ShowDialog(this) != DialogResult.OK) return;
        error.Text = selection.Select(dialog.FileName) ? "" : "Select an existing file named cs2.exe.";
        RefreshSelection();
    }

    private void RefreshSelection()
    {
        path.Text = selection.Path ?? "";
        status.Text = selection.Path is null ? "CS2 was not detected. Choose the game executable." :
            selection.IsAvailable ? "CS2 executable available." : "CS2 executable unavailable. Choose its new location.";
    }
}
