// Backup a coppie di cartelle (origine -> destinazione) - .NET Framework 4.x, C# 5
// La lista delle coppie viene salvata automaticamente e può essere esportata/importata.

using System;
using System.Collections.Generic;
using System.ComponentModel;
using System.Diagnostics;
using System.Drawing;
using System.Globalization;
using System.IO;
using System.Linq;
using System.Text;
using System.Windows.Forms;

namespace TrovaDuplicati
{
    // ------------------------------------------------------------------
    // Modello dati
    // ------------------------------------------------------------------
    class BackupPair
    {
        public string Source;
        public string Destination;
        public bool Enabled = true;
        public DateTime LastRun = DateTime.MinValue;
    }

    // Lettura/scrittura della lista. Formato testo UTF-8, una coppia per riga:
    // attiva<TAB>origine<TAB>destinazione<TAB>ultimo backup (yyyy-MM-dd HH:mm:ss)
    static class BackupListFile
    {
        const string Header = "# PCFotoBackup - lista backup (attiva, origine, destinazione, ultimo backup)";

        public static string DefaultPath
        {
            get
            {
                return Path.Combine(Path.Combine(
                    Environment.GetFolderPath(Environment.SpecialFolder.ApplicationData), "PCFotoBackup"), "lista-backup.txt");
            }
        }

        public static List<BackupPair> Load(string path)
        {
            List<BackupPair> list = new List<BackupPair>();
            foreach (string raw in File.ReadAllLines(path, Encoding.UTF8))
            {
                string line = raw.Trim();
                if (line.Length == 0 || line.StartsWith("#")) continue;
                string[] parts = line.Split('\t');
                BackupPair p = new BackupPair();
                int i = 0;
                if (parts.Length >= 3 && (parts[0] == "0" || parts[0] == "1"))
                {
                    p.Enabled = parts[0] == "1";
                    i = 1;
                }
                if (parts.Length < i + 2) continue;
                p.Source = parts[i].Trim();
                p.Destination = parts[i + 1].Trim();
                if (p.Source.Length == 0 || p.Destination.Length == 0) continue;
                DateTime dt;
                if (parts.Length > i + 2 && DateTime.TryParseExact(parts[i + 2].Trim(), "yyyy-MM-dd HH:mm:ss",
                        CultureInfo.InvariantCulture, DateTimeStyles.None, out dt))
                    p.LastRun = dt;
                list.Add(p);
            }
            return list;
        }

        public static void Save(string path, IEnumerable<BackupPair> pairs)
        {
            string dir = Path.GetDirectoryName(path);
            if (!string.IsNullOrEmpty(dir)) Directory.CreateDirectory(dir);
            StringBuilder sb = new StringBuilder();
            sb.AppendLine(Header);
            foreach (BackupPair p in pairs)
            {
                sb.Append(p.Enabled ? "1" : "0").Append('\t')
                  .Append(p.Source).Append('\t')
                  .Append(p.Destination).Append('\t')
                  .Append(p.LastRun == DateTime.MinValue ? "" : p.LastRun.ToString("yyyy-MM-dd HH:mm:ss", CultureInfo.InvariantCulture))
                  .AppendLine();
            }
            string tmp = path + ".tmp";
            File.WriteAllText(tmp, sb.ToString(), new UTF8Encoding(false));
            if (File.Exists(path)) File.Delete(path);
            File.Move(tmp, path);
        }

        // Percorso dell'ultima lista usata, ricordato tra un avvio e l'altro
        static string SettingsPath
        {
            get { return Path.Combine(Path.GetDirectoryName(DefaultPath), "ultima-lista.txt"); }
        }

        public static string LastUsedPath()
        {
            try
            {
                if (File.Exists(SettingsPath))
                {
                    string p = File.ReadAllText(SettingsPath, Encoding.UTF8).Trim();
                    if (p.Length > 0) return p;
                }
            }
            catch { }
            return DefaultPath;
        }

        public static void RememberPath(string path)
        {
            try
            {
                Directory.CreateDirectory(Path.GetDirectoryName(SettingsPath));
                File.WriteAllText(SettingsPath, path, new UTF8Encoding(false));
            }
            catch { }
        }
    }

    static class PathUtil
    {
        public static string Normalize(string path)
        {
            if (DeviceFs.IsDevicePath(path)) return DeviceFs.NormalizeDevicePath(path) + "\\";
            try { path = Path.GetFullPath(path); } catch { }
            return path.TrimEnd('\\', '/') + "\\";
        }

        // Toglie la "\" finale (tranne che per la radice di un'unità, es. "E:\")
        public static string Clean(string path)
        {
            path = (path ?? "").Trim();
            if (DeviceFs.IsDevicePath(path)) return DeviceFs.NormalizeDevicePath(path);
            path = path.TrimEnd('\\');
            if (path.EndsWith(":")) path += "\\";
            return path;
        }

        // Percorso completo di un file, dato il percorso relativo alla cartella
        public static string Join(string folder, string rel)
        {
            return folder.TrimEnd('\\') + "\\" + rel;
        }

        public static bool SameOrInside(string child, string parent)
        {
            return Normalize(child).StartsWith(Normalize(parent), StringComparison.OrdinalIgnoreCase);
        }

        // Restituisce un messaggio di errore oppure null se la coppia è valida.
        // Le cartelle di telefoni collegati ("Questo PC\...") vanno controllate da un thread STA.
        public static string ValidatePair(string source, string dest)
        {
            if (string.IsNullOrWhiteSpace(source)) return "Scegli la cartella di origine.";
            if (string.IsNullOrWhiteSpace(dest)) return "Scegli la cartella di destinazione.";
            bool sd = DeviceFs.IsDevicePath(source), dd = DeviceFs.IsDevicePath(dest);
            if ((!sd && !Path.IsPathRooted(source)) || (!dd && !Path.IsPathRooted(dest)))
                return "Usa percorsi completi (es. C:\\Foto oppure Questo PC\\Telefono\\DCIM).";
            if (sd)
            {
                if (DeviceFs.Resolve(source) == null) return DeviceFs.NotFoundMessage(source);
            }
            else if (!Directory.Exists(source)) return "La cartella di origine non esiste:\n" + source;
            if (dd && DeviceFs.Resolve(dest) == null) return DeviceFs.NotFoundMessage(dest);
            if (sd == dd)
            {
                if (SameOrInside(dest, source)) return "La destinazione non può essere la stessa cartella dell'origine o trovarsi al suo interno.";
                if (SameOrInside(source, dest)) return "L'origine non può trovarsi dentro la cartella di destinazione.";
            }
            return null;
        }
    }

    // ------------------------------------------------------------------
    // Motore di backup (eseguito in background)
    // Copia i file nuovi o modificati, mantenendo la struttura delle sottocartelle.
    // Non cancella mai nulla nella destinazione.
    // ------------------------------------------------------------------
    class BackupJobResult
    {
        public int Copied, Skipped, Errors;
        public long BytesCopied;
        public List<string> ErrorList = new List<string>();
        public List<BackupPair> CompletedPairs = new List<BackupPair>();
    }

    static class BackupEngine
    {
        // Va eseguito in un thread STA (vedi DeviceFs.RunSta), necessario per i telefoni collegati
        public static void Run(BackgroundWorker worker, DoWorkEventArgs e)
        {
            List<BackupPair> pairs = (List<BackupPair>)e.Argument;
            BackupJobResult res = new BackupJobResult();
            e.Result = res;
            Stopwatch sw = Stopwatch.StartNew();
            long lastReport = -1000;
            int pairIndex = 0;

            foreach (BackupPair pair in pairs)
            {
                pairIndex++;
                string prefix = string.Format("[{0}/{1}] ", pairIndex, pairs.Count);
                string src = PathUtil.Clean(pair.Source);
                string dst = PathUtil.Clean(pair.Destination);

                worker.ReportProgress(0, prefix + "Controllo di " + src + "...");
                string err = PathUtil.ValidatePair(src, dst);
                if (err != null)
                {
                    res.Errors++;
                    res.ErrorList.Add(pair.Source + " -> " + pair.Destination + ": " + err.Replace("\n", " "));
                    continue;
                }
                bool device = DeviceFs.IsDevicePath(src) || DeviceFs.IsDevicePath(dst);
                int errorsBefore = res.Errors;
                List<string> readErrors = new List<string>();

                FolderListing sl = FolderListing.Read(src, worker, readErrors, delegate(int n)
                {
                    if (sw.ElapsedMilliseconds - lastReport < 200) return;
                    lastReport = sw.ElapsedMilliseconds;
                    worker.ReportProgress(0, string.Format("{0}Lettura di {1}: {2} file trovati", prefix, src, n));
                });
                if (worker.CancellationPending) { e.Cancel = true; return; }

                if (!DeviceFs.IsDevicePath(dst))
                {
                    try { Directory.CreateDirectory(dst); }
                    catch (Exception ex)
                    {
                        res.Errors++;
                        res.ErrorList.Add(dst + ": impossibile creare la cartella (" + ex.Message + ")");
                        continue;
                    }
                }
                worker.ReportProgress(0, prefix + "Lettura di " + dst + "...");
                FolderListing dl = FolderListing.Read(dst, worker, readErrors, null);
                if (worker.CancellationPending) { e.Cancel = true; return; }
                res.Errors += readErrors.Count;
                res.ErrorList.AddRange(readErrors);

                List<FileEntry> files = sl.Files.Values.OrderBy(f => f.Rel, StringComparer.OrdinalIgnoreCase).ToList();
                for (int i = 0; i < files.Count; i++)
                {
                    if (worker.CancellationPending) { e.Cancel = true; return; }
                    FileEntry fs = files[i];
                    long now = sw.ElapsedMilliseconds;
                    if (now - lastReport >= 100)
                    {
                        lastReport = now;
                        worker.ReportProgress((int)((long)(i + 1) * 100 / files.Count),
                            string.Format("{0}Backup di {1}: {2} di {3} file", prefix, src, i + 1, files.Count));
                    }
                    FileEntry ft;
                    dl.Files.TryGetValue(fs.Rel, out ft);
                    if (ft != null && FileCompare.Same(fs, ft, device))
                    {
                        res.Skipped++;
                        continue;
                    }
                    try
                    {
                        CopyOne(fs, ft, dl);
                        res.Copied++;
                        if (fs.Size > 0) res.BytesCopied += fs.Size;
                    }
                    catch (Exception ex)
                    {
                        res.Errors++;
                        res.ErrorList.Add(PathUtil.Join(src, fs.Rel) + " (" + ex.Message + ")");
                    }
                }
                if (res.Errors == errorsBefore) res.CompletedPairs.Add(pair);
            }
        }

        // Copia un file dell'origine nella destinazione (PC o dispositivo), mantenendo le sottocartelle
        static void CopyOne(FileEntry fs, FileEntry existing, FolderListing dl)
        {
            int cut = fs.Rel.LastIndexOf('\\');
            string relDir = cut < 0 ? "" : fs.Rel.Substring(0, cut);
            string name = cut < 0 ? fs.Rel : fs.Rel.Substring(cut + 1);

            if (dl.IsDevice)
            {
                IShellItem folder = dl.EnsureDeviceFolder(relDir);
                IShellItem srcItem = fs.Item ?? DeviceFs.ItemFromLocalPath(fs.LocalPath);
                DeviceFs.CopyFile(srcItem, folder, name);
                return;
            }

            string target = dl.LocalRoot + fs.Rel;
            string targetDir = Path.GetDirectoryName(target);
            Directory.CreateDirectory(targetDir);
            if (existing != null)
            {
                FileInfo ft = new FileInfo(target);
                if (ft.Exists && (ft.Attributes & FileAttributes.ReadOnly) != 0) ft.Attributes &= ~FileAttributes.ReadOnly;
            }
            if (fs.LocalPath != null)
            {
                File.Copy(fs.LocalPath, target, true);
            }
            else
            {
                DeviceFs.CopyFile(fs.Item, DeviceFs.ItemFromLocalPath(targetDir), name);
                if (!File.Exists(target)) throw new IOException("il file non è stato copiato");
            }
            if (fs.ModifiedUtc != DateTime.MinValue) File.SetLastWriteTimeUtc(target, fs.ModifiedUtc);
        }
    }

    // ------------------------------------------------------------------
    // Finestra per scegliere origine e destinazione di una coppia
    // ------------------------------------------------------------------
    class PairDialog : Form
    {
        TextBox txtSource, txtDest;
        public string Source { get { return txtSource.Text.Trim(); } }
        public string Destination { get { return txtDest.Text.Trim(); } }

        public PairDialog(string title, string source, string dest, Func<int, int> S)
        {
            Text = title;
            Font = new Font("Segoe UI", 9F);
            AutoScaleMode = AutoScaleMode.None;
            FormBorderStyle = FormBorderStyle.FixedDialog;
            MaximizeBox = MinimizeBox = false;
            ShowInTaskbar = false;
            StartPosition = FormStartPosition.CenterParent;
            ClientSize = new Size(S(620), S(215));

            txtSource = AddRow("Cartella di origine (da copiare):", source, S(12), S, "Scegli la cartella da copiare");
            txtDest = AddRow("Cartella di destinazione (dove salvare la copia):", dest, S(72), S, "Scegli dove salvare la copia");

            Label hint = new Label();
            hint.Text = "Puoi scegliere anche una cartella di un telefono collegato con il cavo USB (in \"Questo PC\").";
            hint.ForeColor = SystemColors.GrayText;
            hint.SetBounds(S(12), S(136), S(596), S(30));

            Button ok = new Button();
            ok.Text = "OK";
            ok.SetBounds(S(400), S(172), S(100), S(30));
            ok.Click += delegate
            {
                string err = PathUtil.ValidatePair(Source, Destination);
                if (err != null)
                {
                    MessageBox.Show(this, err, Text, MessageBoxButtons.OK, MessageBoxIcon.Warning);
                    return;
                }
                DialogResult = DialogResult.OK;
            };
            Button cancel = new Button();
            cancel.Text = "Annulla";
            cancel.DialogResult = DialogResult.Cancel;
            cancel.SetBounds(S(508), S(172), S(100), S(30));
            Controls.Add(hint);
            Controls.Add(ok);
            Controls.Add(cancel);
            AcceptButton = ok;
            CancelButton = cancel;
        }

        TextBox AddRow(string label, string value, int top, Func<int, int> S, string browseTitle)
        {
            Label l = new Label();
            l.Text = label;
            l.AutoSize = true;
            l.Location = new Point(S(12), top);
            TextBox t = new TextBox();
            t.Text = value ?? "";
            t.SetBounds(S(12), top + S(22), S(490), S(26));
            Button b = new Button();
            b.Text = "Sfoglia...";
            b.SetBounds(S(508), top + S(20), S(100), S(28));
            b.Click += delegate
            {
                try
                {
                    string chosen = DeviceFs.BrowseFolder(this, browseTitle, t.Text.Trim());
                    if (chosen != null) t.Text = chosen;
                }
                catch (Exception ex)
                {
                    // Ripiego sulla finestra classica (solo cartelle del PC)
                    using (FolderBrowserDialog d = new FolderBrowserDialog())
                    {
                        d.Description = browseTitle + " (" + ex.Message + ")";
                        d.ShowNewFolderButton = true;
                        if (Directory.Exists(t.Text)) d.SelectedPath = t.Text;
                        if (d.ShowDialog(this) == DialogResult.OK) t.Text = d.SelectedPath;
                    }
                }
            };
            Controls.Add(l);
            Controls.Add(t);
            Controls.Add(b);
            return t;
        }
    }

    // ------------------------------------------------------------------
    // Scheda "Backup"
    // ------------------------------------------------------------------
    class BackupPanel : UserControl
    {
        readonly Func<int, int> S;
        ListView lv;
        Button btnAdd, btnEdit, btnRemove, btnCompare, btnOpen, btnSaveAs, btnRun, btnCancel;
        Label lblFile;
        TextBox txtLog;
        ProgressBar progress;
        Label lblStatus;
        BackgroundWorker worker;
        List<BackupPair> pairs = new List<BackupPair>();
        string listPath;
        bool loading;

        public bool IsBusy { get { return worker.IsBusy; } }

        public BackupPanel(Func<int, int> scale)
        {
            S = scale;
            Dock = DockStyle.Fill;
            BuildUi();

            worker = new BackgroundWorker();
            worker.WorkerReportsProgress = true;
            worker.WorkerSupportsCancellation = true;
            worker.DoWork += delegate(object s, DoWorkEventArgs e) { DeviceFs.RunSta(delegate { BackupEngine.Run((BackgroundWorker)s, e); }); };
            worker.ProgressChanged += delegate(object s, ProgressChangedEventArgs e)
            {
                progress.Value = Math.Max(0, Math.Min(100, e.ProgressPercentage));
                lblStatus.Text = e.UserState as string ?? "";
            };
            worker.RunWorkerCompleted += Worker_Completed;

            LoadList(BackupListFile.LastUsedPath(), false);
        }

        public void Cancel() { if (worker.IsBusy) worker.CancelAsync(); }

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
            GroupBox grp = new GroupBox();
            grp.Text = "Coppie di cartelle da copiare (spunta quelle da includere nel backup)";
            grp.Dock = DockStyle.Fill;
            grp.Padding = new Padding(S(8));

            lv = new ListView();
            lv.Dock = DockStyle.Fill;
            lv.View = View.Details;
            lv.CheckBoxes = true;
            lv.FullRowSelect = true;
            lv.HideSelection = false;
            lv.MultiSelect = true;
            lv.Columns.Add("Origine", S(360));
            lv.Columns.Add("Destinazione", S(360));
            lv.Columns.Add("Ultimo backup", S(130));
            lv.ItemChecked += delegate(object s, ItemCheckedEventArgs e)
            {
                if (loading) return;
                BackupPair p = e.Item.Tag as BackupPair;
                if (p != null && p.Enabled != e.Item.Checked) { p.Enabled = e.Item.Checked; AutoSave(); }
            };
            lv.DoubleClick += delegate { EditSelected(); };
            lv.KeyDown += delegate(object s, KeyEventArgs e) { if (e.KeyCode == Keys.Delete) RemoveSelected(); };

            FlowLayoutPanel side = new FlowLayoutPanel();
            side.Dock = DockStyle.Right;
            side.FlowDirection = FlowDirection.TopDown;
            side.WrapContents = false;
            side.Width = S(185);
            side.Padding = new Padding(S(6), 0, 0, 0);
            btnAdd = MakeButton("Aggiungi coppia...", 170);
            btnEdit = MakeButton("Modifica...", 170);
            btnRemove = MakeButton("Rimuovi selezionate", 170);
            btnCompare = MakeButton("Confronta cartelle...", 170);
            btnOpen = MakeButton("Apri lista...", 170);
            btnSaveAs = MakeButton("Salva lista con nome...", 170);
            btnAdd.Click += delegate { AddPair(); };
            btnEdit.Click += delegate { EditSelected(); };
            btnRemove.Click += delegate { RemoveSelected(); };
            btnCompare.Click += delegate { CompareSelected(); };
            btnCompare.Margin = new Padding(S(3), S(18), S(3), S(3));
            btnOpen.Click += delegate { OpenListDialog(); };
            btnSaveAs.Click += delegate { SaveListAsDialog(); };
            btnOpen.Margin = new Padding(S(3), S(18), S(3), S(3));
            side.Controls.Add(btnAdd);
            side.Controls.Add(btnEdit);
            side.Controls.Add(btnRemove);
            side.Controls.Add(btnCompare);
            side.Controls.Add(btnOpen);
            side.Controls.Add(btnSaveAs);

            lblFile = new Label();
            lblFile.Dock = DockStyle.Bottom;
            lblFile.Height = S(24);
            lblFile.AutoEllipsis = true;
            lblFile.TextAlign = ContentAlignment.MiddleLeft;
            lblFile.ForeColor = SystemColors.GrayText;

            grp.Controls.Add(lv);
            grp.Controls.Add(side);
            grp.Controls.Add(lblFile);

            FlowLayoutPanel actions = new FlowLayoutPanel();
            actions.Dock = DockStyle.Bottom;
            actions.AutoSize = true;
            actions.AutoSizeMode = AutoSizeMode.GrowAndShrink;
            actions.Padding = new Padding(S(6), S(4), S(6), S(4));
            btnRun = MakeButton("Esegui backup", 160);
            btnRun.Font = new Font(Font, FontStyle.Bold);
            btnRun.Click += delegate { StartBackup(); };
            btnCancel = MakeButton("Annulla", 90);
            btnCancel.Enabled = false;
            btnCancel.Click += delegate { if (worker.IsBusy) { worker.CancelAsync(); lblStatus.Text = "Annullamento in corso..."; } };
            progress = new ProgressBar();
            progress.Width = S(260);
            progress.Height = S(20);
            progress.Margin = new Padding(S(10), S(8), S(3), S(3));
            lblStatus = new Label();
            lblStatus.AutoSize = true;
            lblStatus.Margin = new Padding(S(6), S(10), S(3), S(3));
            lblStatus.Text = "Copia i file nuovi o modificati. Nella destinazione non viene mai cancellato nulla.";
            actions.Controls.Add(btnRun);
            actions.Controls.Add(btnCancel);
            actions.Controls.Add(progress);
            actions.Controls.Add(lblStatus);

            txtLog = new TextBox();
            txtLog.Dock = DockStyle.Bottom;
            txtLog.Multiline = true;
            txtLog.ReadOnly = true;
            txtLog.ScrollBars = ScrollBars.Both;
            txtLog.WordWrap = false;
            txtLog.Height = S(130);

            Controls.Add(grp);
            Controls.Add(actions);
            Controls.Add(txtLog);
        }

        // ---------------- Lista ----------------

        void RefreshList()
        {
            loading = true;
            lv.BeginUpdate();
            lv.Items.Clear();
            foreach (BackupPair p in pairs)
            {
                ListViewItem it = new ListViewItem(p.Source);
                it.SubItems.Add(p.Destination);
                it.SubItems.Add(p.LastRun == DateTime.MinValue ? "mai" : p.LastRun.ToString("dd/MM/yyyy HH:mm"));
                it.Checked = p.Enabled;
                it.Tag = p;
                lv.Items.Add(it);
            }
            lv.EndUpdate();
            loading = false;
            lblFile.Text = "Lista salvata automaticamente in: " + listPath;
        }

        void AddPair()
        {
            string lastDest = pairs.Count > 0 ? Path.GetDirectoryName(pairs[pairs.Count - 1].Destination.TrimEnd('\\')) : "";
            using (PairDialog d = new PairDialog("Aggiungi coppia di cartelle", "", lastDest ?? "", S))
            {
                if (d.ShowDialog(this) != DialogResult.OK) return;
                if (pairs.Any(p => SamePath(p.Source, d.Source) && SamePath(p.Destination, d.Destination)))
                {
                    MessageBox.Show(this, "Questa coppia è già nella lista.", "Backup", MessageBoxButtons.OK, MessageBoxIcon.Information);
                    return;
                }
                BackupPair np = new BackupPair();
                np.Source = d.Source;
                np.Destination = d.Destination;
                pairs.Add(np);
            }
            RefreshList();
            AutoSave();
        }

        void EditSelected()
        {
            if (worker.IsBusy || lv.SelectedItems.Count == 0) return;
            BackupPair p = (BackupPair)lv.SelectedItems[0].Tag;
            using (PairDialog d = new PairDialog("Modifica coppia di cartelle", p.Source, p.Destination, S))
            {
                if (d.ShowDialog(this) != DialogResult.OK) return;
                if (!SamePath(p.Source, d.Source) || !SamePath(p.Destination, d.Destination)) p.LastRun = DateTime.MinValue;
                p.Source = d.Source;
                p.Destination = d.Destination;
            }
            RefreshList();
            AutoSave();
        }

        void RemoveSelected()
        {
            if (worker.IsBusy || lv.SelectedItems.Count == 0) return;
            List<BackupPair> sel = lv.SelectedItems.Cast<ListViewItem>().Select(i => (BackupPair)i.Tag).ToList();
            if (MessageBox.Show(this, string.Format("Rimuovere {0} coppia/e dalla lista?\n(Le cartelle e i file non vengono toccati.)", sel.Count),
                    "Backup", MessageBoxButtons.YesNo, MessageBoxIcon.Question) != DialogResult.Yes) return;
            pairs.RemoveAll(p => sel.Contains(p));
            RefreshList();
            AutoSave();
        }

        void CompareSelected()
        {
            if (worker.IsBusy) return;
            BackupPair p = null;
            if (lv.SelectedItems.Count > 0) p = (BackupPair)lv.SelectedItems[0].Tag;
            else if (pairs.Count == 1) p = pairs[0];
            if (p == null)
            {
                MessageBox.Show(this, pairs.Count == 0
                        ? "Aggiungi almeno una coppia di cartelle (origine e destinazione)."
                        : "Seleziona nella lista la coppia di cartelle da confrontare.",
                    "Confronta cartelle", MessageBoxButtons.OK, MessageBoxIcon.Information);
                return;
            }
            bool runBackup;
            using (CompareForm f = new CompareForm(p.Source, p.Destination, S))
            {
                f.ShowDialog(this);
                runBackup = f.BackupRequested;
            }
            if (runBackup) StartBackup(new List<BackupPair> { p });
        }

        static bool SamePath(string a, string b)
        {
            return string.Equals(PathUtil.Normalize(a), PathUtil.Normalize(b), StringComparison.OrdinalIgnoreCase);
        }

        // ---------------- Salvataggio ----------------

        void LoadList(string path, bool showErrors)
        {
            try
            {
                pairs = File.Exists(path) ? BackupListFile.Load(path) : new List<BackupPair>();
                listPath = path;
                BackupListFile.RememberPath(path);
            }
            catch (Exception ex)
            {
                if (showErrors)
                {
                    MessageBox.Show(this, "Impossibile aprire la lista:\n\n" + ex.Message, "Backup", MessageBoxButtons.OK, MessageBoxIcon.Error);
                    return;
                }
                pairs = new List<BackupPair>();
                listPath = BackupListFile.DefaultPath;
            }
            RefreshList();
        }

        void AutoSave()
        {
            try { BackupListFile.Save(listPath, pairs); }
            catch (Exception ex)
            {
                MessageBox.Show(this, "Impossibile salvare la lista in\n" + listPath + "\n\n" + ex.Message,
                    "Backup", MessageBoxButtons.OK, MessageBoxIcon.Warning);
            }
        }

        void OpenListDialog()
        {
            if (worker.IsBusy) return;
            using (OpenFileDialog d = new OpenFileDialog())
            {
                d.Title = "Apri lista di backup";
                d.Filter = "Lista backup (*.txt)|*.txt|Tutti i file (*.*)|*.*";
                try { d.InitialDirectory = Path.GetDirectoryName(listPath); } catch { }
                if (d.ShowDialog(this) == DialogResult.OK) LoadList(d.FileName, true);
            }
        }

        void SaveListAsDialog()
        {
            using (SaveFileDialog d = new SaveFileDialog())
            {
                d.Title = "Salva lista di backup";
                d.Filter = "Lista backup (*.txt)|*.txt";
                d.FileName = Path.GetFileName(listPath);
                try { d.InitialDirectory = Path.GetDirectoryName(listPath); } catch { }
                if (d.ShowDialog(this) != DialogResult.OK) return;
                try
                {
                    BackupListFile.Save(d.FileName, pairs);
                    listPath = d.FileName;
                    BackupListFile.RememberPath(listPath);
                    RefreshList();
                }
                catch (Exception ex)
                {
                    MessageBox.Show(this, "Impossibile salvare la lista:\n\n" + ex.Message, "Backup", MessageBoxButtons.OK, MessageBoxIcon.Error);
                }
            }
        }

        // ---------------- Esecuzione ----------------

        void StartBackup()
        {
            if (worker.IsBusy) return;
            List<BackupPair> todo = pairs.Where(p => p.Enabled).ToList();
            if (todo.Count == 0)
            {
                MessageBox.Show(this, pairs.Count == 0
                        ? "Aggiungi almeno una coppia di cartelle (origine e destinazione)."
                        : "Spunta almeno una coppia da includere nel backup.",
                    "Backup", MessageBoxButtons.OK, MessageBoxIcon.Information);
                return;
            }
            StartBackup(todo);
        }

        void StartBackup(List<BackupPair> todo)
        {
            if (worker.IsBusy) return;
            txtLog.Clear();
            Log(string.Format("Backup avviato alle {0:HH:mm:ss} ({1} coppie)", DateTime.Now, todo.Count));
            SetBusy(true);
            worker.RunWorkerAsync(todo);
        }

        void SetBusy(bool busy)
        {
            btnRun.Enabled = !busy;
            btnCancel.Enabled = busy;
            btnAdd.Enabled = btnEdit.Enabled = btnRemove.Enabled = btnCompare.Enabled = btnOpen.Enabled = !busy;
            lv.Enabled = !busy;
            progress.Value = 0;
        }

        void Worker_Completed(object sender, RunWorkerCompletedEventArgs e)
        {
            SetBusy(false);
            if (e.Error != null)
            {
                lblStatus.Text = "Errore durante il backup.";
                Log("Errore: " + e.Error.Message);
                MessageBox.Show(this, "Si è verificato un errore:\n\n" + e.Error.Message, "Backup", MessageBoxButtons.OK, MessageBoxIcon.Error);
                return;
            }
            if (e.Cancelled)
            {
                lblStatus.Text = "Backup annullato.";
                Log("Backup annullato.");
                return;
            }
            BackupJobResult r = (BackupJobResult)e.Result;
            DateTime now = DateTime.Now;
            foreach (BackupPair p in r.CompletedPairs) p.LastRun = now;
            if (r.CompletedPairs.Count > 0) { RefreshList(); AutoSave(); }

            foreach (string err in r.ErrorList.Take(500)) Log("ERRORE: " + err);
            if (r.ErrorList.Count > 500) Log(string.Format("... e altri {0} errori", r.ErrorList.Count - 500));
            string summary = string.Format("{0} file copiati ({1})  ·  {2} già aggiornati  ·  {3} errori",
                r.Copied, FormatSize(r.BytesCopied), r.Skipped, r.Errors);
            Log("Completato: " + summary);
            lblStatus.Text = summary;
            progress.Value = 100;
            MessageBox.Show(this, "Backup completato.\n\n" + summary.Replace("  ·  ", "\n"),
                "Backup", MessageBoxButtons.OK, r.Errors > 0 ? MessageBoxIcon.Warning : MessageBoxIcon.Information);
        }

        void Log(string line)
        {
            txtLog.AppendText(line + Environment.NewLine);
        }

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
