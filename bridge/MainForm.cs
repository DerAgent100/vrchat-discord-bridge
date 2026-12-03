namespace VRChatBridge;

sealed class MainForm : Form
{
    static readonly Color Back = Color.FromArgb(15, 20, 23);
    static readonly Color Fore = Color.FromArgb(216, 243, 238);
    static readonly Color Accent = Color.FromArgb(79, 227, 204);
    static readonly Color Line = Color.FromArgb(31, 111, 102);
    static readonly Color Dim = Color.FromArgb(122, 154, 149);
    static readonly Color Warn = Color.FromArgb(255, 157, 122);

    readonly Tray app;
    readonly FlowLayoutPanel header = new() { Dock = DockStyle.Top, AutoSize = true, Padding = new Padding(4, 4, 4, 0) };
    readonly Panel body = new() { Dock = DockStyle.Fill };
    readonly DataGridView grid = new() { Dock = DockStyle.Fill };
    readonly Label hint = new() { AutoSize = true, Margin = new Padding(8, 8, 0, 0) };
    readonly Label status = new() { Dock = DockStyle.Fill, Padding = new Padding(12) };
    readonly ComboBox[] favorites = new ComboBox[8];
    readonly TextBox log = new() { Dock = DockStyle.Fill, Multiline = true, ReadOnly = true, ScrollBars = ScrollBars.Vertical };
    readonly CheckBox toasts = new() { Text = "Einblendungen in Discord", AutoSize = true };
    readonly CheckBox autostart = new() { Text = "Mit Windows starten", AutoSize = true };
    bool loading;

    sealed record Choice(string Id, string Text)
    {
        public override string ToString() => Text;
    }

    public MainForm(Tray app)
    {
        this.app = app;
        Text = "VRChat Bridge";
        Icon = Icon.ExtractAssociatedIcon(Environment.ProcessPath);
        ClientSize = new Size(640, 460);
        MinimumSize = new Size(560, 420);
        StartPosition = FormStartPosition.CenterScreen;
        Font = new Font("Consolas", 9.5f);
        BackColor = Back;
        ForeColor = Fore;
        AutoScaleMode = AutoScaleMode.Dpi;

        var pages = new (string Title, Panel Page)[]
        {
            ("Parameter", ParameterPage()), ("Status", StatusPage()), ("Favoriten", FavoritesPage()),
            ("Protokoll", LogPage()), ("Optionen", OptionsPage())
        };
        foreach (var (title, page) in pages)
        {
            var tab = MakeButton(title, () => Select(title));
            tab.FlatAppearance.BorderSize = 0;
            header.Controls.Add(tab);
            page.Name = title;
            body.Controls.Add(page);
        }
        Controls.Add(body);
        Controls.Add(header);
        Select("Parameter");

        LoadMappings(app.Settings.Mappings);
        log.Lines = Log.Recent();
        Log.Added += OnLog;
        FormClosed += (_, _) => Log.Added -= OnLog;
        Reload();
    }

    Panel Page() => new() { Dock = DockStyle.Fill, Padding = new Padding(8) };

    void Select(string title)
    {
        foreach (Control page in body.Controls) page.Visible = page.Name == title;
        foreach (Button tab in header.Controls) tab.ForeColor = tab.Text == title ? Accent : Dim;
        if (title == "Favoriten") app.RequestChannels();
    }

    Button MakeButton(string text, Action action)
    {
        var button = new Button { Text = text, AutoSize = true, FlatStyle = FlatStyle.Flat, ForeColor = Accent, BackColor = Back };
        button.FlatAppearance.BorderColor = Line;
        button.Click += (_, _) => action();
        return button;
    }

    // ---- Parameter ----

    Panel ParameterPage()
    {
        grid.AllowUserToAddRows = false;
        grid.AllowUserToResizeRows = false;
        grid.RowHeadersVisible = false;
        grid.SelectionMode = DataGridViewSelectionMode.FullRowSelect;
        grid.EditMode = DataGridViewEditMode.EditOnEnter;
        grid.AutoSizeColumnsMode = DataGridViewAutoSizeColumnsMode.Fill;
        grid.BackgroundColor = Back;
        grid.GridColor = Line;
        grid.BorderStyle = BorderStyle.None;
        grid.EnableHeadersVisualStyles = false;
        grid.ColumnHeadersDefaultCellStyle = new DataGridViewCellStyle { BackColor = Back, ForeColor = Dim, SelectionBackColor = Back };
        grid.DefaultCellStyle = new DataGridViewCellStyle { BackColor = Back, ForeColor = Fore, SelectionBackColor = Color.FromArgb(31, 61, 58), SelectionForeColor = Fore };

        var type = new DataGridViewComboBoxColumn { Name = "type", HeaderText = "Typ", FlatStyle = FlatStyle.Flat, FillWeight = 18 };
        type.Items.AddRange("Bool", "Int");
        var action = new DataGridViewComboBoxColumn
        {
            Name = "action", HeaderText = "Aktion", FlatStyle = FlatStyle.Flat, FillWeight = 47,
            DataSource = Settings.Actions.Select(a => new Choice(a.Id, a.Label)).ToList(),
            ValueMember = nameof(Choice.Id), DisplayMember = nameof(Choice.Text)
        };
        grid.Columns.Add(new DataGridViewTextBoxColumn { Name = "name", HeaderText = "Parameter", FillWeight = 35 });
        grid.Columns.Add(type);
        grid.Columns.Add(new DataGridViewTextBoxColumn { Name = "value", HeaderText = "Wert", FillWeight = 12 });
        grid.Columns.Add(action);
        grid.DataError += (_, e) => e.ThrowException = false;

        var bar = new FlowLayoutPanel { Dock = DockStyle.Bottom, AutoSize = true, Padding = new Padding(0, 6, 0, 0) };
        bar.Controls.Add(MakeButton("+ Eintrag", () => grid.Rows.Add("DC/Neu", "Bool", "1", "mute")));
        bar.Controls.Add(MakeButton("Löschen", () =>
        {
            grid.EndEdit();
            if (grid.CurrentRow != null) grid.Rows.Remove(grid.CurrentRow);
        }));
        bar.Controls.Add(MakeButton("Standard", () => { LoadMappings(Settings.Defaults()); Hint("Standard geladen, noch nicht übernommen", true); }));
        bar.Controls.Add(MakeButton("Übernehmen", Apply));
        bar.Controls.Add(hint);

        var page = Page();
        page.Controls.Add(grid);
        page.Controls.Add(bar);
        return page;
    }

    void LoadMappings(IEnumerable<Mapping> mappings)
    {
        grid.Rows.Clear();
        foreach (var m in mappings) grid.Rows.Add(m.Name, m.Type, m.Value.ToString(), m.Action);
    }

    void Apply()
    {
        grid.EndEdit();
        var list = new List<Mapping>();
        foreach (DataGridViewRow row in grid.Rows)
        {
            string Cell(string column) => row.Cells[column].Value?.ToString().Trim() ?? "";
            string name = Cell("name");
            if (name.StartsWith(Mapping.Prefix)) name = name[Mapping.Prefix.Length..];
            string type = Cell("type");
            int value = 1;
            if (type == "Int" && !int.TryParse(Cell("value"), out value))
            {
                Hint($"{name}: Wert muss eine Zahl sein.", true);
                return;
            }
            list.Add(new Mapping(name, type, value, Cell("action")));
        }
        string error = Settings.Check(list);
        if (error != null) { Hint(error, true); return; }
        app.SetMappings(list);
        LoadMappings(list);
        Hint("Übernommen", false);
    }

    void Hint(string text, bool problem)
    {
        hint.Text = text;
        hint.ForeColor = problem ? Warn : Accent;
    }

    // ---- Status, Favoriten, Protokoll, Optionen ----

    Panel StatusPage()
    {
        var page = Page();
        page.Controls.Add(status);
        return page;
    }

    Panel FavoritesPage()
    {
        var table = new TableLayoutPanel { Dock = DockStyle.Top, AutoSize = true, ColumnCount = 2 };
        table.ColumnStyles.Add(new ColumnStyle(SizeType.AutoSize));
        table.ColumnStyles.Add(new ColumnStyle(SizeType.Percent, 100));
        for (int i = 0; i < 8; i++)
        {
            string slot = (i + 1).ToString();
            var box = new ComboBox { Dock = DockStyle.Fill, DropDownStyle = ComboBoxStyle.DropDownList, FlatStyle = FlatStyle.Flat, BackColor = Back, ForeColor = Fore };
            box.SelectionChangeCommitted += (_, _) => app.SetFavorite(slot, ((Choice)box.SelectedItem).Id);
            favorites[i] = box;
            table.Controls.Add(new Label { Text = "Platz " + slot, AutoSize = true, Margin = new Padding(3, 8, 12, 3) });
            table.Controls.Add(box);
        }
        var note = new Label { Dock = DockStyle.Bottom, AutoSize = true, ForeColor = Dim, Text = "Die Channel-Liste kommt aus Discord (Plugin muss verbunden sein)." };
        var page = Page();
        page.Controls.Add(table);
        page.Controls.Add(note);
        return page;
    }

    Panel LogPage()
    {
        log.BackColor = Back;
        log.ForeColor = Fore;
        log.BorderStyle = BorderStyle.None;
        var page = Page();
        page.Controls.Add(log);
        return page;
    }

    Panel OptionsPage()
    {
        var panel = new FlowLayoutPanel { Dock = DockStyle.Fill, FlowDirection = FlowDirection.TopDown, Padding = new Padding(8) };
        toasts.CheckedChanged += (_, _) => { if (!loading) app.SetToasts(toasts.Checked); };
        autostart.CheckedChanged += (_, _) => { if (!loading) app.Autostart = autostart.Checked; };
        panel.Controls.Add(toasts);
        panel.Controls.Add(autostart);
        var page = Page();
        page.Controls.Add(panel);
        return page;
    }

    void OnLog(string line)
    {
        if (!IsHandleCreated || IsDisposed) return;
        BeginInvoke(() =>
        {
            if (log.Lines.Length > 400) log.Lines = log.Lines[^200..];
            log.AppendText((log.TextLength > 0 ? Environment.NewLine : "") + line);
        });
    }

    /// Status, Favoriten und Optionen neu anzeigen. Die Parameter-Tabelle bleibt unberührt.
    public void Reload()
    {
        loading = true;
        status.Text = app.StatusText();
        toasts.Checked = app.Settings.Toasts;
        autostart.Checked = app.Autostart;
        for (int i = 0; i < 8; i++)
        {
            var box = favorites[i];
            if (box.DroppedDown) continue;
            app.Settings.Favorites.TryGetValue((i + 1).ToString(), out string id);
            var choices = new List<Choice> { new(null, "(frei)") };
            choices.AddRange(app.Channels.Select(c => new Choice(c.Id, c.Label)));
            if (id != null && choices.All(c => c.Id != id)) choices.Add(new Choice(id, "Channel " + id));
            box.Items.Clear();
            box.Items.AddRange(choices.ToArray());
            box.SelectedIndex = Math.Max(0, choices.FindIndex(c => c.Id == id));
        }
        loading = false;
    }
}
