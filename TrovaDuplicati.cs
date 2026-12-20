// Trova Immagini Duplicate - app WinForms per Windows 10/11 (.NET Framework 4.x, C# 5)
// Compilare con build.bat (usa il compilatore csc.exe già incluso in Windows).

using System;
using System.Collections.Generic;
using System.ComponentModel;
using System.Diagnostics;
using System.Drawing;
using System.Drawing.Drawing2D;
using System.Drawing.Imaging;
using System.IO;
using System.Linq;
using System.Runtime.InteropServices;
using System.Security.Cryptography;
using System.Windows.Forms;

[assembly: System.Reflection.AssemblyTitle("Trova Immagini Duplicate")]
[assembly: System.Reflection.AssemblyProduct("Trova Immagini Duplicate")]
[assembly: System.Reflection.AssemblyVersion("1.0.0.0")]
[assembly: System.Reflection.AssemblyFileVersion("1.0.0.0")]

namespace TrovaDuplicati
{
    static class Program
    {
        [DllImport("user32.dll")]
        static extern bool SetProcessDPIAware();

        [STAThread]
        static void Main()
        {
            try { SetProcessDPIAware(); } catch { }
            Application.EnableVisualStyles();
            Application.SetCompatibleTextRenderingDefault(false);
            Application.Run(new MainForm());
        }
    }

    // ------------------------------------------------------------------
    // Modello dati
    // ------------------------------------------------------------------
    class ImageEntry
    {
        public string FullPath;
        public long Size;
        public DateTime Modified;
        public int Width;
        public int Height;
        public ulong DHash;
        public bool HasDHash;
        public string ContentHash;
    }

    class ScanOptions
    {
        public List<string> Folders;
        public bool Recursive;
        public bool Similar;
        public int Threshold;
    }

    class ScanResult
    {
        public List<List<ImageEntry>> Groups;
        public int TotalFiles;
        public int Errors;
    }

    class ProgressInfo
    {
        public string Message;
        public bool Indeterminate;
    }

    // ------------------------------------------------------------------
    // Motore di scansione (eseguito in background)
    // ------------------------------------------------------------------
    static class Scanner
    {
        static readonly HashSet<string> Extensions = new HashSet<string>(StringComparer.OrdinalIgnoreCase)
        {
            ".jpg", ".jpeg", ".jpe", ".jfif", ".png", ".bmp", ".dib", ".gif",
            ".tif", ".tiff", ".webp", ".heic", ".heif", ".ico", ".avif"
        };

        class Reporter
        {
            readonly BackgroundWorker worker;
            readonly Stopwatch sw = Stopwatch.StartNew();
            long last = -10000;

            public Reporter(BackgroundWorker w) { worker = w; }

            public void Report(int done, int total, string message, bool force)
            {
                long now = sw.ElapsedMilliseconds;
                if (!force && now - last < 100) return;
                last = now;
                int pct = total <= 0 ? 0 : (int)Math.Min(100L, (long)done * 100L / total);
                ProgressInfo info = new ProgressInfo();
                info.Message = message;
                info.Indeterminate = total <= 0;
                worker.ReportProgress(pct, info);
            }
        }

        public static void Run(BackgroundWorker worker, DoWorkEventArgs e)
        {
            ScanOptions opt = (ScanOptions)e.Argument;
            ScanResult result = new ScanResult();
            Reporter rep = new Reporter(worker);

            // 1) Raccolta file
            List<string> files = new List<string>();
            HashSet<string> seen = new HashSet<string>(StringComparer.OrdinalIgnoreCase);
            foreach (string folder in opt.Folders)
            {
                Collect(folder, opt.Recursive, files, seen, worker, rep);
                if (worker.CancellationPending) { e.Cancel = true; return; }
            }

            List<ImageEntry> entries = new List<ImageEntry>();
            foreach (string f in files)
            {
                try
                {
                    FileInfo fi = new FileInfo(f);
                    if (fi.Length == 0) continue;
                    ImageEntry en = new ImageEntry();
                    en.FullPath = fi.FullName;
                    en.Size = fi.Length;
                    en.Modified = fi.LastWriteTime;
                    entries.Add(en);
                }
                catch { result.Errors++; }
            }
            result.TotalFiles = entries.Count;

            int n = entries.Count;
            int[] parent = new int[n];
            for (int i = 0; i < n; i++) parent[i] = i;

            // 2) Duplicati identici: stessa dimensione -> stesso hash del contenuto
            List<List<int>> sizeGroups = Enumerable.Range(0, n)
                .GroupBy(i => entries[i].Size)
                .Where(g => g.Count() > 1)
                .Select(g => g.ToList())
                .ToList();
            int toHash = sizeGroups.Sum(g => g.Count);
            int hashed = 0;

            using (HashAlgorithm hasher = new SHA256CryptoServiceProvider())
            {
                foreach (List<int> sg in sizeGroups)
                {
                    Dictionary<string, int> firstByHash = new Dictionary<string, int>();
                    foreach (int idx in sg)
                    {
                        if (worker.CancellationPending) { e.Cancel = true; return; }
                        hashed++;
                        rep.Report(hashed, toHash, string.Format("Confronto contenuto dei file: {0} di {1}", hashed, toHash), false);
                        string h = HashFile(hasher, entries[idx].FullPath);
                        if (h == null) { result.Errors++; continue; }
                        entries[idx].ContentHash = h;
                        int first;
                        if (firstByHash.TryGetValue(h, out first)) Union(parent, first, idx);
                        else firstByHash[h] = idx;
                    }
                }
            }

            // 3) Immagini simili: impronta percettiva (dHash) + distanza di Hamming
            if (opt.Similar)
            {
                for (int i = 0; i < n; i++)
                {
                    if (worker.CancellationPending) { e.Cancel = true; return; }
                    rep.Report(i + 1, n, string.Format("Analisi visiva delle immagini: {0} di {1}", i + 1, n), false);
                    ImageEntry en = entries[i];
                    ulong hash; int w, h;
                    if (ComputeDHash(en.FullPath, out hash, out w, out h))
                    {
                        en.DHash = hash; en.HasDHash = true; en.Width = w; en.Height = h;
                    }
                }

                int[] withHash = Enumerable.Range(0, n).Where(i => entries[i].HasDHash).ToArray();
                ulong[] hashes = withHash.Select(i => entries[i].DHash).ToArray();
                int m = withHash.Length;
                int threshold = opt.Threshold;
                for (int a = 0; a < m; a++)
                {
                    if ((a & 63) == 0)
                    {
                        if (worker.CancellationPending) { e.Cancel = true; return; }
                        rep.Report(a, m, "Confronto tra immagini simili...", false);
                    }
                    ulong ha = hashes[a];
                    for (int b = a + 1; b < m; b++)
                    {
                        if (PopCount(ha ^ hashes[b]) <= threshold) Union(parent, withHash[a], withHash[b]);
                    }
                }
            }

            // 4) Costruzione gruppi
            Dictionary<int, List<ImageEntry>> map = new Dictionary<int, List<ImageEntry>>();
            for (int i = 0; i < n; i++)
            {
                int root = Find(parent, i);
                List<ImageEntry> list;
                if (!map.TryGetValue(root, out list)) { list = new List<ImageEntry>(); map[root] = list; }
                list.Add(entries[i]);
            }
            List<List<ImageEntry>> groups = map.Values.Where(g => g.Count > 1).ToList();

            // Risoluzione (se non già letta)
            List<ImageEntry> needDims = groups.SelectMany(g => g).Where(x => x.Width == 0).ToList();
            for (int i = 0; i < needDims.Count; i++)
            {
                if (worker.CancellationPending) { e.Cancel = true; return; }
                rep.Report(i + 1, needDims.Count, "Lettura risoluzione immagini...", false);
                int w, h;
                if (ReadDimensions(needDims[i].FullPath, out w, out h)) { needDims[i].Width = w; needDims[i].Height = h; }
            }

            foreach (List<ImageEntry> g in groups)
                g.Sort((x, y) => string.Compare(x.FullPath, y.FullPath, StringComparison.OrdinalIgnoreCase));
            groups = groups.OrderByDescending(g => g.Sum(x => x.Size) - g.Max(x => x.Size)).ToList();

            result.Groups = groups;
            e.Result = result;
        }

        static void Collect(string dir, bool recursive, List<string> output, HashSet<string> seen,
                            BackgroundWorker worker, Reporter rep)
        {
            if (worker.CancellationPending) return;
            rep.Report(0, 0, string.Format("Ricerca immagini... ({0} trovate) {1}", output.Count, dir), false);
            try
            {
                foreach (string f in Directory.GetFiles(dir))
                {
                    if (!Extensions.Contains(Path.GetExtension(f))) continue;
                    string full = Path.GetFullPath(f);
                    if (seen.Add(full)) output.Add(full);
                }
            }
            catch { }
            if (!recursive) return;
            string[] subdirs;
            try { subdirs = Directory.GetDirectories(dir); }
            catch { return; }
            foreach (string d in subdirs)
            {
                try
                {
                    FileAttributes attr = File.GetAttributes(d);
                    if ((attr & FileAttributes.ReparsePoint) != 0) continue; // evita link/giunzioni
                    if ((attr & FileAttributes.System) != 0 && (attr & FileAttributes.Hidden) != 0) continue;
                }
                catch { continue; }
                Collect(d, true, output, seen, worker, rep);
                if (worker.CancellationPending) return;
            }
        }

        static string HashFile(HashAlgorithm hasher, string path)
        {
            try
            {
                using (FileStream fs = new FileStream(path, FileMode.Open, FileAccess.Read, FileShare.ReadWrite, 1 << 16))
                {
                    byte[] h = hasher.ComputeHash(fs);
                    return BitConverter.ToString(h);
                }
            }
            catch { return null; }
        }

        static bool ComputeDHash(string path, out ulong hash, out int width, out int height)
        {
            hash = 0; width = 0; height = 0;
            try
            {
                using (FileStream fs = new FileStream(path, FileMode.Open, FileAccess.Read, FileShare.ReadWrite))
                using (Image img = Image.FromStream(fs, false, false))
                {
                    width = img.Width; height = img.Height;
                    using (Bitmap small = new Bitmap(9, 8, PixelFormat.Format24bppRgb))
                    {
                        using (Graphics g = Graphics.FromImage(small))
                        {
                            g.Clear(Color.White);
                            g.InterpolationMode = InterpolationMode.HighQualityBicubic;
                            g.PixelOffsetMode = PixelOffsetMode.HighQuality;
                            g.CompositingQuality = CompositingQuality.HighQuality;
                            g.DrawImage(img, new Rectangle(0, 0, 9, 8));
                        }
                        int[] gray = new int[72];
                        for (int y = 0; y < 8; y++)
                            for (int x = 0; x < 9; x++)
                            {
                                Color c = small.GetPixel(x, y);
                                gray[y * 9 + x] = c.R * 299 + c.G * 587 + c.B * 114;
                            }
                        int bit = 0;
                        for (int y = 0; y < 8; y++)
                            for (int x = 0; x < 8; x++)
                            {
                                if (gray[y * 9 + x] > gray[y * 9 + x + 1]) hash |= (1UL << bit);
                                bit++;
                            }
                    }
                }
                return true;
            }
            catch { return false; }
        }

        static bool ReadDimensions(string path, out int width, out int height)
        {
            width = 0; height = 0;
            try
            {
                using (FileStream fs = new FileStream(path, FileMode.Open, FileAccess.Read, FileShare.ReadWrite))
                using (Image img = Image.FromStream(fs, false, false))
                {
                    width = img.Width; height = img.Height;
                    return true;
                }
            }
            catch { return false; }
        }

        static int PopCount(ulong x)
        {
            x = x - ((x >> 1) & 0x5555555555555555UL);
            x = (x & 0x3333333333333333UL) + ((x >> 2) & 0x3333333333333333UL);
            x = (x + (x >> 4)) & 0x0F0F0F0F0F0F0F0FUL;
            return (int)(unchecked(x * 0x0101010101010101UL) >> 56);
        }

        static int Find(int[] p, int x)
        {
            while (p[x] != x) { p[x] = p[p[x]]; x = p[x]; }
            return x;
        }

        static void Union(int[] p, int a, int b)
        {
            a = Find(p, a); b = Find(p, b);
            if (a != b) p[b] = a;
        }
    }

    // ------------------------------------------------------------------
    // Finestra principale
    // ------------------------------------------------------------------
    class MainForm : Form
    {
        ListBox lstFolders;
        Button btnAdd, btnRemove, btnClear;
        CheckBox chkRecursive;
        RadioButton rbExact, rbSimilar;
        Label lblThreshold;
        NumericUpDown nudThreshold;
        Button btnScan, btnCancel;
        SplitContainer split;
        ListView lv;
        PictureBox pic;
        Label lblInfo;
        Button btnOpenFile, btnOpenFolder;
        ComboBox cmbKeep;
        Button btnAutoSelect, btnDeselect, btnDelete;
        Label lblSelection;
        ToolStripStatusLabel lblStatus;
        ToolStripProgressBar progress;
        BackgroundWorker worker;
        TabControl tabs;
        BackupPanel backupPanel;

        List<List<ImageEntry>> groups = new List<List<ImageEntry>>();
        bool bulkUpdate;
        float dpi = 1f;

        public MainForm()
        {
            try { using (Graphics g = Graphics.FromHwnd(IntPtr.Zero)) dpi = g.DpiX / 96f; } catch { }

            SuspendLayout();
            AutoScaleMode = AutoScaleMode.None;
            Font = new Font("Segoe UI", 9F);
            Text = "PCFotoBackup - Duplicati e Backup";
            StartPosition = FormStartPosition.CenterScreen;
            ClientSize = new Size(S(1150), S(740));
            MinimumSize = new Size(S(820), S(560));
            try { Icon = Icon.ExtractAssociatedIcon(Application.ExecutablePath); } catch { }

            BuildUi();

            worker = new BackgroundWorker();
            worker.WorkerReportsProgress = true;
            worker.WorkerSupportsCancellation = true;
            worker.DoWork += delegate(object s, DoWorkEventArgs e) { Scanner.Run((BackgroundWorker)s, e); };
            worker.ProgressChanged += Worker_ProgressChanged;
            worker.RunWorkerCompleted += Worker_Completed;

            Load += delegate
            {
                try
                {
                    split.Panel1MinSize = S(300);
                    split.Panel2MinSize = S(220);
                    split.SplitterDistance = (int)(split.Width * 0.62);
                }
                catch { }
            };
            FormClosing += delegate(object s, FormClosingEventArgs e)
            {
                if (backupPanel.IsBusy)
                {
                    if (MessageBox.Show(this, "Un backup è in corso. Vuoi interromperlo e chiudere?", Text,
                            MessageBoxButtons.YesNo, MessageBoxIcon.Warning, MessageBoxDefaultButton.Button2) != DialogResult.Yes)
                    {
                        e.Cancel = true;
                        return;
                    }
                    backupPanel.Cancel();
                }
                if (worker.IsBusy) worker.CancelAsync();
                ClearPreview();
            };

            ResumeLayout(true);
            UpdateSelectionInfo();
        }

        int S(int v) { return (int)Math.Round(v * dpi); }

        Button MakeButton(string text, int width)
        {
            Button b = new Button();
            b.Text = text;
            b.Width = S(width);
            b.Height = S(30);
            b.Margin = new Padding(S(3));
            b.UseVisualStyleBackColor = true;
            return b;
        }

        void BuildUi()
        {
            // --- Cartelle ---
            GroupBox grpFolders = new GroupBox();
            grpFolders.Text = "Cartelle da analizzare (puoi anche trascinarle qui)";
            grpFolders.Dock = DockStyle.Top;
            grpFolders.Height = S(150);
            grpFolders.Padding = new Padding(S(8));

            lstFolders = new ListBox();
            lstFolders.Dock = DockStyle.Fill;
            lstFolders.IntegralHeight = false;
            lstFolders.SelectionMode = SelectionMode.MultiExtended;
            lstFolders.HorizontalScrollbar = true;
            lstFolders.AllowDrop = true;
            lstFolders.DragEnter += Folders_DragEnter;
            lstFolders.DragDrop += Folders_DragDrop;
            lstFolders.KeyDown += delegate(object s, KeyEventArgs e) { if (e.KeyCode == Keys.Delete) RemoveSelectedFolders(); };

            FlowLayoutPanel folderButtons = new FlowLayoutPanel();
            folderButtons.Dock = DockStyle.Right;
            folderButtons.FlowDirection = FlowDirection.TopDown;
            folderButtons.WrapContents = false;
            folderButtons.Width = S(175);
            folderButtons.Padding = new Padding(S(6), 0, 0, 0);
            btnAdd = MakeButton("Aggiungi cartella...", 160);
            btnRemove = MakeButton("Rimuovi selezionate", 160);
            btnClear = MakeButton("Svuota elenco", 160);
            btnAdd.Click += delegate { AddFolderDialog(); };
            btnRemove.Click += delegate { RemoveSelectedFolders(); };
            btnClear.Click += delegate { lstFolders.Items.Clear(); };
            folderButtons.Controls.Add(btnAdd);
            folderButtons.Controls.Add(btnRemove);
            folderButtons.Controls.Add(btnClear);

            grpFolders.Controls.Add(lstFolders);
            grpFolders.Controls.Add(folderButtons);

            // --- Opzioni ---
            FlowLayoutPanel opts = new FlowLayoutPanel();
            opts.Dock = DockStyle.Top;
            opts.AutoSize = true;
            opts.AutoSizeMode = AutoSizeMode.GrowAndShrink;
            opts.Padding = new Padding(S(6), S(4), S(6), S(4));

            chkRecursive = new CheckBox();
            chkRecursive.Text = "Includi sottocartelle";
            chkRecursive.Checked = true;
            chkRecursive.AutoSize = true;
            chkRecursive.Margin = new Padding(S(3), S(9), S(18), S(3));

            rbExact = new RadioButton();
            rbExact.Text = "Duplicati identici (stesso file)";
            rbExact.Checked = true;
            rbExact.AutoSize = true;
            rbExact.Margin = new Padding(S(3), S(9), S(10), S(3));

            rbSimilar = new RadioButton();
            rbSimilar.Text = "Anche immagini simili (ridimensionate / ricompresse)";
            rbSimilar.AutoSize = true;
            rbSimilar.Margin = new Padding(S(3), S(9), S(10), S(3));
            rbSimilar.CheckedChanged += delegate { nudThreshold.Enabled = rbSimilar.Checked; lblThreshold.Enabled = rbSimilar.Checked; };

            lblThreshold = new Label();
            lblThreshold.Text = "Tolleranza (0-20):";
            lblThreshold.AutoSize = true;
            lblThreshold.Enabled = false;
            lblThreshold.Margin = new Padding(S(3), S(10), S(3), S(3));

            nudThreshold = new NumericUpDown();
            nudThreshold.Minimum = 0;
            nudThreshold.Maximum = 20;
            nudThreshold.Value = 5;
            nudThreshold.Width = S(55);
            nudThreshold.Enabled = false;
            nudThreshold.Margin = new Padding(S(3), S(7), S(20), S(3));

            btnScan = MakeButton("Cerca duplicati", 150);
            btnScan.Font = new Font(Font, FontStyle.Bold);
            btnScan.Click += delegate { StartScan(); };
            btnCancel = MakeButton("Annulla", 90);
            btnCancel.Enabled = false;
            btnCancel.Click += delegate { if (worker.IsBusy) { worker.CancelAsync(); lblStatus.Text = "Annullamento in corso..."; } };

            ToolTip tip = new ToolTip();
            tip.SetToolTip(nudThreshold, "0 = quasi identiche; valori più alti trovano più somiglianze ma anche più falsi positivi. Consigliato: 4-8.");
            tip.SetToolTip(rbSimilar, "Trova anche copie della stessa foto con dimensioni, qualità o formato diversi. Più lento.");

            opts.Controls.Add(chkRecursive);
            opts.Controls.Add(rbExact);
            opts.Controls.Add(rbSimilar);
            opts.Controls.Add(lblThreshold);
            opts.Controls.Add(nudThreshold);
            opts.Controls.Add(btnScan);
            opts.Controls.Add(btnCancel);

            // --- Risultati + anteprima ---
            split = new SplitContainer();
            split.Dock = DockStyle.Fill;
            split.Orientation = Orientation.Vertical;
            split.SplitterWidth = S(6);

            lv = new ListView();
            lv.Dock = DockStyle.Fill;
            lv.View = View.Details;
            lv.CheckBoxes = true;
            lv.FullRowSelect = true;
            lv.ShowGroups = true;
            lv.HideSelection = false;
            lv.MultiSelect = false;
            lv.Columns.Add("Nome file", S(210));
            lv.Columns.Add("Cartella", S(250));
            lv.Columns.Add("Dimensione", S(85), HorizontalAlignment.Right);
            lv.Columns.Add("Risoluzione", S(95));
            lv.Columns.Add("Modificato", S(120));
            lv.SelectedIndexChanged += Lv_SelectedIndexChanged;
            lv.ItemChecked += Lv_ItemChecked;

            ContextMenuStrip menu = new ContextMenuStrip();
            menu.Items.Add("Mantieni solo questo (seleziona gli altri del gruppo)", null, delegate { KeepOnlySelected(); });
            menu.Items.Add(new ToolStripSeparator());
            menu.Items.Add("Apri immagine", null, delegate { OpenSelectedFile(); });
            menu.Items.Add("Mostra in Esplora file", null, delegate { ShowSelectedInExplorer(); });
            lv.ContextMenuStrip = menu;
            split.Panel1.Controls.Add(lv);

            pic = new PictureBox();
            pic.Dock = DockStyle.Fill;
            pic.SizeMode = PictureBoxSizeMode.Zoom;
            pic.BackColor = Color.FromArgb(45, 45, 48);

            lblInfo = new Label();
            lblInfo.Dock = DockStyle.Bottom;
            lblInfo.Height = S(78);
            lblInfo.Padding = new Padding(S(6));
            lblInfo.AutoEllipsis = true;
            lblInfo.Text = "Seleziona un file nell'elenco per vederne l'anteprima.";

            FlowLayoutPanel previewButtons = new FlowLayoutPanel();
            previewButtons.Dock = DockStyle.Bottom;
            previewButtons.AutoSize = true;
            previewButtons.AutoSizeMode = AutoSizeMode.GrowAndShrink;
            btnOpenFile = MakeButton("Apri immagine", 130);
            btnOpenFolder = MakeButton("Mostra in Esplora file", 170);
            btnOpenFile.Click += delegate { OpenSelectedFile(); };
            btnOpenFolder.Click += delegate { ShowSelectedInExplorer(); };
            previewButtons.Controls.Add(btnOpenFile);
            previewButtons.Controls.Add(btnOpenFolder);

            split.Panel2.Controls.Add(pic);
            split.Panel2.Controls.Add(lblInfo);
            split.Panel2.Controls.Add(previewButtons);

            // --- Azioni ---
            FlowLayoutPanel actions = new FlowLayoutPanel();
            actions.Dock = DockStyle.Bottom;
            actions.AutoSize = true;
            actions.AutoSizeMode = AutoSizeMode.GrowAndShrink;
            actions.Padding = new Padding(S(6), S(4), S(6), S(4));

            Label lblKeep = new Label();
            lblKeep.Text = "In ogni gruppo mantieni:";
            lblKeep.AutoSize = true;
            lblKeep.Margin = new Padding(S(3), S(10), S(3), S(3));

            cmbKeep = new ComboBox();
            cmbKeep.DropDownStyle = ComboBoxStyle.DropDownList;
            cmbKeep.Width = S(260);
            cmbKeep.Margin = new Padding(S(3), S(6), S(3), S(3));
            cmbKeep.Items.AddRange(new object[]
            {
                "la risoluzione più alta / file più grande",
                "il file più vecchio",
                "il file più recente",
                "il percorso più corto",
                "il file nella prima cartella dell'elenco"
            });
            cmbKeep.SelectedIndex = 0;

            btnAutoSelect = MakeButton("Seleziona le copie", 150);
            btnAutoSelect.Click += delegate { AutoSelect(); };
            btnDeselect = MakeButton("Deseleziona tutto", 140);
            btnDeselect.Click += delegate { SetAllChecked(false); };
            btnDelete = MakeButton("Sposta selezionati nel Cestino", 230);
            btnDelete.Font = new Font(Font, FontStyle.Bold);
            btnDelete.ForeColor = Color.Firebrick;
            btnDelete.Click += delegate { DeleteChecked(); };

            lblSelection = new Label();
            lblSelection.AutoSize = true;
            lblSelection.Margin = new Padding(S(12), S(10), S(3), S(3));

            actions.Controls.Add(lblKeep);
            actions.Controls.Add(cmbKeep);
            actions.Controls.Add(btnAutoSelect);
            actions.Controls.Add(btnDeselect);
            actions.Controls.Add(btnDelete);
            actions.Controls.Add(lblSelection);

            // --- Barra di stato ---
            StatusStrip status = new StatusStrip();
            lblStatus = new ToolStripStatusLabel();
            lblStatus.Spring = true;
            lblStatus.TextAlign = ContentAlignment.MiddleLeft;
            lblStatus.Text = "Aggiungi una o più cartelle e premi \"Cerca duplicati\".";
            progress = new ToolStripProgressBar();
            progress.Size = new Size(S(220), S(16));
            progress.Visible = false;
            status.Items.Add(lblStatus);
            status.Items.Add(progress);

            // Ordine di aggiunta: il controllo Fill per primo, i bordi esterni per ultimi
            TabPage tabDup = new TabPage("Trova duplicati");
            tabDup.UseVisualStyleBackColor = true;
            tabDup.Controls.Add(split);
            tabDup.Controls.Add(actions);
            tabDup.Controls.Add(opts);
            tabDup.Controls.Add(grpFolders);
            tabDup.Controls.Add(status);

            TabPage tabBackup = new TabPage("Backup");
            tabBackup.UseVisualStyleBackColor = true;
            tabBackup.Padding = new Padding(S(4));
            backupPanel = new BackupPanel(S);
            tabBackup.Controls.Add(backupPanel);

            tabs = new TabControl();
            tabs.Dock = DockStyle.Fill;
            tabs.Padding = new Point(S(12), S(5));
            tabs.TabPages.Add(tabDup);
            tabs.TabPages.Add(tabBackup);
            Controls.Add(tabs);
        }

        // ---------------- Cartelle ----------------

        void AddFolderDialog()
        {
            using (FolderBrowserDialog d = new FolderBrowserDialog())
            {
                d.Description = "Scegli una cartella da analizzare";
                d.ShowNewFolderButton = false;
                if (d.ShowDialog(this) == DialogResult.OK) AddFolderPath(d.SelectedPath);
            }
        }

        void AddFolderPath(string path)
        {
            if (string.IsNullOrEmpty(path) || !Directory.Exists(path)) return;
            foreach (object o in lstFolders.Items)
                if (string.Equals(o.ToString().TrimEnd('\\'), path.TrimEnd('\\'), StringComparison.OrdinalIgnoreCase)) return;
            lstFolders.Items.Add(path);
        }

        void RemoveSelectedFolders()
        {
            List<object> sel = lstFolders.SelectedItems.Cast<object>().ToList();
            foreach (object o in sel) lstFolders.Items.Remove(o);
        }

        void Folders_DragEnter(object sender, DragEventArgs e)
        {
            e.Effect = e.Data.GetDataPresent(DataFormats.FileDrop) ? DragDropEffects.Copy : DragDropEffects.None;
        }

        void Folders_DragDrop(object sender, DragEventArgs e)
        {
            string[] paths = e.Data.GetData(DataFormats.FileDrop) as string[];
            if (paths == null) return;
            foreach (string p in paths)
            {
                if (Directory.Exists(p)) AddFolderPath(p);
                else if (File.Exists(p)) AddFolderPath(Path.GetDirectoryName(p));
            }
        }

        // ---------------- Scansione ----------------

        void StartScan()
        {
            if (worker.IsBusy) return;
            if (lstFolders.Items.Count == 0)
            {
                MessageBox.Show(this, "Aggiungi almeno una cartella da analizzare.", Text, MessageBoxButtons.OK, MessageBoxIcon.Information);
                return;
            }
            ScanOptions opt = new ScanOptions();
            opt.Folders = lstFolders.Items.Cast<object>().Select(o => o.ToString()).ToList();
            opt.Recursive = chkRecursive.Checked;
            opt.Similar = rbSimilar.Checked;
            opt.Threshold = (int)nudThreshold.Value;

            groups = new List<List<ImageEntry>>();
            PopulateList();
            ClearPreview();
            lblInfo.Text = "";
            SetBusy(true);
            worker.RunWorkerAsync(opt);
        }

        void SetBusy(bool busy)
        {
            btnScan.Enabled = !busy;
            btnCancel.Enabled = busy;
            btnAdd.Enabled = btnRemove.Enabled = btnClear.Enabled = !busy;
            chkRecursive.Enabled = rbExact.Enabled = rbSimilar.Enabled = !busy;
            nudThreshold.Enabled = lblThreshold.Enabled = !busy && rbSimilar.Checked;
            btnAutoSelect.Enabled = btnDeselect.Enabled = btnDelete.Enabled = cmbKeep.Enabled = !busy;
            lstFolders.AllowDrop = !busy;
            progress.Visible = busy;
            progress.Value = 0;
            UseWaitCursor = busy;
            if (busy) lv.UseWaitCursor = false;
        }

        void Worker_ProgressChanged(object sender, ProgressChangedEventArgs e)
        {
            ProgressInfo info = e.UserState as ProgressInfo;
            if (info == null) return;
            progress.Style = info.Indeterminate ? ProgressBarStyle.Marquee : ProgressBarStyle.Continuous;
            if (!info.Indeterminate) progress.Value = Math.Max(0, Math.Min(100, e.ProgressPercentage));
            lblStatus.Text = info.Message;
        }

        void Worker_Completed(object sender, RunWorkerCompletedEventArgs e)
        {
            SetBusy(false);
            if (e.Error != null)
            {
                lblStatus.Text = "Errore durante la ricerca.";
                MessageBox.Show(this, "Si è verificato un errore:\n\n" + e.Error.Message, Text, MessageBoxButtons.OK, MessageBoxIcon.Error);
                return;
            }
            if (e.Cancelled)
            {
                lblStatus.Text = "Ricerca annullata.";
                return;
            }
            ScanResult r = (ScanResult)e.Result;
            groups = r.Groups;
            PopulateList();

            int dupFiles = groups.Sum(g => g.Count - 1);
            long wasted = groups.Sum(g => g.Sum(x => x.Size) - g.Max(x => x.Size));
            lblStatus.Text = string.Format("{0} immagini analizzate  ·  {1} gruppi  ·  {2} copie in eccesso  ·  spazio recuperabile: {3}{4}",
                r.TotalFiles, groups.Count, dupFiles, FormatSize(wasted),
                r.Errors > 0 ? string.Format("  ·  {0} file non leggibili", r.Errors) : "");

            if (groups.Count == 0)
                MessageBox.Show(this, "Nessuna immagine duplicata trovata.", Text, MessageBoxButtons.OK, MessageBoxIcon.Information);
        }

        // ---------------- Elenco risultati ----------------

        void PopulateList()
        {
            bulkUpdate = true;
            lv.BeginUpdate();
            lv.Items.Clear();
            lv.Groups.Clear();
            int gi = 0;
            foreach (List<ImageEntry> g in groups)
            {
                gi++;
                long wasted = g.Sum(x => x.Size) - g.Max(x => x.Size);
                ListViewGroup lg = new ListViewGroup(string.Format("Gruppo {0}  —  {1} file  —  {2} recuperabili", gi, g.Count, FormatSize(wasted)));
                lv.Groups.Add(lg);
                foreach (ImageEntry en in g)
                {
                    ListViewItem it = new ListViewItem(Path.GetFileName(en.FullPath), lg);
                    it.SubItems.Add(Path.GetDirectoryName(en.FullPath));
                    it.SubItems.Add(FormatSize(en.Size));
                    it.SubItems.Add(en.Width > 0 ? en.Width + " × " + en.Height : "—");
                    it.SubItems.Add(en.Modified.ToString("dd/MM/yyyy HH:mm"));
                    it.Tag = en;
                    lv.Items.Add(it);
                }
            }
            lv.EndUpdate();
            bulkUpdate = false;
            UpdateSelectionInfo();
        }

        void Lv_ItemChecked(object sender, ItemCheckedEventArgs e)
        {
            e.Item.ForeColor = e.Item.Checked ? Color.Firebrick : SystemColors.WindowText;
            if (!bulkUpdate) UpdateSelectionInfo();
        }

        void UpdateSelectionInfo()
        {
            int count = 0; long size = 0;
            foreach (ListViewItem it in lv.CheckedItems)
            {
                count++;
                size += ((ImageEntry)it.Tag).Size;
            }
            lblSelection.Text = count == 0
                ? "Nessun file selezionato per l'eliminazione"
                : string.Format("Selezionati per l'eliminazione: {0} file ({1})", count, FormatSize(size));
        }

        void SetAllChecked(bool value)
        {
            bulkUpdate = true;
            lv.BeginUpdate();
            foreach (ListViewItem it in lv.Items) it.Checked = value;
            lv.EndUpdate();
            bulkUpdate = false;
            UpdateSelectionInfo();
        }

        void AutoSelect()
        {
            if (lv.Items.Count == 0) return;
            int rule = cmbKeep.SelectedIndex;
            List<string> folderOrder = lstFolders.Items.Cast<object>().Select(o => o.ToString().TrimEnd('\\') + "\\").ToList();

            bulkUpdate = true;
            lv.BeginUpdate();
            foreach (ListViewGroup lg in lv.Groups)
            {
                List<ListViewItem> items = lg.Items.Cast<ListViewItem>().ToList();
                if (items.Count == 0) continue;
                ListViewItem keep = ChooseKeeper(items, rule, folderOrder);
                foreach (ListViewItem it in items) it.Checked = (it != keep);
            }
            lv.EndUpdate();
            bulkUpdate = false;
            UpdateSelectionInfo();
        }

        static ListViewItem ChooseKeeper(List<ListViewItem> items, int rule, List<string> folderOrder)
        {
            Func<ListViewItem, ImageEntry> E = delegate(ListViewItem i) { return (ImageEntry)i.Tag; };
            switch (rule)
            {
                case 1:
                    return items.OrderBy(i => E(i).Modified).First();
                case 2:
                    return items.OrderByDescending(i => E(i).Modified).First();
                case 3:
                    return items.OrderBy(i => E(i).FullPath.Length).ThenBy(i => E(i).FullPath).First();
                case 4:
                    return items.OrderBy(i => FolderRank(E(i).FullPath, folderOrder)).ThenBy(i => E(i).FullPath.Length).First();
                default:
                    return items.OrderByDescending(i => (long)E(i).Width * E(i).Height)
                                .ThenByDescending(i => E(i).Size)
                                .ThenBy(i => E(i).Modified).First();
            }
        }

        static int FolderRank(string path, List<string> folders)
        {
            for (int i = 0; i < folders.Count; i++)
                if (path.StartsWith(folders[i], StringComparison.OrdinalIgnoreCase)) return i;
            return int.MaxValue;
        }

        void KeepOnlySelected()
        {
            if (lv.SelectedItems.Count == 0) return;
            ListViewItem keep = lv.SelectedItems[0];
            if (keep.Group == null) return;
            bulkUpdate = true;
            foreach (ListViewItem it in keep.Group.Items) it.Checked = (it != keep);
            bulkUpdate = false;
            UpdateSelectionInfo();
        }

        // ---------------- Eliminazione ----------------

        void DeleteChecked()
        {
            List<ListViewItem> checkedItems = lv.CheckedItems.Cast<ListViewItem>().ToList();
            if (checkedItems.Count == 0)
            {
                MessageBox.Show(this, "Nessun file selezionato.\n\nSpunta le caselle dei file da eliminare, oppure usa \"Seleziona le copie\" per selezionarle automaticamente.",
                    Text, MessageBoxButtons.OK, MessageBoxIcon.Information);
                return;
            }

            int fullGroups = lv.Groups.Cast<ListViewGroup>()
                .Count(g => g.Items.Count > 0 && g.Items.Cast<ListViewItem>().All(i => i.Checked));
            if (fullGroups > 0)
            {
                DialogResult warn = MessageBox.Show(this,
                    string.Format("Attenzione: in {0} gruppo/i hai selezionato TUTTE le copie, quindi non ne resterebbe nessuna.\n\nVuoi continuare comunque?", fullGroups),
                    Text, MessageBoxButtons.YesNo, MessageBoxIcon.Warning, MessageBoxDefaultButton.Button2);
                if (warn != DialogResult.Yes) return;
            }

            long total = checkedItems.Sum(i => ((ImageEntry)i.Tag).Size);
            DialogResult ok = MessageBox.Show(this,
                string.Format("Spostare {0} file ({1}) nel Cestino?\n\nPotrai sempre recuperarli dal Cestino di Windows.", checkedItems.Count, FormatSize(total)),
                Text, MessageBoxButtons.YesNo, MessageBoxIcon.Question, MessageBoxDefaultButton.Button2);
            if (ok != DialogResult.Yes) return;

            ClearPreview();
            HashSet<ImageEntry> deleted = new HashSet<ImageEntry>();
            List<string> errors = new List<string>();
            Cursor = Cursors.WaitCursor;
            try
            {
                int i = 0;
                foreach (ListViewItem it in checkedItems)
                {
                    i++;
                    ImageEntry en = (ImageEntry)it.Tag;
                    lblStatus.Text = string.Format("Spostamento nel Cestino: {0} di {1}", i, checkedItems.Count);
                    if (i % 10 == 0) Application.DoEvents();
                    try
                    {
                        Microsoft.VisualBasic.FileIO.FileSystem.DeleteFile(en.FullPath,
                            Microsoft.VisualBasic.FileIO.UIOption.OnlyErrorDialogs,
                            Microsoft.VisualBasic.FileIO.RecycleOption.SendToRecycleBin,
                            Microsoft.VisualBasic.FileIO.UICancelOption.DoNothing);
                        if (!File.Exists(en.FullPath)) deleted.Add(en);
                        else errors.Add(en.FullPath + "  (operazione annullata)");
                    }
                    catch (Exception ex)
                    {
                        errors.Add(en.FullPath + "  (" + ex.Message + ")");
                    }
                }
            }
            finally { Cursor = Cursors.Default; }

            groups = groups.Select(g => g.Where(x => !deleted.Contains(x)).ToList()).Where(g => g.Count > 1).ToList();
            PopulateList();
            lblInfo.Text = "";

            long freed = deleted.Sum(x => x.Size);
            lblStatus.Text = string.Format("{0} file spostati nel Cestino ({1})  ·  {2} gruppi rimanenti", deleted.Count, FormatSize(freed), groups.Count);

            if (errors.Count > 0)
            {
                string list = string.Join("\n", errors.Take(15).ToArray());
                if (errors.Count > 15) list += string.Format("\n... e altri {0}", errors.Count - 15);
                MessageBox.Show(this, string.Format("{0} file spostati nel Cestino.\n{1} file NON sono stati eliminati:\n\n{2}", deleted.Count, errors.Count, list),
                    Text, MessageBoxButtons.OK, MessageBoxIcon.Warning);
            }
            else
            {
                MessageBox.Show(this, string.Format("{0} file spostati nel Cestino ({1} liberati).", deleted.Count, FormatSize(freed)),
                    Text, MessageBoxButtons.OK, MessageBoxIcon.Information);
            }
        }

        // ---------------- Anteprima ----------------

        void Lv_SelectedIndexChanged(object sender, EventArgs e)
        {
            if (lv.SelectedItems.Count == 0) return;
            ShowPreview((ImageEntry)lv.SelectedItems[0].Tag);
        }

        void ShowPreview(ImageEntry en)
        {
            ClearPreview();
            string info = en.FullPath + "\r\n" + FormatSize(en.Size) +
                          (en.Width > 0 ? "   ·   " + en.Width + " × " + en.Height + " px" : "") +
                          "   ·   modificato il " + en.Modified.ToString("dd/MM/yyyy HH:mm");
            try
            {
                byte[] data = File.ReadAllBytes(en.FullPath);
                using (MemoryStream ms = new MemoryStream(data))
                using (Image img = Image.FromStream(ms))
                {
                    pic.Image = MakePreview(img, 1600);
                }
            }
            catch
            {
                info += "\r\nAnteprima non disponibile per questo formato (usa \"Apri immagine\").";
            }
            lblInfo.Text = info;
        }

        void ClearPreview()
        {
            Image old = pic.Image;
            pic.Image = null;
            if (old != null) old.Dispose();
        }

        static Image MakePreview(Image img, int maxSide)
        {
            int w = img.Width, h = img.Height;
            double scale = Math.Min(1.0, (double)maxSide / Math.Max(w, h));
            int nw = Math.Max(1, (int)(w * scale));
            int nh = Math.Max(1, (int)(h * scale));
            Bitmap bmp = new Bitmap(nw, nh, PixelFormat.Format32bppArgb);
            using (Graphics g = Graphics.FromImage(bmp))
            {
                g.InterpolationMode = InterpolationMode.HighQualityBicubic;
                g.PixelOffsetMode = PixelOffsetMode.HighQuality;
                g.DrawImage(img, new Rectangle(0, 0, nw, nh));
            }
            try
            {
                if (Array.IndexOf(img.PropertyIdList, 0x0112) >= 0)
                {
                    int o = img.GetPropertyItem(0x0112).Value[0];
                    RotateFlipType t = RotateFlipType.RotateNoneFlipNone;
                    switch (o)
                    {
                        case 2: t = RotateFlipType.RotateNoneFlipX; break;
                        case 3: t = RotateFlipType.Rotate180FlipNone; break;
                        case 4: t = RotateFlipType.Rotate180FlipX; break;
                        case 5: t = RotateFlipType.Rotate90FlipX; break;
                        case 6: t = RotateFlipType.Rotate90FlipNone; break;
                        case 7: t = RotateFlipType.Rotate270FlipX; break;
                        case 8: t = RotateFlipType.Rotate270FlipNone; break;
                    }
                    if (t != RotateFlipType.RotateNoneFlipNone) bmp.RotateFlip(t);
                }
            }
            catch { }
            return bmp;
        }

        ImageEntry SelectedEntry()
        {
            if (lv.SelectedItems.Count == 0) return null;
            return (ImageEntry)lv.SelectedItems[0].Tag;
        }

        void OpenSelectedFile()
        {
            ImageEntry en = SelectedEntry();
            if (en == null) return;
            try { Process.Start(en.FullPath); }
            catch (Exception ex) { MessageBox.Show(this, ex.Message, Text, MessageBoxButtons.OK, MessageBoxIcon.Warning); }
        }

        void ShowSelectedInExplorer()
        {
            ImageEntry en = SelectedEntry();
            if (en == null) return;
            try { Process.Start("explorer.exe", "/select,\"" + en.FullPath + "\""); }
            catch (Exception ex) { MessageBox.Show(this, ex.Message, Text, MessageBoxButtons.OK, MessageBoxIcon.Warning); }
        }

        // ---------------- Utilità ----------------

        static string FormatSize(long bytes)
        {
            string[] units = { "B", "KB", "MB", "GB", "TB" };
            double v = bytes;
            int u = 0;
            while (v >= 1024 && u < units.Length - 1) { v /= 1024; u++; }
            return u == 0 ? bytes + " B" : v.ToString(v >= 100 ? "0" : "0.0") + " " + units[u];
        }
    }
}
