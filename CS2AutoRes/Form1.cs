namespace CS2AutoRes;

public sealed class Form1 : Form
{
    private const string PrecisionNotice = "NirCmd can only apply unambiguous whole-number refresh rates. Fractional modes can be selected as drafts but cannot be tested.";
    private readonly GameSelection selection = new(SteamGameDetector.DetectInstalledGame(), File.Exists);
    private readonly DisplaySelection displays;
    private readonly Func<DisplaySnapshot> detectDisplays;
    private readonly Func<Task<string>> ensureNirCmd;
    private readonly Func<Form, string, DisplaySelection, Task> runResolutionTest;
    private readonly Label status = new() { AutoSize = true, Dock = DockStyle.Fill };
    private readonly TextBox path = new() { ReadOnly = true, Dock = DockStyle.Fill, AccessibleName = "CS2 executable path" };
    private readonly Label error = new() { AutoSize = true, ForeColor = Color.DarkRed, Dock = DockStyle.Fill };
    private readonly Label monitorStatus = new() { AutoSize = true, Dock = DockStyle.Fill, MaximumSize = new Size(560, 0) };
    private readonly Label currentMode = new() { AutoSize = true, Dock = DockStyle.Fill, MaximumSize = new Size(560, 0) };
    private readonly ComboBox gameMode = new() { DropDownStyle = ComboBoxStyle.DropDownList, Dock = DockStyle.Fill, AccessibleName = "Game display mode" };
    private readonly ComboBox desktopMode = new() { DropDownStyle = ComboBoxStyle.DropDownList, Dock = DockStyle.Fill, AccessibleName = "Desktop display mode" };
    private readonly Button testMode = new() { Text = "Test game mode", AutoSize = true, Anchor = AnchorStyles.Left, Enabled = false };
    private readonly Label testStatus = new() { AutoSize = true, Dock = DockStyle.Fill, MaximumSize = new Size(560, 0) };
    private readonly Label precision = new() { AutoSize = true, Dock = DockStyle.Fill, MaximumSize = new Size(560, 0) };
    private bool testing;
    private bool updatingDisplays;
    private bool firstActivation = true;

    public Form1() : this(WindowsDisplays.Detect, NirCmd.EnsureAsync, ResolutionTest.RunAsync) { }

    internal Form1(Func<DisplaySnapshot> detectDisplays, Func<Task<string>> ensureNirCmd, Func<Form, string, DisplaySelection, Task> runResolutionTest)
    {
        this.detectDisplays = detectDisplays;
        this.ensureNirCmd = ensureNirCmd;
        this.runResolutionTest = runResolutionTest;
        displays = new DisplaySelection(detectDisplays());
        Text = "CS2 AutoRes";
        StartPosition = FormStartPosition.CenterScreen;
        MinimumSize = new Size(500, 360);
        ClientSize = new Size(660, 700);
        AutoScaleMode = AutoScaleMode.Font;

        var layout = new TableLayoutPanel
        {
            Dock = DockStyle.Fill,
            AutoScroll = true,
            Padding = new Padding(20),
            ColumnCount = 2,
            RowCount = 18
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

        var displayTitle = new Label { Text = "Displays", Font = new Font(Font, FontStyle.Bold), AutoSize = true, Dock = DockStyle.Fill };
        var refresh = new Button { Text = "Refresh displays", AutoSize = true, Anchor = AnchorStyles.Left };
        refresh.Click += (_, _) => RefreshDisplays();
        layout.Controls.Add(displayTitle, 0, 5);
        layout.Controls.Add(refresh, 1, 5);
        layout.Controls.Add(monitorStatus, 0, 6);
        layout.SetColumnSpan(monitorStatus, 2);
        layout.Controls.Add(currentMode, 0, 7);
        layout.SetColumnSpan(currentMode, 2);
        layout.Controls.Add(new Label { Text = "Game mode", AutoSize = true, Dock = DockStyle.Fill }, 0, 8);
        layout.Controls.Add(gameMode, 0, 9);
        layout.SetColumnSpan(gameMode, 2);
        layout.Controls.Add(new Label { Text = "Desktop mode", AutoSize = true, Dock = DockStyle.Fill }, 0, 10);
        layout.Controls.Add(desktopMode, 0, 11);
        layout.SetColumnSpan(desktopMode, 2);
        layout.Controls.Add(precision, 0, 12);
        layout.SetColumnSpan(precision, 2);
        var warning = new Label
        {
            Text = "If the primary monitor changes, update the configuration. Until then, saved values may be applied to the new primary monitor.",
            AutoSize = true, Dock = DockStyle.Fill, MaximumSize = new Size(560, 0)
        };
        layout.Controls.Add(warning, 0, 13);
        layout.SetColumnSpan(warning, 2);
        var note = new Label
        {
            Text = "Selections are drafts. Choosing a path or display mode does not install or update automation or change the display.",
            AutoSize = true, Dock = DockStyle.Fill, MaximumSize = new Size(560, 0)
        };
        layout.Controls.Add(note, 0, 14);
        layout.SetColumnSpan(note, 2);
        var rollbackWarning = new Label
        {
            Text = "The previous mode will be restored after 15 seconds if not confirmed. Restoration is an attempt and may fail during shutdown, session termination, or if the temporary process fails.",
            AutoSize = true, Dock = DockStyle.Fill, MaximumSize = new Size(560, 0)
        };
        layout.Controls.Add(rollbackWarning, 0, 15);
        layout.SetColumnSpan(rollbackWarning, 2);
        testMode.Click += TestGameMode;
        layout.Controls.Add(testMode, 0, 16);
        layout.Controls.Add(testStatus, 0, 17);
        layout.SetColumnSpan(testStatus, 2);
        gameMode.SelectedIndexChanged += (_, _) =>
        {
            if (updatingDisplays) return;
            if (gameMode.SelectedItem is DisplayMode mode) displays.SelectGame(mode);
            UpdateTestButton();
        };
        desktopMode.SelectedIndexChanged += (_, _) => { if (!updatingDisplays && desktopMode.SelectedItem is DisplayMode mode) displays.SelectDesktop(mode); };
        Controls.Add(layout);
        Activated += (_, _) =>
        {
            RefreshSelection();
            if (firstActivation) firstActivation = false;
            else RefreshDisplays();
        };
        RefreshSelection();
        ShowDisplays();
    }

    private async void TestGameMode(object? sender, EventArgs e)
    {
        var original = displays.Snapshot;
        var fresh = detectDisplays();
        if (ResolutionTest.Validate(original, fresh, displays.GameMode, out _) is { } reason)
        {
            displays.Refresh(fresh);
            ShowDisplays();
            testStatus.Text = reason;
            return;
        }

        testing = true;
        UpdateTestButton();
        testStatus.Text = "Preparing verified NirCmd…";
        try
        {
            string executable = await ensureNirCmd();
            testStatus.Text = "Testing display mode…";
            await runResolutionTest(this, executable, displays);
            testStatus.Text = "";
        }
        catch (Exception ex)
        {
            testStatus.Text = $"Could not test the display mode: {ex.Message}";
        }
        finally
        {
            testing = false;
            RefreshDisplays();
            UpdateTestButton();
        }
    }

    private void UpdateTestButton()
    {
        var snapshot = displays.Snapshot;
        var game = displays.GameMode;
        string? reason = game is null ? null : ResolutionTest.Validate(snapshot, snapshot, game, out _);
        precision.Text = reason is null ? PrecisionNotice : PrecisionNotice + "\n" + reason;
        testMode.Enabled = !testing && displays.IsAvailable && game is not null && reason is null;
        gameMode.Enabled = desktopMode.Enabled = !testing && displays.IsAvailable;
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

    private void RefreshDisplays()
    {
        displays.Refresh(detectDisplays());
        ShowDisplays();
    }

    private void ShowDisplays()
    {
        var snapshot = displays.Snapshot;
        monitorStatus.Text = snapshot.Monitors.Count == 0 ? "No connected desktop displays detected. Refresh displays to retry." :
            "Connected displays:\n" + string.Join("\n", snapshot.Monitors.Select(m => $"{m.Name} ({m.AdapterName}){(m.IsPrimary ? " — primary" : "")}"));
        currentMode.Text = snapshot.CurrentMode is { } current ? $"Current Windows mode: {current}" : "Current primary display mode unavailable. Refresh displays to retry.";
        updatingDisplays = true;
        gameMode.Items.Clear();
        desktopMode.Items.Clear();
        foreach (var mode in snapshot.Modes)
        {
            gameMode.Items.Add(mode);
            desktopMode.Items.Add(mode);
        }
        gameMode.SelectedItem = displays.GameMode;
        desktopMode.SelectedItem = displays.DesktopMode;
        gameMode.Enabled = desktopMode.Enabled = displays.IsAvailable;
        if (snapshot.Monitors.Any(m => m.IsPrimary) && snapshot.Modes.Count == 0)
            currentMode.Text += " No selectable driver modes found; refresh displays to retry.";
        updatingDisplays = false;
        UpdateTestButton();
    }
}
