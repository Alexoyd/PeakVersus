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

    const int FormWidth = 920;
    const int HeaderHeight = 168;

    readonly Label versionLabel = new();
    readonly (Dot dot, Label value)[] rows = new (Dot, Label)[4];
    readonly PillButton playButton = new();
    readonly PillButton updateButton = new();
    readonly ToggleSwitch modsToggle = new();
    readonly FlowLayoutPanel modules = new();
    readonly RichTextBox changelog = new();
    readonly ProgressStrip progressStrip = new();
    readonly Label statusLabel = new();
    readonly LinkLabel chooseFolder = new();
    readonly LinkLabel uninstall = new();
    readonly ToolTip tips = new() { InitialDelay = 300 };
    readonly Dictionary<string, ToggleSwitch> moduleBoxes = new();

    public LauncherForm(bool autoApply, string? screenshotPath)
    {
        this.autoApply = autoApply;
        this.screenshotPath = screenshotPath;
        AutoScaleDimensions = new SizeF(96F, 96F);
        AutoScaleMode = AutoScaleMode.Dpi;
        Text = "PEAK Versus";
        ClientSize = new Size(FormWidth, 672);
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
        Canvas header = new() { Bounds = new Rectangle(0, 0, FormWidth, HeaderHeight), BackColor = Theme.Back };
        header.Paint += PaintHeader;
        Controls.Add(header);

        // The big button. Ganach insisted on a launcher with real buttons: he got one, with his face on it.
        playButton.SetBounds(24, 180, 440, 104);
        playButton.Text = "JOUER";
        playButton.Font = Theme.Play;
        playButton.Radius = 18;
        playButton.Gradient = true;
        playButton.Avatar = ganachPlay;
        playButton.Click += async (_, _) => await MainButton();
        tips.SetToolTip(playButton, "Ganach voulait des boutons. Il a eu un bouton, avec sa tête dessus.");
        Controls.Add(playButton);

        RoundCard status = Card(24, 296, 440, 118);
        string[] names = { "Jeu", "BepInEx", "PEAK Versus", "Serveur" };
        for (int i = 0; i < rows.Length; i++)
        {
            Dot dot = new() { Location = new Point(18, 17 + i * 24) };
            Label name = new() { Bounds = new Rectangle(38, 13 + i * 24, 104, 20), Text = names[i], ForeColor = Theme.Muted, Font = Theme.Bold };
            Label value = new() { Bounds = new Rectangle(142, 13 + i * 24, 284, 20), Text = "…", ForeColor = Theme.Text, AutoEllipsis = true };
            status.Controls.Add(dot);
            status.Controls.Add(name);
            status.Controls.Add(value);
            rows[i] = (dot, value);
        }

        updateButton.SetBounds(24, 426, 212, 38);
        updateButton.Text = "Vérifier les mises à jour";
        updateButton.Radius = 10;
        updateButton.Colors(Theme.Card, Theme.CardHover, Theme.Text);
        updateButton.Edge = Theme.CardEdge;
        updateButton.Click += async (_, _) => { if (!busy) { await Start(); } };
        Controls.Add(updateButton);

        modsToggle.SetBounds(256, 432, 208, 26);
        modsToggle.Text = "Mods activés";
        modsToggle.CheckedChanged += (_, _) => ToggleMods();
        tips.SetToolTip(modsToggle, "Coupé : PEAK se lance comme d'origine, sans aucun mod.");
        Controls.Add(modsToggle);

        RoundCard moduleCard = Card(24, 476, 440, 128);
        Label moduleTitle = new() { Text = "Modules en plus", Font = Theme.Section, ForeColor = Theme.Text, Bounds = new Rectangle(16, 10, 400, 24) };
        moduleCard.Controls.Add(moduleTitle);
        modules.SetBounds(12, 38, 420, 84);
        modules.FlowDirection = FlowDirection.TopDown;
        modules.WrapContents = false;
        modules.AutoScroll = true;
        modules.BackColor = Theme.Card;
        Theme.DarkScrollbars(modules);
        moduleCard.Controls.Add(modules);

        chooseFolder.SetBounds(26, 612, 220, 20);
        chooseFolder.Text = "Choisir le dossier de PEAK…";
        StyleLink(chooseFolder);
        chooseFolder.LinkClicked += (_, _) => ChooseFolder();
        Controls.Add(chooseFolder);

        uninstall.SetBounds(262, 612, 200, 20);
        uninstall.Text = "Désinstaller PEAK Versus";
        uninstall.TextAlign = ContentAlignment.TopRight;
        StyleLink(uninstall);
        uninstall.LinkClicked += (_, _) => Uninstall();
        Controls.Add(uninstall);

        RoundCard newsCard = Card(488, 180, 408, 424);
        Label newsTitle = new() { Text = "Nouveautés", Font = Theme.Section, ForeColor = Theme.Text, Bounds = new Rectangle(18, 12, 370, 24) };
        newsCard.Controls.Add(newsTitle);
        changelog.SetBounds(18, 44, 380, 370);
        changelog.ReadOnly = true;
        changelog.BorderStyle = BorderStyle.None;
        changelog.BackColor = Theme.Card;
        changelog.ForeColor = Theme.Text;
        changelog.ScrollBars = RichTextBoxScrollBars.Vertical;
        changelog.Cursor = Cursors.Default;
        changelog.Text = "Chargement…";
        Theme.DarkScrollbars(changelog);
        newsCard.Controls.Add(changelog);

        progressStrip.SetBounds(24, 640, 872, 4);
        Controls.Add(progressStrip);
        statusLabel.SetBounds(24, 648, 600, 20);
        statusLabel.ForeColor = Theme.Muted;
        statusLabel.AutoEllipsis = true;
        Controls.Add(statusLabel);
        versionLabel.SetBounds(636, 648, 260, 20);
        versionLabel.TextAlign = ContentAlignment.TopRight;
        versionLabel.ForeColor = Color.FromArgb(110, 120, 144);
        versionLabel.Font = Theme.Small;
        Controls.Add(versionLabel);
    }

    RoundCard Card(int x, int y, int w, int h)
    {
        RoundCard card = new() { Bounds = new Rectangle(x, y, w, h) };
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

    // Dusk on the range: two summits face to face, an orange flag and a blue one. The PEAK mood, none of its art.
    void PaintHeader(object? sender, PaintEventArgs e)
    {
        Graphics g = e.Graphics;
        Control header = (Control)sender!;
        float sx = header.Width / (float)FormWidth, sy = header.Height / (float)HeaderHeight;
        g.SmoothingMode = SmoothingMode.AntiAlias;
        g.ScaleTransform(sx, sy);
        Rectangle r = new(0, 0, FormWidth, HeaderHeight);
        using (LinearGradientBrush sky = new(r, Color.Black, Color.Black, LinearGradientMode.Vertical))
        {
            sky.InterpolationColors = new ColorBlend
            {
                Colors = new[] { Color.FromArgb(16, 21, 38), Color.FromArgb(40, 40, 82), Color.FromArgb(120, 68, 92), Color.FromArgb(222, 122, 68) },
                Positions = new[] { 0f, 0.42f, 0.72f, 1f },
            };
            g.FillRectangle(sky, r);
        }
        Random stars = new(11);
        for (int i = 0; i < 70; i++)
        {
            float x = stars.Next(FormWidth), y = stars.Next(HeaderHeight * 55 / 100), size = stars.Next(10) < 8 ? 1.6f : 2.6f;
            using SolidBrush star = new(Color.FromArgb(stars.Next(70, 210), 255, 246, 228));
            g.FillEllipse(star, x, y, size, size);
        }
        using (GraphicsPath glowShape = new())
        {
            glowShape.AddEllipse(520, 96, 380, 150);
            using PathGradientBrush glow = new(glowShape) { CenterColor = Color.FromArgb(140, 255, 196, 120), SurroundColors = new[] { Color.FromArgb(0, 255, 196, 120) } };
            g.FillPath(glow, glowShape);
        }
        Ridge(g, Color.FromArgb(96, 64, 98), 0, 138, 90, 114, 170, 128, 262, 98, 352, 124, 436, 104, 520, 126, 600, 84, 664, 106, 724, 70, 806, 110, 866, 94, 920, 116);
        Ridge(g, Color.FromArgb(54, 46, 78), 0, 156, 110, 140, 214, 154, 322, 134, 424, 152, 522, 120, 592, 86, 642, 46, 686, 88, 714, 98, 742, 78, 774, 58, 816, 98, 862, 114, 920, 104);
        Snow(g, 642, 46, 14);
        Snow(g, 774, 58, 12);
        Flag(g, 642, 46, Theme.Accent, toRight: true);
        Flag(g, 774, 58, Theme.Blue, toRight: false);
        Ridge(g, Theme.Back, 0, 150, 140, 160, 262, 146, 384, 162, 504, 150, 624, 164, 762, 148, 862, 160, 920, 150);
        g.ResetTransform();

        TextRenderer.DrawText(g, "VS", Theme.Small, new Point((int)(700 * sx), (int)(46 * sy)), Color.FromArgb(255, 226, 196));
        Point title = new((int)(26 * sx), (int)(22 * sy));
        TextRenderer.DrawText(g, "PEAK VERSUS", Theme.Title, new Point(title.X + 2, title.Y + 3), Color.FromArgb(10, 12, 22));
        TextRenderer.DrawText(g, "PEAK VERSUS", Theme.Title, title, Theme.Text);
        TextRenderer.DrawText(g, "2 contre 2 jusqu'au sommet", Theme.Subtitle, new Point((int)(34 * sx), (int)(86 * sy)), Color.FromArgb(255, 192, 132));
    }

    // A mountain range: the points along its crest, closed down to the bottom of the header.
    static void Ridge(Graphics g, Color color, params int[] crest)
    {
        List<PointF> points = new();
        for (int i = 0; i + 1 < crest.Length; i += 2) { points.Add(new PointF(crest[i], crest[i + 1])); }
        points.Add(new PointF(FormWidth, HeaderHeight + 1));
        points.Add(new PointF(0, HeaderHeight + 1));
        using SolidBrush brush = new(color);
        g.FillPolygon(brush, points.ToArray());
    }

    static void Snow(Graphics g, float x, float y, float size)
    {
        using SolidBrush snow = new(Color.FromArgb(232, 234, 244));
        g.FillPolygon(snow, new[]
        {
            new PointF(x, y), new PointF(x - size, y + size * 0.95f), new PointF(x - size * 0.45f, y + size * 0.8f),
            new PointF(x, y + size * 1.15f), new PointF(x + size * 0.5f, y + size * 0.8f), new PointF(x + size * 0.95f, y + size * 0.95f),
        });
    }

    static void Flag(Graphics g, float x, float y, Color color, bool toRight)
    {
        using (Pen pole = new(Color.FromArgb(236, 228, 214), 2f)) { g.DrawLine(pole, x, y, x, y - 26f); }
        float dir = toRight ? 1f : -1f;
        using SolidBrush cloth = new(color);
        g.FillPolygon(cloth, new[] { new PointF(x + dir, y - 26f), new PointF(x + dir * 24f, y - 19f), new PointF(x + dir, y - 12f) });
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
            SetRow(3, Theme.Bad, "injoignable");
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
        SetRow(3, Theme.Good, $"version {manifest.Version}, publiée le {manifest.Published}");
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
            SetStatus(GameLocator.Explain(gameStatus), Theme.Warn);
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

    // Ganach has two faces: one for "play", one for "there's an update" (and while it downloads).
    readonly Image? ganachPlay = Theme.Embedded("Ganach.png");
    readonly Image? ganachUpdate = Theme.Embedded("GanachUpdate.png");

    void SetGanach(Image? face)
    {
        if (face != null && playButton.Avatar != face) { playButton.Avatar = face; }
    }

    void UpdateMainButton()
    {
        if (busy)
        {
            SetGanach(ganachUpdate);
            playButton.Text = "MISE À JOUR…";
            playButton.Caption = "Ganach surveille le téléchargement";
            return;
        }
        if (game == null)
        {
            SetGanach(ganachPlay);
            playButton.Text = "CHOISIR LE DOSSIER";
            playButton.Caption = "Montre-moi où est installé PEAK";
            playButton.Colors(Theme.Accent, Theme.AccentHover, Color.White);
        }
        else if (plan != null && !plan.Empty)
        {
            string? installed = Updater.InstalledModVersion(game);
            SetGanach(ganachUpdate);
            playButton.Text = "METTRE À JOUR";
            playButton.Caption = manifest != null && installed != manifest.Version ? $"PEAK Versus {manifest.Version} est sorti" : plan.Summary();
            playButton.Colors(Theme.Warn, Color.FromArgb(252, 212, 112), Color.FromArgb(44, 34, 16));
        }
        else
        {
            SetGanach(ganachPlay);
            playButton.Text = "JOUER";
            playButton.Caption = "Bouton exigé par Ganach";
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
            SetRow(0, Theme.Bad, "introuvable", GameLocator.Explain(gameStatus));
            SetRow(1, Theme.Muted, "—");
            SetRow(2, Theme.Muted, "—");
            modsToggle.Enabled = false;
            uninstall.Enabled = false;
        }
        else
        {
            SetRow(0, Theme.Good, game, game);
            bool bep = File.Exists(Path.Combine(game, "BepInEx", "core", "BepInEx.dll"));
            SetRow(1, bep ? Theme.Good : Theme.Warn, bep ? "installé" : "à installer");
            string? installed = Updater.InstalledModVersion(game);
            bool upToDate = plan != null && plan.Empty;
            string latest = manifest != null ? manifest.Version : "?";
            string pending = installed == latest ? $"{installed}, fichiers à mettre à jour" : $"{installed}  →  {latest}";
            SetRow(2, installed == null ? Theme.Warn : upToDate ? Theme.Good : Theme.Warn,
                installed == null ? "pas encore installé" : upToDate ? $"{installed}, à jour" : pending);
            modsToggle.Enabled = !busy;
            modsToggle.Checked = GameLocator.ModsEnabled(game);
            uninstall.Enabled = installed != null && !busy;
        }
        UpdateMainButton();
        versionLabel.Text = $"lanceur {Updater.LauncherVersion}" + (manifest != null ? $"  ·  mod {manifest.Version} en ligne" : "");
    }

    void SetRow(int i, Color color, string text, string? tip = null)
    {
        rows[i].dot.Color = color;
        rows[i].value.Text = text;
        tips.SetToolTip(rows[i].value, tip ?? "");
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
        foreach (ToggleSwitch box in moduleBoxes.Values) { box.Enabled = !value; }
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
            Append($"Version {entry.Version}", Theme.Section, isNew ? Theme.Accent : Theme.Text);
            Append(isNew ? "   NOUVEAU\n" : "\n", Theme.Small, Theme.Warn);
            if (entry.Intro.Length > 0) { Append(entry.Intro + "\n", Theme.Body, Theme.Muted); }
            foreach (string note in entry.Notes) { Append("•  " + note + "\n", Theme.Body, Theme.Text, hanging: 13); }
            Append("\n", Theme.Small, Theme.Text);
        }
        changelog.SelectionStart = 0;
        changelog.ScrollToCaret();
    }

    void Append(string text, Font font, Color color, int hanging = 0)
    {
        changelog.SelectionStart = changelog.TextLength;
        changelog.SelectionLength = 0;
        changelog.SelectionFont = font;
        changelog.SelectionColor = color;
        changelog.SelectionIndent = 0;
        changelog.SelectionHangingIndent = hanging;
        changelog.AppendText(text);
    }

    void BuildModules()
    {
        modules.Controls.Clear();
        moduleBoxes.Clear();
        if (manifest == null || manifest.Packages.Count == 0)
        {
            modules.Controls.Add(new Label { Text = "Aucun module pour l'instant.", ForeColor = Theme.Muted, AutoSize = true, Margin = new Padding(4, 4, 0, 0) });
            return;
        }
        foreach (PackageEntry package in manifest.Packages)
        {
            bool wanted = game != null && Updater.Wanted(state, package, game);
            string size = package.Size > 0 ? $"  ({Updater.Megabytes(package.Size)})" : "";
            ToggleSwitch box = new()
            {
                Text = package.Name + size,
                Checked = wanted,
                Width = 392,
                Enabled = game != null && !busy,
                Margin = new Padding(2, 2, 0, 0),
            };
            box.CheckedChanged += async (_, _) =>
            {
                state.Wanted[package.Id] = box.Checked;
                Updater.SaveState(state);
                await CheckAndApply(apply: true);
            };
            moduleBoxes[package.Id] = box;
            modules.Controls.Add(box);
            modules.Controls.Add(new Label { Text = package.Description, ForeColor = Theme.Muted, MaximumSize = new Size(350, 0), AutoSize = true, Margin = new Padding(48, 0, 0, 2) });
            if (package.Note.Length > 0)
            {
                modules.Controls.Add(new Label { Text = package.Note, ForeColor = Theme.Warn, MaximumSize = new Size(350, 0), AutoSize = true, Margin = new Padding(48, 0, 0, 2) });
                if (package.Note.Contains("-force-d3d11"))
                {
                    LinkLabel copy = new() { Text = "Copier -force-d3d11", AutoSize = true, Margin = new Padding(48, 0, 0, 6) };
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
