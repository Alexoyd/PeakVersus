using System;
using System.Collections.Generic;
using System.Diagnostics;
using System.Drawing;
using System.Drawing.Drawing2D;
using System.IO;
using System.Linq;
using System.Threading.Tasks;
using System.Windows.Forms;

namespace PeakVersusInstaller;

internal static class Theme
{
    public static readonly Color Back = Color.FromArgb(27, 34, 48);
    public static readonly Color Card = Color.FromArgb(37, 46, 64);
    public static readonly Color CardEdge = Color.FromArgb(52, 63, 86);
    public static readonly Color Text = Color.FromArgb(242, 233, 216);
    public static readonly Color Muted = Color.FromArgb(154, 164, 184);
    public static readonly Color Accent = Color.FromArgb(232, 116, 42);
    public static readonly Color AccentHover = Color.FromArgb(244, 140, 70);
    public static readonly Color Good = Color.FromArgb(123, 201, 111);
    public static readonly Color Warn = Color.FromArgb(242, 193, 78);
    public static readonly Color Bad = Color.FromArgb(226, 93, 93);
    public static readonly Font Body = new("Segoe UI", 9.75f);
    public static readonly Font Bold = new("Segoe UI Semibold", 9.75f);
    public static readonly Font Title = new("Segoe UI Black", 30f, FontStyle.Bold);
    public static readonly Font Subtitle = new("Segoe UI Semibold", 11f);
    public static readonly Font Section = new("Segoe UI Semibold", 12f);
    public static readonly Font Play = new("Segoe UI Black", 20f, FontStyle.Bold);
}

internal sealed class FlatButton : Button
{
    public Color Base = Theme.Accent, Hover = Theme.AccentHover;

    public FlatButton()
    {
        FlatStyle = FlatStyle.Flat;
        FlatAppearance.BorderSize = 0;
        BackColor = Base;
        ForeColor = Color.White;
        Cursor = Cursors.Hand;
        Font = Theme.Bold;
        UseVisualStyleBackColor = false;
    }

    public void Colors(Color baseColor, Color hover, Color text)
    {
        Base = baseColor;
        Hover = hover;
        BackColor = baseColor;
        ForeColor = text;
    }

    protected override void OnMouseEnter(EventArgs e) { base.OnMouseEnter(e); if (Enabled) { BackColor = Hover; } }
    protected override void OnMouseLeave(EventArgs e) { base.OnMouseLeave(e); BackColor = Base; }
    protected override void OnEnabledChanged(EventArgs e)
    {
        base.OnEnabledChanged(e);
        BackColor = Enabled ? Base : Color.FromArgb(70, 78, 96);
    }
}

// A thin orange bar for downloads.
internal sealed class ProgressStrip : Control
{
    double value;
    public double Value { get => value; set { this.value = Math.Max(0, Math.Min(1, value)); Invalidate(); } }

    public ProgressStrip() { DoubleBuffered = true; }

    protected override void OnPaint(PaintEventArgs e)
    {
        e.Graphics.Clear(Theme.CardEdge);
        using SolidBrush fill = new(Theme.Accent);
        e.Graphics.FillRectangle(fill, 0, 0, (int)(Width * value), Height);
    }
}

internal sealed class Dot : Control
{
    Color color = Theme.Muted;
    public Color Color { get => color; set { color = value; Invalidate(); } }

    public Dot() { DoubleBuffered = true; Size = new Size(12, 12); }

    protected override void OnPaint(PaintEventArgs e)
    {
        e.Graphics.SmoothingMode = SmoothingMode.AntiAlias;
        e.Graphics.Clear(Parent?.BackColor ?? Theme.Card);
        using SolidBrush brush = new(color);
        e.Graphics.FillEllipse(brush, 1, 1, Width - 3, Height - 3);
    }
}

internal sealed class LauncherForm : Form
{
    readonly bool autoApply;
    readonly string? screenshotPath;
    readonly State state = Updater.LoadState();
    Manifest? manifest;
    Plan? plan;
    string? game;
    GameStatus gameStatus = GameStatus.NotInstalled;
    bool busy;

    readonly Label versionLabel = new();
    readonly (Dot dot, Label text)[] rows = new (Dot, Label)[4];
    readonly FlatButton playButton = new();
    readonly FlatButton updateButton = new();
    readonly CheckBox modsToggle = new();
    readonly FlowLayoutPanel modules = new();
    readonly RichTextBox changelog = new();
    readonly ProgressStrip progressStrip = new();
    readonly Label statusLabel = new();
    readonly LinkLabel chooseFolder = new();
    readonly LinkLabel uninstall = new();
    readonly Dictionary<string, CheckBox> moduleBoxes = new();

    public LauncherForm(bool autoApply, string? screenshotPath)
    {
        this.autoApply = autoApply;
        this.screenshotPath = screenshotPath;
        AutoScaleDimensions = new SizeF(96F, 96F);
        AutoScaleMode = AutoScaleMode.Dpi;
        Text = "PEAK Versus";
        ClientSize = new Size(920, 660);
        FormBorderStyle = FormBorderStyle.FixedSingle;
        MaximizeBox = false;
        StartPosition = FormStartPosition.CenterScreen;
        BackColor = Theme.Back;
        ForeColor = Theme.Text;
        Font = Theme.Body;
        try { Icon = Icon.ExtractAssociatedIcon(Application.ExecutablePath); } catch { /* default icon */ }
        Build();
    }

    // Dark title bar (Windows 10 20H1 and later), to match the window.
    [System.Runtime.InteropServices.DllImport("dwmapi.dll")]
    static extern int DwmSetWindowAttribute(IntPtr hwnd, int attribute, ref int value, int size);

    protected override void OnHandleCreated(EventArgs e)
    {
        base.OnHandleCreated(e);
        int on = 1;
        try { DwmSetWindowAttribute(Handle, 20, ref on, sizeof(int)); } catch { /* older Windows: light title bar */ }
    }

    // ---------- layout ----------

    void Build()
    {
        Panel header = new() { Bounds = new Rectangle(0, 0, 920, 120), BackColor = Theme.Back };
        header.Paint += PaintHeader;
        versionLabel.SetBounds(560, 30, 340, 60);
        versionLabel.TextAlign = ContentAlignment.MiddleRight;
        versionLabel.ForeColor = Theme.Text;
        versionLabel.BackColor = Color.Transparent;
        versionLabel.Font = Theme.Bold;
        header.Controls.Add(versionLabel);
        Controls.Add(header);

        Panel status = Card(24, 140, 440, 136);
        string[] names = { "Jeu", "BepInEx", "PEAK Versus", "Serveur" };
        for (int i = 0; i < rows.Length; i++)
        {
            Dot dot = new() { Location = new Point(16, 18 + i * 28) };
            Label text = new() { Bounds = new Rectangle(36, 12 + i * 28, 392, 24), Text = names[i] + " : …", ForeColor = Theme.Text, AutoEllipsis = true };
            status.Controls.Add(dot);
            status.Controls.Add(text);
            rows[i] = (dot, text);
        }

        playButton.SetBounds(24, 292, 440, 64);
        playButton.Text = "JOUER";
        playButton.Font = Theme.Play;
        playButton.Click += async (_, _) => await MainButton();
        Controls.Add(playButton);

        updateButton.SetBounds(24, 368, 206, 38);
        updateButton.Text = "Vérifier les mises à jour";
        updateButton.Colors(Theme.Card, Theme.CardEdge, Theme.Text);
        updateButton.Click += async (_, _) => { if (!busy) { await Start(); } };
        Controls.Add(updateButton);

        modsToggle.SetBounds(248, 368, 216, 38);
        modsToggle.Text = "Mods activés";
        modsToggle.ForeColor = Theme.Text;
        modsToggle.Font = Theme.Bold;
        modsToggle.Cursor = Cursors.Hand;
        modsToggle.CheckedChanged += (_, _) => ToggleMods();
        Controls.Add(modsToggle);

        Panel moduleCard = Card(24, 418, 440, 166);
        Label moduleTitle = new() { Text = "Modules en plus", Font = Theme.Section, ForeColor = Theme.Text, Bounds = new Rectangle(14, 8, 400, 24) };
        moduleCard.Controls.Add(moduleTitle);
        modules.SetBounds(8, 34, 426, 126);
        modules.FlowDirection = FlowDirection.TopDown;
        modules.WrapContents = false;
        modules.AutoScroll = true;
        modules.BackColor = Theme.Card;
        moduleCard.Controls.Add(modules);

        chooseFolder.SetBounds(24, 596, 200, 22);
        chooseFolder.Text = "Choisir le dossier de PEAK…";
        StyleLink(chooseFolder);
        chooseFolder.LinkClicked += (_, _) => ChooseFolder();
        Controls.Add(chooseFolder);

        uninstall.SetBounds(300, 596, 164, 22);
        uninstall.Text = "Désinstaller PEAK Versus";
        uninstall.TextAlign = ContentAlignment.TopRight;
        StyleLink(uninstall);
        uninstall.LinkClicked += (_, _) => Uninstall();
        Controls.Add(uninstall);

        Label newsTitle = new() { Text = "Nouveautés", Font = Theme.Section, ForeColor = Theme.Text, Bounds = new Rectangle(488, 136, 408, 26) };
        Controls.Add(newsTitle);
        Panel newsCard = Card(488, 166, 408, 418);
        changelog.SetBounds(12, 10, 386, 398);
        changelog.ReadOnly = true;
        changelog.BorderStyle = BorderStyle.None;
        changelog.BackColor = Theme.Card;
        changelog.ForeColor = Theme.Text;
        changelog.ScrollBars = RichTextBoxScrollBars.Vertical;
        changelog.Text = "Chargement…";
        newsCard.Controls.Add(changelog);

        progressStrip.SetBounds(24, 626, 872, 5);
        Controls.Add(progressStrip);
        statusLabel.SetBounds(24, 633, 872, 22);
        statusLabel.ForeColor = Theme.Muted;
        statusLabel.AutoEllipsis = true;
        Controls.Add(statusLabel);
    }

    Panel Card(int x, int y, int w, int h)
    {
        Panel card = new() { Bounds = new Rectangle(x, y, w, h), BackColor = Theme.Card };
        card.Paint += (_, e) =>
        {
            using Pen pen = new(Theme.CardEdge);
            e.Graphics.DrawRectangle(pen, 0, 0, card.Width - 1, card.Height - 1);
        };
        Controls.Add(card);
        return card;
    }

    static void StyleLink(LinkLabel link)
    {
        link.LinkColor = Theme.Muted;
        link.ActiveLinkColor = Theme.Accent;
        link.VisitedLinkColor = Theme.Muted;
        link.LinkBehavior = LinkBehavior.HoverUnderline;
    }

    // Night sky, a ridge of peaks with an orange summit flag: the PEAK mood without using PEAK's art.
    void PaintHeader(object? sender, PaintEventArgs e)
    {
        Graphics g = e.Graphics;
        g.SmoothingMode = SmoothingMode.AntiAlias;
        Rectangle r = new(0, 0, 920, 120);
        using (LinearGradientBrush sky = new(r, Color.FromArgb(46, 58, 92), Theme.Back, LinearGradientMode.Vertical)) { g.FillRectangle(sky, r); }
        using (SolidBrush far = new(Color.FromArgb(44, 55, 80)))
        {
            g.FillPolygon(far, new[] { new Point(380, 120), new Point(470, 52), new Point(520, 82), new Point(600, 30), new Point(690, 90), new Point(760, 60), new Point(920, 120) });
        }
        using (SolidBrush near = new(Color.FromArgb(33, 41, 60)))
        {
            g.FillPolygon(near, new[] { new Point(300, 120), new Point(420, 78), new Point(500, 100), new Point(640, 46), new Point(780, 104), new Point(920, 84), new Point(920, 120) });
        }
        using (SolidBrush snow = new(Color.FromArgb(225, 230, 240))) { g.FillPolygon(snow, new[] { new Point(640, 46), new Point(624, 58), new Point(634, 56), new Point(642, 62), new Point(652, 55), new Point(660, 57) }); }
        using (Pen pole = new(Theme.Text, 2)) { g.DrawLine(pole, 640, 46, 640, 22); }
        using (SolidBrush flag = new(Theme.Accent)) { g.FillPolygon(flag, new[] { new Point(641, 22), new Point(662, 28), new Point(641, 34) }); }
        TextRenderer.DrawText(g, "PEAK VERSUS", Theme.Title, new Point(20, 14), Theme.Text);
        TextRenderer.DrawText(g, "2 contre 2 jusqu'au sommet", Theme.Subtitle, new Point(26, 74), Theme.Accent);
    }

    // ---------- flow ----------

    protected override async void OnShown(EventArgs e)
    {
        base.OnShown(e);
        await Start();
        if (screenshotPath != null)
        {
            await Task.Delay(600);
            Refresh();
            using Bitmap shot = new(Width, Height);
            using (Graphics g = Graphics.FromImage(shot)) { g.CopyFromScreen(Location, Point.Empty, Size); }
            shot.Save(screenshotPath);
            Close();
        }
    }

    async Task Start()
    {
        if (screenshotPath == null)
        {
            try { Updater.InstallSelf(); } catch { /* the launcher still works from where it is */ }
        }
        game = GameLocator.IsGameFolder(state.Game) ? state.Game : GameLocator.FindGame(out gameStatus);
        RefreshStatus();
        SetStatus("Recherche de mises à jour…");
        try
        {
            manifest = await Updater.FetchManifest();
        }
        catch (Exception ex)
        {
            SetRow(3, Theme.Bad, "Serveur : injoignable");
            changelog.Text = "Pas de connexion au serveur de mises à jour.";
            SetStatus("Mises à jour indisponibles : " + ex.Message, Theme.Warn);
            if (game != null && Updater.InstalledModVersion(game) == null && screenshotPath == null)
            {
                try { Updater.InstallEmbedded(game, state); SetStatus("PEAK Versus installé (version incluse dans le lanceur)."); }
                catch (Exception inner) { SetStatus(inner.Message, Theme.Bad); }
            }
            RefreshStatus();
            return;
        }
        SetRow(3, Theme.Good, $"Serveur : version {manifest.Version} publiée le {manifest.Published}");
        ShowChangelog();
        BuildModules();
        if (screenshotPath == null)
        {
            try
            {
                if (await Updater.SelfUpdate(manifest, new Progress<Step>(ShowStep)))
                {
                    Close();
                    return;
                }
            }
            catch (Exception ex)
            {
                SetStatus("Mise à jour du lanceur impossible : " + ex.Message, Theme.Warn);
            }
        }
        await CheckAndApply(autoApply);
    }

    async Task CheckAndApply(bool apply)
    {
        if (busy) { return; }
        if (manifest == null)
        {
            await Start();
            return;
        }
        if (game == null)
        {
            RefreshStatus();
            return;
        }
        plan = Updater.MakePlan(manifest, game, state);
        RefreshStatus();
        if (plan.Empty)
        {
            SetStatus("Tout est à jour. Bonne grimpe !", Theme.Good);
            return;
        }
        SetStatus("Mise à jour disponible : " + plan.Summary() + ". Clique sur « Mettre à jour ».", Theme.Warn);
        if (apply) { await RunApply(); }
    }

    async Task RunApply()
    {
        if (manifest == null || plan == null || game == null || busy) { return; }
        if (GameLocator.GameRunning())
        {
            SetStatus("PEAK est lancé : ferme le jeu pour mettre à jour.", Theme.Warn);
            return;
        }
        SetBusy(true);
        try
        {
            await Updater.Apply(manifest, plan, game, state, new Progress<Step>(ShowStep));
            SetStatus("Tout est à jour. Bonne grimpe !", Theme.Good);
        }
        catch (UnauthorizedAccessException)
        {
            AskElevation();
        }
        catch (Exception ex)
        {
            SetStatus("Erreur : " + ex.Message, Theme.Bad);
        }
        finally
        {
            SetBusy(false);
            plan = Updater.MakePlan(manifest, game, state);
            RefreshStatus();
            BuildModules();
        }
    }

    // The big button: "CHOISIR LE DOSSIER" without PEAK, "METTRE À JOUR" while the feed has something new, else "JOUER".
    async Task MainButton()
    {
        if (busy) { return; }
        if (game == null)
        {
            ChooseFolder();
            return;
        }
        if (plan != null && !plan.Empty)
        {
            await RunApply();
            return;
        }
        await Play();
    }

    void UpdateMainButton()
    {
        if (busy)
        {
            playButton.Text = "MISE À JOUR…";
            return;
        }
        if (game == null)
        {
            playButton.Text = "CHOISIR LE DOSSIER";
            playButton.Colors(Theme.Accent, Theme.AccentHover, Color.White);
        }
        else if (plan != null && !plan.Empty)
        {
            playButton.Text = "METTRE À JOUR";
            playButton.Colors(Theme.Warn, Color.FromArgb(250, 210, 110), Color.FromArgb(40, 32, 16));
        }
        else
        {
            playButton.Text = "JOUER";
            playButton.Colors(Theme.Accent, Theme.AccentHover, Color.White);
        }
    }

    async Task Play()
    {
        Process.Start(new ProcessStartInfo($"steam://rungameid/{GameLocator.PeakAppId}") { UseShellExecute = true });
        SetStatus("PEAK démarre…", Theme.Good);
        await Task.Delay(1500);
        Close();
    }

    void ToggleMods()
    {
        if (game == null || busy) { return; }
        if (modsToggle.Checked == GameLocator.ModsEnabled(game)) { return; }
        if (GameLocator.GameRunning())
        {
            SetStatus("Ferme PEAK avant d'activer ou de couper les mods.", Theme.Warn);
            modsToggle.Checked = GameLocator.ModsEnabled(game);
            return;
        }
        try
        {
            GameLocator.SetModsEnabled(game, modsToggle.Checked);
            SetStatus(modsToggle.Checked ? "Mods activés." : "Mods coupés : PEAK se lance comme d'origine.", Theme.Good);
        }
        catch (UnauthorizedAccessException) { AskElevation(); }
        RefreshStatus();
    }

    void ChooseFolder()
    {
        using FolderBrowserDialog dialog = new() { Description = "Dossier de PEAK (celui qui contient PEAK.exe)" };
        if (dialog.ShowDialog(this) != DialogResult.OK) { return; }
        if (!GameLocator.IsGameFolder(dialog.SelectedPath))
        {
            SetStatus("PEAK.exe introuvable dans ce dossier.", Theme.Bad);
            return;
        }
        game = dialog.SelectedPath;
        state.Game = game;
        Updater.SaveState(state);
        _ = CheckAndApply(autoApply);
    }

    void Uninstall()
    {
        if (game == null) { return; }
        if (MessageBox.Show(this, "Retirer PEAK Versus et ses modules du jeu ? BepInEx reste en place (coupe les mods pour jouer sans).",
                "PEAK Versus", MessageBoxButtons.YesNo, MessageBoxIcon.Question) != DialogResult.Yes) { return; }
        try
        {
            Updater.Uninstall(game, state);
            foreach (string id in moduleBoxes.Keys) { state.Wanted[id] = false; }
            Updater.SaveState(state);
            SetStatus("PEAK Versus désinstallé.", Theme.Good);
        }
        catch (UnauthorizedAccessException) { AskElevation(); }
        catch (Exception ex) { SetStatus(ex.Message, Theme.Bad); }
        RefreshStatus();
        BuildModules();
    }

    void AskElevation()
    {
        if (MessageBox.Show(this, "Windows protège le dossier de PEAK. Relancer le lanceur en administrateur pour finir ?",
                "PEAK Versus", MessageBoxButtons.YesNo, MessageBoxIcon.Information) != DialogResult.Yes) { return; }
        try
        {
            Process.Start(new ProcessStartInfo(Application.ExecutablePath, "--update-now") { UseShellExecute = true, Verb = "runas" });
            Close();
        }
        catch
        {
            SetStatus("Droits administrateur refusés : mise à jour non faite.", Theme.Bad);
        }
    }

    // ---------- display ----------

    void RefreshStatus()
    {
        if (game == null)
        {
            SetRow(0, Theme.Bad, GameLocator.Explain(gameStatus));
            SetRow(1, Theme.Muted, "BepInEx : —");
            SetRow(2, Theme.Muted, "PEAK Versus : —");
            modsToggle.Enabled = false;
            uninstall.Enabled = false;
        }
        else
        {
            SetRow(0, Theme.Good, "Jeu : " + game);
            bool bep = File.Exists(Path.Combine(game, "BepInEx", "core", "BepInEx.dll"));
            SetRow(1, bep ? Theme.Good : Theme.Warn, bep ? "BepInEx : installé" : "BepInEx : à installer");
            string? installed = Updater.InstalledModVersion(game);
            bool upToDate = plan != null && plan.Empty;
            string latest = manifest != null ? manifest.Version : "?";
            string pending = installed == latest ? $"PEAK Versus {installed} : fichiers à mettre à jour" : $"PEAK Versus {installed} → {latest}";
            SetRow(2, installed == null ? Theme.Warn : upToDate ? Theme.Good : Theme.Warn,
                installed == null ? "PEAK Versus : pas encore installé" : upToDate ? $"PEAK Versus {installed} : à jour" : pending);
            modsToggle.Enabled = !busy;
            modsToggle.Checked = GameLocator.ModsEnabled(game);
            uninstall.Enabled = installed != null && !busy;
        }
        UpdateMainButton();
        versionLabel.Text = $"Lanceur {Updater.LauncherVersion}" + (manifest != null ? $"\nDernière version du mod : {manifest.Version}" : "");
    }

    void SetRow(int i, Color color, string text)
    {
        rows[i].dot.Color = color;
        rows[i].text.Text = text;
    }

    void SetStatus(string text, Color? color = null)
    {
        statusLabel.Text = text;
        statusLabel.ForeColor = color ?? Theme.Muted;
    }

    void ShowStep(Step step)
    {
        statusLabel.ForeColor = Theme.Text;
        statusLabel.Text = step.Text;
        progressStrip.Value = step.Fraction;
    }

    void SetBusy(bool value)
    {
        busy = value;
        playButton.Enabled = !value;
        UpdateMainButton();
        updateButton.Enabled = !value;
        modsToggle.Enabled = !value && game != null;
        foreach (CheckBox box in moduleBoxes.Values) { box.Enabled = !value; }
        progressStrip.Value = 0;
        UseWaitCursor = value;
    }

    void ShowChangelog()
    {
        if (manifest == null) { return; }
        string? installed = Updater.InstalledModVersion(game);
        changelog.Clear();
        foreach (ChangelogEntry entry in manifest.Changelog)
        {
            bool isNew = installed != null && Versions.Compare(entry.Version, installed) > 0;
            Append($"Version {entry.Version}" + (isNew ? "  · nouveau" : "") + "\n", Theme.Section, isNew ? Theme.Accent : Theme.Text);
            if (entry.Intro.Length > 0) { Append(entry.Intro + "\n", Theme.Body, Theme.Muted); }
            foreach (string note in entry.Notes) { Append("•  " + note + "\n", Theme.Body, Theme.Text); }
            Append("\n", Theme.Body, Theme.Text);
        }
        changelog.SelectionStart = 0;
        changelog.ScrollToCaret();
    }

    void Append(string text, Font font, Color color)
    {
        changelog.SelectionStart = changelog.TextLength;
        changelog.SelectionLength = 0;
        changelog.SelectionFont = font;
        changelog.SelectionColor = color;
        changelog.AppendText(text);
    }

    void BuildModules()
    {
        modules.Controls.Clear();
        moduleBoxes.Clear();
        if (manifest == null || manifest.Packages.Count == 0)
        {
            modules.Controls.Add(new Label { Text = "Aucun module pour l'instant.", ForeColor = Theme.Muted, AutoSize = true });
            return;
        }
        foreach (PackageEntry package in manifest.Packages)
        {
            bool wanted = game != null && Updater.Wanted(state, package, game);
            string size = package.Size > 0 ? $"  ({Updater.Megabytes(package.Size)})" : "";
            CheckBox box = new()
            {
                Text = package.Name + size,
                Checked = wanted,
                AutoSize = true,
                Font = Theme.Bold,
                ForeColor = Theme.Text,
                Cursor = Cursors.Hand,
                Enabled = game != null && !busy,
                Margin = new Padding(4, 2, 0, 0),
            };
            box.CheckedChanged += async (_, _) =>
            {
                state.Wanted[package.Id] = box.Checked;
                Updater.SaveState(state);
                await CheckAndApply(apply: true);
            };
            moduleBoxes[package.Id] = box;
            modules.Controls.Add(box);
            modules.Controls.Add(new Label { Text = package.Description, ForeColor = Theme.Muted, MaximumSize = new Size(380, 0), AutoSize = true, Margin = new Padding(22, 0, 0, 2) });
            if (package.Note.Length > 0)
            {
                modules.Controls.Add(new Label { Text = package.Note, ForeColor = Theme.Warn, MaximumSize = new Size(380, 0), AutoSize = true, Margin = new Padding(22, 0, 0, 2) });
                if (package.Note.Contains("-force-d3d11"))
                {
                    LinkLabel copy = new() { Text = "Copier -force-d3d11", AutoSize = true, Margin = new Padding(22, 0, 0, 6) };
                    StyleLink(copy);
                    copy.LinkColor = Theme.Accent;
                    copy.LinkClicked += (_, _) =>
                    {
                        Clipboard.SetText("-force-d3d11");
                        SetStatus("Copié. Steam → clic droit sur PEAK → Propriétés → Options de lancement → colle.", Theme.Good);
                    };
                    modules.Controls.Add(copy);
                }
            }
        }
    }
}
